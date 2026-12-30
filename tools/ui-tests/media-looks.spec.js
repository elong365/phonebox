// The Now playing widget's Look: the cover behind everything, or all in one row.
const { test, expect } = require('@playwright/test');

async function open(page, widgets, display = {}, dir = '') {
  await page.setViewportSize({ width: 900, height: 420 });
  await page.goto('/panel/style.css');
  await page.evaluate(([widgets, display]) => localStorage.setItem('pb-demo-config', JSON.stringify({ night: { enabled: false }, rules: [],
    display: { idleReturnSec: 0, ...display }, pages: [{ id: 'p', title: 'P', enabled: true, widgets }] })), [widgets, display]);
  await page.goto('/panel/');
  await expect(page.locator('[data-wid="w0"] .m-title')).toHaveText('Midnight Circuit');
  if (dir) await page.evaluate((d) => { document.documentElement.dir = d; }, dir);
}
const player = (look, w, h, more = {}) => ({ id: 'w0', type: 'media', x: 0, y: 0, w, h, options: { look, ...more } });

for (const look of ['cover', 'row']) for (const dir of ['ltr', 'rtl']) for (const [w, h] of [[4, 2], [6, 2], [5, 4], [12, 6]]) {
  test(`${look}, ${dir}, ${w} by ${h}: title and buttons are inside the card and apart`, async ({ page }) => {
    await open(page, [player(look, w, h)], {}, dir);
    const found = await page.locator('[data-wid="w0"]').evaluate((el) => {
      const room = el.getBoundingClientRect(), box = (s) => el.querySelector(s).getBoundingClientRect();
      const parts = ['.m-title', '.m-artist', '[data-media=playpause]', '[data-media=next]'];
      const out = parts.filter((s) => { const r = box(s); return !r.width || r.left < room.left - 1 || r.right > room.right + 1 || r.top < room.top - 1 || r.bottom > room.bottom + 1; });
      const range = document.createRange(); range.selectNodeContents(el.querySelector('.m-title'));
      const [a, clip, b] = [range.getBoundingClientRect(), box('.m-title'), box('[data-media=playpause]')];
      const left = Math.max(a.left, clip.left), right = Math.min(a.right, clip.right);
      return { out, over: left < b.right && right > b.left && clip.top < b.bottom && clip.bottom > b.top };
    });
    expect(found).toEqual({ out: [], over: false });
  });
}

for (const look of ['cover', 'row']) for (const width of [330, 400, 520]) {
  test(`${look}, ${width} px wide: a long name ends before the largest buttons`, async ({ page }) => {
    await open(page, [player(look, 6, 2, { buttonSize: 'xlarge' })]);
    await page.locator('[data-wid="w0"]').evaluate((el, width) => { el.style.width = width + 'px'; el.style.height = '162px'; }, width);
    const apart = await page.locator('[data-wid="w0"]').evaluate((el) => {
      el.querySelector('.m-title').textContent = el.querySelector('.m-artist').textContent = 'A very long name that does not end where the card does';
      const box = (s) => el.querySelector(s).getBoundingClientRect(), first = [...el.querySelectorAll('[data-media]')].find((b) => b.offsetWidth);
      return { gap: first.getBoundingClientRect().left - Math.max(box('.m-title').right, box('.m-artist').right), room: box('.m-title').width };
    });
    expect(apart.gap).toBeGreaterThanOrEqual(0);
    expect(apart.room).toBeGreaterThan(60);
  });
}

test('row: a narrow card gives up the cover before a button', async ({ page }) => {
  await open(page, [player('row', 4, 2)]);
  const card = page.locator('[data-wid="w0"]');
  await card.evaluate((el) => { el.style.width = '310px'; });
  await expect(card.locator('.art-wrap')).toBeHidden();
  await expect(card.locator('[data-media=prev]')).toBeVisible();
});

for (const theme of ['default', 'amoled', 'midnight', 'warm', 'graphite', 'white', 'instrument', 'terminal', 'neumorphism', 'depth', 'liquid-glass', 'umber', 'slate', 'paper']) test(`cover: small text stays readable on a white cover: ${theme}`, async ({ page }) => {
  await open(page, [player('cover', 6, 4)], { theme });
  const ratio = await page.locator('[data-wid="w0"]').evaluate((el) => {
    const lin = (v) => { v /= 255; return v <= 0.04045 ? v / 12.92 : ((v + 0.055) / 1.055) ** 2.4; };
    const lum = (c) => { const [r, g, b] = c.match(/[\d.]+/g).map(Number); return 0.2126 * lin(r) + 0.7152 * lin(g) + 0.0722 * lin(b); };
    const over = getComputedStyle(el.querySelector('.art-wrap'), '::after');
    if (over.mixBlendMode !== 'normal') return 0;
    const shade = Math.min(...[...over.backgroundImage.matchAll(/rgba\(0, 0, 0, ([\d.]+)\)/g)].map((m) => +m[1]));
    const ground = lin(255 * (1 - shade));
    return Math.min(...['.m-app', '.m-title', '.m-artist', '.m-dur'].map((s) => (lum(getComputedStyle(el.querySelector(s)).color) + 0.05) / (ground + 0.05)));
  });
  expect(ratio).toBeGreaterThanOrEqual(4.5);
});

test('on an e-ink screen the cover is left out, also when that is switched on later', async ({ page }) => {
  await open(page, [player('cover', 6, 4)]);
  const cover = page.locator('[data-wid="w0"] .art-wrap'), ink = () => page.locator('[data-wid="w0"] .m-artist').evaluate((el) => getComputedStyle(el).color);
  await expect(cover).toBeVisible();
  const over = await ink();
  await page.evaluate(() => document.body.classList.add('e-ink'));
  await expect(cover).toBeHidden();
  expect(await ink()).not.toBe(over);
});
