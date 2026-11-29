/**
 * Remote desktop end to end, against the real server, Postgres and a stub helper (there is no Windows helper here).
 *
 * The happy path: a parent attests, starts a session, the server tells the PC (over sync) to run the helper with a
 * single-use token and the quiet indicator on, the stub helper joins the host socket, the viewer joins over its
 * cookie-authenticated socket, frames flow host -> viewer and input flows viewer -> host, and ending the session
 * closes both. The walls: another family cannot start or view a session for this PC, a replayed or bad token is
 * refused, and starting is blocked until the account has attested.
 */
import assert from 'node:assert/strict';
import { after, before, describe, it } from 'node:test';
import { WebSocket } from 'ws';
import { startStubHelper } from './stub-helper.mjs';
import { Client, createKid, pairDevice, resetDatabase, signIn, startServer, type TestServer } from './helpers';

let server: TestServer;

before(async () => {
  await resetDatabase();
  server = await startServer();
});
after(async () => {
  await server.close();
});

/** Opens a viewer WebSocket with the parent's cookie and collects messages until `done` or a timeout. */
function openViewer(sid: string, cookie: string): {
  ws: WebSocket;
  texts: Record<string, unknown>[];
  binaries: number;
  send: (m: unknown) => void;
  waitText: (pred: (m: Record<string, unknown>) => boolean, ms?: number) => Promise<Record<string, unknown>>;
  waitBinary: (ms?: number) => Promise<void>;
} {
  const ws = new WebSocket(`${server.wsUrl}/api/remote/viewer/${sid}`, { headers: { cookie }, perMessageDeflate: false });
  ws.binaryType = 'nodebuffer';
  const texts: Record<string, unknown>[] = [];
  let binaries = 0;
  const waiters: Array<{ pred?: (m: Record<string, unknown>) => boolean; binary?: boolean; resolve: (m?: Record<string, unknown>) => void }> = [];
  ws.on('message', (data: Buffer, isBinary: boolean) => {
    if (isBinary) {
      binaries++;
      for (let i = waiters.length - 1; i >= 0; i--) if (waiters[i]!.binary) { waiters.splice(i, 1)[0]!.resolve(); }
      return;
    }
    let m: Record<string, unknown>;
    try { m = JSON.parse(data.toString('utf8')); } catch { return; }
    texts.push(m);
    for (let i = waiters.length - 1; i >= 0; i--) { const w = waiters[i]!; if (w.pred && w.pred(m)) { waiters.splice(i, 1); w.resolve(m); } }
  });
  const result = {
    ws,
    get texts() { return texts; },
    get binaries() { return binaries; },
    send: (m: unknown) => ws.send(JSON.stringify(m)),
    waitText: (pred: (m: Record<string, unknown>) => boolean, ms = 5000) =>
      new Promise<Record<string, unknown>>((resolve, reject) => {
        const hit = texts.find(pred);
        if (hit) return resolve(hit);
        const timer = setTimeout(() => reject(new Error('timed out waiting for a viewer message')), ms);
        waiters.push({ pred, resolve: (m) => { clearTimeout(timer); resolve(m!); } });
      }),
    waitBinary: (ms = 5000) =>
      new Promise<void>((resolve, reject) => {
        if (binaries > 0) return resolve();
        const timer = setTimeout(() => reject(new Error('timed out waiting for a frame')), ms);
        waiters.push({ binary: true, resolve: () => { clearTimeout(timer); resolve(); } });
      }),
  };
  return result as unknown as ReturnType<typeof openViewer>;
}

async function setupFamily(email: string): Promise<{ parent: Client; device: Client; deviceId: string }> {
  const parent = await signIn(server, email);
  const kidId = await createKid(parent, 'Max');
  const { device, deviceId } = await pairDevice(server, parent, kidId, 'windows', "Max's PC");
  return { parent, device, deviceId };
}

