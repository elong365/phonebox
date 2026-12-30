// A card with a new place in the layout glides there from its old one.
const { test, expect } = require('@playwright/test');

const WIDGETS = [
  { id: 'a', type: 'note', x: 0, y: 0, w: 4, h: 3, options: { text: 'A' } },
  { id: 'b', type: 'note', x: 6, y: 0, w: 4, h: 3, options: { text: 'B' } },
];

async function open(page, display = {}) {
  await page.goto('/panel/style.css');
  await page.evaluate(([widgets, display]) => localStorage.setItem('pb-demo-config', JSON.stringify({ night: { enabled: false }, rules: [],
    display: { idleReturnSec: 0, ...display }, pages: [{ id: 'p', title: 'P', enabled: true, widgets }] })), [WIDGETS, display]);
  await page.goto('/panel/');
  await expect(page.locator('[data-wid="b"]')).toBeVisible();
}

/** Puts another layout on the page; what moves, from where, and where everything is in the end. */
const change = (page, edit) => page.evaluate(async (edit) => {
  const { cfg, buildLayout } = await import('/panel/main.js');
  const box = (id) => document.querySelector(`[data-wid="${id}"]`), left = (id) => { const r = box(id).getBoundingClientRect(); return [r.left, r.top].map(Math.round); };
  const before = left('a');
  Object.assign(cfg.pages[0], edit.page || {});
  cfg.pages[0].widgets = cfg.pages[0].widgets.map((w) => ({ ...w, ...(edit[w.id] || {}) }));
  if (edit.theme) cfg.display = { ...cfg.display, theme: edit.theme }; // builds every card again
  buildLayout();
  const moving = ['a', 'b'].filter((id) => box(id).getAnimations().some((x) => x.effect.getTiming().duration === 420));
  const first = left('a');
  for (const id of moving) box(id).getAnimations().forEach((x) => x.finish());
  return { before, moving, first, last: left('a') };
}, edit);

for (const [name, more] of [['the cards kept', {}], ['every card built again', { theme: 'midnight' }]]) {
  test(`a moved card starts where it was, the others stay: ${name}`, async ({ page }) => {
    await open(page);
    const { before, moving, first, last } = await change(page, { a: { x: 1, y: 3, w: 5 }, ...more });
    expect(moving).toEqual(['a']);
    first.forEach((v, i) => expect(Math.abs(v - before[i])).toBeLessThanOrEqual(1));
    expect(last[0]).toBeGreaterThan(before[0]);
    expect(last[1]).toBeGreaterThan(before[1]);
  });
}

test('nothing glides when only the content changes', async ({ page }) => {
  await open(page);
  expect((await change(page, { a: { options: { text: 'Other' } } })).moving).toEqual([]);
});

test('nothing glides with reduced motion or on e-ink', async ({ page }) => {
  await open(page, { eInk: true });
  expect((await change(page, { a: { x: 1, y: 3 } })).moving).toEqual([]);
  await page.emulateMedia({ reducedMotion: 'reduce' });
  await open(page);
  expect((await change(page, { a: { x: 1, y: 3 } })).moving).toEqual([]);
});

/** Counts the glides that are started from now on. */
const count = (page) => page.evaluate(() => {
  window.glides = 0;
  const animate = Element.prototype.animate;
  Element.prototype.animate = function (frames, timing) { if (timing?.duration === 420) window.glides++; return animate.call(this, frames, timing); };
});

test('nothing glides after a rotation', async ({ page }) => {
  await page.setViewportSize({ width: 900, height: 420 });
  await open(page);
  const wide = await page.locator('[data-wid="a"]').boundingBox();
  await count(page);
  await page.setViewportSize({ width: 420, height: 900 });
  await expect.poll(async () => (await page.locator('[data-wid="a"]').boundingBox())?.width ?? wide.width).not.toBe(wide.width);
  await page.waitForTimeout(600);
  expect(await page.evaluate(() => window.glides)).toBe(0);
});

test('a card that moves again on its way goes on from where it is', async ({ page }) => {
  await open(page);
  const { seen, next } = await page.evaluate(async () => {
    const { cfg, buildLayout } = await import('/panel/main.js');
    const box = () => document.querySelector('[data-wid="a"]'), at = () => { const r = box().getBoundingClientRect(); return [r.left, r.top]; };
    const move = (to) => { cfg.pages[0].widgets = cfg.pages[0].widgets.map((w) => (w.id === 'a' ? { ...w, ...to } : w)); buildLayout(); };
    move({ y: 3, w: 6 });
    const g = box().getAnimations()[0]; g.pause(); g.currentTime = 60;
    const seen = at();
    move({ y: 2, x: 2 });
    return { seen, next: at() };
  });
  next.forEach((v, i) => expect(Math.abs(v - seen[i])).toBeLessThanOrEqual(1));
});

