#!/usr/bin/env bash
# End-to-end test: start a fresh Jellyfin in Docker, install TzevaAdom, install
# the detector, analyse two clips with a synthetic siren at 25-35 s and check the
# results, the tag, the API, the web-script injection and (optionally) the
# alerts in jellyfin-web.
#
# Env:
#   SOURCE        release (default): install from the published manifest/release, like a user would.
#                 local: build the plugin from this checkout and drop the DLL in.
#   VERSION       release version to install with SOURCE=release (default: newest in the manifest).
#   MANIFEST_URL  plugin repository (default: the manifest on main).
#   JF_IMAGE      Docker image (default jellyfin/jellyfin:12.4).
#   JF_PORT       host port (default 8096).
#   WORKDIR       where config/cache/media go (default: a new temp dir).
#   CA_BUNDLE     extra CA bundle for the container, for TLS-inspecting proxies.
#   BROWSER       1 (default) runs browser.js for warn, volume and skip; 0 skips it.
#   KEEP          1 leaves the container running (login admin / admin); default removes it.
set -uo pipefail

here=$(cd "$(dirname "$0")" && pwd)
repo=$(cd "$here/../.." && pwd)
SOURCE=${SOURCE:-release}
MANIFEST_URL=${MANIFEST_URL:-https://raw.githubusercontent.com/YotamKorah/JellyfinTzevaAdom/main/manifest.json}
JF_IMAGE=${JF_IMAGE:-jellyfin/jellyfin:12.4}
JF_PORT=${JF_PORT:-8096}
WORKDIR=${WORKDIR:-$(mktemp -d)}
BROWSER=${BROWSER:-1}
KEEP=${KEEP:-0}
NAME=tzevaadom-e2e
J=http://localhost:$JF_PORT
GUID=5c1b7f0e3a7d4e579a8c2f6d0b1e7a11
HDR='MediaBrowser Client="tzevaadom-e2e", Device="cli", DeviceId="tzevaadom-e2e", Version="1.0"'
TOKEN=

failures=0
pass() { echo "PASS $*"; }
fail() { echo "FAIL $*"; failures=$((failures + 1)); }
die() { echo "FATAL $*"; docker logs "$NAME" 2>&1 | tail -30; exit 1; }
auth() { echo "$HDR, Token=\"$TOKEN\""; }
jget() { curl -s -H "Authorization: $(auth)" "$J/$1"; }
jpost() { curl -s -o /dev/null -w '%{http_code}' -X POST -H "Authorization: $(auth)" -H 'Content-Type: application/json' -d "${2:-{\}}" "$J/$1"; }
json() { python3 -c "import json,sys; d=json.load(sys.stdin); print($1)"; }
wait_up() { for _ in $(seq 90); do curl -sf "$J/System/Info/Public" >/dev/null && return 0; sleep 2; done; die "server did not come up"; }

cleanup() { [ "$KEEP" = 1 ] && echo "Container $NAME left running on $J (admin / admin), data in $WORKDIR" || docker rm -f "$NAME" >/dev/null 2>&1; }
trap cleanup EXIT

echo "== Work dir: $WORKDIR"
mkdir -p "$WORKDIR"/{config,cache,media}
"$here/make-media.sh" "$WORKDIR/media" >/dev/null || die "could not generate test media"

if [ "$SOURCE" = local ]; then
  echo "== Building plugin from $repo"
  dotnet publish "$repo/src/Jellyfin.Plugin.TzevaAdom" -c Release -o "$WORKDIR/pub" >/dev/null || die "build failed"
  mkdir -p "$WORKDIR/config/plugins/TzevaAdom_local"
  cp "$WORKDIR/pub/Jellyfin.Plugin.TzevaAdom.dll" "$WORKDIR/config/plugins/TzevaAdom_local/"
fi

echo "== Starting $JF_IMAGE"
docker rm -f "$NAME" >/dev/null 2>&1
ca_args=()
[ -n "${CA_BUNDLE:-}" ] && ca_args=(-v "$CA_BUNDLE:/etc/ssl/e2e-ca.crt:ro" -e SSL_CERT_FILE=/etc/ssl/e2e-ca.crt)
docker run -d --name "$NAME" -p "$JF_PORT:8096" "${ca_args[@]}" \
  -v "$WORKDIR/config:/config" -v "$WORKDIR/cache:/cache" -v "$WORKDIR/media:/media" "$JF_IMAGE" >/dev/null || die "docker run failed"
wait_up

echo "== Startup wizard"
# Public info answers before the startup endpoints are ready, so retry the first call.
for _ in $(seq 30); do
  [ "$(jpost Startup/Configuration '{"UICulture":"en-US","MetadataCountryCode":"US","PreferredMetadataLanguage":"en"}')" = 204 ] && break
  sleep 2
done
curl -s "$J/Startup/User" >/dev/null
[ "$(jpost Startup/User '{"Name":"admin","Password":"admin"}')" = 204 ] || die "could not create the admin user"
[ "$(jpost Startup/Complete)" = 204 ] || die "could not complete the startup wizard"
TOKEN=$(curl -s -X POST -H "Authorization: $HDR" -H 'Content-Type: application/json' \
  -d '{"Username":"admin","Pw":"admin"}' "$J/Users/AuthenticateByName" | json 'd["AccessToken"]') || die "login failed"

if [ "$SOURCE" = release ]; then
  echo "== Installing from $MANIFEST_URL"
  curl -s -o /dev/null -X POST -H "Authorization: $(auth)" -H 'Content-Type: application/json' \
    -d "[{\"Name\":\"TzevaAdom\",\"Url\":\"$MANIFEST_URL\",\"Enabled\":true}]" "$J/Repositories"
  pkg=$(jget Packages | json "' '.join(v['version'] for p in d if p['guid'].replace('-','')=='$GUID' for v in p['versions'])")
  [ -n "$pkg" ] || die "TzevaAdom not in the catalog (can the container reach $MANIFEST_URL? see CA_BUNDLE)"
  VERSION=${VERSION:-$(echo "$pkg" | tr ' ' '\n' | sort -V | tail -1)}
  echo "   catalog versions: $pkg; installing $VERSION"
  code=$(jpost "Packages/Installed/TzevaAdom?assemblyGuid=$GUID&version=$VERSION&repositoryUrl=$MANIFEST_URL")
  [ "$code" = 204 ] || die "install request returned $code"
  for _ in $(seq 30); do ls "$WORKDIR"/config/plugins/TzevaAdom_*/Jellyfin.Plugin.TzevaAdom.dll >/dev/null 2>&1 && break; sleep 2; done
  jpost System/Restart >/dev/null; sleep 5; wait_up; sleep 3
fi

echo "== Plugin"
st=$(jget Plugins | json "' '.join(p['Version']+':'+p['Status'] for p in d if p['Name']=='TzevaAdom')")
[[ "$st" == *:Active ]] && pass "plugin loaded ($st)" || fail "plugin not active ($st)"

echo "== Detector install"
code=$(jpost TzevaAdom/Detector/Install)
for _ in $(seq 90); do s=$(jget TzevaAdom/Status); echo "$s" | grep -q '"Installing":false' && break; sleep 2; done
[ "$(echo "$s" | json 'd["Installed"]')" = True ] && pass "detector installed ($(echo "$s" | json 'd["DetectorVersion"]'))" || fail "detector not installed (install returned $code): $s"

echo "== Library and analysis"
curl -s -o /dev/null -X POST -H "Authorization: $(auth)" -H 'Content-Type: application/json' \
  -d '{"LibraryOptions":{"PathInfos":[{"Path":"/media/movies"}]}}' "$J/Library/VirtualFolders?name=Movies&collectionType=movies&refreshLibrary=true"
for _ in $(seq 60); do n=$(jget "Items?IncludeItemTypes=Movie&Recursive=true" | json 'd["TotalRecordCount"]'); [ "$n" = 2 ] && break; sleep 3; done
[ "$n" = 2 ] || die "library scan found $n movies, expected 2"
task=$(jget ScheduledTasks | json "[t['Id'] for t in d if t['Key']=='TzevaAdomDetectSirens'][0]")
jpost "ScheduledTasks/Running/$task" >/dev/null
for _ in $(seq 100); do
  s=$(jget TzevaAdom/Status)
  [ "$(echo "$s" | json 'd["Analysed"]+d["Failed"]')" = 2 ] && [ "$(echo "$s" | json 'd["Queued"]')" = 0 ] && break
  sleep 3
done
echo "$s" | python3 -c '
import json, sys
d = json.load(sys.stdin)
for i in d["Items"]:
    ev = i["Events"]
    # How much of the onset of the synthetic siren scores above threshold depends on the noise and codec.
    ok = i["Status"] == "ok" and len(ev) == 1 and 23 <= ev[0]["Start"] <= 27 and 33 <= ev[0]["End"] <= 37
    desc = ", ".join("%.2f-%.2f s (peak %.2f)" % (e["Start"], e["End"], e["PeakConfidence"]) for e in ev) or "no events"
    print(("PASS" if ok else "FAIL") + " detection " + i["Name"] + ": " + i["Status"] + ", " + desc)
if d["Failed"]: print("FAIL %d item(s) failed analysis" % d["Failed"])
' | tee "$WORKDIR/detection.txt"
[ "$(grep -c '^PASS detection' "$WORKDIR/detection.txt")" = 2 ] || failures=$((failures + 1))

echo "== Tag, API and web injection"
uid=$(jget Users/Me | json 'd["Id"]')
items=$(jget "Users/$uid/Items?IncludeItemTypes=Movie&Recursive=true&Fields=Tags")
tagged=$(echo "$items" | json "sum('⚠ Sirens' in (i.get('Tags') or []) for i in d['Items'])")
[ "$tagged" = 2 ] && pass "both items tagged" || fail "$tagged of 2 items tagged"
mkv_id=$(echo "$items" | json "[i['Id'] for i in d['Items'] if i['Name']=='Siren Test (2026)'][0]")
web_id=$(echo "$items" | json "[i['Id'] for i in d['Items'] if i['Name']=='Siren Web (2026)'][0]")
[ "$(jget "TzevaAdom/Items/$mkv_id/Events" | json 'len(d)')" = 1 ] && pass "events API returns the event" || fail "events API"
code=$(curl -s -o /dev/null -w '%{http_code}' "$J/TzevaAdom/Items/$mkv_id/Events"); [ "$code" = 401 ] && pass "events API needs login" || fail "events API without login returned $code"
code=$(curl -s -o /dev/null -w '%{http_code}' "$J/TzevaAdom/Status"); [ "$code" = 401 ] && pass "status API needs login" || fail "status API without login returned $code"
[ "$(jget TzevaAdom/Me | json 'd["Action"]')" = Warn ] && pass "user preference defaults to Warn" || fail "TzevaAdom/Me"
code=$(curl -s -o /dev/null -w '%{http_code}' "$J/TzevaAdom/web/client.js"); [ "$code" = 200 ] && pass "client.js served" || fail "client.js returned $code"
curl -s "$J/web/index.html" | grep -q 'TzevaAdom/web/client.js' && pass "index.html injected" || fail "index.html not injected"
curl -s -H 'Accept-Encoding: gzip, br' "$J/web/" | grep -aq 'TzevaAdom/web/client.js' && pass "index.html injected when gzip is asked for" || fail "index.html not injected with gzip"

set_action() {
  local cfg
  cfg=$(jget "Plugins/$GUID/Configuration" | python3 -c "
import json, sys
c = json.load(sys.stdin)
c['UserPreferences'] = [{'UserId': '$uid', 'Enabled': True, 'Action': '$1', 'LeadSeconds': 5, 'VolumePercent': 20}]
print(json.dumps(c))")
  jpost "Plugins/$GUID/Configuration" "$cfg" >/dev/null
}

if [ "$BROWSER" = 1 ]; then
  echo "== Browser"
  ev=$(jget "TzevaAdom/Items/$web_id/Events")
  export NODE_PATH=${NODE_PATH:-$(npm root -g)} JF_URL=$J ITEM_ID=$web_id \
    EVENT_START=$(echo "$ev" | json 'd[0]["Start"]') EVENT_END=$(echo "$ev" | json 'd[0]["End"]')
  echo "   event $EVENT_START-$EVENT_END s" 
  for m in warn:Warn volume:LowerVolume skip:Skip; do
    set_action "${m#*:}"
    if node "$here/browser.js" "${m%%:*}" "$WORKDIR/browser-${m%%:*}.png" > "$WORKDIR/browser-${m%%:*}.log" 2>&1; then
      pass "browser ${m%%:*}"
    else
      fail "browser ${m%%:*} (see $WORKDIR/browser-${m%%:*}.log)"; tail -5 "$WORKDIR/browser-${m%%:*}.log"
    fi
  done
  set_action Warn
fi

echo
[ "$failures" = 0 ] && { echo "All checks passed."; exit 0; } || { echo "$failures check(s) failed."; exit 1; }
