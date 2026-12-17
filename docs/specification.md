# JellyfinTzevaAdom specification (v1)

This page is the agreed v1 design for JellyfinTzevaAdom, settled on 2026-12-15. The facts about Jellyfin APIs and client behaviour come from reading their source code that day. See [Client Capabilities](client-capabilities.md).

Status: **design approved, not yet implemented.**

---

## 1. Goal

Find sirens in a Jellyfin library ahead of time, and protect viewers from being caught off guard by them:

- warn them before playback;
- during playback, warn them, lower the volume, or skip.

The plugin is aimed at people who find siren sounds distressing, such as Israelis who live with real rocket-alert sirens ("Tzeva Adom"). It will be released publicly.

### Design principles

1. **Never miss a siren.** A missed siren costs the viewer far more than an unneeded warning, so detection is tuned to catch every siren even at the cost of false alarms.
2. **One plugin, no dependencies.** Admins install a single plugin, with no Python, no extra plugins and no other services to run.
3. **Fall back gracefully.** Every client gets the strongest protection it can support, and the plugin never fails silently. The weakest level is the poster badge, which every client shows.
4. **Respect the viewer.** Protection is set for each user, and a viewer's manual changes, such as to volume, always override the plugin.

---

## 2. Scope

### In v1

- **What it detects:** all sirens (civil defense, police, ambulance, fire engine and generic).
- **When it detects:** ahead of time, as a background task.
- **Alerts:**
  - before playback: a tag, a badge in the web app, and a badge on posters in native apps;
  - during playback: a warning, lower volume, or skip.
- **Settings:** admins set each user's preferences on an admin page.
- **Review:** admins confirm, reject or add detections.
- **Languages:** English and Hebrew, with right-to-left layout.

### Not in v1 (later)

- Users setting their own preferences on a self-service page.
- Users reporting missed or wrong detections.
- Publishing detections as Jellyfin media segments.
- Other trigger categories: explosions, gunfire, artillery, alarms. The design leaves room for them; see §4.4.
- A fallback detector written as hand-made signal processing, for platforms the model can't run on.

---

## 3. Platform

| Item | Decision |
|---|---|
| Jellyfin | **12.x only**, built against 12.4 |
| Framework | `net10.0`, `Jellyfin.Controller` and `Jellyfin.Model` 12.4.0, `targetAbi` `12.4.0.0` |
| Project setup | Copy intro-skipper's build setup. The official `jellyfin-plugin-template` still targets net9.0 and 10.11 |
| Server platforms | linux-x64, linux-arm64, win-x64 (glibc). Alpine/musl and 32-bit ARM aren't supported |
| License | GPL-3.0 |
| Distribution | GitHub releases plus a plugin repository manifest (`manifest.json`) that admins add to Jellyfin. Submitting to the official catalog comes later |
| Languages | English and Hebrew in every page the plugin adds: admin pages, web scripts and messages sent from the server |

---

## 4. Detection

### 4.1 Model and runtime

- **Model:** Google YAMNet, the TFLite build that MediaPipe distributes. It takes raw 16 kHz mono audio in 0.975 s windows; the spectrogram step is built into the model. It recognises 521 AudioSet classes. License Apache-2.0.
- **Runtime:** Google LiteRT native library, called from C# through P/Invoke.
- **Behind an interface:** all detection goes through one interface (`ISoundEventDetector`: audio in, a confidence score per class per time window out). Nothing else in the plugin knows which model or runtime is in use.

**Fallback.** If the prototype (§11) shows LiteRT isn't workable from .NET, we switch to the ONNX runtime with a YAMNet converted to ONNX. The ONNX runtime would come from Microsoft's GitHub releases; the converted model would be hosted in this project's own releases, which Apache-2.0 allows. Only the interface's implementation changes.

### 4.2 Detector installation

The plugin package contains **no** model or native libraries. Instead:

