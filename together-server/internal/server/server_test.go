package server_test

import (
	"bytes"
	"context"
	"encoding/json"
	"io"
	"net"
	"net/http"
	"net/http/httptest"
	"net/url"
	"strconv"
	"strings"
	"testing"
	"time"

	"github.com/aurora-music/together-server/internal/config"
	"github.com/aurora-music/together-server/internal/room"
	"github.com/aurora-music/together-server/internal/security"
	"github.com/aurora-music/together-server/internal/server"
	"github.com/aurora-music/together-server/internal/subsonic"
	"github.com/gorilla/websocket"
)

type fakeSubsonic struct {
	validUsers map[string]string // username -> password
}

func (f *fakeSubsonic) VerifyUser(_ context.Context, creds subsonic.Credentials) (string, error) {
	pw, ok := f.validUsers[creds.Username]
	if !ok {
		return "", subsonic.ErrUnauthorized
	}
	if creds.Password != "" && creds.Password == pw {
		return creds.Username, nil
	}
	if creds.Token != "" && creds.Salt != "" && creds.Token == "valid-token" {
		return creds.Username, nil
	}
	return "", subsonic.ErrUnauthorized
}

func (f *fakeSubsonic) OpenStream(_ context.Context, subsonicID string, _ *subsonic.Credentials, rangeHeader string) (*http.Response, error) {
	body := "AUDIO-DATA-" + subsonicID
	status := http.StatusOK
	hdr := make(http.Header)
	hdr.Set("Content-Type", "audio/mpeg")
	hdr.Set("Accept-Ranges", "bytes")
	hdr.Set("Set-Cookie", "secret-upstream-cookie=should-not-leak")
	if rangeHeader != "" {
		status = http.StatusPartialContent
		hdr.Set("Content-Range", "bytes 0-4/20")
	}
	return &http.Response{
		StatusCode: status,
		Header:     hdr,
		Body:       io.NopCloser(strings.NewReader(body)),
	}, nil
}

func (f *fakeSubsonic) OpenCover(_ context.Context, coverArtID string, _ *subsonic.Credentials) (*http.Response, error) {
	hdr := make(http.Header)
	hdr.Set("Content-Type", "image/jpeg")
	return &http.Response{
		StatusCode: http.StatusOK,
		Header:     hdr,
		Body:       io.NopCloser(strings.NewReader("COVER-" + coverArtID)),
	}, nil
}

func (f *fakeSubsonic) OpenLyrics(_ context.Context, subsonicID, _, _ string, _ *subsonic.Credentials) (*http.Response, error) {
	hdr := make(http.Header)
	hdr.Set("Content-Type", "application/json")
	return &http.Response{
		StatusCode: http.StatusOK,
		Header:     hdr,
		Body:       io.NopCloser(strings.NewReader(`{"lyrics":"hello ` + subsonicID + `"}`)),
	}, nil
}

type testEnv struct {
	srv    *server.Server
	ts     *httptest.Server
	signer *security.MediaSigner
}

func newTestEnv(t *testing.T) *testEnv {
	t.Helper()
	secret := []byte("0123456789abcdef0123456789abcdef")
	cfg := config.Config{
		ListenAddr:        "127.0.0.1:0",
		BasePath:          "/together",
		HMACSecret:        secret,
		SignedURLTTL:      5 * time.Minute,
		DefaultMaxMembers: 8,
		MaxAllowedMembers: 16,
		TrustProxyHeaders: true,
		JoinFailLimit:     5,
		JoinFailWindow:    time.Minute,
		MaxBodyBytes:      64 * 1024,
		MaxWSMessageBytes: 64 * 1024,
	}
	signer := security.NewMediaSigner(secret)
	fakeLookup := func(host string) ([]net.IP, error) {
		switch host {
		case "stream.public-radio.example":
			return []net.IP{net.ParseIP("93.184.216.34")}, nil
		case "metadata.evil.example":
			return []net.IP{net.ParseIP("169.254.169.254")}, nil
		default:
			return []net.IP{net.ParseIP("127.0.0.1")}, nil
		}
	}
	mgr := room.NewManager(room.ManagerOptions{
		Signer:            signer,
		SignedURLTTL:      cfg.SignedURLTTL,
		DefaultMaxMembers: cfg.DefaultMaxMembers,
		MaxAllowedMembers: cfg.MaxAllowedMembers,
		BasePath:          cfg.BasePath,
		LookupIP:          fakeLookup,
	})
	sub := &fakeSubsonic{
		validUsers: map[string]string{
			"alice": "alice-pass",
			"bob":   "bob-pass",
		},
	}
	srv := server.New(cfg, mgr, sub, sub, signer)
	ts := httptest.NewServer(srv)
	t.Cleanup(ts.Close)
	return &testEnv{srv: srv, ts: ts, signer: signer}
}

func (e *testEnv) doJSON(t *testing.T, method, path, bearer, xff string, body any) *http.Response {
	t.Helper()
	var rdr io.Reader
	if body != nil {
		b, err := json.Marshal(body)
		if err != nil {
			t.Fatalf("marshal body: %v", err)
		}
		rdr = bytes.NewReader(b)
	}
	req, err := http.NewRequest(method, e.ts.URL+path, rdr)
	if err != nil {
		t.Fatalf("new request: %v", err)
	}
	if body != nil {
		req.Header.Set("Content-Type", "application/json")
	}
	if bearer != "" {
		req.Header.Set("Authorization", "Bearer "+bearer)
	}
	if xff != "" {
		req.Header.Set("X-Forwarded-For", xff)
	}
	resp, err := http.DefaultClient.Do(req)
	if err != nil {
		t.Fatalf("do request %s %s: %v", method, path, err)
	}
	return resp
}

