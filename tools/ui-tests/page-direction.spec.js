// Direction of the pages: one below the other instead of side by side. The first tests check where the pager is and what
// decides a swipe; those with touch() send a real one, so the browser itself decides who gets it.
const { test, expect } = require('@playwright/test');

const active = (page) => page.locator('#dots i').evaluateAll((d) => d.findIndex((x) => x.classList.contains('on')));
async function open(page, display = {}, pages) {
  await page.setViewportSize({ width: 800, height: 400 });
  await page.addInitScript((config) => localStorage.setItem('pb-demo-config', config), JSON.stringify({
    night: { enabled: false }, rules: [], shortcuts: [], display: { idleReturnSec: 0, pageDirection: 'vertical', ...display },
    pages: pages || ['a', 'b', 'c', 'd'].map((id) => ({ id, title: id, widgets: [{ id: 'n' + id, type: 'note', x: 0, y: 0, w: 12, h: 6, options: { text: id } }] })),
  }));
  await page.goto('/panel/');
  await expect(page.locator('body')).not.toHaveClass(/night/);
}
const top = (page, id) => page.locator(`.page[data-id="${id}"]`).evaluate((el) => { const r = el.getBoundingClientRect(); return [Math.round(r.left), Math.round(r.top)]; });
const swipe = (page, id, dx, dy, last = 'touchend') => page.locator(`.page[data-id="${id}"] .w`).first().evaluate((node, [dx, dy, last]) => {
  const send = (type, x, y) => {
    const e = new Event(type, { bubbles: true, cancelable: true }), t = { clientX: x, clientY: y };
    e.touches = type === last ? [] : [t]; e.changedTouches = [t];
    node.dispatchEvent(e); return e.defaultPrevented;
  };
  send('touchstart', 400, 200);
  const held = send('touchmove', 400 + dx, 200 + dy);
  send(last, 400 + dx, 200 + dy);
  return held;
}, [dx, dy, last]);

test('pages lie below each other, and keys, dots and arrows turn them', async ({ page }) => {
  await open(page);
  expect(await top(page, 'b')).toEqual([0, 400]);
  await page.evaluate(() => window.onAndroidKey('next'));
  await expect.poll(() => top(page, 'b')).toEqual([0, 0]);
  await expect.poll(() => active(page)).toBe(1);
  await page.keyboard.press('ArrowDown');
  await expect.poll(() => top(page, 'c')).toEqual([0, 0]);
  await expect.poll(() => active(page)).toBe(2);
  await page.keyboard.press('ArrowUp');
  await expect.poll(() => active(page)).toBe(1);
  await page.locator('#dots .dot').nth(3).click();
  await expect.poll(() => top(page, 'd')).toEqual([0, 0]);
});

for (const [pageDirection, key] of [['vertical', 'ArrowDown'], ['sideways', 'ArrowRight']]) test(`an arrow key on the song's position bar seeks and leaves the page: ${pageDirection}`, async ({ page }) => {
  await open(page, { pageDirection }, ['a', 'b'].map((id) => ({ id, title: id, widgets: [{ id: 'm' + id, type: 'media', x: 0, y: 0, w: 12, h: 6 }] })));
  const bar = page.locator('.page[data-id="a"] .bar').first();
  await expect(bar).toHaveAttribute('aria-disabled', 'false'); // the song is there and can seek
  const at = async () => Number(await bar.getAttribute('aria-valuenow')), before = await at();
  await bar.focus();
  await page.keyboard.press(key);
  if (key === 'ArrowDown') await expect.poll(at).toBeLessThan(before);
  else await expect.poll(at).toBeGreaterThan(before + 3); // further than the song itself plays on meanwhile
  await page.waitForTimeout(500);
  expect(await active(page)).toBe(0);
  expect(await top(page, 'a')).toEqual([0, 0]);
});

