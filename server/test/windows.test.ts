/**
 * The kids' Windows app against the real server and a real Postgres.
 *
 * The first suite is the PC contract: it walks one PC shared by two kids through setup code → check → pair two
 * Windows accounts → sync with apps and usage → launcher → request → approve → next sync → lock-down and bedtime →
 * install job → folder listing → turn off → update check, sending what the app sends and reading what it reads
 * (and what the workflow's publish step sends). The other suites cover the installer (publish, download), the
 * parents' PC pages, and the walls between kids and between families.
 */
import assert from 'node:assert/strict';
import crypto from 'node:crypto';
import fs from 'node:fs';
import http from 'node:http';
import path from 'node:path';
import { after, before, describe, it } from 'node:test';
import { unlockCode } from '../src/compat/logic';
import { Client, createKid, resetDatabase, signIn, startServer, TEST_DATA_DIR, TODAY, type Json, type Reply, type TestServer } from './helpers';

const TOKEN = 'publish-token-for-tests-0123456789abcdef';
const UUID = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/;
const NOBODY = '00000000-0000-4000-8000-000000000000';
const MACHINE = 'machine-guid-0001-aaaa';

/** A Windows program starts with "MZ". */
function fakeInstaller(bytes = 150_000): Buffer {
  return Buffer.concat([Buffer.from('MZ\x90\x00'), crypto.randomBytes(bytes)]);
}
const sha = (b: Buffer): string => crypto.createHash('sha256').update(b).digest('hex');
const SETUP_101 = fakeInstaller();
const SETUP_102 = fakeInstaller();

let server: TestServer;

before(async () => {
  await resetDatabase();
  server = await startServer({ BILLING_ENABLED: '', PUBLISH_TOKEN: TOKEN });
});

after(async () => {
  await server.close();
});

async function raw(method: string, url: string, body: Buffer | undefined, headers: Record<string, string>): Promise<Reply> {
  const res = await fetch(server.url + url, { method, headers, body });
  const text = await res.text();
  let json: Json = {};
  try {
    json = text ? (JSON.parse(text) as Json) : {};
  } catch {
    json = {};
  }
  return { status: res.status, body: json, headers: res.headers, text };
}

/** The request the Windows workflow's publish step sends: the installer as the body, the rest in headers. */
function publish(exe: Buffer, version: string, extra: Record<string, string> = {}, token = TOKEN): Promise<Reply> {
  const headers: Record<string, string> = {
    Authorization: `Bearer ${token}`,
    'X-FSW-Upload': '1',
    'X-Version': version,
    'X-Sha256': sha(exe),
    'X-Notes': Buffer.from('First version').toString('base64'),
    'Content-Type': 'application/octet-stream',
    ...extra,
  };
  for (const k of Object.keys(headers)) if (headers[k] === '') delete headers[k];
  return raw('POST', '/internal/windows/publish', exe, headers);
}

async function download(url: string, headers: Record<string, string> = {}): Promise<{ status: number; bytes: Buffer; headers: Headers }> {
  const res = await fetch(server.url + url, { headers });
  return { status: res.status, bytes: Buffer.from(await res.arrayBuffer()), headers: res.headers };
}

/** The PC: JSON calls with, once paired, one kid's bearer token. */
function pcClient(token = ''): Client {
  const c = new Client(server.url);
  c.bearer = token;
  return c;
}

interface Linked {
  memberId: string;
  name: string;
  windowsUser: string;
  computerId: string;
  token: string;
  secret: string;
}

/** A family with kids and one PC set up through the wizard, one Windows account per kid. */
async function familyPc(email: string, kidNames: string[], machineId: string): Promise<{ parent: Client; kids: string[]; linked: Linked[]; pcs: Client[] }> {
  const parent = await signIn(server, email);
  const kids = [];
  for (const n of kidNames) kids.push(await createKid(parent, n));
  const code = (await parent.post('/api/devices/pc-setup-code', { name: 'Family PC' })).body.code as string;
  const paired = await pcClient().post('/api/warden/setup/pair', {
    code,
    machineId,
    pcName: 'FAMILY-PC',
    version: '1.0.1',
    kids: kids.map((id, i) => ({ memberId: id, windowsUser: `kid${i + 1}` })),
  });
  assert.equal(paired.status, 200, paired.text);
  const linked = paired.body.kids as Linked[];
  return { parent, kids, linked, pcs: linked.map((l) => pcClient(l.token)) };
}

