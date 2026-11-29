/**
 * Windows PCs: the pure parts (no database), so they can be tested on their own.
 *
 * A PC is one or more `devices` rows that share a `machine_id`: one row per kid, each tied to that kid's own
 * Windows account (`windows_user`) and with its own token. Apps are `apps` rows whose `identifier` is a program
 * name ("minecraft.exe"), or a slug of the app's name when no program is known yet ("bloons-td-6").
 */
import { appSlug } from './compat/logic';

// ---------------------------------------------------------------- kinds of app, and the folders they sit in

export const PC_CATEGORIES = ['game', 'launcher', 'school', 'video', 'browser', 'other', 'system'] as const;
export type PcCategory = (typeof PC_CATEGORIES)[number];

export interface BuiltinFolder {
  /** `cat:<kind>`: a built-in folder is simply every app of that kind that is not in a parent's own folder. */
  id: string;
  category: PcCategory;
  name: string;
  /** Kept off the kid's launcher and switched off when an app is moved here. */
  hidden: boolean;
}

export const BUILTIN_FOLDERS: BuiltinFolder[] = [
  { id: 'cat:game', category: 'game', name: 'Games', hidden: false },
  { id: 'cat:launcher', category: 'launcher', name: 'Game launchers', hidden: false },
  { id: 'cat:school', category: 'school', name: 'School', hidden: false },
  { id: 'cat:video', category: 'video', name: 'Videos', hidden: false },
  { id: 'cat:browser', category: 'browser', name: 'Browsers', hidden: false },
  { id: 'cat:other', category: 'other', name: 'Other', hidden: false },
  { id: 'cat:system', category: 'system', name: 'Windows tools', hidden: true },
];

/** `cat:game` → `game`; anything else → null. */
export function builtinCategory(folder: unknown): PcCategory | null {
  if (typeof folder !== 'string' || !folder.startsWith('cat:')) return null;
  const c = folder.slice(4);
  return (PC_CATEGORIES as readonly string[]).includes(c) ? (c as PcCategory) : null;
}

/** Windows' own tools (the Start menu's "Windows Tools"): sorted into the hidden folder and suggested as blocked. */
const WINDOWS_TOOLS =
  /event viewer|disk cleanup|computer management|administrative tools|windows tools|character map|file explorer|live ?captions|gameinput|disk management|performance monitor|resource monitor|system information|system configuration|task scheduler|registry editor|windows memory diagnostic|odbc data sources|component services|defragment|iscsi|print management|recovery drive|quick assist|remote desktop connection|local security policy|windows fax and scan|steps recorder|dfrgui|cleanmgr|eventvwr|compmgmt|perfmon|resmon|msinfo32/i;

const KIND: Record<Exclude<PcCategory, 'other' | 'video'>, RegExp> = {
  system:
    /\bcmd\b|command prompt|powershell|\bterminal\b|regedit|registry|taskmgr|task manager|control panel|device manager|msconfig|\bmmc\b|gpedit|windows security|remote desktop|\bssh\b|putty|virtualbox|vmware|hyper-v|\bwsl\b|\bbash\b/i,
  launcher:
    /steam(?!.*(game|vr))|epic ?games ?launcher|epicgameslauncher|minecraft ?launcher|battle\.net|\borigin\b|ubisoft connect|ea app|gog galaxy|riot client/i,
  game: /minecraft|bloons|farming simulator|fortnite|roblox|terraria|stardew|among us|rocket league|valorant|league of legends|genshin|apex|overwatch|call of duty|\bgta\b|\bsims\b|fall guys|lego|game|cities: skylines|factorio|rimworld/i,
  browser: /chrome|chromium|\bedge\b|firefox|\bopera\b|brave|vivaldi/i,
  school: /zoom|teams|google classroom|canvas|schoology|khan|duolingo|office|\bword\b|excel|powerpoint|onenote|libreoffice|adobe reader|acrobat|notepad\+\+|kindle|scratch|typing|gcompris/i,
};
const VIDEO = /netflix|disney|hulu|youtube|\bvlc\b|prime video|plex|twitch/i;

