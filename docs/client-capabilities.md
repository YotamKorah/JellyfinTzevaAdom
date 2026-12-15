# Client Capabilities

This page records what a server plugin can do with each Jellyfin client during playback. It is based on reading source code on 2026-12-15:
- **Server:** tag `v12.4`.
- **Clients:** the default branch of each repository on that date.

None of this has been tested on real devices yet. Please open an issue if you find something that behaves differently.

## Commands the server can send

**Sending without a controlling session:**
- `ISessionManager.SendGeneralCommand`, `SendMessageCommand` and `SendPlaystateCommand` all accept `controllingSessionId = null`.
- With null, `AssertCanControl` is skipped, so a plugin can send them.
- Delivery only happens over the session's WebSocket controllers, and the call doesn't report delivery. If the client has no WebSocket open, the command is dropped silently.

**Volume commands (`GeneralCommandType`):**

| Value | Command |
|---|---|
| 17 | `VolumeUp` |
| 18 | `VolumeDown` |
| 19 | `Mute` |
| 20 | `Unmute` |
| 21 | `ToggleMute` |
| 22 | `SetVolume` (`Arguments["Volume"]`, a string from "0" to "100") |

## What each client honours

| Client | Message (warning) | SetVolume / Mute | Seek (skip) | How often it reports progress |
|---|---|---|---|---|
| **jellyfin-web** | ✅ toast if `TimeoutMs` is set, otherwise a blocking alert | ✅ the `<video>` element's volume, on a cubic curve `(v/100)^3`. iOS Safari: mute only | ✅ | every 10 s, plus immediately on pause, seek or a jump |
| **jellyfin-android** (native player) | via the web layer (not checked over ExoPlayer) | ✅ **system** `STREAM_MUSIC`. Unmute sets a hard-coded 30 % | ✅ | every 10 s |
| **jellyfin-androidtv** | ✅ Android Toast | ⚠️ **system** volume, only offered when `!isVolumeFixed` (often false on HDMI-CEC TVs and soundbars) | ✅ (foreground only) | every 3 s playing, 15 s paused |
| **Swiftfin** | ❌ (TODO in their code) | ❌ ignored on purpose | ✅ (main branch; release build not checked) | every 5 s |
| **Findroid** | ❌ | ❌ | ❌ | every 5 s |
| **jellyfin-roku** | ❌ | ❌ | ❌ | every 10 s |
| **JellyCon (Kodi)** | not checked | ⚠️ Kodi's own volume. Bug: Mute and Unmute both toggle mute | ✅ while playing | about 10 to 11 s |

**Findroid** says it supports media control, but it never opens a WebSocket, so commands never reach it. **Roku** has no WebSocket and reports `SupportsMediaControl=false`.

## Playback position on the server

- **What `SessionInfo.PlayState` has:** `PositionTicks`, `IsPaused`, `IsMuted` and `VolumeLevel`. There is **no playback-rate field**.
- **Position between reports:** the server adds 1 s to `PositionTicks` every second until the next real report, so it isn't purely what the client said.
- **Last real report:** kept in `LastPlaybackCheckInPositionTicks` and `LastPlaybackCheckIn`. Ignore `PlaybackProgress` events where `IsAutomated` is true.

## Metadata native clients show

| Client | OfficialRating | Genres | Tags | Other |
|---|---|---|---|---|
| Android TV | ✅ badge | ✅ | ❌ | — |
| Swiftfin | ✅ | ✅ | ❌ | studios, first tagline |
| Findroid | ✅ movies and shows | ✅ | ❌ | — |
| Roku | ✅ | first genre on movies | ❌ | first studio on series |
| web / Android (WebView) | ✅ | ✅ | ✅ | — |

Ratings and tags both affect parental controls, so a plugin shouldn't change ratings. Tags can be used on purpose to hide content from a user.

**Image hooks:** Jellyfin 12.4 has no hook for enhancing images. Jellyfin-Enhanced's "native poster tags" shows a way to draw badges on images served to native clients, using MVC filters.

## The web app (for an injected script)

- **No global `playbackManager`:** it's an ES module export, not on `window`.
- **Globals that are available:** `window.Events`, `window.ApiClient`, `window.ServerNotifications`, `Dashboard`.
- **Video element:** `document.querySelector('video.htmlvideoplayer')`.
- **WebSocket messages:** `window.Events.on(window.ApiClient, 'message', …)`.
- **Non-admin users can't open plugin pages:** `/web/ConfigurationPages` requires elevation. Per-user settings therefore need an injected script that calls the plugin's own `[Authorize]` endpoints.

## Media segments (not used in v1)

- **Types:** `Unknown=0, Commercial=1, Preview=2, Recap=3, Outro=4, Intro=5`. There's no custom type.
- **Unknown is ignored** by web, Android TV, Android and JellyCon. Swiftfin and Findroid can be set to skip it.
- **Any other type** would mix sirens with that type's real segments.
- **Per user:** segments apply to every user of the server, and skipping them is a setting in each client app. They therefore can't follow each user's preferences.
