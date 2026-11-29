// Shapes follow SPEC.md "Parent API". Fields the spec does not spell out
// (kid, app, contact, device and request rows) are assumed to be the
// camelCase form of the data-model columns.

export type Plan = 'trial' | 'active' | 'locked';
export type Platform = 'windows' | 'android';
export type AppPlatform = Platform | 'any';
export type LockReason = 'paused' | 'parent' | 'bedtime' | 'time' | null;
export type DeviceStatus = 'in_use' | 'locked' | 'off';
export type RequestKind = 'time' | 'app' | 'site' | 'contact';
export type RequestStatus = 'pending' | 'approved' | 'denied';

export interface Account {
  id: string;
  email: string;
  timezone: string;
  plan: Plan;
  trialEndsAt: string | null;
  trialDaysLeft: number | null;
  pausedAll: boolean;
  hasPin: boolean;
  /** The parent's display name in the family chat; null is shown as "Parent". */
  parentName: string | null;
  /** When the parent confirmed the guardian attestation (null = not yet). Remote desktop needs this set. */
  guardianAttestedAt?: string | null;
}

/** What starting a remote-desktop session returns. The single-use host token never reaches the browser. */
export interface RemoteStart {
  sessionId: string;
  mode: 'view' | 'control';
  viewerUrl: string;
  deviceId: string;
  kidId: string;
}

export interface RemoteStatus {
  id: string;
  deviceId: string;
  kidId: string;
  startedBy: string;
  mode: 'view' | 'control';
  state: 'starting' | 'live' | 'ended';
  startedAt: string;
  endedAt: string | null;
  endedReason: string | null;
}

export interface DashKid {
  id: string;
  name: string;
  color: string;
  limitMinutes: number;
  usedMinutes: number;
  leftMinutes: number;
  locked: boolean;
  lockReason: LockReason;
  statusText: string;
  bedtimeTonight: string | null;
}

export interface Device {
  id: string;
  name: string;
  platform: Platform;
  model: string | null;
  osVersion: string | null;
  appVersion: string | null;
  kidId: string;
  kidName: string;
  status: DeviceStatus;
  lastSeenAt: string | null;
  frontApp?: string | null;
  // Windows PCs only: the PC this place is on, the kid's Windows account there, and what the PC last said.
  machineId?: string | null;
  windowsUser?: string | null;
  /** true: only watching; false: the rules are on; null: what was picked when the PC was set up. */
  watchOnly?: boolean | null;
  turningOff?: boolean;
  canUnlock?: boolean;
  live?: PcLive | null;
  installedAt?: string | null;
}

export interface PcLive { state: string | null; foregroundName: string | null; launcher: boolean | null; observeOnly: boolean | null; at: string | null }

export interface KidRequest {
  id: string;
  kidId: string;
  kidName: string;
  deviceId?: string | null;
  deviceName: string | null;
  kind: RequestKind;
  minutes: number | null;
  detail: string | null;
  identifier?: string | null;
  /** A friend request only: what the kid wrote about the friend, and the number as the kid typed it. */
  note?: string | null;
  phone?: string | null;
  status: RequestStatus;
  createdAt: string;
  decidedAt?: string | null;
}

export interface WeekDay {
  day: string;
  minutes: Record<string, number>;
}

export interface AppLimit {
  kidId: string;
  kidName: string;
  appName: string;
  usedMinutes: number;
  limitMinutes: number;
}

export interface Dashboard {
  kids: DashKid[];
  devices: Device[];
  requests: KidRequest[];
  week: WeekDay[];
  blocked: { day: string; count: number }[];
  appLimits: AppLimit[];
  familyPercent: number;
  pausedAll: boolean;
}