test('a card keeps its real size on its way', async ({ page }) => {
  await open(page);
  const [now, end] = await page.evaluate(async () => {
    const { cfg, buildLayout } = await import('/panel/main.js');
    const box = () => document.querySelector('[data-wid="a"]'), size = () => { const r = box().getBoundingClientRect(); return [r.width, r.height].map(Math.round); };
    cfg.pages[0].widgets = cfg.pages[0].widgets.map((w) => (w.id === 'a' ? { ...w, x: 1, y: 3, w: 5, h: 2 } : w));
    buildLayout();
    const now = size();
    box().getAnimations().forEach((x) => x.finish());
    return [now, size()];
  });
  expect(now).toEqual(end);
});

test('a change elsewhere leaves a glide alone', async ({ page }) => {
  await open(page);
  expect(await page.evaluate(async () => {
    const { cfg, buildLayout } = await import('/panel/main.js');
    const edit = (id, to) => { cfg.pages[0].widgets = cfg.pages[0].widgets.map((w) => (w.id === id ? { ...w, ...to } : w)); buildLayout(); };
    const running = () => document.querySelector('[data-wid="a"]').getAnimations();
    edit('a', { y: 3 });
    const g = running()[0];
    edit('b', { options: { text: 'Other' } });
    return running().length === 1 && running()[0] === g;
  })).toBe(true);
});

for (const [name, display] of [['e-ink', { eInk: true }], ['Liquid Glass', { theme: 'liquid-glass' }]]) {
  test(`nothing glides when the same change switches to ${name}`, async ({ page }) => {
    await open(page);
    expect(await page.evaluate(async (display) => {
      const { cfg, buildLayout } = await import('/panel/main.js');
      Object.assign(cfg.display, display);
      cfg.pages[0].widgets = cfg.pages[0].widgets.map((w) => (w.id === 'a' ? { ...w, y: 3 } : w));
      buildLayout();
      return document.querySelector('[data-wid="a"]').getAnimations().filter((x) => x.effect.getTiming().duration === 420).length;
    }, display)).toBe(0);
  });
}

test('the cards glide when the page gets more rows', async ({ page }) => {
  await page.setViewportSize({ width: 1024, height: 768 });
  await open(page);
  const { before, first, last } = await page.evaluate(async () => {
    const { cfg, buildLayout } = await import('/panel/main.js');
    const box = () => document.querySelector('[data-wid="a"]'), top = () => box().getBoundingClientRect().top;
    cfg.pages[0].widgets = cfg.pages[0].widgets.map((w) => (w.id === 'a' ? { ...w, y: 3 } : w));
    buildLayout();
    box().getAnimations().forEach((x) => x.finish());
    const before = top();
    cfg.display.tabletRows = true;
    buildLayout();
    const first = top();
    box().getAnimations().forEach((x) => x.finish());
    return { before, first, last: top() };
  });
  expect(last).toBeLessThan(before - 20);
  expect(Math.abs(first - before)).toBeLessThanOrEqual(1);
});

test('a moved card arrives, and leaves nothing behind', async ({ page }) => {
  await open(page);
  await page.evaluate(async () => {
    const { cfg, buildLayout } = await import('/panel/main.js');
    cfg.pages[0].widgets = cfg.pages[0].widgets.map((w) => (w.id === 'a' ? { ...w, y: 3 } : w));
    buildLayout();
  });
  const card = page.locator('[data-wid="a"]');
  expect(await card.evaluate((el) => el.getAnimations().length)).toBeGreaterThan(0);
  await expect.poll(() => card.evaluate((el) => el.getAnimations().length)).toBe(0);
  expect(await card.evaluate((el) => getComputedStyle(el).transform)).toBe('none');
});

