const { test, expect } = require('@playwright/test');

// The GitHub widget counters are controlled by options on the existing GitHub widget.
// With all counter options off and layout = lists (default), the widget shows today's card unchanged.
// The demo's work feed carries counters data when options are enabled.
const PAGES = (options, h = 8) => [{ id: 'gh', title: 'GitHub', icon: '', enabled: true,
  widgets: [{ id: 'g', type: 'github', x: 0, y: 0, w: 12, h, options }] }];

async function open(page, options, { h = 8, language } = {}) {
  // Capture console errors
  page.on('console', msg => {
    if (msg.type() === 'error') {
      console.log('Console error:', msg.text());
    }
  });
  await page.goto('/panel/');
  await page.evaluate(({ pages, language }) => {
    const cfg = JSON.parse(localStorage.getItem('pb-demo-config') || 'null') || {};
    const display = { ...(cfg.display || {}), ...(language ? { language } : {}) };
    localStorage.setItem('pb-demo-config', JSON.stringify({ ...cfg, display, pages, rules: [], shortcuts: cfg.shortcuts || [] }));
  }, { pages: PAGES(options, h), language });
  await page.reload();
  // Wait for the widget to be visible - check for either PR rows or counter row
  const layout = options?.layout || 'lists';
  const hasCounters = options?.countToReview === true || options?.countMyPrs === true || options?.countNeedsMe === true || options?.countCiFailed === true || options?.countMentions === true;
  if (layout === 'counters' && hasCounters) {
    // When layout is counters, wait for counter row
    await expect(page.locator('.w-github .gh-counters')).toBeVisible();
  } else {
    // Otherwise wait for PR rows
    await expect(page.locator('.w-github .gh-pr .rp').first()).toBeVisible();
  }
}

// Helper to check if counter row is visible
function counterRow(page) {
  return page.locator('.w-github .gh-counters');
}

// Helper to get counter values
function toReviewCounter(page) {
  return page.locator('.w-github .gh-counters .gh-counter', { hasText: 'To review' });
}

