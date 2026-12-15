#!/usr/bin/env python3
"""Add a plugin version to the Jellyfin plugin repository manifest.

Usage: update_manifest.py <manifest.json> <version> <zip url> <zip path>
"""
import datetime
import hashlib
import json
import sys

TARGET_ABI = "12.4.0.0"

manifest_path, version, url, zip_path = sys.argv[1:5]
with open(manifest_path, encoding="utf-8") as f:
    manifest = json.load(f)
with open(zip_path, "rb") as f:
    checksum = hashlib.md5(f.read()).hexdigest()

plugin = manifest[0]
plugin["versions"] = [v for v in plugin["versions"] if v["version"] != version]
plugin["versions"].insert(0, {
    "version": version,
    "changelog": f"See https://github.com/YotamKorah/JellyfinTzevaAdom/releases/tag/v{version.rsplit('.', 1)[0]}",
    "targetAbi": TARGET_ABI,
    "sourceUrl": url,
    "checksum": checksum,
    "timestamp": datetime.datetime.now(datetime.timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ"),
})
with open(manifest_path, "w", encoding="utf-8") as f:
    json.dump(manifest, f, indent=2, ensure_ascii=False)
    f.write("\n")