for (const [name, from, to] of [['smaller', { x: 0, y: 0, w: 8, h: 5 }, { x: 5, y: 3, w: 3, h: 2 }], ['larger', { x: 5, y: 3, w: 3, h: 2 }, { x: 0, y: 0, w: 8, h: 5 }]]) {
  test(`a clock with a date, the weather and the status line looks the same after a glide as without one: ${name}`, async ({ page }) => {
    await page.clock.setFixedTime(new Date('2026-06-15T12:34:56'));
    const parts = () => page.locator('[data-wid="a"]').evaluate((el) => {
      const at = el.getBoundingClientRect();
      return [...el.querySelectorAll('*')].map((n) => { const r = n.getBoundingClientRect(); return [n.className.baseVal ?? n.className, getComputedStyle(n).fontSize, ...[r.left - at.left, r.top - at.top, r.width, r.height].map((v) => Math.round(v * 2) / 2)].join(' '); });
    });
    const seen = {};
    for (const motion of ['reduce', 'no-preference']) {
      await page.emulateMedia({ reducedMotion: motion });
      await page.goto('/panel/style.css');
      await page.evaluate((from) => localStorage.setItem('pb-demo-config', JSON.stringify({ night: { enabled: false }, rules: [], display: { idleReturnSec: 0 },
        pages: [{ id: 'p', title: 'P', enabled: true, widgets: [{ id: 'a', type: 'clock', ...from, options: { weather: true, status: true } }] }] })), from);
      await page.goto('/panel/');
      await expect(page.locator('[data-wid="a"]')).toBeVisible();
      await page.waitForTimeout(800);
      await page.evaluate(async (to) => {
        const { cfg, buildLayout } = await import('/panel/main.js');
        cfg.pages[0].widgets = cfg.pages[0].widgets.map((w) => ({ ...w, ...to }));
        buildLayout();
      }, to);
      expect(await page.locator('[data-wid="a"]').evaluate((el) => el.getAnimations().length)).toBe(motion === 'reduce' ? 0 : 1);
      await page.waitForTimeout(1200);
      seen[motion] = await parts();
    }
    expect(seen['no-preference']).toEqual(seen.reduce);
  });
}

for (const how of ['reduced motion', 'e-ink', 'another page', 'another page before it has begun', 'another screen size']) {
  test(`a glide under way stops for ${how}`, async ({ page }) => {
    await open(page);
    await page.evaluate(async () => {
      const { cfg, buildLayout } = await import('/panel/main.js');
      cfg.pages.push({ id: 'q', title: 'Q', enabled: true, widgets: [{ id: 'c', type: 'note', x: 0, y: 0, w: 4, h: 3, options: { text: 'C' } }] });
      buildLayout();
    });
    const left = () => page.evaluate(() => document.querySelector('[data-wid="a"]').getAnimations().filter((x) => x.effect.getTiming().duration === 420).length);
    const after = await page.evaluate(async (how) => {
      const { cfg, buildLayout, goPage } = await import('/panel/main.js');
      const glides = () => document.querySelector('[data-wid="a"]').getAnimations().filter((x) => x.effect.getTiming().duration === 420);
      cfg.pages[0].widgets = cfg.pages[0].widgets.map((w) => (w.id === 'a' ? { ...w, y: 3 } : w));
      buildLayout();
      if (glides().length !== 1) return 'no glide';
      const frames = async (n) => { while (n--) await new Promise(requestAnimationFrame); };
      if (how === 'another page before it has begun') { goPage(1, true); await frames(3); return glides().length; }
      glides()[0].effect.updateTiming({ delay: 60000 }); // it would go on for long
      if (how === 'another page') { await frames(3); if (glides()[0]?.playState !== 'running') return 'not running'; goPage(1, true); return glides().length; }
      if (how === 'e-ink') { cfg.display.eInk = true; buildLayout(); return glides().length; }
      return 'going';
    }, how);
    if (how === 'reduced motion' || how === 'another screen size') {
      expect(after).toBe('going');
      expect(await left()).toBe(1);
      if (how === 'reduced motion') await page.emulateMedia({ reducedMotion: 'reduce' }); else await page.setViewportSize({ width: 790, height: 360 });
      await expect.poll(left).toBe(0);
    } else expect(after).toBe(0);
  });
}

test('nothing glides when the panel starts from older cached settings', async ({ page }) => {
  await open(page);
  await page.evaluate(() => { // the cached copy has the card elsewhere
    for (const key of Object.keys(localStorage)) {
      if (key === 'pb-demo-config') continue;
      try { const v = JSON.parse(localStorage[key]); const a = v?.pages?.[0]?.widgets?.find((w) => w.id === 'a'); if (a) { a.x = 3; a.y = 3; localStorage[key] = JSON.stringify(v); window.cached = true; } } catch (_) {}
    }
  });
  expect(await page.evaluate(() => window.cached)).toBe(true);
  await page.addInitScript(() => {
    window.glides = 0; window.drawnAt = new Set();
    const animate = Element.prototype.animate;
    Element.prototype.animate = function (frames, timing) { if (timing?.duration === 420) window.glides++; return animate.call(this, frames, timing); };
    new MutationObserver(() => { const a = document.querySelector('[data-wid="a"]'); if (a) window.drawnAt.add(a.style.gridArea || a.style.gridColumn); }).observe(document, { childList: true, subtree: true });
  });
  await page.goto('/panel/');
  await expect.poll(() => page.evaluate(() => window.drawnAt.size)).toBeGreaterThan(1); // both places were on screen
  await page.waitForTimeout(300);
  expect(await page.evaluate(() => window.glides)).toBe(0);
});
