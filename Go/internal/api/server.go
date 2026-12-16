// Package api serves Moonbase's /Moonfin routes as a plain net/http handler.
// Each host (Silo, the Plex companion) supplies storage, the catalog and who
// is calling.
package api

import (
	"context"
	"encoding/json"
	"errors"
	"io/fs"
	"log/slog"
	"net/http"
	"sync"

	"github.com/Moonfin-Client/Plugin/Go/internal/smartsearch"
	"github.com/Moonfin-Client/Plugin/Go/internal/store"
)

// Host is what a server gives Moonbase.
type Host struct {
	// Name is the server's name in replies and on the admin page.
	Name    string
	KV      store.KV
	Catalog Catalog
	// Identify says who is calling, or ErrSignedOut.
	Identify func(*http.Request) (Identity, error)
	// AdminBackURL is where the admin page's back arrow goes. Empty hides it.
	AdminBackURL string
	// SmartSearch runs the smart search engine. Nil leaves smart search off.
	SmartSearch *smartsearch.Helper
	// FlagsDir holds the poster label flags as flag-xx.svg and .webp. Empty
	// serves none.
	FlagsDir string
	// Pins serves Moonbase's own per-account PINs. Silo keeps PINs on its
	// profiles, and the apps use those when these routes answer 404.
	Pins bool
	// WebPluginMode tells Moonfin Web it was served by the server it signs in
	// to, so it connects there. WebServer is the address it offers otherwise.
	WebPluginMode bool
	WebServer     string
	// Web is the Moonfin Web bundle. Nil uses the one built in.
	Web fs.FS
	// SeerrPlexLogin lets callers sign in to Seerr with their Plex account,
	// since UserID is their plex.tv account id.
	SeerrPlexLogin bool
	// PlexTokenOwner says whose plex.tv account a Plex token belongs to. The
	// Seerr Plex sign-in uses it to check that the token is the caller's own,
	// since Seerr leaves plexId out of what it sends back. Nil refuses Plex
	// sign-ins.
	PlexTokenOwner func(ctx context.Context, token string) (int, error)
	// Notify holds the settings stream open and sends phone pushes. Silo
	// buffers each plugin response, so it leaves this off.
	Notify bool
	// AnimeDir keeps the anime markers' caches and log. Empty, or a catalog
	// that isn't an AnimeCatalog, leaves the markers off.
	AnimeDir string
	// SeasonalDir keeps the seasonal row's keywords and suggestions, and
	// SeasonalRules is shared/Seasonal/seasonal-holidays.json. Either one
	// empty, or a catalog that isn't a SeasonalCatalog, leaves the row off.
	SeasonalDir   string
	SeasonalRules string
	// Avatars is the avatar pack: avatars.json, full/ and thumbs/. Nil, or a
	// pack without avatars.json, serves none.
	Avatars fs.FS
}

var ErrSignedOut = errors.New("caller isn't signed in")

type Server struct {
	version  string
	name     string
	backURL  string
	kv       store.KV
	catalog  Catalog
	identify func(*http.Request) (Identity, error)
	flagsDir string
	pins     bool
	mux      *http.ServeMux
	ext      external

	web           fs.FS
	webDate       string
	webServer     string
	webPluginMode bool

	// mu serializes every read-modify-write of stored settings.
	mu sync.Mutex

	// native holds what Silo kept from its old plugin form (legacy_form.go).
	nativeMu sync.RWMutex
	native   map[string]M

	smart smartState

	arrCache ttlCache

	// pinMu serializes PIN changes apart from mu, since each check runs a
	// deliberately slow hash.
	pinMu sync.Mutex

	logUploads uploadBudgets
	// clientLogMu serializes changes to the kept client reports.
	clientLogMu sync.Mutex

	// seerrMu guards the stored Seerr sessions.
	seerrMu        sync.Mutex
	seerrPlexLogin bool
	plexTokenOwner func(context.Context, string) (int, error)

	notify      notifier
	center      notifyCenter
	kidsAsks    kidsAskStore
	webhook     seerrProvisioner
	remindersMu sync.Mutex
	anime       *animeMarkers
	seasonal    *seasonalRow
	avatars     *avatarPack
	release     *releaseInfo
}

