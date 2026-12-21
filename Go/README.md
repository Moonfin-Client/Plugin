# Moonbase for Silo and Plex

Moonbase is the server side of the Moonfin apps. On Jellyfin and Emby it's a plugin. On Silo it's a Silo plugin, and on Plex, which has no plugin system, it's a small service that runs next to Plex Media Server.

## Moonbase for Silo

### What it does

- Keeps each Silo profile's Moonfin settings in sync across devices, with admin defaults for all devices or for desktop, mobile and TV.
- Adds MDBList ratings, and TMDB reviews, person links and details for titles. Details are in English.
- Shows server messages from the admin.
- Offers up to 5 custom themes the admin uploads.
- Keeps each user's own order for a collection.
- Serves the profile picture pack the apps offer, 185 people and animals.
- Takes the apps' diagnostic and crash reports into Moonbase's log, while **Enable client log upload** on the Help tab is on. The Help tab lists the newest five.
- Serves Moonfin Web, which signs in to Silo. Plugin Apps > **Moonfin** links to it.
- Keeps a Watch Party's subtitle choice and each member's avatar, which Silo's rooms don't.
- Serves the apps' Watching on MDBList row and the After Hours scoreboards.

### Requirements

- A Silo server from 2026-10-28 (#3021) or newer. Older builds work, with the limits listed under Older Silo builds below.
- Linux on amd64 or arm64.

### Install

1. In Silo's admin pages, open Plugins, go to the **Catalog** tab and add a repository with this address:
   `https://github.com/Moonfin-Client/Plugin/releases/download/moonbase-silo-catalog/index.json`
2. Install **Moonbase** from the catalog. Silo updates it when a new version comes out.
3. Set it up on the **Moonbase** page, see below.

To install it by hand instead, download `Moonbase.Silo-<version>-linux-amd64` (or `-linux-arm64`) from the release, check it against `SHA256SUMS`, and upload it on the same tab. Uploading a newer file replaces the old one and keeps your data.

Moonfin finds Moonbase on its own once it's installed. Connect Moonfin to Silo's native address, usually port 8090, not the Jellyfin-compatible one.

### Settings

Open the **Moonbase** page from the menu at the top right of Silo's plugin page (Integrations > Plugins > Moonbase), or from Plugin Apps in the admin menu. Use your admin account's primary profile, since Silo only treats that one as an admin here. Users change their own settings in the Moonfin app, which syncs them.

It's the same page as Moonbase on Jellyfin, with Silo's name in place of Jellyfin's:

- Sections for things Silo does itself, like Seerr and Live TV, are hidden. So are the web app's connection settings, since Moonfin Web on Silo always signs in to Silo. Their settings are kept.
- Sections Silo can't support yet say so at the top, and do nothing on Silo for now.
- Seerr is called Requests, because Moonfin uses Silo's own requests.
- The Home rows builder has a Silo tab with Silo's own rows, like Recommended for you, Trending on this server and Seasonal picks.

**Defaults.** A setting a user hasn't set comes from your default. The apps save every setting at their first sync, so changing a default later doesn't change it for users who already synced. The **Global**, **TV**, **Desktop** and **Mobile** buttons on the User defaults tab pick which defaults you're editing, and a device's defaults apply over the Global ones. **Apply Defaults To Users** on the Actions tab copies your defaults into users' settings, for everyone or the accounts and profiles you pick, and for every set default or only the settings you pick. **Full reset** starts them over from your defaults instead. **Copy A User's Settings** copies one profile's settings onto others, or onto the defaults for everyone. To change one person's settings, pick them in the **Editing** bar on the User defaults tab. **Apply Defaults** then leaves what you changed for them alone.

**Staying signed in.** The page stays signed in for as long as your Silo login lasts. If your login runs out anyway, Save says so and keeps your changes. Open Moonbase again in the same browser tab within an hour and they come back, ready to save. If Save fails for any other reason, leave the page open and try again.

**Themes.** Upload a theme as a UTF-8 JSON file up to 256 KiB in the Themes section. The file is stored exactly as you upload it, so the download, size and SHA-256 shown to admins match your file, whitespace included. Older versions of Moonbase stripped the formatting first, so a theme uploaded back then reports the size and checksum of that stripped copy until you upload the original again. Apps pick up a new or changed theme the next time they sign in.

**API keys.** The MDBList and TMDB keys reach every signed-in user, the same as on Jellyfin, since Moonfin calls TMDB directly for some rows. Don't use keys you wouldn't hand to your users.

**Removing a user.** Silo doesn't tell Moonbase when an account or profile is deleted. Pick it under **Remove A User's Data** on the Actions tab and use **Remove Selected User's Data** to remove what Moonbase kept for it.

### Known limits

These come from what Silo lets plugins do.

- **No live updates.** A settings change on one device reaches the others at their next sign-in or sync.
- **No library items.** Silo doesn't let plugins read the items in a library, so similar items, the seasonal row, the media bar, IMDb charts, anime markers, games, smart search, poster labels and the official MDBList lists aren't available, and the Moonbase page's library pickers stay empty. Moonfin apps show Silo's own Seasonal picks in place of the seasonal row.
- **No plugin icon.** Moonbase shows as "MO" in Silo's plugin pages.
- **A few thousand profiles.** Silo gives each plugin little storage, which holds settings for a few thousand profiles. Each profile's collection orders have a cap of about 2,800 items in total.

### Older Silo builds

Before #3021, Silo didn't tell plugins which profile was calling or check a profile's PIN on plugin routes, and treated every profile of an admin account as an admin. On those builds settings are kept per profile name, and anyone signed in to an account can read and change its PIN-locked profiles' Moonfin settings. After upgrading Silo, each profile starts fresh and Moonfin fills it from the device at the next sign-in.

### Data and backups

Moonbase keeps its data in Silo's database, encrypted. A database backup includes it, and restoring it needs the server's `SECRET_KEY`. Updates keep it, and uninstalling the plugin deletes it.

Moonbase logs to Silo's log. API keys never appear in logs or error messages.

## Moonbase for Plex

Moonbase for Plex runs as its own service next to Plex Media Server. It checks every caller's Plex token with your Plex server, so only people who can use your server can use it.

### Run it

Run it with Docker on the machine that runs Plex, or any machine that can reach it:

```sh
docker run -d --name moonbase-plex --restart unless-stopped \
  -p 32500:32500 \
  -e PLEX_URL=http://192.168.1.10:32400 \
  -v moonbase-plex:/config \
  ghcr.io/moonfin-client/moonbase-plex:latest
```

Or with Docker Compose:

```yaml
services:
  moonbase-plex:
    image: ghcr.io/moonfin-client/moonbase-plex:latest
    restart: unless-stopped
    ports:
      - "32500:32500"
    environment:
      PLEX_URL: http://192.168.1.10:32400
    volumes:
      - moonbase-plex:/config
volumes:
  moonbase-plex:
```

The image runs on amd64 and arm64, so it works on most NAS boxes and on a Raspberry Pi 4 or newer. On Unraid, TrueNAS or Synology, add it as a container from that image with the same port, variable and volume.

| Variable | Default | |
|---|---|---|
| `PLEX_URL` | none, required | Your Plex server's address as seen from the container. |
| `MOONBASE_LISTEN` | `:32500` | Address and port to listen on. |
| `MOONBASE_DATA` | `/config` | Where Moonbase keeps its data. |

A named volume works as is. A folder you mount from the host must be writable by user 65532.

### Set it up

Open `http://<host>:32500/admin` and sign in with the Plex account that owns the server. It's the same Moonbase page as on Jellyfin, and only the owner can open it. Defaults work the same way as on Silo. Users change their own settings in the Moonfin app.

Signing in once also lets Moonbase recognize your shared users and Home members. Until the owner signs in, they can't use Moonbase.

### Connect the apps

Moonfin looks for Moonbase on port 32500 of your Plex server's address. If it runs somewhere else, set its address in Moonfin under Settings > Account > Settings Sync > Moonbase Address.

### Known limits

- Plex's remote access only covers Plex itself. To use Moonbase away from home, put it behind a reverse proxy with HTTPS, or reach it over a VPN, and set that address in Moonfin. Don't forward port 32500 to the internet, since Moonfin sends your Plex token to Moonbase and plain HTTP would expose it.
- The Moonfin web app on HTTPS can't reach Moonbase over plain HTTP, so it needs the HTTPS address too.
- Moonbase serves Moonfin Web at `http://<host>:32500/Moonfin/Web/`. It offers the Plex server at `PLEX_URL`, or the **Default Server URL** set on the Web Client tab, and you sign in with your Plex account.
- It does what Moonbase for Silo does: settings sync, admin defaults, MDBList and TMDB, messages, uploaded themes, app reports, the Watching on MDBList row, the After Hours scoreboards and each user's collection order. The profile picture pack isn't on Plex. It also keeps each account's sign-in PIN, so a PIN set in one app holds in the others.
- Smart search works on Plex too, turned on in the Smart Search tab, and covers your movies, shows, the people credited on them, and music. Each person sees only what Plex lets them open. With the Seerr integration on and a TMDB key set, titles you don't have show up as Seerr suggestions. It runs the same engine as the Jellyfin plugin, which is why the image carries a small .NET helper next to Moonbase. The index rebuilds a minute after the container starts and every night at 3:00. Finding single episodes by their plot isn't available on Plex.
- Moonfin Recommends works on Plex too, for similar titles on a movie or show and the Since you watched rows in Moonfin apps. Turn it off under Recommendations on the Integrations tab. Moonbase ranks each person's own Plex libraries, so they only get what Plex lets them open. It rereads a library at most every 10 minutes, so a new title can take that long to show up. Plex Web and other Plex apps keep Plex's own similar titles.
- Seerr works through Moonbase on Plex too. Turn it on and set its address in the Seerr Integration section of the Integrations tab. Moonfin signs each person in to Seerr with their own Plex account, so Seerr has to use Plex sign-in and know them as a user of this Plex server. Request and issue notifications work too. Seerr has to reach Moonbase for them, so set **Public Server URL** on the Web Client tab to the address Seerr should use, or leave it empty to use the address you opened the admin page from. Stuck download notifications aren't available on Plex.
- New media notifications, quiet hours, the notification history and the wording on the Notifications tab work on Plex too. Moonbase checks Plex for new movies and episodes every 30 seconds. Broadcasts go to phones as a push, and other apps show them the next time they check. There are no recording notifications on Plex.
- In Kids Mode you can pick the games a child sees and the grown-ups they can ask to leave it. The show and movie pickers aren't available on Plex.
- Poster labels work on Plex too, set up in the Labels tab. Moonbase reads each file's tracks from Plex as the person asking, so people only get labels for what they can open. The Labels tab's test draws on a blank poster, since the page can't load Plex artwork.
- IMDb and TMDB charts, JustWatch's streaming charts, the streaming service rows, custom lists and MDBList's official lists work on Plex too. A title someone already has in a library they can open shows up as their own Plex item. Lists are fetched the first time an app asks for them and kept for a day, instead of by a nightly sync, and the official lists use the server's MDBList key.
- Anime filler and recap markers work on Plex too, set up in the Labels tab under Anime episodes. Moonbase matches your shows against AnimeFillerList every night at 4:00, and **Fetch now** gets one series right away. Subbed and Dubbed pills come from each file's audio tracks, read from Plex as the person asking.
- Retro games work on Plex too, turned on in the Games tab. Plex has no game library type, so add a Plex library for your games, such as Other Videos pointed at the ROM folder, and pick it under Game libraries. Moonbase reads the ROMs itself, so mount that folder into the container at the path Plex uses, like `-v /mnt/media/Games:/data/Games:ro`. If Plex sees a folder at another path, as a Plex server on Windows does, add a path mapping for it under the library picker. A RomM library only needs an empty Plex library. Only people a library is shared with see its games. Game details from the libretro and LaunchBox databases, arcade core picks and RomM accounts aren't available on Plex. The apps' game rows on Home work too, but Recently Released only has RomM games, since folder games have no year on Plex.
- The seasonal row works on Plex too. Moonbase looks up each movie's TMDB keywords with the server's TMDB key a minute after the container starts and every night at 4:00, so a new movie joins its holiday the next day. Each person sees only the movies Plex lets them open, and with the Seerr integration on, popular holiday movies the server doesn't have show up as Seerr suggestions.
- Watch Parties work on Plex too, set up in the Watch Parties tab. Who can see and join a room is checked with Plex as each person. Party alerts only show as banners in open apps, since Moonbase for Plex doesn't push them. Invite links use the address the app reached Moonbase at, so for friends outside your home they need the HTTPS address.
- The calendar works on Plex too. Moonbase reads it straight from Sonarr and Radarr, so set each one's URL and API key in the Calendar section of the Integrations tab. The addresses have to be reachable from Moonbase, not from the apps. The same servers show why a requested download is stuck, and admins can get a different release from the apps.
- Calendar reminders work on Plex too. Moonbase checks the libraries for new episodes and movies every 2 minutes while anyone has a reminder, and tells the person in the app and with a push on their phone. Push goes through the hosted Moonfin relay, and turning off **Send push notifications through the hosted Moonfin relay** on the Notifications tab stops it. An image built without the relay key sends no pushes, so build with `--secret id=relay_key,env=MOONFIN_RELAY_APP_KEY` or set a Push Relay Key of your own on the admin page.
- A settings change reaches other open apps right away, and the rest at their next sync.

### Data

`/config` holds Moonbase's data and `owner-token`, the server owner's Plex token from the admin sign-in. `anime/` in it holds the anime markers' caches and debug log, `seasonal/` the movies' TMDB keywords and the seasonal row's suggestions, and `games/` holds game saves, artwork and uploaded EmulatorJS cores. With smart search on, `smart-search/` in it holds the model and the index, about 135 MB with the English model or 535 MB with Multilingual. Treat `owner-token` like a password. Removing the volume removes everything. Signing out the "Moonbase" device in your Plex account's authorized devices revokes the token.
