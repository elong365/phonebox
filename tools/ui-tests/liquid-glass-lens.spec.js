// The Liquid Glass theme's lens (liquid-glass-lens.js): the picture behind the cards, bent along their edges once
const { test, expect } = require('@playwright/test');

const CARDS = [
  { id: 'cpu', type: 'stat', x: 0, y: 0, w: 4, h: 3, options: { metric: 'cpu' } },
  { id: 'gauge', type: 'gauge', x: 4, y: 0, w: 4, h: 3, options: { metric: 'gpu' } },
  { id: 'weather', type: 'weather', x: 0, y: 3, w: 8, h: 3 },
];
async function show(page, display = {}, widgets = CARDS, wallpaperRev) {
  await page.goto('/panel/style.css');
  await page.evaluate(({ display, widgets, wallpaperRev }) => {
    localStorage.clear();
    localStorage.setItem('pb-demo-config', JSON.stringify({
      night: { enabled: false }, display: { idleReturnSec: 0, theme: 'liquid-glass', artTint: false, ...display },
      pages: ['one', 'two', 'three', 'four'].map((id) => ({ id, title: id, widgets: widgets.map((w) => ({ ...w, id: id + w.id })) })), ...(wallpaperRev ? { wallpaperRev } : {}),
    }));
  }, { display, widgets, wallpaperRev });
  await page.goto('/panel/');
  await expect(page.locator('.w').first()).toBeVisible();
}
const first = (page) => page.locator('#pager > .page').first();
const lit = async (page) => { await expect(first(page)).toHaveClass(/lg-lens-on/); };
/** One row of a canvas in CSS px, relative to the page: [r, g, b, a] for each x. */
const row = (page, selector, y, x0, x1) => page.locator(selector).first().evaluate((c, [y, x0, x1]) => {
  const k = c.width / innerWidth, g = c.getContext('2d'), out = [];
  for (let x = x0; x < x1; x++) out.push([...g.getImageData(Math.round(x * k), Math.round(y * k), 1, 1).data]);
  return out;
}, [y, x0, x1]);

test('the edge of a card shows the picture from further in, the space between the cards nothing', async ({ page }) => {
  await show(page);
  await lit(page);
  const box = await page.locator('.w-weather').first().boundingBox();
  // a backdrop that says where it is: its red grows from left to right, its green from top to bottom
  const at = await page.evaluate(async (box) => {
    const { drawCard } = await import('/panel/liquid-glass-lens.js');
    const c = document.createElement('canvas'); c.width = innerWidth; c.height = innerHeight;
    const g = c.getContext('2d'), d = g.createImageData(c.width, c.height);
    for (let y = 0; y < c.height; y++) for (let x = 0; x < c.width; x++) d.data.set([x / c.width * 90, y / c.height * 90, 0, 255], (y * c.width + x) * 4);
    const small = document.createElement('canvas'); small.width = c.width; small.height = c.height;
    small.getContext('2d').putImageData(d, 0, 0);
    await drawCard(g, { w: c.width, h: c.height, k: 1, small, soft: d, sharp: d }, { x: box.x, y: box.y, w: box.width, h: box.height, r: 18 }, async () => true);
    const y = Math.round(box.y + box.height / 2);
    const red = (x) => g.getImageData(Math.round(x), y, 1, 1).data[0];
    return { straight: (box.x + 5) / c.width * 90, edge: red(box.x + 5), middle: red(box.x + box.width / 2), wanted: (box.x + box.width / 2) / c.width * 90, out: g.getImageData(Math.round(box.x + box.width + 40), y, 1, 1).data[3] };
  }, box);
  expect(at.edge).toBeGreaterThan(at.straight + 1.5);
  expect(Math.abs(at.middle - at.wanted)).toBeLessThan(5);
  expect(at.out).toBe(0);
  const gap = await row(page, '.lg-lens', 2, 100, 110);
  expect(Math.max(...gap.map((p) => p[3]))).toBeLessThan(120); // the shadow at most
});