func NewServer(version string, h Host) *Server {
	if version == "" {
		version = "0.0.0-dev"
	}
	s := &Server{version: version, name: h.Name, backURL: h.AdminBackURL, kv: h.KV, catalog: h.Catalog,
		identify: h.Identify, flagsDir: h.FlagsDir, pins: h.Pins, mux: http.NewServeMux(), ext: newExternal(), arrCache: ttlCache{m: map[string]cached{}},
		web: h.Web, webServer: h.WebServer, webPluginMode: h.WebPluginMode, seerrPlexLogin: h.SeerrPlexLogin,
		plexTokenOwner: h.PlexTokenOwner}
	if s.web == nil {
		s.web = bundledWeb()
	}
	s.webDate = bundleDate(s.web)
	s.notify.on = h.Notify
	s.smart.helper = h.SmartSearch
	s.anime = newAnimeMarkers(h.AnimeDir, h.Catalog)
	s.seasonal = newSeasonalRow(h.SeasonalDir, h.SeasonalRules, h.Catalog)
	s.avatars = newAvatarPack(h.Avatars)
	s.release = newReleaseInfo(s)
	s.routes()
	if h.SmartSearch != nil {
		s.scheduleSmartSearch()
	}
	if catalog, ok := h.Catalog.(ReminderCatalog); ok {
		go s.watchReminders(catalog)
		if s.notify.on {
			go s.watchNewMedia(catalog, newNewMediaWatch(newMediaNow()))
		}
	}
	if s.anime != nil {
		s.scheduleAnimeMarkers()
	}
	if s.seasonal != nil {
		s.scheduleSeasonalKeywords()
	}
	if catalog, ok := h.Catalog.(ReleaseCatalog); ok {
		s.scheduleReleaseInfo(catalog)
	}
	return s
}

func (s *Server) routes() {
	s.mux.HandleFunc("GET /Moonfin/Ping", s.user(s.handlePing))
	s.mux.HandleFunc("GET /Moonfin/Whoami", s.user(s.handleWhoami))
	s.mux.HandleFunc("GET /Moonfin/Genres", s.user(s.handleGenres))
	s.mux.HandleFunc("POST /Moonfin/ClientLog/Document", s.user(s.handleClientLog))
	s.webRoutes()
	s.mux.HandleFunc("GET /{$}", s.user(s.handleHome))
	s.settingsRoutes()
	s.externalRoutes()
	s.messageRoutes()
	s.adminRoutes()
	s.themeRoutes()
	s.collectionRoutes()
	s.watchPartyRoutes()
	s.smartRoutes()
	s.calendarRoutes()
	s.reminderRoutes()
	s.notificationRoutes()
	s.notifyCenterRoutes()
	s.seerrWebhookRoutes()
	s.customRowRoutes()
	s.arrQueueRoutes()
	s.seerrRoutes()
	s.posterBadgeRoutes()
	s.releaseInfoRoutes()
	s.miniGameRoutes()
	s.similarRoutes()
	s.animeMarkerRoutes()
	s.gameRoutes()
	s.seasonalRoutes()
	s.avatarRoutes()
	if s.pins {
		s.pinRoutes()
	}
}

func (s *Server) ServeHTTP(w http.ResponseWriter, r *http.Request) { s.mux.ServeHTTP(w, r) }

// Identity is who the host says is calling.
type Identity struct {
	UserID int
	// Admin is the host's acting-admin decision. On Silo that's an admin
	// account through its primary profile, the rule Silo's own admin API
	// applies.
	Admin    bool
	UserName string
	// ProfileID is empty on hosts without profiles, and the profile's name
	// keys its settings instead.
	ProfileID   string
	ProfileName string
	// Primary is the account's own profile, the one named after it. Hosts
	// without profiles leave it false.
	Primary bool
	// Token is the caller's own server token, for a host whose catalog reads
	// as the caller (Plex). Never put it in a reply or a log.
	Token string
}

type identityKey struct{}

func callerOf(r *http.Request) Identity {
	id, _ := r.Context().Value(identityKey{}).(Identity)
	return id
}

// user only lets signed-in callers through. On Silo this repeats the check
// Silo's proxy makes on routes declared "authenticated".
func (s *Server) user(next http.HandlerFunc) http.HandlerFunc {
	return func(w http.ResponseWriter, r *http.Request) {
		id, err := s.identify(r)
		if errors.Is(err, ErrSignedOut) {
			writeError(w, http.StatusUnauthorized, "Sign in to "+s.name+" first.")
			return
		}
		if err != nil {
			logError(r, "identify caller", err)
			writeError(w, http.StatusBadGateway, s.name+" didn't say who is signed in. Check that it's running.")
			return
		}
		next(w, r.WithContext(context.WithValue(r.Context(), identityKey{}, id)))
	}
}

func (s *Server) admin(next http.HandlerFunc) http.HandlerFunc {
	return s.user(func(w http.ResponseWriter, r *http.Request) {
		if !callerOf(r).Admin {
			writeError(w, http.StatusForbidden, "Only a "+s.name+" admin can do this.")
			return
		}
		next(w, r)
	})
}

func writeJSON(w http.ResponseWriter, status int, v any) {
	w.Header().Set("Content-Type", "application/json; charset=utf-8")
	w.WriteHeader(status)
	_ = json.NewEncoder(w).Encode(v)
}

func writeError(w http.ResponseWriter, status int, message string) {
	writeJSON(w, status, map[string]any{"Error": message})
}

func logError(r *http.Request, msg string, err error) {
	slog.ErrorContext(r.Context(), msg, "path", r.URL.Path, "error", err)
}
