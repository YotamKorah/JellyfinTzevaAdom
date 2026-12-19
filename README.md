# JellyfinTzevaAdom · צבע אדום

A [Jellyfin](https://jellyfin.org) plugin that finds sirens in your media library and warns viewers before they hear one.

For many people, especially in Israel, a siren on screen is not a sound effect: it is a trigger. The plugin scans your movies and episodes ahead of time and finds every siren: civil-defense, police, ambulance and fire-engine. Each viewer can then choose to be **warned**, to have the **volume lowered**, or to have the siren **skipped**.

> **Status: MVP (0.1).** Detection, the before-playback alerts (tag, web badge, poster badge) and alerts in the web app work and have been tested against Jellyfin 12.4. Other parts of the design are still to come; see [What works today](#what-works-today). The full design is in [docs/specification.md](docs/specification.md).

## What works today

| Feature | MVP 0.1 |
|---|---|
| One-click detector install (verified downloads) | ✅ |
| Analysis of movies and episodes, nightly and when items are added | ✅ |
| Tag on items with sirens, kept after metadata refreshes | ✅ |
| Web app: badge with the siren times on item pages | ✅ |
| TV and mobile apps: ⚠ badge on posters | ✅ (tested with the API, not yet on real devices) |
| Web app: warning, lower volume or skip | ✅ (the Android app uses the same script but is untested) |
| Admin page: status, settings, per-user alert settings | ✅ (English only) |
| TV and mobile apps: alerts during playback | ❌ planned |
| Admin review (confirm, reject, add) | ❌ planned |
| Hebrew interface | ⚠️ the web warnings only |

Known limits of the MVP:
- Results are stored as one JSON file per item; the SQLite store in the spec comes later.
- When the web app transcodes, a skip may wait for the stream to catch up.
- The detection threshold (0.35) hasn't yet been tuned on a real test set.

## Install

1. In Jellyfin, open **Dashboard → Plugins → Repositories** and add:
   `https://raw.githubusercontent.com/YotamKorah/JellyfinTzevaAdom/main/manifest.json`
2. Install **TzevaAdom** from the catalog and restart Jellyfin.
3. Open the plugin's page and click **Install** to download the detector (about 14 MB).
4. Run the **Detect sirens** scheduled task, or wait for its nightly run.
5. Set each user's alert action on the plugin page. Reload the web app so it picks up the script.

Until the first release is tagged, the manifest has no versions; build from source instead.

## Build from source

```bash
dotnet test JellyfinTzevaAdom.slnx
dotnet publish src/Jellyfin.Plugin.TzevaAdom -c Release -o out
```

Copy `out/Jellyfin.Plugin.TzevaAdom.dll` into a folder such as `plugins/TzevaAdom_0.1.0.0/` in Jellyfin's config folder and restart Jellyfin. Releases are made by pushing a `v*` tag; the release workflow builds the zip and adds it to `manifest.json`.

`tests/e2e/run.sh` tests the plugin end to end in a fresh Jellyfin container: install, detector, detection, the tag, the poster badge and the web-app badge and alerts. See [tests/e2e/README.md](tests/e2e/README.md).

`tools/DetectorProbe` runs the detector on a raw 16 kHz mono float file, to check a new platform or model version.

## Features (v1 design)

- **Detection ahead of time.** A small audio-classification model (Google's [YAMNet](https://github.com/tensorflow/models/tree/master/research/audioset/yamnet)) analyses each item's default audio track, at night and as new items are added. Nothing is analysed during playback.
- **It errs towards warning.** The detector is tuned so that an extra warning is more likely than a missed siren.
- **Before playback:** each flagged item gets a tag, a badge with timestamps in the web app, and an optional ⚠ badge on its poster in TV and mobile apps.
- **During playback:** depending on each user's setting, the plugin will:
  - show a warning such as "⚠ Siren in 5 s";
  - lower the volume for the duration of the siren;
  - skip past it.

  If a client can't do the chosen action, the plugin falls back to the next one down.
- **Admin review:** admins can confirm or reject each detection, or add a siren the detector missed. These corrections survive re-analysis.
- **One-click detector install:** the model and its runtime are downloaded from their upstream sources and checked against SHA-256 hashes pinned in each release.
- **Languages:** English and Hebrew.

## Planned client support

| Client | Poster badge | Warning | Lower volume | Skip |
|---|---|---|---|---|
| Web browser | ✅ (web badge) | ✅ | ✅ (mute only on iOS Safari) | ✅ |
| Jellyfin for Android | ✅ | ✅ | ✅ (system volume) | ✅ |
| Android TV | ✅ | ✅ | ⚠️ not on fixed-volume TVs | ✅ |
| Swiftfin (iOS) | ✅ | ❌ | ❌ | ✅ |
| Kodi (JellyCon) | — | ? | ⚠️ | ✅ |
| Findroid, Roku | ✅ | ❌ | ❌ | ❌ |

This table is based on reading each client's source code in December 2026. It hasn't been tested on real devices yet. See [docs/client-capabilities.md](docs/client-capabilities.md) for details.

## Requirements

- Jellyfin **12.x** (built against 12.4).
- Jellyfin server on Linux x64, Linux arm64 or Windows x64. Alpine/musl and 32-bit ARM aren't supported.

## License

[GPL-3.0](LICENSE).

The detector the plugin downloads comes from third parties under their own licences:
- the YAMNet model, under Apache-2.0, © Google;
- the AudioSet class labels, under CC BY 4.0;
- Google's LiteRT runtime, under Apache-2.0.
