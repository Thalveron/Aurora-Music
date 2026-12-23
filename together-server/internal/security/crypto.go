package security

import (
	"crypto/hmac"
	"crypto/rand"
	"crypto/sha256"
	"crypto/subtle"
	"encoding/base64"
	"encoding/hex"
	"fmt"
	"math/big"
	"strconv"
)

// Unambiguous uppercase alphanumeric alphabet (32 characters, excludes 0/O/1/I).
const inviteCodeAlphabet = "23456789ABCDEFGHJKLMNPQRSTUVWXYZ"

// RandomID returns a cryptographically random prefixed identifier.
func RandomID(prefix string, numBytes int) string {
	b := make([]byte, numBytes)
	if _, err := rand.Read(b); err != nil {
		panic("crypto/rand failed: " + err.Error())
	}
	return prefix + hex.EncodeToString(b)
}

// RandomToken returns a URL-safe cryptographically random token.
func RandomToken(numBytes int) string {
	b := make([]byte, numBytes)
	if _, err := rand.Read(b); err != nil {
		panic("crypto/rand failed: " + err.Error())
	}
	return base64.RawURLEncoding.EncodeToString(b)
}

// RandomInviteCode generates a 6-character cryptographically random invite code.
func RandomInviteCode() string {
	maxIdx := big.NewInt(int64(len(inviteCodeAlphabet)))
	out := make([]byte, 6)
	for i := range out {
		n, err := rand.Int(rand.Reader, maxIdx)
		if err != nil {
			panic("crypto/rand failed: " + err.Error())
		}
		out[i] = inviteCodeAlphabet[n.Int64()]
	}
	return string(out)
}

// ConstantTimeEqual compares two strings in constant time.
func ConstantTimeEqual(a, b string) bool {
	if len(a) != len(b) {
		return false
	}
	return subtle.ConstantTimeCompare([]byte(a), []byte(b)) == 1
}

// MediaSigner signs and verifies short-lived HMAC-SHA256 guest proxy URLs.
// Signatures are bound to (kind, roomID, trackID, memberID, trackGen, exp),
// ensuring immediate invalidation on track change, member leave, or expiry.
type MediaSigner struct {
	secret []byte
}

func NewMediaSigner(secret []byte) *MediaSigner {
	cp := make([]byte, len(secret))
	copy(cp, secret)
	return &MediaSigner{secret: cp}
}

func (s *MediaSigner) Sign(kind, roomID, trackID, memberID string, trackGen uint64, expUnix int64) string {
	mac := hmac.New(sha256.New, s.secret)
	_, _ = fmt.Fprintf(mac, "%s\n%s\n%s\n%s\n%s\n%s",
		kind,
		roomID,
		trackID,
		memberID,
		strconv.FormatUint(trackGen, 10),
		strconv.FormatInt(expUnix, 10),
	)
	return base64.RawURLEncoding.EncodeToString(mac.Sum(nil))
}

func (s *MediaSigner) Verify(kind, roomID, trackID, memberID string, trackGen uint64, expUnix int64, sig string, nowUnix int64) bool {
	if expUnix <= nowUnix || sig == "" {
		return false
	}
	expected := s.Sign(kind, roomID, trackID, memberID, trackGen, expUnix)
	return ConstantTimeEqual(expected, sig)
}
