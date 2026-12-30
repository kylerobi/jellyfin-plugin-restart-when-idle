# Working on this repository

Jellyfin plugin (C#, `Jellyfin.Plugin.RestartWhenIdle/`) that makes restarts wait until nobody is streaming. Targets **Jellyfin 12 / .NET 10 only**. See README.md.

## How it works

- `HeldSystemManager.Wrap` replaces Jellyfin's `ISystemManager` registration with a wrapper and keeps the original under a key. Everything that restarts Jellyfin through that service is held. It relies on Jellyfin registering its services before plugins register theirs; if the original isn't found, restarts are left alone.
- `RestartQueue` checks sessions every 5 seconds. Decisions are made under its lock, so a cancel can't race a restart.
- `IdleMinutes` (default 1) is how long nobody must have streamed. After a start with no streams yet, `IdleAt` only waits a minute, so a long setting doesn't hold every restart after a start.
- `UpdateThenRestart` runs Jellyfin's `PluginUpdates` scheduled task before a restart (`UpdateBeforeRestart`, on by default). The restart must always go ahead: errors and a 5 minute limit only log. Without Restart anyway, streams are checked again after the updates. To test: a plugin only updates if its `meta.json` has `autoUpdate: true`, and Jellyfin also runs the task at startup, so add the test repository a few seconds later.
- Session, device and item names come from users: the page only sets them with `textContent`.

- `WebHook` adds `client.js` to the web client's page. The script watches for `POST /System/Restart` (XMLHttpRequest and fetch) and shows the popup; its `X-Restart-When-Idle` header stops the server also sending a message. Any failure must serve the page unchanged.
- The notice: `client.js` watches Jellyfin's live connection and failed requests, then `probe.js` (shared with `offline.html`) decides between restarting, unreachable and back. `sw.js` shows `offline.html` when a page load fails. It's appended to the web client's own `/web/serviceworker.js`, and also served at `/RestartWhenIdle/sw.js` for the front address, because `/web/` already has a worker. Test it through a proxy that answers 502 as well as directly.
- `sw.js` also holds HLS playlist and segment requests while Jellyfin is down: the web player destroys itself on the first 5xx. It sends padding bytes at once, because hls.js gives up after 10 s without a first byte. Direct play isn't touched. Both workers must be served `no-store`, or Cloudflare keeps the old script for hours (stale workers also spoil tests behind a caching proxy).
- Agent Access depends on the keyed service `RestartWhenIdle.Original`, `GET /RestartWhenIdle` and the `HoldRestarts` setting. Don't rename or change them without updating it.

## Testing

- `jellyfin/jellyfin:latest` in Docker with the DLL in `/config/plugins/RestartWhenIdle_<v>/`, and Playwright with two signed-in browsers: one playing a video, one pressing Restart on the Dashboard.
- Check: held while playing or paused, restarts about 60 s after the stream ends, set time, both warnings, cancel, Restart anyway (popup and page), setting off, the notice (idle page, playing video, typed text, site opened mid-restart, own connection lost), and an immediate restart when idle.

## Test builds and releases

- Test builds go through the KyleRobi Beta catalog: ask the maintainer, then push the commit to `beta`. Open a PR only after they confirm it works. Builds are numbered `<latest release>.<100 + commit count>` (`0.1.0.<n>` before the first release).
- Releases happen after the PR is merged, from the latest `main`, only after asking the maintainer and getting a yes each time:
  `gh api -X POST repos/kylerobi/jellyfin-plugin-restart-when-idle/actions/workflows/build.yml/dispatches -f ref=main -f 'inputs[release_version]=X.Y.Z' -f 'inputs[changelog]=What changed, for people updating'`
- After any beta or release, refresh the catalog: `gh api -X POST repos/kylerobi/jellyfin-plugin-repo/actions/workflows/update-catalog.yml/dispatches -f ref=main`.
- Never delete or recreate a release after the workflow ran, and never edit `manifest.json` by hand except to remove a broken entry or reword a changelog. A release's version can't be reused.
- Changelogs are for users, in plain words (`Changelog:` lines in commit messages; `Changelog: none` to skip).

## Tabs and Menus notice

The settings page starts with a notice that asks for the Tabs and Menus plugin (`needsTabsAndMenus`). Every plugin of the catalog has the same block; its source is `docs/needs-tabs-and-menus.html` in jellyfin-plugin-tabs-and-menus. Change it there first, then copy it.
