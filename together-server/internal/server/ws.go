package server

import (
	"encoding/json"
	"errors"
	"net/http"
	"net/url"
	"strings"
	"sync"
	"time"

	"github.com/aurora-music/together-server/internal/room"
	"github.com/gorilla/websocket"
)

const (
	wsWriteWait  = 10 * time.Second
	wsPongWait   = 60 * time.Second
	wsPingPeriod = 25 * time.Second
)

type wsClient struct {
	roomID   string
	memberID string
	conn     *websocket.Conn
	send     chan []byte
	mu       sync.Mutex
	closed   bool
}

func (c *wsClient) enqueue(msg []byte) {
	c.mu.Lock()
	if c.closed {
		c.mu.Unlock()
		return
	}
	select {
	case c.send <- msg:
		c.mu.Unlock()
	default:
		// Drop slow client to keep server memory bounded.
		c.closed = true
		close(c.send)
		c.mu.Unlock()
		_ = c.conn.Close()
	}
}

func (c *wsClient) close() {
	c.mu.Lock()
	if c.closed {
		c.mu.Unlock()
		return
	}
	c.closed = true
	close(c.send)
	c.mu.Unlock()
	_ = c.conn.Close()
}

// Hub manages active WebSocket connections per room and member.
type Hub struct {
	mu    sync.RWMutex
	rooms map[string]map[string]*wsClient
}

func NewHub() *Hub {
	return &Hub{
		rooms: make(map[string]map[string]*wsClient),
	}
}

func (h *Hub) Register(c *wsClient) {
	h.mu.Lock()
	defer h.mu.Unlock()
	if h.rooms[c.roomID] == nil {
		h.rooms[c.roomID] = make(map[string]*wsClient)
	}
	if prev, exists := h.rooms[c.roomID][c.memberID]; exists {
		prev.close()
	}
	h.rooms[c.roomID][c.memberID] = c
}

func (h *Hub) Unregister(c *wsClient) bool {
	h.mu.Lock()
	defer h.mu.Unlock()
	if members, ok := h.rooms[c.roomID]; ok {
		if cur, exists := members[c.memberID]; exists && cur == c {
			delete(members, c.memberID)
			if len(members) == 0 {
				delete(h.rooms, c.roomID)
			}
			return true
		}
	}
	return false
}

func (h *Hub) SendToMember(roomID, memberID string, payload []byte) {
	h.mu.RLock()
	var c *wsClient
	if members, ok := h.rooms[roomID]; ok {
		c = members[memberID]
	}
	h.mu.RUnlock()
	if c != nil {
		c.enqueue(payload)
	}
}

func (h *Hub) BroadcastRaw(roomID string, payload []byte) {
	h.mu.RLock()
	var targets []*wsClient
	if members, ok := h.rooms[roomID]; ok {
		targets = make([]*wsClient, 0, len(members))
		for _, c := range members {
			targets = append(targets, c)
		}
	}
	h.mu.RUnlock()
	for _, c := range targets {
		c.enqueue(payload)
	}
}

func (h *Hub) CloseMember(roomID, memberID, reason string) {
	h.mu.Lock()
	var c *wsClient
	if members, ok := h.rooms[roomID]; ok {
		c = members[memberID]
		delete(members, memberID)
		if len(members) == 0 {
			delete(h.rooms, roomID)
		}
	}
	h.mu.Unlock()

	if c != nil {
		if msg, err := json.Marshal(wsServerMessage{Type: "closed", Message: reason}); err == nil {
			c.enqueue(msg)
		}
		c.close()
	}
}

func (h *Hub) CloseRoom(roomID, reason string) {
	h.mu.Lock()
	members := h.rooms[roomID]
	delete(h.rooms, roomID)
	h.mu.Unlock()

	msg, _ := json.Marshal(wsServerMessage{Type: "closed", Message: reason})
	for _, c := range members {
		if len(msg) > 0 {
			c.enqueue(msg)
		}
		c.close()
	}
}

type wsClientMessage struct {
	Type            string                `json:"type"`
	ClientSentMs    int64                 `json:"clientSentMs,omitempty"`
	PositionMs      *int64                `json:"positionMs,omitempty"`
	Index           *int                  `json:"index,omitempty"`
	SubsonicID      string                `json:"subsonicId,omitempty"`
	CoverArtID      string                `json:"coverArtId,omitempty"`
	Title           string                `json:"title,omitempty"`
	Artist          string                `json:"artist,omitempty"`
	Album           string                `json:"album,omitempty"`
	DurationMs      int64                 `json:"durationMs,omitempty"`
	PlayNow         bool                  `json:"playNow,omitempty"`
	SourceType      room.SourceType       `json:"sourceType,omitempty"`
	PublicStreamURL string                `json:"publicStreamUrl,omitempty"`
	Preset          room.PresetName       `json:"preset,omitempty"`
	MemberPerms     *room.RolePermissions `json:"member,omitempty"`
	GuestPerms      *room.RolePermissions `json:"guest,omitempty"`
	MemberID        string                `json:"memberId,omitempty"`
	Text            string                `json:"text,omitempty"`
}

