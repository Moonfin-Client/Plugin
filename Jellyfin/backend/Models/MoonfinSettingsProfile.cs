using System.Text.Json.Serialization;

namespace Moonfin.Server.Models;

/// <summary>
/// A single settings profile containing all UI/feature preferences.
/// Used for global, desktop, mobile, and TV profiles.
/// Device-specific profiles store only overrides (nullable fields).
/// </summary>
public class MoonfinSettingsProfile
{
    [JsonPropertyName("desktopMediaBarProvider")]
    public string? DesktopMediaBarProvider { get; set; }

    [JsonPropertyName("seerrEnabled")]
    public bool? SeerrEnabled { get; set; }

    [JsonPropertyName("seerrApiKey")]
    public string? SeerrApiKey { get; set; }

    // Older apps store false here whether or not anyone picked it, so newer ones use seerrHideNsfw.
    [JsonPropertyName("seerrBlockNsfw")]
    public bool? SeerrBlockNsfw { get; set; }

    [JsonPropertyName("seerrHideNsfw")]
    public bool? SeerrHideNsfw { get; set; }

    [JsonPropertyName("seerrShowMissingCollectionItems")]
    public bool? SeerrShowMissingCollectionItems { get; set; }

    [JsonPropertyName("showSeerrAvailabilityBadges")]
    public bool? ShowSeerrAvailabilityBadges { get; set; }

    [JsonPropertyName("seerrBadgeStyle")]
    public string? SeerrBadgeStyle { get; set; }

    [JsonPropertyName("showBookDiscoverTab")]
    public bool? ShowBookDiscoverTab { get; set; }

    [JsonPropertyName("bookFoldersAsSeries")]
    public bool? BookFoldersAsSeries { get; set; }

    [JsonPropertyName("seerrRows")]
    public SeerrRowsConfig? SeerrRows { get; set; }

    [JsonPropertyName("mdblistEnabled")]
    public bool? MdblistEnabled { get; set; }

    [JsonPropertyName("mdblistApiKey")]
    public string? MdblistApiKey { get; set; }

    [JsonPropertyName("mdblistRatingSources")]
    public List<string>? MdblistRatingSources { get; set; }

    [JsonPropertyName("mdblistShowRatingNames")]
    public bool? MdblistShowRatingNames { get; set; }

    [JsonPropertyName("mdblistShowRatingBadges")]
    public bool? MdblistShowRatingBadges { get; set; }

    [JsonPropertyName("tmdbApiKey")]
    public string? TmdbApiKey { get; set; }

    [JsonPropertyName("tmdbEpisodeRatingsEnabled")]
    public bool? TmdbEpisodeRatingsEnabled { get; set; }

    [JsonPropertyName("homeRowsMdblistEnabled")]
    public bool? HomeRowsMdblistEnabled { get; set; }

    [JsonPropertyName("homeRowsMdblistRatingSources")]
    public List<string>? HomeRowsMdblistRatingSources { get; set; }

    [JsonPropertyName("homeRowsTmdbEpisodeRatingsEnabled")]
    public bool? HomeRowsTmdbEpisodeRatingsEnabled { get; set; }

    [JsonPropertyName("homeRowsMdblistShowRatingNames")]
    public bool? HomeRowsMdblistShowRatingNames { get; set; }

    [JsonPropertyName("homeRowsMdblistShowRatingBadges")]
    public bool? HomeRowsMdblistShowRatingBadges { get; set; }

    [JsonPropertyName("mediaBarMdblistEnabled")]
    public bool? MediaBarMdblistEnabled { get; set; }

    [JsonPropertyName("mediaBarMdblistRatingSources")]
    public List<string>? MediaBarMdblistRatingSources { get; set; }

    [JsonPropertyName("mediaBarMdblistShowRatingNames")]
    public bool? MediaBarMdblistShowRatingNames { get; set; }

    [JsonPropertyName("mediaBarMdblistShowRatingBadges")]
    public bool? MediaBarMdblistShowRatingBadges { get; set; }

    [JsonPropertyName("detailsBackdropOpacity")]
    public int? DetailsBackdropOpacity { get; set; }

    [JsonPropertyName("detailsBackdropBlur")]
    public int? DetailsBackdropBlur { get; set; }

    [JsonPropertyName("navbarPosition")]
    public string? NavbarPosition { get; set; }

    [JsonPropertyName("navbarColor")]
    public string? NavbarColor { get; set; }

    [JsonPropertyName("navbarOpacity")]
    public int? NavbarOpacity { get; set; }

    [JsonPropertyName("navbarAlwaysExpanded")]
    public bool? NavbarAlwaysExpanded { get; set; }

    [JsonPropertyName("bottomNavbarStyle")]
    public string? BottomNavbarStyle { get; set; }

    [JsonPropertyName("topNavbarStyle")]
    public string? TopNavbarStyle { get; set; }

    [JsonPropertyName("sidebarStyle")]
    public string? SidebarStyle { get; set; }

    // Up to three tab ids, empty lets the client pick them from the nav button toggles.
    [JsonPropertyName("bottomNavbarTabs")]
    public List<string>? BottomNavbarTabs { get; set; }

    [JsonPropertyName("mediaBarTrailerCaptions")]
    public bool? MediaBarTrailerCaptions { get; set; }

    [JsonPropertyName("focusColor")]
    public string? FocusColor { get; set; }

    [JsonPropertyName("detailScreenStyle")]
    public string? DetailScreenStyle { get; set; }

    [JsonPropertyName("detailOriginalTitleMode")]
    public string? DetailOriginalTitleMode { get; set; }

    [JsonPropertyName("libraryOriginalTitleMode")]
    public string? LibraryOriginalTitleMode { get; set; }

    /// <summary>Language code for titles and overviews (e.g. "en"), or "app" for the app's
    /// interface language; null or empty keeps the server's.</summary>
    [JsonPropertyName("metadataLanguage")]
    public string? MetadataLanguage { get; set; }

    [JsonPropertyName("libraryStyle")]
    public string? LibraryStyle { get; set; }

    [JsonPropertyName("bookLibraryStyle")]
    public string? BookLibraryStyle { get; set; }

    [JsonPropertyName("musicLibraryStyle")]
    public string? MusicLibraryStyle { get; set; }

    [JsonPropertyName("detailExpandedTabs")]
    public bool? DetailExpandedTabs { get; set; }

    [JsonPropertyName("visualTheme")]
    public string? VisualTheme { get; set; }

    [JsonPropertyName("customThemeId")]
    public string? CustomThemeId { get; set; }

    [JsonPropertyName("oledMode")]
    public string? OledMode { get; set; }

    [JsonPropertyName("watchedIndicator")]
    public string? WatchedIndicator { get; set; }

    [JsonPropertyName("showPosterLabels")]
    public bool? ShowPosterLabels { get; set; }

    [JsonPropertyName("cardFocusExpansion")]
    public bool? CardFocusExpansion { get; set; }

    [JsonPropertyName("showShuffleButton")]
    public bool? ShowShuffleButton { get; set; }

    [JsonPropertyName("showGenresButton")]
    public bool? ShowGenresButton { get; set; }

