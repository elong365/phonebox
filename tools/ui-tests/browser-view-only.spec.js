// Settings › Wi-Fi & Tailscale › Browser panel: choosing view only before pairing a browser, the badge in the list of
// paired browsers, and switching one without pairing it again. The agent's answers are stood in for here; what the agent
// does with the choice is tested on its side (BrowserPanelTests).
const { test, expect } = require('@playwright/test');

async function open(page, language = 'en') {
  await page.goto('/settings/');
  await page.evaluate(async (language) => {
    const cfg = await (await fetch('/api/settings')).json();
    cfg.display = { ...cfg.display, language };
    await fetch('/api/settings', { method: 'PUT', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(cfg) });
  }, language);
  await page.goto('/settings/#general');
  await page.reload();
  await expect(page.locator('html')).toHaveAttribute('lang', language);
  await expect(page.locator('#browserAdd')).toBeVisible();
  // the agent's browser list and pairing, answered by the page itself, with every request recorded
  await page.evaluate(() => {
    window.__asked = [];
    window.__browsers = [
      { id: 'a1', name: 'Kitchen tablet', created: Date.now() - 86400000, lastSeen: Date.now() - 120000, viewOnly: true },
      { id: 'b2', name: 'Desk laptop', created: Date.now() - 86400000, lastSeen: Date.now() - 60000, viewOnly: false },
    ];
    const real = window.fetch.bind(window);
    window.fetch = (url, init) => {
      const u = String(url);
      if (!u.startsWith('/api/browsers')) return real(url, init);
      const method = (init && init.method) || 'GET';
      window.__asked.push(method + ' ' + u);
      const json = (o) => Promise.resolve(new Response(JSON.stringify(o), { headers: { 'Content-Type': 'application/json' } }));
      // like the agent: the list is read, everything else here is a POST
      if (method !== (u === '/api/browsers' ? 'GET' : 'POST')) return Promise.resolve(new Response('', { status: 405 }));
      const m = u.match(/^\/api\/browsers\/(\w+)\/access\?viewOnly=(true|false)$/);
      if (m) {
        const saved = window.__saved !== false;
        Object.assign(window.__browsers.find((b) => b.id === m[1]), { viewOnly: m[2] === 'true', accessUnsaved: !saved });
        return json({ saved });
      }
      if (u.startsWith('/api/browsers/start')) return json({ enabled: true, code: 'ABCD-1234', expiresAt: Date.now() + 300000, attempt: 1, claims: 0, urls: ['https://192.0.2.1:8767/panel/'], qr: null, check: '00' });
      return json({ claims: 0, browsers: window.__browsers });
    };
  });
  await page.evaluate(() => loadBrowsers());
}

test('the list says which browsers are view only and offers the other choice', async ({ page }) => {
  await open(page);
  const list = page.locator('#browserList');
  const rows = list.locator('.row');
  await expect(rows).toHaveCount(2);
  await expect(rows.nth(0)).toContainText('Kitchen tablet');
  await expect(rows.nth(0)).toContainText('View only');
  await expect(rows.nth(0).locator('button').first()).toHaveText('Allow control');
  await expect(rows.nth(1)).not.toContainText('View only');
  await expect(rows.nth(1).locator('button').first()).toHaveText('Make view only');
});

test('a paired browser changes access without pairing again', async ({ page }) => {
  await open(page);
  const desk = page.locator('#browserList .row', { hasText: 'Desk laptop' });
  await desk.getByRole('button', { name: 'Make view only' }).click();
  await expect(page.locator('#browserList .row', { hasText: 'Desk laptop' })).toContainText('View only');
  expect(await page.evaluate(() => window.__asked)).toContain('POST /api/browsers/b2/access?viewOnly=true');
  await page.locator('#browserList .row', { hasText: 'Desk laptop' }).getByRole('button', { name: 'Allow control' }).click();
  await expect(page.locator('#browserList .row', { hasText: 'Desk laptop' })).not.toContainText('View only');
  expect(await page.evaluate(() => window.__asked)).toContain('POST /api/browsers/b2/access?viewOnly=false');
});

