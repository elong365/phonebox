// LightOf unit test — pure function, no dependencies
// Run: node tools/ui-tests/lightof.spec.js

const LIGHT_FRESH_MS = 600_000; // 10 minutes

function lightOf(sessions, pending = 0, now = Date.now()) {
  let amber = false;
  for (const s of sessions || []) {
    if (s.tool !== 'workbuddy') continue;
    // Failure wins over needs-you: see the priority in the doc comment above.
    if (s.status === 'waiting' || s.status === 'failed' || s.outcome === 'failed') return 'red';
    // a feed that stopped: the row's own badge says why, the dot says it needs looking at
    if (s.status === 'unknown') return 'red';
    if (s.status === 'busy' || s.status === 'shell') { amber = true; continue; }
    if (s.status === 'completed' || s.status === 'stopped' || s.status === 'idle') {
      // a row with no usable time cannot be judged fresh, and one whose clock is ahead of ours is not news either
      const age = s.since > 0 ? now - s.since : -1;
      if (age >= 0 && age < LIGHT_FRESH_MS) { amber = true; continue; }
      // A heartbeat that stopped is a feed that went quiet, not a finished turn: the agent judged it not recent, and
      // reaching green would let silence pass for calm. This check must come *after* the window above and never
      // before it: a turn that just finished is still `recent === false` once its heartbeat is 90 s old, and judging
      // that first would paint the finish red well inside the ten minutes it is meant to be amber.
      if (s.pid != null && s.recent === false) return 'red';
    }
  }
  // An unanswered prompt is the one thing that keeps the work from going on: a WorkBuddy chat sitting on a question is
  // exactly what this dot exists to say, and the row itself still reads `busy` while it waits. Only the caller's count
  // of WorkBuddy approvals counts — a Claude prompt must not paint this dot for a chat that is not on it.
  if (pending > 0) return 'needs-you';
  return amber ? 'amber' : 'green';
}

const t = (name, fn) => { try { fn(); console.log('  PASS', name); } catch (e) { console.log('  FAIL', name, '-', e.message); process.exitCode = 1; } };
const eq = (a, b) => { if (a !== b) throw new Error(`expected ${JSON.stringify(b)}, got ${JSON.stringify(a)}`); };
const now = 1_800_000_000_000;
const session = (overrides) => ({ id: 'workbuddy:test', tool: 'workbuddy', name: 'test', project: 'test', status: 'busy', since: now - 60_000, pid: 100, recent: true, ...overrides });

console.log('lightOf four-state tests:');

// --- needs-you (pending approval, no failure) ---
t('pending > 0 with busy row returns needs-you', () => eq(lightOf([session()], 1, now), 'needs-you'));
t('pending > 0 with completed row returns needs-you', () => eq(lightOf([session({ status: 'completed', since: now - 120_000 })], 1, now), 'needs-you'));
t('pending > 0 with no sessions returns needs-you', () => eq(lightOf([], 1, now), 'needs-you'));
t('pending > 0 beats amber', () => eq(lightOf([session({ status: 'busy' })], 1, now), 'needs-you'));
t('pending > 0 with recently completed row returns needs-you', () => eq(lightOf([session({ status: 'completed', since: now - 60_000 })], 1, now), 'needs-you'));

// --- red (failure beats needs-you) ---
t('status waiting returns red even with pending', () => eq(lightOf([session({ status: 'waiting' })], 1, now), 'red'));
t('status failed returns red even with pending', () => eq(lightOf([session({ status: 'failed' })], 1, now), 'red'));
t('outcome failed returns red even with pending', () => eq(lightOf([session({ status: 'completed', outcome: 'failed' })], 1, now), 'red'));
t('status unknown returns red even with pending', () => eq(lightOf([session({ status: 'unknown' })], 1, now), 'red'));
t('stale feed returns red even with pending', () => eq(lightOf([session({ status: 'completed', since: now - 900_000, recent: false, pid: 100 })], 1, now), 'red'));

// --- amber ---
t('status busy returns amber', () => eq(lightOf([session({ status: 'busy' })], 0, now), 'amber'));
t('status shell returns amber', () => eq(lightOf([session({ status: 'shell' })], 0, now), 'amber'));
t('recently completed returns amber', () => eq(lightOf([session({ status: 'completed', since: now - 120_000 })], 0, now), 'amber'));

// --- green ---
t('no sessions returns green', () => eq(lightOf([], 0, now), 'green'));
t('non-workbuddy sessions return green', () => eq(lightOf([{ tool: 'claude', status: 'busy' }], 0, now), 'green'));
t('old completed with pid and recent returns green', () => eq(lightOf([session({ status: 'completed', since: now - 900_000, recent: true, pid: 100 })], 0, now), 'green'));

// --- silent waitingFor does NOT trigger needs-you (reviewer point 2) ---
t('waitingFor silent does NOT trigger needs-you', () => eq(lightOf([session({ waitingFor: 'silent:300' })], 0, now), 'amber'));
t('waitingFor permission does NOT trigger needs-you', () => eq(lightOf([session({ waitingFor: 'permission' })], 0, now), 'amber'));

console.log('Done.');