test('the cards leave their fill and edge to it, with no live filter anywhere', async ({ page }) => {
  await show(page);
  await lit(page);
  const card = page.locator('.w-stat').first();
  await expect(card).toHaveCSS('background-color', 'rgba(0, 0, 0, 0)');
  await expect(card).toHaveCSS('background-image', 'none');
  await expect(card).toHaveCSS('box-shadow', 'none');
  expect(await page.evaluate(() => [...document.querySelectorAll('#pager, #pager *, #lgScene')].filter((n) => {
    const s = getComputedStyle(n);
    return (s.backdropFilter || 'none') !== 'none';
  }).length)).toBe(0);
});

test('small text keeps 4.5:1 on every card', async ({ page }) => {
  await show(page);
  await lit(page);
  const worst = await page.evaluate(() => {
    const lin = (v) => { v /= 255; return v <= 0.04045 ? v / 12.92 : ((v + 0.055) / 1.055) ** 2.4; };
    const lum = (r, g, b) => 0.2126 * lin(r) + 0.7152 * lin(g) + 0.0722 * lin(b);
    const c = document.querySelector('.lg-lens'), k = c.width / innerWidth, g = c.getContext('2d');
    let top = 0;
    for (const w of document.querySelector('#pager > .page').querySelectorAll('.w')) {
      const b = w.getBoundingClientRect(), p = 8; // text starts inside the padding, past the lit line
      const d = g.getImageData((b.left + p) * k, (b.top + p) * k, (b.width - 2 * p) * k, (b.height - 2 * p) * k).data;
      for (let i = 0; i < d.length; i += 4) top = Math.max(top, lum(d[i], d[i + 1], d[i + 2]));
    }
    const probe = document.createElement('i'); probe.style.color = 'var(--dim)'; document.body.append(probe);
    return (lum(...getComputedStyle(probe).color.match(/[\d.]+/g).map(Number)) + 0.05) / (top + 0.05);
  });
  expect(worst).toBeGreaterThanOrEqual(4.5);
});

test('a swipe draws nothing again, and only the pages close by keep a canvas', async ({ page }) => {
  await show(page);
  await lit(page);
  await expect(page.locator('.lg-lens')).toHaveCount(2);
  await page.evaluate(() => document.querySelectorAll('.lg-lens').forEach((c) => { c.kept = true; }));
  await page.evaluate(() => { const p = document.getElementById('pager'); p.scrollLeft = p.clientWidth; });
  await expect(page.locator('.lg-lens')).toHaveCount(3);
  expect(await page.evaluate(() => [...document.querySelectorAll('.lg-lens')].filter((c) => c.kept).length)).toBe(2);
  await page.evaluate(() => { const p = document.getElementById('pager'); p.scrollLeft = p.clientWidth * 3; });
  await expect.poll(() => page.evaluate(() => [...document.querySelectorAll('#pager > .page')].map((p) => (p.querySelector('.lg-lens') ? 1 : 0)).join(''))).toBe('0011');
});

test('it is drawn again for another screen size and another colour', async ({ page }) => {
  await show(page);
  await lit(page);
  const picture = () => page.locator('.lg-lens').first().evaluate((c) => c.toDataURL());
  const before = await picture();
  await page.evaluate(() => document.documentElement.style.setProperty('--ambient', '20, 180, 90'));
  await expect.poll(picture).not.toBe(before);
  await page.setViewportSize({ width: 700, height: 340 });
  await expect.poll(() => page.locator('.lg-lens').first().evaluate((c) => Math.round(c.width / Math.min(devicePixelRatio, 1.5)))).toBe(700);
});

test('without it the cards have the plain glass: safe graphics, e-ink, shadows off, album art colours, another theme', async ({ page }) => {
  await show(page);
  for (const [on, name] of [['html', 'safe-gfx'], ['body', 'e-ink'], ['body', 'no-shadows'], ['body', 'album-tint-on']]) {
    await lit(page);
    await page.locator(on).evaluate((n, c) => n.classList.add(c), name);
    await expect(page.locator('.lg-lens'), name).toHaveCount(0);
    expect(await page.locator('.w-stat').first().evaluate((n) => getComputedStyle(n).backgroundColor), name).not.toBe('rgba(0, 0, 0, 0)');
    await page.locator(on).evaluate((n, c) => n.classList.remove(c), name);
  }
  await show(page, { theme: 'midnight' });
  await page.waitForTimeout(400);
  await expect(page.locator('.lg-lens')).toHaveCount(0);
});

