package api

import (
	"bytes"
	"context"
	"encoding/json"
	"fmt"
	"io"
	"log/slog"
	"net/http"
	"slices"
	"strconv"
	"strings"
	"sync"
	"time"
)

// Release info: when movies and series come out, read from Seerr through a
// Seerr admin's session and kept on the server, for poster labels such as
// "new on digital" or "new season". This is shared/ReleaseInfo from the
// Jellyfin and Emby plugins in Go. Only raw dates are kept; the days are
// counted on the day a label is asked for, so a label runs out on time.

const keyReleaseInfo = "release-info"

// releaseFormat is bumped when the stored shape changes, so old entries are
// fetched again.
const releaseFormat = 1

// The release fields a label condition can read, in the admin page's order.
const (
	fieldItemType         = "Item.Type"
	fieldTheatrical       = "Release.Theatrical"
	fieldDigital          = "Release.Digital"
	fieldPhysical         = "Release.Physical"
	fieldSeriesStatus     = "Series.Status"
	fieldSeriesFirstAired = "Series.FirstAired"
	fieldSeasonLatest     = "Season.Latest"
	fieldSeasonNext       = "Season.Next"
	fieldEpisodeLast      = "Episode.Last"
	fieldEpisodeNext      = "Episode.Next"
)

var releaseFields = []string{fieldTheatrical, fieldDigital, fieldPhysical, fieldSeriesStatus, fieldSeriesFirstAired,
	fieldSeasonLatest, fieldSeasonNext, fieldEpisodeLast, fieldEpisodeNext}

// The item kinds, as Jellyfin names them.
const (
	kindMovie   = "Movie"
	kindSeries  = "Series"
	kindSeason  = "Season"
	kindEpisode = "Episode"
)

// releaseDay is a calendar day, kept as "2006-01-02" so the server's time
// zone never moves it.
type releaseDay string

func (d releaseDay) time() (time.Time, bool) {
	t, err := time.Parse(time.DateOnly, string(d))
	return t, err == nil && d != ""
}

// releaseDates is one kind of a movie's release in the places a date may come
// from: the admin's country, the fallback country, and the earliest anywhere.
type releaseDates struct {
	Primary   releaseDay `json:"primary,omitempty"`
	Fallback  releaseDay `json:"fallback,omitempty"`
	Worldwide releaseDay `json:"worldwide,omitempty"`
}

type releaseSeason struct {
	Number  int        `json:"number"`
	AirDate releaseDay `json:"airDate,omitempty"`
}

type releaseEpisode struct {
	Season  int        `json:"season"`
	Episode int        `json:"episode"`
	AirDate releaseDay `json:"airDate,omitempty"`
}

// releaseEntry is what Seerr said about one movie or series.
type releaseEntry struct {
	Format    int       `json:"format"`
	MediaType string    `json:"mediaType"`
	TmdbID    int       `json:"tmdbId"`
	FetchedAt time.Time `json:"fetchedAt"`
	NotFound  bool      `json:"notFound,omitempty"`
	// Misses counts the times in a row Seerr couldn't read a not found title.
	// Zero for one Seerr answered 404 for, which stays not found for a month.
	Misses int `json:"misses,omitempty"`
	// Countries is the countryKey a movie's dates were picked for.
	Countries  string          `json:"countries,omitempty"`
	Theatrical *releaseDates   `json:"theatrical,omitempty"`
	Digital    *releaseDates   `json:"digital,omitempty"`
	Physical   *releaseDates   `json:"physical,omitempty"`
	Status     string          `json:"status,omitempty"`
	FirstAired releaseDay      `json:"firstAired,omitempty"`
	Seasons    []releaseSeason `json:"seasons,omitempty"`
	Last       *releaseEpisode `json:"lastEpisode,omitempty"`
	Next       *releaseEpisode `json:"nextEpisode,omitempty"`
}

func (e *releaseEntry) isMovie() bool  { return e.MediaType == "movie" }
func (e *releaseEntry) isSeries() bool { return e.MediaType == "tv" }

// fitsLookup is whether the entry can answer for the admin's countries. A
// movie's dates are only good for the countries they were picked for; a series
// has no country.
func (e *releaseEntry) fitsLookup(l releaseLookup) bool {
	return !e.isMovie() || e.Countries == l.countryKey()
}

// releaseLookup is where a movie's dates are read from. TMDB's volunteers keep
// the United States best, so both countries start there.
type releaseLookup struct {
	Country, Fallback string
	Worldwide         bool
}

func defaultReleaseLookup() releaseLookup {
	return releaseLookup{Country: "US", Fallback: "US", Worldwide: true}
}

// releaseLookupFrom reads the settings the admin page saved.
func releaseLookupFrom(c M) releaseLookup {
	l := defaultReleaseLookup()
	if v, ok := c["ReleaseCountry"].(string); ok {
		l.Country = cmpOr(cleanCountry(v), "US")
	}
	if v, ok := c["ReleaseCountryFallback"].(string); ok {
		l.Fallback = cleanCountry(v)
	}
	if v, ok := c["ReleaseWorldwideFallback"].(bool); ok {
		l.Worldwide = v
	}
	return l
}

func cmpOr(a, b string) string {
	if a != "" {
		return a
	}
	return b
}

// countryKey is the countries an entry was picked for. The worldwide switch is
// left out, since the earliest date is always kept.
func (l releaseLookup) countryKey() string {
	return cmpOr(cleanCountry(l.Country), "US") + "|" + cleanCountry(l.Fallback)
}

// cleanCountry is two letters in upper case, or "" for anything else.
func cleanCountry(code string) string {
	code = strings.ToUpper(strings.TrimSpace(code))
	if len(code) != 2 || !isASCIILetter(code[0]) || !isASCIILetter(code[1]) {
		return ""
	}
	return code
}