export interface Kid {
  id: string;
  name: string;
  color: string;
  limitSchoolMinutes: number;
  limitWeekendMinutes: number;
  bedSchoolStart: string;
  bedSchoolEnd: string;
  bedOtherStart: string;
  bedOtherEnd: string;
  bedtimeEnabled: boolean;
  onlyAllowedSites: boolean;
  safeSearch: boolean;
  youtubeRestricted: boolean;
  blockPrivate: boolean;
  locked: boolean;
}

export type KidPatch = Partial<Omit<Kid, 'id'>>;

export interface KidApp {
  id: string;
  kind: 'app' | 'site';
  platform: AppPlatform;
  identifier: string;
  name: string;
  allowed: boolean;
  free: boolean;
  limitMinutes: number | null;
  usedMinutes: number;
}

export interface NewApp {
  kind: 'app' | 'site';
  platform?: AppPlatform;
  identifier: string;
  name: string;
  allowed?: boolean;
  free?: boolean;
  limitMinutes?: number | null;
}

export type AppPatch = Partial<Pick<KidApp, 'name' | 'allowed' | 'free' | 'limitMinutes'>>;

export interface Contact {
  id: string;
  name: string;
  phone: string;
  canCall: boolean;
  canText: boolean;
}

export type ContactInput = Omit<Contact, 'id'>;

export interface KidToday {
  limitMinutes: number;
  usedMinutes: number;
  leftMinutes: number;
  locked: boolean;
  lockReason: LockReason;
}

export interface KidDetail {
  kid: Kid;
  apps: KidApp[];
  contacts: Contact[];
  today: KidToday;
}

export interface PairingCode {
  code: string;
  expiresAt: string;
}

export interface ReportDay {
  day: string;
  minutes: number;
  byApp: { name: string; minutes: number }[];
}

export interface Report {
  days: ReportDay[];
  blocked: { host: string; count: number; lastAt: string }[];
}

export interface Billing {
  plan: Plan;
  trialEndsAt: string | null;
  trialDaysLeft: number | null;
  prices: { month: number; year: number };
  stripeReady: boolean;
  /** Present and false when the server has the paywall switched off. */
  billingEnabled?: boolean;
}

// ---- Phones, chores, texts, APKs (SPEC.md "Android phones and the compatibility device API") ----

export interface ChoreApproval {
  id: string;
  choreId: string;
  choreName: string;
  kidId: string;
  kidName: string;
  deviceName: string | null;
  minutes: number;
  day: string;
  status: 'pending' | 'approved' | 'declined';
  createdAt: string;
  decidedAt: string | null;
}

export type ChoreRepeat = 'once' | 'daily' | 'weekly';

export interface Chore {
  id: string;
  kidId: string;
  name: string;
  minutes: number;
  repeat: ChoreRepeat;
  active: boolean;
  /** What the kid's launcher shows for it today. */
  today: 'todo' | 'waiting' | 'done' | 'hidden';
}

export type ChoreInput = Pick<Chore, 'name' | 'minutes' | 'repeat'>;

export interface PhoneRules {
  blockSettings: boolean;
  blockReset: boolean;
  blockSafeBoot: boolean;
  blockInstalls: boolean;
  blockAccounts: boolean;
  blockUsb: boolean;
  emergencyNumber: string;
  playMinutes: number;
}

export type LauncherTheme = 'galaxy' | 'ocean' | 'jungle' | 'sunset';

export interface LauncherLook {
  layout: string;
  theme: LauncherTheme;
  lookLocked: boolean;
}

export interface PhoneContact extends Contact {
  /** Reachable even when the phone is locked (time is up, bedtime, a parent's lock). */
  always: boolean;
}

export interface KidPhoneDevice {
  id: string;
  name: string;
  model: string | null;
  osVersion: string | null;
  appVersion: string | null;
  lastSeenAt: string | null;
  battery: number | null;
  charging: boolean | null;
  deviceOwner: boolean | null;
  usageAccess: boolean | null;
  canUnlock: boolean;
}

export interface TimeCode { code: string; minutes: number; expiresAt: string }

