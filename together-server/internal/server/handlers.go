package server

import (
	"errors"
	"net/http"
	"strconv"
	"strings"

	"github.com/aurora-music/together-server/internal/room"
	"github.com/aurora-music/together-server/internal/subsonic"
)

type subsonicAuthPayload struct {
	Username string `json:"username"`
	Password string `json:"password,omitempty"`
	Token    string `json:"token,omitempty"`
	Salt     string `json:"salt,omitempty"`
	Version  string `json:"version,omitempty"`
	Client   string `json:"client,omitempty"`
}

func (p *subsonicAuthPayload) toCredentials() subsonic.Credentials {
	if p == nil {
		return subsonic.Credentials{}
	}
	return subsonic.Credentials{
		Username: strings.TrimSpace(p.Username),
		Password: p.Password,
		Token:    strings.TrimSpace(p.Token),
		Salt:     strings.TrimSpace(p.Salt),
		Version:  strings.TrimSpace(p.Version),
		Client:   strings.TrimSpace(p.Client),
	}
}

type createRoomRequest struct {
	Name       string               `json:"name"`
	Nickname   string               `json:"nickname"`
	Role       string               `json:"role,omitempty"`
	MaxMembers *int                 `json:"maxMembers,omitempty"`
	TTLMode    room.TTLMode         `json:"ttlMode,omitempty"`
	Preset     room.PresetName      `json:"preset,omitempty"`
	Auth       *subsonicAuthPayload `json:"auth,omitempty"`
}

func (s *Server) handleCreateRoom(w http.ResponseWriter, r *http.Request) {
	ip := s.clientIPString(r)
	if !s.limiter.Allow(ip) || !s.createLimiter.Allow(ip) {
		writeError(w, http.StatusTooManyRequests, "rate_limited", "too many room creation attempts; please try again later")
		return
	}

	var req createRoomRequest
	if err := s.decodeJSON(w, r, &req); err != nil {
		s.limiter.RecordFailure(ip)
		writeError(w, http.StatusBadRequest, "bad_request", "invalid JSON request body")
		return
	}

	// Guests are strictly forbidden from creating rooms.
	if strings.EqualFold(strings.TrimSpace(req.Role), string(room.RoleGuest)) || req.Auth == nil || !req.Auth.toCredentials().Valid() {
		s.limiter.RecordFailure(ip)
		writeError(w, http.StatusForbidden, "guest_cannot_create", room.ErrGuestCannotCreate.Error())
		return
	}

	creds := req.Auth.toCredentials()
	username, err := s.verifier.VerifyUser(r.Context(), creds)
	if err != nil {
		s.limiter.RecordFailure(ip)
		if errors.Is(err, subsonic.ErrUnauthorized) || errors.Is(err, subsonic.ErrMissingCredentials) {
			writeError(w, http.StatusUnauthorized, "auth_failed", "subsonic authentication failed")
			return
		}
		writeError(w, http.StatusBadGateway, "upstream_error", "failed to verify credentials with media server")
		return
	}

	s.createLimiter.RecordFailure(ip)

	nick := strings.TrimSpace(req.Nickname)
	if nick == "" {
		nick = username
	}

	maxMembers := 0
	unlimitedMembers := false
	if req.MaxMembers != nil {
		if *req.MaxMembers <= 0 {
			unlimitedMembers = true
		} else {
			maxMembers = *req.MaxMembers
		}
	}

	res, err := s.rooms.CreateRoom(room.CreateRoomInput{
		Name:             req.Name,
		HostNickname:     nick,
		SubsonicUsername: username,
		EphemeralCreds:   creds.Clone(),
		MaxMembers:       maxMembers,
		UnlimitedMembers: unlimitedMembers,
		TTLMode:          req.TTLMode,
		Preset:           req.Preset,
		Network:          s.detectNetwork(r),
	})
	if err != nil {
		mapRoomError(w, err)
		return
	}
	writeJSON(w, http.StatusCreated, res)
}

type joinRoomRequest struct {
	InviteCode  string               `json:"inviteCode,omitempty"`
	InviteToken string               `json:"inviteToken,omitempty"`
	Nickname    string               `json:"nickname"`
	Auth        *subsonicAuthPayload `json:"auth,omitempty"`
}