test('a card with a surface of its own in Appearance is left out', async ({ page }) => {
  await show(page, {}, CARDS.map((w, i) => (i ? w : { ...w, appearance: { style: 'flat' } })));
  await lit(page);
  const box = await page.locator('.w-stat').first().boundingBox();
  const middle = await row(page, '.lg-lens', box.y + box.height / 2, Math.round(box.x + box.width / 2), Math.round(box.x + box.width / 2) + 1);
  expect(middle[0][3]).toBe(0);
});

// a wallpaper that says where it is: 64 x 48, its red grows to the right, its green downwards
const bars = (page) => page.evaluate(() => {
  const c = document.createElement('canvas'); c.width = 640; c.height = 480;
  const g = c.getContext('2d'), d = g.createImageData(640, 480);
  for (let y = 0; y < 480; y++) for (let x = 0; x < 640; x++) d.data.set([x / 640 * 255, y / 480 * 255, 60, 255], (y * 640 + x) * 4);
  g.putImageData(d, 0, 0);
  return c.toDataURL('image/png').split(',')[1];
});

test('a wallpaper is bent as it is on screen: with its crop, zoom, blur and dim', async ({ page }) => {
  await page.goto('/panel/style.css');
  const body = Buffer.from(await bars(page), 'base64');
  await page.route('**/agent/api/wallpaper*', (route) => route.fulfill({ body, contentType: 'image/png' }));
  for (const wallpaper of [{ dim: 20 }, { dim: 45, blur: 10 }, { dim: 0, cropX: 20, cropY: 80, cropZoom: 200, blur: 6 }]) {
    await show(page, { wallpaper }, CARDS, '1');
    await lit(page);
    await expect(page.locator('#lgScene')).toHaveCount(0);
    const points = [[60, 40], [300, 200], [560, 120], [420, 330]];
    const drawn = await page.evaluate(async (points) => {
      const { paintWallpaper } = await import('/panel/liquid-glass-lens.js');
      const el = document.getElementById('wallpaper'), img = new Image();
      img.src = /url\("?([^")]+)/.exec(el.style.backgroundImage)[1]; await img.decode();
      const c = document.createElement('canvas'); c.width = innerWidth; c.height = innerHeight;
      paintWallpaper(c, innerWidth, innerHeight, img, el);
      document.head.append(Object.assign(document.createElement('style'), { textContent: 'body > :not(#wallpaper) { visibility: hidden !important }' }));
      return points.map(([x, y]) => [...c.getContext('2d').getImageData(x, y, 1, 1).data].slice(0, 3));
    }, points);
    for (let i = 0; i < points.length; i++) {
      const shot = await page.screenshot({ clip: { x: points[i][0], y: points[i][1], width: 1, height: 1 } });
      const seen = await page.evaluate(async (b64) => {
        const img = new Image(); img.src = 'data:image/png;base64,' + b64; await img.decode();
        const c = document.createElement('canvas'); c.width = c.height = 1; c.getContext('2d').drawImage(img, 0, 0, 1, 1);
        return [...c.getContext('2d').getImageData(0, 0, 1, 1).data].slice(0, 3);
      }, shot.toString('base64'));
      for (let n = 0; n < 3; n++) expect(Math.abs(seen[n] - drawn[i][n]), `${JSON.stringify(wallpaper)} at ${points[i]}: ${seen} / ${drawn[i]}`).toBeLessThanOrEqual(5);
    }
  }
});

