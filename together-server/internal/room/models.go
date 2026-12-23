package room

import (
	"errors"
	"time"

	"github.com/aurora-music/together-server/internal/subsonic"
)

type Role string

const (
	RoleHost   Role = "host"
	RoleMember Role = "member"
	RoleGuest  Role = "guest"
)

type NetworkType string

const (
	NetworkLAN    NetworkType = "lan"
	NetworkPublic NetworkType = "public"
)

type TTLMode string

const (
	TTLDissolve  TTLMode = "dissolve"
	TTL2Hours    TTLMode = "2h"
	TTL6Hours    TTLMode = "6h"
	TTL24Hours   TTLMode = "24h"
	TTL7Days     TTLMode = "7d"
	TTLPermanent TTLMode = "permanent"
)

type SourceType string

const (
	SourceSubsonicTrack SourceType = "subsonic_track"
	SourceSubsonicRadio SourceType = "subsonic_radio"
	SourcePublicRadio   SourceType = "public_radio"
)

type PresetName string

const (
	PresetRadio  PresetName = "radio"
	PresetParty  PresetName = "party"
	PresetCustom PresetName = "custom"
)

var (
	ErrRoomNotFound         = errors.New("room not found or dissolved")
	ErrRoomFull             = errors.New("room has reached maximum member capacity")
	ErrMaxRoomsReached      = errors.New("server has reached maximum active room capacity")
	ErrInvalidInvite        = errors.New("invalid or expired invite")
	ErrGuestCannotCreate    = errors.New("guests are not allowed to create rooms")
	ErrGuestRequiresToken   = errors.New("guests must join with a host invite link token")
	ErrForbidden            = errors.New("permission denied")
	ErrMemberNotFound       = errors.New("member not found")
	ErrInvalidTransfer      = errors.New("host can only be transferred to an authenticated member")
	ErrInvalidPreset        = errors.New("invalid permission preset")
	ErrInvalidTTL           = errors.New("invalid room ttl mode")
	ErrInvalidTrack         = errors.New("invalid track payload")
	ErrQueueEmpty           = errors.New("queue is empty")
	ErrGuestTrackForbidden  = errors.New("track is not currently playing in this room")
)

// RolePermissions defines toggleable capabilities for either same-server members or public guests.
type RolePermissions struct {
	ControlPlayback bool `json:"controlPlayback"`
	SkipTrack       bool `json:"skipTrack"`
	AddOwnTracks    bool `json:"addOwnTracks"`
	ManageQueue     bool `json:"manageQueue"`
	SwitchRadio     bool `json:"switchRadio"`
	ChatReaction    bool `json:"chatReaction"`
	ShareInvite     bool `json:"shareInvite"`
}

// RoomPermissions configures member and guest permissions independently.
type RoomPermissions struct {
	Preset PresetName      `json:"preset"`
	Member RolePermissions `json:"member"`
	Guest  RolePermissions `json:"guest"`
}

// RadioPreset returns the listen-only ("只听") preset.
func RadioPreset() RoomPermissions {
	return RoomPermissions{
		Preset: PresetRadio,
		Member: RolePermissions{
			ControlPlayback: false,
			SkipTrack:       false,
			AddOwnTracks:    false,
			ManageQueue:     false,
			SwitchRadio:     false,
			ChatReaction:    true,
			ShareInvite:     false,
		},
		Guest: RolePermissions{
			ControlPlayback: false,
			SkipTrack:       false,
			AddOwnTracks:    false,
			ManageQueue:     false,
			SwitchRadio:     false,
			ChatReaction:    true,
			ShareInvite:     false,
		},
	}
}

// PartyPreset returns the collaborative ("派对") preset.
// Guests are still strictly barred from adding tracks, managing queue, or switching radio.
func PartyPreset() RoomPermissions {
	return RoomPermissions{
		Preset: PresetParty,
		Member: RolePermissions{
			ControlPlayback: true,
			SkipTrack:       true,
			AddOwnTracks:    true,
			ManageQueue:     true,
			SwitchRadio:     true,
			ChatReaction:    true,
			ShareInvite:     true,
		},
		Guest: RolePermissions{
			ControlPlayback: true,
			SkipTrack:       true,
			AddOwnTracks:    false,
			ManageQueue:     false,
			SwitchRadio:     false,
			ChatReaction:    true,
			ShareInvite:     false,
		},
	}
}

