package api

import (
	"context"
	"net/http"
	"net/http/httptest"
	"slices"
	"strings"
	"sync"
	"testing"
	"time"

	"github.com/Moonfin-Client/Plugin/Go/internal/store"
)

// The same answers and days as shared/ReleaseInfo.Tests, so both ports read Seerr alike.

var releaseToday = time.Date(2026, 12, 9, 0, 0, 0, 0, time.UTC)

const releaseMovieJSON = `{
	"id": 603,
	"releases": { "results": [
		{ "iso_3166_1": "US", "release_dates": [
			{ "type": 1, "release_date": "2026-08-01T00:00:00.000Z" },
			{ "type": 3, "release_date": "2026-09-12T00:00:00.000Z" },
			{ "type": 4, "release_date": "2026-11-25T00:00:00.000Z" }
		] },
		{ "iso_3166_1": "DE", "release_dates": [
			{ "type": 3, "release_date": "2026-09-26T00:00:00.000Z" },
			{ "type": 3, "release_date": "2026-09-20T00:00:00.000Z" }
		] },
		{ "iso_3166_1": "AU", "release_dates": [
			{ "type": 5, "release_date": "2026-12-01T00:00:00.000Z" }
		] }
	] }
}`

const releaseTvJSON = `{
	"id": 1399,
	"status": "Returning Series",
	"firstAirDate": "2024-04-01",
	"lastEpisodeToAir": { "airDate": "2026-12-04", "seasonNumber": 3, "episodeNumber": 5 },
	"nextEpisodeToAir": { "airDate": "2026-12-11", "seasonNumber": 3, "episodeNumber": 6 },
	"seasons": [
		{ "seasonNumber": 0, "airDate": "2023-01-01" },
		{ "seasonNumber": 1, "airDate": "2024-04-01" },
		{ "seasonNumber": 2, "airDate": "2025-05-01" },
		{ "seasonNumber": 3, "airDate": "2026-11-06" },
		{ "seasonNumber": 4, "airDate": null }
	]
}`

func lookupOf(country, fallback string, worldwide bool) releaseLookup {
	return releaseLookup{Country: country, Fallback: fallback, Worldwide: worldwide}
}

func movieEntry(t *testing.T, l releaseLookup) *releaseEntry {
	t.Helper()
	e, ok := parseSeerrMovie([]byte(releaseMovieJSON), 603, l, releaseToday)
	if !ok {
		t.Fatal("movie didn't parse")
	}
	return e
}

func tvEntry(t *testing.T) *releaseEntry {
	t.Helper()
	e, ok := parseSeerrTv([]byte(releaseTvJSON), 1399, releaseToday)
	if !ok {
		t.Fatal("series didn't parse")
	}
	return e
}

func valuesOf(e *releaseEntry, kind, field string, l releaseLookup, season int) ([]string, bool) {
	f := &releaseFacts{entry: e, kind: kind, season: season, lookup: l, today: releaseToday}
	return f.values(field)
}

func wantValues(t *testing.T, got []string, known bool, want ...string) {
	t.Helper()
	if !known || !slices.Equal(got, want) {
		t.Errorf("got %v (known %v), want %v", got, known, want)
	}
}

func TestAMovieKeepsOnlyTheTwoCountriesAndTheEarliestDate(t *testing.T) {
	e := movieEntry(t, lookupOf("DE", "US", true))
	if e.Theatrical.Primary != "2026-09-20" || e.Theatrical.Fallback != "2026-09-12" || e.Theatrical.Worldwide != "2026-09-12" {
		t.Errorf("theatrical = %+v", e.Theatrical)
	}
	if e.Digital.Primary != "" || e.Digital.Fallback != "2026-11-25" || e.Physical.Worldwide != "2026-12-01" {
		t.Errorf("digital = %+v, physical = %+v", e.Digital, e.Physical)
	}
	if e.Countries != "DE|US" {
		t.Errorf("countries = %q", e.Countries)
	}
}

func TestEachKindFallsBackOnItsOwn(t *testing.T) {
	l := lookupOf("DE", "US", true)
	f := &releaseFacts{entry: movieEntry(t, l), kind: kindMovie, lookup: l, today: releaseToday}
	for field, want := range map[string][2]string{
		fieldTheatrical: {"80", "DE"}, fieldDigital: {"14", "US"}, fieldPhysical: {"8", "world"},
	} {
		days, source, known := f.days(field)
		if !known || days == nil || *days != atoi(want[0]) || source != want[1] {
			t.Errorf("%s = %v %q", field, days, source)
		}
	}
}