    [JsonPropertyName("showFavoritesButton")]
    public bool? ShowFavoritesButton { get; set; }

    [JsonPropertyName("showCastButton")]
    public bool? ShowCastButton { get; set; }

    [JsonPropertyName("showSyncPlayButton")]
    public bool? ShowSyncPlayButton { get; set; }

    [JsonPropertyName("showLibrariesInToolbar")]
    public bool? ShowLibrariesInToolbar { get; set; }

    [JsonPropertyName("showLibrariesIndividually")]
    public bool? ShowLibrariesIndividually { get; set; }

    [JsonPropertyName("shuffleContentType")]
    public string? ShuffleContentType { get; set; }

    [JsonPropertyName("mergeContinueWatchingNextUp")]
    public bool? MergeContinueWatchingNextUp { get; set; }

    [JsonPropertyName("continueWatchingDefaultAction")]
    public string? ContinueWatchingDefaultAction { get; set; }

    [JsonPropertyName("nextUpMaxDays")]
    public int? NextUpMaxDays { get; set; }

    [JsonPropertyName("enableMultiServerLibraries")]
    public bool? EnableMultiServerLibraries { get; set; }

    [JsonPropertyName("mergeLibrariesByType")]
    public bool? MergeLibrariesByType { get; set; }

    [JsonPropertyName("enableFolderView")]
    public bool? EnableFolderView { get; set; }

    [JsonPropertyName("useDetailedSubHeadings")]
    public bool? UseDetailedSubHeadings { get; set; }

    [JsonPropertyName("confirmExit")]
    public bool? ConfirmExit { get; set; }

    [JsonPropertyName("mediaBarMode")]
    public string? MediaBarMode { get; set; }

    [JsonPropertyName("mediaBarItemCount")]
    public int? MediaBarItemCount { get; set; }

    [JsonPropertyName("mediaBarOpacity")]
    public int? MediaBarOpacity { get; set; }

    [JsonPropertyName("mediaBarOverlayColor")]
    public string? MediaBarOverlayColor { get; set; }

    [JsonPropertyName("mediaBarAutoAdvance")]
    public bool? MediaBarAutoAdvance { get; set; }

    [JsonPropertyName("mediaBarIntervalMs")]
    public int? MediaBarIntervalMs { get; set; }

    [JsonPropertyName("mediaBarRowPeek")]
    public bool? MediaBarRowPeek { get; set; }

    [JsonPropertyName("mediaBarTrailerPreview")]
    public bool? MediaBarTrailerPreview { get; set; }

    [JsonPropertyName("mediaBarTrailerAudio")]
    public bool? MediaBarTrailerAudio { get; set; }

    [JsonPropertyName("trailerVolume")]
    public int? TrailerVolume { get; set; }

    [JsonPropertyName("episodePreviewEnabled")]
    public bool? EpisodePreviewEnabled { get; set; }

    /// <summary>
    /// What a focused home card plays when EpisodePreviewEnabled is on: media for a clip of the
    /// title, trailer for its trailer. Off is written along with the switch turned off.
    /// </summary>
    [JsonPropertyName("mediaPreviewMode")]
    public string? MediaPreviewMode { get; set; }

    [JsonPropertyName("previewAudioEnabled")]
    public bool? PreviewAudioEnabled { get; set; }

    [JsonPropertyName("previewVolume")]
    public int? PreviewVolume { get; set; }

    [JsonPropertyName("mediaBarSourceType")]
    public string? MediaBarSourceType { get; set; }

    [JsonPropertyName("mediaBarSortOrder")]
    public string? MediaBarSortOrder { get; set; }

    [JsonPropertyName("mediaBarNewReleaseBanner")]
    public bool? MediaBarNewReleaseBanner { get; set; }

    [JsonPropertyName("mediaBarNewReleaseDays")]
    public int? MediaBarNewReleaseDays { get; set; }

    /// <summary>
    /// Which labels the bar shows, comma separated: newSeries, newSeason, newEpisodes, newMovie.
    /// </summary>
    [JsonPropertyName("mediaBarNewReleaseKinds")]
    public string? MediaBarNewReleaseKinds { get; set; }

    /// <summary>How many days after its release a movie stays new.</summary>
    [JsonPropertyName("mediaBarNewMovieDays")]
    public int? MediaBarNewMovieDays { get; set; }

    /// <summary>Whether the new movie label shows the movie's tagline under it.</summary>
    [JsonPropertyName("mediaBarNewMovieDetail")]
    public bool? MediaBarNewMovieDetail { get; set; }

    /// <summary>Series the user has started or marked as favorite go first in the bar.</summary>
    [JsonPropertyName("mediaBarFollowedFirst")]
    public bool? MediaBarFollowedFirst { get; set; }

    [JsonPropertyName("mediaBarCollectionIds")]
    public List<string>? MediaBarCollectionIds { get; set; }

    [JsonPropertyName("mediaBarLibraryIds")]
    public List<string>? MediaBarLibraryIds { get; set; }

    [JsonPropertyName("mediaBarExcludedGenres")]
    public List<string>? MediaBarExcludedGenres { get; set; }

    /// <summary>
    /// The outside lists the media bar also draws from, by the home row id each list has.
    /// </summary>
    [JsonPropertyName("mediaBarExternalLists")]
    public List<string>? MediaBarExternalLists { get; set; }

    [JsonPropertyName("seasonalSurprise")]
    public string? SeasonalSurprise { get; set; }

    [JsonPropertyName("seasonalDensity")]
    public string? SeasonalDensity { get; set; }

    [JsonPropertyName("seasonalFollower")]
    public bool? SeasonalFollower { get; set; }

    [JsonPropertyName("seasonalRowEnabled")]
    public bool? SeasonalRowEnabled { get; set; }

    /// <summary>"auto", an ISO alpha-2 code, or "other".</summary>
    [JsonPropertyName("seasonalRowCountry")]
    public string? SeasonalRowCountry { get; set; }

    /// <summary>Holiday ids the user switched off.</summary>
    [JsonPropertyName("seasonalRowHiddenHolidays")]
    public List<string>? SeasonalRowHiddenHolidays { get; set; }

    [JsonPropertyName("seasonalRowAllYear")]
    public bool? SeasonalRowAllYear { get; set; }

    [JsonPropertyName("homeBackdropEnabled")]
    public bool? HomeBackdropEnabled { get; set; }

    /// <summary>
    /// How TV and desktop apps draw the home backdrop when HomeBackdropEnabled is on: fullScreen
    /// behind everything, corner faded out from the top right, or top showing only its top half
    /// faded out toward the middle. Off is written along with the switch turned off.
    /// </summary>
    [JsonPropertyName("homeBackdropStyle")]
    public string? HomeBackdropStyle { get; set; }

    [JsonPropertyName("detailsBackdropEnabled")]
    public bool? DetailsBackdropEnabled { get; set; }

    /// <summary>
    /// How phones size the details backdrop: fullScreen zooms it to fill the screen, fit shows the
    /// whole picture across the top fading into the page.
    /// </summary>
    [JsonPropertyName("detailsBackdropSize")]
    public string? DetailsBackdropSize { get; set; }

