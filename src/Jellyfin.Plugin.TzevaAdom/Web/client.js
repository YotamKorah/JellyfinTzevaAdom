/* JellyfinTzevaAdom web client: shows a badge with the siren times on item pages, warns before
 * sirens during playback, and optionally lowers the volume or skips them.
 * Loaded into jellyfin-web by the plugin. Fails quietly if the page structure changes. */
(function () {
    'use strict';
    if (window.__tzevaAdom) { return; }
    window.__tzevaAdom = true;

    var FADE = 0.5, PAD = 1.0;
    var he = /^he/i.test(document.documentElement.lang || navigator.language || '');
    var T = he
        ? { soon: function (s) { return 'צבע אדום: סירנה בעוד ' + s + ' שניות'; }, now: 'צבע אדום: סירנה כעת', skipped: 'צבע אדום: סירנה דולגה', lowered: 'צבע אדום: עוצמת הקול הונמכה',
            count: function (n) { return n === 1 ? '⚠ סירנה אחת: ' : '⚠ ' + n + ' סירנות: '; } }
        : { soon: function (s) { return 'Siren in ' + s + ' s'; }, now: 'Siren now', skipped: 'Siren skipped', lowered: 'Siren: volume lowered',
            count: function (n) { return '⚠ ' + n + (n === 1 ? ' siren: ' : ' sirens: '); } };

    var pref = null, prefFor = null;
    var itemId = null, events = [], eventsFor = null;
    var offset = 0;           // reported position - video.currentTime (non-zero for transcoded streams)
    var handled = {};         // event index -> true once skipped, so a viewer seeking back is not skipped again
    var flash = null, flashUntil = 0; // a short notice that outlives the tick it was raised in
    var duck = null;          // { video, before, set } while the volume is lowered

    function api() { return window.ApiClient; }

    function patch(client) {
        if (!client || client.__tzevaAdom || typeof client.reportPlaybackProgress !== 'function') { return; }
        client.__tzevaAdom = true;
        ['reportPlaybackStart', 'reportPlaybackProgress'].forEach(function (fn) {
            var orig = client[fn];
            client[fn] = function (opts) {
                try { onReport(opts); } catch (e) { /* never break playback reporting */ }
                return orig.apply(this, arguments);
            };
        });
        client.reportPlaybackStopped = (function (orig) {
            return function () { reset(); return orig.apply(this, arguments); };
        })(client.reportPlaybackStopped);
    }

    function onReport(opts) {
        if (!opts || !opts.ItemId) { return; }
        var v = video();
        if (opts.ItemId !== itemId) { reset(); itemId = opts.ItemId; loadEvents(itemId); }
        if (v && typeof opts.PositionTicks === 'number') { offset = opts.PositionTicks / 1e7 - v.currentTime; }
    }

    function reset() {
        restoreVolume();
        itemId = null; events = []; eventsFor = null; handled = {}; offset = 0; hide();
    }

    function loadEvents(id) {
        var c = api();
        if (!c) { return; }
        loadPref(c);
        c.getJSON(c.getUrl('TzevaAdom/Items/' + id + '/Events')).then(function (ev) {
            if (itemId === id) { events = ev || []; eventsFor = id; }
        }, function () { events = []; });
    }

    function loadPref(c) {
        var userId = c.getCurrentUserId && c.getCurrentUserId();
        if (userId && userId !== prefFor) {
            prefFor = userId;
            c.getJSON(c.getUrl('TzevaAdom/Me')).then(function (p) { pref = p; }, function () { pref = null; });
        }
    }

    function video() { return document.querySelector('video.htmlvideoplayer'); }

    /* Badge on the item details page: "⚠ 3 sirens: 12:04, 47:30, 1:02:10". */
    var badgeEvents = {};     // item id -> { at, events } (events null while loading)
    var BADGE_TTL = 60000;

    function clock(sec) {
        sec = Math.floor(sec);
        var h = Math.floor(sec / 3600), m = Math.floor(sec % 3600 / 60), s = sec % 60;
        return (h ? h + ':' + (m < 10 ? '0' : '') : '') + m + ':' + (s < 10 ? '0' : '') + s;
    }

    function detailsItemId() {
        var m = /^#!?\/details\?(?:[^#]*&)?id=([0-9a-fA-F-]{32,36})/.exec(location.hash || '');
        return m ? m[1].replace(/-/g, '').toLowerCase() : null;
    }

    function removeBadges(except) {
        var old = document.querySelectorAll('.tzevaAdomBadge');
        for (var i = 0; i < old.length; i++) { if (old[i] !== except) { old[i].parentNode.removeChild(old[i]); } }
    }

    function makeBadge(id, events) {
        var b = document.createElement('div');
        b.className = 'tzevaAdomBadge';
        b.setAttribute('data-item', id);
        b.setAttribute('dir', he ? 'rtl' : 'ltr');
        b.style.cssText = 'display:inline-block;margin:0 0 .6em;padding:.3em .7em;border-radius:.3em;' +
            'background:rgba(180,0,0,.88);color:#fff;font-weight:600';
        b.appendChild(document.createTextNode(T.count(events.length)));
        for (var i = 0; i < events.length; i++) {
            if (i) { b.appendChild(document.createTextNode(', ')); }
            var t = document.createElement('bdi');
            t.setAttribute('dir', 'ltr');
            t.textContent = clock(events[i].Start);
            b.appendChild(t);
        }
        return b;
    }

    function badgeTick() {
        var c = api(), id = detailsItemId();
        var page = id && document.querySelector('.itemDetailPage:not(.hide)');
        if (!c || !page) { removeBadges(null); return; }
        loadPref(c);
        if (pref && pref.Enabled === false) { removeBadges(null); return; }
        var entry = badgeEvents[id];
        if (!entry || (entry.events && Date.now() - entry.at > BADGE_TTL)) {
            entry = badgeEvents[id] = { at: Date.now(), events: entry ? entry.events : null };
            c.getJSON(c.getUrl('TzevaAdom/Items/' + id + '/Events')).then(function (ev) {
                badgeEvents[id] = { at: Date.now(), events: ev || [] };
            }, function () { badgeEvents[id] = { at: Date.now(), events: [] }; });
        }
        var host = page.querySelector('.infoWrapper');
        if (!host || !entry.events || !entry.events.length) { removeBadges(null); return; }
        var current = host.querySelector('.tzevaAdomBadge');
        if (current && current.getAttribute('data-item') === id && current.getAttribute('data-count') === String(entry.events.length)) { removeBadges(current); return; }
        var badge = makeBadge(id, entry.events);
        badge.setAttribute('data-count', String(entry.events.length));
        var after = host.querySelector('.itemMiscInfo-secondary') || host.querySelector('.itemMiscInfo-primary') || host.querySelector('.nameContainer');
        if (after && after.parentNode === host) { host.insertBefore(badge, after.nextSibling); } else { host.appendChild(badge); }
        removeBadges(badge);
    }

    var box = null;
    function show(text) {
        if (!box) {
            box = document.createElement('div');
            box.setAttribute('dir', he ? 'rtl' : 'ltr');
            box.setAttribute('role', 'alert');
            box.style.cssText = 'position:fixed;top:12%;left:50%;transform:translateX(-50%);z-index:100000;' +
                'background:rgba(180,0,0,.88);color:#fff;font:600 1.4em/1.3 sans-serif;padding:.5em 1em;border-radius:.4em;' +
                'pointer-events:none;box-shadow:0 2px 12px rgba(0,0,0,.5)';
            document.body.appendChild(box);
        }
        if (box.textContent !== text) { box.textContent = text; }
        box.style.display = 'block';
    }
    function hide() { if (box) { box.style.display = 'none'; } }

    function setVolume(v, value) { duck.set = Math.max(0, Math.min(1, value)); v.volume = duck.set; }

    function restoreVolume() {
        if (!duck) { return; }
        // Only restore if the viewer has not changed the volume meanwhile.
        if (Math.abs(duck.video.volume - duck.set) < 0.005) { duck.video.volume = duck.before; }
        duck = null;
    }

    function tick() {
        patch(api());
        try { badgeTick(); } catch (e) { /* the badge is optional; never stop the playback alerts */ }
        var v = video();
        if (!v || !pref || !pref.Enabled || eventsFor !== itemId || !events.length) {
            if (!v && itemId) { reset(); }
            return;
        }
        var t = v.currentTime + offset;
        var msg = null, inLowered = false;
        for (var i = 0; i < events.length; i++) {
            var e = events[i];
            if (t >= e.Start - pref.LeadSeconds && t < e.Start) {
                msg = T.soon(Math.ceil(e.Start - t));
            } else if (t >= e.Start && t < e.End) {
                msg = T.now;
            }
            if (pref.Action === 'Skip' && t >= e.Start - 0.25 && t < e.End && !handled[i]) {
                handled[i] = true;
                v.currentTime = e.End + 0.5 - offset;
                flash = T.skipped; flashUntil = Date.now() + 2500;
            } else if (pref.Action === 'LowerVolume' && t >= e.Start - PAD - FADE && t < e.End + PAD + FADE) {
                inLowered = true;
                if (!duck) { duck = { video: v, before: v.volume, set: v.volume }; }
                var target = duck.before * pref.VolumePercent / 100;
                var k = 1; // 0 = full volume, 1 = fully lowered
                if (t < e.Start - PAD) { k = (t - (e.Start - PAD - FADE)) / FADE; }
                else if (t > e.End + PAD) { k = 1 - (t - (e.End + PAD)) / FADE; }
                k = Math.max(0, Math.min(1, k));
                if (Math.abs(v.volume - duck.set) > 0.005) { duck.before = v.volume; duck = null; inLowered = false; handled[i] = true; continue; }
                if (!handled[i]) { setVolume(v, duck.before + (target - duck.before) * k); }
                if (t >= e.Start && t < e.End) { msg = T.lowered; }
            }
        }
        if (!inLowered) { restoreVolume(); }
        if (!msg && Date.now() < flashUntil) { msg = flash; }
        if (msg) { show(msg); } else { hide(); }
    }

    setInterval(tick, 200);
})();
