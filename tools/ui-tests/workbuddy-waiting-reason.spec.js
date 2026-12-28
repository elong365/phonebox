const { test, expect } = require('@playwright/test');

// WB-03c: a WorkBuddy row shows what it is waiting for, read from its own pending approval card.
// Only WorkBuddy rows wear this — other tools' waitingFor fields are never read here.

async function load(page, language = 'en') {
  await page.goto('/panel/');
  await page.evaluate((lang) => {
    localStorage.clear();
    localStorage.setItem('pb-demo-config', JSON.stringify({
      night: { enabled: false }, rules: [], shortcuts: [],
      display: { language: lang },
      pages: [{ id: 'one', title: 'One', widgets: [{ id: 's', type: 'sessions', x: 0, y: 0, w: 7, h: 6, options: {} }] }],
    }));
  }, language);
  await page.reload();
}

const setRows = (page, rows) => page.evaluate(async (list) => {
  const { D, emit, agentClock } = await import('/panel/main.js');
  window.onAppPause(true);
  const now = agentClock();
  D.work = {
    sessions: list.map((s, i) => ({
      id: 'workbuddy:' + s.name, tool: s.tool || 'workbuddy', name: s.name, project: 'p', status: s.status,
      since: now - (s.age ?? 5000), startedAt: now - 60000, heartbeat: now,
      recent: s.recent ?? s.status !== 'unknown', outcome: s.outcome || null,
    })),
    workbuddy: { installed: true, approvals: false, sessions: true },
  };
  emit('work');
}, rows);

const askApproval = async (page, sample) => page.evaluate(async (s) => {
  window.PhoneBoxDemo.ask(s);
  await (await import('/panel/main.js')).loadApprovals();
}, sample);

test('a WorkBuddy row with a permission approval shows "Waiting for permission"', async ({ page }) => {
  await load(page);
  await setRows(page, [{ name: 's1', status: 'busy' }]);
  await askApproval(page, { source: 'WorkBuddy', session: 's1', kind: 'permission', tool: 'Edit a file', detail: 'src/app.ts' });
  await expect(page.locator('button.sess .sess-meta')).toContainText('Waiting for permission');
});

test('a WorkBuddy row with a form approval shows "Waiting for form"', async ({ page }) => {
  await load(page);
  await setRows(page, [{ name: 's2', status: 'busy' }]);
  await askApproval(page, { source: 'WorkBuddy', session: 's2', kind: 'question', tool: 'Question', detail: 'Which branch?' });
  await expect(page.locator('button.sess .sess-meta')).toContainText('Waiting for form');
});

test('a WorkBuddy row with no approval shows no waiting reason', async ({ page }) => {
  await load(page);
  await setRows(page, [{ name: 's3', status: 'busy' }]);
  await expect(page.locator('button.sess .sess-meta')).not.toContainText('Waiting for');
});

test('a non-WorkBuddy row does not show a waiting reason even with a matching approval', async ({ page }) => {
  await load(page);
  // a Claude row with a matching approval must not show a waiting reason
  await setRows(page, [{ name: 's4', status: 'busy', tool: 'claude' }]);
  await askApproval(page, { source: 'Claude Code', session: 's4', kind: 'permission', tool: 'Run a command', detail: 'git push' });
  await expect(page.locator('button.sess .sess-meta')).not.toContainText('Waiting for');
});

test('a WorkBuddy row with an approval from another tool does not show a waiting reason', async ({ page }) => {
  await load(page);
  await setRows(page, [{ name: 's5', status: 'busy' }]);
  // approval source is Claude Code, not WorkBuddy — isWorkBuddyApproval returns false
  await askApproval(page, { source: 'Claude Code', session: 's5', kind: 'permission', tool: 'Run a command', detail: 'npm test' });
  await expect(page.locator('button.sess .sess-meta')).not.toContainText('Waiting for');
});

test('waiting reason is translated', async ({ page }) => {
  await load(page, 'de');
  await setRows(page, [{ name: 's6', status: 'busy' }]);
  await askApproval(page, { source: 'WorkBuddy', session: 's6', kind: 'permission', tool: 'Edit a file', detail: 'x' });
  await expect(page.locator('button.sess .sess-meta')).toContainText('Warte auf Genehmigung');
});

test('every language translates the waiting reason keys', async ({ page }) => {
  await load(page);
  const result = await page.evaluate(async () => {
    const I18n = window.PhoneBoxI18n;
    const { tp } = await import('/panel/main.js');
    const missing = [];
    for (const { code } of I18n.LANGUAGES) {
      if (code === 'en') continue;
      I18n.setLang(code);
      for (const text of ['Waiting for permission', 'Waiting for form']) {
        const out = tp(text);
        if (out === text) missing.push(`${code}: ${text}`);
      }
    }
    return missing;
  });
  expect(result).toEqual([]);
});
