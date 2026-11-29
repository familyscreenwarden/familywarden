import type { Pool, PoolClient } from 'pg';
import { mediaFile, removeFile } from './files';
import { MEDIA_KEEP_DAYS, kidMediaFile, sweepMediaFiles } from './media';
import type { LevelId, TextingWho, WebMode } from './levels';
import { DEFAULT_KEEP_DAYS } from './location';
import { LIVE_FRESH_MS, shutdownCountingDown, shutdownPending, type BlockedTry, type BrowseResult, type InstalledApp, type LiveState } from './pc';
import { evaluateRules, localTime, type RuleResult } from './rules';

export type Db = Pool | PoolClient;

export interface AccountRow {
  id: string;
  email: string;
  timezone: string;
  plan: 'trial' | 'active' | 'locked';
  trial_ends_at: Date;
  stripe_customer_id: string | null;
  stripe_subscription_id: string | null;
  parent_pin_hash: string | null;
  pin_failed_count: number;
  pin_locked_until: Date | null;
  paused_all: boolean;
  parent_name: string | null;
  guardian_attested_at: Date | null;
  created_at: Date;
}

export interface KidRow {
  id: string;
  account_id: string;
  name: string;
  color: string;
  limit_school_minutes: number;
  limit_weekend_minutes: number;
  bed_school_start: string;
  bed_school_end: string;
  bed_other_start: string;
  bed_other_end: string;
  bedtime_enabled: boolean;
  only_allowed_sites: boolean;
  safe_search: boolean;
  youtube_restricted: boolean;
  block_private: boolean;
  locked: boolean;
  created_at: Date;
  launcher_layout: string;
  launcher_theme: string;
  launcher_look_locked: boolean;
  phone_block_settings: boolean;
  phone_block_reset: boolean;
  phone_block_safe_boot: boolean;
  phone_block_installs: boolean;
  phone_block_accounts: boolean;
  phone_block_usb: boolean;
  phone_emergency_number: string;
  phone_play_minutes: number;
  /** Levels and safe browsing (levels.ts). `web_mode` 'sites' is the same thing as `only_allowed_sites`. */
  level: LevelId | null;
  birthday: string | null;
  web_mode: WebMode;
  web_categories: string[];
  web_blocked: string[];
  texting_who: TextingWho;
  /** Windows PCs: the launcher replaces the desktop, and what is switched off in the kid's Windows account. */
  pc_launcher: boolean;
  pc_block_task_manager: boolean;
  pc_block_settings: boolean;
  pc_block_store: boolean;
  pc_block_command_line: boolean;
}

export interface DeviceRow {
  id: string;
  account_id: string;
  kid_id: string;
  name: string;
  platform: 'windows' | 'android';
  model: string | null;
  os_version: string | null;
  app_version: string | null;
  token_hash: string;
  last_seen_at: Date | null;
  front_app: string | null;
  created_at: Date;
  machine_id: string | null;
  unlock_secret: string | null;
  unlock_counter: number;
  paired_at: Date | null;
  info: DeviceInfo | null;
  /** Windows PCs (pc.ts): the kid's Windows account on the PC, "only watch", and what the PC last reported. */
  windows_user: string | null;
  watch_only: boolean | null;
  installed: InstalledApp[] | null;
  installed_at: Date | null;
  blocked: BlockedTry[] | null;
  live: LiveState | null;
  live_at: Date | null;
  browse: BrowseJob | null;
  fast_until: Date | null;
  shutdown_id: string | null;
  shutdown_at: Date | null;
  shutdown_acked_at: Date | null;
  shutdown_cancel_id: string | null;
}

/** A folder a parent asked a PC to list, and the PC's answer once it came. */
export interface BrowseJob {
  id: string;
  path: string;
  at: string;
  result: BrowseResult | null;
}