test('a wallpaper is as soft as it is on screen: a hard edge in it, with and without blur', async ({ page }) => {
  await page.goto('/panel/style.css');
  const body = Buffer.from(await page.evaluate(() => {
    const c = document.createElement('canvas'); c.width = 640; c.height = 480;
    const g = c.getContext('2d'); g.fillStyle = '#000'; g.fillRect(0, 0, 640, 480); g.fillStyle = '#fff'; g.fillRect(320, 0, 320, 480);
    return c.toDataURL('image/png').split(',')[1];
  }), 'base64');
  await page.route('**/agent/api/wallpaper*', (route) => route.fulfill({ body, contentType: 'image/png' }));
  for (const blur of [0, 10]) {
    await show(page, { wallpaper: { dim: 0, blur } }, CARDS, '1');
    await lit(page);
    const { drawn, clip } = await page.evaluate(async () => {
      const { paintWallpaper } = await import('/panel/liquid-glass-lens.js');
      const el = document.getElementById('wallpaper'), img = new Image();
      img.src = /url\("?([^")]+)/.exec(el.style.backgroundImage)[1]; await img.decode();
      const c = document.createElement('canvas'); c.width = innerWidth; c.height = innerHeight;
      paintWallpaper(c, innerWidth, innerHeight, img, el);
      document.head.append(Object.assign(document.createElement('style'), { textContent: 'body > :not(#wallpaper) { visibility: hidden !important }' }));
      const x = Math.round(innerWidth / 2) - 30;
      return { drawn: [...c.getContext('2d').getImageData(x, 100, 60, 1).data].filter((v, i) => i % 4 === 0), clip: { x, y: 100, width: 60, height: 1 } };
    });
    const seen = await page.evaluate(async (b64) => {
      const img = new Image(); img.src = 'data:image/png;base64,' + b64; await img.decode();
      const c = document.createElement('canvas'); c.width = 60; c.height = 1; c.getContext('2d').drawImage(img, 0, 0);
      return [...c.getContext('2d').getImageData(0, 0, 60, 1).data].filter((v, i) => i % 4 === 0);
    }, (await page.screenshot({ clip })).toString('base64'));
    // how far the edge reaches, from an eighth to seven eighths of the way to white
    const reach = (row) => row.filter((v) => v > 32 && v < 223).length;
    if (blur) { expect(reach(seen)).toBeGreaterThan(15); expect(Math.abs(reach(drawn) - reach(seen))).toBeLessThanOrEqual(8); } else expect(reach(drawn)).toBeLessThanOrEqual(2);
  }
});

test('the glass follows another dim, and is there again when the wallpaper goes', async ({ page }) => {
  await page.goto('/panel/style.css');
  const body = Buffer.from(await bars(page), 'base64');
  await page.route('**/agent/api/wallpaper*', (route) => route.fulfill({ body, contentType: 'image/png' }));
  await show(page, { wallpaper: { dim: 20 } }, CARDS, '1');
  await lit(page);
  const picture = () => page.locator('.lg-lens').first().evaluate((c) => c.toDataURL());
  const bright = await picture();
  await page.evaluate(() => document.getElementById('wallpaper').style.setProperty('--wp-dim', '.8'));
  await expect.poll(picture).not.toBe(bright);
  await page.evaluate(() => { document.getElementById('wallpaper').remove(); document.body.classList.remove('has-wallpaper'); });
  await expect(page.locator('#lgScene')).toHaveCount(1);
  await lit(page);
});

/** Draws one card over a plain backdrop and reads its middle and the space below it. */
const plainCard = (page, colour, more = {}) => page.evaluate(async ([colour, more]) => {
  const { drawCard } = await import('/panel/liquid-glass-lens.js');
  const c = document.createElement('canvas'); c.width = 400; c.height = 300;
  const g = c.getContext('2d'), small = document.createElement('canvas'); small.width = 400; small.height = 300;
  const s = small.getContext('2d');
  colour.forEach((v, i) => { s.fillStyle = `rgb(${v.join()})`; s.fillRect(i * 400 / colour.length, 0, 400 / colour.length, 300); });
  const d = s.getImageData(0, 0, 400, 300);
  await drawCard(g, { w: 400, h: 300, k: 1, small, soft: d, sharp: d }, { x: 40, y: 40, w: 120, h: 120, r: 18, ...more }, async () => true);
  return { middle: [...g.getImageData(100, 100, 1, 1).data], below: g.getImageData(100, 166, 1, 1).data[3] };
}, [colour, more]);