func atoi(s string) int {
	n := 0
	for _, c := range s {
		n = n*10 + int(c-'0')
	}
	return n
}

func TestWithoutFallbacksAMissingDateIsAbsent(t *testing.T) {
	l := lookupOf("DE", "", false)
	got, known := valuesOf(movieEntry(t, l), kindMovie, fieldDigital, l, 0)
	wantValues(t, got, known)
	got, known = valuesOf(movieEntry(t, l), kindMovie, fieldTheatrical, l, 0)
	wantValues(t, got, known, "80")
}

func TestDatesPickedForOtherCountriesAreUnknown(t *testing.T) {
	e := movieEntry(t, defaultReleaseLookup())
	if _, known := valuesOf(e, kindMovie, fieldDigital, lookupOf("DE", "US", true), 0); known {
		t.Error("dates for the US read as Germany's")
	}
	if !releaseStale(e, lookupOf("DE", "US", true), releaseToday, releaseToday) {
		t.Error("another country needs a new fetch")
	}
	if releaseStale(e, lookupOf("US", "US", false), releaseToday, releaseToday) {
		t.Error("the worldwide switch needs no new fetch")
	}
}

func TestReleaseFieldsOnlyApplyToMovies(t *testing.T) {
	if _, known := valuesOf(movieEntry(t, defaultReleaseLookup()), kindSeries, fieldDigital, defaultReleaseLookup(), 0); known {
		t.Error("a series read a movie's date")
	}
	if _, known := valuesOf(nil, kindMovie, fieldDigital, defaultReleaseLookup(), 0); known {
		t.Error("no entry is unknown")
	}
}

func TestASeriesReadsItsStatusSeasonsAndEpisodes(t *testing.T) {
	e := tvEntry(t)
	l := defaultReleaseLookup()
	for field, want := range map[string]string{
		fieldSeriesStatus: "Continuing", fieldSeasonLatest: "33", fieldEpisodeLast: "5", fieldEpisodeNext: "2", fieldSeriesFirstAired: "982",
	} {
		got, known := valuesOf(e, kindSeries, field, l, 0)
		wantValues(t, got, known, want)
	}
	got, known := valuesOf(e, kindSeries, fieldSeasonNext, l, 0)
	wantValues(t, got, known)
	if slices.ContainsFunc(e.Seasons, func(s releaseSeason) bool { return s.Number == 0 }) {
		t.Error("specials were kept")
	}
}

func TestANextSeasonPremiereCountsFromItsFirstEpisode(t *testing.T) {
	e := tvEntry(t)
	e.Last = &releaseEpisode{Season: 3, Episode: 10, AirDate: "2026-11-20"}
	e.Next = &releaseEpisode{Season: 4, Episode: 1, AirDate: "2027-01-08"}
	l := defaultReleaseLookup()
	got, known := valuesOf(e, kindSeries, fieldSeasonNext, l, 0)
	wantValues(t, got, known, "30")
	got, known = valuesOf(e, kindSeason, fieldSeasonNext, l, 4)
	wantValues(t, got, known, "30")
	got, known = valuesOf(e, kindSeason, fieldSeasonNext, l, 3)
	wantValues(t, got, known)
}

func TestASeasonOnlyCountsItsOwnEpisodes(t *testing.T) {
	e := tvEntry(t)
	l := defaultReleaseLookup()
	got, known := valuesOf(e, kindSeason, fieldEpisodeLast, l, 3)
	wantValues(t, got, known, "5")
	got, known = valuesOf(e, kindSeason, fieldEpisodeLast, l, 2)
	wantValues(t, got, known)
	got, known = valuesOf(e, kindSeason, fieldSeasonLatest, l, 2)
	wantValues(t, got, known, "587")
	if _, known := valuesOf(e, kindEpisode, fieldEpisodeLast, l, 0); known {
		t.Error("an episode read its series' values")
	}
}

func TestRunningTitlesAreFetchedEveryNight(t *testing.T) {
	e := tvEntry(t)
	if releaseMaxAge(e, releaseToday) != releaseDaily {
		t.Error("a running series is read every night")
	}
	e.Status = "Ended"
	if releaseMaxAge(e, releaseToday) != releaseMonthly {
		t.Error("an ended series is read monthly")
	}
	m := movieEntry(t, defaultReleaseLookup())
	if releaseMaxAge(m, releaseToday) != releaseDaily || releaseMaxAge(m, releaseToday.AddDate(2, 0, 0)) != releaseMonthly {
		t.Error("a movie is read nightly only around its releases")
	}
	if releaseStale(m, defaultReleaseLookup(), releaseToday.Add(19*time.Hour), releaseToday) ||
		!releaseStale(m, defaultReleaseLookup(), releaseToday.Add(21*time.Hour), releaseToday) {
		t.Error("the nightly age is 20 hours")
	}
}