test('one step of the wheel turns one page', async ({ page }) => {
  await open(page);
  await page.mouse.move(400, 200);
  await page.mouse.wheel(0, 120);
  await expect.poll(() => top(page, 'b')).toEqual([0, 0]);
  await page.waitForTimeout(500);
  expect(await active(page)).toBe(1);
});

for (const last of ['touchend', 'touchcancel']) test(`a swipe up on the last page brings the first (${last})`, async ({ page }) => {
  await open(page);
  await page.evaluate(() => window.onAndroidKey('prev'));
  await expect.poll(() => active(page)).toBe(3);
  await expect.poll(() => top(page, 'd')).toEqual([0, 0]);
  await swipe(page, 'd', -120, 0, last);   // sideways turns nothing
  await page.waitForTimeout(400);
  expect(await active(page)).toBe(3);
  await swipe(page, 'd', 0, -120, last);
  await expect.poll(() => active(page)).toBe(0);
  await expect.poll(() => top(page, 'a')).toEqual([0, 0]);
});

test('Short holds an upward slip back, and leaves a sideways one alone', async ({ page }) => {
  await open(page, { pageSwipe: 'short' });
  expect(await swipe(page, 'a', 2, -16)).toBe(true);
  expect(await swipe(page, 'a', 2, -40)).toBe(false);
  expect(await swipe(page, 'a', 16, 2)).toBe(false);
});

test('a list under the finger keeps the swipe, and with swipes off the pager stays still at its end', async ({ page }) => {
  const text = Array.from({ length: 60 }, (_, i) => `Line ${i}`).join('\n');
  await open(page, { pageSwipe: 'off' }, ['a', 'b'].map((id) => ({ id, title: id, widgets: [{ id: 'n' + id, type: 'checklist', x: 0, y: 0, w: 12, h: 6, options: { items: text } }] })));
  await expect(page.locator('#pager')).toHaveCSS('overflow-y', 'hidden');
  await page.mouse.move(400, 200);
  for (let i = 0; i < 12; i++) await page.mouse.wheel(0, 600);
  await page.waitForTimeout(400);
  expect(await active(page)).toBe(0);
  expect(await page.locator('.page[data-id="a"]').evaluate((p) => [...p.querySelectorAll('*')].some((n) => n.scrollTop > 100))).toBe(true);
});

test('the ring gives the first page a neighbour above', async ({ page }) => {
  await open(page, { ringPages: true });
  await expect.poll(async () => { const [x, y] = await top(page, 'd'); return x === 0 && y === -400; }).toBe(true);
  expect(await top(page, 'a')).toEqual([0, 0]);
});

for (const side of ['bottom', 'left']) test(`a page bar that always shows keeps its strip: ${side}`, async ({ page }) => {
  await open(page, { pageBar: 'bar', pageBarSide: side });
  await page.evaluate(() => window.onAndroidKey('next'));
  await expect.poll(() => active(page)).toBe(1);
  const [x, y] = side === 'left' ? [76, 0] : [0, 0];
  await expect.poll(() => top(page, 'b')).toEqual([x, y]);
  const size = await page.locator('.page[data-id="b"]').evaluate((el) => [el.offsetWidth, el.offsetHeight]);
  expect(size).toEqual(side === 'left' ? [724, 400] : [800, 348]);
});

test('changing the direction keeps the page on screen', async ({ page }) => {
  await open(page);
  await page.evaluate(() => window.onAndroidKey('next'));
  await expect.poll(() => top(page, 'b')).toEqual([0, 0]);
  for (const direction of ['sideways', 'vertical']) {
    await page.evaluate(async (d) => { const { cfg, applyDisplay } = await import('/panel/main.js'); cfg.display.pageDirection = d; applyDisplay(); }, direction);
    await expect.poll(() => top(page, 'b')).toEqual([0, 0]);
    expect(await top(page, 'c')).toEqual(direction === 'vertical' ? [0, 400] : [800, 0]);
    expect(await active(page)).toBe(1);
  }
});

