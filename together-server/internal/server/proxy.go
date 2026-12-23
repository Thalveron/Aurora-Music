package server

import (
	"io"
	"net/http"
	"strconv"
	"strings"
	"time"

	"github.com/aurora-music/together-server/internal/room"
)

func (s *Server) verifyGuestProxyRequest(r *http.Request, kind string) (*room.GuestMediaGrant, bool) {
	q := r.URL.Query()
	roomID := strings.TrimSpace(q.Get("room"))
	trackID := strings.TrimSpace(q.Get("track"))
	memberID := strings.TrimSpace(q.Get("member"))
	sig := strings.TrimSpace(q.Get("sig"))
	gen, errGen := strconv.ParseUint(strings.TrimSpace(q.Get("gen")), 10, 64)
	exp, errExp := strconv.ParseInt(strings.TrimSpace(q.Get("exp")), 10, 64)

	if roomID == "" || trackID == "" || memberID == "" || sig == "" || errGen != nil || errExp != nil {
		return nil, false
	}
	if !s.signer.Verify(kind, roomID, trackID, memberID, gen, exp, sig, time.Now().Unix()) {
		return nil, false
	}
	grant, err := s.rooms.ValidateGuestMediaAccess(roomID, memberID, trackID, gen)
	if err != nil {
		return nil, false
	}
	return grant, true
}

const maxNonStreamProxyBytes int64 = 8 * 1024 * 1024

func safeCoverContentType(raw string) string {
	mediaType := strings.ToLower(strings.TrimSpace(strings.Split(raw, ";")[0]))
	switch mediaType {
	case "image/jpeg", "image/png", "image/webp", "image/gif":
		return mediaType
	default:
		return "application/octet-stream"
	}
}

func (s *Server) handleProxyStream(w http.ResponseWriter, r *http.Request) {
	grant, ok := s.verifyGuestProxyRequest(r, "stream")
	if !ok {
		writeError(w, http.StatusForbidden, "forbidden", "signed media token is invalid, expired, or track is no longer playing")
		return
	}
	resp, err := s.upstream.OpenStream(r.Context(), grant.SubsonicID, grant.UpstreamCreds, r.Header.Get("Range"))
	if err != nil {
		writeError(w, http.StatusBadGateway, "upstream_error", "failed to fetch audio stream")
		return
	}
	defer resp.Body.Close()
	copyProxyResponse(w, resp, true, false, 0)
}

func (s *Server) handleProxyCover(w http.ResponseWriter, r *http.Request) {
	grant, ok := s.verifyGuestProxyRequest(r, "cover")
	if !ok {
		writeError(w, http.StatusForbidden, "forbidden", "signed cover token is invalid, expired, or track is no longer playing")
		return
	}
	coverID := grant.CoverArtID
	if coverID == "" {
		coverID = grant.SubsonicID
	}
	resp, err := s.upstream.OpenCover(r.Context(), coverID, grant.UpstreamCreds)
	if err != nil {
		writeError(w, http.StatusBadGateway, "upstream_error", "failed to fetch cover art")
		return
	}
	defer resp.Body.Close()
	copyProxyResponse(w, resp, false, true, maxNonStreamProxyBytes)
}

func (s *Server) handleProxyLyrics(w http.ResponseWriter, r *http.Request) {
	grant, ok := s.verifyGuestProxyRequest(r, "lyrics")
	if !ok {
		writeError(w, http.StatusForbidden, "forbidden", "signed lyrics token is invalid, expired, or track is no longer playing")
		return
	}
	resp, err := s.upstream.OpenLyrics(r.Context(), grant.SubsonicID, grant.Artist, grant.Title, grant.UpstreamCreds)
	if err != nil {
		writeError(w, http.StatusBadGateway, "upstream_error", "failed to fetch lyrics")
		return
	}
	defer resp.Body.Close()
	copyProxyResponse(w, resp, false, false, maxNonStreamProxyBytes)
}

// copyProxyResponse copies only safe media headers and body, never leaking upstream auth/cookies/server headers.
func copyProxyResponse(w http.ResponseWriter, resp *http.Response, allowRangeHeaders bool, strictImageMIME bool, maxBytes int64) {
	if strictImageMIME {
		w.Header().Set("Content-Type", safeCoverContentType(resp.Header.Get("Content-Type")))
	} else if v := resp.Header.Get("Content-Type"); v != "" {
		w.Header().Set("Content-Type", v)
	}
	if maxBytes <= 0 {
		if v := resp.Header.Get("Content-Length"); v != "" {
			w.Header().Set("Content-Length", v)
		}
	}
	if allowRangeHeaders {
		for _, h := range []string{"Content-Range", "Accept-Ranges"} {
			if v := resp.Header.Get(h); v != "" {
				w.Header().Set(h, v)
			}
		}
	}
	w.Header().Set("Cache-Control", "no-store")
	w.Header().Set("Content-Security-Policy", "default-src 'none'; sandbox")
	w.WriteHeader(resp.StatusCode)
	var src io.Reader = resp.Body
	if maxBytes > 0 {
		src = io.LimitReader(resp.Body, maxBytes)
	}
	_, _ = io.Copy(w, src)
}
