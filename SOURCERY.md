# Review notes for Sourcery

Most contributors are volunteers. Be direct and friendly, explain why a change matters, and point to the existing code to follow. Use plain American English.

## C# (`**/*.cs`)

Moonbase ships for four servers. Jellyfin/backend is the Jellyfin port (net8.0 against Jellyfin 10.10.0, targetAbi 10.10.0.0). Emby/Emby.Plugins.Moonfin is the Emby port (netstandard2.1 against Emby 4.9.1). Go/ builds Moonbase for Silo and Plex. Code under shared/ compiles into both the Jellyfin and Emby ports.

- A change to shared behavior, models or endpoints usually belongs in the Jellyfin port, the Emby port and Go/. Point out when only some of them changed and the pull request doesn't say why.
- Jellyfin code has to build and run against 10.10. Flag APIs that only exist in 10.11 or later unless they're guarded.
- The Emby port targets netstandard2.1, so newer .NET APIs aren't available there.
- MoonfinSettingsProfile is also the type of PluginConfiguration.DefaultUserSettings, which both servers save with XmlSerializer, so it can't hold a Dictionary or any other IDictionary. Keyed settings travel as a "key:value,..." string.
- Synced settings are nullable properties on MoonfinSettingsProfile in both ports. null means "not set", and ResolveProfile walks device, then global, then admin defaults, so don't give them non-null defaults.

## Admin pages (`Jellyfin/backend/Pages/` and `Emby/Emby.Plugins.Moonfin/Pages/`)

Admin default fields under DefaultUserSettings use a three state select (Not set, Yes, No) through setNullableBoolSelect and getNullableBoolSelect, never a checkbox, which turns null into false. Every field also has to be written in the save function (submit() on Jellyfin, saveConfig() on Emby), because updatePluginConfiguration replaces the whole object and drops anything missing. Jellyfin has one configPage.html with inline script. Emby splits it into configPage.html and moonfin.js, whose helpers take a view argument. Go/web/configPage.html is an unedited copy of the Jellyfin page that gets refreshed by hand, so changes go in the Jellyfin page, not the Go copy.

## Web loader (`Jellyfin/backend/Web/loader.js` and `Emby/Emby.Plugins.Moonfin/Web/loader.js`)

The Jellyfin port injects this file into the stock web client through inject.html, where it runs next to other plugins. Don't place Moonfin header UI as the toolbar child right before the user avatar box, because other plugins use that slot as their host. The Emby port serves an identical copy at /Moonfin/Web/loader.js without injecting it, so a change to one copy belongs in the other.

## EmulatorJS (`shared/EmulatorJS/**`)

Do game state and gameManager work on the EmulatorJS `start` event, not `ready`, since gameManager doesn't exist yet on ready. Treat startGameError as the failure signal, because `exit` doesn't fire for most failures. `emu.controls[player]` is an object keyed by button number, not an array, so array methods on it throw.
