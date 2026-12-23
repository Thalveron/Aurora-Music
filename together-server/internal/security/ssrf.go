package security

import (
	"errors"
	"net"
	"net/url"
	"strings"
)

var (
	ErrInvalidRadioURL = errors.New("invalid public radio URL")
	ErrBlockedRadioURL = errors.New("radio URL targets a disallowed or internal address")
)

var blockedCIDRs []*net.IPNet

func init() {
	cidrs := []string{
		"0.0.0.0/8",          // "This network"
		"10.0.0.0/8",         // RFC1918
		"100.64.0.0/10",      // CGNAT (RFC6598)
		"127.0.0.0/8",        // Loopback
		"169.254.0.0/16",     // Link-local & cloud metadata (169.254.169.254)
		"172.16.0.0/12",      // RFC1918
		"192.0.0.0/24",       // IETF protocol assignments
		"192.0.2.0/24",       // TEST-NET-1
		"192.168.0.0/16",     // RFC1918
		"198.18.0.0/15",      // Benchmarking
		"198.51.100.0/24",    // TEST-NET-2
		"203.0.113.0/24",     // TEST-NET-3
		"224.0.0.0/4",        // Multicast
		"240.0.0.0/4",        // Reserved / broadcast
		"::/128",             // Unspecified
		"::1/128",            // Loopback
		"100::/64",           // Discard
		"fc00::/7",           // Unique local address (ULA)
		"fe80::/10",          // Link-local
		"ff00::/8",           // Multicast
	}
	for _, c := range cidrs {
		_, network, err := net.ParseCIDR(c)
		if err != nil {
			panic(err)
		}
		blockedCIDRs = append(blockedCIDRs, network)
	}
}

// IsBlockedIP returns true if ip is loopback, private, link-local, metadata, multicast, or reserved.
func IsBlockedIP(ip net.IP) bool {
	if ip == nil {
		return true
	}
	if v4 := ip.To4(); v4 != nil {
		ip = v4
	}
	if ip.IsLoopback() || ip.IsPrivate() || ip.IsLinkLocalUnicast() ||
		ip.IsLinkLocalMulticast() || ip.IsMulticast() || ip.IsUnspecified() {
		return true
	}
	for _, block := range blockedCIDRs {
		if block.Contains(ip) {
			return true
		}
	}
	return false
}

// ValidatePublicRadioURL validates that a client-supplied public radio URL is safe
// against SSRF (no internal/private/loopback/metadata hosts such as 169.254.169.254).
// If lookupIP is nil, net.LookupIP is used.
func ValidatePublicRadioURL(rawURL string, lookupIP func(string) ([]net.IP, error)) error {
	rawURL = strings.TrimSpace(rawURL)
	if len(rawURL) == 0 || len(rawURL) > 2048 {
		return ErrInvalidRadioURL
	}
	u, err := url.Parse(rawURL)
	if err != nil {
		return ErrInvalidRadioURL
	}
	scheme := strings.ToLower(u.Scheme)
	if scheme != "http" && scheme != "https" {
		return ErrInvalidRadioURL
	}
	if u.User != nil {
		return ErrInvalidRadioURL
	}
	host := strings.ToLower(strings.TrimSuffix(u.Hostname(), "."))
	if host == "" {
		return ErrInvalidRadioURL
	}
	if host == "localhost" ||
		strings.HasSuffix(host, ".localhost") ||
		strings.HasSuffix(host, ".local") ||
		strings.HasSuffix(host, ".internal") ||
		strings.HasSuffix(host, ".arpa") {
		return ErrBlockedRadioURL
	}

	if ip := net.ParseIP(host); ip != nil {
		if IsBlockedIP(ip) {
			return ErrBlockedRadioURL
		}
		return nil
	}

	if lookupIP == nil {
		lookupIP = net.LookupIP
	}
	ips, err := lookupIP(host)
	if err != nil || len(ips) == 0 {
		return ErrBlockedRadioURL
	}
	for _, ip := range ips {
		if IsBlockedIP(ip) {
			return ErrBlockedRadioURL
		}
	}
	return nil
}

// ClassifyNetwork classifies an IP address as "lan" or "public".
func ClassifyNetwork(ip net.IP) string {
	if ip == nil {
		return "public"
	}
	if v4 := ip.To4(); v4 != nil {
		ip = v4
	}
	if ip.IsLoopback() || ip.IsPrivate() || ip.IsLinkLocalUnicast() {
		return "lan"
	}
	return "public"
}
