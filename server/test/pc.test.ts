/** The pure parts of Windows PC support (src/pc.ts) and the update answer. No database. */
import assert from 'node:assert/strict';
import { describe, it } from 'node:test';
import {
  BUILTIN_FOLDERS,
  INSTALL_CATALOG,
  builtinCategory,
  catalogItem,
  exeName,
  foundApps,
  fromWizardBedtime,
  isBrowsePath,
  isNotAppExe,
  isWindowsUser,
  nameFromExe,
  pcCategory,
  pcIdentifier,
  readBlocked,
  readBrowseResult,
  readInstalled,
  readLive,
  shutdownCountingDown,
  shutdownPending,
  suggestion,
  wizardBedtime,
} from '../src/pc';
import { windowsUpdate } from '../src/releases';
import { looksLikeExe, windowsReleaseFile } from '../src/files';

describe('kinds of PC app', () => {
  it('guesses the kind from the name and the program', () => {
    assert.equal(pcCategory('Steam', 'steam.exe'), 'launcher');
    assert.equal(pcCategory('Epic Games Launcher'), 'launcher');
    assert.equal(pcCategory('Minecraft Launcher', 'minecraftlauncher.exe'), 'launcher');
    assert.equal(pcCategory('Minecraft: Java Edition'), 'game');
    assert.equal(pcCategory('Roblox', 'robloxplayerbeta.exe'), 'game');
    assert.equal(pcCategory('Google Chrome', 'chrome.exe'), 'browser');
    assert.equal(pcCategory('Microsoft Edge', 'msedge.exe'), 'browser');
    assert.equal(pcCategory('LibreOffice', 'soffice.exe'), 'school');
    assert.equal(pcCategory('VLC media player', 'vlc.exe'), 'video');
    assert.equal(pcCategory('Spotify', 'spotify.exe'), 'other');
    // Admin tools win over everything else.
    assert.equal(pcCategory('Windows PowerShell', 'powershell.exe'), 'system');
    assert.equal(pcCategory('Registry Editor'), 'system');
    assert.equal(pcCategory('Event Viewer'), 'system');
    assert.equal(pcCategory('Task Manager', 'taskmgr.exe'), 'system');
  });

  it('suggests allowing games, browsers, school and video apps, and blocking the rest', () => {
    assert.deepEqual(['game', 'browser', 'school', 'video'].map((c) => suggestion(c as 'game').action), ['allow', 'allow', 'allow', 'allow']);
    assert.deepEqual(['launcher', 'system', 'other'].map((c) => suggestion(c as 'game').action), ['block', 'block', 'block']);
    for (const f of BUILTIN_FOLDERS) assert.ok(suggestion(f.category).reason.length > 10);
  });

  it('built-in folders are the kinds; only Windows tools is hidden', () => {
    assert.deepEqual(BUILTIN_FOLDERS.map((f) => f.id), ['cat:game', 'cat:launcher', 'cat:school', 'cat:video', 'cat:browser', 'cat:other', 'cat:system']);
    assert.deepEqual(BUILTIN_FOLDERS.filter((f) => f.hidden).map((f) => f.category), ['system']);
    assert.equal(builtinCategory('cat:game'), 'game');
    assert.equal(builtinCategory('cat:nope'), null);
    assert.equal(builtinCategory('game'), null);
    assert.equal(builtinCategory(7), null);
  });
});