type wsServerMessage struct {
	Type         string             `json:"type"`
	Code         string             `json:"code,omitempty"`
	Message      string             `json:"message,omitempty"`
	ClientSentMs int64              `json:"clientSentMs,omitempty"`
	ServerNowMs  int64              `json:"serverNowMs,omitempty"`
	Snapshot     *room.RoomSnapshot `json:"snapshot,omitempty"`
	From         *room.MemberView   `json:"from,omitempty"`
	Text         string             `json:"text,omitempty"`
}

func (s *Server) checkWSOrigin(r *http.Request) bool {
	origin := strings.TrimRight(strings.TrimSpace(r.Header.Get("Origin")), "/")
	if origin == "" {
		// Native desktop/mobile apps do not send a browser Origin header.
		return true
	}
	if len(s.cfg.AllowedOrigins) > 0 {
		for _, allowed := range s.cfg.AllowedOrigins {
			if strings.EqualFold(origin, allowed) {
				return true
			}
		}
		return false
	}
	u, err := url.Parse(origin)
	if err != nil {
		return false
	}
	return strings.EqualFold(u.Host, r.Host)
}

func (s *Server) handleWebSocket(w http.ResponseWriter, r *http.Request) {
	sessionTok := extractBearerToken(r)
	if sessionTok == "" {
		sessionTok = strings.TrimSpace(r.URL.Query().Get("session"))
	}
	roomID, memberID, _, ok := s.rooms.ResolveSession(sessionTok)
	if !ok {
		writeError(w, http.StatusUnauthorized, "unauthorized", "invalid or expired session")
		return
	}

	upgrader := websocket.Upgrader{
		ReadBufferSize:  4096,
		WriteBufferSize: 4096,
		CheckOrigin:     s.checkWSOrigin,
	}
	conn, err := upgrader.Upgrade(w, r, nil)
	if err != nil {
		return
	}

	client := &wsClient{
		roomID:   roomID,
		memberID: memberID,
		conn:     conn,
		send:     make(chan []byte, 64),
	}

	s.hub.Register(client)
	s.rooms.SetMemberOnline(roomID, memberID, true)
	s.broadcastRoom(roomID)

	go s.wsWriteLoop(client)
	s.wsReadLoop(client)
}

func (s *Server) wsWriteLoop(c *wsClient) {
	ticker := time.NewTicker(wsPingPeriod)
	defer func() {
		ticker.Stop()
		c.close()
	}()

	for {
		select {
		case msg, ok := <-c.send:
			_ = c.conn.SetWriteDeadline(time.Now().Add(wsWriteWait))
			if !ok {
				_ = c.conn.WriteMessage(websocket.CloseMessage, []byte{})
				return
			}
			if err := c.conn.WriteMessage(websocket.TextMessage, msg); err != nil {
				return
			}
		case <-ticker.C:
			_ = c.conn.SetWriteDeadline(time.Now().Add(wsWriteWait))
			if err := c.conn.WriteMessage(websocket.PingMessage, nil); err != nil {
				return
			}
		}
	}
}

func (s *Server) wsReadLoop(c *wsClient) {
	defer func() {
		wasActive := s.hub.Unregister(c)
		c.close()
		if wasActive && s.rooms.SetMemberOnline(c.roomID, c.memberID, false) {
			s.broadcastRoom(c.roomID)
		}
	}()

	c.conn.SetReadLimit(s.cfg.MaxWSMessageBytes)
	_ = c.conn.SetReadDeadline(time.Now().Add(wsPongWait))
	c.conn.SetPongHandler(func(string) error {
		return c.conn.SetReadDeadline(time.Now().Add(wsPongWait))
	})

	for {
		_, data, err := c.conn.ReadMessage()
		if err != nil {
			return
		}
		var msg wsClientMessage
		if err := json.Unmarshal(data, &msg); err != nil {
			s.sendWSError(c, "bad_request", "invalid JSON message")
			continue
		}
		s.handleWSMessage(c, msg)
	}
}