    [JsonPropertyName("detailsBackdropShuffle")]
    public bool? DetailsBackdropShuffle { get; set; }

    [JsonPropertyName("detailsBackdropIntervalMs")]
    public int? DetailsBackdropIntervalMs { get; set; }

    [JsonPropertyName("homeRowsImageTypeOverride")]
    public bool? HomeRowsImageTypeOverride { get; set; }

    [JsonPropertyName("homeRowsStyle")]
    public string? HomeRowsStyle { get; set; }

    [JsonPropertyName("modernCardsOnMyMediaRow")]
    public bool? ModernCardsOnMyMediaRow { get; set; }

    /// <summary>
    /// Each Home row's own type, details and image type, as a JSON string keyed by "all" and the
    /// row names. The clients still send homeRowsStyle and the other old fields for older clients.
    /// </summary>
    [JsonPropertyName("homeRowTypes")]
    public string? HomeRowTypes { get; set; }

    [JsonPropertyName("modernHomeRowsPadding")]
    public int? ModernHomeRowsPadding { get; set; }

    [JsonPropertyName("classicHomeRowsPadding")]
    public int? ClassicHomeRowsPadding { get; set; }

    [JsonPropertyName("fullScreenRows")]
    public bool? FullScreenRows { get; set; }

    [JsonPropertyName("homeRowsImageType")]
    public string? HomeRowsImageType { get; set; }

    [JsonPropertyName("homeImageTypeContinueWatching")]
    public string? HomeImageTypeContinueWatching { get; set; }

    // Row:type pairs like "genres:thumb,nextup:poster". It's a string because plugin
    // configuration is saved as XML, which can't hold a map.
    [JsonPropertyName("homeRowImageTypes")]
    public string? HomeRowImageTypes { get; set; }

    [JsonPropertyName("homeImageUseSeriesImage")]
    public bool? HomeImageUseSeriesImage { get; set; }

    [JsonPropertyName("posterSize")]
    public string? PosterSize { get; set; }

    [JsonPropertyName("detailsScreenBlur")]
    public string? DetailsScreenBlur { get; set; }

    [JsonPropertyName("browsingBlur")]
    public string? BrowsingBlur { get; set; }

    [JsonPropertyName("themeMusicEnabled")]
    public bool? ThemeMusicEnabled { get; set; }

    [JsonPropertyName("themeMusicOnHomeRows")]
    public bool? ThemeMusicOnHomeRows { get; set; }

    [JsonPropertyName("themeMusicVolume")]
    public int? ThemeMusicVolume { get; set; }

    [JsonPropertyName("themeMusicLoop")]
    public bool? ThemeMusicLoop { get; set; }

    [JsonPropertyName("blockedRatings")]
    public List<string>? BlockedRatings { get; set; }

    [JsonPropertyName("homeRowOrder")]
    public List<string>? HomeRowOrder { get; set; }

    [JsonPropertyName("homeSections")]
    public List<MoonfinHomeSectionConfig>? HomeSections { get; set; }

    [JsonPropertyName("displayFavoritesRows")]
    public bool? DisplayFavoritesRows { get; set; }

    [JsonPropertyName("displayCollectionsRows")]
    public bool? DisplayCollectionsRows { get; set; }

    [JsonPropertyName("displayGenresRows")]
    public bool? DisplayGenresRows { get; set; }

    [JsonPropertyName("displaySeerrRows")]
    public bool? DisplaySeerrRows { get; set; }

    [JsonPropertyName("displayPlaylistsRows")]
    public bool? DisplayPlaylistsRows { get; set; }

    [JsonPropertyName("displayAudioRows")]
    public bool? DisplayAudioRows { get; set; }

    [JsonPropertyName("displaySinceYouWatchedRows")]
    public bool? DisplaySinceYouWatchedRows { get; set; }

    [JsonPropertyName("sinceYouWatchedSource")]
    public string? SinceYouWatchedSource { get; set; }

    [JsonPropertyName("sinceYouWatchedSourceType")]
    public string? SinceYouWatchedSourceType { get; set; }

    [JsonPropertyName("sinceYouWatchedSourceItem")]
    public string? SinceYouWatchedSourceItem { get; set; }

    [JsonPropertyName("sinceYouWatchedNumRows")]
    public int? SinceYouWatchedNumRows { get; set; }

    [JsonPropertyName("sinceYouWatchedIncludeWatched")]
    public bool? SinceYouWatchedIncludeWatched { get; set; }

    [JsonPropertyName("displayRewatchRow")]
    public bool? DisplayRewatchRow { get; set; }

    [JsonPropertyName("rewatchSortBy")]
    public string? RewatchSortBy { get; set; }

    [JsonPropertyName("rewatchIncludeMovies")]
    public bool? RewatchIncludeMovies { get; set; }

    [JsonPropertyName("rewatchIncludeShows")]
    public bool? RewatchIncludeShows { get; set; }

    [JsonPropertyName("rewatchIncludeCollections")]
    public bool? RewatchIncludeCollections { get; set; }

    [JsonPropertyName("favoritesRowSortBy")]
    public string? FavoritesRowSortBy { get; set; }

    [JsonPropertyName("favoritesRowSortOrder")]
    public string? FavoritesRowSortOrder { get; set; }

    [JsonPropertyName("collectionsRowSortBy")]
    public string? CollectionsRowSortBy { get; set; }

    [JsonPropertyName("collectionsRowSortOrder")]
    public string? CollectionsRowSortOrder { get; set; }

    [JsonPropertyName("genresRowSortBy")]
    public string? GenresRowSortBy { get; set; }

    [JsonPropertyName("genresRowSortOrder")]
    public string? GenresRowSortOrder { get; set; }

    [JsonPropertyName("genresRowItemFilter")]
    public string? GenresRowItemFilter { get; set; }

    [JsonPropertyName("hiddenContinueWatchingItems")]
    public string? HiddenContinueWatchingItems { get; set; }

    [JsonPropertyName("hiddenNextUpSeries")]
    public string? HiddenNextUpSeries { get; set; }

    // Detail screen extras. Clients already sent these two, but there was nowhere to store
    // them, so every value was dropped on arrival.

    // Which item types the media bar shows. Kept apart from mediaBarSourceType, which says
    // where items are drawn from (libraries or collections). The two used to share a key,
    // so a client picking "library" as a source handed that word to clients reading it as
    // an item type, and picking "movies" as a type handed that back as a source.

    [JsonPropertyName("mediaBarContentType")]
    public string? MediaBarContentType { get; set; }

    [JsonPropertyName("detailShowTechnicalDetails")]
    public bool? DetailShowTechnicalDetails { get; set; }

    [JsonPropertyName("detailShowFullDate")]
    public bool? DetailShowFullDate { get; set; }

    [JsonPropertyName("detailTrailersExternal")]
    public bool? DetailTrailersExternal { get; set; }

    [JsonPropertyName("hideDetailsMediaDescription")]
    public bool? HideDetailsMediaDescription { get; set; }