// pick is the date to use and where it came from: a country code or "world".
func (l releaseLookup) pick(d *releaseDates) (time.Time, string, bool) {
	if d == nil {
		return time.Time{}, "", false
	}
	if t, ok := d.Primary.time(); ok {
		return t, cmpOr(cleanCountry(l.Country), "US"), true
	}
	if fb := cleanCountry(l.Fallback); fb != "" {
		if t, ok := d.Fallback.time(); ok {
			return t, fb, true
		}
	}
	if l.Worldwide {
		if t, ok := d.Worldwide.time(); ok {
			return t, "world", true
		}
	}
	return time.Time{}, "", false
}

// TMDB's release types.
const (
	releaseTheatrical = 3
	releaseDigital    = 4
	releasePhysical   = 5
)

// dayOf is the calendar day at the start of Seerr's date text.
func dayOf(text string) releaseDay {
	if len(text) < 10 {
		return ""
	}
	if _, err := time.Parse(time.DateOnly, text[:10]); err != nil {
		return ""
	}
	return releaseDay(text[:10])
}

func earliestDay(current, candidate releaseDay) releaseDay {
	if current == "" || (candidate != "" && candidate < current) {
		return candidate
	}
	return current
}

// parseSeerrMovie reads GET /api/v1/movie/{id}, keeping only the admin's two
// countries and the earliest date of each kind.
func parseSeerrMovie(body []byte, tmdbID int, l releaseLookup, now time.Time) (*releaseEntry, bool) {
	type release struct {
		Type int    `json:"type"`
		Date string `json:"release_date"`
	}
	type place struct {
		Country looseString       `json:"iso_3166_1"`
		Dates   []json.RawMessage `json:"release_dates"`
	}
	var v struct {
		Releases struct {
			Results []json.RawMessage `json:"results"`
		} `json:"releases"`
	}
	if !jsonObject(body) || json.Unmarshal(body, &v) != nil {
		return nil, false
	}
	e := &releaseEntry{Format: releaseFormat, MediaType: "movie", TmdbID: tmdbID, FetchedAt: now, Countries: l.countryKey(),
		Theatrical: &releaseDates{}, Digital: &releaseDates{}, Physical: &releaseDates{}}
	country, fallback := cmpOr(cleanCountry(l.Country), "US"), cleanCountry(l.Fallback)
	for _, p := range decodeEach[place](v.Releases.Results) {
		code := cleanCountry(string(p.Country))
		if code == "" {
			continue
		}
		for _, r := range decodeEach[release](p.Dates) {
			var target *releaseDates
			switch r.Type {
			case releaseTheatrical:
				target = e.Theatrical
			case releaseDigital:
				target = e.Digital
			case releasePhysical:
				target = e.Physical
			}
			day := dayOf(r.Date)
			if target == nil || day == "" {
				continue
			}
			target.Worldwide = earliestDay(target.Worldwide, day)
			if code == country {
				target.Primary = earliestDay(target.Primary, day)
			}
			if code == fallback {
				target.Fallback = earliestDay(target.Fallback, day)
			}
		}
	}
	return e, true
}

// seriesStatus is TMDB's status in Jellyfin's words.
func seriesStatus(status string) string {
	switch strings.ToLower(strings.TrimSpace(status)) {
	case "returning series":
		return "Continuing"
	case "ended":
		return "Ended"
	case "canceled", "cancelled":
		return "Canceled"
	case "planned", "in production", "pilot":
		return "Upcoming"
	}
	return ""
}

type seerrEpisode struct {
	AirDate looseString `json:"airDate"`
	Season  int         `json:"seasonNumber"`
	Episode int         `json:"episodeNumber"`
}

func (s *seerrEpisode) entry() *releaseEpisode {
	if s == nil || dayOf(string(s.AirDate)) == "" {
		return nil
	}
	return &releaseEpisode{Season: s.Season, Episode: s.Episode, AirDate: dayOf(string(s.AirDate))}
}

// decodeEach decodes each record on its own, skipping one of the wrong shape,
// so a bad record doesn't cost its siblings, as in the C# parser.
func decodeEach[T any](records []json.RawMessage) []T {
	out := make([]T, 0, len(records))
	for _, raw := range records {
		var v T
		if jsonObject(raw) && json.Unmarshal(raw, &v) == nil {
			out = append(out, v)
		}
	}
	return out
}

// looseString is a JSON string, or empty for any other kind of value.
type looseString string

func (s *looseString) UnmarshalJSON(raw []byte) error {
	var v string
	if json.Unmarshal(raw, &v) == nil {
		*s = looseString(v)
	}
	return nil
}

// jsonObject is whether the body is a JSON object. A null decodes into a struct
// without an error, and would replace the stored dates with none.
func jsonObject(body []byte) bool {
	trimmed := bytes.TrimSpace(body)
	return len(trimmed) > 0 && trimmed[0] == '{'
}

// parseSeerrTv reads GET /api/v1/tv/{id}.
func parseSeerrTv(body []byte, tmdbID int, now time.Time) (*releaseEntry, bool) {
	type season struct {
		Number  int         `json:"seasonNumber"`
		AirDate looseString `json:"airDate"`
	}
	var v struct {
		Status     looseString       `json:"status"`
		FirstAired looseString       `json:"firstAirDate"`
		Last       json.RawMessage   `json:"lastEpisodeToAir"`
		Next       json.RawMessage   `json:"nextEpisodeToAir"`
		Seasons    []json.RawMessage `json:"seasons"`
	}
	if !jsonObject(body) || json.Unmarshal(body, &v) != nil {
		return nil, false
	}
	episode := func(raw json.RawMessage) *releaseEpisode {
		if eps := decodeEach[seerrEpisode]([]json.RawMessage{raw}); len(eps) == 1 {
			return eps[0].entry()
		}
		return nil
	}
	e := &releaseEntry{Format: releaseFormat, MediaType: "tv", TmdbID: tmdbID, FetchedAt: now,
		Status: seriesStatus(string(v.Status)), FirstAired: dayOf(string(v.FirstAired)), Last: episode(v.Last), Next: episode(v.Next)}
	for _, season := range decodeEach[season](v.Seasons) {
		if season.Number > 0 {
			e.Seasons = append(e.Seasons, releaseSeason{Number: season.Number, AirDate: dayOf(string(season.AirDate))})
		}
	}
	slices.SortFunc(e.Seasons, func(a, b releaseSeason) int { return a.Number - b.Number })
	return e, true
}

