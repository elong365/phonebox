const { test, expect } = require('@playwright/test');

test('the stock watchlist and charts render and refresh', async ({ page }) => {
  await page.clock.install({ time: new Date('2026-01-01T12:00:00Z') });
  await page.addInitScript(() => {
    const config = JSON.stringify({
      display: { language: 'en' }, night: { enabled: false }, rules: [], shortcuts: [],
      pages: [{ id: 'markets', title: 'Markets', widgets: [
        { id: 'list', type: 'stocks', x: 0, y: 0, w: 4, h: 3 },
        { id: 'charts', type: 'stocks', x: 4, y: 0, w: 4, h: 3, options: { mode: 'chart', colours: 'green-up' } },
      ] }],
    });
    localStorage.setItem('cfg', config);
    localStorage.setItem('pb-demo-config', config);
  });
  const errors = [];
  page.on('pageerror', error => errors.push(error.message));
  await page.goto('/panel/');
  const charts = page.locator('.sc-grid');
  await expect(charts.locator('canvas')).toHaveCount(2);
  await expect(charts.locator('.sc-pct').first()).toHaveText('+0.51%');
  await expect(charts.locator('.sc-pct').first()).toHaveCSS('color', 'rgb(34, 197, 94)');
  await expect(page.locator('.fx-list')).toContainText('Shanghai Composite');
  // today's rule is the default: the name follows the panel's language — an English panel shows TENCENT
  await expect(page.locator('.fx-list')).toContainText('TENCENT');
  await expect(page.locator('.fx-list')).not.toContainText('腾讯控股');
  await expect(page.locator('.fx-list .fx-v').first()).toHaveText('3,375.21');
  const minutePrices = await page.evaluate(async () => {
    const demo = code => fetch('/api/stocks/minutes?code=' + code).then(r => r.json());
    const [shanghai, tencent] = await Promise.all([demo('sh000001'), demo('hk00700')]);
    return [shanghai.points.at(-1)[1], tencent.points.at(-1)[1]];
  });
  expect(minutePrices).toEqual([3375.21, 410.8]);
  await page.evaluate(() => {
    const fetchDemo = window.fetch;
    window.minuteRequests = 0;
    window.fetch = (input, ...rest) => {
      if (String(input).includes('/api/stocks/minutes?')) {
        window.minuteRequests++;
        if (window.minuteFailure) return Promise.resolve(Response.json({ error: 'unavailable' }, { status: 404 }));
      }
      if (String(input).endsWith('/api/stocks')) {
        if (window.stockFailure === 'offline') return Promise.reject(new TypeError('offline'));
        return Promise.resolve(Response.json({ quotes: [
          { code: 'sh000001', name: 'Shanghai Composite', price: 3377, changePct: 0.8 },
          { code: 'hk00700', name: '腾讯控股', englishName: 'TENCENT', price: 410.8, changePct: -0.29 },
        ], error: window.stockFailure === 'partial' ? 'incomplete quotes' : null }));
      }
      return fetchDemo(input, ...rest);
    };
  });
  await page.clock.fastForward(61_000);
  await expect(charts.locator('.sc-pct').first()).toHaveText('+0.80%');
  await expect.poll(() => page.evaluate(() => window.minuteRequests)).toBe(2);

  const listStatus = page.locator('.w-stocks .w-title .w-sub');
  const chartStatus = page.locator('.sc-status');
  const stale = 'Some data may be stale';
  await page.evaluate(() => { window.stockFailure = 'partial'; });
  await page.clock.fastForward(61_000);
  await expect(listStatus).toHaveText(stale);
  await expect(chartStatus).toHaveText(stale);
  await expect(charts.locator('canvas')).toHaveCount(2);
  await page.evaluate(() => { window.stockFailure = null; window.minuteFailure = true; });
  await page.clock.fastForward(61_000);
  await expect(listStatus).not.toHaveText(stale);
  await expect(chartStatus).toHaveText(stale);
  await page.evaluate(() => { window.minuteFailure = false; });
  await page.clock.fastForward(61_000);
  await expect(chartStatus).toBeHidden();
  await page.evaluate(() => { window.stockFailure = 'offline'; });
  await page.clock.fastForward(61_000);
  await expect(listStatus).toHaveText(stale);
  await expect(chartStatus).toHaveText(stale);
  await expect(page.locator('.fx-list')).toContainText('Shanghai Composite');
  expect(errors).toEqual([]);
});