describe('the PC contract: one PC, two kids, from the setup code to an update', () => {
  let parent: Client;
  let mia: string;
  let max: string;
  let code: string;
  let miaPc: Client;
  let maxPc: Client;
  let miaLink: Linked;
  let maxLink: Linked;
  let minecraftKey: string;

  const sync = async (pc: Client, extra: Json = {}): Promise<Json> => {
    const res = await pc.post('/api/warden/sync', { version: '1.0.1', unlocksUsed: [], ...extra });
    assert.equal(res.status, 200, res.text);
    return res.body;
  };

  it('before anything is published the console says so and the download answers 404', async () => {
    parent = await signIn(server, 'cade@example.com');
    const app = await parent.get('/api/windows-app');
    assert.deepEqual(app.body, { latest: null, download: '/api/warden/download', fileName: 'FamilyScreenWarden-Setup.exe' });
    const none = await download('/api/warden/download');
    assert.equal(none.status, 404);
    assert.match(JSON.parse(none.bytes.toString()).error, /not published yet/);
    assert.equal((await pcClient().get('/internal/windows/latest')).text, 'null');
    // No kid yet: there is nobody to set a PC up for.
    assert.equal((await parent.post('/api/devices/pc-setup-code', {})).status, 400);
  });

  it('a parent makes a setup code; the wizard checks it and sees the family and its kids', async () => {
    mia = await createKid(parent, 'Mia Test');
    max = await createKid(parent, 'Max Test');
    const made = await parent.post('/api/devices/pc-setup-code', { name: 'Kitchen PC' });
    assert.equal(made.status, 201, made.text);
    assert.match(made.body.code, /^[A-HJ-NP-Z2-9]{8}$/);
    assert.equal(made.body.minutes, 30);
    assert.equal(made.body.name, 'Kitchen PC');
    assert.equal(made.body.link, `/api/warden/setup/${made.body.code}`);
    const left = new Date(made.body.expiresAt).getTime() - Date.now();
    assert.ok(left > 29 * 60_000 && left <= 30 * 60_000);
    code = made.body.code;

    // Typed by hand with a dash and small letters: the same code.
    const check = await pcClient().post('/api/warden/setup/check', { code: `${code.slice(0, 4).toLowerCase()}-${code.slice(4)}` });
    assert.equal(check.status, 200, check.text);
    assert.equal(check.body.family, 'cade@example.com');
    assert.equal(check.body.name, 'Kitchen PC');
    assert.equal(check.body.oneKid, false);
    assert.ok(check.body.minutesLeft >= 29 && check.body.minutesLeft <= 30);
    assert.deepEqual(check.body.kids.map((k: Json) => [k.id, k.name]), [[mia, 'Mia Test'], [max, 'Max Test']]);
    assert.deepEqual(check.body.kids[0], {
      id: mia,
      name: 'Mia Test',
      color: check.body.kids[0].color,
      avatar: null,
      launcher: { enabled: true, layout: 'bright', theme: 'galaxy', lookLocked: false },
      lockdown: { taskManager: true, settings: true, store: true, commandLine: true },
      safeSearch: { search: true, youTube: true },
      bedtime: { schoolOn: true, schoolTime: '20:30', otherOn: true, otherTime: '21:30' },
    });

    const wrong = await pcClient().post('/api/warden/setup/check', { code: 'AAAA-BBBB' });
    assert.equal(wrong.status, 400);
    assert.match(wrong.body.error, /wrong or has run out/);
  });

  it('the wizard pairs two Windows accounts: one token per kid, and the choices become the kids settings', async () => {
    const base = { code, machineId: MACHINE, pcName: 'KITCHEN-PC', version: '1.0.1' };
    // What the wizard may not do.
    assert.equal((await pcClient().post('/api/warden/setup/pair', { ...base, kids: [] })).status, 400);
    assert.equal((await pcClient().post('/api/warden/setup/pair', { ...base, machineId: 'short', kids: [{ memberId: mia, windowsUser: 'mia' }] })).status, 400);
    assert.equal((await pcClient().post('/api/warden/setup/pair', { ...base, kids: [{ memberId: NOBODY, windowsUser: 'mia' }] })).status, 400);
    const twice = await pcClient().post('/api/warden/setup/pair', { ...base, kids: [{ memberId: mia, windowsUser: 'mia' }, { memberId: mia, windowsUser: 'mia2' }] });
    assert.match(twice.body.error, /only one Windows account/);
    const shared = await pcClient().post('/api/warden/setup/pair', { ...base, kids: [{ memberId: mia, windowsUser: 'Kids' }, { memberId: max, windowsUser: 'kids' }] });
    assert.match(shared.body.error, /cannot share one Windows account/);
    assert.equal((await pcClient().post('/api/warden/setup/pair', { ...base, kids: [{ memberId: mia, windowsUser: 'a\\b' }] })).status, 400);
    // None of the refused tries used the code up or made a device.
    assert.equal((await parent.get('/api/devices')).body.devices.length, 0);

    const paired = await pcClient().post('/api/warden/setup/pair', {
      ...base,
      kids: [
        {
          memberId: mia,
          windowsUser: 'mia',
          launcher: { enabled: true, layout: 'glass', theme: 'ocean', lookLocked: true },
          bedtime: { schoolOn: true, schoolTime: '19:45', otherOn: false, otherTime: '21:00' },
        },
        { memberId: max, windowsUser: 'max' },
      ],
      safety: { safeSearch: true, youtubeRestrict: false, taskManager: true, settings: true, store: false, commandLine: true },
      observeOnly: false,
    });
    assert.equal(paired.status, 200, paired.text);
    assert.equal(paired.body.resetHour, 0);
    assert.deepEqual(paired.body.warnMinutes, [10, 5]);
    assert.equal(paired.body.kids.length, 2);
    [miaLink, maxLink] = paired.body.kids;
    assert.deepEqual([miaLink.memberId, miaLink.name, miaLink.windowsUser], [mia, 'Mia Test', 'mia']);
    assert.deepEqual([maxLink.memberId, maxLink.name, maxLink.windowsUser], [max, 'Max Test', 'max']);
    for (const l of [miaLink, maxLink]) {
      assert.match(l.computerId, UUID);
      assert.ok(l.token.length >= 32);
      assert.equal(Buffer.from(l.secret, 'base64').length, 32);
    }
    assert.notEqual(miaLink.token, maxLink.token);
    assert.notEqual(miaLink.computerId, maxLink.computerId);
    miaPc = pcClient(miaLink.token);
    maxPc = pcClient(maxLink.token);

    // The console shows one PC with two Windows accounts.
    const devices = (await parent.get('/api/devices')).body.devices;
    assert.deepEqual(
      devices.map((d: Json) => [d.name, d.platform, d.kidName, d.windowsUser, d.machineId, d.appVersion, d.watchOnly]),
      [['KITCHEN-PC', 'windows', 'Mia Test', 'mia', MACHINE, '1.0.1', false], ['KITCHEN-PC', 'windows', 'Max Test', 'max', MACHINE, '1.0.1', false]],
    );
    // The wizard's choices: Mia's look and bedtime, and the safety switches for both kids.
    const miaPage = (await parent.get(`/api/kids/${mia}/pc`)).body;
    assert.deepEqual(miaPage.look, { layout: 'glass', theme: 'ocean', lookLocked: true });
    assert.deepEqual(miaPage.rules, { launcher: true, taskManager: true, settings: true, store: false, commandLine: true });
    const miaKid = (await parent.get(`/api/kids/${mia}`)).body.kid;
    assert.deepEqual([miaKid.bedtimeEnabled, miaKid.bedSchoolStart, miaKid.bedOtherStart, miaKid.youtubeRestricted], [true, '19:45', '21:30', false]);
    assert.equal((await parent.get(`/api/kids/${max}`)).body.kid.youtubeRestricted, false);
  });

  it('the code works again from the same PC only, and the same kid keeps the same place', async () => {
    const other = await pcClient().post('/api/warden/setup/pair', { code, machineId: 'another-machine-0002', pcName: 'OTHER', kids: [{ memberId: mia, windowsUser: 'mia' }] });
    assert.equal(other.status, 409);
    assert.match(other.body.error, /already used on another PC/);
    // The wizard run again on the same PC: the same two places, new tokens; the old tokens stop working.
    const again = await pcClient().post('/api/warden/setup/pair', {
      code, machineId: MACHINE, pcName: 'KITCHEN-PC', version: '1.0.1', kids: [{ memberId: mia, windowsUser: 'mia' }, { memberId: max, windowsUser: 'max' }],
    });
    assert.equal(again.status, 200, again.text);
    assert.deepEqual(again.body.kids.map((k: Linked) => k.computerId), [miaLink.computerId, maxLink.computerId]);
    assert.equal((await miaPc.post('/api/warden/sync', {})).status, 401);
    [miaLink, maxLink] = again.body.kids;
    miaPc = pcClient(miaLink.token);
    maxPc = pcClient(maxLink.token);
    assert.equal((await parent.get('/api/devices')).body.devices.length, 2);
    // The simple device API and the phone API do not take a PC setup code.
    assert.equal((await pcClient().post('/api/device/pair', { code, name: 'x', platform: 'windows' })).status, 404);
    assert.equal((await pcClient().post('/api/android/pair', { code, memberId: mia, deviceId: 'phone-test-0001' })).status, 400);
    assert.equal((await pcClient().post('/api/warden/pair', { code, version: '1.0.1' })).status, 400);
  });

  it('the first sync: the whole picture a PC needs, with nothing allowed yet', async () => {
    assert.equal((await pcClient().post('/api/warden/sync', {})).status, 401);
    const s = await sync(miaPc, {
      installed: [
        { name: 'Minecraft Launcher', exe: 'MinecraftLauncher.exe', publisher: 'Mojang' },
        { name: 'Steam', exe: 'C:\\Program Files (x86)\\Steam\\uninstall.exe', publisher: 'Valve' },
        { name: 'Notepad++', exe: 'notepad++.exe' },
        { name: 'Registry Editor' },
        { name: 'Bloons TD 6' },
      ],
      blocked: [{ exe: 'RobloxPlayerBeta.exe', path: 'C:\\Users\\mia\\AppData\\Local\\Roblox\\RobloxPlayerBeta.exe', name: 'Roblox', at: new Date(Date.now() - 60_000).toISOString() }],
      blockedSites: [{ host: 'tiktok.com', at: new Date(Date.now() - 30_000).toISOString() }],
      live: { state: 'ok', foreground: '', foregroundName: 'Launcher', running: [], launcher: true, observeOnly: false, idleSeconds: 3 },
    });
    assert.equal(s.day, TODAY);
    assert.ok(Math.abs(new Date(s.serverTime).getTime() - Date.now()) < 5000);
    assert.equal(s.dayEndsAt, '2026-03-12T06:00:00.000Z');
    assert.equal(s.paused, false);
    assert.equal(s.locked, false);
    assert.deepEqual(s.kid, { id: mia, name: 'Mia Test' });
    assert.deepEqual(s.allowance, { generalMinutes: 120, baseMinutes: 120, extraMinutes: 0, appMinutes: {} });
    assert.deepEqual(s.used, { generalSeconds: 0, appSeconds: {} });
    assert.deepEqual(s.apps, []);
    assert.deepEqual(s.sites, []);
    assert.deepEqual(s.warnMinutes, [10, 5]);
    assert.deepEqual(s.requests, []);
    assert.deepEqual(s.voidUnlocks, []);
    assert.equal(s.shutdown, null);
    assert.equal(s.shutdownCancel, null);
    // The wizard was run again without an "only watch" choice: null, the PC keeps what it has.
    assert.equal(s.watchOnly, null);
    // Tonight's bedtime (a school night, 19:45 from the wizard) until 06:00, as two instants.
    assert.deepEqual(s.bedtime, { at: '2026-03-12T01:45:00.000Z', until: '2026-03-12T12:00:00.000Z', warnMinutes: [10, 5] });
    assert.deepEqual(s.safeSearch, { search: true, youTube: false });
    assert.deepEqual(s.web, { mode: 'sites', block: [], words: [] });
    assert.deepEqual(s.launcher, { enabled: true, layout: 'glass', theme: 'ocean', lookLocked: true });
    assert.deepEqual(s.lockdown, { taskManager: true, settings: true, store: false, commandLine: true });
    assert.equal(s.browse, null);
    assert.deepEqual(s.installs, []);
    assert.equal(s.fastSync, false);
    assert.equal(s.update, null);
    // A PC gets none of the phone-only parts.
    for (const key of ['phone', 'texting', 'apkInstalls', 'location']) assert.equal(key in s, false, key);

    // The parent sees what the PC found (with a suggestion each) and what it closed. Nothing was allowed by itself.
    const page = (await parent.get(`/api/kids/${mia}/pc`)).body;
    assert.deepEqual(page.apps, []);
    assert.deepEqual(
      page.found.map((f: Json) => [f.name, f.exe, f.identifier, f.category, f.action]),
      [
        ['Bloons TD 6', null, 'bloons-td-6', 'game', 'allow'],
        ['Minecraft Launcher', 'minecraftlauncher.exe', 'minecraftlauncher.exe', 'launcher', 'block'],
        // The uninstaller is never the app: Steam is known by its name.
        ['Steam', null, 'steam', 'launcher', 'block'],
        ['Notepad++', 'notepad++.exe', 'notepad++.exe', 'school', 'allow'],
        ['Registry Editor', null, 'registry-editor', 'system', 'block'],
      ],
    );
    assert.equal(page.blocked.length, 1);
    assert.deepEqual([page.blocked[0].exe, page.blocked[0].name, page.blocked[0].deviceName], ['robloxplayerbeta.exe', 'Roblox', 'KITCHEN-PC']);
    assert.equal(page.pcs.length, 1);
    assert.deepEqual([page.pcs[0].windowsUser, page.pcs[0].status, page.pcs[0].frontApp, page.pcs[0].live.launcher], ['mia', 'in_use', 'Launcher', true]);
    assert.ok(page.pcs[0].installedAt);
    // The website the filter refused is in the blocked-site log like a phone's.
    assert.deepEqual((await parent.get(`/api/reports?kidId=${mia}&days=7`)).body.blocked.map((b: Json) => b.host), ['tiktok.com']);
    // Max's place on the same PC has its own lists.
    assert.deepEqual((await parent.get(`/api/kids/${max}/pc`)).body.found, []);
  });

  it('a parent allows apps; the PC gets them with their program names and reports usage against them', async () => {
    const mc = await parent.post(`/api/kids/${mia}/pc-apps`, { name: 'Minecraft Launcher', exe: 'MinecraftLauncher.exe' });
    assert.equal(mc.status, 201, mc.text);
    assert.deepEqual([mc.body.app.identifier, mc.body.app.platform, mc.body.app.category, mc.body.app.allowed, mc.body.app.exes], ['minecraftlauncher.exe', 'windows', 'launcher', true, ['minecraftlauncher.exe']]);
    minecraftKey = mc.body.app.id;
    const notepad = await parent.post(`/api/kids/${mia}/pc-apps`, { name: 'Notepad++', exe: 'C:\\Program Files\\Notepad++\\notepad++.exe' });
    assert.equal(notepad.body.app.identifier, 'notepad++.exe');
    // A daily limit for the game and free time for the homework tool, with the routes every app uses.
    assert.equal((await parent.patch(`/api/apps/${minecraftKey}`, { limitMinutes: 45 })).status, 200);
    assert.equal((await parent.patch(`/api/apps/${notepad.body.app.id}`, { free: true })).status, 200);
    // By name only (no program known yet): the PC matches a running program against the name.
    const bloons = await parent.post(`/api/kids/${mia}/pc-apps`, { name: 'Bloons TD 6' });
    assert.deepEqual([bloons.body.app.identifier, bloons.body.app.category], ['bloons-td-6', 'game']);
    await parent.post(`/api/kids/${mia}/apps`, { kind: 'site', identifier: 'https://www.khanacademy.org/math', name: 'Khan Academy' });

    let s = await sync(miaPc);
    assert.deepEqual(
      s.apps.map((a: Json) => [a.name, a.category, a.exes, a.allowed, a.budgeted, a.limitMinutes, a.free]),
      [
        ['Bloons TD 6', 'game', ['bloons-td-6'], true, false, null, false],
        ['Minecraft Launcher', 'launcher', ['minecraftlauncher.exe'], true, false, 45, false],
        ['Notepad++', 'school', ['notepad++.exe'], true, false, null, true],
      ],
    );
    assert.equal(s.apps[1].key, minecraftKey);
    assert.deepEqual(s.sites, [{ host: 'khanacademy.org', tile: 'Khan Academy', folder: null, from: null, to: null }]);

    // 20 minutes on the PC, 15 of them in Minecraft. Keys are the app keys from the sync answer.
    s = await sync(miaPc, { usage: { day: TODAY, generalSeconds: 1200, appSeconds: { [minecraftKey]: 900 } } });
    assert.deepEqual(s.used, { generalSeconds: 1200, appSeconds: { [minecraftKey]: 900 } });
    // A repeat, a lower number or another day never lowers or adds anything.
    s = await sync(miaPc, { usage: { day: TODAY, generalSeconds: 600, appSeconds: { [minecraftKey]: 300 } } });
    assert.equal(s.used.generalSeconds, 1200);
    s = await sync(miaPc, { usage: { day: '2026-03-10', generalSeconds: 9999, appSeconds: {} } });
    assert.equal(s.used.generalSeconds, 1200);
    // The console counts the same minutes; Max's time is his own.
    const today = (await parent.get(`/api/kids/${mia}`)).body.today;
    assert.deepEqual([today.usedMinutes, today.leftMinutes], [20, 100]);
    assert.equal((await sync(maxPc)).used.generalSeconds, 0);
    const page = (await parent.get(`/api/kids/${mia}/pc`)).body;
    assert.equal(page.apps.find((a: Json) => a.id === minecraftKey).usedMinutes, 15);
    // What was allowed is no longer listed as found.
    assert.deepEqual(page.found.map((f: Json) => f.name), ['Steam', 'Registry Editor']);
  });

  it('the launcher: the kid, chores, chat, and the minutes per app of the week', async () => {
    await parent.post(`/api/kids/${mia}/chores`, { name: 'Feed the cat', minutes: 10 });
    await parent.post('/api/chat', { text: 'Dinner at six' });
    const info = (await miaPc.post('/api/warden/launcher', {})).body;
    assert.deepEqual(info.kid, { id: mia, name: 'Mia', emoji: null, color: info.kid.color });
    assert.deepEqual(info.chores.map((c: Json) => [c.title, c.status, c.minutes]), [['Feed the cat', 'todo', 10]]);
    assert.deepEqual(info.chat.map((c: Json) => [c.who, c.text, c.mine]), [['Parent', 'Dinner at six', false]]);
    assert.deepEqual(info.weekMinutes, { [minecraftKey]: 15 });
    assert.equal(info.dayText, 'Wednesday');
    assert.equal(info.bedtimeText, 'Bedtime at 7:45 pm');

    const done = await miaPc.post('/api/warden/launcher/act', { action: 'chore', id: info.chores[0].id });
    assert.deepEqual(done.body, { ok: true, message: 'Sent! A parent will check it.' });
    assert.equal((await miaPc.post('/api/warden/launcher/act', { action: 'chat', text: 'ok!' })).body.ok, true);
    // The look is locked (from the wizard): the kid cannot change it, a parent at the PC can.
    assert.equal((await miaPc.post('/api/warden/launcher/act', { action: 'look', layout: 'gamer', theme: 'sunset' })).body.ok, false);
    assert.equal((await miaPc.post('/api/warden/launcher/act', { action: 'look', theme: 'sunset', what: 'grownup' })).body.ok, true);
    assert.equal((await sync(miaPc)).launcher.theme, 'sunset');
    // An action this server does not have: a plain "no", never an error.
    assert.deepEqual((await miaPc.post('/api/warden/launcher/act', { action: 'cheer', id: 'x' })).body, { ok: false, message: 'That is not available here.' });
  });

  it('the kid asks for a blocked program, more time and a website; the parent answers; the next sync says so', async () => {
    // A closed program: "Ask a grown-up".
    assert.equal((await miaPc.post('/api/warden/request', { exe: 'notaprogram', name: 'x' })).status, 400);
    const asked = await miaPc.post('/api/warden/request', { exe: 'RobloxPlayerBeta.exe', path: 'C:\\Users\\mia\\AppData\\Local\\Roblox\\RobloxPlayerBeta.exe', name: 'Roblox' });
    assert.equal(asked.status, 200, asked.text);
    assert.equal(asked.body.status, 'sent');
    assert.match(asked.body.id, UUID);
    const twice = await miaPc.post('/api/warden/request', { exe: 'robloxplayerbeta.exe', name: 'Roblox' });
    assert.deepEqual([twice.body.status, twice.body.id], ['pending', asked.body.id]);
    const already = await miaPc.post('/api/warden/request', { exe: 'MINECRAFTLAUNCHER.EXE' });
    assert.equal(already.body.status, 'allowed');
    // From the launcher: more time and a website.
    assert.equal((await miaPc.post('/api/warden/launcher/act', { action: 'ask', what: 'time', minutes: 30 })).body.ok, true);
    assert.equal((await miaPc.post('/api/warden/launcher/act', { action: 'ask', what: 'site', text: 'scratch.mit.edu' })).body.ok, true);

    let s = await sync(miaPc);
    assert.deepEqual(
      s.requests.map((r: Json) => [r.exe, r.name, r.status]).sort(),
      [['robloxplayerbeta.exe', 'Roblox', 'pending'], ['site:scratch.mit.edu', 'Website: scratch.mit.edu', 'pending'], ['time:30', '30 more minutes', 'pending']],
    );

    const waiting = (await parent.get('/api/requests')).body.requests;
    assert.equal(waiting.length, 3);
    const byKind = (kind: string): Json => waiting.find((r: Json) => r.kind === kind);
    assert.deepEqual([byKind('app').detail, byKind('app').identifier, byKind('app').deviceName, byKind('app').kidName], ['Roblox', 'robloxplayerbeta.exe', 'KITCHEN-PC', 'Mia Test']);
    assert.equal((await parent.post(`/api/requests/${byKind('app').id}/decide`, { approve: true })).status, 200);
    assert.equal((await parent.post(`/api/requests/${byKind('time').id}/decide`, { approve: true })).status, 200);
    assert.equal((await parent.post(`/api/requests/${byKind('site').id}/decide`, { approve: false })).status, 200);

    s = await sync(miaPc);
    assert.deepEqual(
      s.requests.map((r: Json) => [r.exe, r.status]).sort(),
      [['robloxplayerbeta.exe', 'allowed'], ['site:scratch.mit.edu', 'denied'], ['time:30', 'allowed']],
    );
    const roblox = s.apps.find((a: Json) => a.name === 'Roblox');
    assert.deepEqual([roblox.exes, roblox.category, roblox.allowed], [['robloxplayerbeta.exe'], 'game', true]);
    assert.deepEqual(s.allowance, { generalMinutes: 150, baseMinutes: 120, extraMinutes: 30, appMinutes: {} });
    assert.equal(s.sites.some((x: Json) => x.host === 'scratch.mit.edu'), false);
    // A fresh "no" stands: asking again the same day is answered at once.
    assert.equal((await miaPc.post('/api/warden/launcher/act', { action: 'ask', what: 'site', text: 'scratch.mit.edu' })).body.ok, false);
    // Allowed now, so it is off the "recently blocked" list.
    assert.deepEqual((await parent.get(`/api/kids/${mia}/pc`)).body.blocked, []);
  });

  it('the parent PIN, a bonus-time code and an emergency code work on a PC', async () => {
    // No PIN yet: 409, the app then takes an emergency code.
    assert.equal((await miaPc.post('/api/warden/pin', { pin: '2468' })).status, 409);
    await parent.patch('/api/account', { pin: '2468' });
    assert.deepEqual((await miaPc.post('/api/warden/pin', { pin: '2468' })).body, { ok: true, message: '' });
    assert.equal((await miaPc.post('/api/warden/pin', { pin: '0000' })).body.ok, false);

    const made = await parent.post(`/api/kids/${mia}/time-code`, { minutes: 20 });
    const redeemed = await miaPc.post('/api/warden/redeem', { code: made.body.code.toLowerCase() });
    assert.equal(redeemed.status, 200, redeemed.text);
    assert.deepEqual([redeemed.body.minutes, redeemed.body.appKey, redeemed.body.allowance.extraMinutes], [20, null, 50]);
    assert.equal((await miaPc.post('/api/warden/redeem', { code: made.body.code })).status, 400);
    // The code was Mia's: Max's Windows account on the same PC cannot use one made for her.
    const hers = await parent.post(`/api/kids/${mia}/time-code`, { minutes: 20 });
    assert.equal((await maxPc.post('/api/warden/redeem', { code: hers.body.code })).status, 400);

    // An emergency code: the PC checks it by itself with the secret from pairing, and reports the counter it used.
    const unlock = await parent.post(`/api/devices/${miaLink.computerId}/unlock-code`);
    assert.equal(unlock.status, 201, unlock.text);
    assert.equal(unlock.body.code, unlockCode(miaLink.secret, 1));
    await parent.post(`/api/devices/${miaLink.computerId}/unlock-code`);
    assert.equal((await parent.del(`/api/devices/${miaLink.computerId}/unlock-codes/2`)).status, 200);
    assert.deepEqual((await sync(miaPc, { unlocksUsed: [1] })).voidUnlocks, [2]);
  });

  it('lock-down switches, desktop mode, only watch, lock now and bedtime reach the PC', async () => {
    const saved = await parent.send('PUT', `/api/kids/${mia}/pc-rules`, { launcher: false, taskManager: false, settings: true, store: true, commandLine: true });
    assert.equal(saved.status, 200, saved.text);
    assert.deepEqual(saved.body.rules, { launcher: false, taskManager: false, settings: true, store: true, commandLine: true });
    assert.equal((await parent.send('PUT', `/api/kids/${mia}/pc-rules`, { launcher: false })).status, 400);
    let s = await sync(miaPc);
    assert.deepEqual(s.lockdown, { taskManager: false, settings: true, store: true, commandLine: true });
    assert.equal(s.launcher.enabled, false);
    // The switches are the kid's: Max keeps his.
    assert.deepEqual((await sync(maxPc)).lockdown, { taskManager: true, settings: true, store: false, commandLine: true });
    await parent.send('PUT', `/api/kids/${mia}/pc-rules`, { launcher: true, taskManager: true, settings: true, store: true, commandLine: true });

    // Only watch, then start the rules.
    assert.deepEqual((await parent.post(`/api/devices/${miaLink.computerId}/watch`, { watchOnly: true })).body, { ok: true, watchOnly: true });
    assert.equal((await sync(miaPc)).watchOnly, true);
    assert.equal((await sync(maxPc)).watchOnly, null);
    await parent.post(`/api/devices/${miaLink.computerId}/watch`, { watchOnly: false });
    assert.equal((await sync(miaPc)).watchOnly, false);

    // Lock now, and pause all screens: both read as `locked`.
    await parent.post(`/api/kids/${mia}/lock`, { locked: true });
    assert.equal((await sync(miaPc)).locked, true);
    assert.equal((await sync(maxPc)).locked, false);
    await parent.post(`/api/kids/${mia}/lock`, { locked: false });
    await parent.post('/api/pause-all', { paused: true });
    assert.equal((await sync(maxPc)).locked, true);
    await parent.post('/api/pause-all', { paused: false });

    // Bedtime: a later start tonight, then off, then on again.
    await parent.patch(`/api/kids/${mia}`, { bedSchoolStart: '20:15' });
    s = await sync(miaPc);
    assert.deepEqual(s.bedtime, { at: '2026-03-12T02:15:00.000Z', until: '2026-03-12T12:00:00.000Z', warnMinutes: [10, 5] });
    await parent.patch(`/api/kids/${mia}`, { bedtimeEnabled: false });
    assert.equal((await sync(miaPc)).bedtime, null);
    await parent.patch(`/api/kids/${mia}`, { bedtimeEnabled: true });
    // At 21:00 that evening the window is running: the PC compares the two instants itself.
    server.setNow(new Date('2026-03-12T03:00:00Z'));
    s = await sync(miaPc);
    assert.ok(new Date(s.bedtime.at).getTime() <= new Date('2026-03-12T03:00:00Z').getTime());
    assert.equal(s.bedtime.until, '2026-03-12T12:00:00.000Z');
    server.setNow(new Date('2026-03-11T21:00:00Z'));

    // The shared web rules (the filtering proxy reads them): the same object a phone gets.
    assert.equal((await parent.send('PUT', `/api/kids/${mia}/safety/web`, { mode: 'filtered', categories: ['gambling'] })).status, 200);
    assert.equal((await parent.post(`/api/kids/${mia}/safety/site`, { host: 'tiktok.com', allow: false })).status, 200);
    s = await sync(miaPc);
    assert.equal(s.web.mode, 'filtered');
    assert.ok(s.web.block.includes('tiktok.com'));
    assert.ok(s.web.words.length > 0);
  });

  it('an install job: the PC gets the winget id, reports back, and the program is allowed', async () => {
    const page = (await parent.get(`/api/kids/${mia}/pc`)).body;
    const scratch = page.catalog.find((c: Json) => c.id === 'scratch-3');
    assert.deepEqual([scratch.name, scratch.wingetId, scratch.on], ['Scratch 3', 'MITMediaLab.Scratch.3', [{ deviceId: miaLink.computerId, status: null, message: null }]]);
    assert.equal((await parent.post(`/api/devices/${miaLink.computerId}/install`, { catalogId: 'not-in-the-list' })).status, 400);
    const job = await parent.post(`/api/devices/${miaLink.computerId}/install`, { catalogId: 'libreoffice' });
    assert.equal(job.status, 201, job.text);
    // Asked twice: still one job.
    assert.equal((await parent.post(`/api/devices/${miaLink.computerId}/install`, { catalogId: 'libreoffice' })).body.id, job.body.id);

    let s = await sync(miaPc);
    assert.deepEqual(s.installs, [{ id: job.body.id, name: 'LibreOffice', wingetId: 'TheDocumentFoundation.LibreOffice' }]);
    assert.equal(s.fastSync, true);
    // Only Mia's place on the PC was asked.
    assert.deepEqual((await sync(maxPc)).installs, []);

    s = await sync(miaPc, { installResults: [{ id: job.body.id, status: 'installing' }] });
    assert.equal(s.installs.length, 1);
    const during = (await parent.get(`/api/kids/${mia}/pc`)).body.catalog.find((c: Json) => c.id === 'libreoffice');
    assert.equal(during.on[0].status, 'installing');
    // Max's Windows account cannot report on Mia's job.
    await sync(maxPc, { installResults: [{ id: job.body.id, status: 'failed', message: 'not mine' }] });
    s = await sync(miaPc, { installResults: [{ id: job.body.id, status: 'done', message: 'Installed' }] });
    assert.deepEqual(s.installs, []);
    const office = s.apps.find((a: Json) => a.name === 'LibreOffice');
    assert.deepEqual([office.category, office.allowed, office.exes], ['school', true, ['soffice.exe', 'soffice.bin', 'swriter.exe', 'scalc.exe', 'simpress.exe']]);
    const after = (await parent.get(`/api/kids/${mia}/pc`)).body.catalog.find((c: Json) => c.id === 'libreoffice');
    assert.deepEqual(after.on[0], { deviceId: miaLink.computerId, status: 'done', message: 'Installed' });
    // One of its other programs is allowed too.
    assert.equal((await miaPc.post('/api/warden/request', { exe: 'swriter.exe' })).body.status, 'allowed');
  });

  it('a parent looks through the PC folders: the PC lists one folder and answers in its next sync', async () => {
    assert.equal((await parent.post(`/api/devices/${miaLink.computerId}/browse`, { path: 'C:\\Games\\..\\Windows' })).status, 400);
    assert.equal((await parent.post(`/api/devices/${miaLink.computerId}/browse`, { path: '\\\\server\\share' })).status, 400);
    const asked = await parent.post(`/api/devices/${miaLink.computerId}/browse`, { path: 'C:\\Games' });
    assert.equal(asked.status, 201, asked.text);
    assert.deepEqual((await parent.get(`/api/devices/${miaLink.computerId}/browse/${asked.body.id}`)).body.waiting, true);
    let s = await sync(miaPc);
    assert.deepEqual(s.browse, { id: asked.body.id, path: 'C:\\Games' });
    assert.equal(s.fastSync, true);
    s = await sync(miaPc, {
      browseResult: { id: asked.body.id, path: 'C:\\Games', entries: [{ name: 'Portal 2', kind: 'dir', label: null }, { name: 'portal2.exe', kind: 'exe', label: 'Portal 2' }, { name: 'x', kind: 'weird' }], error: null },
    });
    assert.equal(s.browse, null);
    const answer = (await parent.get(`/api/devices/${miaLink.computerId}/browse/${asked.body.id}`)).body;
    assert.deepEqual(answer, { waiting: false, path: 'C:\\Games', entries: [{ name: 'Portal 2', kind: 'dir', label: null }, { name: 'portal2.exe', kind: 'exe', label: 'Portal 2' }], error: null });
    // An older request id is gone.
    assert.equal((await parent.get(`/api/devices/${miaLink.computerId}/browse/${NOBODY}`)).status, 404);
  });

  it('turn off: asked, picked up by the PC, and "do not turn off" during the warning', async () => {
    assert.equal((await parent.post(`/api/devices/${miaLink.computerId}/shutdown`, {})).status, 200);
    let s = await sync(miaPc);
    assert.match(s.shutdown.id, UUID);
    const id = s.shutdown.id as string;
    assert.equal((await parent.get('/api/devices')).body.devices[0].turningOff, true);
    assert.equal((await sync(maxPc)).shutdown, null);
    // The PC says it got it: it is not told again.
    s = await sync(miaPc, { shutdownAck: id });
    assert.equal(s.shutdown, null);
    // During the warning a parent takes it back: the PC hears it at its next check-in.
    assert.deepEqual((await parent.post(`/api/devices/${miaLink.computerId}/shutdown`, { cancel: true })).body, { ok: true, cancelled: 'countdown' });
    assert.equal((await sync(miaPc)).shutdownCancel, id);
    // Taken back before the PC picked it up: nothing reaches the PC.
    await parent.post(`/api/devices/${miaLink.computerId}/shutdown`, {});
    assert.deepEqual((await parent.post(`/api/devices/${miaLink.computerId}/shutdown`, { cancel: true })).body, { ok: true, cancelled: 'before' });
    assert.equal((await sync(miaPc)).shutdown, null);
  });

  it('the update check: nothing until an installer is published, then its version, address, size and SHA-256', async () => {
    assert.equal((await sync(miaPc)).update, null);
    assert.equal((await publish(SETUP_101, '1.0.1')).status, 200);
    let s = await sync(miaPc);
    assert.deepEqual(s.update, { version: '1.0.1', url: '/api/warden/download?v=1.0.1', sha256: sha(SETUP_101), size: SETUP_101.length });
    assert.equal((await publish(SETUP_102, '1.0.2')).status, 200);
    s = await sync(miaPc);
    assert.deepEqual(s.update, { version: '1.0.2', url: '/api/warden/download?v=1.0.2', sha256: sha(SETUP_102), size: SETUP_102.length });
    // The PC downloads it with its token on the request (as the app does) and checks size and SHA-256 itself.
    const got = await download(s.update.url, { Authorization: `Bearer ${miaLink.token}` });
    assert.equal(got.status, 200);
    assert.equal(got.bytes.length, s.update.size);
    assert.equal(sha(got.bytes), s.update.sha256);
    assert.equal((await sync(miaPc, { version: '1.0.2' })).update.version, '1.0.2');
    assert.equal((await parent.get('/api/devices')).body.devices[0].appVersion, '1.0.2');
  });

  it('a kid taken off the PC in the wizard loses that place; the other kid keeps theirs', async () => {
    const fresh = (await parent.post('/api/devices/pc-setup-code', {})).body.code;
    const again = await pcClient().post('/api/warden/setup/pair', { code: fresh, machineId: MACHINE, pcName: 'KITCHEN-PC', kids: [{ memberId: mia, windowsUser: 'mia' }] });
    assert.equal(again.status, 200, again.text);
    assert.equal(again.body.kids[0].computerId, miaLink.computerId);
    assert.equal((await maxPc.post('/api/warden/sync', {})).status, 401);
    const devices = (await parent.get('/api/devices')).body.devices;
    assert.deepEqual(devices.map((d: Json) => d.kidName), ['Mia Test']);
    // Mia's time today is still hers.
    assert.equal((await parent.get(`/api/kids/${mia}`)).body.today.usedMinutes, 20);
  });

  it('one kid, one code: the pairing code from the console pairs without the wizard, once', async () => {
    const one = (await parent.post('/api/devices/pairing-code', { kidId: max, platform: 'windows' })).body.code;
    // The wizard takes a one-kid code too, for that kid only.
    const check = (await pcClient().post('/api/warden/setup/check', { code: one })).body;
    assert.deepEqual([check.oneKid, check.name, check.kids.length, check.kids[0].id], [true, "Max Test's PC", 1, max]);
    const wrongKid = await pcClient().post('/api/warden/setup/pair', { code: one, machineId: 'laptop-machine-0003', pcName: 'LAPTOP', kids: [{ memberId: mia, windowsUser: 'mia' }] });
    assert.equal(wrongKid.status, 400);
    assert.match(wrongKid.body.error, /one kid only/);
    const paired = await pcClient().post('/api/warden/pair', { code: one, version: '1.0.2' });
    assert.equal(paired.status, 200, paired.text);
    assert.deepEqual(paired.body.member, { id: max, name: 'Max Test' });
    assert.deepEqual([paired.body.name, paired.body.resetHour, paired.body.warnMinutes], ["Max's PC", 0, [10, 5]]);
    assert.match(paired.body.computerId, UUID);
    assert.equal(Buffer.from(paired.body.secret, 'base64').length, 32);
    assert.equal((await pcClient(paired.body.token).post('/api/warden/sync', {})).body.kid.id, max);
    assert.equal((await pcClient().post('/api/warden/pair', { code: one })).status, 400);
    // A phone code does not pair a PC.
    const phoneCode = (await parent.post('/api/devices/pairing-code', { kidId: max, platform: 'android' })).body.code;
    assert.equal((await pcClient().post('/api/warden/pair', { code: phoneCode })).status, 400);
    assert.equal((await pcClient().post('/api/warden/setup/pair', { code: phoneCode, machineId: 'laptop-machine-0003', pcName: 'LAPTOP', kids: [{ memberId: max, windowsUser: 'max' }] })).status, 400);
  });
});