func TestTmdbStatusesReadAsJellyfinsWords(t *testing.T) {
	for in, want := range map[string]string{"Returning Series": "Continuing", "Cancelled": "Canceled", "In Production": "Upcoming", "Something": ""} {
		if got := seriesStatus(in); got != want {
			t.Errorf("%q = %q, want %q", in, got, want)
		}
	}
}

func releaseRule(conditions ...badgeCondition) badgeRule {
	return badgeRule{Label: "X", Conditions: conditions}
}

func when(field, op, value, match string) badgeCondition {
	return badgeCondition{Field: field, Operator: op, Value: value, Match: match}
}

func movieWith(theatrical, digital time.Time) *releaseEntry {
	day := func(t time.Time) releaseDay {
		if t.IsZero() {
			return ""
		}
		return releaseDay(t.Format(time.DateOnly))
	}
	return &releaseEntry{Format: releaseFormat, MediaType: "movie", Countries: defaultReleaseLookup().countryKey(),
		Theatrical: &releaseDates{Primary: day(theatrical)}, Digital: &releaseDates{Primary: day(digital)}, Physical: &releaseDates{}}
}

func showsFor(rule badgeRule, kind string, e *releaseEntry) bool {
	file := BadgeFile{NoFile: true, Kind: kind, release: &releaseFacts{entry: e, kind: kind, lookup: defaultReleaseLookup(), today: releaseToday}}
	return len(matchBadges([]badgeRule{rule}, file, newBadgeDefaults())) > 0
}

func TestAMovieStillInCinemasShowsUntilItsDigitalRelease(t *testing.T) {
	inCinemas := releaseRule(when(fieldTheatrical, "atMost", "60", "any"), when(fieldDigital, "atLeast", "0", "none"))
	days := func(n int) time.Time { return releaseToday.AddDate(0, 0, n) }
	for _, c := range []struct {
		theatrical, digital time.Time
		want                bool
	}{
		{days(-20), time.Time{}, true},
		{days(-20), days(10), true},
		{days(-20), days(-1), false},
		{days(-90), time.Time{}, false},
	} {
		if got := showsFor(inCinemas, kindMovie, movieWith(c.theatrical, c.digital)); got != c.want {
			t.Errorf("cinema %v digital %v = %v", c.theatrical, c.digital, got)
		}
	}
}

func TestUnknownReleaseDataNeverLetsNoneHold(t *testing.T) {
	noDigital := releaseRule(when(fieldDigital, "atLeast", "0", "none"))
	if showsFor(noDigital, kindMovie, nil) || showsFor(noDigital, kindSeries, movieWith(time.Time{}, time.Time{})) {
		t.Error("unknown data passed a none")
	}
	if len(matchBadges([]badgeRule{noDigital}, BadgeFile{Kind: kindMovie}, newBadgeDefaults())) > 0 {
		t.Error("no facts passed a none")
	}
}

func TestARunningSeriesHasEpisodesOnBothSides(t *testing.T) {
	airing := releaseRule(when(fieldEpisodeLast, "atMost", "10", "any"), when(fieldEpisodeNext, "atLeast", "0", "any"), when(fieldEpisodeNext, "atMost", "10", "any"))
	e := &releaseEntry{Format: releaseFormat, MediaType: "tv", Status: "Continuing",
		Last: &releaseEpisode{Season: 2, Episode: 4, AirDate: "2026-12-04"},
		Next: &releaseEpisode{Season: 2, Episode: 5, AirDate: "2026-12-11"}}
	if !showsFor(airing, kindSeries, e) {
		t.Error("a weekly series isn't running")
	}
	e.Next.AirDate = "2027-03-09"
	if showsFor(airing, kindSeries, e) {
		t.Error("a series on a break is running")
	}
	e.Next = nil
	if showsFor(airing, kindSeries, e) {
		t.Error("a finished season is running")
	}
}

func TestTheItemTypeLimitsALabel(t *testing.T) {
	moviesOnly := releaseRule(when(fieldItemType, "oneOf", "Movie, Series", "any"))
	if len(matchBadges([]badgeRule{moviesOnly}, BadgeFile{Path: "/a.mkv", Tracks: []BadgeTrack{}, Kind: kindMovie}, newBadgeDefaults())) == 0 {
		t.Error("a movie didn't pass")
	}
	if len(matchBadges([]badgeRule{moviesOnly}, BadgeFile{Path: "/a.mkv", Tracks: []BadgeTrack{}, Kind: kindEpisode}, newBadgeDefaults())) > 0 {
		t.Error("an episode passed")
	}
	if len(matchBadges([]badgeRule{moviesOnly}, BadgeFile{Path: "/a.mkv", Tracks: []BadgeTrack{}}, newBadgeDefaults())) > 0 {
		t.Error("an unknown kind passed")
	}
}

