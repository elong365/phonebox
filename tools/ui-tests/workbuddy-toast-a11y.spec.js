// #852 B/D follow-ups: a tap toast must be operable without a pointer, and a 64-bit line total must survive
// the trip through Number (a bitwise operator would clamp it to signed 32 bits and print a negative).
const { test, expect } = require('@playwright/test');

const load = async (page) => {
  await page.goto('/panel/');
  await page.evaluate(() => {
    localStorage.clear();
    localStorage.setItem('pb-demo-config', JSON.stringify({
      night: { enabled: false }, rules: [], shortcuts: [], display: { language: 'en' },
      pages: [{ id: 'one', title: 'One', widgets: [{ type: 'sessions' }] }],
    }));
  });
  await page.reload();
  await page.evaluate(() => import('/panel/main.js'));
};

test('a toast with a tap action is keyboard operable', async ({ page }) => {
  await load(page);
  await page.evaluate(async () => {
    const m = await import('/panel/main.js');
    m.toast('tap me', 'ok', '', 20, () => { window.__tapped = (window.__tapped || 0) + 1; });
  });
  const t = page.locator('#toast');
  expect(await t.getAttribute('role')).toBe('button');
  expect(await t.getAttribute('tabindex')).toBe('0');
  await t.focus();
  await page.keyboard.press('Enter');
  expect(await page.evaluate(() => window.__tapped)).toBe(1);
  await page.keyboard.press(' ');
  expect(await page.evaluate(() => window.__tapped)).toBe(2);
});

test('a plain toast gives the a11y attributes back', async ({ page }) => {
  await load(page);
  await page.evaluate(async () => {
    const m = await import('/panel/main.js');
    m.toast('tap', 'ok', '', 20, () => {});
    m.toast('plain', 'ok');
  });
  const t = page.locator('#toast');
  expect(await t.getAttribute('role')).toBeNull();
  expect(await t.getAttribute('tabindex')).toBeNull();
});

test('a 64-bit line total is not coerced to 32 bits', async ({ page }) => {
  await load(page);
  await page.evaluate(async () => {
    const { D, emit } = await import('/panel/main.js');
    const base = D.work || { sessions: [], github: { user: null, notifications: 0, reviewRequests: [], myPrs: [], error: null },
      workbuddy: { installed: true, approvals: false, sessions: true } };
    D.work = { ...base, today: { tasksDone: 1, files: 2, additions: 2147483648, deletions: 5, live: 0 } };
    emit('work');
  });
  const txt = await page.locator('.wb-today').innerText();
  expect(txt).not.toContain('-2147483648');
  expect(txt).not.toContain('+-');
  // 2147483648 lines in compact form is 2147.5M, not a negative number
  expect(txt).toContain('2147');
});