// readSeerrAnswer is the entry for Seerr's answer, or false for an answer that
// is no use, to try again later.
func readSeerrAnswer(status int, body []byte, mediaType string, tmdbID int, l releaseLookup, now time.Time) (*releaseEntry, bool) {
	if status == http.StatusNotFound {
		e := &releaseEntry{Format: releaseFormat, MediaType: mediaType, TmdbID: tmdbID, FetchedAt: now, NotFound: true}
		if mediaType == "movie" {
			e.Countries = l.countryKey()
		}
		return e, true
	}
	if status != http.StatusOK || body == nil {
		return nil, false
	}
	if mediaType == "movie" {
		return parseSeerrMovie(body, tmdbID, l, now)
	}
	return parseSeerrTv(body, tmdbID, now)
}

// seerrUnknownTitle is Seerr's answer for a TMDB id it can't read: a 500
// saying "Unable to retrieve movie." or "... series.", not a 404. TMDB being
// down answers the same way, so such a title is tried again soon, and it
// doesn't count toward the pause meant for a Seerr that is down.
func seerrUnknownTitle(status int, body []byte) bool {
	return status == http.StatusInternalServerError && strings.Contains(strings.ToLower(string(body)), "unable to retrieve")
}

// releaseMissing is what to keep for a title Seerr couldn't read this time.
// Dates read before are kept, as it is more likely TMDB had a bad moment than
// that the title vanished. Otherwise a not found entry that counts the misses.
func releaseMissing(previous *releaseEntry, mediaType string, tmdbID int, l releaseLookup, now time.Time) *releaseEntry {
	if previous != nil && !previous.NotFound && previous.Format == releaseFormat &&
		(!previous.isMovie() || previous.Countries == l.countryKey()) {
		kept := *previous
		kept.FetchedAt = now
		return &kept
	}
	e, _ := readSeerrAnswer(http.StatusNotFound, nil, mediaType, tmdbID, l, now)
	e.Misses = 1
	if previous != nil && previous.NotFound {
		e.Misses = previous.Misses + 1
	}
	return e
}

// sameReleaseValues is whether two entries say the same, leaving out when they
// were fetched.
func sameReleaseValues(a, b *releaseEntry) bool {
	if a == nil || b == nil {
		return a == nil && b == nil
	}
	ca, cb := *a, *b
	ca.FetchedAt, cb.FetchedAt = time.Time{}, time.Time{}
	ca.Misses, cb.Misses = 0, 0
	ja, errA := json.Marshal(ca)
	jb, errB := json.Marshal(cb)
	return errA == nil && errB == nil && string(ja) == string(jb)
}

// Refetch ages: under a day, so a nightly run always finds yesterday's entries
// stale, and a month for titles whose dates no longer move.
const (
	releaseDaily   = 20 * time.Hour
	releaseWeekly  = 7 * 24 * time.Hour
	releaseMonthly = 30 * 24 * time.Hour
	// How far from a movie's release its dates are still read every night.
	releaseActiveDays = 120
)

func releaseMaxAge(e *releaseEntry, today time.Time) time.Duration {
	if e.NotFound {
		// A title Seerr couldn't read is asked again the next night, then after
		// a week, since TMDB may only have had a bad moment.
		switch e.Misses {
		case 1:
			return releaseDaily
		case 2:
			return releaseWeekly
		}
		return releaseMonthly
	}
	if e.isSeries() {
		if e.Status == "Continuing" || e.Status == "Upcoming" || e.Status == "" {
			return releaseDaily
		}
		return releaseMonthly
	}
	anyDate := false
	for _, d := range []*releaseDates{e.Theatrical, e.Digital, e.Physical} {
		if d == nil {
			continue
		}
		for _, day := range []releaseDay{d.Primary, d.Fallback, d.Worldwide} {
			t, ok := day.time()
			if !ok {
				continue
			}
			anyDate = true
			offset := daysBetween(t, today)
			if offset >= -releaseActiveDays && offset <= releaseActiveDays {
				return releaseDaily
			}
		}
	}
	// A movie without any date yet is likely too new for TMDB to have them.
	if !anyDate {
		return releaseWeekly
	}
	return releaseMonthly
}

func releaseStale(e *releaseEntry, l releaseLookup, now, today time.Time) bool {
	if e == nil || e.Format != releaseFormat {
		return true
	}
	if e.isMovie() && e.Countries != l.countryKey() {
		return true
	}
	return now.Sub(e.FetchedAt) >= releaseMaxAge(e, today)
}

// daysBetween is how many calendar days from a to b.
func daysBetween(a, b time.Time) int {
	da := time.Date(a.Year(), a.Month(), a.Day(), 0, 0, 0, 0, time.UTC)
	db := time.Date(b.Year(), b.Month(), b.Day(), 0, 0, 0, 0, time.UTC)
	return int(db.Sub(da).Hours() / 24)
}

// releaseFacts is one item's release values on one day.
type releaseFacts struct {
	entry  *releaseEntry
	kind   string
	season int // a season's number, 0 for anything else
	lookup releaseLookup
	today  time.Time
}

func isReleaseField(field string) bool {
	return slices.ContainsFunc(releaseFields, func(f string) bool { return strings.EqualFold(f, strings.TrimSpace(field)) })
}

