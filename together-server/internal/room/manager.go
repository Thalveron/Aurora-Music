package room

import (
	"context"
	"fmt"
	"net"
	"net/url"
	"strconv"
	"strings"
	"sync"
	"time"

	"github.com/aurora-music/together-server/internal/security"
	"github.com/aurora-music/together-server/internal/subsonic"
)

type memberRecord struct {
	ID               string
	Nickname         string
	Role             Role
	Network          NetworkType
	Online           bool
	OfflineSince     time.Time
	JoinedAtMs       int64
	SessionToken     string
	SubsonicUsername string
	// Optional in-memory credentials for track-owner fallback if no dedicated proxy account exists.
	ephemeralCreds *subsonic.Credentials
}

func (m *memberRecord) view() MemberView {
	return MemberView{
		ID:         m.ID,
		Nickname:   m.Nickname,
		Role:       m.Role,
		Network:    m.Network,
		Online:     m.Online,
		JoinedAtMs: m.JoinedAtMs,
	}
}

type roomRecord struct {
	ID           string
	Name         string
	HostMemberID string
	MaxMembers   int
	TTLMode      TTLMode
	ExpiresAt    time.Time
	InviteCode   string
	InviteToken  string
	InviteEpoch  uint64
	Permissions  RoomPermissions
	Playback     PlaybackState
	Queue        []Track
	Members      map[string]*memberRecord
	MemberOrder  []string
}

type sessionIndex struct {
	RoomID   string
	MemberID string
}

// Manager manages all active Together rooms, sessions, permissions, and lifecycle.
type Manager struct {
	mu                sync.RWMutex
	rooms             map[string]*roomRecord
	codeToRoom        map[string]string
	tokenToRoom       map[string]string
	sessions          map[string]sessionIndex
	signer            *security.MediaSigner
	signedURLTTL      time.Duration
	defaultMaxMembers int
	maxAllowedMembers int
	maxRooms          int
	basePath          string
	publicURL         string
	lookupIP          func(string) ([]net.IP, error)
	nowFunc           func() time.Time
	onRoomDissolved   func(roomID string)
	onMemberRemoved   func(roomID, memberID, reason string)
}

type ManagerOptions struct {
	Signer            *security.MediaSigner
	SignedURLTTL      time.Duration
	DefaultMaxMembers int
	MaxAllowedMembers int
	MaxRooms          int
	BasePath          string
	PublicURL         string
	LookupIP          func(string) ([]net.IP, error)
}

func NewManager(opts ManagerOptions) *Manager {
	if opts.SignedURLTTL <= 0 {
		opts.SignedURLTTL = 5 * time.Minute
	}
	if opts.DefaultMaxMembers <= 0 {
		opts.DefaultMaxMembers = 8
	}
	if opts.MaxAllowedMembers < opts.DefaultMaxMembers {
		opts.MaxAllowedMembers = 32
	}
	if opts.MaxRooms <= 0 {
		opts.MaxRooms = 500
	}
	return &Manager{
		rooms:             make(map[string]*roomRecord),
		codeToRoom:        make(map[string]string),
		tokenToRoom:       make(map[string]string),
		sessions:          make(map[string]sessionIndex),
		signer:            opts.Signer,
		signedURLTTL:      opts.SignedURLTTL,
		defaultMaxMembers: opts.DefaultMaxMembers,
		maxAllowedMembers: opts.MaxAllowedMembers,
		maxRooms:          opts.MaxRooms,
		basePath:          strings.TrimRight(opts.BasePath, "/"),
		publicURL:         strings.TrimRight(opts.PublicURL, "/"),
		lookupIP:          opts.LookupIP,
		nowFunc:           time.Now,
	}
}

func (m *Manager) SetHooks(onDissolved func(roomID string), onMemberRemoved func(roomID, memberID, reason string)) {
	m.mu.Lock()
	defer m.mu.Unlock()
	m.onRoomDissolved = onDissolved
	m.onMemberRemoved = onMemberRemoved
}

// StartReaper periodically dissolves rooms whose TTL has expired.
func (m *Manager) StartReaper(ctx context.Context) {
	ticker := time.NewTicker(30 * time.Second)
	go func() {
		defer ticker.Stop()
		for {
			select {
			case <-ctx.Done():
				return
			case <-ticker.C:
				m.ReapExpired()
			}
		}
	}()
}

// ReapExpired removes all expired rooms and offline ghost members, and notifies listeners.
func (m *Manager) ReapExpired() {
	now := m.nowFunc()
	var expired []string
	type evictedGhost struct {
		roomID   string
		memberID string
	}
	var evicted []evictedGhost

	m.mu.Lock()
	for id, r := range m.rooms {
		if !r.ExpiresAt.IsZero() && now.After(r.ExpiresAt) {
			expired = append(expired, id)
			m.deleteRoomLocked(r)
			continue
		}
		for _, mid := range m.pruneOfflineGhostsLocked(r, now) {
			evicted = append(evicted, evictedGhost{roomID: id, memberID: mid})
		}
	}
	dissolvedHook := m.onRoomDissolved
	removedHook := m.onMemberRemoved
	m.mu.Unlock()

	if dissolvedHook != nil {
		for _, id := range expired {
			dissolvedHook(id)
		}
	}
	if removedHook != nil {
		for _, g := range evicted {
			removedHook(g.roomID, g.memberID, "offline_timeout")
		}
	}
}