test('the market-names option shows the market-local name, and is off by default', async ({ page }) => {
  await page.clock.install({ time: new Date('2026-01-01T12:00:00Z') });
  await page.addInitScript(() => {
    const config = JSON.stringify({
      display: { language: 'en' }, night: { enabled: false }, rules: [], shortcuts: [],
      pages: [{ id: 'markets', title: 'Markets', widgets: [
        { id: 'plain', type: 'stocks', x: 0, y: 0, w: 3, h: 3 },
        { id: 'local', type: 'stocks', x: 3, y: 0, w: 3, h: 3, options: { marketNames: true } },
      ] }],
    });
    localStorage.setItem('cfg', config);
    localStorage.setItem('pb-demo-config', config);
  });
  const errors = [];
  page.on('pageerror', error => errors.push(error.message));
  await page.goto('/panel/');
  const lists = page.locator('.w-stocks .fx-list');
  await expect(lists).toHaveCount(2);
  // today's rule is the default: the name follows the panel's language — an English panel shows TENCENT
  await expect(lists.nth(0)).toContainText('TENCENT');
  await expect(lists.nth(0)).not.toContainText('腾讯控股');
  // with the option on, the HK listing shows in its market's own language
  await expect(lists.nth(1)).toContainText('腾讯控股');
  await expect(lists.nth(1)).not.toContainText('TENCENT');
  expect(errors).toEqual([]);
});

// The maintainer's review asked for tests of the grouping, the rotation and its lock.
async function stocksConfig(page, widgets) {
  await page.goto('/panel/style.css');
  await page.evaluate((widgets) => {
    localStorage.clear();
    localStorage.setItem('pb-demo-config', JSON.stringify({
      night: { enabled: false }, rules: [], shortcuts: [], display: { language: 'en' },
      pages: [{ id: 'markets', title: 'Markets', enabled: true, widgets }],
    }));
  }, widgets);
  await page.goto('/panel/');
  await expect(page.locator('.w').first()).toBeVisible();
}

test('the stocks list groups the rows by market and keeps each group together', async ({ page }) => {
  await stocksConfig(page, [{ id: 'list', type: 'stocks', x: 0, y: 0, w: 12, h: 5, options: { mode: 'list' } }]);
  const heads = await page.locator('.w-stocks .sc-gh').allTextContents();
  // the demo's watchlist in first-seen market order
  expect(heads).toEqual(['CN', 'HK', 'US']);
  const rows = page.locator('.w-stocks .fx-i');
  await expect(rows).toHaveCount(4);
  // the two Shanghai rows stand together, under the one Shanghai header
  await expect(rows.nth(0)).toContainText('Shanghai Composite');
  await expect(rows.nth(1)).toContainText('SPDB');
  await expect(rows.nth(2)).toContainText('TENCENT');
  await expect(rows.nth(3)).toContainText('Apple');
  // each feed writes its time in its own way; the row shows hours and minutes
  await expect(page.locator('.w-stocks .fx-t')).toHaveText(['15:00', '15:00', '16:08', '16:00']);
  await expect(page.locator('.w-stocks .fx-t').first()).toBeVisible();
  const lines = await rows.first().evaluate((r) => new Set([...r.children].map((c) => Math.round(c.getBoundingClientRect().top + c.offsetHeight / 2))).size);
  expect(lines).toBe(1); // no cell on a second line
});

test('a watchlist of one market has no heading, and a narrow list no time', async ({ page }) => {
  await page.clock.install({ time: new Date('2026-01-01T12:00:00Z') });
  await stocksConfig(page, [{ id: 'list', type: 'stocks', x: 0, y: 0, w: 3, h: 4, options: { mode: 'list' } }]);
  await expect(page.locator('.w-stocks .sc-gh')).toHaveCount(3);
  await expect(page.locator('.w-stocks .fx-t').first()).toBeHidden();
  await page.evaluate(() => { const demo = window.fetch; window.fetch = (u, i) => String(u).endsWith('/stocks')
    ? Promise.resolve(new Response(JSON.stringify({ quotes: [{ code: 'usaapl', name: 'Apple', market: 'US', price: 1, change: 0, changePct: 0 }, { code: 'usmsft', name: 'Microsoft', market: 'US', price: 2, change: 0, changePct: 0 }], updated: 1 }), { headers: { 'Content-Type': 'application/json' } })) : demo(u, i); });
  await page.clock.fastForward(31_000);
  await expect(page.locator('.w-stocks .fx-i')).toHaveCount(2);
  await expect(page.locator('.w-stocks .sc-gh')).toHaveCount(0);
});