describe('publishing and downloading the installer', () => {
  const dir = (): string => path.join(TEST_DATA_DIR, 'releases', 'windows');

  it('the publish route takes only the right token, the upload marker, a version, an installer and its checksum', async () => {
    const exe = fakeInstaller();
    assert.equal((await publish(exe, '2.0.0', {}, 'wrong-token-wrong-token-wrong-token-0000')).status, 401);
    assert.equal((await publish(exe, '2.0.0', { Authorization: '' })).status, 401);
    // The right token without the marker a raw upload must carry.
    const noMarker = await publish(exe, '2.0.0', { 'X-FSW-Upload': '' });
    assert.equal(noMarker.status, 400);
    assert.match(noMarker.body.error, /X-FSW-Upload/);
    assert.equal((await publish(exe, 'two')).status, 400);
    assert.equal((await publish(exe, '../2.0.0')).status, 400);
    assert.equal((await publish(exe, '2.0.0/../../x')).status, 400);
    assert.equal((await publish(Buffer.from('not a program at all'.repeat(10000)), '2.0.0')).status, 400);
    assert.equal((await publish(Buffer.from('MZ tiny'), '2.0.0')).status, 400);
    assert.equal((await publish(exe, '2.0.0', { 'X-Sha256': 'ab'.repeat(32) })).status, 400);
    // Nothing of the refused uploads is left behind or offered.
    assert.equal(fs.readdirSync(dir()).some((f) => f.startsWith('2.0.0')), false);
    assert.equal((await pcClient().get('/internal/windows/latest')).body.version, '1.0.2');

    const ok = await publish(exe, '2.0.0');
    assert.equal(ok.status, 200, ok.text);
    assert.deepEqual(ok.body, { ok: true, version: '2.0.0', sha256: sha(exe), size: exe.length });
    assert.equal((await publish(exe, '2.0.0')).status, 409);
    const latest = (await pcClient().get('/internal/windows/latest')).body;
    assert.deepEqual([latest.version, latest.size, latest.sha256, latest.notes], ['2.0.0', exe.length, sha(exe), 'First version']);
    assert.ok(!Number.isNaN(new Date(latest.createdAt).getTime()));
    // Stored under DATA_DIR by version, and nowhere else.
    assert.deepEqual(fs.readdirSync(dir()).sort(), ['1.0.1.exe', '1.0.2.exe', '2.0.0.exe']);
    // The Android list is a different one.
    assert.equal((await pcClient().get('/internal/android/latest')).text, 'null');
    assert.equal((await download('/api/android/download')).status, 404);
  });

  it('the download is public, named as an installer, and serves only published versions', async () => {
    const latest = await download('/api/warden/download');
    assert.equal(latest.status, 200);
    assert.equal(latest.headers.get('content-type'), 'application/vnd.microsoft.portable-executable');
    assert.equal(latest.headers.get('content-disposition'), 'attachment; filename="FamilyScreenWarden-Setup.exe"');
    assert.equal(latest.headers.get('cache-control'), 'no-store');
    assert.equal(latest.headers.get('x-content-type-options'), 'nosniff');
    assert.equal(Number(latest.headers.get('content-length')), latest.bytes.length);
    assert.equal(latest.bytes.subarray(0, 2).toString('latin1'), 'MZ');
    assert.equal(sha(latest.bytes), (await pcClient().get('/internal/windows/latest')).body.sha256);

    const older = await download('/api/warden/download?v=1.0.1');
    assert.equal(older.status, 200);
    assert.equal(older.headers.get('content-disposition'), 'attachment; filename="FamilyScreenWarden-Setup-1.0.1.exe"');
    assert.equal(sha(older.bytes), sha(SETUP_101));
    // A version that was never published, and things that are not versions at all.
    for (const v of ['9.9.9', '../../../etc/passwd', '..%2F1.0.1', '1.0.1.exe', '1.0.1%00', '']) {
      const res = await download(`/api/warden/download?v=${v}`);
      assert.equal(res.status, v === '' ? 200 : 404, v);
    }
    // A file that sits in the folder without having been published is never served.
    fs.writeFileSync(path.join(dir(), '7.7.7.exe'), fakeInstaller(1000));
    assert.equal((await download('/api/warden/download?v=7.7.7')).status, 404);
    fs.rmSync(path.join(dir(), '7.7.7.exe'));
  });

  it('the setup link is the same installer, named with this server and a live code so the wizard fills them in', async () => {
    const parent = await signIn(server, 'link@example.com');
    await createKid(parent, 'Lin');
    const made = (await parent.post('/api/devices/pc-setup-code', {})).body;
    const got = await download(made.link);
    assert.equal(got.status, 200);
    assert.equal(got.headers.get('content-disposition'), `attachment; filename="FamilyScreenWarden-Setup [console.test ${made.code}].exe"`);
    assert.equal(got.headers.get('content-type'), 'application/vnd.microsoft.portable-executable');
    assert.equal(sha(got.bytes), (await pcClient().get('/internal/windows/latest')).body.sha256);
    // Typed with a dash and small letters: the same.
    const dashed = await download(`/api/warden/setup/${made.code.slice(0, 4).toLowerCase()}-${made.code.slice(4)}`);
    assert.equal(dashed.headers.get('content-disposition'), `attachment; filename="FamilyScreenWarden-Setup [console.test ${made.code}].exe"`);
    // A code that is not live, a phone code, or text that is no code: the plain name, the same file, nothing of the text.
    const phone = (await parent.post('/api/devices/pairing-code', { kidId: (await parent.get('/api/kids')).body.kids[0].id, platform: 'android' })).body.code;
    for (const c of ['AAAABBBB', phone, 'x%22%0d%0aX-Evil:1', '..%2F..%2Fetc']) {
      const res = await download(`/api/warden/setup/${c}`);
      assert.equal(res.status, 200, c);
      assert.equal(res.headers.get('content-disposition'), 'attachment; filename="FamilyScreenWarden-Setup.exe"', c);
      assert.equal(res.headers.get('x-evil'), null);
    }
    await server.pool.query("UPDATE pairing_codes SET expires_at = now() - interval '1 second' WHERE code = $1", [made.code]);
    assert.equal((await download(made.link)).headers.get('content-disposition'), 'attachment; filename="FamilyScreenWarden-Setup.exe"');
  });

  it('the workflow leaves X-Notes out when nothing was written: that is a version without notes', async () => {
    const exe = fakeInstaller();
    const ok = await publish(exe, '2.0.1', { 'X-Notes': '' });
    assert.equal(ok.status, 200, ok.text);
    const row = await server.pool.query("SELECT notes FROM windows_releases WHERE version = '2.0.1'");
    assert.equal(row.rows[0].notes, '');
  });

  it('only the newest 3 versions keep their file', async () => {
    assert.equal((await publish(fakeInstaller(), '2.1.0')).status, 200);
    assert.deepEqual(fs.readdirSync(dir()).sort(), ['2.0.0.exe', '2.0.1.exe', '2.1.0.exe']);
    assert.equal((await download('/api/warden/download?v=1.0.1')).status, 404);
    assert.equal((await download('/api/warden/download?v=1.0.2')).status, 404);
    assert.equal((await download('/api/warden/download?v=2.0.0')).status, 200);
    // An older version published late does not become "latest".
    assert.equal((await publish(fakeInstaller(), '1.5.0')).status, 200);
    assert.equal((await pcClient().get('/internal/windows/latest')).body.version, '2.1.0');
  });

  it('publishing is off without a long PUBLISH_TOKEN, and an upload that is too big is refused', async () => {
    const noToken = await startServer({ BILLING_ENABLED: '', PUBLISH_TOKEN: 'short' });
    try {
      const res = await fetch(`${noToken.url}/internal/windows/publish`, { method: 'POST', headers: { Authorization: 'Bearer short', 'X-FSW-Upload': '1', 'X-Version': '3.0.0' }, body: fakeInstaller() });
      assert.equal(res.status, 503);
    } finally {
      await noToken.close();
    }
    // More than 200 MB by its own Content-Length: refused before a byte is kept.
    const res = await new Promise<number>((resolve, reject) => {
      const u = new URL(`${server.url}/internal/windows/publish`);
      const req = http.request(
        { host: u.hostname, port: u.port, path: u.pathname, method: 'POST', headers: { Authorization: `Bearer ${TOKEN}`, 'X-FSW-Upload': '1', 'X-Version': '3.0.0', 'Content-Length': String(200 * 1024 * 1024 + 1) } },
        (r) => {
          resolve(r.statusCode ?? 0);
          r.resume();
          req.destroy();
        },
      );
      req.on('error', reject);
      req.write(Buffer.from('MZ'));
    });
    assert.equal(res, 413);
    assert.equal((await pcClient().get('/internal/windows/latest')).body.version, '2.1.0');
    assert.equal(fs.readdirSync(dir()).some((f) => f.startsWith('3.0.0')), false);
  });
});

