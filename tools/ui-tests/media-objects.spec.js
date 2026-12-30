// The Now playing widget's looks from media-looks.css: objects around the cover.
const { test, expect } = require('@playwright/test');

const LOOKS = ['vinyl', 'ring', 'cassette'];
async function open(page, look, w = 6, h = 3, { display = {}, options = {}, dir = '' } = {}) {
  await page.setViewportSize({ width: 900, height: 420 });
  await page.goto('/panel/style.css');
  await page.evaluate((config) => { localStorage.clear(); localStorage.setItem('pb-demo-config', JSON.stringify(config)); }, {
    night: { enabled: false }, rules: [], display: { idleReturnSec: 0, ...display },
    pages: [{ id: 'p', title: 'P', enabled: true, widgets: [{ id: 'w0', type: 'media', x: 0, y: 0, w, h, options: { look, ...options } }] },
      { id: 'q', title: 'Q', enabled: true, widgets: [{ id: 'n', type: 'note', x: 0, y: 0, w: 4, h: 3, options: { text: 'N' } }] }] });
  await page.goto('/panel/');
  await expect(page.locator('[data-wid="w0"] .m-title')).toHaveText('Midnight Circuit');
  if (dir) await page.evaluate((d) => { document.documentElement.dir = d; }, dir);
  return page.locator('[data-wid="w0"]');
}

for (const look of LOOKS) for (const dir of ['ltr', 'rtl']) test(`${look}, ${dir}: title, buttons and cover are inside the card and apart, at every size`, async ({ page }) => {
  test.slow();
  for (const [w, h] of [[4, 2], [6, 2], [6, 3], [3, 3], [3, 6], [12, 6], [4, 6]]) {
    const card = await open(page, look, w, h, { dir });
    const wrong = await card.evaluate((el) => {
      const room = el.getBoundingClientRect(), rect = (e) => e.getBoundingClientRect(), out = [];
      const range = document.createRange(); range.selectNodeContents(el.querySelector('.m-title'));
      const parts = { play: rect(el.querySelector('[data-media=playpause]')), next: rect(el.querySelector('[data-media=next]')) };
      if (el.querySelector('.m-top').offsetWidth) { parts.title = range.getBoundingClientRect(); parts.artist = rect(el.querySelector('.m-artist')); } // a very low card is buttons only, whatever the look
      const art = el.querySelector('.art-wrap');
      if (art.offsetWidth) parts.cover = rect(art);
      if (el.querySelector('.m-progress').offsetWidth) parts.bar = rect(el.querySelector('.bar'));
      for (const [name, r] of Object.entries(parts)) if (!r.width || r.left < room.left - 1 || r.right > room.right + 1 || r.top < room.top - 1 || r.bottom > room.bottom + 1) out.push(name + ' outside');
      const names = Object.keys(parts);
      for (const a of names) for (const b of names) if (a < b && parts[a].left < parts[b].right - 1 && parts[a].right > parts[b].left + 1 && parts[a].top < parts[b].bottom - 1 && parts[a].bottom > parts[b].top + 1) out.push(`${a} over ${b}`);
      return out;
    });
    expect(wrong, `${w} by ${h}`).toEqual([]);
  }
});

const running = (card, part) => card.locator(part).first().evaluate((el) => getComputedStyle(el).animationPlayState + ' ' + getComputedStyle(el).animationName);
for (const [look, part] of [['vinyl', '.art'], ['cassette', '.m-tape i']]) test(`${look}: it turns only while the song plays and the page is in view`, async ({ page }) => {
  const card = await open(page, look);
  await expect(card).toHaveClass(/\bplaying\b/);
  await expect.poll(() => running(card, part)).toBe('running media-turn');
  await page.evaluate(async () => { (await import('/panel/main.js')).goPage(1, true); });
  await expect.poll(() => running(card, part)).toBe('paused media-turn');
  await page.evaluate(async () => { (await import('/panel/main.js')).goPage(0, true); });
  await expect.poll(() => running(card, part)).toBe('running media-turn');
  await card.evaluate((el) => el.classList.remove('playing'));
  expect(await running(card, part)).toBe('paused media-turn');
  await page.emulateMedia({ reducedMotion: 'reduce' });
  expect(await running(card, part)).toContain('none');
});