    [JsonPropertyName("hideDetailsMediaDescriptionMovie")]
    public bool? HideDetailsMediaDescriptionMovie { get; set; }

    [JsonPropertyName("hideDetailsMediaDescriptionShow")]
    public bool? HideDetailsMediaDescriptionShow { get; set; }

    [JsonPropertyName("hideDetailsMediaDescriptionSeason")]
    public bool? HideDetailsMediaDescriptionSeason { get; set; }

    [JsonPropertyName("hideDetailsMediaDescriptionEpisode")]
    public bool? HideDetailsMediaDescriptionEpisode { get; set; }

    [JsonPropertyName("hideDetailsMediaDescriptionBoxSet")]
    public bool? HideDetailsMediaDescriptionBoxSet { get; set; }

    [JsonPropertyName("minimalistEpisodeDetails")]
    public bool? MinimalistEpisodeDetails { get; set; }

    [JsonPropertyName("detailUseSeriesThumbnails")]
    public bool? DetailUseSeriesThumbnails { get; set; }

    [JsonPropertyName("hideHomeMediaDescription")]
    public bool? HideHomeMediaDescription { get; set; }

    [JsonPropertyName("hideHomeWatchProgress")]
    public bool? HideHomeWatchProgress { get; set; }

    [JsonPropertyName("hideHomeUnwatchedCount")]
    public bool? HideHomeUnwatchedCount { get; set; }

    [JsonPropertyName("recommendationSystemSource")]
    public string? RecommendationSystemSource { get; set; }

    [JsonPropertyName("recommendationsApplyParentalRatingCap")]
    public bool? RecommendationsApplyParentalRatingCap { get; set; }

    // What Kids Mode's My Shows, My Movies and My Games offer. Admins pick them, and the apps only read them.
    [JsonPropertyName("kidsModeShowIds")]
    public List<string>? KidsModeShowIds { get; set; }

    [JsonPropertyName("kidsModeMovieIds")]
    public List<string>? KidsModeMovieIds { get; set; }

    [JsonPropertyName("kidsModeGameIds")]
    public List<string>? KidsModeGameIds { get; set; }

    // Who a child in Kids Mode can ask to leave it, each with what the child calls them.
    [JsonPropertyName("kidsModeGrownUps")]
    public List<Moonfin.Notifications.KidsGrownUp>? KidsModeGrownUps { get; set; }

    // Screensaver. The admin config page already reads and writes screensaverMode, so
    // without this property the admin's choice was discarded on every save.

    [JsonPropertyName("screensaverEnabled")]
    public bool? ScreensaverEnabled { get; set; }

    [JsonPropertyName("screensaverMode")]
    public string? ScreensaverMode { get; set; }

    [JsonPropertyName("screensaverTimeout")]
    public string? ScreensaverTimeout { get; set; }

    [JsonPropertyName("screensaverDimming")]
    public int? ScreensaverDimming { get; set; }

    [JsonPropertyName("screensaverDuringAudio")]
    public bool? ScreensaverDuringAudio { get; set; }

    [JsonPropertyName("sleepAfterIdle")]
    public int? SleepAfterIdle { get; set; }

    [JsonPropertyName("screensaverClockMode")]
    public string? ScreensaverClockMode { get; set; }

    [JsonPropertyName("screensaverMaxAgeRating")]
    public string? ScreensaverMaxAgeRating { get; set; }

    [JsonPropertyName("screensaverRequireRating")]
    public bool? ScreensaverRequireRating { get; set; }

    [JsonPropertyName("screensaverBackdrop")]
    public string? ScreensaverBackdrop { get; set; }

    [JsonPropertyName("screensaverComponent")]
    public string? ScreensaverComponent { get; set; }

    [JsonPropertyName("screensaverMovement")]
    public string? ScreensaverMovement { get; set; }

    [JsonPropertyName("screensaverPosition")]
    public string? ScreensaverPosition { get; set; }

    [JsonPropertyName("screensaverSize")]
    public string? ScreensaverSize { get; set; }

    [JsonPropertyName("screensaverContentType")]
    public string? ScreensaverContentType { get; set; }

    [JsonPropertyName("screensaverLibraryIds")]
    public List<string>? ScreensaverLibraryIds { get; set; }

    [JsonPropertyName("screensaverCollectionIds")]
    public List<string>? ScreensaverCollectionIds { get; set; }

    [JsonPropertyName("screensaverExcludedGenres")]
    public List<string>? ScreensaverExcludedGenres { get; set; }

    // Subtitles. Colours travel as #AARRGGBB strings so clients that store an int and
    // clients that store a CSS colour can both round-trip them without loss.

    [JsonPropertyName("subtitleMode")]
    public string? SubtitleMode { get; set; }

    [JsonPropertyName("defaultSubtitleLanguage")]
    public string? DefaultSubtitleLanguage { get; set; }

    [JsonPropertyName("fallbackSubtitleLanguage")]
    public string? FallbackSubtitleLanguage { get; set; }

    [JsonPropertyName("preferSdhSubtitles")]
    public bool? PreferSdhSubtitles { get; set; }

    [JsonPropertyName("preferTextSubtitles")]
    public bool? PreferTextSubtitles { get; set; }

    [JsonPropertyName("preferExternalSubtitles")]
    public bool? PreferExternalSubtitles { get; set; }

    [JsonPropertyName("quickSubtitleToggle")]
    public bool? QuickSubtitleToggle { get; set; }

    [JsonPropertyName("quickSubtitleToggleToast")]
    public bool? QuickSubtitleToggleToast { get; set; }

    [JsonPropertyName("subtitlesUseEmbeddedStyles")]
    public bool? SubtitlesUseEmbeddedStyles { get; set; }

    [JsonPropertyName("subtitlesUseEmbeddedFontSizes")]
    public bool? SubtitlesUseEmbeddedFontSizes { get; set; }

    [JsonPropertyName("pgsDirectPlay")]
    public bool? PgsDirectPlay { get; set; }

    [JsonPropertyName("assDirectPlay")]
    public bool? AssDirectPlay { get; set; }

    [JsonPropertyName("subtitlesTextColor")]
    public string? SubtitlesTextColor { get; set; }

    [JsonPropertyName("subtitleTextStrokeColor")]
    public string? SubtitleTextStrokeColor { get; set; }

    [JsonPropertyName("subtitlesBackgroundColor")]
    public string? SubtitlesBackgroundColor { get; set; }

    [JsonPropertyName("subtitlesTextSize")]
    public double? SubtitlesTextSize { get; set; }

    [JsonPropertyName("subtitlesOffsetPosition")]
    public double? SubtitlesOffsetPosition { get; set; }

    [JsonPropertyName("subtitlesTextWeight")]
    public int? SubtitlesTextWeight { get; set; }

    [JsonPropertyName("subtitlesStrokeWidth")]
    public int? SubtitlesStrokeWidth { get; set; }

    [JsonPropertyName("subtitlesShadow")]
    public bool? SubtitlesShadow { get; set; }

    [JsonPropertyName("subtitlesShadowIntensity")]
    public int? SubtitlesShadowIntensity { get; set; }