/** What a phone says about itself in its sync. */
export interface DeviceInfo {
  battery?: number | null;
  charging?: boolean | null;
  deviceOwner?: boolean | null;
  usageAccess?: boolean | null;
}

export interface AppRow {
  id: string;
  account_id: string;
  kid_id: string;
  kind: 'app' | 'site';
  platform: 'windows' | 'android' | 'any';
  identifier: string;
  name: string;
  allowed: boolean;
  free: boolean;
  limit_minutes: number | null;
  created_at: Date;
  category: string;
  /** PC apps: other program names of the same app, and the parent's own folder it is in (null: its kind's folder). */
  extra_identifiers: string[];
  folder_id: string | null;
}

export interface ContactRow {
  id: string;
  account_id: string;
  kid_id: string;
  name: string;
  phone: string;
  can_call: boolean;
  can_text: boolean;
  always: boolean;
}

export interface RequestRow {
  id: string;
  account_id: string;
  kid_id: string;
  device_id: string | null;
  kind: 'time' | 'app' | 'site' | 'contact';
  minutes: number | null;
  detail: string;
  identifier: string | null;
  /** "Ask to add a friend" only: what the kid wrote about the friend, and the number as typed. */
  note?: string | null;
  phone?: string | null;
  status: 'pending' | 'approved' | 'denied';
  created_at: Date;
  decided_at: Date | null;
  kid_name?: string;
  device_name?: string | null;
}

const DAY_MS = 24 * 60 * 60 * 1000;

export function trialDaysLeft(account: AccountRow, now: Date): number {
  return Math.max(0, Math.ceil((account.trial_ends_at.getTime() - now.getTime()) / DAY_MS));
}

/** With billing switched off nobody is ever shown as locked: a row that was locked earlier reads as a trial. */
export function shownPlan(a: Pick<AccountRow, 'plan'>, billingEnabled: boolean): AccountRow['plan'] {
  return !billingEnabled && a.plan === 'locked' ? 'trial' : a.plan;
}

// The shapes below are pinned by tests (exact key sets). What phones add (launcher look, phone rules, "always"
// contacts, battery) is served by its own routes in routes/phone.ts instead of new keys here.

export function accountJson(a: AccountRow, now: Date, billingEnabled = true): Record<string, unknown> {
  return {
    id: a.id,
    email: a.email,
    timezone: a.timezone,
    plan: shownPlan(a, billingEnabled),
    trialEndsAt: a.trial_ends_at.toISOString(),
    trialDaysLeft: trialDaysLeft(a, now),
    pausedAll: a.paused_all,
    hasPin: a.parent_pin_hash !== null,
    // The parent's display name in the family chat; null is shown as "Parent".
    parentName: a.parent_name,
    // When the parent confirmed the guardian attestation (null = not yet). Remote desktop is blocked until set.
    guardianAttestedAt: a.guardian_attested_at ? a.guardian_attested_at.toISOString() : null,
  };
}

export function kidJson(k: KidRow): Record<string, unknown> {
  return {
    id: k.id,
    name: k.name,
    color: k.color,
    limitSchoolMinutes: k.limit_school_minutes,
    limitWeekendMinutes: k.limit_weekend_minutes,
    bedSchoolStart: k.bed_school_start,
    bedSchoolEnd: k.bed_school_end,
    bedOtherStart: k.bed_other_start,
    bedOtherEnd: k.bed_other_end,
    bedtimeEnabled: k.bedtime_enabled,
    onlyAllowedSites: k.only_allowed_sites,
    safeSearch: k.safe_search,
    youtubeRestricted: k.youtube_restricted,
    blockPrivate: k.block_private,
    locked: k.locked,
    createdAt: k.created_at.toISOString(),
  };
}

export function appJson(a: AppRow, usedMinutes: number): Record<string, unknown> {
  return {
    id: a.id,
    kidId: a.kid_id,
    kind: a.kind,
    platform: a.platform,
    identifier: a.identifier,
    name: a.name,
    allowed: a.allowed,
    free: a.free,
    limitMinutes: a.limit_minutes,
    usedMinutes,
    createdAt: a.created_at.toISOString(),
  };
}