describe('the parents PC pages: folders, apps, and what a phone is not', () => {
  it('apps sit in folders by kind; a parent makes folders, moves apps and switches a whole folder', async () => {
    const f = await familyPc('folders@example.com', ['Fay'], 'machine-folders-0001');
    const kid = f.kids[0] as string;
    const add = async (name: string, exe?: string): Promise<string> => (await f.parent.post(`/api/kids/${kid}/pc-apps`, { name, exe })).body.app.id;
    const roblox = await add('Roblox', 'robloxplayerbeta.exe');
    const terraria = await add('Terraria', 'terraria.exe');
    const paint = await add('Tux Paint', 'tuxpaint.exe');
    const page = async (): Promise<Json> => (await f.parent.get(`/api/kids/${kid}/pc`)).body;
    let p = await page();
    assert.deepEqual(p.folders.map((x: Json) => [x.id, x.name, x.hidden]), [
      ['cat:game', 'Games', false], ['cat:launcher', 'Game launchers', false], ['cat:school', 'School', false], ['cat:video', 'Videos', false],
      ['cat:browser', 'Browsers', false], ['cat:other', 'Other', false], ['cat:system', 'Windows tools', true],
    ]);
    assert.deepEqual(p.apps.map((a: Json) => [a.name, a.category, a.folderId]), [['Roblox', 'game', null], ['Terraria', 'game', null], ['Tux Paint', 'other', null]]);

    const made = await f.parent.post(`/api/kids/${kid}/app-folders`, { name: 'Weekend only' });
    assert.equal(made.status, 201, made.text);
    const folder = made.body.id as string;
    assert.deepEqual(made.body.folders.map((x: Json) => x.name).slice(4), ['Browsers', 'Weekend only', 'Other', 'Windows tools']);
    assert.equal((await f.parent.post(`/api/kids/${kid}/app-folders`, { name: '' })).status, 400);
    assert.equal((await f.parent.patch(`/api/app-folders/${folder}`, { name: 'Weekends' })).body.folders.find((x: Json) => x.id === folder).name, 'Weekends');

    assert.deepEqual((await f.parent.post(`/api/kids/${kid}/pc-apps/move`, { appIds: [roblox, terraria], to: folder })).body, { ok: true, moved: 2 });
    assert.deepEqual((await f.parent.post(`/api/kids/${kid}/pc-apps/move`, { appIds: [paint], to: 'cat:school' })).body, { ok: true, moved: 1 });
    assert.equal((await f.parent.post(`/api/kids/${kid}/pc-apps/move`, { appIds: [paint], to: 'cat:nonsense' })).status, 404);
    assert.equal((await f.parent.post(`/api/kids/${kid}/pc-apps/move`, { appIds: [], to: folder })).status, 400);
    p = await page();
    assert.deepEqual(p.apps.map((a: Json) => [a.name, a.category, a.folderId]), [['Roblox', 'game', folder], ['Terraria', 'game', folder], ['Tux Paint', 'school', null]]);

    // A whole folder off, then on: the PC gets exactly the allowed ones.
    assert.deepEqual((await f.parent.post(`/api/kids/${kid}/pc-apps/folder-allow`, { folder, allowed: false })).body, { ok: true, changed: 2 });
    const pc = f.pcs[0] as Client;
    assert.deepEqual((await pc.post('/api/warden/sync', {})).body.apps.map((a: Json) => a.name), ['Tux Paint']);
    await f.parent.post(`/api/kids/${kid}/pc-apps/folder-allow`, { folder, allowed: true });
    assert.equal((await pc.post('/api/warden/sync', {})).body.apps.length, 3);
    assert.deepEqual((await f.parent.post(`/api/kids/${kid}/pc-apps/folder-allow`, { folder: 'cat:school', allowed: false })).body, { ok: true, changed: 1 });

    // Windows tools: moving an app there switches it off, and the folder cannot be switched on as a whole.
    await f.parent.post(`/api/kids/${kid}/pc-apps/move`, { appIds: [terraria], to: 'cat:system' });
    p = await page();
    assert.deepEqual([p.apps[1].category, p.apps[1].allowed, p.apps[1].folderId], ['system', false, null]);
    assert.equal((await f.parent.post(`/api/kids/${kid}/pc-apps/folder-allow`, { folder: 'cat:system', allowed: true })).status, 400);
    // A system tool is added switched off even when asked for as allowed.
    assert.equal((await f.parent.post(`/api/kids/${kid}/pc-apps`, { name: 'Registry Editor', exe: 'regedit.exe', allowed: true })).body.app.allowed, false);

    // Removing a folder puts its apps back with their kind.
    assert.equal((await f.parent.del(`/api/app-folders/${folder}`)).status, 200);
    p = await page();
    const back = p.apps.find((x: Json) => x.id === roblox);
    assert.deepEqual([back.name, back.category, back.folderId], ['Roblox', 'game', null]);
    assert.equal((await f.parent.del(`/api/app-folders/${folder}`)).status, 404);
  });

  it('the PC-only actions are refused for a phone, and a phone gets none of the PC parts', async () => {
    const parent = await signIn(server, 'mixed@example.com');
    const kid = await createKid(parent, 'Pia');
    const code = (await parent.post('/api/devices/pairing-code', { kidId: kid, platform: 'android' })).body.code;
    const paired = await pcClient().post('/api/android/pair', { code, memberId: kid, deviceId: 'phone-mixed-0001' });
    assert.equal(paired.status, 200, paired.text);
    const phoneId = paired.body.computerId as string;
    for (const [url, body] of [['watch', { watchOnly: true }], ['shutdown', {}], ['install', { catalogId: 'steam' }], ['browse', { path: '' }]] as const) {
      assert.equal((await parent.post(`/api/devices/${phoneId}/${url}`, body)).status, 400, url);
    }
    const s = (await pcClient(paired.body.token).post('/api/warden/sync', { installResults: [], browseResult: null, shutdownAck: NOBODY })).body;
    for (const key of ['lockdown', 'browse', 'installs']) assert.equal(key in s, false, key);
    assert.equal(s.watchOnly, null);
    assert.equal(s.shutdown, null);
    assert.equal(s.launcher.enabled, true);
    // The phone's device carries no PC fields in the console.
    const device = (await parent.get('/api/devices')).body.devices[0];
    assert.equal('windowsUser' in device, false);
    // A phone asking the way a PC asks: the request is taken as a program name and never as a path.
    const asked = await pcClient(paired.body.token).post('/api/warden/request', { exe: '..\\..\\evil.exe', name: 'Evil' });
    assert.equal(asked.body.status, 'sent');
    assert.equal((await parent.get('/api/requests')).body.requests[0].identifier, 'evil.exe');
  });

  it('what a PC sends is cut to size and never trusted as it is', async () => {
    const f = await familyPc('limits@example.com', ['Lim'], 'machine-limits-0001');
    const pc = f.pcs[0] as Client;
    const kid = f.kids[0] as string;
    assert.equal((await pc.post('/api/warden/sync', { installed: Array.from({ length: 1001 }, (_, i) => ({ name: `a${i}` })) })).status, 400);
    assert.equal((await pc.post('/api/warden/sync', { blocked: Array.from({ length: 61 }, (_, i) => ({ exe: `a${i}.exe` })) })).status, 400);
    assert.equal((await pc.post('/api/warden/sync', { installResults: Array.from({ length: 21 }, () => ({})) })).status, 400);
    const ok = await pc.post('/api/warden/sync', {
      installed: [{ name: 'x'.repeat(500), exe: 'C:\\a\\b\\..\\Thing.EXE' }, { name: '' }, 'nonsense', { name: 'Dup' }, { name: 'dup', exe: 'second.exe' }],
      blocked: [{ exe: 'C:/Users/kid/Evil.exe', at: 'not a date' }, { exe: '' }, 7],
      live: { state: 'ok', foregroundName: 'y'.repeat(500), running: Array.from({ length: 100 }, (_, i) => `k${i}`), idleSeconds: -4 },
      browseResult: { id: NOBODY, path: 'C:\\', entries: [] },
      installResults: [{ id: NOBODY, status: 'done' }, { id: 'x', status: 'done' }],
    });
    assert.equal(ok.status, 200, ok.text);
    const row = (await server.pool.query('SELECT installed, blocked, live, browse, front_app FROM devices WHERE id = $1', [f.linked[0]?.computerId])).rows[0];
    assert.deepEqual(row.installed, [{ name: 'x'.repeat(120), exe: 'thing.exe', publisher: null }, { name: 'Dup', exe: null, publisher: null }]);
    assert.deepEqual(row.blocked, [{ exe: 'evil.exe', name: 'evil', path: null, at: null }]);
    assert.equal(row.live.foregroundName.length, 120);
    assert.equal(row.live.running.length, 40);
    assert.equal(row.live.idleSeconds, null);
    assert.equal(row.browse, null);
    assert.equal(row.front_app.length, 120);
    // A stray install result made no app.
    assert.deepEqual((await f.parent.get(`/api/kids/${kid}/pc`)).body.apps, []);
  });
});