    [JsonPropertyName("subtitlesShadowOffset")]
    public int? SubtitlesShadowOffset { get; set; }

    [JsonPropertyName("subtitlesShadowBlur")]
    public int? SubtitlesShadowBlur { get; set; }

    [JsonPropertyName("subtitlesFont")]
    public string? SubtitlesFont { get; set; }

    [JsonPropertyName("subtitlesHdrSeparate")]
    public bool? SubtitlesHdrSeparate { get; set; }

    [JsonPropertyName("subtitlesHdrTextColor")]
    public string? SubtitlesHdrTextColor { get; set; }

    [JsonPropertyName("subtitlesHdrTextStrokeColor")]
    public string? SubtitlesHdrTextStrokeColor { get; set; }

    [JsonPropertyName("subtitlesHdrBackgroundColor")]
    public string? SubtitlesHdrBackgroundColor { get; set; }

    [JsonPropertyName("subtitlesHdrTextSize")]
    public double? SubtitlesHdrTextSize { get; set; }

    [JsonPropertyName("subtitlesHdrOffsetPosition")]
    public double? SubtitlesHdrOffsetPosition { get; set; }

    [JsonPropertyName("subtitlesHdrTextWeight")]
    public int? SubtitlesHdrTextWeight { get; set; }

    // Audio track selection. Output and passthrough settings are deliberately absent,
    // they describe the hardware attached to one device rather than a user preference.

    [JsonPropertyName("defaultAudioLanguage")]
    public string? DefaultAudioLanguage { get; set; }

    [JsonPropertyName("fallbackAudioLanguage")]
    public string? FallbackAudioLanguage { get; set; }

    [JsonPropertyName("preferDefaultAudioTrack")]
    public bool? PreferDefaultAudioTrack { get; set; }

    [JsonPropertyName("preferAudioDescription")]
    public bool? PreferAudioDescription { get; set; }

    [JsonPropertyName("audioNightMode")]
    public bool? AudioNightMode { get; set; }

    [JsonPropertyName("showDescriptionOnPause")]
    public bool? ShowDescriptionOnPause { get; set; }

    [JsonPropertyName("playerZoomMode")]
    public string? PlayerZoomMode { get; set; }

    [JsonPropertyName("resumeSubtractDuration")]
    public string? ResumeSubtractDuration { get; set; }

    [JsonPropertyName("unpauseRewindDuration")]
    public int? UnpauseRewindDuration { get; set; }

    [JsonPropertyName("skipBackLength")]
    public int? SkipBackLength { get; set; }

    [JsonPropertyName("skipForwardLength")]
    public int? SkipForwardLength { get; set; }

    [JsonPropertyName("controlsHideDelay")]
    public int? ControlsHideDelay { get; set; }

    [JsonPropertyName("hdrControlsDimming")]
    public int? HdrControlsDimming { get; set; }

    [JsonPropertyName("osdLockEnabled")]
    public bool? OsdLockEnabled { get; set; }

    [JsonPropertyName("showChapterMarkers")]
    public bool? ShowChapterMarkers { get; set; }

    [JsonPropertyName("detailButtonOrderTv")]
    public List<string>? DetailButtonOrderTv { get; set; }

    [JsonPropertyName("detailButtonOrderMobile")]
    public List<string>? DetailButtonOrderMobile { get; set; }

    [JsonPropertyName("detailButtonOrderDesktop")]
    public List<string>? DetailButtonOrderDesktop { get; set; }

    [JsonPropertyName("osdButtonOrderTv")]
    public List<string>? OsdButtonOrderTv { get; set; }

    [JsonPropertyName("osdButtonOrderMobile")]
    public List<string>? OsdButtonOrderMobile { get; set; }

    [JsonPropertyName("osdButtonOrderDesktop")]
    public List<string>? OsdButtonOrderDesktop { get; set; }

    [JsonPropertyName("hiddenDetailButtonsTv")]
    public List<string>? HiddenDetailButtonsTv { get; set; }

    [JsonPropertyName("hiddenDetailButtonsMobile")]
    public List<string>? HiddenDetailButtonsMobile { get; set; }

    [JsonPropertyName("hiddenDetailButtonsDesktop")]
    public List<string>? HiddenDetailButtonsDesktop { get; set; }

    [JsonPropertyName("hiddenOsdButtonsTv")]
    public List<string>? HiddenOsdButtonsTv { get; set; }

    [JsonPropertyName("hiddenOsdButtonsMobile")]
    public List<string>? HiddenOsdButtonsMobile { get; set; }

    [JsonPropertyName("hiddenOsdButtonsDesktop")]
    public List<string>? HiddenOsdButtonsDesktop { get; set; }

    [JsonPropertyName("detailMetadataOrderTv")]
    public List<string>? DetailMetadataOrderTv { get; set; }

    [JsonPropertyName("detailMetadataOrderMobile")]
    public List<string>? DetailMetadataOrderMobile { get; set; }

    [JsonPropertyName("detailMetadataOrderDesktop")]
    public List<string>? DetailMetadataOrderDesktop { get; set; }

    [JsonPropertyName("hiddenDetailMetadataTv")]
    public List<string>? HiddenDetailMetadataTv { get; set; }

    [JsonPropertyName("hiddenDetailMetadataMobile")]
    public List<string>? HiddenDetailMetadataMobile { get; set; }

    [JsonPropertyName("hiddenDetailMetadataDesktop")]
    public List<string>? HiddenDetailMetadataDesktop { get; set; }

    [JsonPropertyName("hiddenDetailSectionsTv")]
    public List<string>? HiddenDetailSectionsTv { get; set; }

    [JsonPropertyName("hiddenDetailSectionsMobile")]
    public List<string>? HiddenDetailSectionsMobile { get; set; }

    [JsonPropertyName("hiddenDetailSectionsDesktop")]
    public List<string>? HiddenDetailSectionsDesktop { get; set; }

    [JsonPropertyName("videoStartDelay")]
    public int? VideoStartDelay { get; set; }

    [JsonPropertyName("liveTvDirectPlayEnabled")]
    public bool? LiveTvDirectPlayEnabled { get; set; }

    [JsonPropertyName("maxBitrate")]
    public string? MaxBitrate { get; set; }

    [JsonPropertyName("maxVideoResolution")]
    public string? MaxVideoResolution { get; set; }

    [JsonPropertyName("cinemaModeEnabled")]
    public bool? CinemaModeEnabled { get; set; }

    [JsonPropertyName("cinemaModeSkipEnabled")]
    public bool? CinemaModeSkipEnabled { get; set; }

    [JsonPropertyName("mediaSegmentActions")]
    public string? MediaSegmentActions { get; set; }

    [JsonPropertyName("mediaSegmentCountdown")]
    public string? MediaSegmentCountdown { get; set; }

    [JsonPropertyName("autoplayNextEpisode")]
    public bool? AutoplayNextEpisode { get; set; }

    [JsonPropertyName("nextUpBehavior")]
    public string? NextUpBehavior { get; set; }

    [JsonPropertyName("nextUpTimeout")]
    public int? NextUpTimeout { get; set; }