// values is what a condition on the field reads: one number of days or one
// status, none when the entry says there is none, or false when unknown.
func (f *releaseFacts) values(field string) ([]string, bool) {
	if f == nil {
		return nil, false
	}
	i := slices.IndexFunc(releaseFields, func(name string) bool { return strings.EqualFold(name, strings.TrimSpace(field)) })
	if i < 0 {
		return nil, false
	}
	name := releaseFields[i]
	if name == fieldSeriesStatus {
		// A status Seerr didn't send is unknown, so it can't satisfy an Unless either.
		if !f.hasSeries() || f.entry.Status == "" {
			return nil, false
		}
		return []string{f.entry.Status}, true
	}
	days, _, known := f.days(name)
	if !known {
		return nil, false
	}
	if days == nil {
		return []string{}, true
	}
	return []string{strconv.Itoa(*days)}, true
}

// days is the number of days for a field and where the date came from. known
// is false when the value is unknown; a nil days with known is absent.
func (f *releaseFacts) days(field string) (days *int, source string, known bool) {
	switch field {
	case fieldTheatrical:
		return f.movieDays(f.entryDates(func(e *releaseEntry) *releaseDates { return e.Theatrical }))
	case fieldDigital:
		return f.movieDays(f.entryDates(func(e *releaseEntry) *releaseDates { return e.Digital }))
	case fieldPhysical:
		return f.movieDays(f.entryDates(func(e *releaseEntry) *releaseDates { return e.Physical }))
	}
	if !f.hasSeries() {
		return nil, "", false
	}
	e := f.entry
	// A season whose number isn't known can't be matched to its own dates.
	if f.kind == kindSeason && f.season <= 0 && field != fieldSeriesFirstAired {
		return nil, "", false
	}
	switch field {
	case fieldSeriesFirstAired:
		// Every aired series has a first date, so a missing one is unknown, not absent.
		if e.FirstAired == "" {
			return nil, "", false
		}
		return f.since(e.FirstAired), "", true
	case fieldSeasonLatest:
		if f.kind == kindSeason {
			return f.ownSeasonDays(true)
		}
		return f.since(f.latestSeasonStart()), "", true
	case fieldSeasonNext:
		if f.kind == kindSeason {
			return f.ownSeasonDays(false)
		}
		return f.until(f.nextSeasonStart()), "", true
	case fieldEpisodeLast:
		if ep := f.inThisSeason(e.Last); ep != nil {
			return f.since(ep.AirDate), "", true
		}
		return nil, "", true
	case fieldEpisodeNext:
		if ep := f.inThisSeason(e.Next); ep != nil {
			return f.until(ep.AirDate), "", true
		}
		return nil, "", true
	}
	return nil, "", false
}

// describe is every field the item has a value or a known absence for, for
// the admin page's test and the release info endpoint.
func (f *releaseFacts) describe() []M {
	rows := []M{}
	for _, field := range releaseFields {
		if field == fieldSeriesStatus {
			if f.hasSeries() && f.entry.Status != "" {
				rows = append(rows, M{"field": field, "value": f.entry.Status, "source": nil})
			}
			continue
		}
		days, source, known := f.days(field)
		if !known {
			continue
		}
		var value any
		if days != nil {
			value = strconv.Itoa(*days)
		}
		rows = append(rows, M{"field": field, "value": value, "source": nullIfEmpty(source)})
	}
	return rows
}

func nullIfEmpty(s string) any {
	if s == "" {
		return nil
	}
	return s
}

func (f *releaseFacts) entryDates(get func(*releaseEntry) *releaseDates) *releaseDates {
	if f.entry == nil {
		return nil
	}
	return get(f.entry)
}

func (f *releaseFacts) hasSeries() bool {
	return f.entry != nil && !f.entry.NotFound && f.entry.isSeries() && (f.kind == kindSeries || f.kind == kindSeason)
}

func (f *releaseFacts) movieDays(d *releaseDates) (*int, string, bool) {
	// A movie's dates are only good for the countries they were picked for.
	if f.entry == nil || f.entry.NotFound || !f.entry.isMovie() || f.kind != kindMovie || !f.entry.fitsLookup(f.lookup) {
		return nil, "", false
	}
	t, source, ok := f.lookup.pick(d)
	if !ok {
		return nil, "", true
	}
	n := daysBetween(t, f.today)
	return &n, source, true
}

func (f *releaseFacts) since(day releaseDay) *int {
	t, ok := day.time()
	if !ok {
		return nil
	}
	n := daysBetween(t, f.today)
	return &n
}

// until is negative once the day has passed, which only lasts until the next fetch.
func (f *releaseFacts) until(day releaseDay) *int {
	t, ok := day.time()
	if !ok {
		return nil
	}
	n := daysBetween(f.today, t)
	return &n
}

func (f *releaseFacts) inThisSeason(ep *releaseEpisode) *releaseEpisode {
	if ep == nil || f.kind != kindSeason {
		return ep
	}
	if f.season > 0 && ep.Season == f.season {
		return ep
	}
	return nil
}

func (f *releaseFacts) todayDay() releaseDay {
	return releaseDay(f.today.Format(time.DateOnly))
}

// seasonStarts is one start per numbered season: its own date, or, when
// Seerr has none for it yet, the day of its first episode listed as last or
// next. Specials don't count.
func (f *releaseFacts) seasonStarts() map[int]releaseDay {
	starts := map[int]releaseDay{}
	for _, s := range f.entry.Seasons {
		if s.Number > 0 && s.AirDate != "" {
			starts[s.Number] = s.AirDate
		}
	}
	for _, ep := range []*releaseEpisode{f.entry.Last, f.entry.Next} {
		if ep != nil && ep.Season > 0 && ep.Episode == 1 && ep.AirDate != "" {
			if _, ok := starts[ep.Season]; !ok {
				starts[ep.Season] = ep.AirDate
			}
		}
	}
	return starts
}

// latestSeasonStart is the newest season start that has come, for a series.
func (f *releaseFacts) latestSeasonStart() releaseDay {
	today := f.todayDay()
	var latest releaseDay
	for _, d := range f.seasonStarts() {
		if d <= today && d > latest {
			latest = d
		}
	}
	return latest
}

// nextSeasonStart is the next season start still to come, for a series.
func (f *releaseFacts) nextSeasonStart() releaseDay {
	today := f.todayDay()
	var next releaseDay
	for _, d := range f.seasonStarts() {
		if d > today && (next == "" || d < next) {
			next = d
		}
	}
	return next
}