export function contactJson(c: ContactRow): Record<string, unknown> {
  return { id: c.id, kidId: c.kid_id, name: c.name, phone: c.phone, canCall: c.can_call, canText: c.can_text };
}

export function requestJson(r: RequestRow): Record<string, unknown> {
  return {
    id: r.id,
    kidId: r.kid_id,
    kidName: r.kid_name ?? '',
    deviceId: r.device_id,
    deviceName: r.device_name ?? null,
    kind: r.kind,
    minutes: r.minutes,
    detail: r.detail,
    identifier: r.identifier,
    // A friend request also says what the kid wrote and the number as typed.
    ...(r.kind === 'contact' ? { note: r.note ?? null, phone: r.phone ?? r.identifier } : {}),
    status: r.status,
    createdAt: r.created_at.toISOString(),
    decidedAt: r.decided_at ? r.decided_at.toISOString() : null,
  };
}

export const DEVICE_OFF_AFTER_MS = 3 * 60 * 1000;

export type DeviceStatus = 'in_use' | 'locked' | 'off';

export function deviceStatus(d: DeviceRow, kidLocked: boolean, nowMs: number): DeviceStatus {
  if (!d.last_seen_at || nowMs - d.last_seen_at.getTime() > DEVICE_OFF_AFTER_MS) return 'off';
  return kidLocked ? 'locked' : 'in_use';
}

export function deviceJson(d: DeviceRow, kidName: string, status: DeviceStatus): Record<string, unknown> {
  return {
    id: d.id,
    name: d.name,
    platform: d.platform,
    model: d.model,
    osVersion: d.os_version,
    appVersion: d.app_version,
    kidId: d.kid_id,
    kidName,
    status,
    lastSeenAt: d.last_seen_at ? d.last_seen_at.toISOString() : null,
    frontApp: d.front_app,
    createdAt: d.created_at.toISOString(),
    ...(d.platform === 'windows' ? pcJson(d, Date.now()) : {}),
  };
}

/** What the console shows about a kid's place on a Windows PC, beside the usual device facts. */
export function pcJson(d: DeviceRow, nowMs: number): Record<string, unknown> {
  const fresh = d.live && d.live_at && nowMs - d.live_at.getTime() < LIVE_FRESH_MS;
  return {
    // The PC it is on (one device per kid on a PC) and the kid's Windows account there.
    machineId: d.machine_id,
    windowsUser: d.windows_user,
    // true: only watching; false: the rules are on; null: whatever was picked when the PC was set up.
    watchOnly: d.watch_only,
    turningOff: shutdownPending(d, nowMs) || shutdownCountingDown(d, nowMs),
    canUnlock: Boolean(d.unlock_secret),
    live: fresh && d.live
      ? { state: d.live.state, foregroundName: d.live.foregroundName, launcher: d.live.launcher, observeOnly: d.live.observeOnly, at: d.live_at?.toISOString() ?? null }
      : null,
  };
}

export function todayJson(r: RuleResult): Record<string, unknown> {
  return {
    limitMinutes: r.limitMinutes,
    usedMinutes: r.usedMinutes,
    leftMinutes: r.leftMinutes,
    locked: r.locked,
    lockReason: r.lockReason,
  };
}

export interface KidState {
  kid: KidRow;
  apps: AppRow[];
  rules: RuleResult;
}

/**
 * Loads kids of ONE account with their apps, today's usage and grants, and evaluates the rules.
 * `kidId` narrows to one kid; an id from another account simply gives an empty list.
 */