    [JsonPropertyName("replaceSkipOutroWithNextUp")]
    public bool? ReplaceSkipOutroWithNextUp { get; set; }

    [JsonPropertyName("stillWatchingBehavior")]
    public string? StillWatchingBehavior { get; set; }

    [JsonPropertyName("mediaQueuingEnabled")]
    public bool? MediaQueuingEnabled { get; set; }

    [JsonPropertyName("resumeLastQueueOnPlay")]
    public bool? ResumeLastQueueOnPlay { get; set; }

    // SyncPlay. Correction tuning is a user preference, the transport settings aren't.

    [JsonPropertyName("syncPlayEnabled")]
    public bool? SyncPlayEnabled { get; set; }

    [JsonPropertyName("syncPlayAutoOpen")]
    public bool? SyncPlayAutoOpen { get; set; }

    [JsonPropertyName("syncPlayAdvancedCorrectionEnabled")]
    public bool? SyncPlayAdvancedCorrectionEnabled { get; set; }

    [JsonPropertyName("syncPlayEnableSyncCorrection")]
    public bool? SyncPlayEnableSyncCorrection { get; set; }

    [JsonPropertyName("syncPlayUseSpeedToSync")]
    public bool? SyncPlayUseSpeedToSync { get; set; }

    [JsonPropertyName("syncPlayUseSkipToSync")]
    public bool? SyncPlayUseSkipToSync { get; set; }

    [JsonPropertyName("syncPlayMinDelaySpeedToSync")]
    public double? SyncPlayMinDelaySpeedToSync { get; set; }

    [JsonPropertyName("syncPlayMaxDelaySpeedToSync")]
    public double? SyncPlayMaxDelaySpeedToSync { get; set; }

    [JsonPropertyName("syncPlaySpeedToSyncDuration")]
    public double? SyncPlaySpeedToSyncDuration { get; set; }

    [JsonPropertyName("syncPlayMinDelaySkipToSync")]
    public double? SyncPlayMinDelaySkipToSync { get; set; }

    [JsonPropertyName("syncPlayExtraTimeOffset")]
    public double? SyncPlayExtraTimeOffset { get; set; }

    // Watch Parties. syncPlayEnabled above is their master toggle.

    /// <summary>What a Jellyfin user starts: "moonbase" or "syncplay".</summary>
    [JsonPropertyName("watchPartyService")]
    public string? WatchPartyService { get; set; }

    [JsonPropertyName("watchPartyChatOverlay")]
    public bool? WatchPartyChatOverlay { get; set; }

    [JsonPropertyName("watchPartyAlerts")]
    public bool? WatchPartyAlerts { get; set; }

    // Downloads. Paths and concurrency stay device local, the behaviour toggles sync.

    [JsonPropertyName("defaultDownloadQuality")]
    public string? DefaultDownloadQuality { get; set; }

    [JsonPropertyName("downloadWifiOnly")]
    public bool? DownloadWifiOnly { get; set; }

    [JsonPropertyName("reportDownloadsAsActivity")]
    public bool? ReportDownloadsAsActivity { get; set; }

    [JsonPropertyName("downloadStorageLimitMb")]
    public int? DownloadStorageLimitMb { get; set; }

    [JsonPropertyName("imdbTop250MoviesEnabled")]
    public bool? ImdbTop250MoviesEnabled { get; set; }

    [JsonPropertyName("imdbTop250TvShowsEnabled")]
    public bool? ImdbTop250TvShowsEnabled { get; set; }

    [JsonPropertyName("imdbMostPopularMoviesEnabled")]
    public bool? ImdbMostPopularMoviesEnabled { get; set; }

    [JsonPropertyName("imdbMostPopularTvShowsEnabled")]
    public bool? ImdbMostPopularTvShowsEnabled { get; set; }

    [JsonPropertyName("imdbLowestRatedMoviesEnabled")]
    public bool? ImdbLowestRatedMoviesEnabled { get; set; }

    [JsonPropertyName("tmdbPopularMoviesEnabled")]
    public bool? TmdbPopularMoviesEnabled { get; set; }

    [JsonPropertyName("tmdbTopRatedMoviesEnabled")]
    public bool? TmdbTopRatedMoviesEnabled { get; set; }

    [JsonPropertyName("tmdbNowPlayingMoviesEnabled")]
    public bool? TmdbNowPlayingMoviesEnabled { get; set; }

    [JsonPropertyName("tmdbUpcomingMoviesEnabled")]
    public bool? TmdbUpcomingMoviesEnabled { get; set; }

    [JsonPropertyName("tmdbPopularTvEnabled")]
    public bool? TmdbPopularTvEnabled { get; set; }

    [JsonPropertyName("tmdbTopRatedTvEnabled")]
    public bool? TmdbTopRatedTvEnabled { get; set; }

    [JsonPropertyName("tmdbAiringTodayTvEnabled")]
    public bool? TmdbAiringTodayTvEnabled { get; set; }

    [JsonPropertyName("tmdbOnTheAirTvEnabled")]
    public bool? TmdbOnTheAirTvEnabled { get; set; }

    [JsonPropertyName("tmdbTrendingMovieDailyEnabled")]
    public bool? TmdbTrendingMovieDailyEnabled { get; set; }

    [JsonPropertyName("tmdbTrendingMovieWeeklyEnabled")]
    public bool? TmdbTrendingMovieWeeklyEnabled { get; set; }

    [JsonPropertyName("tmdbTrendingTvDailyEnabled")]
    public bool? TmdbTrendingTvDailyEnabled { get; set; }

    [JsonPropertyName("tmdbTrendingTvWeeklyEnabled")]
    public bool? TmdbTrendingTvWeeklyEnabled { get; set; }

    [JsonPropertyName("tmdbTrendingAllWeeklyEnabled")]
    public bool? TmdbTrendingAllWeeklyEnabled { get; set; }

    [JsonPropertyName("mdblistWatchingNowEnabled")]
    public bool? MdblistWatchingNowEnabled { get; set; }

    [JsonPropertyName("mergeRadarrSonarrCalendars")]
    public bool? MergeRadarrSonarrCalendars { get; set; }

    [JsonPropertyName("enableRadarrCalendar")]
    public bool? EnableRadarrCalendar { get; set; }

    [JsonPropertyName("radarrCalendarShowCinema")]
    public bool? RadarrCalendarShowCinema { get; set; }

    [JsonPropertyName("radarrCalendarShowDigital")]
    public bool? RadarrCalendarShowDigital { get; set; }

    [JsonPropertyName("radarrCalendarShowPhysical")]
    public bool? RadarrCalendarShowPhysical { get; set; }

    [JsonPropertyName("radarrCalendarShowDate")]
    public bool? RadarrCalendarShowDate { get; set; }

    [JsonPropertyName("radarrCalendarHideDownloaded")]
    public bool? RadarrCalendarHideDownloaded { get; set; }

    [JsonPropertyName("enableSonarrCalendar")]
    public bool? EnableSonarrCalendar { get; set; }

    [JsonPropertyName("sonarrCalendarShowEpisodeInfo")]
    public bool? SonarrCalendarShowEpisodeInfo { get; set; }

