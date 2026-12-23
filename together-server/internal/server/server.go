package server

import (
	"encoding/json"
	"errors"
	"io"
	"net"
	"net/http"
	"strings"
	"time"

	"github.com/aurora-music/together-server/internal/config"
	"github.com/aurora-music/together-server/internal/room"
	"github.com/aurora-music/together-server/internal/security"
	"github.com/aurora-music/together-server/internal/subsonic"
)

type Server struct {
	cfg              config.Config
	rooms            *room.Manager
	verifier         subsonic.Verifier
	upstream         subsonic.ProxyUpstream
	signer           *security.MediaSigner
	limiter          *security.FailureLimiter
	createLimiter    *security.FailureLimiter
	trustedProxyNets []*net.IPNet
	hub              *Hub
	handler          http.Handler
}

func parseTrustedProxyNets(cidrs []string) []*net.IPNet {
	source := cidrs
	if len(source) == 0 {
		// Default to loopback reverse proxies (e.g. Caddy/Nginx on 127.0.0.1 / ::1)
		// so direct internet clients cannot spoof X-Forwarded-For / X-Real-IP.
		source = []string{"127.0.0.0/8", "::1/128"}
	}
	nets := make([]*net.IPNet, 0, len(source))
	for _, raw := range source {
		entry := strings.TrimSpace(raw)
		if entry == "" {
			continue
		}
		if strings.Contains(entry, "/") {
			if _, ipNet, err := net.ParseCIDR(entry); err == nil && ipNet != nil {
				nets = append(nets, ipNet)
			}
			continue
		}
		if ip := net.ParseIP(entry); ip != nil {
			bits := 128
			if ip4 := ip.To4(); ip4 != nil {
				ip = ip4
				bits = 32
			}
			nets = append(nets, &net.IPNet{IP: ip, Mask: net.CIDRMask(bits, bits)})
		}
	}
	return nets
}

func (s *Server) isTrustedProxy(ip net.IP) bool {
	if ip == nil {
		return false
	}
	for _, ipNet := range s.trustedProxyNets {
		if ipNet.Contains(ip) {
			return true
		}
	}
	return false
}

func New(cfg config.Config, rooms *room.Manager, verifier subsonic.Verifier, upstream subsonic.ProxyUpstream, signer *security.MediaSigner) *Server {
	joinLimit := cfg.JoinFailLimit
	if joinLimit <= 0 {
		joinLimit = 10
	}
	joinWindow := cfg.JoinFailWindow
	if joinWindow <= 0 {
		joinWindow = time.Minute
	}
	createLimit := cfg.CreateRoomLimit
	if createLimit <= 0 {
		createLimit = 10
	}
	createWindow := cfg.CreateRoomWindow
	if createWindow <= 0 {
		createWindow = time.Minute
	}
	s := &Server{
		cfg:              cfg,
		rooms:            rooms,
		verifier:         verifier,
		upstream:         upstream,
		signer:           signer,
		limiter:          security.NewFailureLimiter(joinLimit, joinWindow),
		createLimiter:    security.NewFailureLimiter(createLimit, createWindow),
		trustedProxyNets: parseTrustedProxyNets(cfg.TrustedProxyCIDRs),
		hub:              NewHub(),
	}

	rooms.SetHooks(
		func(roomID string) {
			s.hub.CloseRoom(roomID, "room_dissolved")
		},
		func(roomID, memberID, reason string) {
			s.hub.CloseMember(roomID, memberID, reason)
		},
	)

	mux := http.NewServeMux()
	p := cfg.BasePath

	mux.HandleFunc("GET "+p+"/healthz", s.handleHealthz)
	mux.HandleFunc("POST "+p+"/api/rooms", s.handleCreateRoom)
	mux.HandleFunc("POST "+p+"/api/rooms/join", s.handleJoinRoom)
	mux.HandleFunc("GET "+p+"/api/rooms/{roomId}", s.handleGetRoom)
	mux.HandleFunc("DELETE "+p+"/api/rooms/{roomId}", s.handleDissolveRoom)
	mux.HandleFunc("POST "+p+"/api/rooms/{roomId}/leave", s.handleLeaveRoom)
	mux.HandleFunc("POST "+p+"/api/rooms/{roomId}/invite/reset", s.handleResetInvite)
	mux.HandleFunc("PUT "+p+"/api/rooms/{roomId}/permissions", s.handleUpdatePermissions)
	mux.HandleFunc("POST "+p+"/api/rooms/{roomId}/kick", s.handleKickMember)
	mux.HandleFunc("POST "+p+"/api/rooms/{roomId}/transfer-host", s.handleTransferHost)
	mux.HandleFunc("POST "+p+"/api/rooms/{roomId}/playback", s.handlePlaybackControl)
	mux.HandleFunc("POST "+p+"/api/rooms/{roomId}/tracks", s.handleAddTrack)
	mux.HandleFunc("DELETE "+p+"/api/rooms/{roomId}/tracks/{index}", s.handleRemoveTrack)
	mux.HandleFunc("POST "+p+"/api/rooms/{roomId}/radio", s.handleSwitchRadio)

	mux.HandleFunc("GET "+p+"/api/proxy/stream", s.handleProxyStream)
	mux.HandleFunc("GET "+p+"/api/proxy/cover", s.handleProxyCover)
	mux.HandleFunc("GET "+p+"/api/proxy/lyrics", s.handleProxyLyrics)

	mux.HandleFunc("GET "+p+"/ws", s.handleWebSocket)

	s.handler = s.withSecurityHeaders(mux)
	return s
}

