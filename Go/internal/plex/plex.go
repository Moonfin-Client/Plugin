// Package plex runs Moonbase as a companion service next to a Plex Media
// Server. Plex has no plugin system, so the companion serves the /Moonfin
// routes on its own port and checks each caller's Plex token with the server.
package plex

import (
	"bytes"
	"cmp"
	"context"
	"crypto/rand"
	"crypto/sha256"
	"crypto/subtle"
	"encoding/hex"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"log/slog"
	"math/big"
	"net/http"
	"net/url"
	"os"
	"path/filepath"
	"regexp"
	"sort"
	"strings"
	"sync"
	"time"

	"github.com/Moonfin-Client/Plugin/Go/internal/api"
	"github.com/Moonfin-Client/Plugin/Go/internal/smartsearch"
	"github.com/Moonfin-Client/Plugin/Go/internal/store"
)

type Config struct {
	// PMS is the Plex Media Server's address, such as http://192.168.1.10:32400.
	PMS string
	// PlexTV is plex.tv's address. Tests point it at a fake.
	PlexTV  string
	DataDir string
	Version string
	// SmartSearchHelper is the smart search helper program. Empty leaves smart search off.
	SmartSearchHelper string
	// FlagsDir holds the poster label flags. Empty serves none.
	FlagsDir string
	// WatchPartyDir holds the watch party invite page and its preview image
	// from shared/WatchParty.
	WatchPartyDir string
	// EmulatorJSDir holds the retro games player from shared/EmulatorJS.
	EmulatorJSDir string
	// SeasonalRules is shared/Seasonal/seasonal-holidays.json. Empty leaves
	// the seasonal row off.
	SeasonalRules string
}

// How long a checked token is trusted before Plex is asked again.
const identityTTL = 10 * time.Minute

type Companion struct {
	cfg      Config
	http     *http.Client
	clientID string
	api      *api.Server

	mu        sync.Mutex
	known     map[[32]byte]known
	machineID string
	owner     string

	party *partyState

	similar similarCache
}

type known struct {
	id    api.Identity
	until time.Time
}

func New(cfg Config) (*Companion, error) {
	cfg.PMS = strings.TrimRight(cfg.PMS, "/")
	if cfg.PlexTV == "" {
		cfg.PlexTV = "https://plex.tv"
	}
	storeDir := filepath.Join(cfg.DataDir, "store")
	if err := os.MkdirAll(storeDir, 0o700); err != nil {
		return nil, err
	}
	clientID, err := loadOrCreateClientID(filepath.Join(cfg.DataDir, "client-id"))
	if err != nil {
		return nil, err
	}
	c := &Companion{cfg: cfg, http: &http.Client{Timeout: 10 * time.Second}, clientID: clientID, known: map[[32]byte]known{}}
	var helper *smartsearch.Helper
	if cfg.SmartSearchHelper != "" {
		helper = smartsearch.New(cfg.SmartSearchHelper, cfg.DataDir)
	}
	c.api = api.NewServer(cfg.Version, api.Host{
		Name:           "Plex",
		KV:             store.FileKV{Dir: storeDir},
		Catalog:        c,
		Identify:       c.Identify,
		SmartSearch:    helper,
		FlagsDir:       cfg.FlagsDir,
		Pins:           true,
		WebServer:      cfg.PMS,
		SeerrPlexLogin: true,
		PlexTokenOwner: c.plexTokenOwner,
		Notify:         true,
		AnimeDir:       filepath.Join(cfg.DataDir, "anime"),
		SeasonalDir:    filepath.Join(cfg.DataDir, "seasonal"),
		SeasonalRules:  cfg.SeasonalRules,
	})
	c.startWatchParties()
	return c, nil
}

const plexGuideHost = "epg.provider.plex.tv"
const plexResponseLimit = 8 << 20