func decodeBody[T any](t *testing.T, resp *http.Response) T {
	t.Helper()
	defer resp.Body.Close()
	var out T
	if err := json.NewDecoder(resp.Body).Decode(&out); err != nil {
		t.Fatalf("decode json: %v", err)
	}
	return out
}

func (e *testEnv) createHostRoom(t *testing.T, preset room.PresetName) room.JoinResult {
	t.Helper()
	resp := e.doJSON(t, http.MethodPost, "/together/api/rooms", "", "192.168.1.10", map[string]any{
		"name":     "Aurora Friday Night",
		"nickname": "Alice",
		"preset":   preset,
		"ttlMode":  "2h",
		"auth": map[string]any{
			"username": "alice",
			"password": "alice-pass",
		},
	})
	if resp.StatusCode != http.StatusCreated {
		raw, _ := io.ReadAll(resp.Body)
		t.Fatalf("expected 201 creating room, got %d: %s", resp.StatusCode, string(raw))
	}
	return decodeBody[room.JoinResult](t, resp)
}

func (e *testEnv) joinGuest(t *testing.T, inviteToken, nickname, ip string) room.JoinResult {
	t.Helper()
	resp := e.doJSON(t, http.MethodPost, "/together/api/rooms/join", "", ip, map[string]any{
		"inviteToken": inviteToken,
		"nickname":    nickname,
	})
	if resp.StatusCode != http.StatusOK {
		raw, _ := io.ReadAll(resp.Body)
		t.Fatalf("expected 200 guest join, got %d: %s", resp.StatusCode, string(raw))
	}
	return decodeBody[room.JoinResult](t, resp)
}

func (e *testEnv) joinMember(t *testing.T, code, token, username, password, ip string) room.JoinResult {
	t.Helper()
	payload := map[string]any{
		"nickname": username,
		"auth": map[string]any{
			"username": username,
			"password": password,
		},
	}
	if code != "" {
		payload["inviteCode"] = code
	}
	if token != "" {
		payload["inviteToken"] = token
	}
	resp := e.doJSON(t, http.MethodPost, "/together/api/rooms/join", "", ip, payload)
	if resp.StatusCode != http.StatusOK {
		raw, _ := io.ReadAll(resp.Body)
		t.Fatalf("expected 200 member join, got %d: %s", resp.StatusCode, string(raw))
	}
	return decodeBody[room.JoinResult](t, resp)
}

// 1. 游客禁止建房 + 游客不能仅凭6位邀请码加入
func TestGuestCannotCreateRoomOrJoinByCode(t *testing.T) {
	env := newTestEnv(t)

	// Guest without auth tries to create a room -> 403 Forbidden
	resp := env.doJSON(t, http.MethodPost, "/together/api/rooms", "", "203.0.113.5", map[string]any{
		"name":     "Unauthorized Guest Room",
		"nickname": "Visitor",
		"role":     "guest",
	})
	resp.Body.Close()
	if resp.StatusCode != http.StatusForbidden {
		t.Fatalf("expected 403 when guest tries to create room, got %d", resp.StatusCode)
	}

	// Host creates room; guest tries to join using only 6-char inviteCode -> 403 Forbidden
	hostRes := env.createHostRoom(t, room.PresetRadio)
	if hostRes.Snapshot.Self.Network != room.NetworkLAN {
		t.Fatalf("expected host network=lan, got %s", hostRes.Snapshot.Self.Network)
	}

	resp2 := env.doJSON(t, http.MethodPost, "/together/api/rooms/join", "", "203.0.113.8", map[string]any{
		"inviteCode": hostRes.Snapshot.Invite.InviteCode,
		"nickname":   "GuestByCode",
	})
	resp2.Body.Close()
	if resp2.StatusCode != http.StatusForbidden {
		t.Fatalf("expected 403 when guest joins by 6-char code, got %d", resp2.StatusCode)
	}
}