func (s *Server) ServeHTTP(w http.ResponseWriter, r *http.Request) {
	s.handler.ServeHTTP(w, r)
}

func (s *Server) withSecurityHeaders(next http.Handler) http.Handler {
	return http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		w.Header().Set("X-Content-Type-Options", "nosniff")
		w.Header().Set("Referrer-Policy", "no-referrer")
		w.Header().Set("X-Frame-Options", "DENY")
		next.ServeHTTP(w, r)
	})
}

func (s *Server) handleHealthz(w http.ResponseWriter, r *http.Request) {
	writeJSON(w, http.StatusOK, map[string]any{
		"status":      "ok",
		"serverNowMs": time.Now().UnixMilli(),
	})
}

func (s *Server) decodeJSON(w http.ResponseWriter, r *http.Request, dst any) error {
	r.Body = http.MaxBytesReader(w, r.Body, s.cfg.MaxBodyBytes)
	dec := json.NewDecoder(r.Body)
	dec.DisallowUnknownFields()
	if err := dec.Decode(dst); err != nil {
		return err
	}
	if err := dec.Decode(&struct{}{}); err != io.EOF {
		return errors.New("unexpected trailing JSON content")
	}
	return nil
}

func parseRemoteIP(remoteAddr string) net.IP {
	raw := strings.TrimSpace(remoteAddr)
	if raw == "" {
		return nil
	}
	if host, _, err := net.SplitHostPort(raw); err == nil {
		return net.ParseIP(strings.TrimSpace(host))
	}
	return net.ParseIP(raw)
}

func (s *Server) clientIP(r *http.Request) net.IP {
	remoteIP := parseRemoteIP(r.RemoteAddr)
	// Never trust X-Forwarded-For / X-Real-IP unless proxy headers are explicitly enabled
	// AND the direct TCP peer matches a configured trusted reverse proxy CIDR.
	if !s.cfg.TrustProxyHeaders || !s.isTrustedProxy(remoteIP) {
		return remoteIP
	}
	if xff := strings.TrimSpace(r.Header.Get("X-Forwarded-For")); xff != "" {
		parts := strings.Split(xff, ",")
		// Walk right-to-left (appended by reverse proxies) and pick the first untrusted hop.
		// This prevents clients from spoofing leftmost XFF entries to bypass rate limits or fake LAN.
		var leftmostValid net.IP
		for i := len(parts) - 1; i >= 0; i-- {
			candidate := net.ParseIP(strings.TrimSpace(parts[i]))
			if candidate == nil {
				// Stop on malformed right-side hop so attacker-supplied garbage cannot shift trust left.
				return remoteIP
			}
			leftmostValid = candidate
			if !s.isTrustedProxy(candidate) {
				return candidate
			}
		}
		if leftmostValid != nil {
			return leftmostValid
		}
	}
	if xri := strings.TrimSpace(r.Header.Get("X-Real-IP")); xri != "" {
		if ip := net.ParseIP(xri); ip != nil {
			return ip
		}
	}
	return remoteIP
}

