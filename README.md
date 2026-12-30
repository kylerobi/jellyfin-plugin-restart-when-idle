# Restart When Idle for Jellyfin

Keeps a restart from cutting off people who are watching. When you press **Restart** in the Dashboard, Jellyfin waits until nobody has been streaming for a minute (or longer, if you choose), then restarts.

- **Works with Jellyfin's own Restart button**, and with anything else that asks Jellyfin to restart, such as another plugin or the API.
- **Shows who you're waiting for:** Dashboard → Restart When Idle lists each active stream.
- **Set a time:** restart at a time you choose even if someone is still streaming. They get a message on screen 5 minutes and 1 minute before.
- **Updates plugins first:** right before a restart, it runs Jellyfin's Update Plugins task, so one restart covers the updates too. You can turn this off.
- **Restart anyway or cancel** at any point. Pressing Restart in the web client opens a popup that lists who is still watching, with both choices.
- **Tells people on the website** that the server is restarting, and refreshes the page once it's fully back. A playing video isn't covered or refreshed.

Requires **Jellyfin 12**.

## Screenshots

From a stock Jellyfin 12.4 web client with no custom CSS.

Pressing Restart while someone is watching:

![Popup listing the active stream, with Wait for them, Restart anyway and Don't restart](docs/screenshots/restart-button.png)

The plugin's page, with a restart time set:

![Restart When Idle page](docs/screenshots/page.png)

The notice people see on the website during a restart:

![Notice: Jellyfin is restarting](docs/screenshots/restarting.png)

## Install

1. In Jellyfin, open **Dashboard → Plugins → Repositories** and add:
   - Name: `KyleRobi`
   - URL: `https://raw.githubusercontent.com/kylerobi/jellyfin-plugin-repo/main/manifest.json`
2. Install **Restart When Idle** from the catalog and restart Jellyfin. That first restart doesn't wait, because the plugin isn't running yet.

**Tabs and Menus:** Restart When Idle is meant to run together with [Tabs and Menus](https://github.com/kylerobi/jellyfin-plugin-tabs-and-menus). If that plugin is missing, the settings page offers to install it; if you still have Custom Tabs, it offers to replace it and keeps your tabs and settings. Restart When Idle works without it too.

## What it can't hold back

Only restarts asked for inside Jellyfin wait. These still happen straight away:

- restarting or updating the container (`docker restart`, `docker compose up`), or the system service
- restarting the machine
- **Shutdown** in the Dashboard
- restoring a Jellyfin backup

## How it works

- A stream is any session that is playing something, including music and paused videos. A video left paused holds the restart until it's stopped, or until the time you set.
- The wait after the last stream covers the gap between two episodes. It's one minute; change it with **Restart after nobody has streamed for** (1 minute to 24 hours). If nobody has streamed for that long already, Restart happens within a few seconds. After Jellyfin starts, one minute without streams is enough.
- A waiting restart is forgotten if Jellyfin restarts for another reason.
- Messages only show in apps that support them, and some show them for just a few seconds.
- Before every restart it holds, the plugin runs Jellyfin's own **Update Plugins** task, which checks your repositories and installs what's new. If an update fails, or the task takes more than 5 minutes, Jellyfin restarts without it. If someone starts watching meanwhile, the restart waits for them. Plugins with automatic updates turned off are left alone, and Jellyfin itself isn't updated. Untick **Install plugin updates before restarting** to skip this.
- To go back to Jellyfin's normal behaviour, untick **Wait for streams to end** on the plugin's page.
- The popup is a small script added to the web client's page as it is served; no files are changed. Apps other than the web client get a short message instead.

## The restarting notice

- **Site already open:** a notice appears over the page. Once Jellyfin is ready, the page refreshes. If a video is playing or a text box has something typed in it, the page isn't refreshed; a small bar offers a Refresh button instead.
- **Converted (transcoded) videos:** the browser waits for Jellyfin and carries on where it was, instead of stopping with an error. This works for up to about two minutes. iPhones and iPads use Apple's own player, which may stop; the page then returns to that title.
- **Site opened during the restart:** a waiting page shows and opens the site when it's ready. This needs HTTPS, and only works in browsers that have opened the site before with the plugin installed. A first-time visitor sees whatever your reverse proxy shows.
- It works for container restarts too, because the browser notices that the server has gone.
- It covers the web client. Apps with their own interface (TV apps, Swiftfin, Infuse) don't show it.
- To turn it off, untick **Show a restarting notice on the website**. Browsers pick that up the next time they load the site.

## Security

The plugin's page and endpoints need an administrator. It makes no requests to other servers itself; the Update Plugins task downloads from the repositories you've added to Jellyfin.

## Building

```sh
./build.sh            # with Docker
# or, with the .NET 10 SDK:
dotnet publish Jellyfin.Plugin.RestartWhenIdle/Jellyfin.Plugin.RestartWhenIdle.csproj -c Release -o dist
```
