# End-to-end test

`run.sh` checks the whole plugin against a real Jellyfin running in Docker. It:

1. generates two 60 s clips with a synthetic siren at 25–35 s (`make-media.sh`): an H.264/AAC `.mkv` and a VP9/Opus `.webm` that headless Chromium can play;
2. starts a fresh Jellyfin container and runs its startup wizard (user `admin`, password `admin`);
3. installs TzevaAdom, from the published plugin repository by default, or from this checkout with `SOURCE=local`;
4. installs the detector from the admin API;
5. adds a movie library, runs the *Detect sirens* task, and checks that both clips have one siren event, around 25–35 s;
6. checks the tag, the events and status APIs with and without a login, and that the web-app script is served and injected into `index.html`;
7. plays the `.webm` in jellyfin-web with Playwright, once per action: **Warn** (countdown, then "Siren now"), **LowerVolume** (volume at 20 % during the event, restored after it) and **Skip** (jumps past the event and shows "Siren skipped").

It prints `PASS` or `FAIL` for each check and exits non-zero if any check fails.

## Requirements

- Docker
- ffmpeg with libx264, libvpx-vp9 and libopus
- Python 3 and curl
- Node.js with Playwright and Chromium, for step 7 (`BROWSER=0` skips it)
- .NET 10 SDK, for `SOURCE=local` only

## Running

```bash
tests/e2e/run.sh
```

```bash
SOURCE=local tests/e2e/run.sh
```

```bash
KEEP=1 WORKDIR=/tmp/tzevaadom-e2e tests/e2e/run.sh
```

| Variable | Default | Meaning |
|---|---|---|
| `SOURCE` | `release` | `release` installs from the plugin repository, as a user would; `local` builds this checkout and copies in the DLL. |
| `VERSION` | newest | Release version to install with `SOURCE=release`, such as `0.1.0.0`. |
| `MANIFEST_URL` | `manifest.json` on `main` | Plugin repository to install from. |
| `JF_IMAGE` | `jellyfin/jellyfin:12.4` | Docker image. |
| `JF_PORT` | `8096` | Host port. |
| `WORKDIR` | a new temp dir | Holds the container's config, cache and media, the browser logs and screenshots. |
| `CA_BUNDLE` | none | Extra CA bundle for the container, needed behind a TLS-inspecting proxy. |
| `BROWSER` | `1` | `0` skips the Playwright checks. |
| `KEEP` | `0` | `1` leaves the container (`tzevaadom-e2e`) running afterwards. |

## Notes

- The detector scores the synthetic siren unevenly within each sweep, so the detected start varies by a second or two with the noise and the codec (about 24.5 s for the `.mkv` and 26.4 s for the `.webm`). The detection check accepts a start of 23–27 s and an end of 33–37 s, and the browser checks use the event the server actually reports.
- jellyfin-web tries to load the Chromecast SDK from `www.gstatic.com`. If that host is blocked the browser checks still pass.