func TestOnlyEnabledRulesOnReleaseFieldsAskForReleaseData(t *testing.T) {
	release := releaseRule(when(fieldDigital, "atMost", "30", "any"))
	path := releaseRule(when("Path", "contains", "REMUX", "any"))
	if !usesReleaseFields([]badgeRule{path, release}) || usesReleaseFields([]badgeRule{path}) {
		t.Error("release fields weren't spotted")
	}
	off := false
	release.Enabled = &off
	if usesReleaseFields([]badgeRule{path, release}) {
		t.Error("a rule that is off asked for release data")
	}
}

func TestTheVersionMovesWithTheExtra(t *testing.T) {
	rules := []badgeRule{releaseRule(when(fieldDigital, "atMost", "30", "any"))}
	if badgeVersion(rules, newBadgeDefaults(), "2026-12-09|1") == badgeVersion(rules, newBadgeDefaults(), "2026-12-10|1") {
		t.Error("a new day kept the version")
	}
}

func TestReleaseKeys(t *testing.T) {
	if mediaType, id, ok := parseReleaseKey("movie:603"); !ok || mediaType != "movie" || id != 603 {
		t.Error("movie:603 didn't parse")
	}
	for _, bad := range []string{"episode:1", "tv:-3", "tv:+3", "movie"} {
		if _, _, ok := parseReleaseKey(bad); ok {
			t.Errorf("%q parsed", bad)
		}
	}
	if (BadgeFile{Kind: kindSeason, TmdbID: 1399}).releaseKey() != "tv:1399" || (BadgeFile{Kind: kindEpisode, TmdbID: 1}).releaseKey() != "" {
		t.Error("keys for seasons and episodes")
	}
}

// fakeReleaseSeerr answers the release info's Seerr requests.
type fakeReleaseSeerr struct {
	mu      sync.Mutex
	asked   []string
	status  int
	session bool
	body    string
}

func (f *fakeReleaseSeerr) get(_ context.Context, path string) (int, []byte, bool, error) {
	f.mu.Lock()
	defer f.mu.Unlock()
	f.asked = append(f.asked, path)
	if !f.session {
		return 0, nil, false, nil
	}
	body := releaseTvJSON
	if strings.HasPrefix(path, "movie/") {
		body = releaseMovieJSON
	}
	if f.body != "" {
		body = f.body
	}
	return f.status, []byte(body), true, nil
}

// releaseConfig is the test config with Seerr on and one release label,
// changed by extra. saveConfig replaces the whole config.
func releaseConfig(extra map[string]any) map[string]any {
	c := map[string]any{
		"SeerrEnabled": true, "SeerrUrl": "http://seerr.local:5055",
		"PosterBadgeRules": []any{map[string]any{"Label": "New", "Conditions": []any{map[string]any{"Field": fieldDigital, "Operator": "atMost", "Value": "30"}}}},
	}
	for k, v := range extra {
		c[k] = v
	}
	return c
}

func releaseServer(t *testing.T, seerr *fakeReleaseSeerr) *Server {
	t.Helper()
	s := newTestServer()
	saveConfig(t, s, releaseConfig(nil))
	s.release.now = func() time.Time { return releaseToday.Add(3 * time.Hour) }
	s.release.spacing = 0
	s.release.get = seerr.get
	return s
}

func TestAMissingEntryIsFetchedInTheBackground(t *testing.T) {
	seerr := &fakeReleaseSeerr{status: 200, session: true}
	s := releaseServer(t, seerr)
	enabled, l := s.release.settings(context.Background())
	if !enabled {
		t.Fatal("release data is off")
	}
	f := s.release.facts(context.Background(), BadgeFile{Kind: kindMovie, TmdbID: 603}, enabled, l)
	if f.entry != nil {
		t.Fatal("an entry before any fetch")
	}
	deadline := time.Now().Add(5 * time.Second)
	for s.release.entry(context.Background(), "movie:603") == nil {
		if time.Now().After(deadline) {
			t.Fatal("the entry was never fetched")
		}
		time.Sleep(10 * time.Millisecond)
	}
	if !slices.Equal(seerr.asked, []string{"movie/603"}) {
		t.Errorf("asked %v", seerr.asked)
	}
}