1. Until the detector is installed, the dashboard shows a **"Detector not installed"** banner with an **Install** button, available to admins only. No analysis runs.
2. When the admin clicks Install, the plugin downloads two files **from their upstream sources**:
   - **Model:** `https://storage.googleapis.com/mediapipe-models/audio_classifier/yamnet/float32/1/yamnet.tflite`, 4,126,810 bytes, sha256 `4d8b4a53282dc83ef04e3e7dbc4fbc98082e34e44ed798e16c3a0cdd4c584faf` (as of 2026-12-15).
   - **Runtime:** `https://storage.googleapis.com/litert/binaries/<version>/<platform>/libLiteRt.{so,dll}`, for `linux_x86_64`, `linux_arm64` or `windows_x86_64`.
3. Each download is checked against a **SHA-256 hash fixed in the plugin release**. A mismatch stops the install with an error. The plugin never installs an unverified file and never asks for "latest".
4. Files are downloaded to a temporary `.download` name, then moved atomically into place under `<Jellyfin DataPath>/tzevaadom/detector/<detector-version>/`.
5. There is **no automatic update check.** A new model or runtime version ships only with a new plugin release, which keeps results reproducible.
6. The native library is loaded explicitly with `NativeLibrary.Load` from that folder. Jellyfin's plugin loader can't find native libraries by itself, and it would try to load any `*.dll` in the plugin folder as a .NET assembly, which is why native files never go there.

### 4.3 Analysis pipeline

1. **Pick items:** movies and episodes in the libraries the admin selected. Home videos are an option, off by default. Music videos are never analysed.
2. **Extract audio:** run Jellyfin's bundled ffmpeg (path from `IMediaEncoder.EncoderPath`) as a separate process. It decodes the **default audio track** (§4.5) to 16 kHz mono float PCM and streams it to the detector.
3. **Classify:** run YAMNet on 0.975 s windows with a 0.48 s hop.
4. **Score:** each window's siren score is the score of YAMNet class 391, *Civil defense siren*. The category is a list of classes (the window score is the highest among them), but v1 uses only this one.

   The plugin warns about air-raid style sirens. Emergency-vehicle sirens (police, ambulance, fire engine) are common in films and are not a target, so the vehicle classes 316–319 are left out, and the test set counts vehicle sirens as traps. The generic class 390, *Siren*, is left out too: on the test set it scores 0.5–1.0 on vehicle sirens and catches no air-raid or Israeli siren that 391 misses. The spoken "Tzeva Adom" announcement and the steady-tone memorial siren score near zero on every siren class; the announcement is tracked in the test set as a known miss, and the memorial siren is out of scope.

5. **Find events:**
   - A window counts as a siren when its score is above a threshold. The threshold is tuned on the test set for recall (§10).
   - Runs of siren windows are smoothed with hysteresis, so they don't flicker on and off.
   - Detections **shorter than 1 s** are dropped.
   - Detections **less than 10 s apart** are merged into one event.
6. **Store:** each event is saved with its start, end, peak confidence, category and the classes that triggered it (§6).

### 4.4 Categories

Each event has a **category**. v1 has only `siren`. Each category is a named group of model classes with its own threshold, so explosions or gunfire can be added later without changing how results are stored or how alerts work. Classes already identified for later:

| Index | Class |
|---|---|
| 420 | Explosion |
| 421 | Gunshot, gunfire |
| 422 | Machine gun |
| 424 | Artillery fire |
| 382 | Alarm |

### 4.5 Audio track

Only the item's **default audio track** is analysed; sirens are almost always in the shared music-and-effects mix, so they occur at the same times in every language. The analysed track's index is stored with the results. An admin can choose a different track for a particular item and analyse it again.

### 4.6 Scheduling

