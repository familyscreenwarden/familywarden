// Words and grouping for the Windows PC pages. Pure functions, tested in pc.test.ts.
import type { Device, PcApp, PcFolder, PcInstallStatus } from '../api/types';

/** One PC as the console shows it: its name and each kid's Windows account on it. */
export interface PcGroup {
  key: string;
  name: string;
  accounts: Device[];
}

/** Windows devices grouped by the PC they are on. A device without a PC id (paired with a one-kid code) stands alone. */
export function groupPcs(devices: Device[]): PcGroup[] {
  const groups = new Map<string, PcGroup>();
  for (const d of devices) {
    if (d.platform !== 'windows') continue;
    const key = d.machineId ? `pc:${d.machineId}` : `device:${d.id}`;
    const g = groups.get(key) ?? { key, name: d.name, accounts: [] };
    g.accounts.push(d);
    groups.set(key, g);
  }
  return [...groups.values()];
}

/** "Only watching" or "Rules on", from the console's switch and what the PC last reported. */
export function watchState(d: Pick<Device, 'watchOnly' | 'live'>): 'watching' | 'rules' {
  if (d.watchOnly === true) return 'watching';
  if (d.watchOnly === false) return 'rules';
  return d.live?.observeOnly ? 'watching' : 'rules';
}

/** What a kid's place on a PC is doing right now, in a few words. */
export function pcStatusText(d: Pick<Device, 'status' | 'live' | 'frontApp' | 'turningOff'>): string {
  if (d.turningOff) return 'Turning off';
  if (d.status === 'off') return 'Off or not signed in';
  const state = d.live?.state;
  if (state === 'signed-out') return 'On, signed out';
  if (state === 'screen-locked') return 'On, screen locked';
  if (d.status === 'locked') return 'Locked';
  const front = d.live?.foregroundName ?? d.frontApp;
  return front ? `Using ${front}` : 'In use';
}

/** "9:41 pm", for "expires at". */
export function clockTime(d: Date): string {
  const h = d.getHours();
  return `${h % 12 === 0 ? 12 : h % 12}:${String(d.getMinutes()).padStart(2, '0')} ${h < 12 ? 'am' : 'pm'}`;
}

/** Whole minutes left until `expiresAt` (0 when it has passed). */
export function minutesLeft(expiresAt: string, now: number): number {
  const t = Date.parse(expiresAt);
  return Number.isNaN(t) ? 0 : Math.max(0, Math.ceil((t - now) / 60000));
}

/** ABCD2345 → "ABCD-2345": easier to read aloud and to type. The app takes it with or without the dash. */
export function spacedCode(code: string): string {
  return code.length === 8 ? `${code.slice(0, 4)}-${code.slice(4)}` : code;
}

export function megabytes(bytes: number): string {
  return bytes < 1048576 ? `${Math.max(1, Math.round(bytes / 1024))} KB` : `${(bytes / 1048576).toFixed(1)} MB`;
}

export interface FolderView {
  folder: PcFolder;
  apps: PcApp[];
  allowed: number;
}

/**
 * Apps sorted into their folders: a parent's own folder when the app is in one, otherwise the folder of its kind.
 * Empty built-in folders are left out; a parent's own folders always show (they can be filled).
 */
export function folderViews(folders: PcFolder[], apps: PcApp[]): FolderView[] {
  const out: FolderView[] = [];
  const ownIds = new Set(folders.filter((f) => f.own).map((f) => f.id));
  for (const folder of folders) {
    const inside = apps.filter((a) => (folder.own ? a.folderId === folder.id : (!a.folderId || !ownIds.has(a.folderId)) && a.category === folder.category));
    if (inside.length === 0 && !folder.own) continue;
    out.push({ folder, apps: inside, allowed: inside.filter((a) => a.allowed).length });
  }
  return out;
}

/** "3 of 5 allowed", "All 2 allowed", "None allowed", "Empty". */
export function folderSummary(v: Pick<FolderView, 'apps' | 'allowed'>): string {
  const n = v.apps.length;
  if (n === 0) return 'Empty';
  if (v.allowed === 0) return 'None allowed';
  if (v.allowed === n) return n === 1 ? 'Allowed' : `All ${n} allowed`;
  return `${v.allowed} of ${n} allowed`;
}

export const INSTALL_LABEL: Record<PcInstallStatus, { text: string; cls: string }> = {
  waiting: { text: 'Waiting for the PC', cls: 'pill-peri' },
  installing: { text: 'Installing', cls: 'pill-peri' },
  done: { text: 'Installed', cls: 'pill-deep' },
  failed: { text: 'Did not install', cls: 'pill-warn' },
};

/** The folder above a Windows path: "C:\\Games\\Portal 2" → "C:\\Games", "C:\\Games" → "C:\\", "C:\\" → "" (the drives). */
export function parentPath(path: string): string {
  const p = path.replace(/[\\/]+$/, '');
  if (!p || /^[A-Za-z]:$/.test(p)) return '';
  const i = Math.max(p.lastIndexOf('\\'), p.lastIndexOf('/'));
  if (i < 0) return '';
  const up = p.slice(0, i);
  return /^[A-Za-z]:$/.test(up) ? `${up}\\` : up;
}

/** The path of an entry inside the folder being shown. A drive is its own path. */
export function childPath(path: string, name: string, kind: 'drive' | 'dir' | 'exe'): string {
  if (kind === 'drive') return name.endsWith('\\') ? name : `${name}\\`;
  return path.endsWith('\\') || path.endsWith('/') ? `${path}${name}` : `${path}\\${name}`;
}