    [JsonPropertyName("sonarrCalendarShowDate")]
    public bool? SonarrCalendarShowDate { get; set; }

    [JsonPropertyName("sonarrCalendarHideDownloaded")]
    public bool? SonarrCalendarHideDownloaded { get; set; }

    [JsonPropertyName("showCalendarButton")]
    public bool? ShowCalendarButton { get; set; }

    [JsonPropertyName("calendarStyle")]
    public string? CalendarStyle { get; set; }

    [JsonPropertyName("calendarWeekStart")]
    public string? CalendarWeekStart { get; set; }

    [JsonPropertyName("calendarScope")]
    public string? CalendarScope { get; set; }

    [JsonPropertyName("calendarShowEpisodes")]
    public bool? CalendarShowEpisodes { get; set; }

    [JsonPropertyName("calendarShowMovies")]
    public bool? CalendarShowMovies { get; set; }

    [JsonPropertyName("calendarLibraryIds")]
    public List<string>? CalendarLibraryIds { get; set; }

    [JsonPropertyName("calendarIncludeUnmonitored")]
    public bool? CalendarIncludeUnmonitored { get; set; }

    [JsonPropertyName("calendarShowSpecials")]
    public bool? CalendarShowSpecials { get; set; }

    [JsonPropertyName("calendarShowBadges")]
    public bool? CalendarShowBadges { get; set; }

    [JsonPropertyName("calendarColorBy")]
    public string? CalendarColorBy { get; set; }

    [JsonPropertyName("calendarImageType")]
    public string? CalendarImageType { get; set; }

    [JsonPropertyName("calendarSpoilerSafe")]
    public bool? CalendarSpoilerSafe { get; set; }

    [JsonPropertyName("calendarSelectAction")]
    public string? CalendarSelectAction { get; set; }

    [JsonPropertyName("calendarRequestButton")]
    public bool? CalendarRequestButton { get; set; }

    [JsonPropertyName("calendarReminders")]
    public bool? CalendarReminders { get; set; }

    [JsonPropertyName("calendarRowSeeAll")]
    public bool? CalendarRowSeeAll { get; set; }

    [JsonPropertyName("showNextAirDate")]
    public bool? ShowNextAirDate { get; set; }

    [JsonPropertyName("libraryPosterSize")]
    public string? LibraryPosterSize { get; set; }

    [JsonPropertyName("playlistPosterSize")]
    public string? PlaylistPosterSize { get; set; }

    [JsonPropertyName("audioSortOption")]
    public string? AudioSortOption { get; set; }

    [JsonPropertyName("favoritesViewStyle")]
    public string? FavoritesViewStyle { get; set; }

    [JsonPropertyName("defaultFavoritesFilter")]
    public string? DefaultFavoritesFilter { get; set; }

    [JsonPropertyName("displayAudioAlbumArtists")]
    public bool? DisplayAudioAlbumArtists { get; set; }

    [JsonPropertyName("displayAudioAlbums")]
    public bool? DisplayAudioAlbums { get; set; }

    [JsonPropertyName("displayAudioArtists")]
    public bool? DisplayAudioArtists { get; set; }

    [JsonPropertyName("displayAudioFavorites")]
    public bool? DisplayAudioFavorites { get; set; }

    [JsonPropertyName("displayAudioLastPlayed")]
    public bool? DisplayAudioLastPlayed { get; set; }

    [JsonPropertyName("displayAudioLatest")]
    public bool? DisplayAudioLatest { get; set; }

    [JsonPropertyName("displayAudioPlaylists")]
    public bool? DisplayAudioPlaylists { get; set; }

    [JsonPropertyName("personPageGroupItems")]
    public bool? PersonPageGroupItems { get; set; }

    [JsonPropertyName("personPageSortOption")]
    public string? PersonPageSortOption { get; set; }

    [JsonPropertyName("liveTvChannelSortBy")]
    public string? LiveTvChannelSortBy { get; set; }

    [JsonPropertyName("allGenresImageType")]
    public string? AllGenresImageType { get; set; }

    [JsonPropertyName("groupItemsIntoCollections")]
    public bool? GroupItemsIntoCollections { get; set; }

    [JsonPropertyName("showMediaDetailsOnLibraryPage")]
    public bool? ShowMediaDetailsOnLibraryPage { get; set; }

    [JsonPropertyName("libraryCardTitles")]
    public bool? LibraryCardTitles { get; set; }

    [JsonPropertyName("hideBackdropsInLibraries")]
    public bool? HideBackdropsInLibraries { get; set; }

    [JsonPropertyName("hideLibraryWatchProgress")]
    public bool? HideLibraryWatchProgress { get; set; }

    [JsonPropertyName("hideLibraryUnwatchedCount")]
    public bool? HideLibraryUnwatchedCount { get; set; }

    [JsonPropertyName("playlistsRowSortBy")]
    public string? PlaylistsRowSortBy { get; set; }

    [JsonPropertyName("playlistsRowSortOrder")]
    public string? PlaylistsRowSortOrder { get; set; }

    [JsonPropertyName("audioRowsSortBy")]
    public string? AudioRowsSortBy { get; set; }

    [JsonPropertyName("audioRowsSortOrder")]
    public string? AudioRowsSortOrder { get; set; }

    [JsonPropertyName("imdbRowsSortBy")]
    public string? ImdbRowsSortBy { get; set; }

    [JsonPropertyName("imdbRowsSortOrder")]
    public string? ImdbRowsSortOrder { get; set; }

    [JsonPropertyName("tmdbRowsSortBy")]
    public string? TmdbRowsSortBy { get; set; }

    [JsonPropertyName("tmdbRowsSortOrder")]
    public string? TmdbRowsSortOrder { get; set; }

    [JsonPropertyName("seerrRowsSortBy")]
    public string? SeerrRowsSortBy { get; set; }

    [JsonPropertyName("seerrRowsSortOrder")]
    public string? SeerrRowsSortOrder { get; set; }

    [JsonPropertyName("displayStudiosRows")]
    public bool? DisplayStudiosRows { get; set; }

    [JsonPropertyName("studiosRowSortBy")]
    public string? StudiosRowSortBy { get; set; }

    [JsonPropertyName("studiosRowSortOrder")]
    public string? StudiosRowSortOrder { get; set; }

    [JsonPropertyName("studiosRowSelectedIds")]
    public string? StudiosRowSelectedIds { get; set; }

    [JsonPropertyName("cinemaModeEpisodesEnabled")]
    public bool? CinemaModeEpisodesEnabled { get; set; }

    [JsonPropertyName("playerSwipeGestures")]
    public bool? PlayerSwipeGestures { get; set; }

    [JsonPropertyName("desktopScrollSensitivity")]
    public int? DesktopScrollSensitivity { get; set; }

    [JsonPropertyName("mediaSegmentAutoHide")]
    public string? MediaSegmentAutoHide { get; set; }

    [JsonPropertyName("mediaTypeBadgeBehavior")]
    public string? MediaTypeBadgeBehavior { get; set; }

    [JsonPropertyName("personalRatingStyle")]
    public string? PersonalRatingStyle { get; set; }