test('the new browser is started as view only or as full control by the choice beside the button', async ({ page }) => {
  await open(page);
  const starts = () => page.evaluate(() => window.__asked.filter((u) => u.includes('/api/browsers/start')));
  await expect(page.locator('#browserAccess')).toHaveValue('full');
  await page.locator('#browserAccess').selectOption('view');
  await page.locator('#browserAdd').click();
  await expect(page.locator('#browserCode')).toBeVisible();
  expect(await starts()).toEqual(['POST /api/browsers/start?viewOnly=true']);
  // the choice was for that one browser: the next one starts as full control again
  await expect(page.locator('#browserAccess')).toHaveValue('full');
  await page.evaluate(() => closeModal());
  await page.locator('#browserAdd').click();
  await expect.poll(starts).toEqual(['POST /api/browsers/start?viewOnly=true', 'POST /api/browsers/start?viewOnly=false']);
});

test('two quick clicks on Add a browser start only one pairing (#1656 review note)', async ({ page }) => {
  await open(page);
  await page.evaluate(() => {
    const real = window.fetch;
    window.__starts = 0;
    window.fetch = async (url, init) => {
      if (String(url).startsWith('/api/browsers/start')) {
        window.__starts++;
        await new Promise((resolve) => setTimeout(resolve, 400)); // slow enough for the second click to land mid-start
      }
      return real(url, init);
    };
  });
  await page.evaluate(() => {
    const b = document.getElementById('browserAdd');
    b.click();
    b.click();
  });
  await expect(page.locator('#browserCode')).toBeVisible();
  expect(await page.evaluate(() => window.__starts)).toBe(1);
  await expect(page.locator('#browserAdd')).toBeEnabled();
});

test('a change the agent could not save says so and can be saved again as it is', async ({ page }) => {
  await open(page);
  await page.evaluate(() => { window.__saved = false; });
  await page.locator('#browserList .row', { hasText: 'Desk laptop' }).getByRole('button', { name: 'Make view only' }).click();
  await expect(page.getByText('it could not be saved')).toBeVisible();
  await expect(page.locator('#browserList .row', { hasText: 'Desk laptop' })).toContainText('View only'); // it does hold now
  // the same change is one tap away, without giving full control first
  await page.evaluate(() => { window.__saved = true; window.__asked = []; });
  await page.locator('#browserList .row', { hasText: 'Desk laptop' }).getByRole('button', { name: 'Save again' }).click();
  await expect(page.getByRole('button', { name: 'Save again' })).toHaveCount(0);
  await expect(page.locator('#browserList .row', { hasText: 'Desk laptop' })).toContainText('View only');
  expect(await page.evaluate(() => window.__asked)).toEqual(['POST /api/browsers/b2/access?viewOnly=true', 'GET /api/browsers']);
});

test('the choice is translated', async ({ page }) => {
  await open(page, 'de');
  await expect(page.locator('#browserAccess option').nth(1)).toHaveText('Nur ansehen');
  await expect(page.locator('#browserList .row').first()).toContainText('Nur ansehen');
});

test('a slower earlier browser list cannot overwrite a newer one (#1656 review note)', async ({ page }) => {
  await open(page);
  await page.evaluate(async () => {
    let call = 0;
    let releaseFirst;
    window.fetch = (url) => {
      if (String(url) !== '/api/browsers') return Promise.resolve(new Response('', { status: 404 }));
      call++;
      if (call === 1) return new Promise((resolve) => { releaseFirst = resolve; });
      return Promise.resolve(new Response(JSON.stringify({ claims: 0, browsers: [{ id: 'n1', name: 'New browser', created: Date.now(), lastSeen: Date.now(), viewOnly: false }] }), { headers: { 'Content-Type': 'application/json' } }));
    };
    const first = loadBrowsers();
    await loadBrowsers();
    releaseFirst(new Response(JSON.stringify({ claims: 0, browsers: [{ id: 'o1', name: 'Old browser', created: Date.now(), lastSeen: Date.now(), viewOnly: false }] }), { headers: { 'Content-Type': 'application/json' } }));
    await first;
  });
  await expect(page.locator('#browserList')).toContainText('New browser');
  await expect(page.locator('#browserList')).not.toContainText('Old browser');
});

