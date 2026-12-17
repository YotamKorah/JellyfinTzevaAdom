# Siren test set

A labelled set of audio clips for measuring the detector (specification §10). The release requirement is **recall ≥ 95 %** on siren events. Precision and false alarms are reported but don't block a release.

No audio is committed. `manifest.json` lists each clip's source, licence and labels. Audio, detector files and scores go in `.cache/`, which git ignores.

## Files

| File | What it is |
|---|---|
| `manifest.json` | Committed clips: Freesound id, author, licence, kind, labels, split, pinned SHA-256 |
| `fetch.py` | Searches Freesound, adds clips to the manifest, downloads them to `.cache/audio/` |
| `private.json` | Optional, gitignored: your own labelled excerpts, with absolute `file` paths |
| `.cache/` | Audio, detector, cached scores (gitignored) |

## Item fields

```json
{
  "id": "fs-813503",
  "kind": "siren",
  "subtype": "civil-defense",
  "split": "tune",
  "events": [[0.0, 109.6]],
  "file": "optional/path.flac"
}
```

- `kind`:
  - `siren`: has one or more siren `events`;
  - `trap`: sounds that might be mistaken for sirens, no events. This includes emergency-vehicle sirens (police, ambulance, fire engine): the plugin warns about air-raid style sirens only;
  - `bed`: music, dialogue or crowd audio for mixing, no events;
  - `mix`: generated mixtures.
- `subtype`: free text used to group results, e.g. `air-raid`, `israeli-alert`, `police`, `fire-engine`, `car-alarm`.
- `events`: `[start, end]` in seconds. Recall is counted per event: an event is found if any detection overlaps it.
- `split`:
  - `tune`: used to choose settings;
  - `holdout`: used once, to report the final numbers.

  The split is per source recording. `fetch.py add` assigns about 30 % to `holdout` from a hash of the id, unless `--split` is given. Mixes take the split of their siren.
- `knownMiss`: `true` on a siren the detector is known not to catch, such as the spoken "Tzeva Adom" announcement. Its events are reported under "Known misses" and left out of recall. Set it by hand in the manifest.
- `file`: relative to the file that lists the item. If left out, the audio is `.cache/audio/<id>.*`.

## Adding Freesound clips

Needs `FREESOUND_API_KEY` in the environment or in `.env` at the repository root (https://freesound.org/apiv2/apply).

```bash
testset/fetch.py search "police siren"
# listen at https://freesound.org/s/<id>/, note where the siren is
testset/fetch.py add 123456 --kind siren --subtype air-raid --events 3.5-41,52-60
testset/fetch.py add 813503 --kind siren --subtype air-raid --whole
testset/fetch.py add 654321 --kind trap --subtype car-alarm
testset/fetch.py fetch
```

`fetch` downloads the high-quality MP3 preview, which needs only the API key and no OAuth2. It pins the file's SHA-256 in the manifest the first time, and warns if a later download differs.

## Scoring and evaluation

`tools/SirenEval` runs the plugin's own decoding, windowing, YAMNet and event-building code:

```bash
dotnet run --project tools/SirenEval -- score            # slow; only re-scores new or changed audio
dotnet run --project tools/SirenEval -- eval --details   # recall, precision, false alarms, misses
dotnet run --project tools/SirenEval -- sweep            # thresholds 0.05-0.90, highest that keeps recall >= 0.97
dotnet run --project tools/SirenEval -- eval --split holdout --threshold 0.30
dotnet run --project tools/SirenEval -- sweep --classes 390,391   # try a different set of siren classes
```

`score` downloads the pinned model and runtime into `.cache/detector/` and checks their hashes. Scores are cached per detector version in `.cache/scores/<version>/`. They keep classes 316–319, 382, 390 and 391 whatever the plugin uses, so `--classes` can try other sets without re-scoring.

Re-run `score` only when the audio, the model, the LiteRT runtime, the decoding or the siren classes change. Re-run `eval` and `sweep`, which take seconds, when the threshold or event-building settings change.