func (s *Server) handleWSMessage(c *wsClient, msg wsClientMessage) {
	switch msg.Type {
	case "ping":
		resp, _ := json.Marshal(wsServerMessage{
			Type:         "pong",
			ClientSentMs: msg.ClientSentMs,
			ServerNowMs:  time.Now().UnixMilli(),
		})
		c.enqueue(resp)

	case "play", "pause", "seek":
		if err := s.rooms.ControlPlayback(c.roomID, c.memberID, msg.Type, msg.PositionMs); err != nil {
			s.sendWSError(c, wsErrorCode(err), err.Error())
			return
		}
		s.broadcastRoom(c.roomID)

	case "next", "prev":
		if err := s.rooms.SkipTrack(c.roomID, c.memberID, msg.Type, nil); err != nil {
			s.sendWSError(c, wsErrorCode(err), err.Error())
			return
		}
		s.broadcastRoom(c.roomID)

	case "select_track":
		if err := s.rooms.SkipTrack(c.roomID, c.memberID, "index", msg.Index); err != nil {
			s.sendWSError(c, wsErrorCode(err), err.Error())
			return
		}
		s.broadcastRoom(c.roomID)

	case "add_track":
		_, err := s.rooms.AddOwnTrack(c.roomID, c.memberID, room.AddTrackInput{
			SubsonicID: msg.SubsonicID,
			CoverArtID: msg.CoverArtID,
			Title:      msg.Title,
			Artist:     msg.Artist,
			Album:      msg.Album,
			DurationMs: msg.DurationMs,
			PlayNow:    msg.PlayNow,
		})
		if err != nil {
			s.sendWSError(c, wsErrorCode(err), err.Error())
			return
		}
		s.broadcastRoom(c.roomID)

	case "remove_track":
		if msg.Index == nil {
			s.sendWSError(c, "bad_request", "missing track index")
			return
		}
		if err := s.rooms.RemoveQueueTrack(c.roomID, c.memberID, *msg.Index); err != nil {
			s.sendWSError(c, wsErrorCode(err), err.Error())
			return
		}
		s.broadcastRoom(c.roomID)

	case "switch_radio":
		_, err := s.rooms.SwitchRadio(c.roomID, c.memberID, room.SwitchRadioInput{
			SourceType:      msg.SourceType,
			Title:           msg.Title,
			SubsonicID:      msg.SubsonicID,
			CoverArtID:      msg.CoverArtID,
			PublicStreamURL: msg.PublicStreamURL,
		})
		if err != nil {
			s.sendWSError(c, wsErrorCode(err), err.Error())
			return
		}
		s.broadcastRoom(c.roomID)

	case "set_permissions":
		if msg.Preset != "" && msg.Preset != room.PresetCustom && msg.MemberPerms == nil && msg.GuestPerms == nil {
			if err := s.rooms.ApplyPreset(c.roomID, c.memberID, msg.Preset); err != nil {
				s.sendWSError(c, wsErrorCode(err), err.Error())
				return
			}
			s.broadcastRoom(c.roomID)
			return
		}
		snap, err := s.rooms.GetSnapshot(c.roomID, c.memberID)
		if err != nil {
			s.sendWSError(c, wsErrorCode(err), err.Error())
			return
		}
		perms := snap.Permissions
		if msg.MemberPerms != nil {
			perms.Member = *msg.MemberPerms
		}
		if msg.GuestPerms != nil {
			perms.Guest = *msg.GuestPerms
		}
		perms.Preset = room.PresetCustom
		if err := s.rooms.UpdatePermissions(c.roomID, c.memberID, perms); err != nil {
			s.sendWSError(c, wsErrorCode(err), err.Error())
			return
		}
		s.broadcastRoom(c.roomID)

	case "reset_invite":
		if _, err := s.rooms.ResetInvite(c.roomID, c.memberID); err != nil {
			s.sendWSError(c, wsErrorCode(err), err.Error())
			return
		}
		s.broadcastRoom(c.roomID)

	case "kick":
		if err := s.rooms.KickMember(c.roomID, c.memberID, msg.MemberID); err != nil {
			s.sendWSError(c, wsErrorCode(err), err.Error())
			return
		}
		s.broadcastRoom(c.roomID)

	case "transfer_host":
		if err := s.rooms.TransferHost(c.roomID, c.memberID, msg.MemberID); err != nil {
			s.sendWSError(c, wsErrorCode(err), err.Error())
			return
		}
		s.broadcastRoom(c.roomID)

	case "dissolve":
		if err := s.rooms.DissolveRoom(c.roomID, c.memberID); err != nil {
			s.sendWSError(c, wsErrorCode(err), err.Error())
			return
		}

	case "reaction":
		sender, text, err := s.rooms.ValidateReaction(c.roomID, c.memberID, msg.Text)
		if err != nil {
			s.sendWSError(c, wsErrorCode(err), err.Error())
			return
		}
		payload, _ := json.Marshal(wsServerMessage{
			Type:        "reaction",
			From:        &sender,
			Text:        text,
			ServerNowMs: time.Now().UnixMilli(),
		})
		s.hub.BroadcastRaw(c.roomID, payload)

	default:
		s.sendWSError(c, "bad_request", "unknown message type")
	}
}

func (s *Server) sendWSError(c *wsClient, code, message string) {
	payload, _ := json.Marshal(wsServerMessage{
		Type:    "error",
		Code:    code,
		Message: message,
	})
	c.enqueue(payload)
}

func wsErrorCode(err error) string {
	if errors.Is(err, room.ErrForbidden) || errors.Is(err, room.ErrGuestTrackForbidden) {
		return "forbidden"
	}
	return "bad_request"
}