func (s *Server) handleJoinRoom(w http.ResponseWriter, r *http.Request) {
	ip := s.clientIPString(r)
	if !s.limiter.Allow(ip) {
		writeError(w, http.StatusTooManyRequests, "rate_limited", "too many failed join attempts; please try again later")
		return
	}

	var req joinRoomRequest
	if err := s.decodeJSON(w, r, &req); err != nil {
		s.limiter.RecordFailure(ip)
		writeError(w, http.StatusBadRequest, "bad_request", "invalid JSON request body")
		return
	}

	role := room.RoleGuest
	var username string
	var ephemeralCreds *subsonic.Credentials

	if req.Auth != nil && req.Auth.toCredentials().Valid() {
		creds := req.Auth.toCredentials()
		u, err := s.verifier.VerifyUser(r.Context(), creds)
		if err != nil {
			s.limiter.RecordFailure(ip)
			if errors.Is(err, subsonic.ErrUnauthorized) || errors.Is(err, subsonic.ErrMissingCredentials) {
				writeError(w, http.StatusUnauthorized, "auth_failed", "subsonic authentication failed")
				return
			}
			writeError(w, http.StatusBadGateway, "upstream_error", "failed to verify credentials with media server")
			return
		}
		role = room.RoleMember
		username = u
		ephemeralCreds = creds.Clone()
	}

	nick := strings.TrimSpace(req.Nickname)
	if nick == "" && username != "" {
		nick = username
	}

	res, err := s.rooms.JoinRoom(room.JoinRoomInput{
		InviteCode:       req.InviteCode,
		InviteToken:      req.InviteToken,
		Nickname:         nick,
		Role:             role,
		SubsonicUsername: username,
		EphemeralCreds:   ephemeralCreds,
		Network:          s.detectNetwork(r),
	})
	if err != nil {
		s.limiter.RecordFailure(ip)
		mapRoomError(w, err)
		return
	}

	s.broadcastRoom(res.Snapshot.RoomID)
	writeJSON(w, http.StatusOK, res)
}

func (s *Server) handleGetRoom(w http.ResponseWriter, r *http.Request) {
	roomID, memberID, _, ok := s.authenticateSession(r)
	if !ok || roomID != r.PathValue("roomId") {
		writeError(w, http.StatusUnauthorized, "unauthorized", "invalid session")
		return
	}
	snap, err := s.rooms.GetSnapshot(roomID, memberID)
	if err != nil {
		mapRoomError(w, err)
		return
	}
	writeJSON(w, http.StatusOK, snap)
}

func (s *Server) handleResetInvite(w http.ResponseWriter, r *http.Request) {
	roomID, memberID, _, ok := s.authenticateSession(r)
	if !ok || roomID != r.PathValue("roomId") {
		writeError(w, http.StatusUnauthorized, "unauthorized", "invalid session")
		return
	}
	info, err := s.rooms.ResetInvite(roomID, memberID)
	if err != nil {
		mapRoomError(w, err)
		return
	}
	s.broadcastRoom(roomID)
	writeJSON(w, http.StatusOK, info)
}

type updatePermissionsRequest struct {
	Preset room.PresetName       `json:"preset,omitempty"`
	Member *room.RolePermissions `json:"member,omitempty"`
	Guest  *room.RolePermissions `json:"guest,omitempty"`
}

func (s *Server) handleUpdatePermissions(w http.ResponseWriter, r *http.Request) {
	roomID, memberID, _, ok := s.authenticateSession(r)
	if !ok || roomID != r.PathValue("roomId") {
		writeError(w, http.StatusUnauthorized, "unauthorized", "invalid session")
		return
	}

	var req updatePermissionsRequest
	if err := s.decodeJSON(w, r, &req); err != nil {
		writeError(w, http.StatusBadRequest, "bad_request", "invalid JSON request body")
		return
	}

	if req.Preset != "" && req.Preset != room.PresetCustom && req.Member == nil && req.Guest == nil {
		if err := s.rooms.ApplyPreset(roomID, memberID, req.Preset); err != nil {
			mapRoomError(w, err)
			return
		}
		s.broadcastRoom(roomID)
		snap, _ := s.rooms.GetSnapshot(roomID, memberID)
		writeJSON(w, http.StatusOK, snap)
		return
	}

	snap, err := s.rooms.GetSnapshot(roomID, memberID)
	if err != nil {
		mapRoomError(w, err)
		return
	}
	perms := snap.Permissions
	if req.Member != nil {
		perms.Member = *req.Member
	}
	if req.Guest != nil {
		perms.Guest = *req.Guest
	}
	perms.Preset = room.PresetCustom
	if err := s.rooms.UpdatePermissions(roomID, memberID, perms); err != nil {
		mapRoomError(w, err)
		return
	}
	s.broadcastRoom(roomID)
	updated, _ := s.rooms.GetSnapshot(roomID, memberID)
	writeJSON(w, http.StatusOK, updated)
}