type CreateRoomInput struct {
	Name             string
	HostNickname     string
	SubsonicUsername string
	EphemeralCreds   *subsonic.Credentials
	MaxMembers       int
	UnlimitedMembers bool
	TTLMode          TTLMode
	Preset           PresetName
	Network          NetworkType
}

type JoinResult struct {
	SessionToken string       `json:"sessionToken"`
	Snapshot     RoomSnapshot `json:"snapshot"`
}

func (m *Manager) CreateRoom(in CreateRoomInput) (*JoinResult, error) {
	roomName, err := security.SanitizeRoomName(in.Name)
	if err != nil {
		return nil, err
	}
	nick, err := security.SanitizeNickname(in.HostNickname)
	if err != nil {
		return nil, err
	}
	now := m.nowFunc()
	expiresAt, err := parseTTL(in.TTLMode, now)
	if err != nil {
		return nil, err
	}
	ttlMode := in.TTLMode
	if ttlMode == "" {
		ttlMode = TTLDissolve
	}

	maxMembers := in.MaxMembers
	if in.UnlimitedMembers {
		maxMembers = 0
	} else {
		if maxMembers <= 0 {
			maxMembers = m.defaultMaxMembers
		}
		if maxMembers < 2 {
			maxMembers = 2
		}
		if maxMembers > m.maxAllowedMembers {
			maxMembers = m.maxAllowedMembers
		}
	}

	perms := RadioPreset()
	if in.Preset == PresetParty {
		perms = PartyPreset()
	}
	perms.EnforceInvariants()

	m.mu.Lock()
	defer m.mu.Unlock()

	if m.maxRooms > 0 && len(m.rooms) >= m.maxRooms {
		return nil, ErrMaxRoomsReached
	}

	roomID := security.RandomID("rm_", 8)
	inviteCode := m.generateUniqueCodeLocked()
	inviteToken := security.RandomToken(32)
	memberID := security.RandomID("mb_", 8)
	sessionToken := security.RandomToken(32)

	var credsCopy *subsonic.Credentials
	if in.EphemeralCreds != nil && in.EphemeralCreds.Valid() {
		credsCopy = in.EphemeralCreds.Clone()
	}

	host := &memberRecord{
		ID:               memberID,
		Nickname:         nick,
		Role:             RoleHost,
		Network:          normalizeNetwork(in.Network),
		Online:           false,
		JoinedAtMs:       now.UnixMilli(),
		SessionToken:     sessionToken,
		SubsonicUsername: in.SubsonicUsername,
		ephemeralCreds:   credsCopy,
	}

	r := &roomRecord{
		ID:           roomID,
		Name:         roomName,
		HostMemberID: memberID,
		MaxMembers:   maxMembers,
		TTLMode:      ttlMode,
		ExpiresAt:    expiresAt,
		InviteCode:   inviteCode,
		InviteToken:  inviteToken,
		InviteEpoch:  1,
		Permissions:  perms,
		Playback: PlaybackState{
			CurrentIndex: -1,
			UpdatedAtMs:  now.UnixMilli(),
			ServerNowMs:  now.UnixMilli(),
		},
		Members:     map[string]*memberRecord{memberID: host},
		MemberOrder: []string{memberID},
	}

	m.rooms[roomID] = r
	m.codeToRoom[inviteCode] = roomID
	m.tokenToRoom[inviteToken] = roomID
	m.sessions[sessionToken] = sessionIndex{RoomID: roomID, MemberID: memberID}

	return &JoinResult{
		SessionToken: sessionToken,
		Snapshot:     m.buildSnapshotLocked(r, host, now),
	}, nil
}

type JoinRoomInput struct {
	InviteCode       string
	InviteToken      string
	Nickname         string
	Role             Role
	SubsonicUsername string
	EphemeralCreds   *subsonic.Credentials
	Network          NetworkType
}

