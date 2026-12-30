const { test, expect } = require('@playwright/test');

// The Media remote's Slim strip layout: one row — transport, position, volume — with no tile chrome.
async function show(page, options = {}, { w = 12, h = 1 } = {}) {
  await page.goto('/panel/style.css');
  await page.evaluate(({ options, w, h }) => {
    localStorage.clear();
    localStorage.setItem('pb-demo-config', JSON.stringify({ night: { enabled: false }, shortcuts: [],
      pages: [{ id: 'strip', title: 'Strip', widgets: [{ id: 'remote', type: 'media-remote', x: 0, y: 0, w, h, options }] }] }));
  }, { options, w, h });
  await page.goto('/panel/');
}

test('the strip layout holds transport, position and volume in one row', async ({ page }) => {
  await show(page, { layout: 'strip' });
  const strip = page.locator('.remote-strip-mode');
  await expect(strip).toBeVisible();
  await expect(strip.locator('.deck-toolbar > button')).toHaveCount(3);
  // the position slider and the volume slider, and nothing else
  await expect(strip.locator('input[type=range]')).toHaveCount(2);
  // the position reads as time even in the demo's paused player
  await expect(strip.locator('.deck-progress output')).toHaveText(/^\d+:\d{2} \/ \d+:\d{2}$/);
  // one row: no title, no caption
  await expect(strip.locator('.deck-track')).toBeHidden();
  await expect(strip.locator('.deck-caption')).toBeHidden();
});

test('the strip stays slim in a one-unit tile', async ({ page }) => {
  await show(page, { layout: 'strip' });
  const box = page.locator('.remote-strip-mode');
  const height = await box.evaluate((el) => el.clientHeight);
  expect(height).toBeLessThan(96); // a tile of several rows would be far taller
});

test('the default tile layout is unchanged', async ({ page }) => {
  await show(page, {}, { h: 4 });
  await expect(page.locator('.remote-strip-mode')).toHaveCount(0);
  // the tile keeps its title and shows the progress row only when asked
  await expect(page.locator('.w-media-remote > .deck-track')).toBeVisible();
  await expect(page.locator('.deck-progress')).toHaveCount(0);
});

test('a 2×1 strip keeps its transport and gives the rest its room back', async ({ page }) => {
  await show(page, { layout: 'strip' }, { w: 2, h: 1 });
  const strip = page.locator('.remote-strip-mode');
  await expect(strip.locator('.deck-toolbar > button')).toHaveCount(3);
  // at two units wide the volume, the readout and the position slider have dropped out in order:
  // they stay in the DOM but give up their room, so the row never overflows its tile
  const ranges = strip.locator('input[type=range]');
  await expect(ranges).toHaveCount(2);
  await expect(ranges.first()).toBeHidden();
  await expect(ranges.nth(1)).toBeHidden();
  await expect(strip.locator('.deck-progress .deck-value')).toBeHidden();
});