type targetMemberRequest struct {
	MemberID string `json:"memberId"`
}

func (s *Server) handleKickMember(w http.ResponseWriter, r *http.Request) {
	roomID, memberID, _, ok := s.authenticateSession(r)
	if !ok || roomID != r.PathValue("roomId") {
		writeError(w, http.StatusUnauthorized, "unauthorized", "invalid session")
		return
	}
	var req targetMemberRequest
	if err := s.decodeJSON(w, r, &req); err != nil {
		writeError(w, http.StatusBadRequest, "bad_request", "invalid JSON request body")
		return
	}
	if err := s.rooms.KickMember(roomID, memberID, req.MemberID); err != nil {
		mapRoomError(w, err)
		return
	}
	s.broadcastRoom(roomID)
	writeJSON(w, http.StatusOK, map[string]string{"status": "kicked"})
}

func (s *Server) handleTransferHost(w http.ResponseWriter, r *http.Request) {
	roomID, memberID, _, ok := s.authenticateSession(r)
	if !ok || roomID != r.PathValue("roomId") {
		writeError(w, http.StatusUnauthorized, "unauthorized", "invalid session")
		return
	}
	var req targetMemberRequest
	if err := s.decodeJSON(w, r, &req); err != nil {
		writeError(w, http.StatusBadRequest, "bad_request", "invalid JSON request body")
		return
	}
	if err := s.rooms.TransferHost(roomID, memberID, req.MemberID); err != nil {
		mapRoomError(w, err)
		return
	}
	s.broadcastRoom(roomID)
	writeJSON(w, http.StatusOK, map[string]string{"status": "transferred"})
}

func (s *Server) handleLeaveRoom(w http.ResponseWriter, r *http.Request) {
	roomID, memberID, _, ok := s.authenticateSession(r)
	if !ok || roomID != r.PathValue("roomId") {
		writeError(w, http.StatusUnauthorized, "unauthorized", "invalid session")
		return
	}
	dissolved, err := s.rooms.LeaveRoom(roomID, memberID)
	if err != nil {
		mapRoomError(w, err)
		return
	}
	if !dissolved {
		s.broadcastRoom(roomID)
	}
	writeJSON(w, http.StatusOK, map[string]any{"status": "left", "dissolved": dissolved})
}

func (s *Server) handleDissolveRoom(w http.ResponseWriter, r *http.Request) {
	roomID, memberID, _, ok := s.authenticateSession(r)
	if !ok || roomID != r.PathValue("roomId") {
		writeError(w, http.StatusUnauthorized, "unauthorized", "invalid session")
		return
	}
	if err := s.rooms.DissolveRoom(roomID, memberID); err != nil {
		mapRoomError(w, err)
		return
	}
	writeJSON(w, http.StatusOK, map[string]string{"status": "dissolved"})
}

type playbackRequest struct {
	Action     string `json:"action"` // play, pause, seek, next, prev, index
	PositionMs *int64 `json:"positionMs,omitempty"`
	Index      *int   `json:"index,omitempty"`
}