// 2. 未授权越权控播被拒（REST + WebSocket）
func TestUnauthorizedPlaybackControlRejected(t *testing.T) {
	env := newTestEnv(t)
	hostRes := env.createHostRoom(t, room.PresetRadio)
	roomID := hostRes.Snapshot.RoomID

	// Add a track as host
	addResp := env.doJSON(t, http.MethodPost, "/together/api/rooms/"+roomID+"/tracks", hostRes.SessionToken, "", map[string]any{
		"subsonicId": "song-101",
		"title":      "Track One",
		"artist":     "Artist A",
		"durationMs": 200000,
		"playNow":    true,
	})
	addResp.Body.Close()
	if addResp.StatusCode != http.StatusCreated {
		t.Fatalf("host add track failed: %d", addResp.StatusCode)
	}

	// Join as member (Bob) and guest (Charlie) in radio (listen-only) preset
	memberRes := env.joinMember(t, hostRes.Snapshot.Invite.InviteCode, "", "bob", "bob-pass", "192.168.1.25")
	guestRes := env.joinGuest(t, hostRes.Snapshot.Invite.InviteToken, "Charlie", "198.51.100.42")

	if guestRes.Snapshot.Self.Network != room.NetworkPublic {
		t.Fatalf("expected guest network=public, got %s", guestRes.Snapshot.Self.Network)
	}

	// Member tries to pause via REST -> 403
	r1 := env.doJSON(t, http.MethodPost, "/together/api/rooms/"+roomID+"/playback", memberRes.SessionToken, "", map[string]any{
		"action": "pause",
	})
	r1.Body.Close()
	if r1.StatusCode != http.StatusForbidden {
		t.Fatalf("expected 403 for unauthorized member pause, got %d", r1.StatusCode)
	}

	// Guest tries to seek via REST -> 403
	r2 := env.doJSON(t, http.MethodPost, "/together/api/rooms/"+roomID+"/playback", guestRes.SessionToken, "", map[string]any{
		"action":     "seek",
		"positionMs": 15000,
	})
	r2.Body.Close()
	if r2.StatusCode != http.StatusForbidden {
		t.Fatalf("expected 403 for unauthorized guest seek, got %d", r2.StatusCode)
	}

	// Guest tries to pause via WebSocket -> receives WS error "forbidden"
	wsURL := "ws" + strings.TrimPrefix(env.ts.URL, "http") + "/together/ws?session=" + url.QueryEscape(guestRes.SessionToken)
	conn, _, err := websocket.DefaultDialer.Dial(wsURL, nil)
	if err != nil {
		t.Fatalf("ws dial failed: %v", err)
	}
	defer conn.Close()

	// Drain initial room_state message
	var initMsg map[string]any
	if err := conn.ReadJSON(&initMsg); err != nil {
		t.Fatalf("read initial ws msg: %v", err)
	}

	// Send unauthorized pause command
	if err := conn.WriteJSON(map[string]any{"type": "pause"}); err != nil {
		t.Fatalf("write ws pause: %v", err)
	}
	var errMsg map[string]any
	if err := conn.ReadJSON(&errMsg); err != nil {
		t.Fatalf("read ws error msg: %v", err)
	}
	if errMsg["type"] != "error" || errMsg["code"] != "forbidden" {
		t.Fatalf("expected ws forbidden error, got %#v", errMsg)
	}

	// Verify heartbeat ping/pong with serverNowMs
	if err := conn.WriteJSON(map[string]any{"type": "ping", "clientSentMs": 12345}); err != nil {
		t.Fatalf("write ws ping: %v", err)
	}
	var pongMsg map[string]any
	if err := conn.ReadJSON(&pongMsg); err != nil {
		t.Fatalf("read ws pong: %v", err)
	}
	if pongMsg["type"] != "pong" || pongMsg["serverNowMs"] == nil {
		t.Fatalf("expected ws pong with serverNowMs, got %#v", pongMsg)
	}
}