// ownSeasonDays is a season's days since or until its start. Unknown while
// its start isn't known, since it may still come at any time; absent when the
// start lies on the other side of today.
func (f *releaseFacts) ownSeasonDays(latest bool) (*int, string, bool) {
	start, ok := f.seasonStarts()[f.season]
	if !ok {
		return nil, "", false
	}
	today := f.todayDay()
	if latest {
		if start <= today {
			return f.since(start), "", true
		}
		return nil, "", true
	}
	if start > today {
		return f.until(start), "", true
	}
	return nil, "", true
}

// releaseKey is the stored key of a title, such as "movie:603".
func releaseKey(mediaType string, tmdbID int) string {
	return mediaType + ":" + strconv.Itoa(tmdbID)
}

func parseReleaseKey(key string) (string, int, bool) {
	mediaType, id, ok := strings.Cut(key, ":")
	if !ok || (mediaType != "movie" && mediaType != "tv") {
		return "", 0, false
	}
	n, err := strconv.Atoi(id)
	if err != nil || n <= 0 || strings.HasPrefix(id, "+") {
		return "", 0, false
	}
	return mediaType, n, true
}

// ReleaseCatalog is a host that can list its movies and shows by TMDB id, for
// the nightly release info run.
type ReleaseCatalog interface {
	// ReleaseTitles is the key of every movie and show, as releaseKey makes them.
	ReleaseTitles(ctx context.Context) ([]string, error)
}

// releaseInfo keeps the entries and fetches them one title at a time,
// gently: a short pause between titles, and a pause of its own when Seerr
// keeps failing.
type releaseInfo struct {
	s *Server

	mu         sync.Mutex
	entries    map[string]*releaseEntry
	loaded     bool
	pending    map[string]bool
	working    bool
	pausedTill time.Time
	// generation moves when stored values changed, at most once per
	// releaseGenerationInterval, since each move makes every client ask for
	// its labels again. It starts from the clock in milliseconds, so a restart
	// never hands out a number a client already holds for older data: it moves
	// by one at most every ten minutes.
	generation int64
	changed    bool
	movedAt    time.Time
	// dirty is set while stored entries haven't reached disk, so a failed
	// save is tried again by the next flush.
	dirty bool

	// fetchGate keeps the nightly run and the queue from fetching side by
	// side. It is a channel rather than a mutex so a waiter can give up when
	// its context ends.
	fetchGate chan struct{}
	// flushMu keeps two saves in order from snapshot to disk, so an older
	// snapshot can never be written last.
	flushMu sync.Mutex

	// For tests.
	now     func() time.Time
	spacing time.Duration
	get     func(ctx context.Context, path string) (int, []byte, bool, error)
}

const (
	releaseSpacing      = 250 * time.Millisecond
	releaseMaxFailures  = 5
	releaseFailurePause = 15 * time.Minute
	releaseRunBudget    = 60 * time.Minute
	// releaseGenerationInterval is the least time between two moves of the
	// generation, so clients aren't told over and over while a library fills in.
	releaseGenerationInterval = 10 * time.Minute
)

func newReleaseInfo(s *Server) *releaseInfo {
	r := &releaseInfo{s: s, entries: map[string]*releaseEntry{}, pending: map[string]bool{}, now: time.Now, spacing: releaseSpacing, fetchGate: make(chan struct{}, 1)}
	r.get = r.seerrGet
	r.generation = r.now().UnixMilli()
	return r
}

// currentGeneration is the generation, moving it first when a change waited
// long enough. Called with mu held.
func (r *releaseInfo) currentGeneration() int64 {
	now := r.now()
	if r.changed && now.Sub(r.movedAt) >= releaseGenerationInterval {
		r.generation++
		r.changed = false
		r.movedAt = now
	}
	return r.generation
}

// settings is whether release data is in use, and where its dates come from:
// Seerr is set up and a saved label reads a release field.
func (r *releaseInfo) settings(ctx context.Context) (bool, releaseLookup) {
	c, err := r.s.fullConfig(ctx)
	if err != nil {
		c = r.s.mergeConfig(nil)
	}
	rules, _ := parseBadgeConfig(c["PosterBadgeRules"], c["PosterBadgeDefaults"])
	cfg := configFrom(c)
	return seerrOn(cfg) && usesReleaseFields(rules), releaseLookupFrom(c)
}

// load reads the stored entries once. A failed read, such as a request that
// went away, is tried again on the next call; until one succeeds, flush saves
// nothing, so the stored dates are never replaced by a partial map.
func (r *releaseInfo) load(ctx context.Context) {
	if r.loaded {
		return
	}
	var stored map[string]*releaseEntry
	if _, err := r.s.loadJSON(context.WithoutCancel(ctx), keyReleaseInfo, &stored); err != nil {
		slog.WarnContext(ctx, "release info: read the stored dates, trying again later", "error", err)
		return
	}
	for k, v := range stored {
		// Entries fetched before the read are newer than the stored ones.
		if _, ok := r.entries[k]; !ok && v != nil {
			r.entries[k] = v
		}
	}
	r.loaded = true
}

func (r *releaseInfo) entry(ctx context.Context, key string) *releaseEntry {
	r.mu.Lock()
	defer r.mu.Unlock()
	r.load(ctx)
	return r.entries[key]
}

func (r *releaseInfo) store(ctx context.Context, key string, e *releaseEntry) {
	r.mu.Lock()
	defer r.mu.Unlock()
	r.load(ctx)
	if !sameReleaseValues(r.entries[key], e) {
		r.changed = true
	}
	r.entries[key] = e
	r.dirty = true
}