test('the stocks charts rotate only when the widget asks for it, and the lock holds', async ({ page }) => {
  await page.clock.install({ time: new Date('2026-01-01T12:00:00Z') });
  // off by default: a long watchlist shows its first window and no dots
  await stocksConfig(page, [{ id: 'ch', type: 'stocks', x: 0, y: 0, w: 2, h: 2, options: { mode: 'chart' } }]);
  await expect(page.locator('.w-stocks .sc-tile')).toHaveCount(2);
  await expect(page.locator('.w-stocks .q-dots')).toHaveCount(0);
  await expect(page.locator('.w-stocks .sc-tile.link')).toHaveCount(0);

  // the option on: the dots appear and the window steps on the interval
  await page.evaluate(() => {
    const c = JSON.parse(localStorage.getItem('pb-demo-config'));
    c.pages[0].widgets[0].options.rotate = true;
    c.pages[0].widgets[0].options.rotateInterval = 2;
    localStorage.setItem('pb-demo-config', JSON.stringify(c));
  });
  await page.reload();
  await expect(page.locator('.w-stocks .q-dots')).toHaveCount(1);
  // the dots have a line of their own: no chart lies under them
  const free = await page.evaluate(() => document.querySelector('.sc-dots').getBoundingClientRect().bottom <= document.querySelector('.sc-tile').getBoundingClientRect().top + 1);
  expect(free).toBe(true);
  const first = await page.locator('.w-stocks .sc-name').first().textContent();
  await page.clock.fastForward(3_000);
  await expect(page.locator('.w-stocks .sc-name').first()).not.toHaveText(first || '');

  // the lock (the pause button in the dots) holds the window where it stands
  await page.locator('.w-stocks .stack-pause').click();
  const held = await page.locator('.w-stocks .sc-name').first().textContent();
  await page.clock.fastForward(6_000);
  await expect(page.locator('.w-stocks .sc-name').first()).toHaveText(held || '');
});

test('a stocks row opens the symbol’s page on the computer when the option is on', async ({ page }) => {
  await page.addInitScript(() => {
    const config = JSON.stringify({
      display: { language: 'en' }, night: { enabled: false }, rules: [], shortcuts: [],
      pages: [{ id: 'markets', title: 'Markets', widgets: [
        { id: 'list', type: 'stocks', x: 0, y: 0, w: 4, h: 3, options: { open: true } },
        { id: 'plain', type: 'stocks', x: 0, y: 3, w: 4, h: 3 },
      ] }],
    });
    localStorage.setItem('cfg', config);
    localStorage.setItem('pb-demo-config', config);
  });
  // The page calls the global fetch at call time, so an init-script stub sees the tap's request
  // without relying on request interception.
  await page.goto('/panel/');
  // The demo site answers every /api/ URL in its own fetch wrapper, so the tap's request is watched
  // by wrapping window.fetch after load — the wrapper openOnPc calls at call time.
  await page.evaluate(() => {
    const of = window.fetch;
    window.__opened = null;
    window.fetch = (input, ...rest) => {
      const url = String(typeof input === 'string' ? input : input.url);
      if (url.includes('/open/quote')) {
        window.__opened = new URL(url, location.href).searchParams.get('symbol');
        return Promise.resolve(new Response('{"ok":true}', { status: 200, headers: { 'Content-Type': 'application/json' } }));
      }
      return of(input, ...rest);
    };
  });
  const lists = page.locator('.fx-list');
  // the widget with the option draws its rows as buttons; the one without keeps plain rows
  await expect(lists.first().locator('button.fx-i').first()).toBeVisible();
  await expect(lists.last().locator('button.fx-i')).toHaveCount(0);
  await lists.first().locator('button.fx-i').first().click();
  await expect.poll(() => page.evaluate(() => window.__opened)).toBeTruthy();
});