describe('program names', () => {
  it('a path is cut down to the lower-case program name', () => {
    assert.equal(exeName('C:\\Program Files\\Foo\\Foo App.EXE'), 'foo app.exe');
    assert.equal(exeName('C:/Games/Bar.exe'), 'bar.exe');
    assert.equal(exeName('..\\..\\Windows\\System32\\cmd.exe'), 'cmd.exe');
    assert.equal(exeName('  Plain.exe '), 'plain.exe');
    assert.equal(exeName('a\u0000b.exe'), 'ab.exe');
    assert.equal(exeName('x'.repeat(300)).length, 120);
    assert.equal(nameFromExe('C:\\x\\EOSBootstrapper.exe'), 'eosbootstrapper');
  });

  it('uninstallers, setups, updaters and helpers are never the app', () => {
    for (const e of ['uninstall.exe', 'unins000.exe', 'Uninst.exe', 'setup.exe', 'installer.exe', 'Update.exe', 'updater.exe', 'foo-setup.exe', 'steamwebhelper.exe', 'crashhandler64.exe', 'C:\\Steam\\uninstall.exe']) {
      assert.equal(isNotAppExe(e), true, e);
    }
    for (const e of ['steam.exe', 'minecraftlauncher.exe', 'setupwizardgame.exe', 'notepad++.exe']) assert.equal(isNotAppExe(e), false, e);
  });

  it('an app is identified by its program, or by a slug of its name when no program is known', () => {
    assert.equal(pcIdentifier('Minecraft Launcher', 'MinecraftLauncher.exe'), 'minecraftlauncher.exe');
    assert.equal(pcIdentifier('Steam', 'C:\\Steam\\uninstall.exe'), 'steam');
    assert.equal(pcIdentifier('Bloons TD 6'), 'bloons-td-6');
    assert.equal(pcIdentifier('Pokémon Café', null), 'pokemon-cafe');
    assert.equal(pcIdentifier('!!!', ''), 'app');
  });

  it('Windows account names', () => {
    for (const ok of ['mia', 'Mia Test', 'kid.1', 'o\'neil', 'a'.repeat(104)]) assert.equal(isWindowsUser(ok), true, ok);
    for (const bad of ['', '   ', 'a\\b', 'a/b', 'a:b', 'a"b', 'a|b', 'a<b', 'a*b', 'a'.repeat(105), 7, null, 'a\u0001b']) assert.equal(isWindowsUser(bad), false, String(bad));
  });
});

