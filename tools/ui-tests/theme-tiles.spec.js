// The Tiles theme: every colour comes from one accent. Contrast is measured on what the engine gives, for many accents.
const { test, expect } = require('@playwright/test');

async function show(page, display = {}) {
  await page.goto('/panel/style.css');
  await page.evaluate((display) => {
    localStorage.clear();
    localStorage.setItem('pb-demo-config', JSON.stringify({ night: { enabled: false },
      display: { idleReturnSec: 0, theme: 'tiles', ...display },
      pages: [{ id: 'a', title: 'A', widgets: [
        { id: 'gauge', type: 'gauge', x: 0, y: 0, w: 4, h: 3, options: { metric: 'cpu' } },
        { id: 'volume', type: 'volume', x: 4, y: 0, w: 4, h: 3, options: {} },
        { id: 'mixer', type: 'audio-mixer', x: 8, y: 0, w: 4, h: 3, options: {} },
      ] }] }));
  }, display);
  await page.goto('/panel/');
  await expect(page.locator('.w-gauge')).toBeVisible();
}
const root = (page, name) => page.evaluate((name) => document.documentElement.style.getPropertyValue(name), name);

for (const light of [false, true]) test(`text stays readable whatever the accent: ${light ? 'light' : 'dark'}`, async ({ page }) => {
  await page.goto('/panel/style.css');
  const low = await page.evaluate(async (light) => {
    const { tilesPalette, contrast } = await import('/panel/theme-engine.js');
    const steps = ['00', '40', '80', 'c0', 'ff'], bad = [];
    for (const r of steps) for (const g of steps) for (const b of steps) {
      const p = tilesPalette('#' + r + g + b, light);
      const need = [['text', 'tile', 7], ['text', 'raise', 7], ['muted', 'tile', 4.5], ['muted', 'raise', 4.5], ['dim', 'tile', 4.5],
        ['accentHi', 'tile', 4.5], ['accentHi', 'raise', 4.5], ['onAccent', 'accent', 4.5], ['level', 'tile', 3]];
      for (const [a, on, least] of need) if (contrast(p[a], p[on]) < least) bad.push(`#${r}${g}${b} ${a} on ${on}: ${contrast(p[a], p[on]).toFixed(2)}`);
    }
    return bad;
  }, light);
  expect(low).toEqual([]);
});

test('a gauge and the page take the picked accent from the first drawing', async ({ page }) => {
  await show(page, { accent: '#2563eb' });
  const accent = await root(page, '--accent');
  const [r, , b] = accent.match(/\d+/g).map(Number);
  expect(b).toBeGreaterThan(r);
  expect(await page.locator('.w-gauge').evaluate((el) => el.style.getPropertyValue('--q'))).toBe(accent);
});

