import { describe, expect, it } from 'vitest';
import type { Device, PcApp, PcFolder } from '../api/types';
import { childPath, clockTime, folderSummary, folderViews, groupPcs, megabytes, minutesLeft, parentPath, pcStatusText, spacedCode, watchState } from './pc';

const device = (over: Partial<Device>): Device => ({
  id: 'd1', name: 'KITCHEN-PC', platform: 'windows', model: null, osVersion: null, appVersion: '1.0.1', kidId: 'k1', kidName: 'Mia',
  status: 'in_use', lastSeenAt: null, ...over,
});
const app = (over: Partial<PcApp>): PcApp => ({
  id: 'a1', kind: 'app', platform: 'windows', identifier: 'x.exe', name: 'X', allowed: true, free: false, limitMinutes: null, usedMinutes: 0,
  category: 'game', folderId: null, exes: ['x.exe'], ...over,
});
const folders: PcFolder[] = [
  { id: 'cat:game', name: 'Games', category: 'game', hidden: false, own: false },
  { id: 'cat:school', name: 'School', category: 'school', hidden: false, own: false },
  { id: 'f1', name: 'Weekends', category: null, hidden: false, own: true },
  { id: 'cat:other', name: 'Other', category: 'other', hidden: false, own: false },
  { id: 'cat:system', name: 'Windows tools', category: 'system', hidden: true, own: false },
];

describe('PCs on the Devices page', () => {
  it('groups the Windows accounts of one PC, and leaves phones out', () => {
    const groups = groupPcs([
      device({ id: 'd1', machineId: 'm1', windowsUser: 'mia' }),
      device({ id: 'p1', platform: 'android', name: 'Phone' }),
      device({ id: 'd2', machineId: 'm1', windowsUser: 'max', kidName: 'Max' }),
      device({ id: 'd3', machineId: null, name: 'Laptop' }),
      device({ id: 'd4', name: 'Old PC' }),
    ]);
    expect(groups.map((g) => [g.name, g.accounts.map((a) => a.id)])).toEqual([['KITCHEN-PC', ['d1', 'd2']], ['Laptop', ['d3']], ['Old PC', ['d4']]]);
  });

  it('says whether a PC only watches: the console switch first, then what the PC reported', () => {
    expect(watchState({ watchOnly: true, live: null })).toBe('watching');
    expect(watchState({ watchOnly: false, live: { state: 'ok', foregroundName: null, launcher: true, observeOnly: true, at: null } })).toBe('rules');
    expect(watchState({ watchOnly: null, live: { state: 'ok', foregroundName: null, launcher: false, observeOnly: true, at: null } })).toBe('watching');
    expect(watchState({ watchOnly: null, live: null })).toBe('rules');
    expect(watchState({})).toBe('rules');
  });

  it('describes what a PC is doing', () => {
    const live = { state: 'ok', foregroundName: 'Minecraft', launcher: true, observeOnly: false, at: null };
    expect(pcStatusText({ status: 'in_use', live, frontApp: 'Old' })).toBe('Using Minecraft');
    expect(pcStatusText({ status: 'in_use', live: null, frontApp: 'Scratch' })).toBe('Using Scratch');
    expect(pcStatusText({ status: 'in_use', live: null, frontApp: null })).toBe('In use');
    expect(pcStatusText({ status: 'locked', live, frontApp: null })).toBe('Locked');
    expect(pcStatusText({ status: 'in_use', live: { ...live, state: 'signed-out' }, frontApp: null })).toBe('On, signed out');
    expect(pcStatusText({ status: 'locked', live: { ...live, state: 'screen-locked' }, frontApp: null })).toBe('On, screen locked');
    expect(pcStatusText({ status: 'off', live, frontApp: null })).toBe('Off or not signed in');
    expect(pcStatusText({ status: 'in_use', live, frontApp: null, turningOff: true })).toBe('Turning off');
  });
});