describe('walls: a PC token reaches its own kid only, and families never see each other', () => {
  let a: Awaited<ReturnType<typeof familyPc>>;
  let b: Awaited<ReturnType<typeof familyPc>>;

  before(async () => {
    a = await familyPc('walls-a@example.com', ['Ann', 'Abe'], 'machine-walls-000A');
    b = await familyPc('walls-b@example.com', ['Bo'], 'machine-walls-000B');
  });

  it('a setup code only ever shows and pairs kids of the family that made it', async () => {
    const codeA = (await a.parent.post('/api/devices/pc-setup-code', {})).body.code;
    const check = (await pcClient().post('/api/warden/setup/check', { code: codeA })).body;
    assert.deepEqual(check.kids.map((k: Json) => k.name), ['Ann', 'Abe']);
    assert.equal(check.family, 'walls-a@example.com');
    // Family B's kid named with family A's code: "not in this family", and nothing is paired.
    const cross = await pcClient().post('/api/warden/setup/pair', { code: codeA, machineId: 'machine-walls-000C', pcName: 'X', kids: [{ memberId: b.kids[0], windowsUser: 'bo' }] });
    assert.equal(cross.status, 400);
    assert.match(cross.body.error, /not in this family/);
    const mixed = await pcClient().post('/api/warden/setup/pair', {
      code: codeA, machineId: 'machine-walls-000C', pcName: 'X', kids: [{ memberId: a.kids[0], windowsUser: 'ann' }, { memberId: b.kids[0], windowsUser: 'bo' }],
    });
    assert.equal(mixed.status, 400);
    assert.equal((await a.parent.get('/api/devices')).body.devices.length, 2);
    assert.equal((await b.parent.get('/api/devices')).body.devices.length, 1);
    // Family A's wizard run with family B's machine id touches nothing of family B.
    const sameMachine = await pcClient().post('/api/warden/setup/pair', { code: codeA, machineId: 'machine-walls-000B', pcName: 'X', kids: [{ memberId: a.kids[0], windowsUser: 'ann' }] });
    assert.equal(sameMachine.status, 200, sameMachine.text);
    assert.equal((await b.pcs[0]?.post('/api/warden/sync', {}))?.status, 200);
    assert.equal((await b.parent.get('/api/devices')).body.devices.length, 1);
  });

  it('each Windows account on a shared PC syncs, asks and acts for its own kid only', async () => {
    const [annPc, abePc] = a.pcs as [Client, Client];
    assert.equal((await annPc.post('/api/warden/sync', {})).body.kid.name, 'Ann');
    assert.equal((await abePc.post('/api/warden/sync', {})).body.kid.name, 'Abe');
    // Ann's chore cannot be ticked from Abe's account, nor from family B's PC.
    const chore = (await a.parent.post(`/api/kids/${a.kids[0]}/chores`, { name: 'Dishes', minutes: 5 })).body.chore.id;
    assert.equal((await abePc.post('/api/warden/launcher/act', { action: 'chore', id: chore })).status, 404);
    assert.equal((await b.pcs[0]?.post('/api/warden/launcher/act', { action: 'chore', id: chore }))?.status, 404);
    assert.equal((await annPc.post('/api/warden/launcher/act', { action: 'chore', id: chore })).body.ok, true);
    // Usage sent with another kid's app key counts for nobody's app.
    const annApp = (await a.parent.post(`/api/kids/${a.kids[0]}/pc-apps`, { name: 'Paint', exe: 'paint.exe' })).body.app.id;
    await abePc.post('/api/warden/sync', { usage: { day: TODAY, generalSeconds: 600, appSeconds: { [annApp]: 600 } } });
    assert.equal((await a.parent.get(`/api/kids/${a.kids[0]}`)).body.today.usedMinutes, 0);
    assert.equal((await a.parent.get(`/api/kids/${a.kids[1]}/pc`)).body.apps.length, 0);
    // A request from Abe's account is Abe's.
    await abePc.post('/api/warden/request', { exe: 'game.exe', name: 'Game' });
    assert.deepEqual((await a.parent.get('/api/requests')).body.requests.map((r: Json) => r.kidName), ['Abe']);
    assert.deepEqual((await annPc.post('/api/warden/sync', {})).body.requests, []);
    assert.equal((await b.parent.get('/api/requests')).body.requests.length, 0);
  });

  it('another family gets 404 on every PC route, and a signed-out visitor 401', async () => {
    const kidA = a.kids[0] as string;
    const pcA = a.linked[0]?.computerId as string;
    const folder = (await a.parent.post(`/api/kids/${kidA}/app-folders`, { name: 'Private' })).body.id as string;
    const appA = (await a.parent.post(`/api/kids/${kidA}/pc-apps`, { name: 'Chess', exe: 'chess.exe' })).body.app.id as string;
    const browse = (await a.parent.post(`/api/devices/${pcA}/browse`, { path: '' })).body.id as string;
    const calls: Array<[string, string, Json?]> = [
      ['GET', `/api/kids/${kidA}/pc`],
      ['PUT', `/api/kids/${kidA}/pc-rules`, { launcher: false, taskManager: false, settings: false, store: false, commandLine: false }],
      ['POST', `/api/kids/${kidA}/pc-apps`, { name: 'Sneaky', exe: 'sneaky.exe' }],
      ['POST', `/api/kids/${kidA}/pc-apps/move`, { appIds: [appA], to: 'cat:system' }],
      ['POST', `/api/kids/${kidA}/pc-apps/folder-allow`, { folder: 'cat:other', allowed: false }],
      ['POST', `/api/kids/${kidA}/app-folders`, { name: 'Theirs' }],
      ['PATCH', `/api/app-folders/${folder}`, { name: 'Renamed' }],
      ['DELETE', `/api/app-folders/${folder}`],
      ['POST', `/api/devices/${pcA}/watch`, { watchOnly: true }],
      ['POST', `/api/devices/${pcA}/shutdown`, {}],
      ['POST', `/api/devices/${pcA}/install`, { catalogId: 'steam' }],
      ['POST', `/api/devices/${pcA}/browse`, { path: '' }],
      ['GET', `/api/devices/${pcA}/browse/${browse}`],
      ['POST', `/api/devices/${pcA}/unlock-code`, {}],
    ];
    const nobody = new Client(server.url);
    for (const [method, url, body] of calls) {
      assert.equal((await b.parent.send(method, url, body)).status, 404, `${method} ${url} as another family`);
      assert.equal((await nobody.send(method, url, body)).status, 401, `${method} ${url} signed out`);
    }
    assert.equal((await nobody.post('/api/devices/pc-setup-code', {})).status, 401);
    assert.equal((await nobody.get('/api/windows-app')).status, 401);
    // Family B moving family A's app into family B's own folder, or its own app into family A's folder: nothing moves.
    const kidB = b.kids[0] as string;
    const folderB = (await b.parent.post(`/api/kids/${kidB}/app-folders`, { name: 'Mine' })).body.id as string;
    assert.deepEqual((await b.parent.post(`/api/kids/${kidB}/pc-apps/move`, { appIds: [appA], to: folderB })).body, { ok: true, moved: 0 });
    assert.equal((await b.parent.post(`/api/kids/${kidB}/pc-apps/move`, { appIds: [appA], to: folder })).status, 404);
    // Nothing of family A changed.
    const page = (await a.parent.get(`/api/kids/${kidA}/pc`)).body;
    assert.deepEqual(page.rules, { launcher: true, taskManager: true, settings: true, store: true, commandLine: true });
    assert.deepEqual(page.apps.map((x: Json) => [x.name, x.category, x.folderId, x.allowed]), [['Chess', 'other', null, true], ['Paint', 'other', null, true]]);
    assert.equal(page.folders.find((x: Json) => x.id === folder).name, 'Private');
    assert.deepEqual([page.pcs[0].watchOnly, page.pcs[0].turningOff], [null, false]);
    const s = (await a.pcs[0]?.post('/api/warden/sync', {}))?.body as Json;
    assert.deepEqual([s.installs, s.shutdown, s.watchOnly], [[], null, null]);
    // The PC of family B cannot answer family A's folder question or finish its installs.
    const job = (await a.parent.post(`/api/devices/${pcA}/install`, { catalogId: 'zoom' })).body.id as string;
    await b.pcs[0]?.post('/api/warden/sync', { browseResult: { id: browse, path: '', entries: [{ name: 'C:\\', kind: 'drive' }] }, installResults: [{ id: job, status: 'done' }] });
    assert.equal((await a.parent.get(`/api/devices/${pcA}/browse/${browse}`)).body.waiting, true);
    assert.equal((await a.parent.get(`/api/kids/${kidA}/pc`)).body.catalog.find((c: Json) => c.id === 'zoom').on[0].status, 'waiting');
    assert.equal((await b.parent.get(`/api/kids/${kidB}/pc`)).body.apps.length, 0);
  });

  it('removing a PC place ends its token; removing the kid removes the place', async () => {
    const pcB = b.linked[0]?.computerId as string;
    assert.equal((await b.parent.del(`/api/devices/${pcB}`)).status, 200);
    assert.equal((await b.pcs[0]?.post('/api/warden/sync', {}))?.status, 401);
    assert.equal((await b.pcs[0]?.post('/api/warden/launcher', {}))?.status, 401);
    assert.equal((await b.pcs[0]?.post('/api/warden/request', { exe: 'a.exe' }))?.status, 401);
    assert.equal((await a.parent.del(`/api/kids/${a.kids[1]}`)).status, 200);
    assert.equal((await a.pcs[1]?.post('/api/warden/sync', {}))?.status, 401);
  });
});