test('another theme gets its own colours back', async ({ page }) => {
  await show(page);
  expect(await root(page, '--bg')).toMatch(/^#/);
  await show(page, { theme: 'graphite' });
  for (const name of ['--bg', '--card-rgb', '--text', '--tl-accent']) expect(await root(page, name)).toBe('');
});

test('the sun decides from the place alone, in the polar summer and winter too', async ({ page }) => {
  await page.goto('/panel/style.css');
  const up = await page.evaluate(async () => {
    const { sunIsUp } = await import('/panel/theme-engine.js');
    const at = (iso, lat, lon) => sunIsUp(Date.parse(iso), lat, lon);
    return [
      // London, 21 March 2026: up 06:02, down 18:14 UTC
      at('2026-03-21T05:55Z', 51.5, -0.13), at('2026-03-21T06:10Z', 51.5, -0.13), at('2026-03-21T18:08Z', 51.5, -0.13), at('2026-03-21T18:22Z', 51.5, -0.13),
      // Sydney at its noon and its midnight, Tromso at midsummer midnight and midwinter noon
      at('2026-06-21T02:00Z', -33.87, 151.2), at('2026-06-21T14:00Z', -33.87, 151.2), at('2026-06-21T23:00Z', 69.65, 18.96), at('2026-12-21T11:00Z', 69.65, 18.96),
    ];
  });
  expect(up).toEqual([false, true, true, false, true, false, true, false]);
});

test('Settings offers light or dark for the Tiles theme only', async ({ page }) => {
  await page.goto('/settings/#general');
  const theme = page.locator('select[data-bind="display.theme"]'), side = page.locator('#themeModeField');
  await theme.selectOption('graphite');
  await expect(side).toHaveJSProperty('hidden', true);
  await theme.selectOption('tiles');
  await expect(side).toHaveJSProperty('hidden', false);
  await expect(side.locator('option')).toHaveCount(4);
});

test('the phone can switch sides while the page is open', async ({ page }) => {
  await page.emulateMedia({ colorScheme: 'light' });
  await show(page, { themeMode: 'system' });
  const body = page.locator('body'), gauge = page.locator('.w-gauge');
  await expect(body).toHaveAttribute('data-theme', 'white');
  const card = () => gauge.evaluate((el) => getComputedStyle(el).backgroundColor);
  const light = await card(), arc = await gauge.evaluate((el) => el.style.getPropertyValue('--q'));
  await page.emulateMedia({ colorScheme: 'dark' });
  await expect(body).toHaveAttribute('data-theme', 'tiles');
  expect(await card()).not.toBe(light);
  await expect.poll(() => gauge.evaluate((el) => el.style.getPropertyValue('--q'))).not.toBe(arc);
});

test('two accents that differ only in their readable shade repaint the gauge', async ({ page }) => {
  await show(page, { themeMode: 'light', accent: '#007878' });
  const [arc, accent] = await page.evaluate(async () => {
    const { cfg, buildLayout, applyDisplay } = await import('/panel/main.js');
    cfg.display.accent = '#008080';
    buildLayout(); applyDisplay();
    return [document.querySelector('.w-gauge').style.getPropertyValue('--q'), document.documentElement.style.getPropertyValue('--accent')];
  });
  expect(arc).toBe(accent);
});

test('by the sun: the place the phone reports comes before the saved city', async ({ page }) => {
  await page.addInitScript(() => {
    const noon = (12 - new Date().getUTCHours() - new Date().getUTCMinutes() / 60) * 15; // where the sun is highest now
    window.noon = noon;
    window.Android = { weatherLocation: () => JSON.stringify(window.nowhere ? null : { lat: 0, lon: noon > 180 ? noon - 360 : noon }) };
  });
  await show(page, { themeMode: 'sun' });
  const side = () => page.evaluate(async () => {
    const { cfg, buildLayout, applyDisplay } = await import('/panel/main.js');
    cfg.weather = { city: 'Elsewhere', lat: 0, lon: window.noon > 0 ? window.noon - 180 : window.noon + 180 }; // midnight there
    buildLayout(); applyDisplay();
    return document.body.dataset.theme;
  });
  expect(await side()).toBe('white');
  await page.evaluate(() => { window.nowhere = true; });
  expect(await side()).toBe('tiles');
});

for (const themeMode of ['dark', 'light']) test(`the start button of the timer and a ticked box are easy to see: ${themeMode}`, async ({ page }) => {
  await page.goto('/panel/style.css');
  await page.evaluate((themeMode) => { localStorage.clear(); localStorage.setItem('pb-demo-config', JSON.stringify({ night: { enabled: false }, display: { idleReturnSec: 0, theme: 'tiles', themeMode },
    pages: [{ id: 'a', title: 'A', widgets: [{ id: 'p', type: 'pomodoro', x: 0, y: 0, w: 4, h: 6, options: {} }, { id: 'c', type: 'checklist', x: 4, y: 0, w: 4, h: 6, options: { items: 'One\nTwo' } }] }] })); }, themeMode);
  await page.goto('/panel/');
  await page.locator('.w-checklist .cl-i').first().click();
  await expect(page.locator('.cl-i.done')).toHaveCount(1);
  for (const part of ['.w-pomodoro .pb.main', '.cl-i.done .cl-box']) {
    const ratio = await page.locator(part).evaluate(async (el) => {
      const { contrast } = await import('/panel/theme-engine.js');
      const hex = (c) => '#' + c.match(/\d+/g).slice(0, 3).map((v) => Number(v).toString(16).padStart(2, '0')).join('');
      return contrast(hex(getComputedStyle(el).color), hex(getComputedStyle(el).backgroundColor));
    });
    expect(ratio, part).toBeGreaterThanOrEqual(4.5);
  }
});

test('Settings shows Dark while the settings file has no side yet', async ({ page }) => {
  await page.goto('/settings/#general');
  await page.locator('select[data-bind="display.theme"]').selectOption('tiles');
  await expect(page.locator('#themeMode')).toHaveValue('dark');
});

const KEYS = [
  { id: 'code', label: 'Code', icon: '📝', color: '#2f80ed', cmd: 'builtin:keys', longPress: 'mute' },
  { id: 'mute', label: 'Mute', icon: '🔇', color: '#f59e0b', toggle: true, cmd: 'builtin:keys' },
  { id: 'none', label: 'No icon', icon: '', color: '#f59e0b', cmd: 'builtin:keys' },
];
async function showKeys(page, theme = 'tiles', display = {}) {
  await page.setViewportSize({ width: 850, height: 410 });
  await page.goto('/panel/style.css');
  const at = (id, x, y, w, h) => ({ id: 'b' + x + y, type: 'button', x, y, w, h, options: { id } });
  await page.evaluate((config) => { localStorage.clear(); localStorage.setItem('pb-demo-config', JSON.stringify(config)); }, {
    night: { enabled: false }, shortcuts: KEYS, display: { idleReturnSec: 0, theme, ...display },
    pages: [{ id: 'a', title: 'A', widgets: [at('code', 0, 0, 3, 3), at('mute', 3, 0, 3, 3), at('none', 6, 0, 3, 3), at('code', 0, 3, 5, 1), at('code', 6, 3, 1, 1)] }],
  });
  await page.goto('/panel/');
  await expect(page.locator('.w-button .key')).toHaveCount(5);
  await expect(page.locator('body')).not.toHaveClass(/night/);
}

test('the name sits under the icon, beside it on a wide low key, and is only read out on a tiny one', async ({ page }) => {
  await showKeys(page);
  const box = async (n, part) => page.locator('.w-button .key').nth(n).locator(part).boundingBox();
  expect((await box(0, '.k-label')).y).toBeGreaterThan((await box(0, '.k-icon')).y + (await box(0, '.k-icon')).height - 1);
  const icon = await box(3, '.k-icon'), label = await box(3, '.k-label');
  expect(label.x).toBeGreaterThanOrEqual(icon.x + icon.width);
  expect(Math.abs(label.y + label.height / 2 - icon.y - icon.height / 2)).toBeLessThan(4);
  expect((await box(4, '.k-label')).width).toBeLessThan(2);
  await expect(page.getByRole('button', { name: 'Code' })).toHaveCount(3);
  await expect(page.locator('.w-button .key').nth(2).locator('.k-icon')).toBeHidden();
});

test('a key that is on is filled with the accent', async ({ page }) => {
  await showKeys(page);
  const key = page.locator('.w-button .key').nth(1);
  const off = await key.evaluate((el) => getComputedStyle(el).backgroundColor);
  await key.click();
  await expect(key).toHaveClass(/\bon\b/);
  await expect.poll(() => key.evaluate((el) => getComputedStyle(el).backgroundColor)).not.toBe(off);
});

test('a key with a long press fills while it is held, and empties when the finger slides off', async ({ page }) => {
  await showKeys(page);
  const key = page.locator('.w-button .key').first(), b = await key.boundingBox();
  await expect(page.locator('.w-button .key').nth(1).locator('.k-hold')).toHaveCount(0);
  await page.mouse.move(b.x + 40, b.y + 40);
  await page.mouse.down();
  await expect(key).toHaveClass(/holding/);
  await page.mouse.move(b.x + 80, b.y + 40);
  await expect(key).not.toHaveClass(/holding/);
  await page.mouse.up();
  await showKeys(page, 'default');
  await expect(page.locator('.k-hold').first()).toBeHidden();
});

test('light tiles: a key that is on keeps its fill, and its icon follows the side', async ({ page }) => {
  await page.emulateMedia({ colorScheme: 'light' });
  await showKeys(page, 'tiles', { themeMode: 'system' });
  await expect(page.locator('body')).toHaveAttribute('data-theme', 'white');
  const key = page.locator('.w-button .key').nth(1), paint = () => key.evaluate((el) => getComputedStyle(el).backgroundColor);
  const ink = () => page.locator('.w-button .key').first().evaluate((el) => el.style.getPropertyValue('--k-ink'));
  const off = await paint(), lightInk = await ink();
  await key.click();
  await expect.poll(paint).not.toBe(off);
  await page.emulateMedia({ colorScheme: 'dark' });
  await expect(page.locator('body')).toHaveAttribute('data-theme', 'tiles');
  expect(await ink()).not.toBe(lightInk);
});

test('light tiles: the name on a key filled with a picture stays white, on or off', async ({ page }) => {
  await showKeys(page, 'tiles', { themeMode: 'light' });
  const key = page.locator('.w-button .key').nth(1);
  const color = () => key.evaluate((el) => { el.classList.add('k-cover'); return getComputedStyle(el.querySelector('.k-label')).color; });
  expect(await color()).toBe('rgb(255, 255, 255)');
  await key.evaluate((el) => el.classList.add('on'));
  expect(await color()).toBe('rgb(255, 255, 255)');
});

for (const light of [false, true]) test(`the icon of a key stays readable whatever its colour: ${light ? 'light' : 'dark'}`, async ({ page }) => {
  await page.goto('/panel/style.css');
  const low = await page.evaluate(async (light) => {
    const { tilesPalette, tileInk, contrast } = await import('/panel/theme-engine.js');
    const steps = ['00', '40', '80', 'c0', 'ff'], bad = [];
    for (const accent of ['#df5b45', '#2563eb', '#ffe000', '#000000', '#ffffff']) {
      const p = tilesPalette(accent, light);
      for (const r of steps) for (const g of steps) for (const b of steps) {
        const ink = tileInk('#' + r + g + b, p);
        if (contrast(ink, p.tile) < 4.5) bad.push(`#${r}${g}${b} on ${accent}: ${contrast(ink, p.tile).toFixed(2)}`);
      }
    }
    return bad;
  }, light);
  expect(low).toEqual([]);
});