test('a white picture is darkened enough for small text', async ({ page }) => {
  await show(page);
  const { middle } = await plainCard(page, [[255, 255, 255]]);
  const lin = (v) => { v /= 255; return v <= 0.04045 ? v / 12.92 : ((v + 0.055) / 1.055) ** 2.4; };
  const lum = ([r, g, b]) => 0.2126 * lin(r) + 0.7152 * lin(g) + 0.0722 * lin(b);
  const dim = await page.evaluate(() => { const i = document.createElement('i'); i.style.color = 'var(--dim)'; document.body.append(i); return getComputedStyle(i).color.match(/[\d.]+/g).map(Number); });
  expect((lum(dim) + 0.05) / (lum(middle) + 0.05)).toBeGreaterThanOrEqual(4.5);
});

test('shadow off, a lower fill and pages that start further right are drawn that way', async ({ page }) => {
  await show(page);
  const red = [[120, 0, 0]];
  expect((await plainCard(page, red)).below).toBeGreaterThan(20);
  expect((await plainCard(page, red, { shadow: false })).below).toBe(0);
  expect((await plainCard(page, red)).middle[3]).toBe(255);
  expect((await plainCard(page, red, { fill: 0 })).middle[3]).toBe(0);
  expect(Math.abs((await plainCard(page, red, { fill: 0.5 })).middle[3] - 127.5)).toBeLessThan(2);
  expect(Math.abs((await plainCard(page, [[255, 255, 255]], { fill: 0.5 })).middle[3] - 127.5)).toBeLessThan(2); // a strong tint
  const sides = [[120, 0, 0], [0, 0, 120]];
  const at = async (ox) => { const [r, , b] = (await plainCard(page, sides, { ox })).middle; return r > b ? 'left' : 'right'; };
  expect([await at(0), await at(200)]).toEqual(['left', 'right']);
});

test('Appearance and a docked page bar reach the lens', async ({ page }) => {
  await show(page, { pageBar: 'bar', pageBarSide: 'left' }, CARDS.map((w, i) => (i ? w : { ...w, appearance: { useGlobalFill: false, widgetFill: 0 } })));
  await lit(page);
  const [clear, full] = await page.locator('.lg-lens').first().evaluate((c) => {
    const o = c.closest('.page').getBoundingClientRect(), k = c.width / innerWidth;
    return ['.w-stat', '.w-gauge'].map((s) => { const b = c.closest('.page').querySelector(s).getBoundingClientRect(); return c.getContext('2d').getImageData((b.left - o.left + b.width / 2) * k, (b.top - o.top + b.height / 2) * k, 1, 1).data[3]; });
  });
  expect([clear, full]).toEqual([0, 255]);
});

test('a card that changes places without changing size takes its glass along', async ({ page }) => {
  await show(page);
  await lit(page);
  const picture = () => page.locator('.lg-lens').first().evaluate((c) => c.toDataURL());
  const before = await picture();
  await page.evaluate(async () => {
    document.querySelector('.w-stat').style.gridArea = '1 / 9 / span 3 / span 4';
    (await import('/panel/liquid-glass-lens.js')).plan();
  });
  await expect.poll(picture).not.toBe(before);
  // the panel puts the cards back where they belong, as it does for a mirrored page or an added card
  await page.evaluate(async () => (await import('/panel/main.js')).reflowPage(0));
  await expect.poll(picture).toBe(before);
});

test('a pixel shift moves the glass with the cards and draws nothing again', async ({ page }) => {
  await show(page, { pixelShift: true, pixelShiftDistance: 8 });
  await lit(page);
  await page.waitForTimeout(2300); // the first step is over
  await page.evaluate(() => { document.querySelector('.lg-lens').kept = true; });
  const places = () => page.evaluate(() => ['.grid', '.lg-lens'].map((s) => { const m = new DOMMatrix(getComputedStyle(document.querySelector('#pager > .page > ' + s)).transform); return [m.e, m.f]; }));
  const [was] = await places();
  await page.evaluate(() => { const now = Date.now.bind(Date); Date.now = () => now() + 120000; }); // the next step
  await expect.poll(async () => JSON.stringify((await places())[0])).not.toBe(JSON.stringify(was));
  const [grid, lens] = await places();
  expect(Math.hypot(grid[0] - lens[0], grid[1] - lens[1])).toBeLessThan(0.5);
  await page.waitForTimeout(2600);
  expect(await page.evaluate(() => document.querySelector('.lg-lens').kept)).toBe(true);
});

