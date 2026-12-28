const { test, expect } = require('@playwright/test');

// lightOf's four states, judged by the panel's own function — not a copy pasted
// into the test. Each case imports the real one from /panel/main.js inside
// page.evaluate, the way the other panel specs do, so a change in the panel
// can no longer slip past a test that still passes.

const now = 1_800_000_000_000;
const session = (overrides) => ({ id: 'workbuddy:test', tool: 'workbuddy', name: 'test', project: 'test', status: 'busy', since: now - 60_000, pid: 100, recent: true, ...overrides });

// One page, loaded once: the demo config only decides that the sessions widget is there.
test.beforeEach(async ({ page }) => {
  await page.addInitScript(() => {
    const config = JSON.stringify({
      night: { enabled: false }, rules: [], shortcuts: [], display: { language: 'en' },
      workBuddy: { sessions: true, showProgress: true },
      pages: [{ id: 'one', title: 'One', widgets: [{ id: 's', type: 'sessions', x: 0, y: 0, w: 7, h: 6, options: {} }] }],
    });
    localStorage.clear();
    localStorage.setItem('cfg', config);
    localStorage.setItem('pb-demo-config', config);
  });
  await page.goto('/panel/');
});

/** Run the real lightOf on the page against the given rows and pending count. */
const judge = (page, rows, pending) => page.evaluate(async ([list, pdg, t]) => {
  const { lightOf } = await import('/panel/main.js');
  return lightOf(list, pdg, t);
}, [rows.map(session), pending, now]);

test('pending > 0 with busy row returns needs-you', async ({ page }) => {
  expect(await judge(page, [{}], 1)).toBe('needs-you');
});
test('pending > 0 with completed row returns needs-you', async ({ page }) => {
  expect(await judge(page, [{ status: 'completed', since: now - 120_000 }], 1)).toBe('needs-you');
});
test('pending > 0 with no sessions returns needs-you', async ({ page }) => {
  expect(await judge(page, [], 1)).toBe('needs-you');
});
test('pending > 0 beats amber', async ({ page }) => {
  expect(await judge(page, [{ status: 'busy' }], 1)).toBe('needs-you');
});
test('pending > 0 with recently completed row returns needs-you', async ({ page }) => {
  expect(await judge(page, [{ status: 'completed', since: now - 60_000 }], 1)).toBe('needs-you');
});

// --- red: failure beats needs-you ---
test('status waiting returns red even with pending', async ({ page }) => {
  expect(await judge(page, [{ status: 'waiting' }], 1)).toBe('red');
});
test('status failed returns red even with pending', async ({ page }) => {
  expect(await judge(page, [{ status: 'failed' }], 1)).toBe('red');
});
test('outcome failed returns red even with pending', async ({ page }) => {
  expect(await judge(page, [{ status: 'completed', outcome: 'failed' }], 1)).toBe('red');
});
test('status unknown returns red even with pending', async ({ page }) => {
  expect(await judge(page, [{ status: 'unknown' }], 1)).toBe('red');
});
test('stale feed returns red even with pending', async ({ page }) => {
  expect(await judge(page, [{ status: 'completed', since: now - 900_000, recent: false, pid: 100 }], 1)).toBe('red');
});

// --- amber ---
test('status busy returns amber', async ({ page }) => {
  expect(await judge(page, [{ status: 'busy' }], 0)).toBe('amber');
});
test('status shell returns amber', async ({ page }) => {
  expect(await judge(page, [{ status: 'shell' }], 0)).toBe('amber');
});
test('recently completed returns amber', async ({ page }) => {
  expect(await judge(page, [{ status: 'completed', since: now - 120_000 }], 0)).toBe('amber');
});

// --- green ---
test('no sessions returns green', async ({ page }) => {
  expect(await judge(page, [], 0)).toBe('green');
});
test('non-workbuddy sessions return green', async ({ page }) => {
  expect(await judge(page, [{ tool: 'claude', status: 'busy' }], 0)).toBe('green');
});
test('old completed with pid and recent returns green', async ({ page }) => {
  expect(await judge(page, [{ status: 'completed', since: now - 900_000, recent: true, pid: 100 }], 0)).toBe('green');
});

// --- a silent chat must not read needs-you (only a pending prompt counts) ---
test('waitingFor silent does NOT trigger needs-you', async ({ page }) => {
  expect(await judge(page, [{ waitingFor: 'silent:300' }], 0)).toBe('amber');
});
test('waitingFor permission does NOT trigger needs-you', async ({ page }) => {
  expect(await judge(page, [{ waitingFor: 'permission' }], 0)).toBe('amber');
});