export interface KidPhone {
  rules: PhoneRules;
  launcher: LauncherLook;
  contacts: PhoneContact[];
  phones: KidPhoneDevice[];
  timeCodes: TimeCode[];
}

export interface AppRelease { version: string; size: number; sha256: string; notes: string; createdAt: string }
export interface AndroidApp { latest: AppRelease | null; package: string; admin: string }

export interface WifiInput { ssid: string; password?: string; security: 'WPA' | 'WEP' | 'NONE' }

export interface SetupQr {
  code: string;
  expiresAt: string;
  minutes: number;
  version: string;
  /** The QR code for Android's setup screen, as an SVG picture. */
  svg: string;
  /** A link any phone camera opens (quick install, no lock-down), and its QR code. */
  link: string;
  linkSvg: string;
}

export interface UnlockCode { code: string; counter: number; expiresAt: string }

export interface ApkPush { id: string; deviceId: string; deviceName: string; kidName: string; status: 'waiting' | 'installing' | 'done' | 'failed'; message: string | null; at: string }
export interface Apk { id: string; name: string; fileName: string | null; package: string | null; size: number; sha256: string; createdAt: string; pushes: ApkPush[] }

export interface PhoneText {
  id: string;
  dir: 'in' | 'out';
  from: string | null;
  fromName: string | null;
  body: string;
  at: string;
  status: string;
  media: { id: string | null; type: string; url: string | null }[];
}

export interface TextThread { thread: string; names: string[]; at: string; count: number; last: { dir: 'in' | 'out'; fromName: string | null; body: string } }

export interface KidTexts {
  keepDays: number;
  held: PhoneText[];
  threads: TextThread[];
  blocked: { num: string; phone: string; at: string }[];
}

export interface ChatMessage {
  id: string;
  /** The kid who wrote it; null when a parent did. */
  kidId: string | null;
  from: string;
  color: string | null;
  text: string;
  at: string;
}

/** One row of the chat conversation list: the family thread (kidId null) or a kid's private thread. */
export interface ChatThread {
  kidId: string | null;
  name: string;
  color: string | null;
  lastAt: string | null;
  lastText: string | null;
}

/** A photo, video or movie from a kid's phone (its Camera and Movie Maker). */
export type MediaKind = 'photo' | 'video' | 'movie';
export interface KidMediaItem {
  id: string;
  kind: MediaKind;
  title: string;
  at: string;
  durationSec: number;
  size: number;
  type: string;
  /** Where the console reads the file from (the signed-in family only). */
  url: string;
  deviceName: string | null;
  deletedOnPhone: boolean;
  /** The kid made a link for it that still works. */
  linkShared: boolean;
  linkExpiresAt: string | null;
}
export interface KidMedia {
  keepDays: number;
  linkDays: number;
  usedBytes: number;
  quotaBytes: number;
  items: KidMediaItem[];
}

// ---- Levels and safe browsing (one set of website rules for every device of a kid) ----

export type WebMode = 'sites' | 'filtered' | 'open';
export type TextingWho = 'family' | 'friends' | 'anyone';
export type LevelId = 'little' | 'big' | 'teen';

export interface LevelSettings {
  schoolMinutes: number;
  offMinutes: number;
  /** 'HH:MM', or '' when bedtime is off. */
  schoolBedtime: string;
  otherBedtime: string;
  webMode: WebMode;
  categories: string[];
  safeSearch: boolean;
  youTube: boolean;
  texting: TextingWho;
}

export interface Level { id: LevelId; name: string; ages: string; fromAge: number; settings: LevelSettings }
export interface WebCategory { id: string; name: string; sites: number }

