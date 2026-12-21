# Pull Request

## Summary
Provide a brief description of what this PR changes and why.

## Related Issues
Link related issues if there are any. You don't need to open one just for this PR.

- Closes #
- Fixes #
- Related to #

## Type of Change
- [ ] Bug fix
- [ ] New feature
- [ ] Refactor
- [ ] Performance improvement
- [ ] API / endpoint change
- [ ] Settings schema change
- [ ] Documentation update
- [ ] Build/CI change
- [ ] Other (describe):

## Area
- [ ] Settings sync / profiles
- [ ] Admin defaults / config page
- [ ] Ratings (MDBList / TMDB)
- [ ] Notifications / Push (FCM / relay)
- [ ] Seerr integration
- [ ] Games / Emulators
- [ ] Custom home rows
- [ ] Watch Parties
- [ ] Calendar (Sonarr / Radarr)
- [ ] Smart Search
- [ ] Anime markers
- [ ] Themes
- [ ] Server messages
- [ ] Web Client (Go to Moonfin-Core repo)
- [ ] Other / shared

## Server
- [ ] Jellyfin
- [ ] Emby
- [ ] Plex (Moonbase for Plex)
- [ ] Silo
- [ ] Not server-specific

## Changes Made
List the key changes included in this PR.

-
-
-

## Client Impact
Does this need matching changes in a client repo (Core, Smart-TV, Roku)?

- [ ] No client changes needed
- [ ] Companion client PR(s) required, linked here:
- [ ] New setting keys added. List each key and confirm it matches the client key exactly, including casing:

## Compatibility
- [ ] Change to the settings profile is additive only, no renamed or removed properties
- [ ] New properties use the same type the client sends (a client bool maps to `bool?`, an int to `int?`)
- [ ] Migration added for any renamed or removed settings
- [ ] Older clients still work, unknown fields are ignored and no keys were removed

## Testing
Describe how this change was tested.

Servers tested on (Jellyfin, Emby, Plex or Silo, with versions):

- [ ] Built Moonbase and installed it on a server
- [ ] Verified against a live client (which one:)
- [ ] Manual testing completed
- [ ] Not tested (explain why):

### Test Steps
1.
2.
3.

## Screenshots (if applicable)
Include config page screenshots or request/response samples where relevant.

## Checklist
- [ ] Code builds successfully
- [ ] Tests pass (`dotnet test` for each plugin you touched, `make test` in `Go/` for Plex and Silo)
- [ ] Jellyfin and Emby both got the change, or the description says why one didn't
- [ ] Code follows project style and conventions
- [ ] No unnecessary commented-out code
- [ ] No new warnings introduced
- [ ] Any new setting keys match the client-side keys exactly
- [ ] If an AI assistant helped, the description says so
