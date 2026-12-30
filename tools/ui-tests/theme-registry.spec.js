// The list of themes (themes.js): what each one puts on the page, and what Settings offers.
const { test, expect } = require('@playwright/test');

const TEAL = 'rgb(45, 212, 191)';
// display.theme, data-theme, data-palette, the accent while the one in Settings is the stock teal
const THEMES = [
  ['default', 'default', '', TEAL], ['amoled', 'amoled', '', TEAL], ['midnight', 'midnight', '', TEAL], ['warm', 'warm', '', TEAL],
  ['graphite', 'graphite', '', TEAL], ['white', 'white', '', TEAL], ['instrument', 'instrument', '', 'rgb(255, 106, 43)'],
  ['terminal', 'terminal', '', 'rgb(51, 255, 102)'], ['neumorphism', 'neumorphism', '', TEAL], ['depth', 'depth', '', TEAL],
  ['liquid-glass', 'liquid-glass', '', 'rgb(56, 152, 255)'], ['umber', 'umber', '', 'rgb(214, 160, 110)'],
  ['slate', 'slate', '', 'rgb(122, 162, 196)'], ['paper', 'white', 'paper', 'rgb(15, 118, 110)'],
  ['no-such-theme', 'default', '', TEAL],
];

async function open(page, display) {
  await page.goto('/panel/style.css');
  await page.evaluate((display) => localStorage.setItem('pb-demo-config', JSON.stringify({ night: { enabled: false }, rules: [],
    display: { idleReturnSec: 0, ...display }, pages: [{ id: 'p', title: 'P', enabled: true, widgets: [{ id: 'w0', type: 'clock', x: 0, y: 0, w: 6, h: 3 }] }] })), display);
  await page.goto('/panel/');
  await expect(page.locator('[data-wid="w0"]')).toBeVisible();
  return page.evaluate(() => [document.documentElement, document.body].map((el) => [el.dataset.theme, el.dataset.palette || ''])
    .concat([document.documentElement.style.getPropertyValue('--accent')]));
}

for (const [id, worn, palette, accent] of THEMES) {
  test(`${id}: its rules, its colours and its own accent`, async ({ page }) => {
    expect(await open(page, { theme: id, accent: '#2dd4bf' })).toEqual([[worn, palette], [worn, palette], accent]);
  });
}

test('a colour chosen by the user wins over the accent of the theme', async ({ page }) => {
  expect((await open(page, { theme: 'terminal', accent: '#ff0000' }))[2]).toBe('rgb(255, 0, 0)');
});

test('Settings offers every theme by name, and shows the one in use', async ({ page }) => {
  await page.goto('/settings/#general');
  const select = page.locator('[data-bind="display.theme"]');
  await expect(select.locator('option')).toHaveText(['Default', 'Follow system', 'AMOLED black', 'Midnight blue', 'Warm', 'Graphite',
    'White', 'Instrument', 'Terminal', 'Neumorphism', 'Depth', 'Liquid Glass', 'Umber', 'Slate', 'Paper', 'Tiles']);
  expect(await select.locator('option').evaluateAll((all) => all.map((o) => o.value))).toEqual(['default', 'system', ...THEMES.slice(1, -1).map((t) => t[0]), 'tiles']);
  await expect(select).toHaveValue('default');
});
