// Package pluginconfig holds the Jellyfin plugin's PluginConfiguration
// defaults, shared by the plugin and the form generator.
package pluginconfig

// Defaults is PluginConfiguration as a fresh install has it, with null fields
// left out as Jellyfin does.
func Defaults() map[string]any {
	return map[string]any{
		"EnableSettingsSync": true, "SeerrEnabled": false, "JellyseerrEnabled": false,
		"MdblistOfficialListsEnabled": true, "MdblistOfficialListsMaxItems": 250,
		"RecommendationsProviderEnabled": true, "StudioLogosEnabled": true, "StudioLogosMaxAgeDays": 30,
		"AnimeMarkersEnabled": false, "AnimeMarkerLibraryIds": []any{}, "AnimeMarkerRecapLookup": true,
		"AnimeMarkerMaxAgeDays": 30, "AnimeMarkerVerboseLogging": false, "AnimeAudioMarkersEnabled": false,
		"AnimeAudioMarkersMovies": false, "AnimeAudioSeparateDualAudio": false, "AnimeAudioTrustSelectedLibraries": false,
		"AnimeMarkerPlacement": "below", "AnimeMarkerShowFiller": true, "AnimeMarkerShowMixed": true,
		"AnimeMarkerShowRecap": true, "AnimeMarkerShowMangaCanon": false, "AnimeMarkerShowAnimeCanon": false,
		"WebEnableWebRtcScan": true, "EnableClientLogUpload": true, "PushRelayUrl": "https://push.moonfin.io/send",
		"GamesEnabled": false, "GameLibraryIds": []any{}, "GamesIsolateWebApp": false, "GamesMetadataEnabled": true,
		"GamesMetadataDbUrlBase": "https://cdn.jsdelivr.net/gh/libretro/libretro-database@master/rdb/",
		"GamesLaunchBoxEnabled":  true, "GamesLaunchBoxUrl": "https://gamesdb.launchbox-app.com/Metadata.zip",
		"SmartSearchEnabled": false, "SmartSearchModel": "english", "PushRelayEnabled": true,
		"CalendarDaysBack": 14, "CalendarDaysAhead": 90, "CalendarAdminsOnly": false, "CalendarCacheMinutes": 5,
		"ReclaimerrEnabled": false, "ReclaimerrCacheMinutes": 5, "ReclaimerrIncludeCandidates": true, "ReclaimerrAdminsOnly": false,
		"WatchPartiesEnabled": true, "WatchPartyChat": true, "WatchPartyReactions": true, "WatchPartyAlerts": true,
		"WatchPartyEveryoneControl": true, "WatchPartyMaxMembers": 20,
	}
}
