package config

import (
	"crypto/rand"
	"encoding/hex"
	"log"
	"os"
	"strconv"
	"strings"
	"time"
)

// Config holds all runtime configuration for together-server.
// Sensitive fields must never be logged or serialized to client responses.
type Config struct {
	ListenAddr         string
	BasePath           string
	PublicURL          string
	SubsonicBaseURL    string
	SubsonicClientName string
	SubsonicAPIVersion string

	// Dedicated read-only Subsonic account used for proxying audio/cover/lyrics to guests.
	GuestProxyUser  string
	GuestProxyPass  string
	GuestProxyToken string
	GuestProxySalt  string

	HMACSecret         []byte
	SignedURLTTL       time.Duration
	DefaultMaxMembers  int
	MaxAllowedMembers  int
	MaxRooms           int
	AllowedOrigins     []string
	TrustProxyHeaders  bool
	TrustedProxyCIDRs  []string
	JoinFailLimit      int
	JoinFailWindow     time.Duration
	CreateRoomLimit    int
	CreateRoomWindow   time.Duration
	MaxBodyBytes       int64
	MaxWSMessageBytes  int64
	SubsonicTimeout    time.Duration
	ProxyStreamTimeout time.Duration
}

// LoadFromEnv loads configuration from environment variables with safe defaults.
func LoadFromEnv() Config {
	basePath := strings.TrimRight(strings.TrimSpace(os.Getenv("TOGETHER_BASE_PATH")), "/")
	if basePath != "" && !strings.HasPrefix(basePath, "/") {
		basePath = "/" + basePath
	}

	hmacSecretStr := strings.TrimSpace(os.Getenv("TOGETHER_HMAC_SECRET"))
	var hmacSecret []byte
	if hmacSecretStr == "" {
		hmacSecret = make([]byte, 32)
		if _, err := rand.Read(hmacSecret); err != nil {
			panic("failed to generate random HMAC secret: " + err.Error())
		}
		log.Printf("[WARN] TOGETHER_HMAC_SECRET not set; generated ephemeral in-memory secret (%d bytes)", len(hmacSecret))
	} else {
		if decoded, err := hex.DecodeString(hmacSecretStr); err == nil && len(decoded) >= 16 {
			hmacSecret = decoded
		} else {
			hmacSecret = []byte(hmacSecretStr)
		}
	}

	signedTTL := time.Duration(envInt("TOGETHER_SIGNED_URL_TTL_SEC", 300, 30, 1800)) * time.Second
	defaultMax := envInt("TOGETHER_DEFAULT_MAX_MEMBERS", 8, 2, 64)
	maxAllowed := envInt("TOGETHER_MAX_ALLOWED_MEMBERS", 32, defaultMax, 128)
	maxRooms := envInt("TOGETHER_MAX_ROOMS", 500, 1, 10000)
	joinLimit := envInt("TOGETHER_JOIN_FAIL_LIMIT", 10, 3, 100)
	joinWindow := time.Duration(envInt("TOGETHER_JOIN_FAIL_WINDOW_SEC", 60, 10, 3600)) * time.Second
	createLimit := envInt("TOGETHER_CREATE_ROOM_LIMIT", 10, 1, 100)
	createWindow := time.Duration(envInt("TOGETHER_CREATE_ROOM_WINDOW_SEC", 60, 10, 3600)) * time.Second

	var origins []string
	if raw := strings.TrimSpace(os.Getenv("TOGETHER_ALLOWED_ORIGINS")); raw != "" {
		for _, part := range strings.Split(raw, ",") {
			p := strings.TrimRight(strings.TrimSpace(part), "/")
			if p != "" {
				origins = append(origins, p)
			}
		}
	}

	var trustedProxies []string
	if raw := strings.TrimSpace(os.Getenv("TOGETHER_TRUSTED_PROXY_CIDRS")); raw != "" {
		for _, part := range strings.Split(raw, ",") {
			p := strings.TrimSpace(part)
			if p != "" {
				trustedProxies = append(trustedProxies, p)
			}
		}
	}

	return Config{
		ListenAddr:         envString("TOGETHER_LISTEN_ADDR", "127.0.0.1:8787"),
		BasePath:           basePath,
		PublicURL:          strings.TrimRight(strings.TrimSpace(os.Getenv("TOGETHER_PUBLIC_URL")), "/"),
		SubsonicBaseURL:    strings.TrimRight(strings.TrimSpace(os.Getenv("SUBSONIC_BASE_URL")), "/"),
		SubsonicClientName: envString("SUBSONIC_CLIENT_NAME", "AuroraTogether"),
		SubsonicAPIVersion: envString("SUBSONIC_API_VERSION", "1.16.1"),
		GuestProxyUser:     strings.TrimSpace(os.Getenv("SUBSONIC_GUEST_PROXY_USER")),
		GuestProxyPass:     os.Getenv("SUBSONIC_GUEST_PROXY_PASS"),
		GuestProxyToken:    strings.TrimSpace(os.Getenv("SUBSONIC_GUEST_PROXY_TOKEN")),
		GuestProxySalt:     strings.TrimSpace(os.Getenv("SUBSONIC_GUEST_PROXY_SALT")),
		HMACSecret:         hmacSecret,
		SignedURLTTL:       signedTTL,
		DefaultMaxMembers:  defaultMax,
		MaxAllowedMembers:  maxAllowed,
		MaxRooms:           maxRooms,
		AllowedOrigins:     origins,
		TrustProxyHeaders:  envBool("TOGETHER_TRUST_PROXY_HEADERS", false),
		TrustedProxyCIDRs:  trustedProxies,
		JoinFailLimit:      joinLimit,
		JoinFailWindow:     joinWindow,
		CreateRoomLimit:    createLimit,
		CreateRoomWindow:   createWindow,
		MaxBodyBytes:       64 * 1024,
		MaxWSMessageBytes:  64 * 1024,
		SubsonicTimeout:    10 * time.Second,
		ProxyStreamTimeout: 30 * time.Minute,
	}
}

func envString(key, fallback string) string {
	if v := strings.TrimSpace(os.Getenv(key)); v != "" {
		return v
	}
	return fallback
}

func envInt(key string, fallback, minVal, maxVal int) int {
	raw := strings.TrimSpace(os.Getenv(key))
	if raw == "" {
		return fallback
	}
	n, err := strconv.Atoi(raw)
	if err != nil {
		return fallback
	}
	if n < minVal {
		return minVal
	}
	if n > maxVal {
		return maxVal
	}
	return n
}

func envBool(key string, fallback bool) bool {
	raw := strings.ToLower(strings.TrimSpace(os.Getenv(key)))
	switch raw {
	case "1", "true", "yes", "on":
		return true
	case "0", "false", "no", "off":
		return false
	default:
		return fallback
	}
}