// 3. 游客越权拉取非当前播放曲目返回 403（含未播队列曲目、任意ID枚举、切歌失效、离房失效）
func TestGuestProxyOnlyAllowsCurrentTrackAndRevokesImmediately(t *testing.T) {
	env := newTestEnv(t)
	hostRes := env.createHostRoom(t, room.PresetRadio)
	roomID := hostRes.Snapshot.RoomID

	// Host adds Track 1 (playing) and Track 2 (queued, not playing)
	r1 := env.doJSON(t, http.MethodPost, "/together/api/rooms/"+roomID+"/tracks", hostRes.SessionToken, "", map[string]any{
		"subsonicId": "sub-track-1",
		"coverArtId": "cov-1",
		"title":      "Current Song",
		"playNow":    true,
	})
	tr1 := decodeBody[room.Track](t, r1)

	r2 := env.doJSON(t, http.MethodPost, "/together/api/rooms/"+roomID+"/tracks", hostRes.SessionToken, "", map[string]any{
		"subsonicId": "sub-track-2",
		"coverArtId": "cov-2",
		"title":      "Next Song",
		"playNow":    false,
	})
	tr2 := decodeBody[room.Track](t, r2)

	guestRes := env.joinGuest(t, hostRes.Snapshot.Invite.InviteToken, "GuestListener", "198.51.100.77")
	cur := guestRes.Snapshot.Playback.CurrentTrack
	if cur == nil {
		t.Fatalf("expected current track in guest snapshot")
	}
	// Guest snapshot must NEVER expose raw SubsonicID or CoverArtID
	if cur.SubsonicID != "" || cur.CoverArtID != "" {
		t.Fatalf("guest snapshot leaked subsonic IDs: %+v", cur)
	}
	if cur.GuestStreamURL == "" || cur.GuestCoverURL == "" || cur.GuestLyricsURL == "" {
		t.Fatalf("expected signed guest proxy URLs, got %+v", cur)
	}

	// A. Valid current track stream succeeds (with Range support) and strips upstream Set-Cookie
	req, _ := http.NewRequest(http.MethodGet, env.ts.URL+cur.GuestStreamURL, nil)
	req.Header.Set("Range", "bytes=0-4")
	streamResp, err := http.DefaultClient.Do(req)
	if err != nil {
		t.Fatalf("fetch guest stream: %v", err)
	}
	bodyBytes, _ := io.ReadAll(streamResp.Body)
	streamResp.Body.Close()
	if streamResp.StatusCode != http.StatusPartialContent {
		t.Fatalf("expected 206 for valid current track stream, got %d", streamResp.StatusCode)
	}
	if string(bodyBytes) != "AUDIO-DATA-sub-track-1" {
		t.Fatalf("unexpected audio body: %s", string(bodyBytes))
	}
	if streamResp.Header.Get("Set-Cookie") != "" {
		t.Fatalf("upstream Set-Cookie leaked to guest!")
	}

	// B. Guest tries to tamper track parameter to queued (non-current) track -> 403
	tamperedURL := strings.Replace(cur.GuestStreamURL, "track="+tr1.ID, "track="+tr2.ID, 1)
	tamperedResp, _ := http.Get(env.ts.URL + tamperedURL)
	tamperedResp.Body.Close()
	if tamperedResp.StatusCode != http.StatusForbidden {
		t.Fatalf("expected 403 for tampered track ID, got %d", tamperedResp.StatusCode)
	}

	// C. Even with a validly signed URL for a non-current track (or arbitrary ID), server MUST return 403
	exp := time.Now().Add(5 * time.Minute).Unix()
	gen := guestRes.Snapshot.Playback.TrackGeneration
	nonCurrentSig := env.signer.Sign("stream", roomID, tr2.ID, guestRes.Snapshot.Self.ID, gen, exp)
	validlySignedNonCurrent := env.ts.URL + "/together/api/proxy/stream?" + url.Values{
		"room":   {roomID},
		"track":  {tr2.ID},
		"member": {guestRes.Snapshot.Self.ID},
		"gen":    {strconv.FormatUint(gen, 10)},
		"exp":    {strconv.FormatInt(exp, 10)},
		"sig":    {nonCurrentSig},
	}.Encode()
	respNonCur, _ := http.Get(validlySignedNonCurrent)
	respNonCur.Body.Close()
	if respNonCur.StatusCode != http.StatusForbidden {
		t.Fatalf("expected 403 for non-currently-playing track even with valid HMAC, got %d", respNonCur.StatusCode)
	}

	// D. Host skips to Track 2 -> Track 1's previously valid signed URL MUST immediately return 403
	skipResp := env.doJSON(t, http.MethodPost, "/together/api/rooms/"+roomID+"/playback", hostRes.SessionToken, "", map[string]any{
		"action": "next",
	})
	skipResp.Body.Close()
	if skipResp.StatusCode != http.StatusOK {
		t.Fatalf("host skip failed: %d", skipResp.StatusCode)
	}
	staleTrackResp, _ := http.Get(env.ts.URL + cur.GuestStreamURL)
	staleTrackResp.Body.Close()
	if staleTrackResp.StatusCode != http.StatusForbidden {
		t.Fatalf("expected 403 for previous track URL after skip, got %d", staleTrackResp.StatusCode)
	}

	// E. Guest gets Track 2's fresh signed URL, then leaves room -> Track 2 URL immediately returns 403
	snapResp := env.doJSON(t, http.MethodGet, "/together/api/rooms/"+roomID, guestRes.SessionToken, "", nil)
	guestSnap2 := decodeBody[room.RoomSnapshot](t, snapResp)
	tr2GuestURL := guestSnap2.Playback.CurrentTrack.GuestStreamURL

	okResp, _ := http.Get(env.ts.URL + tr2GuestURL)
	okResp.Body.Close()
	if okResp.StatusCode != http.StatusOK {
		t.Fatalf("expected 200 for Track 2 before leaving, got %d", okResp.StatusCode)
	}

	leaveResp := env.doJSON(t, http.MethodPost, "/together/api/rooms/"+roomID+"/leave", guestRes.SessionToken, "", nil)
	leaveResp.Body.Close()
	if leaveResp.StatusCode != http.StatusOK {
		t.Fatalf("guest leave failed: %d", leaveResp.StatusCode)
	}

	afterLeaveResp, _ := http.Get(env.ts.URL + tr2GuestURL)
	afterLeaveResp.Body.Close()
	if afterLeaveResp.StatusCode != http.StatusForbidden {
		t.Fatalf("expected 403 for signed URL immediately after guest leaves room, got %d", afterLeaveResp.StatusCode)
	}
}

// 4. 重置邀请后旧 Token 与旧邀请码立即失效
func TestResetInviteInvalidatesOldTokenAndCode(t *testing.T) {
	env := newTestEnv(t)
	hostRes := env.createHostRoom(t, room.PresetRadio)
	roomID := hostRes.Snapshot.RoomID
	oldToken := hostRes.Snapshot.Invite.InviteToken
	oldCode := hostRes.Snapshot.Invite.InviteCode

	resetResp := env.doJSON(t, http.MethodPost, "/together/api/rooms/"+roomID+"/invite/reset", hostRes.SessionToken, "", nil)
	if resetResp.StatusCode != http.StatusOK {
		t.Fatalf("reset invite failed: %d", resetResp.StatusCode)
	}
	newInvite := decodeBody[room.InviteInfo](t, resetResp)
	if newInvite.InviteToken == oldToken || newInvite.InviteCode == oldCode {
		t.Fatalf("expected rotated token and code")
	}

	// Old token must fail with 401
	rOldTok := env.doJSON(t, http.MethodPost, "/together/api/rooms/join", "", "198.51.100.11", map[string]any{
		"inviteToken": oldToken,
		"nickname":    "LateGuest",
	})
	rOldTok.Body.Close()
	if rOldTok.StatusCode != http.StatusUnauthorized {
		t.Fatalf("expected 401 when joining with old invite token, got %d", rOldTok.StatusCode)
	}

	// Old 6-char code must fail with 401
	rOldCode := env.doJSON(t, http.MethodPost, "/together/api/rooms/join", "", "192.168.1.33", map[string]any{
		"inviteCode": oldCode,
		"nickname":   "Bob",
		"auth": map[string]any{
			"username": "bob",
			"password": "bob-pass",
		},
	})
	rOldCode.Body.Close()
	if rOldCode.StatusCode != http.StatusUnauthorized {
		t.Fatalf("expected 401 when joining with old invite code, got %d", rOldCode.StatusCode)
	}

	// New token works for guest, new code works for member
	_ = env.joinGuest(t, newInvite.InviteToken, "NewGuest", "198.51.100.12")
	_ = env.joinMember(t, newInvite.InviteCode, "", "bob", "bob-pass", "192.168.1.34")
}