// flush saves the entries when some haven't reached disk yet.
func (r *releaseInfo) flush(ctx context.Context) {
	r.flushMu.Lock()
	defer r.flushMu.Unlock()
	r.mu.Lock()
	r.load(ctx)
	if !r.loaded {
		r.mu.Unlock()
		slog.WarnContext(ctx, "release info: the stored dates couldn't be read, so the new ones weren't saved")
		return
	}
	if !r.dirty {
		r.mu.Unlock()
		return
	}
	snapshot := make(map[string]*releaseEntry, len(r.entries))
	for k, v := range r.entries {
		snapshot[k] = v
	}
	r.dirty = false
	r.mu.Unlock()
	if err := r.s.saveJSON(ctx, keyReleaseInfo, snapshot); err != nil {
		slog.WarnContext(ctx, "release info: save the dates", "error", err)
		r.mu.Lock()
		r.dirty = true
		r.mu.Unlock()
	}
}

func (r *releaseInfo) today() time.Time {
	n := r.now()
	return time.Date(n.Year(), n.Month(), n.Day(), 0, 0, 0, 0, time.UTC)
}

// facts is an item's release values today, queuing a fetch when its entry is
// missing or stale. Never waits for Seerr.
func (r *releaseInfo) facts(ctx context.Context, file BadgeFile, enabled bool, l releaseLookup) *releaseFacts {
	f := &releaseFacts{kind: file.Kind, season: file.Season, lookup: l, today: r.today()}
	key := file.releaseKey()
	if key == "" {
		return f
	}
	f.entry = r.entry(ctx, key)
	if enabled && releaseStale(f.entry, l, r.now(), f.today) {
		r.enqueue(key)
	}
	return f
}

// enqueue queues a title for the background worker.
func (r *releaseInfo) enqueue(key string) {
	if _, _, ok := parseReleaseKey(key); !ok {
		return
	}
	r.mu.Lock()
	defer r.mu.Unlock()
	if r.now().Before(r.pausedTill) || r.pending[key] {
		return
	}
	r.pending[key] = true
	if !r.working {
		r.working = true
		go r.drain()
	}
}

func (r *releaseInfo) drain() {
	ctx := context.Background()
	stored, failures := 0, 0
	stop := false
	for {
		r.mu.Lock()
		var key string
		if !stop && !r.now().Before(r.pausedTill) {
			for k := range r.pending {
				key = k
				break
			}
		}
		if key == "" {
			// Whatever is left can't be fetched now. The next request or run queues it again.
			clear(r.pending)
			r.working = false
			r.mu.Unlock()
			break
		}
		r.mu.Unlock()

		outcome := r.fetch(ctx, key)
		r.mu.Lock()
		delete(r.pending, key)
		r.mu.Unlock()
		switch outcome {
		case fetchOff, fetchNoSession, fetchStopped:
			stop = true
		case fetchDiscarded:
			failures = 0
		case fetchFailed:
			failures++
			if failures >= releaseMaxFailures {
				r.mu.Lock()
				r.pausedTill = r.now().Add(releaseFailurePause)
				r.mu.Unlock()
				slog.Warn("release info: Seerr failed several times in a row, pausing", "failures", failures, "minutes", releaseFailurePause.Minutes())
				stop = true
			}
		default:
			failures = 0
			stored++
		}
		if !stop {
			time.Sleep(r.spacing)
		}
	}
	if stored > 0 || r.isDirty() {
		r.flush(ctx)
	}
}

func (r *releaseInfo) isDirty() bool {
	r.mu.Lock()
	defer r.mu.Unlock()
	return r.dirty
}

type fetchOutcome int

const (
	fetchStored fetchOutcome = iota
	fetchFailed
	fetchNoSession
	fetchOff
	// fetchDiscarded is a movie fetched but not kept, since the admin's
	// countries changed meanwhile.
	fetchDiscarded
	// fetchStopped is a fetch that never started or was cut off because its
	// context ended, such as at the end of the nightly budget.
	fetchStopped
)

// fetch reads one title from Seerr. The settings are read after the wait for
// fetchGate, so a run never fetches after the admin turned fetching off, nor
// with countries the admin has since changed.
func (r *releaseInfo) fetch(ctx context.Context, key string) fetchOutcome {
	mediaType, tmdbID, ok := parseReleaseKey(key)
	if !ok {
		return fetchFailed
	}
	select {
	case r.fetchGate <- struct{}{}:
	case <-ctx.Done():
		return fetchStopped
	}
	defer func() { <-r.fetchGate }()
	// Both cases can be ready at once, and select picks either.
	if ctx.Err() != nil {
		return fetchStopped
	}
	enabled, l := r.settings(ctx)
	if !enabled {
		return fetchOff
	}
	// Someone else may have fetched it while this one waited.
	if !releaseStale(r.entry(ctx, key), l, r.now(), r.today()) {
		return fetchStored
	}
	status, body, hasSession, err := r.get(ctx, mediaType+"/"+strconv.Itoa(tmdbID))
	if !hasSession {
		return fetchNoSession
	}
	if err != nil {
		if ctx.Err() != nil {
			return fetchStopped
		}
		slog.WarnContext(ctx, "release info: Seerr couldn't be read", "title", key, "error", err)
		return fetchFailed
	}
	var e *releaseEntry
	if seerrUnknownTitle(status, body) {
		e = releaseMissing(r.entry(ctx, key), mediaType, tmdbID, l, r.now())
	} else if e, ok = readSeerrAnswer(status, body, mediaType, tmdbID, l, r.now()); !ok {
		return fetchFailed
	}
	// A movie's dates picked for countries the admin changed during the
	// request would replace data a newer fetch may hold; the movie is asked
	// again later. A series has no country, so its answer is kept.
	if _, now := r.settings(ctx); mediaType == "movie" && now.countryKey() != l.countryKey() {
		return fetchDiscarded
	}
	r.store(ctx, key, e)
	return fetchStored
}

type releaseRun struct {
	stale, stored, failed int
	stoppedEarly          bool
}