function myPrsCounter(page) {
  return page.locator('.w-github .gh-counters .gh-counter', { hasText: /My PRs|PR'larım/ });
}

function needsMeCounter(page) {
  return page.locator('.w-github .gh-counters .gh-counter', { hasText: /Needs me|Beni gerektiren/ });
}

function ciFailedCounter(page) {
  return page.locator('.w-github .gh-counters .gh-counter', { hasText: /CI failed|CI başarısız/ });
}

function mentionsCounter(page) {
  return page.locator('.w-github .gh-counters .gh-counter', { hasText: /Mentions|Bahsetmeler/ });
}

// Helper to check list sections
function reviewRequestsSection(page) {
  return page.locator('.w-github .gh-sec', { hasText: 'Review requests' });
}

function myPullRequestsSection(page) {
  return page.locator('.w-github .gh-sec', { hasText: 'My pull requests' });
}

test('with all counter options off, counter row is hidden and today card is shown', async ({ page }) => {
  await open(page, {});
  // Counter row should exist but be hidden
  await expect(counterRow(page)).not.toBeVisible();
  // Should show the default lists layout
  await expect(reviewRequestsSection(page)).toBeVisible();
  await expect(myPullRequestsSection(page)).toBeVisible();
});

test('with countToReview on, the To review counter shows me / team values', async ({ page }) => {
  await open(page, { countToReview: true });
  await expect(counterRow(page)).toBeVisible();
  const tr = toReviewCounter(page);
  await expect(tr).toBeVisible();
  await expect(tr.locator('.gh-c-value')).toHaveText('3 me / 2 team');
});

test('with countToReview on and unavailable, shows unavailable', async ({ page }) => {
  const testWork = {
    user: 'octocat',
    notifications: 7,
    error: null,
    updatedAt: Date.now() - 90000,
    reviewRequests: [],
    myPrs: [],
    notificationItems: [],
    counters: {
      toReview: { me: 3, team: 2, available: false },
      myPrs: 4,
      needsMe: { changesRequested: 1, unansweredThreads: 1 },
      ciFailed: 1,
      mentions: 2
    }
  };
  await open(page, { countToReview: true });
  // Use applyState to stub the panel state and override fetch
  await page.evaluate(async (testWork) => {
    const main = await import('/panel/main.js');
    // Override fetch first to prevent demo from returning default data
    const origFetch = window.fetch;
    window.fetch = async (input, init) => {
      const url = typeof input === 'string' ? input : input.url;
      if (typeof url === 'string' && url.includes('/api/work')) {
        return new Response(JSON.stringify({ work: testWork }), {
          headers: { 'Content-Type': 'application/json' }
        });
      }
      return origFetch(input, init);
    };
    // Apply state
    main.applyState({
      ts: Date.now(),
      evSeq: 0,
      work: { github: testWork }
    });
    // Also set D.work directly
    main.D.work = { github: testWork };
    // Trigger an update
    main.emit('work');
  }, testWork);
  await expect(counterRow(page)).toBeVisible();
  const tr = toReviewCounter(page);
  await expect(tr).toBeVisible();
  // Should show the unavailable translation, not "0" and not the me/team format
  await expect(tr.locator('.gh-c-value')).toHaveText(/unavailable/);
});

test('with countMyPrs on, My PRs counter shows the count', async ({ page }) => {
  await open(page, { countMyPrs: true });
  await expect(counterRow(page)).toBeVisible();
  const mp = myPrsCounter(page);
  await expect(mp).toBeVisible();
  await expect(mp.locator('.gh-c-value')).toHaveText('4');
});

test('with countNeedsMe on, Needs me counter shows the sum', async ({ page }) => {
  await open(page, { countNeedsMe: true });
  await expect(counterRow(page)).toBeVisible();
  const nm = needsMeCounter(page);
  await expect(nm).toBeVisible();
  // changesRequested: 1 + unansweredThreads: 1 = 2
  await expect(nm.locator('.gh-c-value')).toHaveText('2');
});

test('with countCiFailed on, CI failed counter shows the count', async ({ page }) => {
  await open(page, { countCiFailed: true });
  await expect(counterRow(page)).toBeVisible();
  const cf = ciFailedCounter(page);
  await expect(cf).toBeVisible();
  await expect(cf.locator('.gh-c-value')).toHaveText('1');
});

test('with countMentions on, Mentions counter shows the count', async ({ page }) => {
  await open(page, { countMentions: true });
  await expect(counterRow(page)).toBeVisible();
  const mt = mentionsCounter(page);
  await expect(mt).toBeVisible();
  await expect(mt.locator('.gh-c-value')).toHaveText('2');
});

test('with all counters on, all counter elements are visible', async ({ page }) => {
  await open(page, { countToReview: true, countMyPrs: true, countNeedsMe: true, countCiFailed: true, countMentions: true });
  await expect(counterRow(page)).toBeVisible();
  await expect(toReviewCounter(page)).toBeVisible();
  await expect(myPrsCounter(page)).toBeVisible();
  await expect(needsMeCounter(page)).toBeVisible();
  await expect(ciFailedCounter(page)).toBeVisible();
  await expect(mentionsCounter(page)).toBeVisible();
});

test('layout counters: only counters shown, no lists', async ({ page }) => {
  await open(page, { countToReview: true, countMyPrs: true, layout: 'counters' });
  await expect(counterRow(page)).toBeVisible();
  await expect(reviewRequestsSection(page)).not.toBeVisible();
  await expect(myPullRequestsSection(page)).not.toBeVisible();
});

test('layout counters falls back to lists when no counter options are on', async ({ page }) => {
  await open(page, { layout: 'counters' });
  // With no counter options on, it should fall back to lists
  await expect(counterRow(page)).not.toBeVisible();
  await expect(reviewRequestsSection(page)).toBeVisible();
  await expect(myPullRequestsSection(page)).toBeVisible();
});

test('layout counters+lists: both counters and lists shown', async ({ page }) => {
  await open(page, { countToReview: true, countMyPrs: true, layout: 'counters+lists' });
  await expect(counterRow(page)).toBeVisible();
  await expect(reviewRequestsSection(page)).toBeVisible();
  await expect(myPullRequestsSection(page)).toBeVisible();
});

test('layout lists (default): counters shown when enabled, lists always shown', async ({ page }) => {
  await open(page, { countToReview: true, countMyPrs: true, layout: 'lists' });
  await expect(counterRow(page)).toBeVisible();
  await expect(reviewRequestsSection(page)).toBeVisible();
  await expect(myPullRequestsSection(page)).toBeVisible();
});

test('counters speak the panel language (Turkish)', async ({ page }) => {
  await open(page, { countToReview: true, countMyPrs: true, countNeedsMe: true, countCiFailed: true, countMentions: true }, { language: 'tr' });
  await expect(counterRow(page)).toBeVisible();
  // Check that the counter labels are in Turkish
  const trCounter = page.locator('.w-github .gh-counters .gh-counter').filter({ hasText: 'İncelemek için' });
  await expect(trCounter).toBeVisible();
  const mpCounter = page.locator('.w-github .gh-counters .gh-counter').filter({ hasText: 'PR' });
  await expect(mpCounter).toBeVisible();
  const nmCounter = page.locator('.w-github .gh-counters .gh-counter').filter({ hasText: 'Beni gerektiren' });
  await expect(nmCounter).toBeVisible();
  const cfCounter = page.locator('.w-github .gh-counters .gh-counter').filter({ hasText: 'CI başarısız' });
  await expect(cfCounter).toBeVisible();
  const mtCounter = page.locator('.w-github .gh-counters .gh-counter').filter({ hasText: 'Bahsetmeler' });
  await expect(mtCounter).toBeVisible();
});

test('short widget (h=3) with counters still shows compact counter row', async ({ page }) => {
  await open(page, { countToReview: true, countMyPrs: true }, { h: 3 });
  await expect(counterRow(page)).toBeVisible();
});

test('counters+lists with h=3 ensures lists have at least 1 row each', async ({ page }) => {
  await open(page, { countToReview: true, countMyPrs: true, countNeedsMe: true, layout: 'counters+lists' }, { h: 3 });
  await expect(counterRow(page)).toBeVisible();
  // Lists should still have at least 1 row each if space remains
  await expect(reviewRequestsSection(page)).toBeVisible();
  await expect(myPullRequestsSection(page)).toBeVisible();
});

test('PR list rows are rendered when counters are shown', async ({ page }) => {
  await open(page, { countToReview: true, layout: 'lists' });
  // PR rows should still be rendered
  const prRow = page.locator('.w-github .gh-pr', { hasText: 'api#409' });
  await expect(prRow).toBeVisible();
});

test('counters are tappable filter chips', async ({ page }) => {
  await open(page, { countToReview: true, countMyPrs: true, countNeedsMe: true, countCiFailed: true, countMentions: true });
  const counter = toReviewCounter(page);
  // The chips are buttons (keyboard-reachable) and carry aria-pressed
  await expect(counter).toHaveJSProperty('tagName', 'BUTTON');
  await expect(counter).toHaveAttribute('aria-pressed', 'false');
});

test('the All chip shows everything and resets a filter', async ({ page }) => {
  await open(page, { countToReview: true, countMyPrs: true, countNeedsMe: true, countCiFailed: true, countMentions: true });
  const all = page.locator('.w-github .gh-counters .gh-counter', { hasText: 'All' });
  // The All chip sits first and starts selected (filter is null = show all)
  await expect(all).toBeVisible();
  await expect(all).toHaveAttribute('aria-pressed', 'true');
  // A filter chip press deselects All
  await needsMeCounter(page).click();
  await expect(all).toHaveAttribute('aria-pressed', 'false');
  await expect(needsMeCounter(page)).toHaveAttribute('aria-pressed', 'true');
  // Pressing All restores every section and reselects All
  await all.click();
  await expect(all).toHaveAttribute('aria-pressed', 'true');
  await expect(needsMeCounter(page)).toHaveAttribute('aria-pressed', 'false');
  await expect(page.locator('.w-github .gh-pr', { hasText: 'api#409' })).toBeVisible();
  await expect(reviewRequestsSection(page)).toBeVisible();
});

test('a chip filters the lists and a second tap clears it', async ({ page }) => {
  await open(page, { countToReview: true, countMyPrs: true, countNeedsMe: true, countCiFailed: true, countMentions: true });
  // Click "Needs me": the two PR ids behind the count (1 CHANGES_REQUESTED + 1 unreplied thread) stay
  await needsMeCounter(page).click();
  await expect(needsMeCounter(page)).toHaveAttribute('aria-pressed', 'true');
  await expect(page.locator('.w-github .gh-pr', { hasText: 'cli#53' })).toBeVisible();
  await expect(page.locator('.w-github .gh-pr', { hasText: 'api#409' })).toBeVisible();
  await expect(page.locator('.w-github .gh-pr', { hasText: 'web#1281' })).toHaveCount(0);
  await expect(reviewRequestsSection(page)).not.toBeVisible();
  await expect(page.locator('.w-github .gh-sec:not(.gh-nomatch):not(.gh-partial)', { hasText: 'Notifications' })).not.toBeVisible();
  // The section count shows the visible rows (2), matching the chip's total (2)
  await expect(myPullRequestsSection(page)).toContainText('2');
  await expect(needsMeCounter(page).locator('.gh-c-value')).toHaveText('2');
  // A second tap clears the filter and restores every section
  await needsMeCounter(page).click();
  await expect(needsMeCounter(page)).toHaveAttribute('aria-pressed', 'false');
  await expect(page.locator('.w-github .gh-pr', { hasText: 'api#409' })).toBeVisible();
  await expect(reviewRequestsSection(page)).toBeVisible();
});

test('the CI failed chip keeps only failing PRs', async ({ page }) => {
  await open(page, { countToReview: true, countMyPrs: true, countNeedsMe: true, countCiFailed: true, countMentions: true });
  await ciFailedCounter(page).click();
  await expect(ciFailedCounter(page)).toHaveAttribute('aria-pressed', 'true');
  await expect(page.locator('.w-github .gh-pr', { hasText: 'cli#53' })).toBeVisible();
  await expect(page.locator('.w-github .gh-pr', { hasText: 'api#409' })).toHaveCount(0);
  await expect(page.locator('.w-github .gh-pr', { hasText: 'web#1281' })).toHaveCount(0);
});

test('the Mentions chip keeps only mention notifications', async ({ page }) => {
  await open(page, { notifications: true, countToReview: true, countMyPrs: true, countNeedsMe: true, countCiFailed: true, countMentions: true });
  await mentionsCounter(page).click();
  await expect(mentionsCounter(page)).toHaveAttribute('aria-pressed', 'true');
  // Only the mention notification (acme/cli#61) stays; the review-requested and CI ones hide
  await expect(page.locator('.w-github .gh-pr', { hasText: 'cli#61' })).toBeVisible();
  await expect(page.locator('.w-github .gh-pr', { hasText: 'web#1288' })).toHaveCount(0);
  await expect(page.locator('.w-github .gh-pr', { hasText: 'Deploy failed on main' })).toHaveCount(0);
  await expect(reviewRequestsSection(page)).not.toBeVisible();
  await expect(myPullRequestsSection(page)).not.toBeVisible();
});

test('a chip with no matches shows the empty state', async ({ page }) => {
  const testWork = {
    user: 'octocat',
    notifications: 0,
    error: null,
    updatedAt: Date.now() - 90000,
    reviewRequests: [],
    myPrs: [],
    notificationItems: [],
    counters: {
      toReview: { me: 0, team: 0, available: true },
      myPrs: 0,
      needsMe: { changesRequested: 0, unansweredThreads: 0 },
      ciFailed: 0,
      mentions: 0
    }
  };
  await open(page, { countToReview: true, countMyPrs: true, countNeedsMe: true, countCiFailed: true, countMentions: true });
  await page.evaluate(async (testWork) => {
    const main = await import('/panel/main.js');
    main.applyState({ ts: Date.now(), evSeq: 0, work: { github: testWork } });
    main.D.work = { github: testWork };
    main.emit('work');
  }, testWork);
  await toReviewCounter(page).click();
  // Every section hides and the empty state appears
  await expect(reviewRequestsSection(page)).not.toBeVisible();
  await expect(myPullRequestsSection(page)).not.toBeVisible();
  await expect(page.locator('.w-github .gh-nomatch', { hasText: 'No notifications match' })).toBeVisible();
  // A count the list cannot reach never reads as empty: the hint row says the rest is on GitHub
});

test('a chip whose count exceeds the list says what is not shown', async ({ page }) => {
  await open(page, { countToReview: true, countMyPrs: true, countNeedsMe: true, countCiFailed: true, countMentions: true });
  await page.evaluate(async () => {
    const main = await import('/panel/main.js');
    const work = main.D.work;
    const counters = { ...work.github.counters, ciFailed: 30 };
    Object.defineProperty(main.D, 'work', { configurable: true, enumerable: true,
      get: () => ({ ...work, github: { ...work.github, counters } }) });
    main.emit('work');
  });
  await ciFailedCounter(page).click();
  // The chip says 30, the list holds the 2 failing PRs the demo sends: the hint names the gap
  await expect(ciFailedCounter(page).locator('.gh-c-value')).toHaveText('30');
  await expect(page.locator('.w-github .gh-partial span', { hasText: '30 on GitHub, not in this list' })).toBeVisible();
  // A second tap clears the filter and the hint goes with it
  await ciFailedCounter(page).click();
  await expect(page.locator('.w-github .gh-partial')).not.toBeVisible();
});

test('the Notifications heading stays hidden while the option is off', async ({ page }) => {
  await open(page, { countToReview: true, countMyPrs: true, countNeedsMe: true, countCiFailed: true, countMentions: true });
  // no notifications option: the section stays hidden even while chips filter
  await mentionsCounter(page).click();
  await expect(page.locator('.w-github .gh-sec:not(.gh-nomatch):not(.gh-partial)', { hasText: 'Notifications' })).not.toBeVisible();
});

test('the filtered list keeps its rows inside the card', async ({ page }) => {
  await open(page, { countToReview: true, countMyPrs: true, countNeedsMe: true, countCiFailed: true, countMentions: true }, { h: 3 });
  await needsMeCounter(page).click();
  const inside = await page.evaluate(() => {
    const box = document.querySelector('.w-github');
    const list = box.querySelector('.gh-lists');
    const cardBottom = box.getBoundingClientRect().bottom;
    // the list's own box ends inside the card, and its visible rows end inside the list's box:
    // the rows the card cannot fit are reached by scrolling, not clipped
    const rows = [...list.querySelectorAll('.gh-pr')].filter((r) => r.offsetParent !== null
      && r.getBoundingClientRect().top < list.getBoundingClientRect().bottom);
    return {
      rows: rows.length,
      withinList: rows.every((r) => r.getBoundingClientRect().bottom <= list.getBoundingClientRect().bottom + 1),
      listWithinCard: list.getBoundingClientRect().bottom <= cardBottom + 1,
      scrolls: list.scrollHeight > list.clientHeight,
    };
  });
  // the rows the card cannot fit are reached by scrolling, not clipped
  expect(inside.rows).toBeGreaterThan(0);
  expect(inside.withinList).toBe(true);
  expect(inside.listWithinCard).toBe(true);
  expect(inside.scrolls).toBe(true);
});

test('without a filter, empty lists keep their "nothing here" sections', async ({ page }) => {
  const testWork = {
    user: 'octocat',
    notifications: 0,
    error: null,
    updatedAt: Date.now() - 90000,
    reviewRequests: [],
    myPrs: [],
    notificationItems: [],
    counters: {
      toReview: { me: 0, team: 0, available: true },
      myPrs: 0,
      needsMe: { changesRequested: 0, unansweredThreads: 0 },
      ciFailed: 0,
      mentions: 0
    }
  };
  await open(page, { countToReview: true, countMyPrs: true, countNeedsMe: true, countCiFailed: true, countMentions: true });
  await page.evaluate(async (testWork) => {
    const main = await import('/panel/main.js');
    main.applyState({ ts: Date.now(), evSeq: 0, work: { github: testWork } });
    main.D.work = { github: testWork };
    main.emit('work');
  }, testWork);
  // No chip is active: the sections stay visible with their "nothing here" rows
  await expect(reviewRequestsSection(page)).toBeVisible();
  await expect(myPullRequestsSection(page)).toBeVisible();
  await expect(page.locator('.w-github .gh-pr', { hasText: 'No pending reviews' })).toBeVisible();
  await expect(page.locator('.w-github .gh-pr', { hasText: 'No open pull requests' })).toBeVisible();
  await expect(page.locator('.w-github .gh-nomatch', { hasText: 'No notifications match' })).not.toBeVisible();
});

test('the needs-me chip matches the exact PR ids behind its count', async ({ page }) => {
  await open(page, { countNeedsMe: true });
  const count = Number(await needsMeCounter(page).locator('.gh-c-value').textContent());
  await needsMeCounter(page).click();
  const rows = await page.locator('.w-github .gh-pr .rp').allTextContents();
  // 2 = 1 CHANGES_REQUESTED + 1 unreplied review thread; api#409 is APPROVED and only matches via needsMePrs
  expect(rows.length).toBe(count);
  expect(rows.some(s => s.includes('cli#53'))).toBe(true);
  expect(rows.some(s => s.includes('api#409'))).toBe(true);
});

test('an older agent without needsMePrs falls back to the CHANGES_REQUESTED decision', async ({ page }) => {
  await open(page, { countNeedsMe: true });
  await page.evaluate(async () => {
    const main = await import('/panel/main.js');
    const work = main.D.work;
    const counters = { ...work.github.counters };
    delete counters.needsMePrs;
    Object.defineProperty(main.D, 'work', { configurable: true, enumerable: true,
      get: () => ({ ...work, github: { ...work.github, counters } }) });
    main.emit('work');
  });
  await needsMeCounter(page).click();
  await expect(page.locator('.w-github .gh-pr', { hasText: 'cli#53' })).toBeVisible();
  await expect(page.locator('.w-github .gh-pr', { hasText: 'api#409' })).toHaveCount(0);
});

test('all filter chips stay on a single row', async ({ page }) => {
  await open(page, { countToReview: true, countMyPrs: true, countNeedsMe: true, countCiFailed: true, countMentions: true });
  const chips = counterRow(page).locator('.gh-counter');
  await expect(chips).toHaveCount(6); // All + 5 filter chips
  const tops = await chips.evaluateAll(els => els.map(el => el.getBoundingClientRect().top));
  expect(Math.max(...tops) - Math.min(...tops)).toBeLessThan(2);
});

test('switching a chip resets the scroll position', async ({ page }) => {
  await open(page, { countToReview: true, countMyPrs: true, countNeedsMe: true, countCiFailed: true, countMentions: true }, { h: 3 });
  const scrollTop = await page.evaluate(() => {
    const list = document.querySelector('.w-github .gh-lists');
    list.scrollTop = 40; // a scrolled position
    return list.scrollTop;
  });
  expect(scrollTop).toBe(40);
  await myPrsCounter(page).click();
  const after = await page.evaluate(() => document.querySelector('.w-github .gh-lists').scrollTop);
  expect(after).toBe(0);
});