// LiveTvFreeGroups supplies the admin picker with the same Plex Cloud genre
// labels Moonfin uses, without making its browser call Plex across origins.
func (c *Companion) LiveTvFreeGroups(ctx context.Context, token string) ([]string, error) {
	get := func(path string, target any) error {
		status, body, err := c.get(ctx, "https://"+plexGuideHost+path, token,
			map[string]string{"X-Plex-Provider-Version": "7.2"})
		if err != nil {
			return err
		}
		if status != http.StatusOK {
			return fmt.Errorf("Plex guide replied %d", status)
		}
		decoder := json.NewDecoder(bytes.NewReader(body))
		decoder.UseNumber()
		if err := decoder.Decode(target); err != nil {
			return err
		}
		if _, err := decoder.Token(); err != io.EOF {
			return errors.New("Plex guide response has trailing data")
		}
		return nil
	}
	var provider struct {
		MediaProvider *struct {
			Feature []struct {
				Type              string `json:"type"`
				GridChannelFilter []struct {
					Key   any    `json:"genreRatingKey"`
					Title string `json:"title"`
				} `json:"GridChannelFilter"`
			} `json:"Feature"`
		} `json:"MediaProvider"`
	}
	var lineup struct {
		MediaContainer *struct {
			Channel []struct {
				DRM  bool  `json:"drm"`
				Keys []any `json:"genreRatingKeys"`
			} `json:"Channel"`
		} `json:"MediaContainer"`
	}
	if err := get("/", &provider); err != nil {
		return nil, err
	}
	if provider.MediaProvider == nil {
		return nil, errors.New("Plex guide response is missing its provider")
	}
	if err := get("/lineups/plex/channels", &lineup); err != nil {
		return nil, err
	}
	if lineup.MediaContainer == nil {
		return nil, errors.New("Plex guide response is missing its channel container")
	}
	used := map[string]bool{}
	for _, channel := range lineup.MediaContainer.Channel {
		if channel.DRM {
			continue
		}
		for _, key := range channel.Keys {
			if id := genreKey(key); id != "" {
				used[id] = true
			}
		}
	}
	unique := map[string]bool{}
	var groups []string
	for _, feature := range provider.MediaProvider.Feature {
		if feature.Type != "grid" {
			continue
		}
		for _, group := range feature.GridChannelFilter {
			name := strings.TrimSpace(group.Title)
			if name != "" && used[genreKey(group.Key)] && !unique[name] {
				unique[name] = true
				groups = append(groups, name)
			}
		}
	}
	sort.Strings(groups)
	return groups, nil
}

var genreDecimal = regexp.MustCompile(`^(-?)(0|[1-9][0-9]*)(?:\.([0-9]+))?(?:[eE]([+-]?[0-9]+))?$`)

// Compare numeric IDs by their significant digits and decimal exponent.
// This keeps every digit without expanding a short ID such as 1e1000000.
func genreKey(key any) string {
	raw, isString := key.(string)
	if !isString {
		number, ok := key.(json.Number)
		if !ok {
			return ""
		}
		raw = number.String()
	}
	if raw == "" {
		return ""
	}
	match := genreDecimal.FindStringSubmatch(raw)
	if match == nil || (isString && (match[4] != "" || strings.HasSuffix(match[3], "0"))) {
		return "string:" + raw // Preserve opaque or specially formatted string IDs.
	}
	digits := strings.TrimLeft(match[2]+match[3], "0")
	if digits == "" {
		if !isString {
			return "0"
		}
		return match[1] + "0"
	}
	significant := strings.TrimRight(digits, "0")
	var exponent big.Int
	if match[4] != "" {
		exponent.SetString(match[4], 10)
	}
	exponent.Add(&exponent, big.NewInt(int64(len(digits)-len(significant)-len(match[3]))))
	return match[1] + significant + "e" + exponent.String()
}

// loadOrCreateClientID keeps one X-Plex-Client-Identifier per install, so
// plex.tv lists the companion as a single device.
func loadOrCreateClientID(path string) (string, error) {
	if b, err := os.ReadFile(path); err == nil && len(strings.TrimSpace(string(b))) > 0 {
		return strings.TrimSpace(string(b)), nil
	}
	b := make([]byte, 16)
	if _, err := rand.Read(b); err != nil {
		return "", err
	}
	id := "moonbase-" + hex.EncodeToString(b)
	return id, os.WriteFile(path, []byte(id), 0o600)
}

func (c *Companion) ServeHTTP(w http.ResponseWriter, r *http.Request) {
	if strings.HasPrefix(r.URL.Path, "/Moonfin/") {
		// The Moonfin web app calls from its own origin. Callers sign with a
		// token header, never a cookie, so any origin may call.
		w.Header().Set("Access-Control-Allow-Origin", "*")
		if r.Method == http.MethodOptions {
			w.Header().Set("Access-Control-Allow-Headers", "Authorization, Content-Type, X-Plex-Token, X-Plex-Client-Identifier, X-Moonfin-Room-Token")
			w.Header().Set("Access-Control-Allow-Methods", "GET, POST, PUT, DELETE")
			w.Header().Set("Access-Control-Max-Age", "600")
			w.WriteHeader(http.StatusNoContent)
			return
		}
	}
	switch r.URL.Path {
	case "/":
		http.Redirect(w, r, "/admin", http.StatusFound)
		return
	case "/admin/signin":
		c.handleSignIn(w, r)
		return
	case "/admin/callback":
		c.handleCallback(w, r)
		return
	case "/admin":
		if _, err := c.Identify(r); errors.Is(err, api.ErrSignedOut) {
			http.Redirect(w, r, "/admin/signin", http.StatusFound)
			return
		}
	}
	if c.serveWatchParty(w, r) {
		return
	}
	c.api.ServeHTTP(w, r)
}