describe('the app\'s own contract notes (windows/SERVER-CONTRACT.md)', () => {
  it('"Only watch for the first day": observeOnly true starts the PC in watch-only mode until a parent starts the rules', async () => {
    const parent = await signIn(server, 'firstday@example.com');
    const kid = await createKid(parent, 'Fia');
    const code = (await parent.post('/api/devices/pc-setup-code', {})).body.code;
    // What the wizard sends: a 32-character hex machine id, and observeOnly only when the switch is on.
    const paired = await pcClient().post('/api/warden/setup/pair', {
      code, machineId: '0123456789abcdef0123456789abcdef', pcName: 'Kids PC', version: '1.0.12',
      kids: [{ memberId: kid, windowsUser: 'fia', launcher: { enabled: true, layout: 'bright', theme: 'galaxy', lookLocked: false }, bedtime: { schoolOn: true, schoolTime: '20:30', otherOn: true, otherTime: '21:30' } }],
      safety: { safeSearch: true, youtubeRestrict: true, taskManager: true, settings: true, store: true, commandLine: true },
      observeOnly: true,
    });
    assert.equal(paired.status, 200, paired.text);
    assert.deepEqual(Object.keys(paired.body.kids[0]).sort(), ['computerId', 'memberId', 'name', 'secret', 'token', 'windowsUser']);
    const pc = pcClient(paired.body.kids[0].token);
    assert.equal((await pc.post('/api/warden/sync', { version: '1.0.12', unlocksUsed: [] })).body.watchOnly, true);
    assert.equal((await parent.get('/api/devices')).body.devices[0].watchOnly, true);
    await parent.post(`/api/devices/${paired.body.kids[0].computerId}/watch`, { watchOnly: false });
    assert.equal((await pc.post('/api/warden/sync', { version: '1.0.12', unlocksUsed: [] })).body.watchOnly, false);
    // The wizard run again with the switch off leaves the field out: null, "keep what setup chose".
    const again = await pcClient().post('/api/warden/setup/pair', { code, machineId: '0123456789abcdef0123456789abcdef', pcName: 'Kids PC', kids: [{ memberId: kid, windowsUser: 'fia' }] });
    assert.equal((await pcClient(again.body.kids[0].token).post('/api/warden/sync', {})).body.watchOnly, null);
  });

  it('the sync answer has every field the app reads, the whole allowance of the day for the launcher meter, and takes the timestamps the app sends', async () => {
    const f = await familyPc('fields@example.com', ['Fil'], 'machine-fields-0001');
    const pc = f.pcs[0] as Client;
    const s = (await pc.post('/api/warden/sync', {
      version: '1.0.12', unlocksUsed: [],
      // .NET's round-trip format: seven digits of a second and an offset.
      blocked: [{ exe: 'steam.exe', path: 'C:\\Steam\\steam.exe', name: 'Steam', at: new Date(Date.now() - 5000).toISOString().replace('Z', '0000+00:00') }],
      blockedSites: [{ host: 'example.com', at: new Date(Date.now() - 5000).toISOString().replace('Z', '0000+00:00') }],
      live: { state: 'pass', foreground: '', foregroundName: '', running: [], launcher: false, observeOnly: false, idleSeconds: 0 },
    })).body;
    for (const key of ['serverTime', 'day', 'dayEndsAt', 'paused', 'locked', 'kid', 'allowance', 'used', 'apps', 'sites', 'web', 'safeSearch', 'launcher', 'lockdown',
      'watchOnly', 'bedtime', 'warnMinutes', 'requests', 'voidUnlocks', 'shutdown', 'shutdownCancel', 'update', 'browse', 'installs', 'fastSync']) {
      assert.equal(key in s, true, key);
    }
    assert.deepEqual(Object.keys(s.allowance).sort(), ['appMinutes', 'baseMinutes', 'extraMinutes', 'generalMinutes']);
    assert.equal(s.allowance.generalMinutes, 120);
    await f.parent.post(`/api/kids/${f.kids[0]}/grant`, { minutes: 30 });
    assert.equal((await pc.post('/api/warden/sync', {})).body.allowance.generalMinutes, 150);
    const blocked = (await f.parent.get(`/api/kids/${f.kids[0]}/pc`)).body.blocked;
    assert.match(blocked[0].at, /^\d{4}-\d{2}-\d{2}T/);
    // The launcher answer: a chat list (even when empty), so the family chat shows.
    const info = (await pc.post('/api/warden/launcher', {})).body;
    assert.deepEqual(info.chat, []);
    for (const key of ['kid', 'chores', 'choreMinutes', 'bedtimeText', 'dayText']) assert.equal(key in info, true, key);
    // The update address is a path on this server.
    assert.match(s.update.url, /^\/api\/warden\/download\?v=\d+\.\d+\.\d+$/);
  });
});