export interface KidSafety {
  kid: { id: string; name: string };
  level: LevelId | null;
  birthday: string | null;
  /** The level for the kid's age, when it is not the one in use. */
  suggested: LevelId | null;
  next: { level: Level; on: string } | null;
  levels: Level[];
  changes: { key: string; label: string; level: string; now: string }[];
  settings: LevelSettings;
  blockPrivate: boolean;
  web: { mode: WebMode; categories: string[]; blocked: string[]; allowed: string[] };
  categories: WebCategory[];
  devices: { id: string; name: string; platform: Platform; lastSeenAt: string | null; appVersion: string | null }[];
  blockedToday: { host: string; at: string; devices: string[]; category: string | null }[];
}

export interface WebPatch { mode?: WebMode; categories?: string[]; safeSearch?: boolean; youTube?: boolean; blockPrivate?: boolean }

// ---- The live map of the kids' phones ----

export type CheckInKind = 'ok' | 'pickup' | 'help';
export type KeepDays = 1 | 30 | 90;

export interface MapPlace { id: string; name: string; lat: number; lng: number; radius: number }
export interface MapKid {
  id: string;
  name: string;
  color: string;
  sharing: boolean;
  alerts: boolean;
  keepDays: KeepDays;
  /** A parent has the map open: the phone reports every few seconds. */
  live: boolean;
  phone: string | null;
  last: { lat: number; lng: number; accuracy: number | null; at: string; battery: number | null; charging: boolean | null; place: { id: string; name: string } | null } | null;
  /** Today's positions, oldest first: [lat, lng, time]. */
  trail: [number, number, string][];
  events: { placeName: string; kind: 'arrive' | 'leave'; at: string }[];
  ringing: boolean;
}
export interface MapCheckIn { id: string; kidId: string; kind: CheckInKind; lat: number | null; lng: number | null; at: string; answer: string | null; answeredAt: string | null }
export interface MapTiles { enabled: boolean; attribution: string; attributionUrl: string; maxZoom: number }
export interface FamilyMap { kids: MapKid[]; places: MapPlace[]; checkins: MapCheckIn[]; tiles: MapTiles; keepDaysOptions: KeepDays[] }
export interface KidTrail { day: string; trail: [number, number, string][]; events: { placeName: string; kind: 'arrive' | 'leave'; at: string }[] }
export interface LocationSettings { sharing?: boolean; alerts?: boolean; keepDays?: KeepDays }

// ---- Windows PCs ----

export interface WindowsApp { latest: AppRelease | null; download: string; fileName: string }
export interface PcSetupCode { code: string; expiresAt: string; minutes: number; name: string; /** The installer, named so the setup wizard fills in this server and the code. */ link: string }

export type PcCategory = 'game' | 'launcher' | 'school' | 'video' | 'browser' | 'other' | 'system';
export interface PcRules { launcher: boolean; taskManager: boolean; settings: boolean; store: boolean; commandLine: boolean }
export interface PcFolder { id: string; name: string; category: PcCategory | null; hidden: boolean; own: boolean }
export interface PcApp extends KidApp { category: PcCategory; folderId: string | null; exes: string[] }
export interface PcFound { name: string; exe: string | null; publisher: string | null; identifier: string; category: PcCategory; action: 'allow' | 'block'; reason: string }
export interface PcBlocked { exe: string; name: string; path: string | null; at: string | null; deviceName: string; category: PcCategory }
export type PcInstallStatus = 'waiting' | 'installing' | 'done' | 'failed';
export interface PcCatalogItem {
  id: string; name: string; by: string; about: string; category: PcCategory; wingetId: string;
  on: { deviceId: string; status: PcInstallStatus | null; message: string | null }[];
}
export interface KidPc {
  rules: PcRules;
  look: LauncherLook;
  pcs: Device[];
  folders: PcFolder[];
  apps: PcApp[];
  found: PcFound[];
  blocked: PcBlocked[];
  catalog: PcCatalogItem[];
}
export interface BrowseEntry { name: string; kind: 'drive' | 'dir' | 'exe'; label: string | null }
export type BrowseAnswer = { waiting: true; since: string } | { waiting: false; path: string; entries: BrowseEntry[]; error: string | null };