// refresh fetches every stale title among keys, for the nightly run.
func (r *releaseInfo) refresh(ctx context.Context, keys []string, budget time.Duration) releaseRun {
	var run releaseRun
	enabled, lookup := r.settings(ctx)
	if !enabled {
		return run
	}
	var stale []string
	seen := map[string]bool{}
	for _, key := range keys {
		if !seen[key] && releaseStale(r.entry(ctx, key), lookup, r.now(), r.today()) {
			stale = append(stale, key)
		}
		seen[key] = true
	}
	run.stale = len(stale)
	start := r.now()
	failures := 0
	// Ends the wait for fetchGate and a request in flight when the budget runs
	// out, so no request starts after it.
	budgetCtx, cancel := context.WithTimeout(ctx, budget)
	defer cancel()
	for i, key := range stale {
		if ctx.Err() != nil {
			break
		}
		if r.now().Sub(start) > budget || budgetCtx.Err() != nil {
			run.stoppedEarly = true
			slog.Info("release info: stopped for tonight", "left", len(stale)-i)
			break
		}
		switch r.fetch(budgetCtx, key) {
		case fetchStopped:
			if ctx.Err() == nil {
				run.stoppedEarly = true
				slog.Info("release info: stopped for tonight", "left", len(stale)-i)
			}
		case fetchDiscarded:
			failures = 0
		case fetchOff:
			run.stoppedEarly = true
			slog.Info("release info: fetching was turned off, so the run stopped")
		case fetchNoSession:
			run.stoppedEarly = true
			slog.Warn("release info: no Seerr admin session, so nothing was fetched. Sign in to Seerr in a Moonfin app as a Seerr admin")
		case fetchFailed:
			run.failed++
			failures++
			if failures >= releaseMaxFailures {
				run.stoppedEarly = true
				slog.Warn("release info: stopped after failed Seerr requests in a row", "failures", failures)
			}
		default:
			failures = 0
			run.stored++
		}
		if run.stoppedEarly || ctx.Err() != nil {
			break
		}
		time.Sleep(r.spacing)
	}
	if run.stored > 0 || r.isDirty() {
		// Also when the run was cancelled, so what it fetched survives a shutdown.
		r.flush(context.WithoutCancel(ctx))
	}
	return run
}

// seerrGet is a GET on Seerr's API through a Seerr admin's stored session.
// hasSession is false when there is none. When Seerr refuses one session, such
// as one whose cookie ran out, the next admin's is tried, so one stale sign-in
// can't stop every fetch. Nothing is removed: a refusal alone doesn't prove the
// session dead.
func (r *releaseInfo) seerrGet(ctx context.Context, path string) (int, []byte, bool, error) {
	cfg := r.s.config(ctx)
	admins := r.s.adminSeerrAccounts(ctx)
	if len(admins) == 0 || cfg.SeerrURL == "" {
		return 0, nil, false, nil
	}
	var refused error
	for _, admin := range admins {
		status, body, err := r.seerrGetAs(ctx, cfg.SeerrURL, path, admin.account, admin.session)
		if err != nil || (status != http.StatusUnauthorized && status != http.StatusForbidden) {
			return status, body, true, err
		}
		refused = fmt.Errorf("Seerr refused the admin session: status %d", status)
	}
	return 0, nil, true, refused
}

func (r *releaseInfo) seerrGetAs(ctx context.Context, base, path, account string, session *seerrSession) (int, []byte, error) {
	req, err := http.NewRequestWithContext(ctx, http.MethodGet, base+"/api/v1/"+strings.TrimPrefix(path, "/"), nil)
	if err != nil {
		return 0, nil, err
	}
	req.AddCookie(&http.Cookie{Name: session.CookieName, Value: session.Cookie})
	resp, err := seerrClient.Do(req)
	if err != nil {
		return 0, nil, err
	}
	defer resp.Body.Close()
	body, err := io.ReadAll(io.LimitReader(resp.Body, maxSeerrResponseBody))
	if err != nil {
		return 0, nil, err
	}
	// Seerr rolls its session cookie now and then. Kept, or the admin's
	// session stops working at the next roll.
	old := session.Cookie
	if resp.StatusCode/100 == 2 && rotateSeerrCookie(session, resp) {
		if err := r.s.rotateAdminSeerrCookie(ctx, account, old, session.Cookie); err != nil {
			slog.WarnContext(ctx, "release info: save the rotated Seerr cookie", "error", err)
		}
	}
	return resp.StatusCode, body, nil
}

// adminSeerrSession is a stored session of the Seerr owner or an admin, for
// server-side reads, or nil when there is none.
func (s *Server) adminSeerrSession(ctx context.Context) *seerrSession {
	if admins := s.adminSeerrAccounts(ctx); len(admins) > 0 {
		return admins[0].session
	}
	return nil
}

type seerrAdmin struct {
	account string
	session *seerrSession
}

// adminSeerrAccounts is every stored session of the Seerr owner or an admin,
// with the account it is stored under, always in the same order so Seerr
// mostly sees one reader.
func (s *Server) adminSeerrAccounts(ctx context.Context) []seerrAdmin {
	s.seerrMu.Lock()
	defer s.seerrMu.Unlock()
	var all map[string]seerrSession
	if _, err := s.loadJSON(ctx, keySeerrSessions, &all); err != nil {
		return nil
	}
	accounts := make([]string, 0, len(all))
	for account := range all {
		accounts = append(accounts, account)
	}
	slices.Sort(accounts)
	var admins []seerrAdmin
	for _, account := range accounts {
		session := all[account]
		if session.Cookie != "" && session.isSeerrAdmin() {
			admins = append(admins, seerrAdmin{account, &session})
		}
	}
	return admins
}

// rotateAdminSeerrCookie stores a rolled cookie for the account, unless its
// session changed meanwhile, such as by a new sign-in.
func (s *Server) rotateAdminSeerrCookie(ctx context.Context, account, old, cookie string) error {
	s.seerrMu.Lock()
	defer s.seerrMu.Unlock()
	var all map[string]seerrSession
	if _, err := s.loadJSON(ctx, keySeerrSessions, &all); err != nil {
		return err
	}
	session, ok := all[account]
	if !ok || session.Cookie != old {
		return nil
	}
	session.Cookie = cookie
	all[account] = session
	return s.saveJSON(ctx, keySeerrSessions, all)
}