func (s *Server) handlePlaybackControl(w http.ResponseWriter, r *http.Request) {
	roomID, memberID, _, ok := s.authenticateSession(r)
	if !ok || roomID != r.PathValue("roomId") {
		writeError(w, http.StatusUnauthorized, "unauthorized", "invalid session")
		return
	}
	var req playbackRequest
	if err := s.decodeJSON(w, r, &req); err != nil {
		writeError(w, http.StatusBadRequest, "bad_request", "invalid JSON request body")
		return
	}

	var err error
	switch req.Action {
	case "play", "pause", "seek":
		err = s.rooms.ControlPlayback(roomID, memberID, req.Action, req.PositionMs)
	case "next", "prev", "index":
		err = s.rooms.SkipTrack(roomID, memberID, req.Action, req.Index)
	default:
		writeError(w, http.StatusBadRequest, "bad_request", "unsupported playback action")
		return
	}
	if err != nil {
		mapRoomError(w, err)
		return
	}
	s.broadcastRoom(roomID)
	snap, _ := s.rooms.GetSnapshot(roomID, memberID)
	writeJSON(w, http.StatusOK, snap)
}

type addTrackRequest struct {
	SubsonicID string `json:"subsonicId"`
	CoverArtID string `json:"coverArtId,omitempty"`
	Title      string `json:"title"`
	Artist     string `json:"artist,omitempty"`
	Album      string `json:"album,omitempty"`
	DurationMs int64  `json:"durationMs,omitempty"`
	PlayNow    bool   `json:"playNow,omitempty"`
}

func (s *Server) handleAddTrack(w http.ResponseWriter, r *http.Request) {
	roomID, memberID, _, ok := s.authenticateSession(r)
	if !ok || roomID != r.PathValue("roomId") {
		writeError(w, http.StatusUnauthorized, "unauthorized", "invalid session")
		return
	}
	var req addTrackRequest
	if err := s.decodeJSON(w, r, &req); err != nil {
		writeError(w, http.StatusBadRequest, "bad_request", "invalid JSON request body")
		return
	}
	tr, err := s.rooms.AddOwnTrack(roomID, memberID, room.AddTrackInput{
		SubsonicID: req.SubsonicID,
		CoverArtID: req.CoverArtID,
		Title:      req.Title,
		Artist:     req.Artist,
		Album:      req.Album,
		DurationMs: req.DurationMs,
		PlayNow:    req.PlayNow,
	})
	if err != nil {
		mapRoomError(w, err)
		return
	}
	s.broadcastRoom(roomID)
	writeJSON(w, http.StatusCreated, tr)
}

func (s *Server) handleRemoveTrack(w http.ResponseWriter, r *http.Request) {
	roomID, memberID, _, ok := s.authenticateSession(r)
	if !ok || roomID != r.PathValue("roomId") {
		writeError(w, http.StatusUnauthorized, "unauthorized", "invalid session")
		return
	}
	idx, err := strconv.Atoi(r.PathValue("index"))
	if err != nil {
		writeError(w, http.StatusBadRequest, "bad_request", "invalid queue index")
		return
	}
	if err := s.rooms.RemoveQueueTrack(roomID, memberID, idx); err != nil {
		mapRoomError(w, err)
		return
	}
	s.broadcastRoom(roomID)
	writeJSON(w, http.StatusOK, map[string]string{"status": "removed"})
}

type switchRadioRequest struct {
	SourceType      room.SourceType `json:"sourceType"`
	Title           string          `json:"title"`
	SubsonicID      string          `json:"subsonicId,omitempty"`
	CoverArtID      string          `json:"coverArtId,omitempty"`
	PublicStreamURL string          `json:"publicStreamUrl,omitempty"`
}

func (s *Server) handleSwitchRadio(w http.ResponseWriter, r *http.Request) {
	roomID, memberID, _, ok := s.authenticateSession(r)
	if !ok || roomID != r.PathValue("roomId") {
		writeError(w, http.StatusUnauthorized, "unauthorized", "invalid session")
		return
	}
	var req switchRadioRequest
	if err := s.decodeJSON(w, r, &req); err != nil {
		writeError(w, http.StatusBadRequest, "bad_request", "invalid JSON request body")
		return
	}
	tr, err := s.rooms.SwitchRadio(roomID, memberID, room.SwitchRadioInput{
		SourceType:      req.SourceType,
		Title:           req.Title,
		SubsonicID:      req.SubsonicID,
		CoverArtID:      req.CoverArtID,
		PublicStreamURL: req.PublicStreamURL,
	})
	if err != nil {
		mapRoomError(w, err)
		return
	}
	s.broadcastRoom(roomID)
	writeJSON(w, http.StatusOK, tr)
}