export async function loadKidStates(
  db: Db,
  account: Pick<AccountRow, 'id' | 'timezone' | 'paused_all'>,
  now: Date,
  kidId?: string,
): Promise<KidState[]> {
  const kidsRes = kidId
    ? await db.query<KidRow>('SELECT * FROM kids WHERE account_id = $1 AND id = $2', [account.id, kidId])
    : await db.query<KidRow>('SELECT * FROM kids WHERE account_id = $1 ORDER BY created_at, id', [account.id]);
  const kids = kidsRes.rows;
  if (kids.length === 0) return [];
  const ids = kids.map((k) => k.id);
  const today = localTime(now, account.timezone).day;

  const [appsRes, usageRes, grantsRes] = await Promise.all([
    db.query<AppRow>(
      'SELECT * FROM apps WHERE account_id = $1 AND kid_id = ANY($2::uuid[]) ORDER BY lower(name), id',
      [account.id, ids],
    ),
    db.query<{ kid_id: string; app_id: string | null; minutes: number }>(
      `SELECT u.kid_id, u.app_id, SUM(u.minutes)::int AS minutes
         FROM usage u JOIN kids k ON k.id = u.kid_id
        WHERE k.account_id = $1 AND u.kid_id = ANY($2::uuid[]) AND u.day = $3
        GROUP BY u.kid_id, u.app_id`,
      [account.id, ids, today],
    ),
    db.query<{ kid_id: string; minutes: number }>(
      `SELECT g.kid_id, SUM(g.minutes)::int AS minutes
         FROM time_grants g JOIN kids k ON k.id = g.kid_id
        WHERE k.account_id = $1 AND g.kid_id = ANY($2::uuid[]) AND g.day = $3
        GROUP BY g.kid_id`,
      [account.id, ids, today],
    ),
  ]);

  return kids.map((kid) => {
    const apps = appsRes.rows.filter((a) => a.kid_id === kid.id);
    const rules = evaluateRules({
      now,
      timezone: account.timezone,
      pausedAll: account.paused_all,
      kid: {
        limitSchoolMinutes: kid.limit_school_minutes,
        limitWeekendMinutes: kid.limit_weekend_minutes,
        bedSchoolStart: kid.bed_school_start,
        bedSchoolEnd: kid.bed_school_end,
        bedOtherStart: kid.bed_other_start,
        bedOtherEnd: kid.bed_other_end,
        bedtimeEnabled: kid.bedtime_enabled,
        locked: kid.locked,
      },
      grantMinutes: grantsRes.rows.find((g) => g.kid_id === kid.id)?.minutes ?? 0,
      apps: apps.map((a) => ({ id: a.id, free: a.free, limitMinutes: a.limit_minutes })),
      usage: usageRes.rows.filter((u) => u.kid_id === kid.id).map((u) => ({ appId: u.app_id, minutes: u.minutes })),
    });
    return { kid, apps, rules };
  });
}

/** Moves trial accounts whose trial has ended to `locked`. Returns how many changed. */
export async function lockExpiredTrials(db: Db): Promise<number> {
  const res = await db.query("UPDATE accounts SET plan = 'locked' WHERE plan = 'trial' AND trial_ends_at <= now()");
  return res.rowCount ?? 0;
}

/**
 * Housekeeping: removes sign-in links, sessions and pairing codes that can no longer be used, texts, photos and
 * videos past their keep time, and files on disk that no row owns any more.
 */