/** A first guess at what a program is, so a parent can sort the list quickly. A person always decides. */
export function pcCategory(name: string, exe?: string | null): PcCategory {
  const s = `${name} ${exe ?? ''}`;
  if (KIND.system.test(s) || WINDOWS_TOOLS.test(s)) return 'system';
  if (KIND.launcher.test(s)) return 'launcher';
  if (KIND.game.test(s)) return 'game';
  if (KIND.browser.test(s)) return 'browser';
  if (KIND.school.test(s)) return 'school';
  if (VIDEO.test(s)) return 'video';
  return 'other';
}

export interface Suggestion {
  action: 'allow' | 'block';
  reason: string;
}

/** What the console suggests for each kind. Nothing is ever allowed without a parent's tap. */
export function suggestion(category: PcCategory): Suggestion {
  switch (category) {
    case 'game':
      return { action: 'allow', reason: 'A game: allow it, and give it a daily limit if it should not use up the whole day.' };
    case 'browser':
      return { action: 'allow', reason: 'A browser: allow it. The website rules decide which sites open.' };
    case 'school':
      return { action: 'allow', reason: 'Looks like a school or homework tool.' };
    case 'video':
      return { action: 'allow', reason: 'A video app: allow it if the kid may watch on this PC.' };
    case 'launcher':
      return { action: 'block', reason: 'A game launcher: allow it if the games you allow start through it, then allow each game too.' };
    case 'system':
      return { action: 'block', reason: 'An admin or system tool: keep it blocked.' };
    default:
      return { action: 'block', reason: 'Not recognised: stays blocked unless you allow it.' };
  }
}

// ---------------------------------------------------------------- program names