test('ring: it shows how far the song is', async ({ page }) => {
  const card = await open(page, 'ring');
  await expect.poll(() => card.evaluate((el) => {
    const at = Number(el.querySelector('.art-wrap').style.getPropertyValue('--at')), bar = parseFloat(el.querySelector('.fill').style.width) / 100;
    return at > 0 && Math.abs(at - bar) < 0.004;
  })).toBe(true);
});

for (const look of ['vinyl', 'ring', 'cassette']) test(`${look}: a card too small for the object looks as in Classic, and gets it back when it grows`, async ({ page }) => {
  const layout = (card) => card.evaluate((el) => { const a = el.querySelector('.art-wrap').getBoundingClientRect(), s = getComputedStyle(el.querySelector('.art-wrap')); return [a.x, a.y, a.width, a.height, s.borderRadius].join(' '); });
  const classic = await layout(await open(page, 'classic', 3, 2));
  const card = await open(page, look, 3, 2);
  await expect(card).not.toHaveClass(/media-look-/);
  expect(await layout(card)).toBe(classic);
  await expect(card.locator('.m-tape')).toBeHidden();
  // the same card grows and shrinks, as when the phone is turned
  const same = await card.elementHandle(), wears = () => same.evaluate((el, name) => el.isConnected && el.classList.contains(name), 'media-look-' + look);
  await same.evaluate((el) => { el.style.width = '440px'; el.style.height = '200px'; });
  await expect.poll(wears).toBe(true);
  await same.evaluate((el) => { el.style.width = el.style.height = ''; });
  await expect.poll(wears).toBe(false);
  expect(await layout(card)).toBe(classic);
});

for (const look of ['ring', 'cassette']) test(`${look}: neither empty nor full when the player tells no position`, async ({ page }) => {
  const card = await open(page, look);
  await expect(card).not.toHaveClass(/no-position/);
  const live = (extra) => page.evaluate(async (extra) => {
    const m = await import('/panel/main.js');
    m.applyState({ ...m.D.state, ts: Date.now() + 500, media: { ...m.D.state.media, durMs: 0, posMs: 0, ...extra } });
  }, extra);
  for (const extra of [{ app: 'Browser' }, { app: 'Internet Radio' }]) {
    await live(extra);
    await expect(card).toHaveClass(/no-position/);
    expect(await card.locator('.art-wrap').evaluate((el) => el.style.getPropertyValue('--at'))).toBe('.5');
  }
  await live({ durMs: 200000, posMs: 50000 });
  await expect(card).not.toHaveClass(/no-position/);
});

for (const theme of ['default', 'white', 'instrument', 'terminal', 'neumorphism', 'depth', 'liquid-glass', 'tiles']) test(`the objects keep their shape in the theme: ${theme}`, async ({ page }) => {
  const read = (card, pseudo) => card.locator('.art-wrap').evaluate((el, pseudo) => {
    const s = getComputedStyle(el, pseudo), box = el.getBoundingClientRect();
    return { radius: s.borderRadius, border: s.borderTopWidth, blend: s.mixBlendMode, image: s.backgroundImage, top: parseFloat(s.top) / box.height };
  }, pseudo);
  const vinyl = await open(page, 'vinyl', 6, 3, { display: { theme } });
  await expect(vinyl).toHaveClass(/media-look-vinyl/); // the look goes on once the card has been measured
  expect(await read(vinyl)).toMatchObject({ radius: '50%', border: '0px' });
  const grooves = await read(vinyl, '::after');
  expect(grooves).toMatchObject({ blend: 'normal', top: 0 });
  expect(grooves.image).toContain('repeating-radial-gradient');
  const ring = await open(page, 'ring', 6, 3, { display: { theme } });
  await expect(ring).toHaveClass(/media-look-ring/);
  expect(await read(ring)).toMatchObject({ radius: '50%', border: '0px' });
  const cassette = await open(page, 'cassette', 6, 3, { display: { theme } });
  await expect(cassette).toHaveClass(/media-look-cassette/);
  expect(await read(cassette)).toMatchObject({ radius: '8px', border: '0px' });
  const foot = await read(cassette, '::after');
  expect(foot.blend).toBe('normal');
  expect(foot.top).toBeGreaterThan(0.7);
});
