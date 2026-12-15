# JellyfinTzevaAdom · צבע אדום

A [Jellyfin](https://jellyfin.org) plugin that finds sirens in your media library and warns viewers before they hear one.

For many people, especially in Israel, a siren on screen is not a sound effect: it is a trigger. The plugin scans your movies and episodes ahead of time and finds every siren: civil-defense, police, ambulance and fire-engine. Each viewer can then choose to be **warned**, to have the **volume lowered**, or to have the siren **skipped**.

> **Status: design stage.** No code yet and nothing to install. The agreed design is in [docs/specification.md](docs/specification.md).

## Planned features (v1)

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

## Requirements (planned)

- Jellyfin **12.x** (built against 12.4).
- Jellyfin server on Linux x64, Linux arm64 or Windows x64. Alpine/musl and 32-bit ARM aren't supported.

## License

[GPL-3.0](LICENSE).

The detector the plugin downloads comes from third parties under their own licences:
- the YAMNet model, under Apache-2.0, © Google;
- the AudioSet class labels, under CC BY 4.0;
- Google's LiteRT runtime, under Apache-2.0.
