// Settings modal cleanup and Wi-Fi pairing deadline checks (#1656 / #1699 follow-ups).
const { test, expect } = require('@playwright/test');

async function open(page) {
  await page.goto('/settings/#pages');
  await expect(page.locator('#pageTabs')).toBeVisible();
}

test('opening templates runs the displaced dialog cleanup (#1656 review note)', async ({ page }) => {
  await open(page);
  const cleaned = await page.evaluate(() => {
    let called = 0;
    onModalClose = () => { called++; };
    openTemplates(null);
    return called;
  });
  expect(cleaned).toBe(1);
});

test('Wi-Fi pairing expiry stops polling even when /api/pair/status is slow (#1699 follow-up)', async ({ page }) => {
  await open(page);
  await page.evaluate(() => {
    window.__statusCalls = 0;
    const real = window.fetch.bind(window);
    window.fetch = (url, init) => {
      const u = String(url);
      if (u === '/api/pair/start') {
        return Promise.resolve(new Response(JSON.stringify({
          enabled: true, pc: 'Desk', qr: '<svg></svg>', appQr: '<svg></svg>', check: '42',
          hosts: ['192.0.2.1'], port: 8767, link: 'phonebox://pair', attempt: 1, claims: 0,
          expiresAt: Date.now() + 2500,
        }), { headers: { 'Content-Type': 'application/json' } }));
      }
      if (u === '/api/pair/status') {
        window.__statusCalls++;
        return new Promise(() => {}); // hang longer than the pairing code lives
      }
      return real(url, init);
    };
    pairOverWifi();
  });
  await page.waitForTimeout(1500); // the code is still good, and a second poll was due
  expect(await page.evaluate(() => window.__statusCalls)).toBe(1);
  await expect(page.locator('.pair-qr.expired')).toBeVisible({ timeout: 4000 });
  await page.waitForTimeout(1200);
  // only the single initial poll ever ran: no overlapping requests while hung, and none after expiry
  expect(await page.evaluate(() => window.__statusCalls)).toBe(1);
});

/** The agent's side of a pairing: a code good for `ms`, claimed (or not) shortly before it ends. */
const pairing = (page, ms, claimed) => page.evaluate(([ms, claimed]) => {
  const json = (o) => Promise.resolve(new Response(JSON.stringify(o), { headers: { 'Content-Type': 'application/json' } }));
  const real = window.fetch.bind(window), expiresAt = Date.now() + ms;
  window.__attempt = window.__attempt || 0; // counts on when the expiry is changed, as the agent does
  window.__cancelled = window.__cancelled || [];
  window.fetch = (url, init) => {
    const u = String(url);
    if (u === '/api/pair/start') return json({ enabled: true, pc: 'Desk', qr: '<svg></svg>', appQr: '<svg></svg>', check: '42', hosts: ['192.0.2.1'], port: 8767, link: 'phonebox://pair', attempt: ++window.__attempt, claims: 0, expiresAt });
    if (u === '/api/pair/status') return json({ claims: claimed && Date.now() > expiresAt - 200 ? 1 : 0 });
    if (u.startsWith('/api/pair/cancel')) { window.__cancelled.push(u.split('=')[1]); return json({}); }
    return real(url, init);
  };
}, [ms, claimed]);

test('a second pairing over an open one keeps its countdown, and the first is cancelled', async ({ page }) => {
  await open(page);
  await pairing(page, 60000, false);
  await page.evaluate(async () => { await pairOverWifi(); await pairOverWifi(); });
  const left = page.locator('.pair-qr small b').last();
  await expect(left).toContainText(/0:\d\d/);
  const first = await left.textContent();
  await expect.poll(() => left.textContent(), { timeout: 4000 }).not.toBe(first);
  expect(await page.evaluate(() => window.__cancelled)).toEqual(['1']);
});

test('a phone that takes the code in its last second is still seen', async ({ page }) => {
  await open(page);
  await pairing(page, 1500, true);
  await page.evaluate(() => pairOverWifi());
  await expect(page.locator('#modal')).toBeVisible();
  await expect(page.locator('#modal')).toBeHidden({ timeout: 5000 });
});

test('a code that has run out can be replaced in the same window', async ({ page }) => {
  await open(page);
  await pairing(page, 1200, false);
  await page.evaluate(() => { if ($('modal').hidden) pairOverWifi(); });
  await expect(page.locator('.pair-qr.expired')).toBeVisible({ timeout: 4000 });
  await expect(page.locator('.pair-qr.expired')).toContainText('This code has run out.');
  await pairing(page, 60000, false); // the next code is good for a minute
  await page.locator('#pairNewCode').click();
  await expect(page.locator('#pairNewCode')).toHaveCount(0);
  await expect(page.locator('.pair-qrs')).toBeVisible();
  expect(await page.evaluate(() => window.__cancelled)).toEqual(['1']); // the old code is taken back, the new one is not
  await expect(page.locator('.pair-qr.expired')).toHaveCount(0);
  await page.locator('#modalClose').click();
  await expect.poll(() => page.evaluate(() => window.__cancelled)).toEqual(['1', '2']); // it was the second one that was shown
});
