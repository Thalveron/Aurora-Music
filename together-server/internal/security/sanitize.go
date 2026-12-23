package security

import (
	"errors"
	"net/url"
	"strings"
	"unicode"
	"unicode/utf8"
)

var (
	ErrInvalidNickname = errors.New("nickname must be 1 to 32 visible characters")
	ErrInvalidRoomName = errors.New("room name must be 1 to 64 visible characters")
	ErrInvalidReaction = errors.New("reaction must be 1 to 32 visible characters")
)

func stripControl(s string) string {
	var b strings.Builder
	b.Grow(len(s))
	for _, r := range s {
		if unicode.IsControl(r) {
			continue
		}
		b.WriteRune(r)
	}
	return strings.TrimSpace(b.String())
}

// SanitizeNickname cleans and validates a member/guest display nickname.
func SanitizeNickname(raw string) (string, error) {
	clean := stripControl(raw)
	n := utf8.RuneCountInString(clean)
	if n < 1 || n > 32 {
		return "", ErrInvalidNickname
	}
	return clean, nil
}

// SanitizeRoomName cleans and validates a room title.
func SanitizeRoomName(raw string) (string, error) {
	clean := stripControl(raw)
	n := utf8.RuneCountInString(clean)
	if n < 1 || n > 64 {
		return "", ErrInvalidRoomName
	}
	return clean, nil
}

// SanitizeReaction cleans and validates a short chat reaction payload.
func SanitizeReaction(raw string) (string, error) {
	clean := stripControl(raw)
	n := utf8.RuneCountInString(clean)
	if n < 1 || n > 32 {
		return "", ErrInvalidReaction
	}
	return clean, nil
}

// SanitizeShortText trims control chars and caps rune length for metadata fields.
func SanitizeShortText(raw string, maxRunes int) string {
	clean := stripControl(raw)
	if utf8.RuneCountInString(clean) <= maxRunes {
		return clean
	}
	runes := []rune(clean)
	return string(runes[:maxRunes])
}

var sensitiveQueryKeys = map[string]struct{}{
	"p":             {},
	"pass":          {},
	"password":      {},
	"t":             {},
	"token":         {},
	"s":             {},
	"salt":          {},
	"sig":           {},
	"signature":     {},
	"session":       {},
	"secret":        {},
	"invite":        {},
	"invitetoken":   {},
	"authorization": {},
}

// RedactURL removes sensitive query parameter values and userinfo for safe logging.
func RedactURL(raw string) string {
	u, err := url.Parse(raw)
	if err != nil {
		return "[invalid-url]"
	}
	if u.User != nil {
		u.User = url.User("[REDACTED]")
	}
	q := u.Query()
	changed := false
	for k := range q {
		if _, sensitive := sensitiveQueryKeys[strings.ToLower(k)]; sensitive {
			q.Set(k, "[REDACTED]")
			changed = true
		}
	}
	if changed {
		u.RawQuery = q.Encode()
	}
	return u.String()
}