// 5. 权限预设切换（radio <-> party）及游客硬性安全边界（永不能加歌/切电台）
func TestPermissionPresetSwitchingAndGuestInvariants(t *testing.T) {
	env := newTestEnv(t)
	hostRes := env.createHostRoom(t, room.PresetRadio)
	roomID := hostRes.Snapshot.RoomID

	memberRes := env.joinMember(t, hostRes.Snapshot.Invite.InviteCode, "", "bob", "bob-pass", "192.168.1.40")
	guestRes := env.joinGuest(t, hostRes.Snapshot.Invite.InviteToken, "GuestOne", "198.51.100.40")

	// Switch to party preset
	pResp := env.doJSON(t, http.MethodPut, "/together/api/rooms/"+roomID+"/permissions", hostRes.SessionToken, "", map[string]any{
		"preset": "party",
	})
	if pResp.StatusCode != http.StatusOK {
		t.Fatalf("apply party preset failed: %d", pResp.StatusCode)
	}
	snap := decodeBody[room.RoomSnapshot](t, pResp)
	if snap.Permissions.Preset != room.PresetParty ||
		!snap.Permissions.Member.AddOwnTracks ||
		!snap.Permissions.Member.SwitchRadio ||
		!snap.Permissions.Guest.ControlPlayback ||
		snap.Permissions.Guest.AddOwnTracks ||
		snap.Permissions.Guest.SwitchRadio {
		t.Fatalf("unexpected party preset permissions: %+v", snap.Permissions)
	}

	// Now member can add tracks and control playback
	mAdd := env.doJSON(t, http.MethodPost, "/together/api/rooms/"+roomID+"/tracks", memberRes.SessionToken, "", map[string]any{
		"subsonicId": "bob-song-1",
		"title":      "Bob Track",
		"playNow":    true,
	})
	mAdd.Body.Close()
	if mAdd.StatusCode != http.StatusCreated {
		t.Fatalf("expected member add track 201 in party mode, got %d", mAdd.StatusCode)
	}

	// Guest can pause in party mode
	gPause := env.doJSON(t, http.MethodPost, "/together/api/rooms/"+roomID+"/playback", guestRes.SessionToken, "", map[string]any{
		"action": "pause",
	})
	gPause.Body.Close()
	if gPause.StatusCode != http.StatusOK {
		t.Fatalf("expected guest pause 200 in party mode, got %d", gPause.StatusCode)
	}

	// Guest STILL cannot add tracks or switch radio even in party mode -> 403
	gAdd := env.doJSON(t, http.MethodPost, "/together/api/rooms/"+roomID+"/tracks", guestRes.SessionToken, "", map[string]any{
		"subsonicId": "evil-song",
		"title":      "Guest Track",
	})
	gAdd.Body.Close()
	if gAdd.StatusCode != http.StatusForbidden {
		t.Fatalf("expected 403 when guest tries to add track, got %d", gAdd.StatusCode)
	}

	gRadio := env.doJSON(t, http.MethodPost, "/together/api/rooms/"+roomID+"/radio", guestRes.SessionToken, "", map[string]any{
		"sourceType":      "public_radio",
		"title":           "Radio",
		"publicStreamUrl": "https://stream.public-radio.example/live.mp3",
	})
	gRadio.Body.Close()
	if gRadio.StatusCode != http.StatusForbidden {
		t.Fatalf("expected 403 when guest tries to switch radio, got %d", gRadio.StatusCode)
	}

	// Even if host tries to set custom guest.addOwnTracks=true, invariant forces it false
	cResp := env.doJSON(t, http.MethodPut, "/together/api/rooms/"+roomID+"/permissions", hostRes.SessionToken, "", map[string]any{
		"guest": map[string]any{
			"controlPlayback": true,
			"addOwnTracks":    true,
			"switchRadio":     true,
		},
	})
	cSnap := decodeBody[room.RoomSnapshot](t, cResp)
	if cSnap.Permissions.Guest.AddOwnTracks || cSnap.Permissions.Guest.SwitchRadio {
		t.Fatalf("guest invariants violated: %+v", cSnap.Permissions.Guest)
	}

	// Switch back to radio preset -> guest pause must be rejected again (403)
	rResp := env.doJSON(t, http.MethodPut, "/together/api/rooms/"+roomID+"/permissions", hostRes.SessionToken, "", map[string]any{
		"preset": "radio",
	})
	rResp.Body.Close()
	if rResp.StatusCode != http.StatusOK {
		t.Fatalf("apply radio preset failed: %d", rResp.StatusCode)
	}
	gPause2 := env.doJSON(t, http.MethodPost, "/together/api/rooms/"+roomID+"/playback", guestRes.SessionToken, "", map[string]any{
		"action": "pause",
	})
	gPause2.Body.Close()
	if gPause2.StatusCode != http.StatusForbidden {
		t.Fatalf("expected 403 for guest pause after switching back to radio preset, got %d", gPause2.StatusCode)
	}
}