- **New items:** analysed when they're added to the library, via the library item-added event plus a work queue.
- **Existing library:** a scheduled task, "Detect sirens", runs **nightly** and works through the queue.
- **Resource limits:** a setting for how many items to analyse at once (default 1) and for ffmpeg thread count and priority. Analysis **pauses while any session is transcoding**.
- **Re-analysis:** an item is analysed again only if any of these change:
  - its file, by path, size or modification time;
  - the detector version, model hash or detection settings;
  - the audio track chosen for it.

---

## 5. Alerts

### 5.1 What each user can choose

| Setting | Values | Default |
|---|---|---|
| Enabled | on / off | **on** |
| Action during playback | **warn only** / lower volume / skip | **warn only** |
| Warning lead time | seconds | **5** |
| Lowered volume (share of the current loudness) | 0–100 % | **20 %** |
| Lower the volume from / until | seconds before / after the siren | **1 / 1** |
| Volume fade | seconds | **0.5** |

- **New users get the defaults.** Protection is on, but only as warnings.
- **Volume is relative.** The lowered level is a share of the viewer's **current** sound level, not an absolute setting. At 20 %, sound plays at 0.2× its current amplitude, about 14 dB quieter. The plugin converts this into each client's own volume scale:
  - **Injected web script:** `video.volume *= p/100`.
  - **Server `SetVolume` to jellyfin-web:** web's slider uses a cubic curve, `volume = (v/100)^3`, so the plugin sends `v_now · (p/100)^(1/3)`.
  - **Android system volume:** an approximation, worked out per client during milestone 7.
- **Who edits the settings:** in v1 only admins, on the admin page "Users". A page where users edit their own settings comes later.

### 5.2 Fallback when a client can't do the chosen action

**Skip → lower volume → on-screen warning → nothing during playback.**

The plugin knows what each client can do from `SessionInfo.SupportedCommands`, from whether it has a WebSocket connection, and from the client name. There's also a list of known exceptions, because Findroid advertises commands it never receives (see [Client Capabilities](client-capabilities.md)).

### 5.3 Before playback

1. **Tag.**
   - **What it is:** a configurable tag, `⚠ Sirens` by default, with a Hebrew option (`⚠ צבע אדום`). It's added to each item with at least one confirmed or automatic detection.
   - **Where it shows:** only jellyfin-web and the Android app, which uses jellyfin-web; native apps don't show tags.
   - **Bonus:** admins can use Jellyfin's per-user tag blocking to hide siren content from particular users.
   - **Persistence:** metadata refreshes can overwrite the tag, so the plugin adds it back after each refresh.
   - **Opt out:** admins can turn off tagging.
2. **Web badge.** The injected web script (§7) shows a badge on the item's details page listing each siren's timestamp, for example "⚠ 3 sirens: 12:04, 47:30, 1:02:10".
3. **Poster badge for native apps.**
   - **What:** a ⚠ badge drawn onto the item's primary image when it's served to **native** clients. The stored image is never changed.
   - **How:** the same technique as Jellyfin-Enhanced's "native poster tags":
     - an MVC filter rewrites `ImageTags` for native clients, recognised by the `Jellyfin-Client` claim;
     - an action filter on `ImageController.GetItemImage*` serves the image with the badge drawn on;
     - it uses its own ETag and cache headers.
   - **Default:** on; admins can turn it off.
   - **Risk:** this relies on Jellyfin internals that aren't a supported API, so it needs testing against each Jellyfin release.

### 5.4 During playback in the web app (precise)

The injected script follows the `<video class="htmlvideoplayer">` element directly (`currentTime`, `timeupdate`, `seeking`):

- **Warning:** a **toast**, "⚠ Siren in 5 s", shown *lead time* seconds before each event. It's localised and works in fullscreen.
- **Lower volume:** sets the element's `volume` directly, fading over the configured time. It remembers the volume beforehand and restores it only if the viewer hasn't changed it (§5.6). On iOS Safari, where `volume` is read-only, it mutes instead.
- **Skip:** sets `currentTime` to the event's end plus 1 s, then shows a toast: "Skipped siren".
- **Timing margins:** none needed; the script follows the video exactly.
- **Avoiding double alerts:** while the script is running, it tells the server, so the server doesn't also send its own commands to that session.