const cookieToken = "moonbase_token"

var mediaBrowserToken = regexp.MustCompile(`(?:^|[\s,])Token="([^"]+)"`)

// tokenFrom finds the caller's Plex token. Moonfin sends it as X-Plex-Token,
// in the query for image URLs, or in the MediaBrowser header its plugin calls
// share with Jellyfin. The admin page signs with a cookie.
func tokenFrom(r *http.Request) (token string, cookie bool) {
	if t := r.Header.Get("X-Plex-Token"); t != "" {
		return t, false
	}
	if t := r.URL.Query().Get("X-Plex-Token"); t != "" {
		return t, false
	}
	if m := mediaBrowserToken.FindStringSubmatch(r.Header.Get("Authorization")); m != nil {
		return m[1], false
	}
	if ck, err := r.Cookie(cookieToken); err == nil && ck.Value != "" {
		return ck.Value, true
	}
	return "", false
}

// sameOrigin reports whether a browser request came from the companion's own
// pages. Another site on the same host counts as same-site, so SameSite alone
// wouldn't stop it posting with the admin's cookie.
func sameOrigin(r *http.Request) bool {
	origin := r.Header.Get("Origin")
	if origin == "" {
		return r.Header.Get("Sec-Fetch-Site") == "" || r.Header.Get("Sec-Fetch-Site") == "same-origin"
	}
	u, err := url.Parse(origin)
	return err == nil && u.Host == publicHost(r)
}

// publicHost is the host the browser used. A reverse proxy that rewrites Host
// passes the original on as X-Forwarded-Host. A cross-site page can't set
// that header, so trusting it doesn't weaken sameOrigin.
func publicHost(r *http.Request) string {
	if h := r.Header.Get("X-Forwarded-Host"); h != "" {
		return strings.TrimSpace(strings.Split(h, ",")[0])
	}
	return r.Host
}

// Identify checks the caller's token with Plex and remembers the answer for
// a while, so a busy app doesn't ask Plex on every call.
func (c *Companion) Identify(r *http.Request) (api.Identity, error) {
	token, cookie := tokenFrom(r)
	if token == "" {
		return api.Identity{}, api.ErrSignedOut
	}
	if cookie && r.Method != http.MethodGet && r.Method != http.MethodHead && !sameOrigin(r) {
		return api.Identity{}, api.ErrSignedOut
	}
	key := sha256.Sum256([]byte(token))
	now := time.Now()
	c.mu.Lock()
	k, ok := c.known[key]
	c.mu.Unlock()
	if ok && now.Before(k.until) {
		return k.id, nil
	}
	id, err := c.lookup(r.Context(), token)
	if err != nil {
		if errors.Is(err, api.ErrSignedOut) && err != api.ErrSignedOut {
			slog.WarnContext(r.Context(), "refused a Plex token", "path", r.URL.Path, "reason", err)
		}
		return api.Identity{}, err
	}
	c.mu.Lock()
	if len(c.known) > 1000 {
		for k, v := range c.known {
			if now.After(v.until) {
				delete(c.known, k)
			}
		}
	}
	c.known[key] = known{id: id, until: now.Add(identityTTL)}
	c.mu.Unlock()
	return id, nil
}

var errUnknownToken = errors.New("plex.tv doesn't know this token")

// lookup asks the server whether the token may use it and whether it's the
// owner's, then asks plex.tv whose it is. A member's server token is often
// unknown to plex.tv, so it's then looked up in the owner's share list.
func (c *Companion) lookup(ctx context.Context, token string) (api.Identity, error) {
	status, _, err := c.get(ctx, c.cfg.PMS+"/myplex/account", token)
	switch {
	case err != nil:
		return api.Identity{}, fmt.Errorf("reach Plex: %w", err)
	case status == http.StatusUnauthorized:
		return api.Identity{}, api.ErrSignedOut
	case status != http.StatusOK && status != http.StatusForbidden:
		return api.Identity{}, fmt.Errorf("plex answered %d to /myplex/account", status)
	}
	userID, name, err := c.plexTVUser(ctx, token)
	if errors.Is(err, errUnknownToken) {
		userID, name, err = c.sharedUser(ctx, token)
	}
	if err != nil {
		return api.Identity{}, err
	}
	return api.Identity{UserID: userID, Admin: status == http.StatusOK, UserName: name, Token: token}, nil
}