describe('remote desktop', () => {
  it('attestation gate, start/sync handshake, relay and end', async () => {
    const { parent, device, deviceId } = await setupFamily('rd-parent@test.dev');

    // Blocked until the parent attests.
    const blocked = await parent.post(`/api/devices/${deviceId}/remote`, { mode: 'control' });
    assert.equal(blocked.status, 403);
    assert.equal(blocked.body.needsAttestation, true);

    // /api/me reflects the un-attested state, then attest.
    assert.equal((await parent.get('/api/me')).body.account.guardianAttestedAt, null);
    const attested = await parent.post('/api/account/attest');
    assert.equal(attested.status, 200);
    assert.ok(attested.body.account.guardianAttestedAt);
    assert.ok((await parent.get('/api/me')).body.account.guardianAttestedAt);

    // Start a session.
    const started = await parent.post(`/api/devices/${deviceId}/remote`, { mode: 'control' });
    assert.equal(started.status, 201);
    const sid = started.body.sessionId as string;
    assert.ok(sid);
    assert.match(started.body.hostUrl as string, /\/api\/remote\/host$/);

    // The PC's sync now carries the start instruction with a single-use token and the quiet indicator on.
    const sync = await device.post('/api/warden/sync', { version: '1.0.1', unlocksUsed: [] });
    assert.equal(sync.status, 200);
    const remote = sync.body.remote as { sessionId: string; url: string; token: string; mode: string; showIndicator: boolean };
    assert.ok(remote, 'sync should carry a remote start command');
    assert.equal(remote.sessionId, sid);
    assert.equal(remote.mode, 'control');
    assert.equal(remote.showIndicator, true);
    assert.ok(remote.token && remote.token.length >= 20);
    assert.match(remote.url, /^ws:\/\/.*\/api\/remote\/host$/);

    // The viewer connects (cookie), the helper connects (token). Frames should flow, input should reach the host.
    // (remote.url points at PUBLIC_URL, console.test, which is where the real PC dials; the stub dials this server.)
    const viewer = openViewer(sid, parent.cookie);
    const hostUrl = `${server.wsUrl}/api/remote/host?session=${encodeURIComponent(remote.sessionId)}&token=${encodeURIComponent(remote.token)}`;
    const helper = startStubHelper(hostUrl);
    await helper.ready;

    const hello = await viewer.waitText((m) => m.t === 'hello');
    assert.equal(hello.os, 'windows');
    // The viewer answers hello with its stream options (as Apex's viewer does); the helper then streams.
    viewer.send({ t: 'opt', q: 65, s: 1, fps: 10, v: 2, vc: false, bw: 0, mode: 'images', clip: false });
    await viewer.waitBinary();
    assert.ok(viewer.binaries >= 1, 'viewer should receive binary frames');

    // Input viewer -> host: the stub echoes a notice when it receives input.
    viewer.send({ t: 'md', b: 0, x: 10, y: 10 });
    const notice = await viewer.waitText((m) => m.t === 'notice' && String(m.text).startsWith('input:'));
    assert.equal(notice.text, 'input:md');
    assert.ok(helper.state.inputs >= 1);

    // Status is live while the helper is connected.
    const status = await parent.get(`/api/remote/${sid}`);
    assert.equal(status.body.state, 'live');

    // End it: both sockets close and the record shows ended.
    const closedViewer = new Promise<void>((resolve) => viewer.ws.on('close', () => resolve()));
    const closedHost = new Promise<void>((resolve) => helper.ws.on('close', () => resolve()));
    assert.equal((await parent.post(`/api/remote/${sid}/end`)).status, 200);
    await Promise.all([closedViewer, closedHost]);
    const ended = await parent.get(`/api/remote/${sid}`);
    assert.equal(ended.body.state, 'ended');
    assert.ok(ended.body.endedAt);
  });

  it('view mode drops input until control is taken', async () => {
    const { parent, device, deviceId } = await setupFamily('rd-view@test.dev');
    await parent.post('/api/account/attest');
    const started = await parent.post(`/api/devices/${deviceId}/remote`, { mode: 'view' });
    const sid = started.body.sessionId as string;
    const sync = await device.post('/api/warden/sync', { version: '1.0.1', unlocksUsed: [] });
    const remote = sync.body.remote as { url: string; sessionId: string; token: string };
    const viewer = openViewer(sid, parent.cookie);
    const helper = startStubHelper(`${server.wsUrl}/api/remote/host?session=${remote.sessionId}&token=${remote.token}`);
    await helper.ready;
    await viewer.waitText((m) => m.t === 'hello');
    viewer.send({ t: 'opt', q: 65, s: 1, fps: 10, v: 2, vc: false, bw: 0, mode: 'images', clip: false });
    await viewer.waitBinary();

    // In view mode, input must be dropped by the relay.
    viewer.send({ t: 'md', b: 0, x: 5, y: 5 });
    await new Promise((r) => setTimeout(r, 300));
    assert.equal(helper.state.inputs, 0, 'view mode must not deliver input');

    // Switch to control: input now reaches the host.
    assert.equal((await parent.post(`/api/remote/${sid}/mode`, { mode: 'control' })).status, 200);
    viewer.send({ t: 'md', b: 0, x: 5, y: 5 });
    await viewer.waitText((m) => m.t === 'notice');
    assert.ok(helper.state.inputs >= 1);
    helper.close();
    viewer.ws.close();
    await parent.post(`/api/remote/${sid}/end`);
  });

  it('another family cannot start or view a session for this PC', async () => {
    const { parent, device, deviceId } = await setupFamily('rd-owner@test.dev');
    await parent.post('/api/account/attest');
    const stranger = await signIn(server, 'rd-stranger@test.dev');
    await stranger.post('/api/account/attest');

    // Start for a PC that is not the stranger's: 404.
    assert.equal((await stranger.post(`/api/devices/${deviceId}/remote`, {})).status, 404);

    // The owner starts; the stranger cannot view it or see its status or end it.
    const started = await parent.post(`/api/devices/${deviceId}/remote`, { mode: 'control' });
    const sid = started.body.sessionId as string;
    assert.equal((await stranger.get(`/api/remote/${sid}`)).status, 404);
    assert.equal((await stranger.post(`/api/remote/${sid}/end`)).status, 404);

    // The stranger's cookie cannot open the viewer socket (server closes the upgrade).
    const sync = await device.post('/api/warden/sync', { version: '1.0.1', unlocksUsed: [] });
    const remote = sync.body.remote as { url: string; sessionId: string; token: string };
    const bad = new WebSocket(`${server.wsUrl}/api/remote/viewer/${sid}`, { headers: { cookie: stranger.cookie }, perMessageDeflate: false });
    const badClosed = await new Promise<string>((resolve) => {
      bad.on('open', () => resolve('opened'));
      bad.on('error', () => resolve('error'));
      bad.on('unexpected-response', (_req, res) => resolve('status:' + res.statusCode));
    });
    assert.notEqual(badClosed, 'opened');

    // A bad/replayed token is refused on the host socket.
    const badToken = new WebSocket(`${server.wsUrl}/api/remote/host?session=${sid}&token=not-the-token`, { perMessageDeflate: false });
    const tokenResult = await new Promise<string>((resolve) => {
      badToken.on('open', () => resolve('opened'));
      badToken.on('error', () => resolve('error'));
      badToken.on('unexpected-response', (_req, res) => resolve('status:' + res.statusCode));
    });
    assert.notEqual(tokenResult, 'opened');

    // The real helper joins, then a replay of the same token is refused (single use: host already connected).
    const helper = startStubHelper(`${server.wsUrl}/api/remote/host?session=${remote.sessionId}&token=${remote.token}`);
    await helper.ready;
    const replay = new WebSocket(`${server.wsUrl}/api/remote/host?session=${remote.sessionId}&token=${remote.token}`, { perMessageDeflate: false });
    const replayResult = await new Promise<string>((resolve) => {
      replay.on('open', () => resolve('opened'));
      replay.on('error', () => resolve('error'));
      replay.on('unexpected-response', (_req, res) => resolve('status:' + res.statusCode));
    });
    assert.notEqual(replayResult, 'opened');
    helper.close();
    await parent.post(`/api/remote/${sid}/end`);
  });
});