describe('limits on what a PC can do before it is paired', () => {
  it('too many setup tries from one address are slowed down, on every setup route', async () => {
    const strict = await startServer({ BILLING_ENABLED: '' }, { ipLimits: { links: 100, verify: 100, pair: 3, api: 1000 } });
    try {
      const c = new Client(strict.url);
      const statuses = [];
      statuses.push((await c.post('/api/warden/setup/check', { code: 'AAAA-BBBB' })).status);
      statuses.push((await c.post('/api/warden/pair', { code: 'AAAA-BBBB' })).status);
      statuses.push((await c.post('/api/warden/setup/pair', { code: 'AAAA-BBBB', machineId: 'machine-strict-0001', pcName: 'X', kids: [{ memberId: NOBODY, windowsUser: 'x' }] })).status);
      statuses.push((await c.post('/api/warden/setup/pair', { code: 'AAAA-BBBB', machineId: 'machine-strict-0001', pcName: 'X', kids: [{ memberId: NOBODY, windowsUser: 'x' }] })).status);
      statuses.push((await c.post('/api/warden/pair', { code: 'AAAA-BBBB' })).status);
      assert.deepEqual(statuses, [400, 400, 400, 429, 429]);
    } finally {
      await strict.close();
    }
  });

  it('an expired setup code is of no use', async () => {
    const parent = await signIn(server, 'expired@example.com');
    const kid = await createKid(parent, 'Eve');
    const code = (await parent.post('/api/devices/pc-setup-code', {})).body.code;
    await server.pool.query("UPDATE pairing_codes SET expires_at = now() - interval '1 second' WHERE code = $1", [code]);
    assert.equal((await pcClient().post('/api/warden/setup/check', { code })).status, 400);
    assert.equal((await pcClient().post('/api/warden/setup/pair', { code, machineId: 'machine-expired-0001', pcName: 'X', kids: [{ memberId: kid, windowsUser: 'eve' }] })).status, 400);
  });
});
