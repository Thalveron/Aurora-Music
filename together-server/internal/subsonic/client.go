package subsonic

import (
	"context"
	"crypto/md5"
	"crypto/rand"
	"encoding/hex"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"net/http"
	"net/url"
	"strings"
	"time"
)

var (
	ErrMissingCredentials = errors.New("missing subsonic credentials")
	ErrUnauthorized       = errors.New("subsonic authentication failed")
	ErrUpstreamUnset      = errors.New("subsonic upstream URL is not configured")
	ErrUpstreamError      = errors.New("subsonic upstream error")
)

// Credentials holds Subsonic/Navidrome user credentials for verification or upstream proxy.
// It intentionally prevents JSON marshaling so credentials can never leak into API responses.
type Credentials struct {
	Username string `json:"-"`
	Password string `json:"-"`
	Token    string `json:"-"`
	Salt     string `json:"-"`
	Version  string `json:"-"`
	Client   string `json:"-"`
}

// MarshalJSON redacts credentials if accidentally marshaled.
func (Credentials) MarshalJSON() ([]byte, error) {
	return []byte(`"[REDACTED]"`), nil
}

// String redacts credentials if accidentally logged.
func (Credentials) String() string {
	return "[REDACTED]"
}

// Clone returns a shallow copy of credentials.
func (c Credentials) Clone() *Credentials {
	cp := c
	return &cp
}

// Valid reports whether the credentials contain a username and either password or token+salt.
func (c Credentials) Valid() bool {
	if strings.TrimSpace(c.Username) == "" {
		return false
	}
	if c.Password != "" {
		return true
	}
	return c.Token != "" && c.Salt != ""
}

// Verifier verifies Navidrome/Subsonic user credentials without requiring admin privileges.
type Verifier interface {
	VerifyUser(ctx context.Context, creds Credentials) (string, error)
}

// ProxyUpstream fetches single-track audio, cover art, or lyrics from the configured Subsonic server.
type ProxyUpstream interface {
	OpenStream(ctx context.Context, subsonicID string, overrideCreds *Credentials, rangeHeader string) (*http.Response, error)
	OpenCover(ctx context.Context, coverArtID string, overrideCreds *Credentials) (*http.Response, error)
	OpenLyrics(ctx context.Context, subsonicID, artist, title string, overrideCreds *Credentials) (*http.Response, error)
}

// Client implements Verifier and ProxyUpstream against a Navidrome/Subsonic server.
type Client struct {
	baseURL       string
	clientName    string
	apiVersion    string
	guestCreds    *Credentials
	apiHTTPClient *http.Client
	streamClient  *http.Client
}

func NewClient(baseURL, clientName, apiVersion string, guestCreds *Credentials, apiTimeout, streamTimeout time.Duration) *Client {
	if clientName == "" {
		clientName = "AuroraTogether"
	}
	if apiVersion == "" {
		apiVersion = "1.16.1"
	}
	if apiTimeout <= 0 {
		apiTimeout = 10 * time.Second
	}
	if streamTimeout <= 0 {
		streamTimeout = 30 * time.Minute
	}
	var gc *Credentials
	if guestCreds != nil && guestCreds.Valid() {
		gc = guestCreds.Clone()
	}
	noRedirect := func(_ *http.Request, _ []*http.Request) error {
		return http.ErrUseLastResponse
	}
	return &Client{
		baseURL:       strings.TrimRight(baseURL, "/"),
		clientName:    clientName,
		apiVersion:    apiVersion,
		guestCreds:    gc,
		apiHTTPClient: &http.Client{Timeout: apiTimeout, CheckRedirect: noRedirect},
		streamClient:  &http.Client{Timeout: streamTimeout, CheckRedirect: noRedirect},
	}
}

// HasGuestProxyAccount reports whether a dedicated read-only guest proxy account is configured.
func (c *Client) HasGuestProxyAccount() bool {
	return c.guestCreds != nil && c.guestCreds.Valid()
}

type subsonicPingEnvelope struct {
	Response struct {
		Status string `json:"status"`
		Error  *struct {
			Code    int    `json:"code"`
			Message string `json:"message"`
		} `json:"error"`
	} `json:"subsonic-response"`
}

// VerifyUser validates the user's Navidrome/Subsonic credentials via /rest/ping.view.
func (c *Client) VerifyUser(ctx context.Context, creds Credentials) (string, error) {
	if c.baseURL == "" {
		return "", ErrUpstreamUnset
	}
	if !creds.Valid() {
		return "", ErrMissingCredentials
	}

	endpoint, err := c.buildURL("/rest/ping.view", creds, url.Values{"f": {"json"}})
	if err != nil {
		return "", err
	}

	req, err := http.NewRequestWithContext(ctx, http.MethodGet, endpoint, nil)
	if err != nil {
		return "", err
	}
	resp, err := c.apiHTTPClient.Do(req)
	if err != nil {
		return "", fmt.Errorf("%w: ping request failed", ErrUpstreamError)
	}
	defer resp.Body.Close()

	if resp.StatusCode == http.StatusUnauthorized || resp.StatusCode == http.StatusForbidden {
		return "", ErrUnauthorized
	}
	if resp.StatusCode < 200 || resp.StatusCode >= 300 {
		return "", fmt.Errorf("%w: unexpected status %d", ErrUpstreamError, resp.StatusCode)
	}

	body, err := io.ReadAll(io.LimitReader(resp.Body, 16*1024))
	if err != nil {
		return "", fmt.Errorf("%w: read ping body failed", ErrUpstreamError)
	}
	var env subsonicPingEnvelope
	if err := json.Unmarshal(body, &env); err != nil {
		return "", fmt.Errorf("%w: invalid ping JSON", ErrUpstreamError)
	}
	if strings.ToLower(env.Response.Status) != "ok" {
		return "", ErrUnauthorized
	}
	return strings.TrimSpace(creds.Username), nil
}