test('Revoke is enabled again when the request and refresh fail (#1656 review note)', async ({ page }) => {
  await open(page);
  await page.evaluate(() => {
    window.confirm = () => true;
    const real = window.fetch;
    window.fetch = (url, init) => {
      const u = String(url);
      if (u.endsWith('/revoke') || u === '/api/browsers') return Promise.reject(new Error('offline'));
      return real(url, init);
    };
  });
  const btn = page.locator('#browserList .row', { hasText: 'Desk laptop' }).getByRole('button', { name: 'Revoke' });
  await btn.click();
  await expect(btn).toBeEnabled();
});

test('pairing expiry stops polling even when the list request is slow (#1656 review note)', async ({ page }) => {
  await open(page);
  await page.evaluate(() => {
    window.__listCalls = 0;
    const real = window.fetch;
    window.fetch = (url, init) => {
      const u = String(url);
      if (u.startsWith('/api/browsers/start')) {
        return Promise.resolve(new Response(JSON.stringify({
          enabled: true, code: 'WXYZ-5678', expiresAt: Date.now() + 2500, attempt: 9, claims: 0,
          urls: ['https://192.0.2.1:8767/panel/'], qr: null, check: '00'
        }), { headers: { 'Content-Type': 'application/json' } }));
      }
      if (u === '/api/browsers') {
        window.__listCalls++;
        return new Promise(() => {}); // hang longer than the pairing code lives
      }
      return real(url, init);
    };
  });
  await page.locator('#browserAdd').click();
  await expect(page.locator('#browserCode')).toHaveText('WXYZ-5678');
  await page.waitForTimeout(1500); // the code is still good, and a second poll was due
  expect(await page.evaluate(() => window.__listCalls)).toBe(1);
  await expect(page.locator('.pair-qr.expired')).toBeVisible({ timeout: 4000 });
  // only the single initial poll ever ran: no overlapping requests while hung, and none after expiry
  await page.waitForTimeout(1200);
  expect(await page.evaluate(() => window.__listCalls)).toBe(1);
});

test('a browser that takes the code in its last second is still seen', async ({ page }) => {
  await open(page);
  await page.evaluate(() => {
    const real = window.fetch, json = (o) => Promise.resolve(new Response(JSON.stringify(o), { headers: { 'Content-Type': 'application/json' } }));
    const expiresAt = Date.now() + 1500;
    window.fetch = (url, init) => {
      const u = String(url);
      if (u.startsWith('/api/browsers/start')) return json({ enabled: true, code: 'WXYZ-5678', expiresAt, attempt: 9, claims: 0, urls: ['https://192.0.2.1:8767/panel/'], qr: null, check: '00' });
      if (u === '/api/browsers') return json({ claims: Date.now() > expiresAt - 200 ? 1 : 0, browsers: [] }); // after the last poll, before the expiry
      return real(url, init);
    };
  });
  await page.locator('#browserAdd').click();
  await expect(page.locator('#browserCode')).toBeVisible();
  await expect(page.locator('#modal')).toBeHidden({ timeout: 5000 });
});

test('the access button can be tried again when the list does not come back', async ({ page }) => {
  await open(page);
  await page.evaluate(() => { window.fetch = () => Promise.reject(new Error('offline')); });
  const btn = page.locator('#browserList .row', { hasText: 'Desk laptop' }).getByRole('button', { name: 'Make view only' });
  await btn.click();
  await expect(btn).toBeEnabled();
});