func TestANightlyRunStopsWithoutAnAdminSession(t *testing.T) {
	seerr := &fakeReleaseSeerr{status: 200}
	s := releaseServer(t, seerr)
	run := s.release.refresh(context.Background(), []string{"movie:1", "movie:2"}, time.Minute)
	if !run.stoppedEarly || len(seerr.asked) != 1 {
		t.Errorf("run %+v, asked %v", run, seerr.asked)
	}
}

func TestANightlyRunStopsWhenSeerrKeepsFailing(t *testing.T) {
	seerr := &fakeReleaseSeerr{status: 500, session: true}
	s := releaseServer(t, seerr)
	var keys []string
	for i := 1; i <= 20; i++ {
		keys = append(keys, releaseKey("movie", i))
	}
	run := s.release.refresh(context.Background(), keys, time.Minute)
	if !run.stoppedEarly || len(seerr.asked) != releaseMaxFailures {
		t.Errorf("run %+v, asked %d", run, len(seerr.asked))
	}
}

func TestAnUnknownTitleIsKept(t *testing.T) {
	seerr := &fakeReleaseSeerr{status: 404, session: true}
	s := releaseServer(t, seerr)
	s.release.refresh(context.Background(), []string{"movie:1"}, time.Minute)
	second := s.release.refresh(context.Background(), []string{"movie:1"}, time.Minute)
	if e := s.release.entry(context.Background(), "movie:1"); e == nil || !e.NotFound || second.stale != 0 || len(seerr.asked) != 1 {
		t.Errorf("entry %+v, second %+v, asked %v", e, second, seerr.asked)
	}
}

func TestReleaseDataIsOffWithoutALabelThatReadsIt(t *testing.T) {
	s := newTestServer()
	saveConfig(t, s, map[string]any{"SeerrEnabled": true, "SeerrUrl": "http://seerr.local:5055"})
	if enabled, _ := s.release.settings(context.Background()); enabled {
		t.Error("release data is on without a label")
	}
}

func TestATitleSeerrCantReadIsStoredAndDoesntStopTheRun(t *testing.T) {
	seerr := &fakeReleaseSeerr{status: 500, session: true, body: `{"message":"Unable to retrieve movie."}`}
	s := releaseServer(t, seerr)
	var keys []string
	for i := 1; i <= 20; i++ {
		keys = append(keys, releaseKey("movie", i))
	}
	run := s.release.refresh(context.Background(), keys, time.Minute)
	e := s.release.entry(context.Background(), "movie:1")
	if run.stoppedEarly || run.stored != 20 || e == nil || !e.NotFound || e.Misses != 1 || releaseMaxAge(e, releaseToday) != releaseDaily {
		t.Errorf("run %+v, entry %+v", run, e)
	}
}

func TestMissesBackOffToAMonth(t *testing.T) {
	l := defaultReleaseLookup()
	now := releaseToday
	first := releaseMissing(nil, "tv", 5, l, now)
	second := releaseMissing(first, "tv", 5, l, now)
	third := releaseMissing(second, "tv", 5, l, now)
	notFound, _ := readSeerrAnswer(404, nil, "tv", 5, l, now)
	if releaseMaxAge(second, now) != releaseWeekly || releaseMaxAge(third, now) != releaseMonthly || releaseMaxAge(notFound, now) != releaseMonthly {
		t.Errorf("ages %v %v %v", releaseMaxAge(second, now), releaseMaxAge(third, now), releaseMaxAge(notFound, now))
	}
}

func TestAMissKeepsTheDatesReadBefore(t *testing.T) {
	l := defaultReleaseLookup()
	old := movieEntry(t, l)
	now := old.FetchedAt.Add(48 * time.Hour)
	kept := releaseMissing(old, "movie", 603, l, now)
	if kept.NotFound || !kept.FetchedAt.Equal(now) || !sameReleaseValues(old, kept) {
		t.Errorf("kept %+v", kept)
	}
}

func TestTheGenerationMovesOnlyForNewValuesAndAtMostEveryTenMinutes(t *testing.T) {
	seerr := &fakeReleaseSeerr{status: 200, session: true}
	s := releaseServer(t, seerr)
	now := releaseToday.Add(3 * time.Hour)
	s.release.now = func() time.Time { return now }
	gen := func() int64 {
		s.release.mu.Lock()
		defer s.release.mu.Unlock()
		return s.release.currentGeneration()
	}
	start := gen()
	ctx := context.Background()
	s.release.refresh(ctx, []string{"movie:603"}, time.Minute)
	if gen() != start+1 {
		t.Fatalf("after the first fetch %d, want %d", gen(), start+1)
	}
	now = now.Add(time.Minute)
	s.release.refresh(ctx, []string{"tv:1399"}, time.Minute)
	if gen() != start+1 {
		t.Errorf("moved again within ten minutes: %d", gen())
	}
	now = now.Add(10 * time.Minute)
	if gen() != start+2 {
		t.Errorf("the waiting change didn't show: %d", gen())
	}
	now = now.Add(24 * time.Hour)
	s.release.refresh(ctx, []string{"movie:603", "tv:1399"}, time.Minute)
	now = now.Add(time.Hour)
	if gen() != start+2 {
		t.Errorf("the same values moved it: %d", gen())
	}
}