func (m *Manager) JoinRoom(in JoinRoomInput) (*JoinResult, error) {
	if in.Role == RoleGuest && strings.TrimSpace(in.InviteToken) == "" {
		return nil, ErrGuestRequiresToken
	}
	nick, err := security.SanitizeNickname(in.Nickname)
	if err != nil {
		return nil, err
	}

	now := m.nowFunc()

	var evictedRoomID string
	var evictedIDs []string
	var removedHook func(string, string, string)
	defer func() {
		if removedHook != nil && evictedRoomID != "" {
			for _, id := range evictedIDs {
				removedHook(evictedRoomID, id, "evicted")
			}
		}
	}()

	m.mu.Lock()
	defer m.mu.Unlock()

	var roomID string
	if tok := strings.TrimSpace(in.InviteToken); tok != "" {
		id, ok := m.tokenToRoom[tok]
		if !ok {
			return nil, ErrInvalidInvite
		}
		roomID = id
	} else if code := strings.ToUpper(strings.TrimSpace(in.InviteCode)); code != "" {
		if in.Role == RoleGuest {
			return nil, ErrGuestRequiresToken
		}
		id, ok := m.codeToRoom[code]
		if !ok {
			return nil, ErrInvalidInvite
		}
		roomID = id
	} else {
		return nil, ErrInvalidInvite
	}

	r, ok := m.rooms[roomID]
	if !ok {
		return nil, ErrRoomNotFound
	}
	if !r.ExpiresAt.IsZero() && now.After(r.ExpiresAt) {
		m.deleteRoomLocked(r)
		return nil, ErrRoomNotFound
	}
	evictedRoomID = r.ID
	removedHook = m.onMemberRemoved

	// Evict offline non-host ghost members past 3-minute grace period before enforcing MaxMembers.
	evictedIDs = append(evictedIDs, m.pruneOfflineGhostsLocked(r, now)...)
	if r.MaxMembers > 0 && len(r.Members) >= r.MaxMembers {
		// Only evict genuinely stale offline non-host members when the room is full:
		// - freshly joined members get pendingConnectGrace to complete their /ws handshake;
		// - disconnected members get fullRoomOfflineGrace to reconnect without being kicked.
		const pendingConnectGrace = 15 * time.Second
		const fullRoomOfflineGrace = 15 * time.Second
		var oldestGhost *memberRecord
		var oldestAt time.Time
		for _, existing := range r.Members {
			if existing.ID == r.HostMemberID || existing.Online {
				continue
			}
			var staleAt time.Time
			if !existing.OfflineSince.IsZero() {
				if now.Sub(existing.OfflineSince) < fullRoomOfflineGrace {
					continue
				}
				staleAt = existing.OfflineSince
			} else {
				joinedAt := time.UnixMilli(existing.JoinedAtMs)
				if now.Sub(joinedAt) < pendingConnectGrace {
					continue
				}
				staleAt = joinedAt
			}
			if oldestGhost == nil || staleAt.Before(oldestAt) {
				oldestGhost = existing
				oldestAt = staleAt
			}
		}
		if oldestGhost != nil {
			m.removeMemberLocked(r, oldestGhost)
			evictedIDs = append(evictedIDs, oldestGhost.ID)
		}
	}
	if r.MaxMembers > 0 && len(r.Members) >= r.MaxMembers {
		return nil, ErrRoomFull
	}

	role := RoleGuest
	if in.Role == RoleMember {
		role = RoleMember
	}

	var credsCopy *subsonic.Credentials
	if role == RoleMember && in.EphemeralCreds != nil && in.EphemeralCreds.Valid() {
		credsCopy = in.EphemeralCreds.Clone()
	}

	memberID := security.RandomID("mb_", 8)
	sessionToken := security.RandomToken(32)
	rec := &memberRecord{
		ID:               memberID,
		Nickname:         nick,
		Role:             role,
		Network:          normalizeNetwork(in.Network),
		Online:           false,
		JoinedAtMs:       now.UnixMilli(),
		SessionToken:     sessionToken,
		SubsonicUsername: in.SubsonicUsername,
		ephemeralCreds:   credsCopy,
	}

	r.Members[memberID] = rec
	r.MemberOrder = append(r.MemberOrder, memberID)
	m.sessions[sessionToken] = sessionIndex{RoomID: r.ID, MemberID: memberID}

	return &JoinResult{
		SessionToken: sessionToken,
		Snapshot:     m.buildSnapshotLocked(r, rec, now),
	}, nil
}

// ResolveSession maps a session token to (roomID, memberID, role).
func (m *Manager) ResolveSession(sessionToken string) (string, string, Role, bool) {
	m.mu.RLock()
	defer m.mu.RUnlock()

	idx, ok := m.sessions[sessionToken]
	if !ok {
		return "", "", "", false
	}
	r, ok := m.rooms[idx.RoomID]
	if !ok {
		return "", "", "", false
	}
	if !r.ExpiresAt.IsZero() && m.nowFunc().After(r.ExpiresAt) {
		return "", "", "", false
	}
	mem, ok := r.Members[idx.MemberID]
	if !ok {
		return "", "", "", false
	}
	return r.ID, mem.ID, mem.Role, true
}

func (m *Manager) SetMemberOnline(roomID, memberID string, online bool) bool {
	m.mu.Lock()
	defer m.mu.Unlock()
	r, ok := m.rooms[roomID]
	if !ok {
		return false
	}
	mem, ok := r.Members[memberID]
	if !ok {
		return false
	}
	if mem.Online == online {
		return false
	}
	mem.Online = online
	if online {
		mem.OfflineSince = time.Time{}
	} else {
		mem.OfflineSince = m.nowFunc()
	}
	return true
}

func (m *Manager) GetSnapshot(roomID, memberID string) (*RoomSnapshot, error) {
	now := m.nowFunc()
	m.mu.RLock()
	defer m.mu.RUnlock()

	r, ok := m.rooms[roomID]
	if !ok {
		return nil, ErrRoomNotFound
	}
	if !r.ExpiresAt.IsZero() && now.After(r.ExpiresAt) {
		return nil, ErrRoomNotFound
	}
	mem, ok := r.Members[memberID]
	if !ok {
		return nil, ErrMemberNotFound
	}
	snap := m.buildSnapshotLocked(r, mem, now)
	return &snap, nil
}

// ListMemberIDs returns current member IDs in a room for broadcasting personalized snapshots.
func (m *Manager) ListMemberIDs(roomID string) []string {
	m.mu.RLock()
	defer m.mu.RUnlock()
	r, ok := m.rooms[roomID]
	if !ok {
		return nil
	}
	out := make([]string, 0, len(r.MemberOrder))
	for _, id := range r.MemberOrder {
		if _, exists := r.Members[id]; exists {
			out = append(out, id)
		}
	}
	return out
}