test.describe('with a real finger', () => {
  test.use({ hasTouch: true });
  /** A quick slide of a finger from the middle of what the selector finds. */
  async function touch(page, selector, dx, dy) {
    const b = await page.locator(selector).first().boundingBox(), x = b.x + b.width / 2, y = b.y + b.height / 2;
    const cdp = await page.context().newCDPSession(page);
    await cdp.send('Input.dispatchTouchEvent', { type: 'touchStart', touchPoints: [{ x, y, id: 1 }] });
    for (let i = 1; i <= 8; i++) {
      await cdp.send('Input.dispatchTouchEvent', { type: 'touchMove', touchPoints: [{ x: x + dx * i / 8, y: y + dy * i / 8, id: 1 }] });
      await page.waitForTimeout(16);
    }
    await cdp.send('Input.dispatchTouchEvent', { type: 'touchEnd', touchPoints: [] });
    await cdp.detach();
    await page.waitForTimeout(700);
  }
  const note = (id, x = 0, w = 12) => ({ id: 'n' + id, type: 'note', x, y: 0, w, h: 6, options: { text: id } });
  const three = (...first) => [{ id: 'a', title: 'a', widgets: first }, { id: 'b', title: 'b', widgets: [note('b')] }, { id: 'c', title: 'c', widgets: [note('c')] }];

  test('up turns the page, sideways does nothing, and with swipes off neither does', async ({ page }) => {
    await open(page, {}, three(note('a')));
    await touch(page, '.page[data-id="a"] .w', -240, 0);
    expect(await top(page, 'a')).toEqual([0, 0]);
    await touch(page, '.page[data-id="a"] .w', 0, -160);
    await expect.poll(() => top(page, 'b')).toEqual([0, 0]);
    await page.evaluate(async () => { const { cfg, applyDisplay } = await import('/panel/main.js'); cfg.display.pageSwipe = 'off'; applyDisplay(); });
    await touch(page, '.page[data-id="b"] .w', 0, -160);
    await touch(page, '.page[data-id="b"] .w', -240, 0);
    expect(await top(page, 'b')).toEqual([0, 0]);
  });

  test('a Smart Stack keeps its swipe up, also over a list with nothing to scroll', async ({ page }) => {
    const cards = [{ type: 'note', options: { text: 'one' } }, { type: 'note', options: { text: 'two' } }, { type: 'note', options: { text: 'three' } }];
    await open(page, {}, three({ id: 's', type: 'stack', x: 0, y: 0, w: 6, h: 6, options: { interval: 0, widgets: cards } }, note('a', 6, 6)));
    const shown = () => page.locator('.w-stack .stack-item').evaluateAll((all) => all.findIndex((n) => n.classList.contains('active')));
    expect(await shown()).toBe(0);
    await touch(page, '.w-stack', 0, -160);
    await expect.poll(shown).toBe(1);
    expect(await top(page, 'a')).toEqual([0, 0]);
    await page.locator('.w-stack .stack-item').nth(1).evaluate((item) => {
      const list = document.createElement('div');
      list.className = 'q-list'; list.style.cssText = 'position:absolute;top:0;left:0;width:100%;height:100%;z-index:5';
      item.append(list);
    });
    await touch(page, '.w-stack', 0, -160);
    await expect.poll(shown).toBe(2);
    expect(await top(page, 'a')).toEqual([0, 0]);
    expect(await active(page)).toBe(0);
    await touch(page, '.page[data-id="a"] .w-note:not(.stack-item .w)', 0, -160);
    await expect.poll(() => top(page, 'b')).toEqual([0, 0]);
  });

  test('Now playing changes the player with a sideways swipe, and lets one up or down turn the page', async ({ page }) => {
    const pages = three(note('a'));
    pages[1].widgets = [{ id: 'm', type: 'media', x: 0, y: 0, w: 12, h: 6, options: { volume: true } }];
    await open(page, {}, pages);
    await page.evaluate(() => window.onAndroidKey('next'));
    await expect.poll(() => top(page, 'b')).toEqual([0, 0]);
    await page.route('**/media/select**', (route) => route.fulfill({ json: {} }));
    await page.evaluate(async () => {
      const { setMediaState, emit } = await import('/panel/main.js');
      setMediaState({ title: 'Song', artist: 'Artist', app: 'Player', playing: true, posMs: 1000, durMs: 90000, players: 2, player: 1 }); emit('tick');
    });
    await expect(page.locator('.w-media .m-top')).toHaveCSS('touch-action', 'pan-y');
    const moved = page.locator('.w-media .m-top').evaluate((el) => new Promise((done) => {
      new MutationObserver(() => { if (/translateX\(-/.test(el.style.transform)) done(true); }).observe(el, { attributes: true, attributeFilter: ['style'] });
      setTimeout(() => done(false), 3000);
    }));
    await touch(page, '.w-media .m-top', -200, 0);
    expect(await moved).toBe(true);
    expect(await top(page, 'b')).toEqual([0, 0]);
    await touch(page, '.w-media .m-top', 0, 220);
    await expect.poll(() => top(page, 'a')).toEqual([0, 0]);
  });

  test('a sub page fills the screen, stays under a swipe, and goes back to its page', async ({ page }) => {
    await open(page, {}, [...three(note('a')), { id: 'sub', title: 'sub', subPage: true, widgets: [note('sub')] }]);
    await page.evaluate(() => window.onAndroidKey('next'));
    await expect.poll(() => top(page, 'b')).toEqual([0, 0]);
    await page.evaluate(async () => (await import('/panel/main.js')).openSubPage('sub'));
    await expect.poll(() => top(page, 'sub')).toEqual([0, 0]);
    await touch(page, '.page[data-id="sub"] .w', 0, -160);
    await touch(page, '.page[data-id="sub"] .w', 0, 160);
    expect(await top(page, 'sub')).toEqual([0, 0]);
    await expect(page.locator('body')).toHaveClass(/on-sub-page/);
    await page.evaluate(async () => (await import('/panel/main.js')).leaveSubPage());
    await expect.poll(() => top(page, 'b')).toEqual([0, 0]);
  });
});

test('turning the phone keeps the page on screen', async ({ page }) => {
  await open(page);
  await page.evaluate(() => { window.onAndroidKey('next'); });
  await expect.poll(() => top(page, 'b')).toEqual([0, 0]);
  for (const [width, height] of [[400, 800], [800, 400]]) {
    await page.setViewportSize({ width, height });
    await expect.poll(() => top(page, 'b')).toEqual([0, 0]);
    await expect.poll(() => top(page, 'c')).toEqual([0, height]);
    expect(await active(page)).toBe(1);
  }
});

test('Liquid Glass: the lens is drawn for the page on screen and the ones above and below it', async ({ page }) => {
  await open(page, { theme: 'liquid-glass', artTint: false });
  const lenses = () => page.locator('#pager > .page').evaluateAll((all) => all.map((p) => (p.querySelector('.lg-lens') ? 1 : 0)).join(''));
  await expect.poll(lenses).toBe('1100');
  await page.evaluate(() => { const p = document.getElementById('pager'); p.scrollTop = p.clientHeight; });
  await expect.poll(lenses).toBe('1110');
  await page.evaluate(() => { const p = document.getElementById('pager'); p.scrollTop = p.clientHeight * 3; });
  await expect.poll(lenses).toBe('0011');
  const last = page.locator('.page[data-id="d"]');
  await expect(last).toHaveClass(/lg-lens-on/);
  const [lens, own] = await Promise.all([last.locator('.lg-lens').boundingBox(), last.boundingBox()]);
  expect([lens.x, lens.y]).toEqual([own.x, own.y]);
});