describe('what a PC reports', () => {
  it('the installed list: one entry per name, names and programs cut to size', () => {
    const list = readInstalled([
      { name: ' Steam ', exe: 'C:\\Steam\\Steam.exe', publisher: 'Valve' },
      { name: 'steam', exe: 'other.exe' },
      { name: 'No program' },
      { name: '' },
      { exe: 'nameless.exe' },
      null,
      'text',
      { name: 'x'.repeat(300), exe: 5, publisher: 9 },
    ]);
    assert.deepEqual(list, [
      { name: 'Steam', exe: 'steam.exe', publisher: 'Valve' },
      { name: 'No program', exe: null, publisher: null },
      { name: 'x'.repeat(120), exe: null, publisher: null },
    ]);
  });

  it('blocked tries: one per program, a bad or future time is dropped, a missing name comes from the program', () => {
    const now = new Date('2026-03-11T21:00:00Z');
    const list = readBlocked(
      [
        { exe: 'Roblox.exe', name: 'Roblox', path: 'C:\\Users\\k\\Roblox.exe', at: '2026-03-11T20:00:00Z' },
        { exe: 'roblox.exe', at: '2026-03-11T19:00:00Z' },
        { exe: 'C:\\x\\Thing.exe', at: '2030-01-01T00:00:00Z' },
        { exe: 'other.exe', at: 'yesterday' },
        { name: 'no exe' },
        3,
      ],
      now,
    );
    assert.deepEqual(list, [
      { exe: 'roblox.exe', name: 'Roblox', path: 'C:\\Users\\k\\Roblox.exe', at: '2026-03-11T20:00:00.000Z' },
      { exe: 'thing.exe', name: 'thing', path: null, at: null },
      { exe: 'other.exe', name: 'other', path: null, at: null },
    ]);
  });

  it('found apps leave out what is in the list already, by program or by name', () => {
    const installed = readInstalled([
      { name: 'Steam', exe: 'steam.exe' },
      { name: 'Bloons TD 6' },
      { name: 'Zoom', exe: 'Zoom.exe' },
      { name: 'Google Chrome', exe: 'chrome.exe' },
      { name: 'Zoom Workplace', exe: 'zoom.exe' },
    ]);
    const found = foundApps(installed, new Set(['steam.exe', 'bloons-td-6']));
    assert.deepEqual(found.map((f) => [f.name, f.identifier, f.category, f.action]), [
      ['Google Chrome', 'chrome.exe', 'browser', 'allow'],
      // Two names for one program: listed once.
      ['Zoom', 'zoom.exe', 'school', 'allow'],
    ]);
    assert.deepEqual(foundApps(installed, new Set(['steam.exe', 'bloons-td-6', 'zoom.exe', 'google-chrome'])), []);
  });

  it('the live report keeps only what it knows, cut to size', () => {
    assert.equal(readLive(null), null);
    assert.equal(readLive('ok'), null);
    assert.deepEqual(readLive({ state: 'ok', foreground: 'k1', foregroundName: 'Minecraft', running: ['a', 7, 'b'], launcher: true, observeOnly: 'no', idleSeconds: 12.9, extra: { deep: true } }), {
      state: 'ok', foreground: 'k1', foregroundName: 'Minecraft', running: ['a', 'b'], launcher: true, observeOnly: null, idleSeconds: 12,
    });
    assert.equal(readLive({ running: Array.from({ length: 90 }, (_, i) => `k${i}`) })?.running.length, 40);
  });

  it('a folder listing: an id, and entries of the three known kinds only', () => {
    assert.equal(readBrowseResult(null), null);
    assert.equal(readBrowseResult({ id: 'nope', entries: [] }), null);
    const id = '0f0f0f0f-0f0f-4f0f-8f0f-0f0f0f0f0f0f';
    assert.deepEqual(readBrowseResult({ id: id.toUpperCase(), path: 'C:\\', entries: [{ name: 'C:\\', kind: 'drive', label: 'Windows (C:)' }, { name: 'Games', kind: 'dir' }, { name: 'a.exe', kind: 'exe' }, { name: 'a.txt', kind: 'file' }, { kind: 'dir' }], error: '' }), {
      id, path: 'C:\\', entries: [{ name: 'C:\\', kind: 'drive', label: 'Windows (C:)' }, { name: 'Games', kind: 'dir', label: null }, { name: 'a.exe', kind: 'exe', label: null }], error: null,
    });
    assert.equal(readBrowseResult({ id, entries: Array.from({ length: 700 }, (_, i) => ({ name: `f${i}`, kind: 'dir' })) })?.entries.length, 600);
  });
});

describe('what a parent may ask a PC', () => {
  it('folders: the drives, or a plain path on a drive that never climbs', () => {
    for (const ok of ['', 'C:', 'C:\\', 'C:\\Program Files\\Steam', 'D:/Games', 'C:\\My..Games']) assert.equal(isBrowsePath(ok), true, ok);
    for (const bad of ['..', 'C:\\Games\\..', 'C:\\Games\\..\\Windows', 'C:/a/../b', '\\\\server\\share', 'Games', '/etc', 'C:\\a|b', 'C:\\a\u0000', 'C:\\' + 'a'.repeat(400), 5, null]) {
      assert.equal(isBrowsePath(bad), false, String(bad));
    }
  });

  it('installs: only the programs in the list, each with a winget id and its programs', () => {
    assert.equal(catalogItem('steam')?.wingetId, 'Valve.Steam');
    assert.equal(catalogItem('Valve.Steam'), undefined);
    assert.equal(catalogItem(undefined), undefined);
    assert.equal(new Set(INSTALL_CATALOG.map((c) => c.id)).size, INSTALL_CATALOG.length);
    for (const c of INSTALL_CATALOG) {
      // The shape the Windows app accepts before it hands an id to winget.
      assert.match(c.wingetId, /^[A-Za-z0-9][A-Za-z0-9.\-_]{2,100}$/, c.id);
      assert.ok(c.exes.length >= 1 && c.exes.every((e) => e === e.toLowerCase() && e.endsWith('.exe') || e.endsWith('.bin')), c.id);
      assert.equal(isNotAppExe(c.exes[0] ?? ''), false, c.id);
    }
  });

  it('turn off: pending for 10 minutes until the PC picks it up, then counting down for 75 seconds unless cancelled', () => {
    const t = Date.parse('2026-03-11T21:00:00Z');
    const none = { shutdown_id: null, shutdown_at: null, shutdown_acked_at: null, shutdown_cancel_id: null };
    assert.equal(shutdownPending(none, t), false);
    assert.equal(shutdownCountingDown(none, t), false);
    const asked = { ...none, shutdown_id: 'a', shutdown_at: new Date(t) };
    assert.equal(shutdownPending(asked, t + 9 * 60_000), true);
    assert.equal(shutdownPending(asked, t + 10 * 60_000), false);
    const acked = { ...asked, shutdown_acked_at: new Date(t + 5000) };
    assert.equal(shutdownPending(acked, t + 6000), false);
    assert.equal(shutdownCountingDown(acked, t + 60_000), true);
    assert.equal(shutdownCountingDown(acked, t + 5000 + 75_000), false);
    assert.equal(shutdownCountingDown({ ...acked, shutdown_cancel_id: 'a' }, t + 60_000), false);
    // A cancel of an older turn-off does not stop a newer one.
    assert.equal(shutdownCountingDown({ ...acked, shutdown_cancel_id: 'older' }, t + 60_000), true);
  });
});

