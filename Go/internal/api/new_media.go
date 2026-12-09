package api

import (
	"context"
	"log/slog"
	"strconv"
	"strings"
	"time"
)

// New Media polls the libraries, gathers a show's new episodes into one
// notification, and tells each account only about what it can open, in the
// libraries it picked.

// WatchingCatalog tells whether an account watches a show, for "Only shows I
// watch". Hosts without it count every show as watched.
type WatchingCatalog interface {
	Watching(ctx context.Context, userID int, seriesID string) (bool, error)
}

const (
	newMediaPoll = 30 * time.Second
	// An item shows up in the listing a little after its added time, so each
	// poll looks back this far and skips what it already saw.
	newMediaLookback = 3 * time.Minute
	// A group goes out once nothing has joined it for this long, or once it
	// has waited this long during a long import.
	newMediaQuiet      = time.Minute
	newMediaMaxPending = 5 * time.Minute
	// More groups than this for one account in one go become a summary.
	newMediaMaxGroups = 5
)

// newMediaNow is New Media's clock, which tests move.
var newMediaNow = time.Now

type newMediaGroup struct {
	movie bool
	name  string
	year  int
	// routeID is the movie or the show, and itemID one item in the group
	// whose access is checked.
	routeID, itemID, libraryID string
	count                      int
	first, last                time.Time
}

type newMediaWatch struct {
	// since is when Moonbase started, so what was already in the libraries
	// isn't announced.
	since   time.Time
	seen    map[string]time.Time
	pending map[string]*newMediaGroup
}

func newNewMediaWatch(now time.Time) *newMediaWatch {
	return &newMediaWatch{since: now, seen: map[string]time.Time{}, pending: map[string]*newMediaGroup{}}
}

func (s *Server) watchNewMedia(catalog ReminderCatalog, w *newMediaWatch) {
	for range time.Tick(newMediaPoll) {
		s.pollNewMedia(context.Background(), catalog, w)
	}
}

func (s *Server) pollNewMedia(ctx context.Context, catalog ReminderCatalog, w *newMediaWatch) {
	now := newMediaNow()
	since := now.Add(-newMediaLookback)
	if since.Before(w.since) {
		since = w.since
	}
	arrivals, err := catalog.RecentArrivals(ctx, since)
	if err != nil {
		slog.WarnContext(ctx, "newMedia: read what arrived in the library", "error", err)
	}
	for _, a := range arrivals {
		if _, ok := w.seen[a.ItemID]; ok {
			continue
		}
		w.seen[a.ItemID] = now
		key := "movie:" + a.ItemID
		g := &newMediaGroup{movie: true, name: a.Title, year: a.Year, routeID: a.ItemID}
		if a.IsEpisode {
			if a.SeriesID == "" {
				continue
			}
			key = "series:" + a.SeriesID
			g = &newMediaGroup{name: a.SeriesTitle, routeID: a.SeriesID}
		}
		if p := w.pending[key]; p != nil {
			p.count++
			p.last = now
			continue
		}
		g.itemID, g.libraryID, g.count, g.first, g.last = a.ItemID, a.LibraryID, 1, now, now
		w.pending[key] = g
	}
	for id, at := range w.seen {
		if now.Sub(at) > 2*newMediaLookback {
			delete(w.seen, id)
		}
	}
	var due []*newMediaGroup
	for key, g := range w.pending {
		if now.Sub(g.last) >= newMediaQuiet || now.Sub(g.first) >= newMediaMaxPending {
			due = append(due, g)
			delete(w.pending, key)
		}
	}
	if len(due) > 0 {
		s.announceNewMedia(ctx, catalog, due)
	}
}

func (s *Server) announceNewMedia(ctx context.Context, catalog ReminderCatalog, due []*newMediaGroup) {
	accounts, err := s.notifyCandidates(ctx)
	if err != nil {
		slog.WarnContext(ctx, "newMedia: read who could hear about it", "error", err)
		return
	}
	all, err := s.loadNotifyPrefs(ctx)
	if err != nil {
		slog.WarnContext(ctx, "newMedia: read the notification choices", "error", err)
		return
	}
	cfg := s.config(ctx)
	watching, _ := catalog.(WatchingCatalog)
	for _, id := range accounts {
		prefs := resolvePrefs(all[strconv.Itoa(id)], cfg.NotifyDefaults)
		if !prefs.NewMedia {
			continue
		}
		var wanted []*newMediaGroup
		for _, g := range due {
			if !prefs.wantsLibrary(g.libraryID) {
				continue
			}
			// It fails closed: an account that can't be checked hears nothing.
			if ok, err := catalog.CanSee(ctx, id, g.itemID); err != nil || !ok {
				if err != nil {
					slog.WarnContext(ctx, "newMedia: check who can see an item", "item", g.itemID, "error", err)
				}
				continue
			}
			if !g.movie && prefs.NewMediaScope == "watching" && watching != nil {
				// A show that can't be checked counts as watched.
				if ok, err := watching.Watching(ctx, id, g.routeID); err == nil && !ok {
					continue
				}
			}
			wanted = append(wanted, g)
		}
		if len(wanted) > newMediaMaxGroups {
			total := 0
			for _, g := range wanted {
				total += g.count
			}
			category, title, body := composeNotification(cfg, "newMediaSummary", map[string]string{"count": strconv.Itoa(total)})
			// Each summary covers different items, so one a poll later isn't a repeat.
			s.sendNotification(ctx, id, userNotification{Category: category, Title: title, Body: body, DedupeKey: newMessageID()})
			continue
		}
		for _, g := range wanted {
			category, title, body := g.compose(cfg)
			s.sendNotification(ctx, id, userNotification{Category: category, Title: title, Body: body, Route: "/item/" + g.routeID})
		}
	}
}

func (g *newMediaGroup) compose(cfg Config) (category, title, body string) {
	if g.movie {
		year := ""
		// Unmatched movies keep "(2024)" in their name.
		if g.year > 0 && !strings.HasSuffix(g.name, "("+strconv.Itoa(g.year)+")") {
			year = strconv.Itoa(g.year)
		}
		return composeNotification(cfg, "newMovie", map[string]string{"title": g.name, "year": year})
	}
	episodes := "1 new episode"
	if g.count != 1 {
		episodes = strconv.Itoa(g.count) + " new episodes"
	}
	return composeNotification(cfg, "newEpisodes", map[string]string{"series": g.name, "count": strconv.Itoa(g.count), "episodes": episodes})
}
