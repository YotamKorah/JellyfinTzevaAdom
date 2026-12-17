#!/usr/bin/env python3
"""Find, add and download the Freesound clips of the siren test set.

The repository keeps only testset/manifest.json (ids, licences, labels). Audio goes to
testset/.cache/audio/, which is not committed. Needs FREESOUND_API_KEY, read from the
environment or from .env at the repository root (https://freesound.org/apiv2/apply).

  fetch.py search "police siren" [--max-duration 120] [--page 1]
  fetch.py add 123456 --kind siren --subtype police --events 0-12.5,20-31 [--split tune]
  fetch.py add 123456 --kind siren --subtype police --whole
  fetch.py add 654321 --kind trap --subtype car-alarm
  fetch.py fetch            # download every clip that is not in the cache yet
"""

import argparse
import hashlib
import json
import os
import sys
import urllib.error
import urllib.parse
import urllib.request
from pathlib import Path

ROOT = Path(__file__).resolve().parent
REPO = ROOT.parent
MANIFEST = ROOT / "manifest.json"
AUDIO = ROOT / ".cache" / "audio"
API = "https://freesound.org/apiv2/"
KINDS = ("siren", "trap", "bed")
HOLDOUT_SHARE = 3  # out of 10


def api_key():
    key = os.environ.get("FREESOUND_API_KEY")
    env = REPO / ".env"
    if not key and env.exists():
        for line in env.read_text().splitlines():
            name, _, value = line.partition("=")
            if name.strip() == "FREESOUND_API_KEY":
                key = value.strip().strip("'\"")
    if not key:
        sys.exit("FREESOUND_API_KEY is not set (environment or .env).")
    return key


def get(path, **params):
    params["token"] = api_key()
    url = API + path + "?" + urllib.parse.urlencode(params)
    try:
        with urllib.request.urlopen(url, timeout=60) as r:
            return json.load(r)
    except urllib.error.HTTPError as e:
        sys.exit(f"Freesound API {e.code} for {path}: {e.read().decode(errors='replace')[:300]}")


def load_manifest():
    return json.loads(MANIFEST.read_text()) if MANIFEST.exists() else {"items": []}


def save_manifest(m):
    m["items"].sort(key=lambda i: i["id"])
    MANIFEST.write_text(json.dumps(m, indent=2, ensure_ascii=False) + "\n")


def default_split(item_id):
    """Stable split by source recording: about 30 % of recordings go to holdout."""
    return "holdout" if int(hashlib.sha256(item_id.encode()).hexdigest(), 16) % 10 < HOLDOUT_SHARE else "tune"


def parse_events(text):
    events = []
    for part in text.split(","):
        start, _, end = part.partition("-")
        s, e = float(start), float(end)
        if e <= s or s < 0:
            sys.exit(f"Bad event '{part}': use start-end in seconds, end > start >= 0.")
        events.append([s, e])
    return events


def cmd_search(a):
    data = get(
        "search/text/",
        query=a.query,
        filter=f"duration:[1 TO {a.max_duration}]",
        fields="id,name,username,license,duration,tags",
        page_size=a.page_size,
        page=a.page,
    )
    known = {i.get("freesoundId") for i in load_manifest()["items"]}
    print(f"{data['count']} results")
    for s in data["results"]:
        mark = "*" if s["id"] in known else " "
        lic = s["license"].rstrip("/").split("/")[-2:]
        print(f"{mark}{s['id']:>8}  {s['duration']:6.1f}s  {'-'.join(lic):<18} {s['name'][:50]:<50}  {' '.join(s['tags'][:6])}")
    print("(* = already in the manifest)  https://freesound.org/s/<id>/ to listen")


def cmd_add(a):
    s = get(f"sounds/{a.id}/", fields="id,name,username,license,duration,url")
    item_id = f"fs-{s['id']}"
    m = load_manifest()
    if any(i["id"] == item_id for i in m["items"]):
        sys.exit(f"{item_id} is already in the manifest.")
    if a.kind == "siren":
        if a.whole:
            events = [[0.0, round(s["duration"], 2)]]
        elif a.events:
            events = parse_events(a.events)
        else:
            sys.exit("A siren needs --events start-end,... or --whole.")
    else:
        if a.events or a.whole:
            sys.exit(f"A {a.kind} has no events.")
        events = []
    split = a.split or default_split(item_id)
    m["items"].append({
        "id": item_id,
        "kind": a.kind,
        "subtype": a.subtype,
        "split": split,
        "events": events,
        "freesoundId": s["id"],
        "name": s["name"],
        "author": s["username"],
        "license": s["license"],
        "url": s["url"],
        "duration": round(s["duration"], 2),
    })
    save_manifest(m)
    print(f"Added {item_id} ({a.kind}/{a.subtype}, {split}, {len(events)} event(s)).")


def cmd_fetch(_):
    m = load_manifest()
    AUDIO.mkdir(parents=True, exist_ok=True)
    changed = fetched = 0
    for item in m["items"]:
        if "freesoundId" not in item:
            continue
        dest = AUDIO / f"{item['id']}.mp3"
        if not dest.exists():
            s = get(f"sounds/{item['freesoundId']}/", fields="previews")
            tmp = dest.with_suffix(".download")
            with urllib.request.urlopen(s["previews"]["preview-hq-mp3"], timeout=120) as r, open(tmp, "wb") as f:
                f.write(r.read())
            tmp.replace(dest)
            fetched += 1
            print(f"  fetched {item['id']}")
        sha = hashlib.sha256(dest.read_bytes()).hexdigest()
        if "sha256" not in item:
            item["sha256"] = sha
            changed += 1
        elif item["sha256"] != sha:
            print(f"  warning: {item['id']} differs from the pinned sha256; Freesound may have re-encoded the preview")
    if changed:
        save_manifest(m)
    print(f"Fetched {fetched}, pinned {changed} new hash(es), {len(m['items'])} item(s) in the manifest.")


def main():
    p = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    sub = p.add_subparsers(dest="cmd", required=True)
    s = sub.add_parser("search")
    s.add_argument("query")
    s.add_argument("--max-duration", type=float, default=120)
    s.add_argument("--page-size", type=int, default=30)
    s.add_argument("--page", type=int, default=1)
    s.set_defaults(func=cmd_search)
    s = sub.add_parser("add")
    s.add_argument("id", type=int)
    s.add_argument("--kind", choices=KINDS, required=True)
    s.add_argument("--subtype", required=True)
    s.add_argument("--split", choices=("tune", "holdout"))
    s.add_argument("--events", help="siren segments: start-end,start-end (seconds)")
    s.add_argument("--whole", action="store_true", help="the siren lasts the whole clip")
    s.set_defaults(func=cmd_add)
    s = sub.add_parser("fetch")
    s.set_defaults(func=cmd_fetch)
    a = p.parse_args()
    a.func(a)


if __name__ == "__main__":
    main()