// ResetInvite rotates both the 6-char invite code and the invite link token.
// Old code and old token are immediately invalidated.
func (m *Manager) ResetInvite(roomID, actorID string) (*InviteInfo, error) {
	m.mu.Lock()
	defer m.mu.Unlock()

	r, ok := m.rooms[roomID]
	if !ok {
		return nil, ErrRoomNotFound
	}
	if r.HostMemberID != actorID {
		return nil, ErrForbidden
	}

	delete(m.codeToRoom, r.InviteCode)
	delete(m.tokenToRoom, r.InviteToken)

	r.InviteCode = m.generateUniqueCodeLocked()
	r.InviteToken = security.RandomToken(32)
	r.InviteEpoch++

	m.codeToRoom[r.InviteCode] = r.ID
	m.tokenToRoom[r.InviteToken] = r.ID

	info := m.buildInviteInfoLocked(r)
	return &info, nil
}

// UpdatePermissions updates custom member/guest permissions (host only).
func (m *Manager) UpdatePermissions(roomID, actorID string, perms RoomPermissions) error {
	m.mu.Lock()
	defer m.mu.Unlock()

	r, ok := m.rooms[roomID]
	if !ok {
		return ErrRoomNotFound
	}
	if r.HostMemberID != actorID {
		return ErrForbidden
	}
	perms.EnforceInvariants()
	if perms.Preset != PresetRadio && perms.Preset != PresetParty {
		perms.Preset = PresetCustom
	}
	r.Permissions = perms
	return nil
}

// ApplyPreset switches room permissions to "radio" or "party" (host only).
func (m *Manager) ApplyPreset(roomID, actorID string, preset PresetName) error {
	m.mu.Lock()
	defer m.mu.Unlock()

	r, ok := m.rooms[roomID]
	if !ok {
		return ErrRoomNotFound
	}
	if r.HostMemberID != actorID {
		return ErrForbidden
	}
	switch preset {
	case PresetRadio:
		r.Permissions = RadioPreset()
	case PresetParty:
		r.Permissions = PartyPreset()
	default:
		return ErrInvalidPreset
	}
	r.Permissions.EnforceInvariants()
	return nil
}

// KickMember removes a target member from the room (host only).
func (m *Manager) KickMember(roomID, actorID, targetID string) error {
	m.mu.Lock()
	r, ok := m.rooms[roomID]
	if !ok {
		m.mu.Unlock()
		return ErrRoomNotFound
	}
	if r.HostMemberID != actorID {
		m.mu.Unlock()
		return ErrForbidden
	}
	if targetID == actorID {
		m.mu.Unlock()
		return ErrForbidden
	}
	target, ok := r.Members[targetID]
	if !ok {
		m.mu.Unlock()
		return ErrMemberNotFound
	}
	m.removeMemberLocked(r, target)
	hook := m.onMemberRemoved
	m.mu.Unlock()

	if hook != nil {
		hook(roomID, targetID, "kicked")
	}
	return nil
}

// TransferHost transfers host ownership to an authenticated member (never a guest).
func (m *Manager) TransferHost(roomID, actorID, targetID string) error {
	m.mu.Lock()
	defer m.mu.Unlock()

	r, ok := m.rooms[roomID]
	if !ok {
		return ErrRoomNotFound
	}
	if r.HostMemberID != actorID {
		return ErrForbidden
	}
	target, ok := r.Members[targetID]
	if !ok {
		return ErrMemberNotFound
	}
	if target.Role != RoleMember {
		return ErrInvalidTransfer
	}
	oldHost := r.Members[actorID]
	if oldHost != nil {
		oldHost.Role = RoleMember
	}
	target.Role = RoleHost
	r.HostMemberID = target.ID
	return nil
}

// DissolveRoom dissolves a room immediately (host only).
func (m *Manager) DissolveRoom(roomID, actorID string) error {
	m.mu.Lock()
	r, ok := m.rooms[roomID]
	if !ok {
		m.mu.Unlock()
		return ErrRoomNotFound
	}
	if r.HostMemberID != actorID {
		m.mu.Unlock()
		return ErrForbidden
	}
	m.deleteRoomLocked(r)
	hook := m.onRoomDissolved
	m.mu.Unlock()

	if hook != nil {
		hook(roomID)
	}
	return nil
}

// LeaveRoom removes a member voluntarily. If the host leaves, host transfers to the
// earliest authenticated member, or dissolves the room if none remain.
func (m *Manager) LeaveRoom(roomID, memberID string) (dissolved bool, err error) {
	m.mu.Lock()
	r, ok := m.rooms[roomID]
	if !ok {
		m.mu.Unlock()
		return false, ErrRoomNotFound
	}
	mem, ok := r.Members[memberID]
	if !ok {
		m.mu.Unlock()
		return false, ErrMemberNotFound
	}

	m.removeMemberLocked(r, mem)

	var dissolvedHook func(string)
	var removedHook func(string, string, string)
	if r.HostMemberID == memberID {
		var nextHost *memberRecord
		for _, id := range r.MemberOrder {
			if cand, exists := r.Members[id]; exists && cand.Role == RoleMember {
				nextHost = cand
				break
			}
		}
		if nextHost != nil {
			nextHost.Role = RoleHost
			r.HostMemberID = nextHost.ID
			removedHook = m.onMemberRemoved
		} else {
			m.deleteRoomLocked(r)
			dissolved = true
			dissolvedHook = m.onRoomDissolved
		}
	} else {
		removedHook = m.onMemberRemoved
	}
	m.mu.Unlock()

	if dissolved && dissolvedHook != nil {
		dissolvedHook(roomID)
	} else if removedHook != nil {
		removedHook(roomID, memberID, "left")
	}
	return dissolved, nil
}

