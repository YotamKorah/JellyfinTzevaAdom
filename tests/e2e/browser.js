// Plays the "Siren Web" clip in jellyfin-web with headless Chromium and checks
// that the injected TzevaAdom script reacts to the detected siren event. The
// "badge" mode instead checks the siren badge on the item's details page.
//
//   node browser.js <badge|warn|volume|skip> [screenshot.png]
//
// Env: JF_URL (default http://localhost:8096), JF_USER / JF_PASS (admin / admin),
//      ITEM_ID, EVENT_START, EVENT_END (required: the item and the event the server detected, in seconds).
// Exits non-zero if the expected behaviour is not seen.
const { chromium } = require('playwright');

const mode = process.argv[2];
const shot = process.argv[3];
const url = process.env.JF_URL || 'http://localhost:8096';
const itemId = process.env.ITEM_ID;
const start = parseFloat(process.env.EVENT_START);
const end = parseFloat(process.env.EVENT_END);
if (!['badge', 'warn', 'volume', 'skip'].includes(mode) || !itemId || !(end > start)) {
  console.error('usage: ITEM_ID=<id> EVENT_START=<s> EVENT_END=<s> node browser.js <badge|warn|volume|skip> [screenshot.png]');
  process.exit(2);
}

(async () => {
  const browser = await chromium.launch({ args: ['--autoplay-policy=no-user-gesture-required'] });
  const page = await browser.newPage({ viewport: { width: 1280, height: 720 } });
  page.on('pageerror', e => console.log('pageerror:', e.message));

  await page.goto(`${url}/web/`);
  await page.waitForSelector('#txtManualName', { timeout: 30000 })
    .catch(async () => { await page.click('text=Manual Login').catch(() => {}); });
  await page.fill('#txtManualName', process.env.JF_USER || 'admin');
  await page.fill('#txtManualPassword', process.env.JF_PASS || 'admin');
  await page.keyboard.press('Enter');
  await page.waitForTimeout(4000);
  const loaded = await page.evaluate(() => !!window.__tzevaAdom);
  console.log('script loaded:', loaded);

  await page.goto(`${url}/web/#/details?id=${itemId}`);
  await page.waitForSelector('.btnPlay:not(.hide)', { timeout: 20000 });

  if (mode === 'badge') {
    const text = await page.waitForSelector('.itemDetailPage:not(.hide) .tzevaAdomBadge', { timeout: 15000 })
      .then(b => b.textContent()).catch(() => null);
    console.log('badge:', text);
    if (shot) await page.screenshot({ path: shot });
    await browser.close();
    // The badge lists the start of each event as m:ss.
    const want = `⚠ 1 siren: 0:${String(Math.floor(start)).padStart(2, '0')}`;
    if (text !== want) {
      console.log(`FAIL browser badge: expected "${want}", got ${JSON.stringify(text)}`);
      process.exit(1);
    }
    console.log('PASS browser badge');
    return;
  }
  await page.click('.btnPlay:not(.hide)');
  await page.waitForSelector('video.htmlvideoplayer', { timeout: 20000 });
  await page.waitForFunction(() => {
    const v = document.querySelector('video.htmlvideoplayer');
    return v && v.currentTime > 1;
  }, null, { timeout: 30000 });
  await page.evaluate(t => { document.querySelector('video.htmlvideoplayer').currentTime = t; }, Math.max(0, start - 8));

  const samples = [];
  let shotTaken = false;
  for (let i = 0; i < 80; i++) {
    const s = await page.evaluate(() => {
      const v = document.querySelector('video.htmlvideoplayer');
      const box = [...document.querySelectorAll('div[role=alert]')].find(d => d.style.display !== 'none');
      return { t: v ? +v.currentTime.toFixed(1) : null, vol: v ? +v.volume.toFixed(2) : null, msg: box ? box.textContent : null };
    });
    samples.push(s);
    console.log(JSON.stringify(s));
    if (shot && s.msg && !shotTaken) { await page.screenshot({ path: shot }); shotTaken = true; }
    if (s.t > end + 3) break;
    await page.waitForTimeout(500);
  }
  await browser.close();

  const fail = [];
  if (!loaded) fail.push('client script not loaded');
  // Leave half a second of slack at each edge for the 200 ms poll and the 0.5 s sampling here.
  const before = samples.filter(s => s.t >= start - 5 && s.t < start - 0.5);
  const during = samples.filter(s => s.t >= start + 0.5 && s.t < end - 0.5);
  const after = samples.filter(s => s.t >= end + 2);
  if (mode === 'warn') {
    if (!before.some(s => /^Siren in [1-5] s$/.test(s.msg || ''))) fail.push('no "Siren in N s" countdown before the event');
    if (!during.length || !during.every(s => s.msg === 'Siren now')) fail.push('"Siren now" not shown throughout the event');
    if (after.some(s => s.msg)) fail.push('alert still shown after the siren');
  } else if (mode === 'volume') {
    if (!during.length || !during.every(s => s.vol <= 0.25)) fail.push('volume not lowered to ~20% during the siren');
    if (!after.length || !after.every(s => s.vol >= 0.95)) fail.push('volume not restored after the siren');
  } else if (mode === 'skip') {
    if (during.length) fail.push(`playback was inside the siren (${during.map(s => s.t).join(', ')})`);
    if (!samples.some(s => s.msg === 'Siren skipped')) fail.push('"Siren skipped" notice not shown');
    if (!after.length) fail.push('playback did not continue past the siren');
  }

  if (fail.length) {
    console.log(`FAIL browser ${mode}: ${fail.join('; ')}`);
    process.exit(1);
  }
  console.log(`PASS browser ${mode}`);
})().catch(e => { console.error(e); process.exit(1); });