func (s *Server) clientIPString(r *http.Request) string {
	if ip := s.clientIP(r); ip != nil {
		return ip.String()
	}
	return "unknown"
}

func (s *Server) detectNetwork(r *http.Request) room.NetworkType {
	if security.ClassifyNetwork(s.clientIP(r)) == "lan" {
		return room.NetworkLAN
	}
	return room.NetworkPublic
}

func extractBearerToken(r *http.Request) string {
	auth := strings.TrimSpace(r.Header.Get("Authorization"))
	if len(auth) > 7 && strings.EqualFold(auth[:7], "Bearer ") {
		return strings.TrimSpace(auth[7:])
	}
	return ""
}

func (s *Server) authenticateSession(r *http.Request) (roomID, memberID string, role room.Role, ok bool) {
	tok := extractBearerToken(r)
	if tok == "" {
		return "", "", "", false
	}
	return s.rooms.ResolveSession(tok)
}

func (s *Server) broadcastRoom(roomID string) {
	memberIDs := s.rooms.ListMemberIDs(roomID)
	for _, mid := range memberIDs {
		snap, err := s.rooms.GetSnapshot(roomID, mid)
		if err != nil {
			continue
		}
		payload, err := json.Marshal(wsServerMessage{
			Type:     "room_state",
			Snapshot: snap,
		})
		if err != nil {
			continue
		}
		s.hub.SendToMember(roomID, mid, payload)
	}
}

func writeJSON(w http.ResponseWriter, status int, v any) {
	w.Header().Set("Content-Type", "application/json; charset=utf-8")
	w.Header().Set("Cache-Control", "no-store")
	w.WriteHeader(status)
	_ = json.NewEncoder(w).Encode(v)
}

func writeError(w http.ResponseWriter, status int, code, msg string) {
	writeJSON(w, status, map[string]string{
		"code":    code,
		"message": msg,
	})
}

func mapRoomError(w http.ResponseWriter, err error) {
	switch {
	case errors.Is(err, room.ErrRoomNotFound):
		writeError(w, http.StatusNotFound, "room_not_found", err.Error())
	case errors.Is(err, room.ErrMemberNotFound):
		writeError(w, http.StatusNotFound, "member_not_found", err.Error())
	case errors.Is(err, room.ErrRoomFull):
		writeError(w, http.StatusConflict, "room_full", err.Error())
	case errors.Is(err, room.ErrMaxRoomsReached):
		writeError(w, http.StatusServiceUnavailable, "room_capacity_reached", err.Error())
	case errors.Is(err, room.ErrInvalidInvite):
		writeError(w, http.StatusUnauthorized, "invalid_invite", err.Error())
	case errors.Is(err, room.ErrGuestCannotCreate),
		errors.Is(err, room.ErrGuestRequiresToken),
		errors.Is(err, room.ErrForbidden),
		errors.Is(err, room.ErrGuestTrackForbidden):
		writeError(w, http.StatusForbidden, "forbidden", err.Error())
	case errors.Is(err, security.ErrBlockedRadioURL),
		errors.Is(err, security.ErrInvalidRadioURL),
		errors.Is(err, security.ErrInvalidNickname),
		errors.Is(err, security.ErrInvalidRoomName),
		errors.Is(err, security.ErrInvalidReaction),
		errors.Is(err, room.ErrInvalidPreset),
		errors.Is(err, room.ErrInvalidTTL),
		errors.Is(err, room.ErrInvalidTrack),
		errors.Is(err, room.ErrInvalidTransfer),
		errors.Is(err, room.ErrQueueEmpty):
		writeError(w, http.StatusBadRequest, "bad_request", err.Error())
	default:
		writeError(w, http.StatusInternalServerError, "internal_error", "internal server error")
	}
}