// ControlPlayback handles play, pause, and seek commands with strict permission checks.
func (m *Manager) ControlPlayback(roomID, actorID, action string, positionMs *int64) error {
	now := m.nowFunc()
	m.mu.Lock()
	defer m.mu.Unlock()

	r, mem, err := m.lookupRoomMemberLocked(roomID, actorID, now)
	if err != nil {
		return err
	}
	if !m.canLocked(r, mem, "controlPlayback") {
		return ErrForbidden
	}

	currentPos := m.effectivePositionLocked(r, now)
	switch action {
	case "play":
		if positionMs != nil && *positionMs >= 0 {
			currentPos = *positionMs
		}
		r.Playback.Playing = true
		r.Playback.PositionMs = currentPos
		r.Playback.UpdatedAtMs = now.UnixMilli()
	case "pause":
		if positionMs != nil && *positionMs >= 0 {
			currentPos = *positionMs
		}
		r.Playback.Playing = false
		r.Playback.PositionMs = currentPos
		r.Playback.UpdatedAtMs = now.UnixMilli()
	case "seek":
		if positionMs == nil || *positionMs < 0 {
			return ErrInvalidTrack
		}
		r.Playback.PositionMs = *positionMs
		r.Playback.UpdatedAtMs = now.UnixMilli()
	default:
		return ErrForbidden
	}
	return nil
}

// SkipTrack handles next, prev, or jumping to a queue index.
func (m *Manager) SkipTrack(roomID, actorID, direction string, targetIndex *int) error {
	now := m.nowFunc()
	m.mu.Lock()
	defer m.mu.Unlock()

	r, mem, err := m.lookupRoomMemberLocked(roomID, actorID, now)
	if err != nil {
		return err
	}
	if !m.canLocked(r, mem, "skipTrack") {
		return ErrForbidden
	}
	if len(r.Queue) == 0 {
		return ErrQueueEmpty
	}

	idx := r.Playback.CurrentIndex
	switch direction {
	case "next":
		idx++
		if idx >= len(r.Queue) {
			idx = 0
		}
	case "prev":
		idx--
		if idx < 0 {
			idx = len(r.Queue) - 1
		}
	case "index":
		if targetIndex == nil || *targetIndex < 0 || *targetIndex >= len(r.Queue) {
			return ErrInvalidTrack
		}
		idx = *targetIndex
	default:
		return ErrInvalidTrack
	}

	m.setCurrentTrackLocked(r, idx, now)
	return nil
}

type AddTrackInput struct {
	SubsonicID string
	CoverArtID string
	Title      string
	Artist     string
	Album      string
	DurationMs int64
	PlayNow    bool
}

// AddOwnTrack adds a Subsonic track from an authenticated member's account into the queue.
// Guests are unconditionally forbidden.
func (m *Manager) AddOwnTrack(roomID, actorID string, in AddTrackInput) (*Track, error) {
	now := m.nowFunc()
	m.mu.Lock()
	defer m.mu.Unlock()

	r, mem, err := m.lookupRoomMemberLocked(roomID, actorID, now)
	if err != nil {
		return nil, err
	}
	if mem.Role == RoleGuest || !m.canLocked(r, mem, "addOwnTracks") {
		return nil, ErrForbidden
	}

	subID := security.SanitizeShortText(in.SubsonicID, 128)
	title := security.SanitizeShortText(in.Title, 160)
	if subID == "" || title == "" {
		return nil, ErrInvalidTrack
	}
	if len(r.Queue) >= 200 {
		return nil, ErrInvalidTrack
	}

	coverID := security.SanitizeShortText(in.CoverArtID, 128)
	if coverID == "" {
		coverID = subID
	}

	var trackCreds *subsonic.Credentials
	if mem.ephemeralCreds != nil {
		trackCreds = mem.ephemeralCreds.Clone()
	}

	tr := Track{
		ID:              security.RandomID("tr_", 6),
		SourceType:      SourceSubsonicTrack,
		Title:           title,
		Artist:          security.SanitizeShortText(in.Artist, 128),
		Album:           security.SanitizeShortText(in.Album, 128),
		DurationMs:      maxInt64(in.DurationMs, 0),
		SubsonicID:      subID,
		CoverArtID:      coverID,
		AddedByMemberID: mem.ID,
		AddedByName:     mem.Nickname,
		upstreamCreds:   trackCreds,
	}

	r.Queue = append(r.Queue, tr)
	if r.Playback.CurrentTrack == nil || in.PlayNow {
		m.setCurrentTrackLocked(r, len(r.Queue)-1, now)
	}
	return &tr, nil
}