func (c *Client) selectProxyCreds(overrideCreds *Credentials) (*Credentials, error) {
	if c.guestCreds != nil && c.guestCreds.Valid() {
		return c.guestCreds, nil
	}
	if overrideCreds != nil && overrideCreds.Valid() {
		return overrideCreds, nil
	}
	return nil, ErrMissingCredentials
}

func (c *Client) OpenStream(ctx context.Context, subsonicID string, overrideCreds *Credentials, rangeHeader string) (*http.Response, error) {
	if c.baseURL == "" {
		return nil, ErrUpstreamUnset
	}
	creds, err := c.selectProxyCreds(overrideCreds)
	if err != nil {
		return nil, err
	}
	endpoint, err := c.buildURL("/rest/stream.view", *creds, url.Values{
		"id": {subsonicID},
	})
	if err != nil {
		return nil, err
	}
	req, err := http.NewRequestWithContext(ctx, http.MethodGet, endpoint, nil)
	if err != nil {
		return nil, err
	}
	if rangeHeader != "" {
		req.Header.Set("Range", rangeHeader)
	}
	resp, err := c.streamClient.Do(req)
	if err != nil {
		return nil, redactSubsonicErr(err)
	}
	return resp, nil
}

func (c *Client) OpenCover(ctx context.Context, coverArtID string, overrideCreds *Credentials) (*http.Response, error) {
	if c.baseURL == "" {
		return nil, ErrUpstreamUnset
	}
	creds, err := c.selectProxyCreds(overrideCreds)
	if err != nil {
		return nil, err
	}
	endpoint, err := c.buildURL("/rest/getCoverArt.view", *creds, url.Values{
		"id":   {coverArtID},
		"size": {"600"},
	})
	if err != nil {
		return nil, err
	}
	req, err := http.NewRequestWithContext(ctx, http.MethodGet, endpoint, nil)
	if err != nil {
		return nil, err
	}
	resp, err := c.apiHTTPClient.Do(req)
	if err != nil {
		return nil, redactSubsonicErr(err)
	}
	return resp, nil
}

func (c *Client) OpenLyrics(ctx context.Context, subsonicID, artist, title string, overrideCreds *Credentials) (*http.Response, error) {
	if c.baseURL == "" {
		return nil, ErrUpstreamUnset
	}
	creds, err := c.selectProxyCreds(overrideCreds)
	if err != nil {
		return nil, err
	}
	// Prefer OpenSubsonic getLyricsBySongId.view when subsonicID is available.
	if subsonicID != "" {
		endpoint, err := c.buildURL("/rest/getLyricsBySongId.view", *creds, url.Values{
			"id": {subsonicID},
			"f":  {"json"},
		})
		if err != nil {
			return nil, err
		}
		req, err := http.NewRequestWithContext(ctx, http.MethodGet, endpoint, nil)
		if err != nil {
			return nil, err
		}
		resp, err := c.apiHTTPClient.Do(req)
		if err == nil && resp.StatusCode >= 200 && resp.StatusCode < 300 {
			return resp, nil
		}
		if resp != nil {
			resp.Body.Close()
		}
	}

	params := url.Values{"f": {"json"}}
	if artist != "" {
		params.Set("artist", artist)
	}
	if title != "" {
		params.Set("title", title)
	}
	endpoint, err := c.buildURL("/rest/getLyrics.view", *creds, params)
	if err != nil {
		return nil, err
	}
	req, err := http.NewRequestWithContext(ctx, http.MethodGet, endpoint, nil)
	if err != nil {
		return nil, err
	}
	resp, err := c.apiHTTPClient.Do(req)
	if err != nil {
		return nil, redactSubsonicErr(err)
	}
	return resp, nil
}

func (c *Client) buildURL(path string, creds Credentials, extra url.Values) (string, error) {
	u, err := url.Parse(c.baseURL + path)
	if err != nil {
		return "", err
	}
	q := u.Query()
	for k, vals := range extra {
		for _, v := range vals {
			q.Add(k, v)
		}
	}
	q.Set("u", strings.TrimSpace(creds.Username))
	if creds.Token != "" && creds.Salt != "" {
		q.Set("t", creds.Token)
		q.Set("s", creds.Salt)
	} else {
		// Always convert password into Subsonic token+salt so plaintext password is never sent.
		salt := randomHexSalt(6)
		sum := md5.Sum([]byte(creds.Password + salt))
		q.Set("t", hex.EncodeToString(sum[:]))
		q.Set("s", salt)
	}
	v := creds.Version
	if v == "" {
		v = c.apiVersion
	}
	cl := creds.Client
	if cl == "" {
		cl = c.clientName
	}
	q.Set("v", v)
	q.Set("c", cl)
	u.RawQuery = q.Encode()
	return u.String(), nil
}

func randomHexSalt(n int) string {
	b := make([]byte, n)
	_, _ = rand.Read(b)
	return hex.EncodeToString(b)
}

func redactSubsonicErr(err error) error {
	if err == nil {
		return nil
	}
	if uerr, ok := err.(*url.Error); ok {
		cleanURL := uerr.URL
		if parsed, perr := url.Parse(uerr.URL); perr == nil {
			q := parsed.Query()
			for _, secretKey := range []string{"u", "p", "t", "s", "password", "token", "salt"} {
				if q.Has(secretKey) {
					q.Set(secretKey, "***")
				}
			}
			parsed.RawQuery = q.Encode()
			cleanURL = parsed.String()
		}
		return &url.Error{Op: uerr.Op, URL: cleanURL, Err: uerr.Err}
	}
	return err
}