/** "C:\Games\Foo\Foo App.EXE" or "Foo App.exe" → "foo app.exe". Nothing else of the path is ever kept. */
export function exeName(pathOrName: string): string {
  const p = pathOrName.replace(/\//g, '\\');
  const i = p.lastIndexOf('\\');
  // eslint-disable-next-line no-control-regex
  return (i >= 0 ? p.slice(i + 1) : p).replace(/[\u0000-\u001f\u007f]/g, '').trim().toLowerCase().slice(0, 120);
}

const NOT_APP_EXE = /^(unins[0-9]*|uninst.*|.*uninstall.*|setup|install|installer|update|updater|.*[-_ ]setup|.*helper|.*crashhandler.*|.*crashreporter.*)\.exe$/i;

/**
 * Program names that are never the app itself: uninstallers, setups, updaters and helpers. Windows' list of
 * installed programs often names these (the icon of a launcher can be its uninstaller), so they are not used.
 */
export function isNotAppExe(exe: string): boolean {
  return NOT_APP_EXE.test(exeName(exe));
}

/**
 * What identifies a PC app in the kid's list: its program name when one is known, otherwise a slug of its name
 * (the Windows app also matches a running program against the app's name).
 */
export function pcIdentifier(name: string, exe?: string | null): string {
  const e = exe ? exeName(exe) : '';
  if (e && !isNotAppExe(e)) return e;
  return appSlug(name) || 'app';
}

/** "eosbootstrapper.exe" → "eosbootstrapper": a name for a program nobody named. */
export function nameFromExe(exe: string): string {
  return exeName(exe).replace(/\.exe$/, '') || 'App';
}

const WINDOWS_USER = /^[^\u0000-\u001f"/\\[\]:;|=,+*?<>]{1,104}$/;

/** A Windows account name: the characters Windows itself takes, at most 104 (a name with a domain part included). */
export function isWindowsUser(value: unknown): value is string {
  return typeof value === 'string' && value.trim().length > 0 && WINDOWS_USER.test(value.trim());
}

// ---------------------------------------------------------------- what a PC found, and what it closed

export interface InstalledApp {
  name: string;
  exe: string | null;
  publisher: string | null;
}

function text(value: unknown, max: number): string {
  if (typeof value !== 'string') return '';
  // eslint-disable-next-line no-control-regex
  return value.replace(/[\u0000-\u001f\u007f]/g, ' ').trim().slice(0, max);
}

function record(value: unknown): Record<string, unknown> | null {
  return typeof value === 'object' && value !== null && !Array.isArray(value) ? (value as Record<string, unknown>) : null;
}

/** The list of installed programs a PC sends (`installed: [{name, exe?, publisher?}]`), cleaned. One entry per name. */
export function readInstalled(raw: unknown[]): InstalledApp[] {
  const out = new Map<string, InstalledApp>();
  for (const item of raw) {
    const r = record(item);
    const name = text(r?.name, 120);
    if (!name) continue;
    const exe = text(r?.exe, 200);
    const key = name.toLowerCase();
    if (!out.has(key)) out.set(key, { name, exe: exe ? exeName(exe) : null, publisher: text(r?.publisher, 120) || null });
  }
  return [...out.values()];
}

export interface BlockedTry {
  exe: string;
  name: string;
  path: string | null;
  at: string | null;
}

/** Programs the PC closed lately (`blocked: [{exe, path?, name?, at?}]`, newest first), cleaned. One entry per program. */
export function readBlocked(raw: unknown[], now: Date): BlockedTry[] {
  const out = new Map<string, BlockedTry>();
  for (const item of raw) {
    const r = record(item);
    const exe = exeName(text(r?.exe, 200));
    if (!exe || out.has(exe)) continue;
    const when = typeof r?.at === 'string' ? new Date(r.at) : null;
    const good = when && !Number.isNaN(when.getTime()) && when.getTime() <= now.getTime() + 60_000;
    out.set(exe, { exe, name: text(r?.name, 120) || nameFromExe(exe), path: text(r?.path, 400) || null, at: good ? when.toISOString() : null });
  }
  return [...out.values()];
}

export interface FoundApp {
  name: string;
  exe: string | null;
  publisher: string | null;
  identifier: string;
  category: PcCategory;
  action: 'allow' | 'block';
  reason: string;
}

/**
 * What the scans found that is not in the kid's list yet, each with a suggestion, sorted by kind and name.
 * `known` holds the identifiers (and other program names) already in the list.
 */
export function foundApps(installed: InstalledApp[], known: Set<string>): FoundApp[] {
  const out = new Map<string, FoundApp>();
  for (const i of installed) {
    const identifier = pcIdentifier(i.name, i.exe);
    if (known.has(identifier) || known.has(appSlug(i.name)) || out.has(identifier)) continue;
    const category = pcCategory(i.name, i.exe);
    out.set(identifier, { name: i.name, exe: i.exe && !isNotAppExe(i.exe) ? i.exe : null, publisher: i.publisher, identifier, category, ...suggestion(category) });
  }
  return [...out.values()].sort((a, b) => a.category.localeCompare(b.category) || a.name.localeCompare(b.name));
}

// ---------------------------------------------------------------- what is happening on the PC right now

export interface LiveState {
  state: string | null;
  foreground: string | null;
  foregroundName: string | null;
  running: string[];
  launcher: boolean | null;
  observeOnly: boolean | null;
  idleSeconds: number | null;
}

/** The `live` part of a PC's sync, cleaned (null when there is none). */
export function readLive(raw: unknown): LiveState | null {
  const r = record(raw);
  if (!r) return null;
  const bool = (v: unknown): boolean | null => (typeof v === 'boolean' ? v : null);
  const idle = r.idleSeconds;
  return {
    state: text(r.state, 20) || null,
    foreground: text(r.foreground, 80) || null,
    foregroundName: text(r.foregroundName, 120) || null,
    running: (Array.isArray(r.running) ? r.running : []).slice(0, 40).map((x) => text(x, 80)).filter(Boolean),
    launcher: bool(r.launcher),
    observeOnly: bool(r.observeOnly),
    idleSeconds: typeof idle === 'number' && Number.isFinite(idle) && idle >= 0 ? Math.floor(idle) : null,
  };
}

/** A live report is only worth showing for a few minutes. */
export const LIVE_FRESH_MS = 3 * 60 * 1000;

// ---------------------------------------------------------------- "Turn off"

export interface ShutdownState {
  shutdown_id: string | null;
  shutdown_at: Date | null;
  shutdown_acked_at: Date | null;
  shutdown_cancel_id: string | null;
}

/** A turn-off counts for 10 minutes: a PC that was off does not shut down when it is started later. */
export const SHUTDOWN_MINUTES = 10;
/** The PC warns for 60 seconds; a little more for "Don't turn off" to reach it. */
export const SHUTDOWN_WARN_MS = 75_000;

/** Asked for, and the PC has not picked it up yet. */
export function shutdownPending(d: ShutdownState, nowMs: number): boolean {
  return Boolean(d.shutdown_id && d.shutdown_at && !d.shutdown_acked_at && nowMs - d.shutdown_at.getTime() < SHUTDOWN_MINUTES * 60_000);
}

/** The PC is showing its 60-second warning. */
export function shutdownCountingDown(d: ShutdownState, nowMs: number): boolean {
  return Boolean(
    d.shutdown_id && d.shutdown_acked_at && d.shutdown_cancel_id !== d.shutdown_id && nowMs - d.shutdown_acked_at.getTime() < SHUTDOWN_WARN_MS,
  );
}

// ---------------------------------------------------------------- looking through the PC's folders

export const BROWSE_WAIT_MS = 90_000;

/** A folder a parent may ask a PC to list: "" (its drives) or a plain Windows path, never one that climbs with "..". */
export function isBrowsePath(value: unknown): value is string {
  if (typeof value !== 'string' || value.length > 400) return false;
  if (value === '') return true;
  // eslint-disable-next-line no-control-regex
  if (/[\u0000-\u001f<>"|?*]/.test(value)) return false;
  return !value.split(/[\\/]/).includes('..') && /^[A-Za-z]:([\\/]|$)/.test(value);
}

export interface BrowseEntry {
  name: string;
  kind: 'drive' | 'dir' | 'exe';
  label: string | null;
}

export interface BrowseResult {
  id: string;
  path: string;
  entries: BrowseEntry[];
  error: string | null;
}

/** The PC's answer to a folder question (`browseResult`), cleaned. Null when it is not one. */
export function readBrowseResult(raw: unknown): BrowseResult | null {
  const r = record(raw);
  if (!r || typeof r.id !== 'string' || !/^[0-9a-f-]{36}$/i.test(r.id)) return null;
  const entries: BrowseEntry[] = [];
  for (const item of (Array.isArray(r.entries) ? r.entries : []).slice(0, 600)) {
    const e = record(item);
    const name = text(e?.name, 260);
    const kind = e?.kind;
    if (!name || (kind !== 'drive' && kind !== 'dir' && kind !== 'exe')) continue;
    entries.push({ name, kind, label: text(e?.label, 200) || null });
  }
  return { id: r.id.toLowerCase(), path: text(r.path, 400), entries, error: text(r.error, 300) || null };
}

// ---------------------------------------------------------------- programs a parent can have installed

export interface CatalogItem {
  id: string;
  name: string;
  by: string;
  /** The id Windows' own package manager (winget) installs. Only ids from this list ever reach a PC. */
  wingetId: string;
  category: PcCategory;
  /** The programs it runs as: the first is the app's identifier, the rest come with it. */
  exes: string[];
  about: string;
}

export const INSTALL_CATALOG: CatalogItem[] = [
  { id: 'minecraft-launcher', name: 'Minecraft Launcher', by: 'Mojang', wingetId: 'Mojang.MinecraftLauncher', category: 'launcher', exes: ['minecraftlauncher.exe'], about: 'The official launcher for Minecraft Java and Bedrock.' },
  { id: 'scratch-3', name: 'Scratch 3', by: 'MIT Media Lab', wingetId: 'MITMediaLab.Scratch.3', category: 'school', exes: ['scratch 3.exe'], about: 'Make games and stories with code blocks. Works offline.' },
  { id: 'steam', name: 'Steam', by: 'Valve', wingetId: 'Valve.Steam', category: 'launcher', exes: ['steam.exe'], about: 'A game launcher. Allow each game too.' },
  { id: 'epic-games-launcher', name: 'Epic Games Launcher', by: 'Epic Games', wingetId: 'EpicGames.EpicGamesLauncher', category: 'launcher', exes: ['epicgameslauncher.exe'], about: 'A game launcher. Allow each game too.' },
  { id: 'zoom', name: 'Zoom', by: 'Zoom', wingetId: 'Zoom.Zoom', category: 'school', exes: ['zoom.exe'], about: 'Video classes and calls.' },
  { id: 'tux-paint', name: 'Tux Paint', by: 'New Breed Software', wingetId: 'NewBreedSoftware.TuxPaint', category: 'other', exes: ['tuxpaint.exe'], about: 'Drawing for younger kids.' },
  { id: 'gcompris', name: 'GCompris', by: 'KDE', wingetId: 'KDE.GCompris', category: 'school', exes: ['gcompris-qt.exe'], about: 'Learning activities for younger kids.' },
  { id: 'libreoffice', name: 'LibreOffice', by: 'The Document Foundation', wingetId: 'TheDocumentFoundation.LibreOffice', category: 'school', exes: ['soffice.exe', 'soffice.bin', 'swriter.exe', 'scalc.exe', 'simpress.exe'], about: 'A free office suite for homework: documents, sheets and slides.' },
];

export function catalogItem(id: unknown): CatalogItem | undefined {
  return typeof id === 'string' ? INSTALL_CATALOG.find((x) => x.id === id) : undefined;
}

/** How long an install may wait for the PC before the console stops showing it as on its way. */
export const INSTALL_WAIT_HOURS = 2;

// ---------------------------------------------------------------- bedtime, in the setup wizard's words

export interface WizardBedtime {
  schoolOn: boolean;
  schoolTime: string;
  otherOn: boolean;
  otherTime: string;
}

/**
 * The wizard has a switch for school nights and one for other nights; a kid here has one bedtime switch and two
 * start times. Reading: both switches show the kid's one switch.
 */
export function wizardBedtime(kid: { bedtime_enabled: boolean; bed_school_start: string; bed_other_start: string }): WizardBedtime {
  return { schoolOn: kid.bedtime_enabled, schoolTime: kid.bed_school_start, otherOn: kid.bedtime_enabled, otherTime: kid.bed_other_start };
}

const HHMM = /^([01]\d|2[0-3]):[0-5]\d$/;

/**
 * Writing: bedtime is on when either switch is on. A night whose switch is off keeps the start time the kid had.
 * Null when the input is not a bedtime (nothing is changed then).
 */
export function fromWizardBedtime(raw: unknown): { enabled: boolean; schoolStart: string | null; otherStart: string | null } | null {
  const r = record(raw);
  if (!r || typeof r.schoolOn !== 'boolean' || typeof r.otherOn !== 'boolean') return null;
  if (typeof r.schoolTime !== 'string' || typeof r.otherTime !== 'string' || !HHMM.test(r.schoolTime) || !HHMM.test(r.otherTime)) return null;
  return { enabled: r.schoolOn || r.otherOn, schoolStart: r.schoolOn ? r.schoolTime : null, otherStart: r.otherOn ? r.otherTime : null };
}