func TestARestartNeverRepeatsAGeneration(t *testing.T) {
	s := newTestServer()
	before := newReleaseInfo(s).generation
	time.Sleep(1100 * time.Millisecond)
	if after := newReleaseInfo(s).generation; after <= before {
		t.Errorf("before %d, after %d", before, after)
	}
}

func TestACancelledRunStillSavesWhatItFetched(t *testing.T) {
	seerr := &fakeReleaseSeerr{status: 200, session: true}
	s := releaseServer(t, seerr)
	ctx, cancel := context.WithCancel(context.Background())
	s.release.get = func(c context.Context, path string) (int, []byte, bool, error) {
		cancel()
		return seerr.get(c, path)
	}
	s.release.refresh(ctx, []string{"movie:603", "tv:1399"}, time.Minute)
	var stored map[string]*releaseEntry
	if _, err := s.loadJSON(context.Background(), keyReleaseInfo, &stored); err != nil || stored["movie:603"] == nil {
		t.Errorf("stored %v, err %v", stored, err)
	}
}

func TestARolledAdminCookieIsKeptUnlessTheSessionChanged(t *testing.T) {
	s := newTestServer()
	ctx := context.Background()
	if err := s.saveJSON(ctx, keySeerrSessions, map[string]seerrSession{"7": {Cookie: "old", CookieName: "connect.sid", SeerrUserID: 1}}); err != nil {
		t.Fatal(err)
	}
	if err := s.rotateAdminSeerrCookie(ctx, "7", "old", "new"); err != nil {
		t.Fatal(err)
	}
	if err := s.rotateAdminSeerrCookie(ctx, "7", "stale", "other"); err != nil {
		t.Fatal(err)
	}
	if admins := s.adminSeerrAccounts(ctx); len(admins) != 1 || admins[0].account != "7" || admins[0].session.Cookie != "new" {
		t.Errorf("admins %+v", admins)
	}
}

func TestAMissingStatusOrFirstDateIsUnknown(t *testing.T) {
	e := tvEntry(t)
	e.Status, e.FirstAired = "", ""
	l := lookupOf("US", "US", true)
	if _, known := valuesOf(e, kindSeries, fieldSeriesStatus, l, 0); known {
		t.Error("a missing status is known")
	}
	if _, known := valuesOf(e, kindSeries, fieldSeriesFirstAired, l, 0); known {
		t.Error("a missing first date is known")
	}
	f := &releaseFacts{entry: e, kind: kindSeries, lookup: l, today: releaseToday}
	for _, row := range f.describe() {
		if row["field"] == fieldSeriesStatus {
			t.Error("the test shows a status Seerr didn't send")
		}
	}
}

func TestASeasonWithoutANumberKnowsOnlyTheSeriesValues(t *testing.T) {
	e := tvEntry(t)
	l := lookupOf("US", "US", true)
	for _, field := range []string{fieldSeasonNext, fieldEpisodeNext} {
		if _, known := valuesOf(e, kindSeason, field, l, 0); known {
			t.Errorf("%s is known for a season without a number", field)
		}
	}
	got, known := valuesOf(e, kindSeason, fieldSeriesStatus, l, 0)
	wantValues(t, got, known, "Continuing")
}

func TestAPremiereCountsOnItsDayAndAfterSeerrMovesItToLast(t *testing.T) {
	e := tvEntry(t)
	e.Seasons = slices.DeleteFunc(e.Seasons, func(s releaseSeason) bool { return s.Number == 4 })
	e.Next = &releaseEpisode{Season: 4, Episode: 1, AirDate: releaseDay(releaseToday.Format(time.DateOnly))}
	l := lookupOf("US", "US", true)
	got, known := valuesOf(e, kindSeries, fieldSeasonLatest, l, 0)
	wantValues(t, got, known, "0")
	got, known = valuesOf(e, kindSeason, fieldSeasonLatest, l, 4)
	wantValues(t, got, known, "0")
	e.Last, e.Next = e.Next, nil
	got, known = valuesOf(e, kindSeason, fieldSeasonLatest, l, 4)
	wantValues(t, got, known, "0")
}

