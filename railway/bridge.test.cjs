const test = require('node:test');
const assert = require('node:assert/strict');
const { snapshot } = require('./bridge.cjs');

test('reads train data over loopback without writes or redirects', async () => {
  const paths = [];
  const result = await snapshot(8642, async (url, options) => {
    assert.equal(options.method, 'GET');
    assert.equal(options.redirect, 'error');
    const u = new URL(url);
    assert.equal(u.origin, 'http://127.0.0.1:8642');
    paths.push(u.pathname);
    if (u.pathname.startsWith('/transit/')) assert.equal(u.searchParams.get('type'), 'train');
    return { ok: true, json: async () => ({ path: u.pathname }) };
  });
  assert.deepEqual(paths, ['/ping','/state','/transit/stops','/transit/lines']);
  assert.equal(result.lines.path, '/transit/lines');
});

test('stops at a failed city query', async () => {
  let calls = 0;
  await assert.rejects(snapshot(8642, async () => {
    calls++;
    return { ok: calls === 1, status: 409, json: async () => ({}) };
  }), /state HTTP 409/);
  assert.equal(calls, 2);
});