func (c *Companion) plexTVUser(ctx context.Context, token string) (int, string, error) {
	status, body, err := c.get(ctx, c.cfg.PlexTV+"/api/v2/user", token)
	if err != nil {
		return 0, "", fmt.Errorf("reach plex.tv: %w", err)
	}
	if status == http.StatusUnauthorized {
		return 0, "", errUnknownToken
	}
	if status != http.StatusOK {
		return 0, "", fmt.Errorf("plex.tv answered %d to /api/v2/user", status)
	}
	var u struct {
		ID       int    `json:"id"`
		Username string `json:"username"`
		Title    string `json:"title"`
	}
	if err := json.Unmarshal(body, &u); err != nil || u.ID <= 0 {
		return 0, "", fmt.Errorf("plex.tv sent an unreadable user: %v", err)
	}
	return u.ID, cmp.Or(u.Username, u.Title), nil
}

// plexTokenOwner is the plex.tv account id a token belongs to.
func (c *Companion) plexTokenOwner(ctx context.Context, token string) (int, error) {
	id, _, err := c.plexTVUser(ctx, token)
	if errors.Is(err, errUnknownToken) {
		return 0, fmt.Errorf("%w: %w", api.ErrSignedOut, err)
	}
	return id, err
}

func (c *Companion) sharedUser(ctx context.Context, token string) (int, string, error) {
	owner := c.ownerToken()
	if owner == "" {
		return 0, "", fmt.Errorf("%w: the server owner hasn't signed in to the Moonbase admin page, so shared users can't be named yet", api.ErrSignedOut)
	}
	shares, err := c.shareList(ctx, owner)
	if err != nil {
		return 0, "", err
	}
	for _, s := range shares {
		if s.UserID > 0 && subtle.ConstantTimeCompare([]byte(s.AccessToken), []byte(token)) == 1 {
			name := cmp.Or(s.Username, s.Email)
			if name == "" {
				name = c.homeTitle(ctx, owner, s.UserID)
			}
			return s.UserID, name, nil
		}
	}
	return 0, "", fmt.Errorf("%w: the token isn't the owner's and isn't in the server's share list", api.ErrSignedOut)
}

// homeTitle names a managed Home member, who has no username or email. A
// failed lookup only leaves the name blank.
func (c *Companion) homeTitle(ctx context.Context, owner string, userID int) string {
	status, body, err := c.get(ctx, c.cfg.PlexTV+"/api/v2/home/users", owner)
	if err != nil || status != http.StatusOK {
		return ""
	}
	var v struct {
		Users []struct {
			ID    int    `json:"id"`
			Title string `json:"title"`
		} `json:"users"`
	}
	if json.Unmarshal(body, &v) != nil {
		return ""
	}
	for _, u := range v.Users {
		if u.ID == userID {
			return u.Title
		}
	}
	return ""
}

func (c *Companion) machineIdentifier(ctx context.Context) (string, error) {
	c.mu.Lock()
	id := c.machineID
	c.mu.Unlock()
	if id != "" {
		return id, nil
	}
	status, body, err := c.get(ctx, c.cfg.PMS+"/identity", "")
	if err != nil || status != http.StatusOK {
		return "", fmt.Errorf("read the server's identity: status %d, %v", status, err)
	}
	var v struct {
		MediaContainer struct {
			MachineIdentifier string `json:"machineIdentifier"`
		} `json:"MediaContainer"`
	}
	if err := json.Unmarshal(body, &v); err != nil || v.MediaContainer.MachineIdentifier == "" {
		return "", fmt.Errorf("the server sent no machineIdentifier: %v", err)
	}
	c.mu.Lock()
	c.machineID = v.MediaContainer.MachineIdentifier
	c.mu.Unlock()
	return v.MediaContainer.MachineIdentifier, nil
}

// Libraries lists the caller's libraries, asking Plex as the caller so a
// shared user only sees what's shared with them.
func (c *Companion) Libraries(ctx context.Context, caller api.Identity) ([]api.Library, error) {
	status, body, err := c.get(ctx, c.cfg.PMS+"/library/sections", caller.Token)
	if err != nil || status != http.StatusOK {
		return nil, fmt.Errorf("list libraries: status %d, %v", status, err)
	}
	var v struct {
		MediaContainer struct {
			Directory []struct {
				Key   string `json:"key"`
				Title string `json:"title"`
				Type  string `json:"type"`
			} `json:"Directory"`
		} `json:"MediaContainer"`
	}
	if err := json.Unmarshal(body, &v); err != nil {
		return nil, err
	}
	out := []api.Library{}
	for _, d := range v.MediaContainer.Directory {
		out = append(out, api.Library{ID: d.Key, Name: d.Title, MediaType: plexTypes[d.Type]})
	}
	return out, nil
}