// usesReleaseFields is whether an enabled custom label reads a release field.
func usesReleaseFields(rules []badgeRule) bool {
	for _, rule := range rules {
		if !rule.enabled() || strings.TrimSpace(rule.Preset) != "" {
			continue
		}
		if slices.ContainsFunc(rule.Conditions, func(c badgeCondition) bool { return isReleaseField(c.Field) }) {
			return true
		}
	}
	return false
}

// versionStamp is the day, the countries and the data's generation, for the
// poster labels' version, so clients ask again when a label may have appeared
// or run out. Empty when no label reads a release field. Kept while fetching
// is off, since labels still read the stored dates then and they run out by
// the day.
func (r *releaseInfo) versionStamp(readsRelease bool, l releaseLookup) string {
	if !readsRelease {
		return ""
	}
	r.mu.Lock()
	gen := r.currentGeneration()
	r.mu.Unlock()
	worldwide := "0"
	if l.Worldwide {
		worldwide = "1"
	}
	return strings.Join([]string{r.now().Format(time.DateOnly), l.countryKey(), worldwide, strconv.FormatInt(gen, 10)}, "|")
}

func (r *releaseInfo) counts() (stored, pending int) {
	r.mu.Lock()
	defer r.mu.Unlock()
	r.load(context.Background())
	return len(r.entries), len(r.pending)
}

// scheduleReleaseInfo reads the library's release data from Seerr each night
// at 3, when the host can list its titles.
func (s *Server) scheduleReleaseInfo(catalog ReleaseCatalog) {
	go func() {
		for {
			now := time.Now()
			next := time.Date(now.Year(), now.Month(), now.Day(), 3, 0, 0, 0, now.Location())
			if !next.After(now) {
				next = next.AddDate(0, 0, 1)
			}
			time.Sleep(time.Until(next))
			s.syncReleaseInfo(context.Background(), catalog)
		}
	}()
}

func (s *Server) syncReleaseInfo(ctx context.Context, catalog ReleaseCatalog) {
	if enabled, _ := s.release.settings(ctx); !enabled {
		return
	}
	keys, err := catalog.ReleaseTitles(ctx)
	if err != nil {
		slog.WarnContext(ctx, "release info: list the library", "error", err)
		return
	}
	run := s.release.refresh(ctx, keys, releaseRunBudget)
	slog.InfoContext(ctx, "release info sync", "titles", len(keys), "stale", run.stale, "stored", run.stored, "failed", run.failed)
}

func (s *Server) releaseInfoRoutes() {
	s.mux.HandleFunc("GET /Moonfin/ReleaseInfo/Items", s.user(s.handleReleaseInfoItems))
	s.mux.HandleFunc("GET /Moonfin/ReleaseInfo/Status", s.admin(s.handleReleaseInfoStatus))
}

// handleReleaseInfoItems is the release values of up to 200 movies, shows
// and seasons the caller can see, keyed by the id sent.
func (s *Server) handleReleaseInfoItems(w http.ResponseWriter, r *http.Request) {
	ctx := r.Context()
	enabled, lookup := s.release.settings(ctx)
	items := M{}
	ids := badgeIDs(r.URL.Query().Get("ids"))
	catalog, ok := s.catalog.(BadgeCatalog)
	if !enabled || !ok || len(ids) == 0 {
		writeJSON(w, http.StatusOK, M{"enabled": enabled, "items": items})
		return
	}
	files, err := catalog.BadgeFiles(ctx, callerOf(r), ids)
	if err != nil {
		logError(r, "read items for release info", err)
		writeError(w, http.StatusBadGateway, s.name+" didn't say what these items are.")
		return
	}
	for id, file := range files {
		if file.releaseKey() == "" {
			continue
		}
		if facts := s.release.facts(ctx, file, enabled, lookup).describe(); len(facts) > 0 {
			items[id] = M{"type": file.Kind, "facts": facts}
		}
	}
	writeJSON(w, http.StatusOK, M{"enabled": enabled, "items": items})
}

func (s *Server) handleReleaseInfoStatus(w http.ResponseWriter, r *http.Request) {
	ctx := r.Context()
	enabled, _ := s.release.settings(ctx)
	stored, pending := s.release.counts()
	writeJSON(w, http.StatusOK, M{
		"seerrEnabled": seerrOn(s.config(ctx)),
		"inUse":        enabled,
		"adminSession": s.adminSeerrSession(ctx) != nil,
		"stored":       stored,
		"pending":      pending,
	})
}

// releaseTest is what the admin page's test shows of an item's release data.
func (s *Server) releaseTest(ctx context.Context, file BadgeFile, facts *releaseFacts, enabled bool) M {
	key := file.releaseKey()
	// The entry the facts were read from, so the state matches the values shown.
	var entry *releaseEntry
	if key != "" && facts != nil {
		entry = facts.entry
	}
	state := "ready"
	switch {
	case !seerrOn(s.config(ctx)):
		state = "seerrOff"
	case !enabled:
		state = "notSaved"
	case key == "" && file.Kind == kindEpisode:
		state = "episode"
	case key == "":
		state = "noTmdbId"
	case entry == nil && s.adminSeerrSession(ctx) == nil:
		state = "noSession"
	case entry == nil:
		state = "pending"
	case entry.NotFound:
		state = "notFound"
	// After a change of country the old dates no longer count until they are fetched again.
	case !entry.fitsLookup(facts.lookup) && s.adminSeerrSession(ctx) == nil:
		state = "noSession"
	case !entry.fitsLookup(facts.lookup):
		state = "pending"
	}
	out := M{"state": state, "key": nullIfEmpty(key), "facts": facts.describe(), "fetchedAt": nil}
	if entry != nil {
		out["fetchedAt"] = entry.FetchedAt
	}
	return out
}