// EnforceInvariants guarantees hard security boundaries that cannot be bypassed by configuration:
// Guests can never add tracks, upload files, or switch radio.
func (p *RoomPermissions) EnforceInvariants() {
	p.Guest.AddOwnTracks = false
	p.Guest.SwitchRadio = false
	p.Guest.ManageQueue = false
}

// Track represents a song or radio station in the room playback state or queue.
type Track struct {
	ID              string     `json:"id"`
	SourceType      SourceType `json:"sourceType"`
	Title           string     `json:"title"`
	Artist          string     `json:"artist,omitempty"`
	Album           string     `json:"album,omitempty"`
	DurationMs      int64      `json:"durationMs"`
	SubsonicID      string     `json:"subsonicId,omitempty"`
	CoverArtID      string     `json:"coverArtId,omitempty"`
	PublicStreamURL string     `json:"publicStreamUrl,omitempty"`
	AddedByMemberID string     `json:"addedByMemberId,omitempty"`
	AddedByName     string     `json:"addedByName,omitempty"`

	// Dynamically populated ONLY in guest-facing snapshots for the currently playing server track.
	GuestStreamURL string `json:"guestStreamUrl,omitempty"`
	GuestCoverURL  string `json:"guestCoverUrl,omitempty"`
	GuestLyricsURL string `json:"guestLyricsUrl,omitempty"`

	// Ephemeral in-memory upstream credentials (used only if no dedicated guest proxy account is set).
	// Never marshaled, never logged, cleared immediately on track change or room dissolve.
	upstreamCreds *subsonic.Credentials
}

// PlaybackState holds synchronized playback timing and track generation.
type PlaybackState struct {
	Playing         bool   `json:"playing"`
	PositionMs      int64  `json:"positionMs"`
	UpdatedAtMs     int64  `json:"updatedAtMs"`
	ServerNowMs     int64  `json:"serverNowMs"`
	TrackGeneration uint64 `json:"trackGeneration"`
	CurrentIndex    int    `json:"currentIndex"`
	CurrentTrack    *Track `json:"currentTrack,omitempty"`
}

// MemberView is the public representation of a room participant.
type MemberView struct {
	ID         string      `json:"id"`
	Nickname   string      `json:"nickname"`
	Role       Role        `json:"role"`
	Network    NetworkType `json:"network"`
	Online     bool        `json:"online"`
	JoinedAtMs int64       `json:"joinedAtMs"`
}

// InviteInfo exposes invite metadata only to members authorized to share invites.
type InviteInfo struct {
	InviteCode  string `json:"inviteCode,omitempty"`
	InviteToken string `json:"inviteToken,omitempty"`
	InviteURL   string `json:"inviteUrl,omitempty"`
	Epoch       uint64 `json:"epoch"`
}

// RoomSnapshot is a role-tailored view of the room state.
type RoomSnapshot struct {
	RoomID       string          `json:"roomId"`
	Name         string          `json:"name"`
	HostMemberID string          `json:"hostMemberId"`
	MaxMembers   int             `json:"maxMembers"`
	TTLMode      TTLMode         `json:"ttlMode"`
	ExpiresAtMs  int64           `json:"expiresAtMs,omitempty"`
	Permissions  RoomPermissions `json:"permissions"`
	Playback     PlaybackState   `json:"playback"`
	Queue        []Track         `json:"queue"`
	Members      []MemberView    `json:"members"`
	Self         MemberView      `json:"self"`
	Invite       *InviteInfo     `json:"invite,omitempty"`
	ServerNowMs  int64           `json:"serverNowMs"`
}

// GuestMediaGrant contains the validated upstream target for a guest media proxy request.
type GuestMediaGrant struct {
	SubsonicID    string
	CoverArtID    string
	Title         string
	Artist        string
	UpstreamCreds *subsonic.Credentials
}

func parseTTL(mode TTLMode, now time.Time) (time.Time, error) {
	switch mode {
	case "", TTLDissolve, TTLPermanent:
		return time.Time{}, nil
	case TTL2Hours:
		return now.Add(2 * time.Hour), nil
	case TTL6Hours:
		return now.Add(6 * time.Hour), nil
	case TTL24Hours:
		return now.Add(24 * time.Hour), nil
	case TTL7Days:
		return now.Add(7 * 24 * time.Hour), nil
	default:
		return time.Time{}, ErrInvalidTTL
	}
}