// 6. SSRF 防护（拦截 169.254.169.254 与内网地址）与公开电台直连下发
func TestPublicRadioSSRFProtection(t *testing.T) {
	env := newTestEnv(t)
	hostRes := env.createHostRoom(t, room.PresetParty)
	roomID := hostRes.Snapshot.RoomID

	blockedURLs := []string{
		"http://169.254.169.254/latest/meta-data/",
		"http://127.0.0.1:4533/rest/stream.view",
		"http://localhost:8787/healthz",
		"http://10.0.0.1/stream.mp3",
		"http://metadata.evil.example/live.mp3",
		"file:///etc/passwd",
	}
	for _, u := range blockedURLs {
		resp := env.doJSON(t, http.MethodPost, "/together/api/rooms/"+roomID+"/radio", hostRes.SessionToken, "", map[string]any{
			"sourceType":      "public_radio",
			"title":           "Blocked Radio",
			"publicStreamUrl": u,
		})
		resp.Body.Close()
		if resp.StatusCode != http.StatusBadRequest {
			t.Fatalf("expected 400 SSRF block for %q, got %d", u, resp.StatusCode)
		}
	}

	// Valid public radio URL succeeds and is delivered directly to guests (no proxy URL needed)
	okResp := env.doJSON(t, http.MethodPost, "/together/api/rooms/"+roomID+"/radio", hostRes.SessionToken, "", map[string]any{
		"sourceType":      "public_radio",
		"title":           "Chill FM",
		"publicStreamUrl": "https://stream.public-radio.example/live.mp3",
	})
	okResp.Body.Close()
	if okResp.StatusCode != http.StatusOK {
		t.Fatalf("expected 200 for valid public radio, got %d", okResp.StatusCode)
	}

	guestRes := env.joinGuest(t, hostRes.Snapshot.Invite.InviteToken, "RadioGuest", "198.51.100.90")
	cur := guestRes.Snapshot.Playback.CurrentTrack
	if cur == nil || cur.PublicStreamURL != "https://stream.public-radio.example/live.mp3" || cur.GuestStreamURL != "" {
		t.Fatalf("expected direct public radio URL without proxy, got %+v", cur)
	}
}

// 7. 加入失败限流防爆破（429）与房主转交限制（不能转交给游客）
func TestJoinRateLimitAndHostTransferRules(t *testing.T) {
	env := newTestEnv(t)
	hostRes := env.createHostRoom(t, room.PresetRadio)
	roomID := hostRes.Snapshot.RoomID

	// Trigger 5 failed joins from same IP -> 6th returns 429
	attackerIP := "203.0.113.99"
	for i := 0; i < 5; i++ {
		r := env.doJSON(t, http.MethodPost, "/together/api/rooms/join", "", attackerIP, map[string]any{
			"inviteToken": "wrong-token",
			"nickname":    "Brute",
		})
		r.Body.Close()
		if r.StatusCode != http.StatusUnauthorized {
			t.Fatalf("attempt %d: expected 401, got %d", i+1, r.StatusCode)
		}
	}
	r6 := env.doJSON(t, http.MethodPost, "/together/api/rooms/join", "", attackerIP, map[string]any{
		"inviteToken": "wrong-token",
		"nickname":    "Brute",
	})
	r6.Body.Close()
	if r6.StatusCode != http.StatusTooManyRequests {
		t.Fatalf("expected 429 after repeated join failures, got %d", r6.StatusCode)
	}

	// Host cannot transfer ownership to a guest
	guestRes := env.joinGuest(t, hostRes.Snapshot.Invite.InviteToken, "GuestX", "198.51.100.51")
	tGuest := env.doJSON(t, http.MethodPost, "/together/api/rooms/"+roomID+"/transfer-host", hostRes.SessionToken, "", map[string]any{
		"memberId": guestRes.Snapshot.Self.ID,
	})
	tGuest.Body.Close()
	if tGuest.StatusCode != http.StatusBadRequest {
		t.Fatalf("expected 400 transferring host to guest, got %d", tGuest.StatusCode)
	}

	// Host CAN transfer ownership to authenticated member
	memberRes := env.joinMember(t, hostRes.Snapshot.Invite.InviteCode, "", "bob", "bob-pass", "192.168.1.55")
	tMem := env.doJSON(t, http.MethodPost, "/together/api/rooms/"+roomID+"/transfer-host", hostRes.SessionToken, "", map[string]any{
		"memberId": memberRes.Snapshot.Self.ID,
	})
	tMem.Body.Close()
	if tMem.StatusCode != http.StatusOK {
		t.Fatalf("expected 200 transferring host to member, got %d", tMem.StatusCode)
	}
}