// Genres lists the genres of the caller's movie and show libraries, asking
// Plex as the caller. Ids are the app's own for a Plex genre, "genre-" and
// the tag's key, which Plex keeps the same in every library.
func (c *Companion) Genres(ctx context.Context, caller api.Identity) ([]api.Genre, error) {
	libs, err := c.Libraries(ctx, caller)
	if err != nil {
		return nil, err
	}
	out := []api.Genre{}
	for _, l := range libs {
		if l.MediaType != "movie" && l.MediaType != "tv" {
			continue
		}
		status, body, err := c.get(ctx, c.cfg.PMS+"/library/sections/"+url.PathEscape(l.ID)+"/genre", caller.Token)
		if err != nil || status != http.StatusOK {
			return nil, fmt.Errorf("list genres of library %s: status %d, %v", l.ID, status, err)
		}
		var v struct {
			MediaContainer struct {
				Directory []struct {
					Key   json.RawMessage `json:"key"`
					Title string          `json:"title"`
				} `json:"Directory"`
			} `json:"MediaContainer"`
		}
		if err := json.Unmarshal(body, &v); err != nil {
			return nil, err
		}
		for _, d := range v.MediaContainer.Directory {
			// PMS sends the key as a string, but a number reads the same.
			if key := strings.Trim(string(d.Key), `"`); key != "" {
				out = append(out, api.Genre{ID: "genre-" + key, Name: d.Title})
			}
		}
	}
	return out, nil
}

// plexTypes maps Plex's library types to the ones the admin page knows.
var plexTypes = map[string]string{"movie": "movie", "show": "tv", "artist": "music", "photo": "photos"}

func (c *Companion) get(ctx context.Context, rawURL, token string, headers ...map[string]string) (int, []byte, error) {
	return c.do(ctx, http.MethodGet, rawURL, token, headers...)
}

// do calls Plex or plex.tv with the companion's own client headers. The token
// goes in a header, never the URL, so it stays out of logs.
func (c *Companion) do(ctx context.Context, method, rawURL, token string, headers ...map[string]string) (int, []byte, error) {
	req, err := http.NewRequestWithContext(ctx, method, rawURL, nil)
	if err != nil {
		return 0, nil, err
	}
	req.Header.Set("Accept", "application/json")
	req.Header.Set("X-Plex-Client-Identifier", c.clientID)
	req.Header.Set("X-Plex-Product", "Moonbase")
	req.Header.Set("X-Plex-Version", c.cfg.Version)
	for _, extra := range headers {
		for key, value := range extra {
			req.Header.Set(key, value)
		}
	}
	if token != "" {
		req.Header.Set("X-Plex-Token", token)
	}
	client := c.http
	readLimit := int64(plexResponseLimit)
	if req.URL.Scheme == "https" && req.URL.Host == plexGuideHost {
		// The guide decoder must distinguish the end of the body from truncation.
		readLimit++
		guideClient := *client
		guideClient.CheckRedirect = func(next *http.Request, via []*http.Request) error {
			if len(via) >= 10 || next.URL.Scheme != "https" || next.URL.User != nil ||
				!strings.EqualFold(next.URL.Hostname(), plexGuideHost) ||
				(next.URL.Port() != "" && next.URL.Port() != "443") {
				return http.ErrUseLastResponse
			}
			return nil
		}
		client = &guideClient
	}
	resp, err := client.Do(req)
	if err != nil {
		return 0, nil, err
	}
	defer resp.Body.Close()
	body, err := io.ReadAll(io.LimitReader(resp.Body, readLimit))
	if len(body) > plexResponseLimit {
		return resp.StatusCode, nil, errors.New("Plex guide response exceeds 8 MiB")
	}
	return resp.StatusCode, body, err
}

func (c *Companion) ownerToken() string {
	c.mu.Lock()
	defer c.mu.Unlock()
	if c.owner == "" {
		if b, err := os.ReadFile(filepath.Join(c.cfg.DataDir, "owner-token")); err == nil {
			c.owner = strings.TrimSpace(string(b))
		}
	}
	return c.owner
}

func (c *Companion) saveOwnerToken(token string) error {
	if err := os.WriteFile(filepath.Join(c.cfg.DataDir, "owner-token"), []byte(token), 0o600); err != nil {
		return err
	}
	c.mu.Lock()
	c.owner = token
	c.mu.Unlock()
	return nil
}
