// node tests/direct.cjs [directory-port]   No external interfaces or fixed game ports.
'use strict';
const assert = require('node:assert/strict');
const { randomUUID } = require('node:crypto');
const dgram = require('node:dgram');
const { once } = require('node:events');
const net = require('node:net');
const { test } = require('node:test');

const ip = '127.0.0.1';
const directoryPort = Number(process.argv[2] ?? 41938);
assert(Number.isInteger(directoryPort) && directoryPort > 0 && directoryPort <= 65535);
const base = `http://${ip}:${directoryPort}/v1/rooms`;

async function directory(path, init = {}, status) {
  const res = await fetch(base + path, {
    redirect: 'error', signal: AbortSignal.timeout(5000), ...init
  });
  const body = await res.text();
  assert(status ? res.status === status : res.ok, `${path} returned HTTP ${res.status}`);
  return body && JSON.parse(body);
}

async function udp(t, signal) {
  async function bind() {
    const socket = dgram.createSocket('udp4');
    const ready = once(socket, 'listening', { signal });
    socket.bind(0, ip);
    await ready;
    t.after(() => socket.close());
    return socket;
  }
  const host = await bind();
  const guest = await bind();
  async function send(from, to, destination, payload) {
    const received = once(to, 'message', { signal });
    from.send(payload, destination.port, destination.address);
    const [message, peer] = await received;
    assert.deepEqual(message, payload);
    assert.equal(peer.address, ip);
    assert.equal(peer.port, from.address().port);
    return peer;
  }
  return {
    port: host.address().port,
    connect: ({ ip: address, port }) => async (move, reply) => {
      const peer = await send(guest, host, { address, port }, move);
      await send(host, guest, peer, reply);
    }
  };
}

async function tcp(t, signal) {
  const server = net.createServer();
  const ready = once(server, 'listening', { signal });
  server.listen(0, ip);
  await ready;
  t.after(() => server.close());
  async function send(from, to, payload) {
    from.write(payload);
    let packet;
    while ((packet = to.read(payload.length)) === null) {
      assert(!to.readableEnded, 'Direct TCP connection ended early');
      await once(to, 'readable', { signal });
    }
    assert.deepEqual(packet, payload);
  }
  return {
    port: server.address().port,
    async connect(endpoint) {
      const accepted = once(server, 'connection', { signal });
      const guest = net.createConnection({ host: endpoint.ip, port: endpoint.port, localAddress: ip });
      t.after(() => guest.destroy());
      const [[host]] = await Promise.all([accepted, once(guest, 'connect', { signal })]);
      t.after(() => host.destroy());
      assert.equal(host.remoteAddress, ip);
      assert.equal(host.remotePort, guest.localPort);
      return async (move, reply) => {
        await send(guest, host, move);
        await send(host, guest, reply);
      };
    }
  };
}

for (const protocol of ['udp', 'tcp']) {
  test(`${protocol} traffic survives removal from discovery`, async t => {
    const sockets = await (protocol === 'udp' ? udp : tcp)(t, AbortSignal.timeout(15000));
    const game = 'direct-' + randomUUID().slice(0, 20);
    const name = 'Loopback ' + protocol;
    const room = await directory('', {
      method: 'POST', headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ game, name, protocol, port: sockets.port })
    }, 201);
    const id = '/' + encodeURIComponent(room.id);
    const close = (direct = false) => {
      const headers = { Authorization: 'Bearer ' + room.token };
      if (direct) headers['X-3DS-Connection'] = 'direct';
      return directory(id + '/close', { method: 'POST', headers }, 200);
    };
    let closed = false;
    t.after(async () => { if (!closed) await close(); });
    async function list() {
      const data = await directory('?game=' + game, {}, 200);
      return data.rooms ?? data;
    }
    const rooms = await list();
    assert.deepEqual(rooms, [{ id: room.id, name, protocol }]);
    const endpoint = await directory('/' + encodeURIComponent(rooms[0].id) + '/join', { method: 'POST' }, 200);
    assert.equal(endpoint.ip, ip);
    assert.equal(endpoint.port, sockets.port);
    assert.equal(endpoint.protocol, protocol);
    const exchange = await sockets.connect(endpoint);
    await exchange(Buffer.from([1, 0, 25, 44]), Buffer.from([2, 0, 25, 44]));
    // Report only after a verified exchange in both directions. Failure
    // cleanup above closes the room without claiming a successful handoff.
    await close(true);
    closed = true;
    assert.deepEqual(await list(), []);
    await exchange(Buffer.from([1, 1, 90, 17]), Buffer.from([2, 1, 90, 17]));
  });
}