// 8. 支持 2 人上限、不限人数（0）以及 24h / 7d / permanent 长期有效期
func TestMaxMembersTwoUnlimitedAndPermanentTTL(t *testing.T) {
	env := newTestEnv(t)

	// 2-member room with permanent TTL
	resp := env.doJSON(t, http.MethodPost, "/together/api/rooms", "", "192.168.1.10", map[string]any{
		"name":       "Two Person Permanent",
		"nickname":   "Alice",
		"maxMembers": 2,
		"ttlMode":    "permanent",
		"preset":     "radio",
		"auth": map[string]any{
			"username": "alice",
			"password": "alice-pass",
		},
	})
	if resp.StatusCode != http.StatusCreated {
		raw, _ := io.ReadAll(resp.Body)
		t.Fatalf("expected 201 for 2-member permanent room, got %d: %s", resp.StatusCode, string(raw))
	}
	hostRes := decodeBody[room.JoinResult](t, resp)
	if hostRes.Snapshot.MaxMembers != 2 {
		t.Fatalf("expected maxMembers=2, got %d", hostRes.Snapshot.MaxMembers)
	}
	if hostRes.Snapshot.TTLMode != room.TTLPermanent || hostRes.Snapshot.ExpiresAtMs != 0 {
		t.Fatalf("expected permanent ttl with no expiry, got ttlMode=%s expiresAtMs=%d", hostRes.Snapshot.TTLMode, hostRes.Snapshot.ExpiresAtMs)
	}

	// Second member succeeds
	_ = env.joinGuest(t, hostRes.Snapshot.Invite.InviteToken, "Guest1", "198.51.100.10")

	// Third member is rejected with 409 Room Full
	fullResp := env.doJSON(t, http.MethodPost, "/together/api/rooms/join", "", "198.51.100.11", map[string]any{
		"inviteToken": hostRes.Snapshot.Invite.InviteToken,
		"nickname":    "Guest2",
	})
	fullResp.Body.Close()
	if fullResp.StatusCode != http.StatusConflict {
		t.Fatalf("expected 409 when 2-member room is full, got %d", fullResp.StatusCode)
	}

	// Unlimited members (0) + 24h & 7d TTLs
	for _, ttl := range []string{"24h", "7d"} {
		r := env.doJSON(t, http.MethodPost, "/together/api/rooms", "", "192.168.1.10", map[string]any{
			"name":       "Unlimited " + ttl,
			"nickname":   "Alice",
			"maxMembers": 0,
			"ttlMode":    ttl,
			"preset":     "party",
			"auth": map[string]any{
				"username": "alice",
				"password": "alice-pass",
			},
		})
		if r.StatusCode != http.StatusCreated {
			raw, _ := io.ReadAll(r.Body)
			t.Fatalf("expected 201 for unlimited %s room, got %d: %s", ttl, r.StatusCode, string(raw))
		}
		res := decodeBody[room.JoinResult](t, r)
		if res.Snapshot.MaxMembers != 0 {
			t.Fatalf("expected maxMembers=0 (unlimited), got %d", res.Snapshot.MaxMembers)
		}
		if res.Snapshot.ExpiresAtMs <= 0 {
			t.Fatalf("expected positive expiresAtMs for ttl=%s, got %d", ttl, res.Snapshot.ExpiresAtMs)
		}
	}
}

func TestXFFRightmostUntrustedHopPreventsSpoofing(t *testing.T) {
	env := newTestEnv(t)

	// Attacker spoofs leftmost XFF=192.168.1.50 (LAN) while reverse proxy appends real public IP 198.51.100.77.
	resp := env.doJSON(t, http.MethodPost, "/together/api/rooms", "", "192.168.1.50, 198.51.100.77", map[string]any{
		"name":     "XFF Spoof Room",
		"nickname": "Alice",
		"auth": map[string]any{
			"username": "alice",
			"password": "alice-pass",
		},
	})
	if resp.StatusCode != http.StatusCreated {
		raw, _ := io.ReadAll(resp.Body)
		t.Fatalf("expected 201, got %d: %s", resp.StatusCode, string(raw))
	}
	res := decodeBody[room.JoinResult](t, resp)
	if res.Snapshot.Self.Network != room.NetworkPublic {
		t.Fatalf("expected public network from rightmost untrusted hop, got %s", res.Snapshot.Self.Network)
	}

	// Rotating forged leftmost XFF must NOT bypass per-IP rate limiting for the same real IP 198.51.100.88.
	for i := 0; i < 5; i++ {
		spoofed := "10.0.0." + strconv.Itoa(i+1) + ", 198.51.100.88"
		r := env.doJSON(t, http.MethodPost, "/together/api/rooms/join", "", spoofed, map[string]any{
			"inviteToken": "invalid-token",
			"nickname":    "Attacker",
		})
		r.Body.Close()
		if r.StatusCode != http.StatusNotFound && r.StatusCode != http.StatusBadRequest && r.StatusCode != http.StatusUnauthorized {
			t.Fatalf("attempt %d: unexpected status %d", i, r.StatusCode)
		}
	}
	blocked := env.doJSON(t, http.MethodPost, "/together/api/rooms/join", "", "10.0.0.99, 198.51.100.88", map[string]any{
		"inviteToken": "invalid-token",
		"nickname":    "Attacker",
	})
	blocked.Body.Close()
	if blocked.StatusCode != http.StatusTooManyRequests {
		t.Fatalf("expected 429 after 5 failures from same real IP despite spoofed leftmost XFF, got %d", blocked.StatusCode)
	}
}