// RemoveQueueTrack removes a track by index (requires manageQueue; guests always forbidden).
func (m *Manager) RemoveQueueTrack(roomID, actorID string, index int) error {
	now := m.nowFunc()
	m.mu.Lock()
	defer m.mu.Unlock()

	r, mem, err := m.lookupRoomMemberLocked(roomID, actorID, now)
	if err != nil {
		return err
	}
	if mem.Role == RoleGuest || !m.canLocked(r, mem, "manageQueue") {
		return ErrForbidden
	}
	if index < 0 || index >= len(r.Queue) {
		return ErrInvalidTrack
	}

	// Clear ephemeral credentials on removed track.
	r.Queue[index].upstreamCreds = nil
	r.Queue = append(r.Queue[:index], r.Queue[index+1:]...)

	if len(r.Queue) == 0 {
		r.Playback.CurrentTrack = nil
		r.Playback.CurrentIndex = -1
		r.Playback.Playing = false
		r.Playback.PositionMs = 0
		r.Playback.TrackGeneration++
		r.Playback.UpdatedAtMs = now.UnixMilli()
		return nil
	}

	if index == r.Playback.CurrentIndex {
		nextIdx := index
		if nextIdx >= len(r.Queue) {
			nextIdx = 0
		}
		m.setCurrentTrackLocked(r, nextIdx, now)
	} else if index < r.Playback.CurrentIndex {
		r.Playback.CurrentIndex--
	}
	return nil
}

type SwitchRadioInput struct {
	SourceType      SourceType
	Title           string
	SubsonicID      string
	CoverArtID      string
	PublicStreamURL string
}

// SwitchRadio switches the room to a server radio or SSRF-validated public internet radio.
// Guests are unconditionally forbidden.
func (m *Manager) SwitchRadio(roomID, actorID string, in SwitchRadioInput) (*Track, error) {
	now := m.nowFunc()

	// Validate public radio URL before taking write lock.
	if in.SourceType == SourcePublicRadio {
		if err := security.ValidatePublicRadioURL(in.PublicStreamURL, m.lookupIP); err != nil {
			return nil, err
		}
	}

	m.mu.Lock()
	defer m.mu.Unlock()

	r, mem, err := m.lookupRoomMemberLocked(roomID, actorID, now)
	if err != nil {
		return nil, err
	}
	if mem.Role == RoleGuest || !m.canLocked(r, mem, "switchRadio") {
		return nil, ErrForbidden
	}

	title := security.SanitizeShortText(in.Title, 160)
	if title == "" {
		return nil, ErrInvalidTrack
	}

	var tr Track
	switch in.SourceType {
	case SourcePublicRadio:
		tr = Track{
			ID:              security.RandomID("rd_", 6),
			SourceType:      SourcePublicRadio,
			Title:           title,
			PublicStreamURL: strings.TrimSpace(in.PublicStreamURL),
			AddedByMemberID: mem.ID,
			AddedByName:     mem.Nickname,
		}
	case SourceSubsonicRadio:
		subID := security.SanitizeShortText(in.SubsonicID, 128)
		if subID == "" {
			return nil, ErrInvalidTrack
		}
		var trackCreds *subsonic.Credentials
		if mem.ephemeralCreds != nil {
			trackCreds = mem.ephemeralCreds.Clone()
		}
		tr = Track{
			ID:              security.RandomID("rd_", 6),
			SourceType:      SourceSubsonicRadio,
			Title:           title,
			SubsonicID:      subID,
			CoverArtID:      security.SanitizeShortText(in.CoverArtID, 128),
			AddedByMemberID: mem.ID,
			AddedByName:     mem.Nickname,
			upstreamCreds:   trackCreds,
		}
	default:
		return nil, ErrInvalidTrack
	}

	// Clear ephemeral creds on previous current track if it was a radio not in queue.
	if r.Playback.CurrentTrack != nil && r.Playback.CurrentIndex < 0 {
		r.Playback.CurrentTrack.upstreamCreds = nil
	}

	r.Playback.CurrentTrack = &tr
	r.Playback.CurrentIndex = -1
	r.Playback.Playing = true
	r.Playback.PositionMs = 0
	r.Playback.TrackGeneration++
	r.Playback.UpdatedAtMs = now.UnixMilli()

	return &tr, nil
}

// ValidateReaction checks whether actorID is permitted to send a chat reaction.
func (m *Manager) ValidateReaction(roomID, actorID, rawText string) (MemberView, string, error) {
	now := m.nowFunc()
	m.mu.RLock()
	defer m.mu.RUnlock()

	r, mem, err := m.lookupRoomMemberLocked(roomID, actorID, now)
	if err != nil {
		return MemberView{}, "", err
	}
	if !m.canLocked(r, mem, "chatReaction") {
		return MemberView{}, "", ErrForbidden
	}
	clean, err := security.SanitizeReaction(rawText)
	if err != nil {
		return MemberView{}, "", err
	}
	return mem.view(), clean, nil
}