describe('the setup code', () => {
  it('is shown with a dash, and counts down in whole minutes', () => {
    expect(spacedCode('ABCD2345')).toBe('ABCD-2345');
    expect(spacedCode('SHORT')).toBe('SHORT');
    const now = Date.parse('2026-03-11T21:00:00Z');
    expect(minutesLeft('2026-03-11T21:30:00Z', now)).toBe(30);
    expect(minutesLeft('2026-03-11T21:00:01Z', now)).toBe(1);
    expect(minutesLeft('2026-03-11T20:59:00Z', now)).toBe(0);
    expect(minutesLeft('nonsense', now)).toBe(0);
  });

  it('formats a clock time and a file size', () => {
    expect(clockTime(new Date(2026, 2, 11, 21, 5))).toBe('9:05 pm');
    expect(clockTime(new Date(2026, 2, 11, 0, 30))).toBe('12:30 am');
    expect(clockTime(new Date(2026, 2, 11, 12, 0))).toBe('12:00 pm');
    expect(megabytes(500)).toBe('1 KB');
    expect(megabytes(300 * 1024)).toBe('300 KB');
    expect(megabytes(62.44 * 1048576)).toBe('62.4 MB');
  });
});

describe('app folders', () => {
  const apps = [
    app({ id: 'a1', name: 'Roblox', category: 'game', folderId: 'f1' }),
    app({ id: 'a2', name: 'Terraria', category: 'game', allowed: false }),
    app({ id: 'a3', name: 'Portal', category: 'game' }),
    app({ id: 'a4', name: 'Regedit', category: 'system', allowed: false }),
    app({ id: 'a5', name: 'Gone folder', category: 'school', folderId: 'removed' }),
  ];

  it('puts each app in its own folder or the folder of its kind, and hides empty built-in folders', () => {
    const views = folderViews(folders, apps);
    expect(views.map((v) => [v.folder.name, v.apps.map((a) => a.name), v.allowed])).toEqual([
      ['Games', ['Terraria', 'Portal'], 1],
      // A folder that no longer exists: the app shows with its kind.
      ['School', ['Gone folder'], 1],
      ['Weekends', ['Roblox'], 1],
      ['Windows tools', ['Regedit'], 0],
    ]);
    // A parent's own folder shows even when it is empty.
    expect(folderViews(folders, []).map((v) => v.folder.name)).toEqual(['Weekends']);
  });

  it('sums a folder up in a few words', () => {
    expect(folderSummary({ apps: [], allowed: 0 })).toBe('Empty');
    expect(folderSummary({ apps: [apps[1] as PcApp], allowed: 0 })).toBe('None allowed');
    expect(folderSummary({ apps: [apps[0] as PcApp], allowed: 1 })).toBe('Allowed');
    expect(folderSummary({ apps: apps.slice(0, 2), allowed: 2 })).toBe('All 2 allowed');
    expect(folderSummary({ apps: apps.slice(0, 3), allowed: 2 })).toBe('2 of 3 allowed');
  });
});

describe('looking through a PC folder by folder', () => {
  it('goes up one folder at a time, ending at the list of drives', () => {
    expect(parentPath('C:\\Games\\Portal 2')).toBe('C:\\Games');
    expect(parentPath('C:\\Games')).toBe('C:\\');
    expect(parentPath('C:\\Games\\')).toBe('C:\\');
    expect(parentPath('C:\\')).toBe('');
    expect(parentPath('C:')).toBe('');
    expect(parentPath('')).toBe('');
  });

  it('goes down into a drive, a folder or a program', () => {
    expect(childPath('', 'C:\\', 'drive')).toBe('C:\\');
    expect(childPath('', 'D:', 'drive')).toBe('D:\\');
    expect(childPath('C:\\', 'Games', 'dir')).toBe('C:\\Games');
    expect(childPath('C:\\Games', 'Portal 2', 'dir')).toBe('C:\\Games\\Portal 2');
    expect(childPath('C:\\Games\\Portal 2', 'portal2.exe', 'exe')).toBe('C:\\Games\\Portal 2\\portal2.exe');
  });
});