describe('bedtime in the setup wizard', () => {
  it('reads the kid: one switch shown as two, and the two start times', () => {
    assert.deepEqual(wizardBedtime({ bedtime_enabled: true, bed_school_start: '20:30', bed_other_start: '21:30' }), { schoolOn: true, schoolTime: '20:30', otherOn: true, otherTime: '21:30' });
    assert.deepEqual(wizardBedtime({ bedtime_enabled: false, bed_school_start: '19:00', bed_other_start: '20:00' }), { schoolOn: false, schoolTime: '19:00', otherOn: false, otherTime: '20:00' });
  });

  it('writes the kid: on when either switch is on; a night that is off keeps its time', () => {
    assert.deepEqual(fromWizardBedtime({ schoolOn: true, schoolTime: '19:45', otherOn: true, otherTime: '21:00' }), { enabled: true, schoolStart: '19:45', otherStart: '21:00' });
    assert.deepEqual(fromWizardBedtime({ schoolOn: true, schoolTime: '19:45', otherOn: false, otherTime: '21:00' }), { enabled: true, schoolStart: '19:45', otherStart: null });
    assert.deepEqual(fromWizardBedtime({ schoolOn: false, schoolTime: '19:45', otherOn: false, otherTime: '21:00' }), { enabled: false, schoolStart: null, otherStart: null });
    for (const bad of [null, 'x', {}, { schoolOn: true, otherOn: true }, { schoolOn: true, schoolTime: '25:00', otherOn: true, otherTime: '21:00' }, { schoolOn: 'yes', schoolTime: '19:00', otherOn: true, otherTime: '21:00' }]) {
      assert.equal(fromWizardBedtime(bad), null);
    }
  });
});

describe('the installer', () => {
  it('the update answer: version, a path on this server, checksum and size; null when nothing is published', () => {
    assert.equal(windowsUpdate(null), null);
    assert.deepEqual(windowsUpdate({ version: '1.2.3', size: 4567, sha256: 'ab'.repeat(32), notes: 'n', createdAt: '2026-03-11T00:00:00.000Z' }), {
      version: '1.2.3', url: '/api/warden/download?v=1.2.3', sha256: 'ab'.repeat(32), size: 4567,
    });
  });

  it('is kept by version under releases/windows, and must start like a Windows program', () => {
    assert.equal(windowsReleaseFile('/data', '1.2.3'), '/data/releases/windows/1.2.3.exe');
    const head = (s: string): Buffer => Buffer.from(s, 'latin1');
    assert.equal(looksLikeExe({ size: 200_000, sha256: '', head: head('MZ\x90\x00') }, 100_000), true);
    assert.equal(looksLikeExe({ size: 200_000, sha256: '', head: head('PK\x03\x04') }, 100_000), false);
    assert.equal(looksLikeExe({ size: 50, sha256: '', head: head('MZ') }, 100_000), false);
  });
});