func TestANullAnswerKeepsTheStoredDates(t *testing.T) {
	l := lookupOf("US", "US", true)
	if _, ok := parseSeerrMovie([]byte("null"), 1, l, releaseToday); ok {
		t.Error("a null movie was read")
	}
	if _, ok := parseSeerrTv([]byte(" null "), 1, releaseToday); ok {
		t.Error("a null series was read")
	}
}

func TestARunStopsWhenFetchingIsTurnedOff(t *testing.T) {
	seerr := &fakeReleaseSeerr{status: 200, session: true}
	s := releaseServer(t, seerr)
	get := s.release.get
	s.release.get = func(ctx context.Context, path string) (int, []byte, bool, error) {
		saveConfig(t, s, releaseConfig(map[string]any{"SeerrEnabled": false}))
		return get(ctx, path)
	}
	run := s.release.refresh(context.Background(), []string{"movie:1", "movie:2", "movie:3"}, time.Minute)
	if !run.stoppedEarly || len(seerr.asked) != 1 {
		t.Errorf("run %+v, asked %v", run, seerr.asked)
	}
}

func TestDatesForCountriesChangedMeanwhileArentStored(t *testing.T) {
	seerr := &fakeReleaseSeerr{status: 200, session: true}
	s := releaseServer(t, seerr)
	get := s.release.get
	s.release.get = func(ctx context.Context, path string) (int, []byte, bool, error) {
		saveConfig(t, s, releaseConfig(map[string]any{"ReleaseCountry": "DE"}))
		return get(ctx, path)
	}
	s.release.refresh(context.Background(), []string{"movie:1"}, time.Minute)
	if e := s.release.entry(context.Background(), "movie:1"); e != nil {
		t.Errorf("stored %+v", e)
	}
}

func TestTheVersionMovesAtMidnightWhileFetchingIsOff(t *testing.T) {
	s := releaseServer(t, &fakeReleaseSeerr{})
	saveConfig(t, s, releaseConfig(map[string]any{"SeerrEnabled": false}))
	if enabled, _ := s.release.settings(context.Background()); enabled {
		t.Fatal("fetching is still on")
	}
	version := func() any {
		_, got := call(t, s, userMain, "GET", "/Moonfin/PosterBadges/Items", "", nil)
		return got["version"]
	}
	today := version()
	s.release.now = func() time.Time { return releaseToday.Add(27 * time.Hour) }
	if tomorrow := version(); tomorrow == today {
		t.Errorf("the version %v didn't move at midnight", today)
	}
}

func TestAFailedSaveIsTriedAgain(t *testing.T) {
	kv := &failingKV{KV: store.NewMemKV(), key: keyReleaseInfo, fail: true}
	s := NewServer("1.2.3", testHost(kv))
	saveConfig(t, s, releaseConfig(nil))
	s.release.now = func() time.Time { return releaseToday.Add(3 * time.Hour) }
	s.release.spacing = 0
	s.release.get = (&fakeReleaseSeerr{status: 200, session: true}).get
	ctx := context.Background()
	stored := func() bool {
		var all map[string]*releaseEntry
		_, _ = s.loadJSON(ctx, keyReleaseInfo, &all)
		return all["movie:603"] != nil
	}

	s.release.refresh(ctx, []string{"movie:603"}, time.Minute)
	if stored() {
		t.Fatal("saved although the write failed")
	}
	kv.fail = false
	// Nothing is stale now, so only the waiting save is left to do.
	s.release.refresh(ctx, []string{"movie:603"}, time.Minute)
	if !stored() {
		t.Error("the failed save wasn't tried again")
	}
}

func TestSeasonStartsComeFromTheSeasonFirst(t *testing.T) {
	l := lookupOf("US", "US", true)
	e := tvEntry(t)
	// Season 4 has no date: unknown for its poster, not "no next season".
	if _, known := valuesOf(e, kindSeason, fieldSeasonNext, l, 4); known {
		t.Error("an undated season has a known next start")
	}
	// The season row wins over an earlier first episode.
	e.Seasons = append(e.Seasons[:len(e.Seasons)-1], releaseSeason{Number: 4, AirDate: "2026-12-10"})
	e.Last = &releaseEpisode{Season: 4, Episode: 1, AirDate: "2026-12-09"}
	got, known := valuesOf(e, kindSeries, fieldSeasonNext, l, 0)
	wantValues(t, got, known, "1")
	got, known = valuesOf(e, kindSeries, fieldSeasonLatest, l, 0)
	wantValues(t, got, known, "33")
	// Specials never start a season.
	e = tvEntry(t)
	e.Last = &releaseEpisode{Season: 0, Episode: 1, AirDate: "2026-12-09"}
	got, known = valuesOf(e, kindSeries, fieldSeasonLatest, l, 0)
	wantValues(t, got, known, "33")
}