export async function purgeExpired(db: Db, dataDir?: string): Promise<void> {
  await purgeLocations(db);
  await db.query("DELETE FROM login_tokens WHERE expires_at < now() - interval '1 day'");
  await db.query('DELETE FROM sessions WHERE expires_at < now()');
  await db.query("DELETE FROM pairing_codes WHERE expires_at < now() - interval '1 day'");
  await db.query("DELETE FROM time_codes WHERE expires_at < now() - interval '7 days'");
  await db.query("DELETE FROM unlock_codes WHERE expires_at < now() - interval '30 days'");
  await db.query("DELETE FROM usage_seconds WHERE day < current_date - 40");
  await db.query("DELETE FROM family_chat WHERE created_at < now() - interval '90 days'");
  // Copies of kids' texts are kept 90 days (TEXT_KEEP_DAYS in routes/compat.ts), photos with them.
  await db.query("DELETE FROM texts WHERE at < now() - interval '90 days'");
  const old = await db.query<{ id: string }>("DELETE FROM text_media WHERE created_at < now() - interval '90 days' RETURNING id");
  if (dataDir) for (const m of old.rows) removeFile(mediaFile(dataDir, m.id));
  // Copies of kids' photos and videos: the same 90 days, counted from the day the copy arrived. Links end on their own date.
  const media = await db.query<{ id: string; account_id: string; kid_id: string }>(
    'DELETE FROM kid_media WHERE created_at < now() - make_interval(days => $1) RETURNING id, account_id, kid_id',
    [MEDIA_KEEP_DAYS],
  );
  if (dataDir) for (const m of media.rows) removeFile(kidMediaFile(dataDir, m.account_id, m.kid_id, m.id));
  await db.query('UPDATE kid_media SET share_token_hash = NULL, share_nonce = NULL, share_expires_at = NULL WHERE share_expires_at < now()');
  if (dataDir) await sweepOrphanFiles(db, dataDir);
}

/** Files whose family, kid or row is gone (a kid removed, a family removed straight in the database, a broken upload). */
export async function sweepOrphanFiles(db: Db, dataDir: string, now: number = Date.now()): Promise<number> {
  return sweepMediaFiles(
    dataDir,
    {
      async kids(accountIds) {
        const rows = await db.query<{ account_id: string; id: string }>('SELECT account_id, id FROM kids WHERE account_id = ANY($1::uuid[])', [accountIds]);
        return new Set(rows.rows.map((k) => `${k.account_id}/${k.id}`));
      },
      async media(ids) {
        const rows = await db.query<{ id: string }>('SELECT id FROM kid_media WHERE id = ANY($1::uuid[])', [ids]);
        return new Set(rows.rows.map((m) => m.id));
      },
      async textMedia(ids) {
        const rows = await db.query<{ id: string }>('SELECT id FROM text_media WHERE id = ANY($1::uuid[])', [ids]);
        return new Set(rows.rows.map((m) => m.id));
      },
    },
    now,
  );
}

/** Check-ins are kept this long. */
export const CHECKIN_KEEP_DAYS = 90;
/** However often a phone reports, one kid never has more positions than this: the oldest go first. */
export const MAX_POINTS_PER_KID = 50_000;

/**
 * Where the kids' phones were: positions and arrive / leave older than the kid's keep time (1, 30 or 90 days; 30
 * when the parent never chose) are removed, check-ins after 90 days, and anything past the per-kid cap.
 */
export async function purgeLocations(db: Db): Promise<void> {
  for (const table of ['kid_locations', 'kid_place_events']) {
    await db.query(
      `DELETE FROM ${table} l USING kids k LEFT JOIN kid_location_settings s ON s.kid_id = k.id
        WHERE l.kid_id = k.id AND l.at < now() - make_interval(days => COALESCE(s.keep_days, $1))`,
      [DEFAULT_KEEP_DAYS],
    );
  }
  await db.query('DELETE FROM kid_checkins WHERE at < now() - make_interval(days => $1)', [CHECKIN_KEEP_DAYS]);
  await db.query(
    `DELETE FROM kid_locations l USING (
       SELECT kid_id, (SELECT at FROM kid_locations x WHERE x.kid_id = c.kid_id ORDER BY at DESC OFFSET $1 LIMIT 1) AS cut
         FROM (SELECT kid_id FROM kid_locations GROUP BY kid_id HAVING count(*) > $1) c) old
      WHERE l.kid_id = old.kid_id AND l.at <= old.cut`,
    [MAX_POINTS_PER_KID],
  );
}
