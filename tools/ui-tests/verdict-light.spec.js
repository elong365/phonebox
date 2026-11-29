const { test, expect } = require('@playwright/test');

// C6: the verdict band. Its colour must follow the sessions the panel holds, never animate, and show nothing at all
// before a work frame has arrived (a green band would claim "all clear" about a computer it cannot see).
test('the verdict band shows nothing until a work frame arrives', async ({ page }) => {
  await page.goto('/panel/');
  await page.evaluate(async () => {
    localStorage.clear();
    localStorage.setItem('pb-demo-config', JSON.stringify({ night: { enabled: false }, rules: [], shortcuts: [],
      display: { language: 'en' }, pages: [{ id: 'one', title: 'One', widgets: [] }] }));
  });
  await page.reload();
  await expect(page.locator('#verdict')).toBeHidden();
});

test('the verdict band turns red, amber and green with the sessions', async ({ page }) => {
  await page.goto('/panel/');
  await page.evaluate(async () => {
    localStorage.clear();
    localStorage.setItem('pb-demo-config', JSON.stringify({ night: { enabled: false }, rules: [], shortcuts: [],
      display: { language: 'en' }, pages: [{ id: 'one', title: 'One', widgets: [] }] }));
  });
  await page.reload();
  const set = (rows) => page.evaluate(async (list) => {
    const { D, emit, agentClock, paintVerdict } = await import('/panel/main.js');
    window.onAppPause(true);
    const now = agentClock();
    D.work = { sessions: list.map((s, i) => ({ id: 'workbuddy:' + i, tool: 'workbuddy', name: 's' + i, project: 'p',
      status: s.status, since: now - (s.age ?? 5000), startedAt: now - 60000, heartbeat: now, recent: s.status !== 'unknown', outcome: s.outcome || null })) };
    emit('work');
    paintVerdict();
  }, rows);
  const band = page.locator('#verdict');

  await set([{ status: 'busy' }]);
  await expect(band).toHaveAttribute('data-light', 'amber');
  await set([{ status: 'failed' }]);
  await expect(band).toHaveAttribute('data-light', 'red');
  await set([{ status: 'unknown' }]);
  await expect(band).toHaveAttribute('data-light', 'red');
  await set([{ status: 'completed', age: 3 * 3_600_000 }]);
  await expect(band).toHaveAttribute('data-light', 'green');
  await set([{ status: 'completed', age: 60_000 }]);
  await expect(band).toHaveAttribute('data-light', 'amber');
});

test('the verdict band never animates', async ({ page }) => {
  await page.goto('/panel/');
  await page.evaluate(async () => {
    localStorage.clear();
    localStorage.setItem('pb-demo-config', JSON.stringify({ night: { enabled: false }, rules: [], shortcuts: [],
      display: { language: 'en' }, pages: [{ id: 'one', title: 'One', widgets: [] }] }));
  });
  await page.reload();
  await page.evaluate(async () => {
    const { D, emit, agentClock, paintVerdict } = await import('/panel/main.js');
    const now = agentClock();
    D.work = { sessions: [{ id: 'workbuddy:1', tool: 'workbuddy', name: 's', project: 'p', status: 'busy', since: now - 5000, startedAt: now, heartbeat: now, recent: true, outcome: null }] };
    emit('work');
    paintVerdict();
  });
  const running = await page.evaluate(() => document.querySelectorAll('#verdict, #verdict *').length
    && [...document.querySelectorAll('#verdict, #verdict *')].flatMap((e) => e.getAnimations()).filter((a) => a.playState === 'running').length);
  expect(running).toBe(0);
  // and no CSS transition either: the colour must change at once, in one step
  const transition = await page.evaluate(() => getComputedStyle(document.getElementById('verdict')).transitionDuration);
  expect(['0s', '', '0s, 0s']).toContain(transition);
});

// The band must stay under the screens that own the whole display: the overview, the night screen and a session's
// detail sheet answer "what needs me" themselves, and over the overview's opaque fill a band on top reads as a stray
// line across its title. Checked through the computed stacking, not through the CSS text.
test('the verdict band stays under the overview, the night screen and a session sheet', async ({ page }) => {
  await page.goto('/panel/');
  const z = await page.evaluate(() => {
    const of = (sel) => {
      const el = document.querySelector(sel);
      return el ? Number(getComputedStyle(el).zIndex) : null;
    };
    // a session sheet is built on demand: mount one so its stacking can be read
    const backdrop = document.createElement('div');
    backdrop.className = 'session-backdrop';
    document.body.append(backdrop);
    const out = { verdict: of('#verdict'), overview: of('#overview'), night: of('#night'), sheet: of('.session-backdrop') };
    backdrop.remove();
    return out;
  });
  expect(z.verdict).not.toBeNull();
  if (z.overview != null) expect(z.verdict).toBeLessThan(z.overview);
  if (z.night != null) expect(z.verdict).toBeLessThan(z.night);
  if (z.sheet != null) expect(z.verdict).toBeLessThan(z.sheet);
});

// A band behind the pages would be invisible, which is the other way to get this wrong.
test('the verdict band still sits above the pages and their widgets', async ({ page }) => {
  await page.goto('/panel/');
  const z = await page.evaluate(() => ({
    verdict: Number(getComputedStyle(document.querySelector('#verdict')).zIndex),
    grid: Number(getComputedStyle(document.querySelector('.grid') || document.body).zIndex) || 0,
  }));
  expect(z.verdict).toBeGreaterThan(z.grid);
});
