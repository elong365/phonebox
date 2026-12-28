// LightOf unit test — pure function, no dependencies
// Run: node tools/ui-tests/lightof.spec.js

const LIGHT_FRESH_MS = 600_000; // 10 minutes

function lightOf(sessions, pending = 0, now = Date.now()) {
  let amber = false;
  let needsYou = false;
  for (const s of sessions || []) {
    if (s.tool !== 'workbuddy') continue;
    if (s.waitingFor) { needsYou = true; continue; }
    if (s.status === 'waiting' || s.status === 'failed' || s.outcome === 'failed') return 'red';
    if (s.status === 'unknown') return 'red';
    if (s.status === 'busy' || s.status === 'shell') { amber = true; continue; }
    if (s.status === 'completed' || s.status === 'stopped' || s.status === 'idle') {
      const age = s.since > 0 ? now - s.since : -1;
      if (age >= 0 && age < LIGHT_FRESH_MS) { amber = true; continue; }
      if (s.pid != null && s.recent === false) return 'red';
    }
  }
  if (needsYou || pending > 0) return 'needs-you';
  return amber ? 'amber' : 'green';
}

const t = (name, fn) => { try { fn(); console.log('  PASS', name); } catch (e) { console.log('  FAIL', name, '-', e.message); process.exitCode = 1; } };
const eq = (a, b) => { if (a !== b) throw new Error(`expected ${JSON.stringify(b)}, got ${JSON.stringify(a)}`); };
const now = 1_800_000_000_000;
const session = (overrides) => ({ id: 'workbuddy:test', tool: 'workbuddy', name: 'test', project: 'test', status: 'busy', since: now - 60_000, waitingFor: null, pid: 100, recent: true, ...overrides });

console.log('lightOf four-state tests:');

// needs-you
t('waitingFor permission returns needs-you', () => eq(lightOf([session({ waitingFor: 'permission' })], 0, now), 'needs-you'));
t('waitingFor form returns needs-you', () => eq(lightOf([session({ waitingFor: 'form' })], 0, now), 'needs-you'));
t('waitingFor silent returns needs-you', () => eq(lightOf([session({ waitingFor: 'silent:300' })], 0, now), 'needs-you'));
t('pending > 0 returns needs-you', () => eq(lightOf([session()], 1, now), 'needs-you'));
t('needs-you beats amber', () => eq(lightOf([session({ waitingFor: 'permission', status: 'busy' })], 0, now), 'needs-you'));

// red
t('status waiting returns red', () => eq(lightOf([session({ status: 'waiting' })], 0, now), 'red'));
t('status failed returns red', () => eq(lightOf([session({ status: 'failed' })], 0, now), 'red'));
t('outcome failed returns red', () => eq(lightOf([session({ status: 'completed', outcome: 'failed' })], 0, now), 'red'));
t('status unknown returns red', () => eq(lightOf([session({ status: 'unknown' })], 0, now), 'red'));
t('stale feed returns red', () => eq(lightOf([session({ status: 'completed', since: now - 900_000, recent: false, pid: 100 })], 0, now), 'red'));

// amber
t('status busy returns amber', () => eq(lightOf([session({ status: 'busy' })], 0, now), 'amber'));
t('status shell returns amber', () => eq(lightOf([session({ status: 'shell' })], 0, now), 'amber'));
t('recently completed returns amber', () => eq(lightOf([session({ status: 'completed', since: now - 120_000 })], 0, now), 'amber'));

// green
t('no sessions returns green', () => eq(lightOf([], 0, now), 'green'));
t('non-workbuddy sessions return green', () => eq(lightOf([{ tool: 'claude', status: 'busy' }], 0, now), 'green'));
t('old completed with pid and recent returns green', () => eq(lightOf([session({ status: 'completed', since: now - 900_000, recent: true, pid: 100 })], 0, now), 'green'));

console.log('Done.');