// ValidateGuestMediaAccess strictly enforces that the requested track is the room's
// CURRENTLY playing track at the exact trackGeneration, and that memberID is still in the room.
// Any arbitrary ID enumeration, non-current track, old trackGeneration, or departed member returns ErrGuestTrackForbidden (403).
func (m *Manager) ValidateGuestMediaAccess(roomID, memberID, trackID string, trackGen uint64) (*GuestMediaGrant, error) {
	now := m.nowFunc()
	m.mu.RLock()
	defer m.mu.RUnlock()

	r, ok := m.rooms[roomID]
	if !ok {
		return nil, ErrGuestTrackForbidden
	}
	if !r.ExpiresAt.IsZero() && now.After(r.ExpiresAt) {
		return nil, ErrGuestTrackForbidden
	}
	if _, ok := r.Members[memberID]; !ok {
		return nil, ErrGuestTrackForbidden
	}
	cur := r.Playback.CurrentTrack
	if cur == nil {
		return nil, ErrGuestTrackForbidden
	}
	if cur.SourceType != SourceSubsonicTrack && cur.SourceType != SourceSubsonicRadio {
		return nil, ErrGuestTrackForbidden
	}
	if cur.ID != trackID || r.Playback.TrackGeneration != trackGen {
		return nil, ErrGuestTrackForbidden
	}

	var credsCopy *subsonic.Credentials
	if cur.upstreamCreds != nil {
		credsCopy = cur.upstreamCreds.Clone()
	}
	return &GuestMediaGrant{
		SubsonicID:    cur.SubsonicID,
		CoverArtID:    cur.CoverArtID,
		Title:         cur.Title,
		Artist:        cur.Artist,
		UpstreamCreds: credsCopy,
	}, nil
}

func (m *Manager) setCurrentTrackLocked(r *roomRecord, idx int, now time.Time) {
	cp := r.Queue[idx]
	r.Playback.CurrentIndex = idx
	r.Playback.CurrentTrack = &cp
	r.Playback.PositionMs = 0
	r.Playback.Playing = true
	r.Playback.TrackGeneration++
	r.Playback.UpdatedAtMs = now.UnixMilli()
}

func (m *Manager) lookupRoomMemberLocked(roomID, memberID string, now time.Time) (*roomRecord, *memberRecord, error) {
	r, ok := m.rooms[roomID]
	if !ok {
		return nil, nil, ErrRoomNotFound
	}
	if !r.ExpiresAt.IsZero() && now.After(r.ExpiresAt) {
		return nil, nil, ErrRoomNotFound
	}
	mem, ok := r.Members[memberID]
	if !ok {
		return nil, nil, ErrMemberNotFound
	}
	return r, mem, nil
}

func (m *Manager) canLocked(r *roomRecord, mem *memberRecord, perm string) bool {
	if mem.Role == RoleHost {
		return true
	}
	var rp RolePermissions
	if mem.Role == RoleMember {
		rp = r.Permissions.Member
	} else {
		rp = r.Permissions.Guest
	}
	switch perm {
	case "controlPlayback":
		return rp.ControlPlayback
	case "skipTrack":
		return rp.SkipTrack
	case "addOwnTracks":
		return mem.Role != RoleGuest && rp.AddOwnTracks
	case "manageQueue":
		return mem.Role != RoleGuest && rp.ManageQueue
	case "switchRadio":
		return mem.Role != RoleGuest && rp.SwitchRadio
	case "chatReaction":
		return rp.ChatReaction
	case "shareInvite":
		return rp.ShareInvite
	default:
		return false
	}
}

func (m *Manager) effectivePositionLocked(r *roomRecord, now time.Time) int64 {
	pos := r.Playback.PositionMs
	if r.Playback.Playing && r.Playback.UpdatedAtMs > 0 {
		elapsed := now.UnixMilli() - r.Playback.UpdatedAtMs
		if elapsed > 0 {
			pos += elapsed
		}
	}
	if r.Playback.CurrentTrack != nil && r.Playback.CurrentTrack.DurationMs > 0 && pos > r.Playback.CurrentTrack.DurationMs {
		pos = r.Playback.CurrentTrack.DurationMs
	}
	if pos < 0 {
		pos = 0
	}
	return pos
}

func (m *Manager) buildSnapshotLocked(r *roomRecord, viewer *memberRecord, now time.Time) RoomSnapshot {
	members := make([]MemberView, 0, len(r.Members))
	for _, id := range r.MemberOrder {
		if mem, ok := r.Members[id]; ok {
			members = append(members, mem.view())
		}
	}

	queue := make([]Track, 0, len(r.Queue))
	for _, tr := range r.Queue {
		queue = append(queue, m.projectTrackLocked(r, viewer, tr, false, now))
	}

	pb := r.Playback
	pb.PositionMs = m.effectivePositionLocked(r, now)
	pb.ServerNowMs = now.UnixMilli()
	if r.Playback.CurrentTrack != nil {
		proj := m.projectTrackLocked(r, viewer, *r.Playback.CurrentTrack, true, now)
		pb.CurrentTrack = &proj
	}

	var invite *InviteInfo
	if m.canLocked(r, viewer, "shareInvite") {
		info := m.buildInviteInfoLocked(r)
		if viewer.Role == RoleGuest {
			// Guests never receive the 6-character same-server code.
			info.InviteCode = ""
		}
		invite = &info
	}

	var expMs int64
	if !r.ExpiresAt.IsZero() {
		expMs = r.ExpiresAt.UnixMilli()
	}

	return RoomSnapshot{
		RoomID:       r.ID,
		Name:         r.Name,
		HostMemberID: r.HostMemberID,
		MaxMembers:   r.MaxMembers,
		TTLMode:      r.TTLMode,
		ExpiresAtMs:  expMs,
		Permissions:  r.Permissions,
		Playback:     pb,
		Queue:        queue,
		Members:      members,
		Self:         viewer.view(),
		Invite:       invite,
		ServerNowMs:  now.UnixMilli(),
	}
}

