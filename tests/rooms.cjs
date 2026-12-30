// node tests/rooms.cjs [port]  (requires an already-running local server)
'use strict';
const assert = require('node:assert/strict');
const { randomUUID } = require('node:crypto');
const { test } = require('node:test');

const port = Number(process.argv[2] ?? 41938);
assert(Number.isInteger(port) && port > 0 && port <= 65535, 'Invalid port');
const base = `http://127.0.0.1:${port}/v1/rooms`;
const game = 'test-' + randomUUID().replaceAll('-', '').slice(0, 24);
const host = { game, name: 'Evening game', port: 38451, protocol: 'udp' };
const route = (id, action) => `/${encodeURIComponent(id)}/${action}`;

async function request(path, { token, body, type = 'application/json' } = {}) {
  const headers = {};
  if (token) headers.authorization = 'Bearer ' + token;
  if (body !== undefined) headers['content-type'] = type;
  const res = await fetch(base + path, {
    method: path.startsWith('?') ? 'GET' : 'POST', headers,
    body: typeof body === 'string' ? body : JSON.stringify(body),
    redirect: 'error', signal: AbortSignal.timeout(5000)
  });
  const text = await res.text();
  return { status: res.status, ok: res.ok, data: text && res.ok ? JSON.parse(text) : null };
}

async function list(tag = game) {
  const { status, data } = await request('?game=' + encodeURIComponent(tag));
  assert.equal(status, 200);
  const rooms = data.rooms ?? data;
  assert(Array.isArray(rooms) && rooms.length <= 30);
  for (const room of rooms) assert.deepEqual(Object.keys(room).sort(), ['id', 'name', 'protocol']);
  return rooms;
}

async function create(t, fields) {
  const { status, data } = await request('', { body: { ...host, ...fields } });
  assert.equal(status, 201);
  assert(typeof data.id === 'string' && data.id && typeof data.token === 'string' && data.token);
  t.after(async () => { await request(route(data.id, 'close'), { token: data.token }); });
  assert.equal(data.heartbeatSeconds, 45);
  return data;
}

async function race(id, expected, hosts) {
  const join = () => request(route(id, 'join'));
  const attempts = await Promise.all(Array.from({ length: 6 }, join));
  assert.equal(attempts.filter(r => r.status === 200).length, 1);
  assert.equal(attempts.filter(r => r.status === 409).length, 5);
  const guest = attempts.find(r => r.ok).data;
  assert.equal(guest.ip, '127.0.0.1');
  assert.equal(guest.port, expected.port);
  assert.equal(guest.protocol, expected.protocol);
  assert(typeof guest.token === 'string' && guest.token && !hosts.includes(guest.token));
  assert.equal((await join()).status, 409);
  return guest.token;
}

test('public discovery, private codes, exclusive joins and per-room host authority', async t => {
  const a = await create(t, {});
  const b = await create(t, { name: 'Friends', protocol: 'tcp', port: 65535, private: true });
  const c = await create(t, { game: game + '-b', name: 'Other', port: 1024 });
  assert.equal(new Set([a.id, b.id, c.id]).size, 3);
  const hosts = [a.token, b.token, c.token];
  assert.equal(new Set(hosts).size, 3);
  assert(typeof b.code === 'string' && b.code.length === 8);
  const other = [{ id: c.id, name: 'Other', protocol: 'udp' }];
  assert.deepEqual(await list(game + '-b'), other);
  assert.deepEqual(await list(), [{ id: a.id, name: host.name, protocol: 'udp' }]);

  const guest = await race(b.code, { port: 65535, protocol: 'tcp' }, hosts);
  for (const action of ['heartbeat', 'close']) {
    for (const [room, token] of [[a], [a, b.token], [b, a.token], [b, guest], [a, guest]]) {
      const { status } = await request(route(room.id, action), { token });
      assert([401, 403, 404].includes(status), `Unauthorized ${action} returned ${status}`);
    }
  }
  for (const room of [a, b]) assert((await request(route(room.id, 'heartbeat'), room)).ok);
  assert.deepEqual(await list(), [{ id: a.id, name: host.name, protocol: 'udp' }]);
  assert.notEqual(await race(a.id, host, hosts), guest);
  assert.deepEqual(await list(), []);
  assert((await request(route(a.id, 'close'), a)).ok);
  assert((await request(route(b.id, 'heartbeat'), b)).ok);
  assert.deepEqual(await list(game + '-b'), other);
  assert((await request(route(c.id, 'close'), c)).ok);
  assert.deepEqual(await list(game + '-b'), []);
  assert([404, 409].includes((await request(route(c.id, 'join'))).status));
});

test('reject invalid room data without creating a public listing', async () => {
  const json = JSON.stringify(host);
  const cases = [
    { game: '' }, { game: 'BAD!' }, { game: 'x'.repeat(33) },
    { name: '' }, { name: 'x'.repeat(25) }, { name: 'bad/name' },
    { port: '1048' }, { port: 1023 }, { port: 65536 }, { port: 1024.5 }, { protocol: 'ftp' }
  ].map(fields => ({ body: { ...host, ...fields } }));
  cases.push({ body: '{' }, { body: json.padEnd(513) }, { body: json, type: 'text/plain' });
  for (const input of cases) {
    const r = await request('', input);
    if (r.ok && r.data?.id) await request(route(r.data.id, 'close'), r.data);
    assert([400, 413, 415, 422].includes(r.status), `Expected rejection for ${JSON.stringify(input)}, got ${r.status}`);
  }
  assert.deepEqual(await list(), []);
});