    [JsonPropertyName("personalRatingIntervals")]
    public int? PersonalRatingIntervals { get; set; }

    [JsonPropertyName("epgMobileView")]
    public string? EpgMobileView { get; set; }

    [JsonPropertyName("sinceYouWatched1Enabled")]
    public bool? SinceYouWatched1Enabled { get; set; }

    [JsonPropertyName("sinceYouWatched2Enabled")]
    public bool? SinceYouWatched2Enabled { get; set; }

    [JsonPropertyName("sinceYouWatched3Enabled")]
    public bool? SinceYouWatched3Enabled { get; set; }

    [JsonPropertyName("sinceYouWatched4Enabled")]
    public bool? SinceYouWatched4Enabled { get; set; }

    [JsonPropertyName("sinceYouWatched5Enabled")]
    public bool? SinceYouWatched5Enabled { get; set; }

    // Account level appearance and behaviour. clockBehavior replaces the v1 showClock
    // bool, so it takes a new name rather than reviving the legacy one.

    [JsonPropertyName("languageOverride")]
    public string? LanguageOverride { get; set; }

    [JsonPropertyName("userSortBy")]
    public string? UserSortBy { get; set; }

    [JsonPropertyName("interfaceStyle")]
    public string? InterfaceStyle { get; set; }

    [JsonPropertyName("glassQuality")]
    public string? GlassQuality { get; set; }

    [JsonPropertyName("desktopUiScale")]
    public string? DesktopUiScale { get; set; }

    [JsonPropertyName("preferSystemImeKeyboard")]
    public bool? PreferSystemImeKeyboard { get; set; }

    [JsonPropertyName("keyboardStyle")]
    public string? KeyboardStyle { get; set; }

    [JsonPropertyName("clockBehavior")]
    public string? ClockBehavior { get; set; }

    [JsonPropertyName("use24HourClock")]
    public bool? Use24HourClock { get; set; }

    [JsonPropertyName("dateFormat")]
    public string? DateFormat { get; set; }

    [JsonPropertyName("homeRowInfoOverlay")]
    public bool? HomeRowInfoOverlay { get; set; }

    [JsonPropertyName("showSeerrButton")]
    public bool? ShowSeerrButton { get; set; }

    [JsonPropertyName("crashReportsEnabled")]
    public bool? CrashReportsEnabled { get; set; }

    [JsonPropertyName("showDownloadsButton")]
    public bool? ShowDownloadsButton { get; set; }

    [JsonPropertyName("showLiveTvButton")]
    public bool? ShowLiveTvButton { get; set; }

    [JsonPropertyName("showServerMessagesButton")]
    public bool? ShowServerMessagesButton { get; set; }

    /// <summary>
    /// Friends button for the Achievement Badges plugin. Clients only show it
    /// when that plugin has friends turned on.
    /// </summary>
    [JsonPropertyName("showFriendsButton")]
    public bool? ShowFriendsButton { get; set; }

    [JsonPropertyName("diagnosticLoggingEnabled")]
    public bool? DiagnosticLoggingEnabled { get; set; }

    [JsonPropertyName("updateNotificationsEnabled")]
    public bool? UpdateNotificationsEnabled { get; set; }

    [JsonPropertyName("musicPlaybackTimeDisplay")]
    public string? MusicPlaybackTimeDisplay { get; set; }

    [JsonPropertyName("playbackTimeAboveLeft")]
    public string? PlaybackTimeAboveLeft { get; set; }

    [JsonPropertyName("playbackTimeAboveCenter")]
    public string? PlaybackTimeAboveCenter { get; set; }

    [JsonPropertyName("playbackTimeAboveRight")]
    public string? PlaybackTimeAboveRight { get; set; }

    [JsonPropertyName("playbackTimeBelowLeft")]
    public string? PlaybackTimeBelowLeft { get; set; }

    [JsonPropertyName("playbackTimeBelowCenter")]
    public string? PlaybackTimeBelowCenter { get; set; }

    [JsonPropertyName("playbackTimeBelowRight")]
    public string? PlaybackTimeBelowRight { get; set; }

    [JsonPropertyName("collectionsRowShowEpisodes")]
    public bool? CollectionsRowShowEpisodes { get; set; }

    [JsonPropertyName("hideWatchedInRecentRows")]
    public bool? HideWatchedInRecentRows { get; set; }

    [JsonPropertyName("mergeRecentRowsByType")]
    public bool? MergeRecentRowsByType { get; set; }

    [JsonPropertyName("playlistsRowShowEpisodes")]
    public bool? PlaylistsRowShowEpisodes { get; set; }

    [JsonPropertyName("recentlyReleasedSeriesType")]
    public string? RecentlyReleasedSeriesType { get; set; }

    [JsonPropertyName("loadingAnimationImage")]
    public string? LoadingAnimationImage { get; set; }

    [JsonPropertyName("loadingAnimationSize")]
    public string? LoadingAnimationSize { get; set; }

    [JsonPropertyName("loadingAnimationPosition")]
    public string? LoadingAnimationPosition { get; set; }

    [JsonPropertyName("loadingAnimationSpeed")]
    public string? LoadingAnimationSpeed { get; set; }

    [JsonPropertyName("showLoadingAnimationText")]
    public bool? ShowLoadingAnimationText { get; set; }

    [JsonPropertyName("autoDownloadEnabled")]
    public bool? AutoDownloadEnabled { get; set; }

    [JsonPropertyName("autoDownloadBackgroundRefresh")]
    public bool? AutoDownloadBackgroundRefresh { get; set; }

    [JsonPropertyName("autoDownloadKeepUnwatched")]
    public int? AutoDownloadKeepUnwatched { get; set; }

    [JsonPropertyName("autoDownloadDeleteAfterHours")]
    public int? AutoDownloadDeleteAfterHours { get; set; }

    [JsonPropertyName("detailButtonsMaxVisible")]
    public int? DetailButtonsMaxVisible { get; set; }

    [JsonPropertyName("playlistsGroupByType")]
    public bool? PlaylistsGroupByType { get; set; }
}


/// <summary>
/// A Moonfin home section entry. Built-in sections only need Type/Enabled/Order.
/// Dynamic plugin sections keep their source metadata so newer clients can sync
/// the full home layout while older clients continue using HomeRowOrder.
/// </summary>
public class MoonfinHomeSectionConfig
{
    [JsonPropertyName("kind")]
    public string? Kind { get; set; }

    [JsonPropertyName("type")]
    public string? Type { get; set; }

    [JsonPropertyName("enabled")]
    public bool? Enabled { get; set; }

    [JsonPropertyName("order")]
    public int? Order { get; set; }

    [JsonPropertyName("serverId")]
    public string? ServerId { get; set; }

    [JsonPropertyName("pluginSource")]
    public string? PluginSource { get; set; }

    [JsonPropertyName("pluginSection")]
    public string? PluginSection { get; set; }

    [JsonPropertyName("pluginAdditionalData")]
    public string? PluginAdditionalData { get; set; }

    [JsonPropertyName("pluginDisplayText")]
    public string? PluginDisplayText { get; set; }
}