func (m *Manager) projectTrackLocked(r *roomRecord, viewer *memberRecord, tr Track, isCurrent bool, now time.Time) Track {
	out := Track{
		ID:              tr.ID,
		SourceType:      tr.SourceType,
		Title:           tr.Title,
		Artist:          tr.Artist,
		Album:           tr.Album,
		DurationMs:      tr.DurationMs,
		PublicStreamURL: tr.PublicStreamURL,
		AddedByMemberID: tr.AddedByMemberID,
		AddedByName:     tr.AddedByName,
	}

	if viewer.Role != RoleGuest {
		// Same-server members receive Subsonic IDs to stream directly using their own account.
		out.SubsonicID = tr.SubsonicID
		out.CoverArtID = tr.CoverArtID
		return out
	}

	// Guests NEVER receive raw Subsonic IDs.
	// For public radio, PublicStreamURL is already set (direct playback, zero server bandwidth).
	// For currently playing server tracks/radio, issue short-lived HMAC-signed single-track proxy URLs.
	if isCurrent && (tr.SourceType == SourceSubsonicTrack || tr.SourceType == SourceSubsonicRadio) {
		exp := now.Add(m.signedURLTTL).Unix()
		gen := r.Playback.TrackGeneration
		out.GuestStreamURL = m.buildSignedProxyURL("stream", r.ID, tr.ID, viewer.ID, gen, exp)
		if tr.CoverArtID != "" {
			out.GuestCoverURL = m.buildSignedProxyURL("cover", r.ID, tr.ID, viewer.ID, gen, exp)
		}
		if tr.SourceType == SourceSubsonicTrack {
			out.GuestLyricsURL = m.buildSignedProxyURL("lyrics", r.ID, tr.ID, viewer.ID, gen, exp)
		}
	}
	return out
}

func (m *Manager) buildSignedProxyURL(kind, roomID, trackID, memberID string, trackGen uint64, exp int64) string {
	sig := m.signer.Sign(kind, roomID, trackID, memberID, trackGen, exp)
	q := url.Values{
		"room":   {roomID},
		"track":  {trackID},
		"member": {memberID},
		"gen":    {strconv.FormatUint(trackGen, 10)},
		"exp":    {strconv.FormatInt(exp, 10)},
		"sig":    {sig},
	}
	prefix := m.basePath
	if m.publicURL != "" {
		prefix = m.publicURL
	}
	return fmt.Sprintf("%s/api/proxy/%s?%s", prefix, kind, q.Encode())
}

func (m *Manager) buildInviteInfoLocked(r *roomRecord) InviteInfo {
	prefix := m.basePath
	if m.publicURL != "" {
		prefix = m.publicURL
	}
	inviteURL := fmt.Sprintf("%s/join?token=%s", prefix, url.QueryEscape(r.InviteToken))
	return InviteInfo{
		InviteCode:  r.InviteCode,
		InviteToken: r.InviteToken,
		InviteURL:   inviteURL,
		Epoch:       r.InviteEpoch,
	}
}

func (m *Manager) pruneOfflineGhostsLocked(r *roomRecord, now time.Time) []string {
	const ghostGrace = 3 * time.Minute
	var removed []string
	for _, mem := range r.Members {
		if mem.ID == r.HostMemberID || mem.Online {
			continue
		}
		var offlineAt time.Time
		if !mem.OfflineSince.IsZero() {
			offlineAt = mem.OfflineSince
		} else if mem.JoinedAtMs > 0 {
			offlineAt = time.UnixMilli(mem.JoinedAtMs)
		} else {
			continue
		}
		if now.Sub(offlineAt) >= ghostGrace {
			m.removeMemberLocked(r, mem)
			removed = append(removed, mem.ID)
		}
	}
	return removed
}

func (m *Manager) removeMemberLocked(r *roomRecord, mem *memberRecord) {
	delete(m.sessions, mem.SessionToken)
	mem.ephemeralCreds = nil
	for i := range r.Queue {
		if r.Queue[i].AddedByMemberID == mem.ID {
			r.Queue[i].upstreamCreds = nil
		}
	}
	if r.Playback.CurrentTrack != nil && r.Playback.CurrentTrack.AddedByMemberID == mem.ID {
		r.Playback.CurrentTrack.upstreamCreds = nil
	}
	delete(r.Members, mem.ID)
	filtered := r.MemberOrder[:0]
	for _, id := range r.MemberOrder {
		if id != mem.ID {
			filtered = append(filtered, id)
		}
	}
	r.MemberOrder = filtered
}

func (m *Manager) deleteRoomLocked(r *roomRecord) {
	delete(m.rooms, r.ID)
	delete(m.codeToRoom, r.InviteCode)
	delete(m.tokenToRoom, r.InviteToken)
	for _, mem := range r.Members {
		delete(m.sessions, mem.SessionToken)
		mem.ephemeralCreds = nil
	}
	for i := range r.Queue {
		r.Queue[i].upstreamCreds = nil
	}
	if r.Playback.CurrentTrack != nil {
		r.Playback.CurrentTrack.upstreamCreds = nil
	}
}

func (m *Manager) generateUniqueCodeLocked() string {
	for {
		code := security.RandomInviteCode()
		if _, exists := m.codeToRoom[code]; !exists {
			return code
		}
	}
}

func normalizeNetwork(n NetworkType) NetworkType {
	if n == NetworkLAN {
		return NetworkLAN
	}
	return NetworkPublic
}

func maxInt64(a, b int64) int64 {
	if a > b {
		return a
	}
	return b
}