func TestARecordOfTheWrongShapeKeepsItsSiblings(t *testing.T) {
	l := lookupOf("US", "US", true)
	movie := `{"releases":{"results":[{"iso_3166_1":"US","release_dates":[
		{"type":"3","release_date":"2026-01-01"},{"type":3,"release_date":"2026-09-12"}]}]}}`
	e, ok := parseSeerrMovie([]byte(movie), 1, l, releaseToday)
	if !ok || e.Theatrical.Primary != "2026-09-12" {
		t.Errorf("movie %+v", e)
	}
	tv := `{"status":7,"seasons":[{"seasonNumber":"1","airDate":"2020-01-01"},{"seasonNumber":2,"airDate":"2021-01-01"}],
		"lastEpisodeToAir":{"airDate":5}}`
	e, ok = parseSeerrTv([]byte(tv), 2, releaseToday)
	if !ok || len(e.Seasons) != 1 || e.Seasons[0].Number != 2 || e.Status != "" || e.Last != nil {
		t.Errorf("series %+v", e)
	}
}

func TestACountryChangeKeepsASeriesAndDropsAMovie(t *testing.T) {
	seerr := &fakeReleaseSeerr{status: 200, session: true}
	s := releaseServer(t, seerr)
	get := s.release.get
	s.release.get = func(ctx context.Context, path string) (int, []byte, bool, error) {
		saveConfig(t, s, releaseConfig(map[string]any{"ReleaseCountry": "DE"}))
		return get(ctx, path)
	}
	run := s.release.refresh(context.Background(), []string{"movie:1", "tv:2"}, time.Minute)
	if s.release.entry(context.Background(), "movie:1") != nil {
		t.Error("kept a movie's dates for the old countries")
	}
	if s.release.entry(context.Background(), "tv:2") == nil {
		t.Error("dropped a series, which has no country")
	}
	if run.stored != 1 {
		t.Errorf("stored %d, want only the series", run.stored)
	}
}

func TestNoRequestStartsAfterTheBudget(t *testing.T) {
	seerr := &fakeReleaseSeerr{status: 200, session: true}
	s := releaseServer(t, seerr)
	// The queue holds the gate for the whole run, so the run can only end by
	// giving up its wait when the budget runs out.
	s.release.fetchGate <- struct{}{}
	defer func() { <-s.release.fetchGate }()
	done := make(chan releaseRun)
	go func() { done <- s.release.refresh(context.Background(), []string{"movie:1"}, 20*time.Millisecond) }()
	select {
	case run := <-done:
		if !run.stoppedEarly || len(seerr.asked) != 0 {
			t.Errorf("run %+v, asked %v", run, seerr.asked)
		}
	case <-time.After(10 * time.Second):
		t.Fatal("the run kept waiting for the fetch gate after its budget")
	}
}

func TestAnotherAdminIsTriedWhenSeerrRefusesOne(t *testing.T) {
	var asked []string
	seerr := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		c, _ := r.Cookie("connect.sid")
		asked = append(asked, c.Value)
		if c.Value == "dead" {
			w.WriteHeader(http.StatusUnauthorized)
			return
		}
		_, _ = w.Write([]byte(releaseMovieJSON))
	}))
	defer seerr.Close()
	s := newTestServer()
	ctx := context.Background()
	saveConfig(t, s, map[string]any{"SeerrEnabled": true, "SeerrUrl": seerr.URL})
	if err := s.saveJSON(ctx, keySeerrSessions, map[string]seerrSession{
		"1": {Cookie: "dead", CookieName: "connect.sid", SeerrUserID: 1},
		"2": {Cookie: "live", CookieName: "connect.sid", SeerrUserID: 5, Permissions: seerrAdminBit},
		"3": {Cookie: "user", CookieName: "connect.sid", SeerrUserID: 6},
	}); err != nil {
		t.Fatal(err)
	}
	status, _, hasSession, err := s.release.seerrGet(ctx, "movie/603")
	if err != nil || !hasSession || status != http.StatusOK || !slices.Equal(asked, []string{"dead", "live"}) {
		t.Errorf("status %d, session %v, err %v, asked %v", status, hasSession, err, asked)
	}
	if len(s.adminSeerrAccounts(ctx)) != 2 {
		t.Error("a refused session was removed")
	}
}
