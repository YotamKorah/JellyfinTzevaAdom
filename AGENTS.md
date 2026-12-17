# AGENTS.md

This file provides guidance to AI coding agents working with code in this repository.

## What this is

A Jellyfin 12.x server plugin (C#, .NET 10) that detects sirens in movies/episodes ahead of time with YAMNet and alerts viewers during playback (warn, lower volume, or skip). The design is in `docs/specification.md`; per-client playback capabilities are in `docs/client-capabilities.md`.

## Commands

```bash
dotnet build JellyfinTzevaAdom.slnx
dotnet test JellyfinTzevaAdom.slnx                       # what CI runs (with -c Release)
dotnet test JellyfinTzevaAdom.slnx --filter "FullyQualifiedName~EventBuilderTests"   # one test class
dotnet test JellyfinTzevaAdom.slnx --filter "FullyQualifiedName~EventBuilderTests.<Method>"
dotnet publish src/Jellyfin.Plugin.TzevaAdom -c Release -o out   # produces the plugin DLL
```

Manual install: copy `out/Jellyfin.Plugin.TzevaAdom.dll` into `plugins/TzevaAdom_<version>/` in Jellyfin's config folder and restart Jellyfin.

`tools/SirenEval` scores the siren test set in `testset/` and reports recall and false alarms; see `testset/README.md`. Audio and scores live in `testset/.cache/` (gitignored); only `manifest.json` is committed. `testset/fetch.py` needs `FREESOUND_API_KEY` from the environment or `.env`.

`tools/DetectorProbe` runs the detector on a raw f32le 16 kHz mono file: `dotnet run --project tools/DetectorProbe -- <libLiteRt> <yamnet.tflite> <audio.f32>`. Use it to check a new platform or model version.

Releases: pushing a `v*` tag runs `.github/workflows/release.yml`, which builds the zip, creates the GitHub release, and commits the new version to `manifest.json` on `main` via `scripts/update_manifest.py`. Don't hand-edit versions in `manifest.json`.

## Architecture

Services are registered in `PluginServiceRegistrator.cs` (all singletons). `Plugin.Instance` is a static used to reach configuration (`Plugin.Instance!.Configuration`) and the data folder `<DataPath>/tzevaadom`.

**Detection (`Detection/`)**
- `DetectorManager` downloads the YAMNet `.tflite` model and the native LiteRT runtime (`libLiteRt.so`/`.dll`) from fixed upstream URLs, only when an admin clicks Install, and verifies pinned SHA-256 hashes. Files go in `<DataPath>/tzevaadom/detector/<Version>/`. Supported: Linux x64, Linux arm64, Windows x64.
- The pinned versions, URLs and hashes live in `DetectorRelease` (no Jellyfin dependencies, so tools compile it in). `DetectorRelease.Version` plus the model hash, the siren classes and the threshold form the *detector fingerprint*. Changing `Version`, the model, the classes or the threshold makes every stored result stale and triggers re-analysis.
- `LiteRtYamnetDetector` calls the LiteRT C API through `NativeLibrary.Load` and unsafe function pointers (hence `AllowUnsafeBlocks`). There is no managed ML dependency. Input is a 15600-sample (0.975 s) window and output is 521 AudioSet class scores.

**Analysis (`Analysis/`)**
- `AnalysisService` runs one item at a time (semaphore). `AudioDecoder` runs Jellyfin's ffmpeg (`IMediaEncoder.EncoderPath`) to decode the default audio track to 16 kHz mono f32le on stdout. `WindowScanner` slides the window with a 7680-sample hop (0.48 s). For each window, `SirenCategory.Score` takes the max score over `SirenCategory.Classes` (only 391 Civil defense siren; 390 Siren and the emergency-vehicle classes fire on police and ambulance sirens and are left out on purpose, see `docs/specification.md` §4.3). The classes are part of the detector fingerprint. Analysis pauses while any session is transcoding.
- `AudioDecoder`, `WindowScanner`, `SirenCategory`, `EventBuilder` and the detector have no Jellyfin dependencies, so `tools/SirenEval` compiles them in and measures exactly what the plugin runs.
- `EventBuilder` turns per-window scores into `SirenEvent`s: on-threshold with hysteresis (off = threshold × 0.6), drops events shorter than 1 s, merges events less than 10 s apart. This is the main unit-tested logic.
- `ResultStore` keeps one JSON file per item in `<DataPath>/tzevaadom/results/`, with an in-memory cache.
- An item is re-analysed when its file fingerprint (path|size|mtime) or its detector fingerprint differs from the stored result (`NeedsAnalysis`).
- Two triggers: `DetectSirensTask` (Jellyfin scheduled task, nightly) and `LibraryWatcher` (hosted service that queues `ItemAdded` items and deletes results on `ItemRemoved`).
- `TagService` (hosted service) owns the configurable tag (`TagText`, default "⚠ Sirens"). `AnalysisService` calls `ApplyAsync` after each analysis. It also puts the tag back on `ItemUpdated` when a metadata refresh drops it, and on a configuration change it moves or removes the tag on every analysed item. The last applied tag text is kept in `<DataPath>/tzevaadom/applied-tag.txt` so a renamed tag can be removed. `ComputeTags` is the unit-tested logic.

**Web delivery (`Web/`, `Api/`)**
- `ScriptInjectionStartupFilter` is ASP.NET middleware that rewrites jellyfin-web's `index.html` responses in memory to add `<script src="../TzevaAdom/web/client.js">`. Nothing on disk is patched. It forces an uncompressed, non-conditional response so the HTML can be edited.
- `client.js` (embedded resource, served by `TzevaAdomController`) wraps `ApiClient.reportPlaybackStart/Progress/Stopped` to learn the current item and position. It fetches `TzevaAdom/Me` (user preference) and `TzevaAdom/Items/{id}/Events`, then warns, ducks volume, or seeks past events. It has to fail quietly and must never break playback reporting. Plain ES5 IIFE with no build step. Hebrew/English strings are chosen from the page language.
- `client.js` also shows a badge with the siren times ("⚠ 3 sirens: 12:04, …") on the item details page (`.itemDetailPage:not(.hide) .infoWrapper`).
- **Poster badge for native apps** (`PosterBadgeFilters.cs`, `PosterBadge.cs`), two global MVC filters registered through `Configure<MvcOptions>`:
  - `ImageTagFilter` (result filter) appends `PosterBadgeRules.Marker` to the Primary `ImageTags` entry of movies and episodes with sirens in responses to native clients (the `Jellyfin-Client` claim isn't a jellyfin-web based app). Native apps then ask for a different image URL than the web app.
  - `PosterImageFilter` (action filter on `ImageController.GetItemImage*`) sees the marked `tag`, lets Jellyfin process the image as usual, then swaps the `PhysicalFileResult` for a badged copy cached in `<CachePath>/tzevaadom/posters/`. Jellyfin's own ETag is the marked tag, so badged and plain images cache separately.
  - `PosterBadge` draws with the SkiaSharp that Jellyfin ships. Keep every SkiaSharp type inside that class, so a SkiaSharp mismatch only fails there; the filter then turns badges off and serves plain images.
- `TzevaAdomController` (route prefix `TzevaAdom`) also serves the admin status and detector install endpoints used by `Configuration/configPage.html`, the admin page (an embedded resource).

**Configuration**: `PluginConfiguration` holds global settings (libraries, threshold, tag, poster badge, ffmpeg threads) and per-user `UserPreference` entries (action, lead seconds, volume percent) plus a default preference.

## Conventions

- `ImplicitUsings` is disabled in the plugin project, so write explicit `using` directives. The test project has implicit usings on.
- `Jellyfin.Controller`/`Jellyfin.Model` are referenced with `ExcludeAssets="runtime"`, and `CopyLocalLockFileAssemblies` is false. Only the plugin DLL ships, so don't add NuGet dependencies that need to be deployed alongside it. SkiaSharp is referenced the same way (compile only, the version Jellyfin 12.4 ships); the test project references it with native assets so the badge drawing can be tested.
- Tests reach internals through `InternalsVisibleTo` (e.g. `ScriptInjectionStartupFilter.Inject`). Keep testable logic in `internal static` methods.
- New embedded files (HTML/JS) need an `<EmbeddedResource>` entry in the csproj.