test('a card that changes during a pixel shift gets its glass once the shift is over', async ({ page }) => {
  await show(page, { pixelShift: true, pixelShiftDistance: 8 });
  await lit(page);
  await page.waitForTimeout(2300);
  // every frame: is the canvas a new one, and how far is it from the grid
  const seen = await page.evaluate(() => new Promise((done) => {
    const at = (s) => { const m = new DOMMatrix(getComputedStyle(document.querySelector('#pager > .page > ' + s)).transform); return [m.e, m.f]; };
    const old = document.querySelector('.lg-lens'), was = at('.grid').join();
    const now = Date.now.bind(Date); Date.now = () => now() + 120000; // the next step
    let changed = false, off = 0;
    const look = async () => {
      if (!changed && at('.grid').join() !== was) {
        changed = true;
        document.querySelector('.w-stat').style.gridArea = '1 / 9 / span 3 / span 4';
        (await import('/panel/liquid-glass-lens.js')).plan();
      }
      const c = document.querySelector('.lg-lens');
      if (changed) { const [g, l] = [at('.grid'), at('.lg-lens')]; off = Math.max(off, Math.hypot(g[0] - l[0], g[1] - l[1])); }
      if (c !== old) done({ off }); else requestAnimationFrame(look);
    };
    look();
  }));
  expect(seen.off).toBeLessThan(0.5);
});

test('a lens that is no longer wanted goes at once, also during a pixel shift', async ({ page }) => {
  await show(page, { pixelShift: true, pixelShiftDistance: 8 });
  await lit(page);
  await page.waitForTimeout(2300);
  const after = await page.evaluate(async () => {
    const { applyBurnIn } = await import('/panel/main.js');
    const now = Date.now.bind(Date); Date.now = () => now() + 120000;
    applyBurnIn();
    document.body.classList.add('album-tint-on');
    const from = performance.now();
    while (document.querySelector('.lg-lens')) await new Promise(requestAnimationFrame);
    return performance.now() - from;
  });
  expect(after).toBeLessThan(1000); // the shift takes two seconds
});

test('a drawing that began before a pixel shift is not put in during it', async ({ page }) => {
  await show(page, { pixelShift: true, pixelShiftDistance: 8 });
  await lit(page);
  await page.waitForTimeout(2300);
  const off = await page.evaluate(async () => {
    const { applyBurnIn } = await import('/panel/main.js');
    const at = (s) => { const m = new DOMMatrix(getComputedStyle(document.querySelector('#pager > .page > ' + s)).transform); return [m.e, m.f]; };
    const old = document.querySelector('.lg-lens');
    // the drawing's first break is where the shift begins
    const later = window.setTimeout, now = Date.now.bind(Date);
    let begun = false;
    window.setTimeout = (f, ms, ...rest) => {
      if (ms === 0 && !begun) { begun = true; Date.now = () => now() + 120000; applyBurnIn(); }
      return later(f, ms, ...rest);
    };
    document.documentElement.style.setProperty('--ambient', '20, 180, 90');
    return new Promise((done) => {
      const look = () => {
        if (document.querySelector('.lg-lens') === old) { requestAnimationFrame(look); return; }
        const [g, l] = [at('.grid'), at('.lg-lens')];
        done(begun ? Math.hypot(g[0] - l[0], g[1] - l[1]) : -1);
      };
      look();
    });
  });
  expect(off).toBeGreaterThanOrEqual(0); // the shift did begin
  expect(off).toBeLessThan(0.5);
});

test('less transparency asked for by the device takes the lens away at once', async ({ page }) => {
  await page.addInitScript(() => {
    const real = window.matchMedia.bind(window), heard = [];
    const query = { matches: false, media: '', addEventListener: (_, f) => heard.push(f), removeEventListener() {}, addListener() {}, removeListener() {} };
    window.matchMedia = (q) => (q.includes('reduced-transparency') ? query : real(q));
    window.lessTransparency = () => { query.matches = true; heard.forEach((f) => f({ matches: true })); };
  });
  await show(page);
  await lit(page);
  await page.evaluate(() => window.lessTransparency());
  await expect(page.locator('.lg-lens')).toHaveCount(0);
});