### 5.5 During playback in native apps (estimated timing)

The server sends commands to the session with `controllingSessionId = null`:

| Action | Command |
|---|---|
| Warn | `SendMessageCommand` (DisplayMessage, `TimeoutMs` set so the web app shows a toast rather than a blocking dialog) |
| Lower volume | `SendGeneralCommand` `SetVolume` (and restore afterwards) |
| Skip | `SendPlaystateCommand` `Seek` |

**Estimating the playback position:**
- **Sources:** subscribe to `ISessionManager.PlaybackStart`, `PlaybackProgress` (ignoring automated events) and `PlaybackStopped`.
- **Estimate:** the position is the last real check-in position plus the time since then, assuming 1× speed and not paused.
- **Accuracy:** clients report every 3 to 10 s. There's no playback-rate field, so speed changes aren't detected.
- **Margins:** every server-timed action gets an extra **3 s** on both sides: warn and lower the volume 3 s earlier, restore it 3 s later.
- **Scheduling:** per active session, one timer for the next upcoming event, which is reset on every progress, pause or seek event.

### 5.6 Changes the viewer makes

- **Volume:** after lowering the volume, the plugin restores the earlier level **only if the current level still equals the level the plugin set.** If the viewer changed the volume, the plugin leaves it alone.
  - This matters most on jellyfin-android and Android TV, where lowering the volume means changing the device's **system** media volume.
- **Seeking:** if the viewer seeks back into a skipped siren, it isn't skipped again in that session, because they chose to go there.

---

## 6. Data

The plugin has its own **SQLite** database in the Jellyfin data folder, accessed through EF Core (as intro-skipper does).

| Table | Fields |
|---|---|
| `AnalysisRun` | item id, file fingerprint, audio track index, detector version, model sha256, settings hash, started/finished, status, error |
| `Detection` | id, item id, run id, start/end (ticks), category, peak confidence, classes that triggered it, **source** (auto / manual), **review state** (unreviewed / confirmed / rejected) |
| `UserPreference` | user id plus the settings in §5.1 |

- **Manual corrections are never deleted by re-analysis.** A new automatic detection that overlaps a **rejected** one is suppressed. A **manual** detection always counts.
- **What triggers alerts:** detections that are automatic and not rejected, or manual.
- **Cleanup:** an item's data is deleted when the item is removed from the library.

---

## 7. Web app injection

- **How the script is added:**
  - An `IStartupFilter` middleware adds `<script src="/TzevaAdom/web/client.js" defer>` to jellyfin-web's `index.html`, the same approach as LAPSE.
  - It doesn't depend on the File Transformation plugin and doesn't patch minified bundles.
- **Hooks:**
  - **Server messages:** `window.Events.on(window.ApiClient, 'message', …)`.
  - **Playback:** the `video.htmlvideoplayer` DOM element.
  - Current jellyfin-web doesn't expose `playbackManager` globally, so the script doesn't use it.
- **Data:** the script fetches the current item's events and the user's preferences from the plugin's own `[Authorize]` endpoints, scoped to the user making the request.
- **Where it runs:** only in web-based clients (browsers and the jellyfin-android WebView). Native apps never load it; they're covered by §5.3 (poster badge) and §5.5.
- **Graceful failure:** if the script fails, the server falls back to its own commands (§5.5).

---

## 8. Admin pages

1. **Status:**
   - whether the detector is installed, with the Install button;
   - analysis progress (analysed / queued / failed);
   - the last nightly run;
   - a warning when no supported detector is available for the server's platform.
2. **Settings:**
   - libraries and media types to analyse;
   - resource limits;
   - tag on/off and its text;
   - poster badge on/off;
   - margin for server-timed alerts (default 3 s).