func TestTwoMemberRoomReconnectDoesNotEvictActiveMember(t *testing.T) {
	env := newTestEnv(t)

	resp := env.doJSON(t, http.MethodPost, "/together/api/rooms", "", "192.168.1.10", map[string]any{
		"name":       "Two Member Reconnect",
		"nickname":   "Alice",
		"maxMembers": 2,
		"auth": map[string]any{
			"username": "alice",
			"password": "alice-pass",
		},
	})
	if resp.StatusCode != http.StatusCreated {
		t.Fatalf("expected 201, got %d", resp.StatusCode)
	}
	hostRes := decodeBody[room.JoinResult](t, resp)
	guestRes := env.joinGuest(t, hostRes.Snapshot.Invite.InviteToken, "Guest1", "198.51.100.10")

	wsURL := "ws" + strings.TrimPrefix(env.ts.URL, "http") + "/together/ws"
	hdr := http.Header{"Authorization": []string{"Bearer " + guestRes.SessionToken}}
	c1, _, err := websocket.DefaultDialer.Dial(wsURL, hdr)
	if err != nil {
		t.Fatalf("first ws dial failed: %v", err)
	}
	// Reconnect with c2 while c1 is still closing; c1's defer must NOT mark Guest1 offline.
	c2, _, err := websocket.DefaultDialer.Dial(wsURL, hdr)
	if err != nil {
		c1.Close()
		t.Fatalf("second ws dial failed: %v", err)
	}
	defer c2.Close()
	c1.Close()
	time.Sleep(80 * time.Millisecond)

	// A third joiner must be rejected with 409 Conflict instead of evicting Guest1.
	third := env.doJSON(t, http.MethodPost, "/together/api/rooms/join", "", "198.51.100.11", map[string]any{
		"inviteToken": hostRes.Snapshot.Invite.InviteToken,
		"nickname":    "Guest2",
	})
	third.Body.Close()
	if third.StatusCode != http.StatusConflict {
		t.Fatalf("expected 409 Conflict when reconnected Guest1 is active, got %d", third.StatusCode)
	}
}

func TestCreateRoomRateLimitAndMaxRoomsCap(t *testing.T) {
	secret := []byte("0123456789abcdef0123456789abcdef")
	cfg := config.Config{
		ListenAddr:        "127.0.0.1:0",
		BasePath:          "/together",
		HMACSecret:        secret,
		SignedURLTTL:      5 * time.Minute,
		DefaultMaxMembers: 8,
		MaxAllowedMembers: 16,
		MaxRooms:          2,
		TrustProxyHeaders: true,
		JoinFailLimit:     3,
		JoinFailWindow:    time.Minute,
		CreateRoomLimit:   2,
		CreateRoomWindow:  time.Minute,
		MaxBodyBytes:      64 * 1024,
		MaxWSMessageBytes: 64 * 1024,
	}
	signer := security.NewMediaSigner(secret)
	mgr := room.NewManager(room.ManagerOptions{
		Signer:            signer,
		SignedURLTTL:      cfg.SignedURLTTL,
		DefaultMaxMembers: cfg.DefaultMaxMembers,
		MaxAllowedMembers: cfg.MaxAllowedMembers,
		MaxRooms:          cfg.MaxRooms,
		BasePath:          cfg.BasePath,
	})
	sub := &fakeSubsonic{validUsers: map[string]string{"alice": "alice-pass"}}
	srv := server.New(cfg, mgr, sub, sub, signer)
	ts := httptest.NewServer(srv)
	t.Cleanup(ts.Close)
	env := &testEnv{srv: srv, ts: ts, signer: signer}

	// Failed auth attempts on POST /api/rooms must trigger 429 rate limiting.
	for i := 0; i < 3; i++ {
		r := env.doJSON(t, http.MethodPost, "/together/api/rooms", "", "198.51.100.50", map[string]any{
			"name":     "Bad Auth",
			"nickname": "Mallory",
			"auth":     map[string]any{"username": "alice", "password": "wrong"},
		})
		r.Body.Close()
		if r.StatusCode != http.StatusUnauthorized {
			t.Fatalf("attempt %d: expected 401, got %d", i, r.StatusCode)
		}
	}
	blocked := env.doJSON(t, http.MethodPost, "/together/api/rooms", "", "198.51.100.50", map[string]any{
		"name":     "Bad Auth Blocked",
		"nickname": "Mallory",
		"auth":     map[string]any{"username": "alice", "password": "wrong"},
	})
	blocked.Body.Close()
	if blocked.StatusCode != http.StatusTooManyRequests {
		t.Fatalf("expected 429 on repeated createRoom auth failures, got %d", blocked.StatusCode)
	}

	// Global MaxRooms=2 cap must reject the 3rd room across distinct IPs with 503.
	for i, ip := range []string{"198.51.100.61", "198.51.100.62"} {
		r := env.doJSON(t, http.MethodPost, "/together/api/rooms", "", ip, map[string]any{
			"name":     "Room " + strconv.Itoa(i+1),
			"nickname": "Alice",
			"auth":     map[string]any{"username": "alice", "password": "alice-pass"},
		})
		r.Body.Close()
		if r.StatusCode != http.StatusCreated {
			t.Fatalf("room %d: expected 201, got %d", i+1, r.StatusCode)
		}
	}
	capped := env.doJSON(t, http.MethodPost, "/together/api/rooms", "", "198.51.100.63", map[string]any{
		"name":     "Room 3 Over Cap",
		"nickname": "Alice",
		"auth":     map[string]any{"username": "alice", "password": "alice-pass"},
	})
	capped.Body.Close()
	if capped.StatusCode != http.StatusServiceUnavailable {
		t.Fatalf("expected 503 when MaxRooms cap is reached, got %d", capped.StatusCode)
	}
}