3. **Users:** the settings in §5.1, for each user.
4. **Review:**
   - **Browse:** items with detections, filterable by unreviewed or low confidence.
   - **Per item:** a timeline of detections with confidence and a **Preview** button that plays from 3 s before.
   - **Actions:** **Confirm**, **Reject** and **Add** (manual start and end), plus **Re-analyse** with a chosen audio track.

---

## 9. Security and privacy

- **Admin-only endpoints:** install, settings, preferences, review. These require elevation.
- **User endpoints:** return only the caller's own preferences, and events for items the caller can access.
- **Downloads:** only from the fixed upstream URLs, only over HTTPS, only with matching SHA-256 hashes.
- **Network:** no telemetry. The plugin connects to nothing except those downloads.

---

## 10. Quality and testing

- **Test set:** a labelled set of audio clips:
  - sirens mixed under music and dialogue;
  - false-alarm traps: car alarms, whistles, synth sweeps, ringing phones;
  - clean recordings of sirens, including the Israeli rocket-alert siren.
- **Sources:** Creative Commons clips (Freesound and similar). The repository stores only a manifest of clip IDs, licences and labels, plus a script to download them; no audio is committed.
- **Release requirement:** **recall ≥ 95 %** on sirens, per event, before a release is tagged. Precision is reported and tracked, but it doesn't block a release.
- **Unit tests:** event building (merging, minimum length, hysteresis), timing estimates, fallback selection, and how corrections interact with re-analysis.
- **Integration tests:**
  - a Jellyfin 12.4 container with a small sample library;
  - the injected script tested in the web app with Playwright;
  - Android TV, Android and Swiftfin tested by hand from a checklist.

---

## 11. Plan

| # | Milestone | Done when |
|---|---|---|
| 0 | **Prototype the detector** | A .NET 10 console app downloads and verifies the model and the LiteRT runtime, then runs YAMNet on a siren clip and finds it, on linux-x64 and linux-arm64. If this fails, switch to the ONNX fallback (§4.1) |
| 1 | Plugin skeleton | Builds against 12.4, loads in Jellyfin, `manifest.json` installs it |
| 2 | Detector install | Install button, verified download, native library loading, status page |
| 3 | Analysis | ffmpeg extraction, YAMNet, event building, SQLite, nightly task and analysis on item add |
| 4 | Test set and tuning | Recall ≥ 95 % on the test set |
| 5 | Before-playback alerts | Tag, web badge, poster badge |
| 6 | Playback in the web app | Injected script: warning, lower volume, skip |
| 7 | Playback in native apps | Position estimates, server commands, fallback, volume ownership |
| 8 | Admin pages | Settings, user preferences, review |
| 9 | Hebrew translation and release | Hebrew and right-to-left layout, docs, first public release |

---

## 12. Open risks

| Risk | Mitigation |
|---|---|
| LiteRT may only offer its newer C API, which is less documented, for running the model from .NET | **Resolved for linux-x64 (2026-12-15):** LiteRT 2.4.1 exports only the newer `LiteRt*` C API, and it works from .NET through function pointers (host buffers must be 64-byte aligned). Not yet run on linux-arm64 or Windows |
| The poster badge uses Jellyfin internals that aren't a supported API | Admins can turn it off; test against each Jellyfin release |
| The web page structure the script relies on (`video.htmlvideoplayer`, `index.html`) changes | The script is small and fails gracefully; server commands are the fallback |
| Server-timed alerts are inaccurate at speeds other than 1× | 3 s margins; document the limitation |
| Android TV reports fixed system volume on many TVs (HDMI-CEC, soundbars) | Fall back to skip or warn; document it |
| Google moves or removes the MediaPipe or LiteRT downloads | URLs and hashes are fixed in each release; ship a patch release pointing at new locations; the ONNX fallback can be hosted ourselves |
