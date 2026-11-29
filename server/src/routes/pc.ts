/**
 * Windows PCs: the parents' side, and the parts of a PC's sync that only PCs have.
 *
 *  Parents (cookie session; every query is scoped to the signed-in family, another family's ids answer 404):
 *   GET  /api/windows-app                        the newest published installer, for the Download button
 *   POST /api/devices/pc-setup-code {name?}      a setup code for a whole PC (30 minutes); the wizard picks the kids
 *   POST /api/devices/:id/watch {watchOnly}      only watch (nothing is closed), or start the rules
 *   POST /api/devices/:id/shutdown {cancel?}     turn the PC off (it warns for 60 seconds), or take that back
 *   GET  /api/kids/:id/pc                        one kid's PCs, lock-down switches, apps in folders, what the PCs
 *                                                found and closed, and the install list
 *   PUT  /api/kids/:id/pc-rules                  the lock-down switches and desktop mode
 *   POST /api/kids/:id/pc-apps {name, exe?, …}   add a PC app (from "found", "recently blocked" or a folder listing)
 *   POST /api/kids/:id/pc-apps/move {appIds, to} move apps to a folder
 *   POST /api/kids/:id/pc-apps/folder-allow      allow or block everything in a folder
 *   POST /api/kids/:id/app-folders {name}, PATCH|DELETE /api/app-folders/:id
 *   POST /api/devices/:id/install {catalogId}    have the PC install a program from the short list
 *   POST /api/devices/:id/browse {path}, GET /api/devices/:id/browse/:reqId   look through the PC's folders
 *
 *  The PC (sync, routes/compat.ts): the answer carries `browse` (a folder to list), `installs` (to do) and
 *  `fastSync` (check in every 2 seconds meanwhile); the PC sends `browseResult` and `installResults` back.
 */
import crypto from 'node:crypto';
import { Router, type Response } from 'express';
import { account, type Ctx } from '../context';
import { randomPairingCode } from '../crypto';
import { Body, HttpError, isUuid, notFound } from '../http';
import {
  BROWSE_WAIT_MS,
  BUILTIN_FOLDERS,
  INSTALL_CATALOG,
  INSTALL_WAIT_HOURS,
  PC_CATEGORIES,
  builtinCategory,
  catalogItem,
  foundApps,
  isBrowsePath,
  pcCategory,
  pcIdentifier,
  readBrowseResult,
  shutdownCountingDown,
  type BlockedTry,
  type PcCategory,
} from '../pc';
import { latestWindowsRelease, WINDOWS_INSTALLER_NAME } from '../releases';
import { appJson, deviceJson, deviceStatus, loadKidStates, type AppRow, type Db, type DeviceRow, type KidRow } from '../state';

export const PC_SETUP_MINUTES = 30;
const MAX_FOLDERS = 30;
const MAX_WAITING_INSTALLS = 20;
const MAX_APPS_PER_KID = 3000;

function idParam(value: unknown, what: string): string {
  if (!isUuid(value)) throw notFound(what);
  return value.toLowerCase();
}

/** What is switched off in the kid's Windows account, in the words the Windows app reads (`lockdown`). */
export function lockdownJson(k: KidRow): { taskManager: boolean; settings: boolean; store: boolean; commandLine: boolean } {
  return { taskManager: k.pc_block_task_manager, settings: k.pc_block_settings, store: k.pc_block_store, commandLine: k.pc_block_command_line };
}

function pcAppJson(a: AppRow, usedMinutes: number): Record<string, unknown> {
  return { ...appJson(a, usedMinutes), category: a.category, folderId: a.folder_id, exes: [a.identifier, ...a.extra_identifiers] };
}

// ---------------------------------------------------------------- the PC's side (called from sync)

export interface PcSyncExtras {
  browse: { id: string; path: string } | null;
  installs: Array<{ id: string; name: string; wingetId: string }>;
  fastSync: boolean;
}

/** What a PC's sync answer adds: a folder to list, programs to install, and whether to check in every 2 seconds. */
export async function pcSyncExtras(db: Db, device: DeviceRow, nowMs: number = Date.now()): Promise<PcSyncExtras> {
  const b = device.browse;
  const browse = b && !b.result && nowMs - new Date(b.at).getTime() < BROWSE_WAIT_MS ? { id: b.id, path: b.path } : null;
  const waiting = await db.query<{ id: string; catalog_id: string }>(
    `SELECT id, catalog_id FROM pc_installs
      WHERE device_id = $1 AND account_id = $2 AND status IN ('waiting','installing')
        AND created_at > now() - make_interval(hours => $3)
      ORDER BY created_at`,
    [device.id, device.account_id, INSTALL_WAIT_HOURS],
  );
  const installs = [];
  for (const row of waiting.rows) {
    // Only programs from the list in pc.ts are ever handed to a PC, whatever the row says.
    const item = catalogItem(row.catalog_id);
    if (item) installs.push({ id: row.id, name: item.name, wingetId: item.wingetId });
  }
  const fast = Boolean(browse) || installs.length > 0 || Boolean(device.fast_until && device.fast_until.getTime() > nowMs);
  return { browse, installs, fastSync: fast };
}

/** What a PC sent back: the folder a parent asked to see, and how the installs went. A finished install is allowed for the kid. */
export async function notePcSync(db: Db, device: DeviceRow, input: { browseResult: unknown; installResults: unknown[] }): Promise<void> {
  const answer = readBrowseResult(input.browseResult);
  if (answer && device.browse && device.browse.id === answer.id && !device.browse.result) {
    await db.query('UPDATE devices SET browse = $3::jsonb WHERE id = $1 AND account_id = $2', [
      device.id,
      device.account_id,
      JSON.stringify({ ...device.browse, result: answer }),
    ]);
  }
  for (const raw of input.installResults) {
    const r = typeof raw === 'object' && raw !== null ? (raw as Record<string, unknown>) : null;
    const status = r?.status;
    if (!r || !isUuid(r.id) || (status !== 'installing' && status !== 'done' && status !== 'failed')) continue;
    const message = typeof r.message === 'string' ? r.message.replace(/\s+/g, ' ').trim().slice(0, 400) || null : null;
    // Only this device's own installs: an id from another PC or family changes nothing.
    const updated = await db.query<{ catalog_id: string }>(
      `UPDATE pc_installs SET status = $4, message = $5, updated_at = now()
        WHERE id = $1 AND device_id = $2 AND account_id = $3 AND status <> 'done' RETURNING catalog_id`,
      [r.id, device.id, device.account_id, status, message],
    );
    const item = catalogItem(updated.rows[0]?.catalog_id);
    if (!item || status !== 'done') continue;
    const [identifier, ...extra] = item.exes;
    if (!identifier) continue;
    await db.query(
      `INSERT INTO apps (account_id, kid_id, kind, platform, identifier, name, allowed, category, extra_identifiers)
       VALUES ($1, $2, 'app', 'windows', $3, $4, true, $5, $6)
       ON CONFLICT (kid_id, kind, identifier) DO UPDATE SET allowed = true,
         extra_identifiers = (SELECT COALESCE(array_agg(DISTINCT x), '{}') FROM unnest(apps.extra_identifiers || EXCLUDED.extra_identifiers) AS x)`,
      [device.account_id, device.kid_id, identifier, item.name, item.category, extra],
    );
  }
}

// ---------------------------------------------------------------- parents

export function pcRoutes(ctx: Ctx): Router {
  const r = Router();
  const pool = ctx.pool;

  async function ownKid(res: Response, rawId: unknown): Promise<KidRow> {
    const id = idParam(rawId, 'kid');
    const found = await pool.query<KidRow>('SELECT * FROM kids WHERE id = $1 AND account_id = $2', [id, account(res).id]);
    const kid = found.rows[0];
    if (!kid) throw notFound('kid');
    return kid;
  }

  /** A Windows PC (one kid's place on it) of the signed-in family. */
  async function ownPc(res: Response, rawId: unknown): Promise<DeviceRow> {
    const id = idParam(rawId, 'device');
    const found = await pool.query<DeviceRow>('SELECT * FROM devices WHERE id = $1 AND account_id = $2', [id, account(res).id]);
    const device = found.rows[0];
    if (!device) throw notFound('device');
    if (device.platform !== 'windows') throw new HttpError(400, 'That is only for Windows PCs.');
    return device;
  }

  // ---------- the installer, and a code for a new PC

  r.get('/windows-app', async (_req, res) => {
    res.json({ latest: await latestWindowsRelease(pool), download: '/api/warden/download', fileName: `${WINDOWS_INSTALLER_NAME}.exe` });
  });

  /**
   * A setup code for a whole PC. The setup wizard on the PC shows the family's kids and links each one to a Windows
   * account. It works for 30 minutes, and again only from the PC that used it first.
   */
  r.post('/devices/pc-setup-code', async (req, res) => {
    const acc = account(res);
    const name = new Body(req.body).nullableString('name', 'The PC name', 60) ?? 'Kids PC';
    const kids = await pool.query<{ n: number }>('SELECT count(*)::int AS n FROM kids WHERE account_id = $1', [acc.id]);
    if ((kids.rows[0]?.n ?? 0) === 0) throw new HttpError(400, 'Add a kid first. Then you can set up their PC.');
    await pool.query('DELETE FROM pairing_codes WHERE account_id = $1 AND expires_at < now()', [acc.id]);
    const open = await pool.query<{ n: number }>('SELECT count(*)::int AS n FROM pairing_codes WHERE account_id = $1 AND kid_id IS NULL', [acc.id]);
    if ((open.rows[0]?.n ?? 0) >= 20) throw new HttpError(429, 'That is a lot of setup codes. Use one of them, or wait half an hour.');
    for (let attempt = 0; attempt < 5; attempt++) {
      const code = randomPairingCode();
      const made = await pool.query<{ expires_at: Date }>(
        `INSERT INTO pairing_codes (code, account_id, kid_id, platform, expires_at, pc_name)
         VALUES ($1, $2, NULL, 'windows', now() + make_interval(mins => $3), $4)
         ON CONFLICT (code) DO NOTHING RETURNING expires_at`,
        [code, acc.id, PC_SETUP_MINUTES, name],
      );
      const row = made.rows[0];
      if (row) {
        // `link`: the installer named with this server and the code, so the wizard fills both in by itself.
        res.status(201).json({ code, expiresAt: row.expires_at.toISOString(), minutes: PC_SETUP_MINUTES, name, link: `/api/warden/setup/${code}` });
        return;
      }
    }
    throw new Error('Could not make a unique setup code');
  });

  // ---------- quick actions on one PC

  /** "Only watch" on or off. Watching: nothing is closed and the launcher stays off; the PC still reports what is used. */
  r.post('/devices/:id/watch', async (req, res) => {
    const device = await ownPc(res, req.params.id);
    const watchOnly = new Body(req.body).bool('watchOnly', 'Only watch');
    await pool.query('UPDATE devices SET watch_only = $3 WHERE id = $1 AND account_id = $2', [device.id, device.account_id, watchOnly]);
    res.json({ ok: true, watchOnly });
  });

  /** Turn off: the PC warns for 60 seconds, then shuts down. `cancel: true` takes it back while that is still possible. */
  r.post('/devices/:id/shutdown', async (req, res) => {
    const device = await ownPc(res, req.params.id);
    const cancel = new Body(req.body).optBool('cancel', 'Cancel') ?? false;
    if (cancel) {
      if (shutdownCountingDown(device, Date.now())) {
        // The PC is counting down: it stops when it next checks in (every few seconds during the warning).
        await pool.query('UPDATE devices SET shutdown_cancel_id = shutdown_id WHERE id = $1 AND account_id = $2', [device.id, device.account_id]);
        res.json({ ok: true, cancelled: 'countdown' });
        return;
      }
      if (device.shutdown_acked_at && device.shutdown_id && device.shutdown_cancel_id !== device.shutdown_id) {
        throw new HttpError(409, 'Too late: the PC is already turning off.');
      }
      await pool.query('UPDATE devices SET shutdown_id = NULL, shutdown_at = NULL, shutdown_acked_at = NULL WHERE id = $1 AND account_id = $2', [
        device.id,
        device.account_id,
      ]);
      res.json({ ok: true, cancelled: 'before' });
      return;
    }
    await pool.query(
      'UPDATE devices SET shutdown_id = gen_random_uuid(), shutdown_at = now(), shutdown_acked_at = NULL, shutdown_cancel_id = NULL WHERE id = $1 AND account_id = $2',
      [device.id, device.account_id],
    );
    res.json({ ok: true });
  });

  // ---------- one kid's PCs, lock-downs and apps

  async function folders(accountId: string, kidId: string): Promise<Array<Record<string, unknown>>> {
    const own = await pool.query<{ id: string; name: string }>(
      'SELECT id, name FROM app_folders WHERE account_id = $1 AND kid_id = $2 ORDER BY created_at, id',
      [accountId, kidId],
    );
    const builtin = BUILTIN_FOLDERS.map((f) => ({ id: f.id, name: f.name, category: f.category, hidden: f.hidden, own: false }));
    const mine = own.rows.map((f) => ({ id: f.id, name: f.name, category: null, hidden: false, own: true }));
    // The parent's own folders go before "Other"; Windows tools stays last.
    const at = builtin.findIndex((f) => f.category === 'other');
    return [...builtin.slice(0, at), ...mine, ...builtin.slice(at)];
  }

  r.get('/kids/:id/pc', async (req, res) => {
    const acc = account(res);
    const kid = await ownKid(res, req.params.id);
    const state = (await loadKidStates(pool, acc, ctx.now(), kid.id))[0];
    if (!state) throw notFound('kid');
    const [pcs, jobs] = await Promise.all([
      pool.query<DeviceRow>("SELECT * FROM devices WHERE account_id = $1 AND kid_id = $2 AND platform = 'windows' ORDER BY created_at, id", [acc.id, kid.id]),
      pool.query<{ id: string; device_id: string; catalog_id: string; status: string; message: string | null }>(
        `SELECT id, device_id, catalog_id, status, message FROM pc_installs
          WHERE account_id = $1 AND kid_id = $2 AND created_at > now() - interval '7 days' ORDER BY created_at DESC`,
        [acc.id, kid.id],
      ),
    ]);
    const apps = state.apps.filter((a) => a.kind === 'app' && a.platform !== 'android');
    const known = new Set<string>();
    const allowed = new Set<string>();
    for (const a of apps) {
      for (const e of [a.identifier, ...a.extra_identifiers]) {
        known.add(e);
        if (a.allowed) allowed.add(e);
      }
    }
    const installed = pcs.rows.flatMap((d) => d.installed ?? []);
    // What the PCs closed lately and is not allowed by now: newest first, one per program.
    const blocked = new Map<string, BlockedTry & { deviceName: string; category: PcCategory }>();
    for (const d of pcs.rows) {
      for (const b of d.blocked ?? []) {
        if (allowed.has(b.exe) || blocked.has(b.exe)) continue;
        blocked.set(b.exe, { ...b, deviceName: d.name, category: pcCategory(b.name, b.exe) });
      }
    }
    const installedNames = new Map(pcs.rows.map((d) => [d.id, new Set((d.installed ?? []).map((i) => i.name.toLowerCase()))]));
    const now = Date.now();
    res.json({
      rules: { launcher: kid.pc_launcher, ...lockdownJson(kid) },
      look: { layout: kid.launcher_layout, theme: kid.launcher_theme, lookLocked: kid.launcher_look_locked },
      pcs: pcs.rows.map((d) => ({
        ...deviceJson(d, kid.name, deviceStatus(d, state.rules.locked, now)),
        installedAt: d.installed_at ? d.installed_at.toISOString() : null,
      })),
      folders: await folders(acc.id, kid.id),
      apps: apps.map((a) => pcAppJson(a, state.rules.apps[a.id]?.usedMinutes ?? 0)),
      found: foundApps(installed, known).slice(0, 300),
      blocked: [...blocked.values()].sort((a, b) => (b.at ?? '').localeCompare(a.at ?? '')).slice(0, 40),
      catalog: INSTALL_CATALOG.map((item) => ({
        id: item.id,
        name: item.name,
        by: item.by,
        about: item.about,
        category: item.category,
        wingetId: item.wingetId,
        on: pcs.rows.map((d) => {
          const job = jobs.rows.find((j) => j.device_id === d.id && j.catalog_id === item.id);
          const already = installedNames.get(d.id)?.has(item.name.toLowerCase()) ?? false;
          return { deviceId: d.id, status: job?.status ?? (already ? 'done' : null), message: job?.message ?? null };
        }),
      })),
    });
  });

  r.put('/kids/:id/pc-rules', async (req, res) => {
    const kid = await ownKid(res, req.params.id);
    const body = new Body(req.body);
    const updated = await pool.query<KidRow>(
      `UPDATE kids SET pc_launcher = $3, pc_block_task_manager = $4, pc_block_settings = $5, pc_block_store = $6, pc_block_command_line = $7
        WHERE id = $1 AND account_id = $2 RETURNING *`,
      [
        kid.id,
        account(res).id,
        body.bool('launcher', 'Desktop mode'),
        body.bool('taskManager', 'Task Manager'),
        body.bool('settings', 'Settings'),
        body.bool('store', 'Microsoft Store'),
        body.bool('commandLine', 'Command line'),
      ],
    );
    const row = updated.rows[0];
    if (!row) throw notFound('kid');
    res.json({ rules: { launcher: row.pc_launcher, ...lockdownJson(row) } });
  });

  /** Add a PC app by name (and program name, when one is known). An app already in the list is updated in place. */
  r.post('/kids/:id/pc-apps', async (req, res) => {
    const acc = account(res);
    const kid = await ownKid(res, req.params.id);
    const body = new Body(req.body);
    const name = body.string('name', 'The name', { max: 80 });
    const exe = body.nullableString('exe', 'The program name', 260);
    const identifier = pcIdentifier(name, exe);
    const category = body.optOneOf('category', 'The kind', PC_CATEGORIES) ?? pcCategory(name, exe);
    const allowed = body.optBool('allowed', 'Allowed') ?? true;
    const count = await pool.query<{ n: number }>('SELECT count(*)::int AS n FROM apps WHERE account_id = $1 AND kid_id = $2', [acc.id, kid.id]);
    if ((count.rows[0]?.n ?? 0) >= MAX_APPS_PER_KID) throw new HttpError(400, 'This kid already has too many apps and sites.');
    const made = await pool.query<AppRow>(
      `INSERT INTO apps (account_id, kid_id, kind, platform, identifier, name, allowed, category)
       VALUES ($1, $2, 'app', 'windows', $3, $4, $5, $6)
       ON CONFLICT (kid_id, kind, identifier) DO UPDATE SET allowed = EXCLUDED.allowed
       RETURNING *`,
      [acc.id, kid.id, identifier, name, allowed && category !== 'system', category],
    );
    const app = made.rows[0];
    if (!app) throw new Error('Insert returned no row');
    res.status(201).json({ app: pcAppJson(app, 0) });
  });

  // ---------- folders

  async function ownFolder(accountId: string, kidId: string, rawId: unknown): Promise<string> {
    const id = idParam(rawId, 'folder');
    const found = await pool.query('SELECT 1 FROM app_folders WHERE id = $1 AND account_id = $2 AND kid_id = $3', [id, accountId, kidId]);
    if (!found.rowCount) throw notFound('folder');
    return id;
  }

  r.post('/kids/:id/app-folders', async (req, res) => {
    const acc = account(res);
    const kid = await ownKid(res, req.params.id);
    const name = new Body(req.body).string('name', 'The folder name', { max: 40 });
    const count = await pool.query<{ n: number }>('SELECT count(*)::int AS n FROM app_folders WHERE account_id = $1 AND kid_id = $2', [acc.id, kid.id]);
    if ((count.rows[0]?.n ?? 0) >= MAX_FOLDERS) throw new HttpError(400, 'That is a lot of folders already.');
    const made = await pool.query<{ id: string }>('INSERT INTO app_folders (account_id, kid_id, name) VALUES ($1, $2, $3) RETURNING id', [acc.id, kid.id, name]);
    res.status(201).json({ id: made.rows[0]?.id, folders: await folders(acc.id, kid.id) });
  });

  r.patch('/app-folders/:id', async (req, res) => {
    const acc = account(res);
    const id = idParam(req.params.id, 'folder');
    const name = new Body(req.body).string('name', 'The folder name', { max: 40 });
    const updated = await pool.query<{ kid_id: string }>('UPDATE app_folders SET name = $3 WHERE id = $1 AND account_id = $2 RETURNING kid_id', [id, acc.id, name]);
    const row = updated.rows[0];
    if (!row) throw notFound('folder');
    res.json({ folders: await folders(acc.id, row.kid_id) });
  });

  /** Removes a parent's own folder. Its apps go back to the folder of their kind. */
  r.delete('/app-folders/:id', async (req, res) => {
    const acc = account(res);
    const id = idParam(req.params.id, 'folder');
    const deleted = await pool.query<{ kid_id: string }>('DELETE FROM app_folders WHERE id = $1 AND account_id = $2 RETURNING kid_id', [id, acc.id]);
    const row = deleted.rows[0];
    if (!row) throw notFound('folder');
    res.json({ folders: await folders(acc.id, row.kid_id) });
  });

  r.post('/kids/:id/pc-apps/move', async (req, res) => {
    const acc = account(res);
    const kid = await ownKid(res, req.params.id);
    const body = new Body(req.body);
    const ids = body.array('appIds', 'The apps', 200).filter(isUuid);
    if (ids.length === 0) throw new HttpError(400, 'Pick at least one app.');
    const to = body.raw('to');
    const category = builtinCategory(to);
    let moved;
    if (category) {
      // A built-in folder is the app's kind. Windows tools are switched off as well.
      moved = await pool.query(
        `UPDATE apps SET category = $4, folder_id = NULL, allowed = CASE WHEN $4 = 'system' THEN false ELSE allowed END
          WHERE account_id = $1 AND kid_id = $2 AND kind = 'app' AND id = ANY($3::uuid[])`,
        [acc.id, kid.id, ids, category],
      );
    } else {
      const folder = await ownFolder(acc.id, kid.id, to);
      moved = await pool.query(
        `UPDATE apps SET folder_id = $4, category = CASE WHEN category = 'system' THEN 'other' ELSE category END
          WHERE account_id = $1 AND kid_id = $2 AND kind = 'app' AND id = ANY($3::uuid[])`,
        [acc.id, kid.id, ids, folder],
      );
    }
    res.json({ ok: true, moved: moved.rowCount ?? 0 });
  });

  r.post('/kids/:id/pc-apps/folder-allow', async (req, res) => {
    const acc = account(res);
    const kid = await ownKid(res, req.params.id);
    const body = new Body(req.body);
    const allowed = body.bool('allowed', 'Allowed');
    const folder = body.raw('folder');
    const category = builtinCategory(folder);
    if (category === 'system' && allowed) throw new HttpError(400, 'Windows tools stay blocked. Move a tool to another folder to allow it.');
    const changed = category
      ? await pool.query(
          `UPDATE apps SET allowed = $4 WHERE account_id = $1 AND kid_id = $2 AND kind = 'app' AND platform <> 'android'
              AND folder_id IS NULL AND category = $3`,
          [acc.id, kid.id, category, allowed],
        )
      : await pool.query(
          `UPDATE apps SET allowed = $4 WHERE account_id = $1 AND kid_id = $2 AND kind = 'app' AND platform <> 'android' AND folder_id = $3`,
          [acc.id, kid.id, await ownFolder(acc.id, kid.id, folder), allowed],
        );
    res.json({ ok: true, changed: changed.rowCount ?? 0 });
  });

  // ---------- installs and folder listings

  r.post('/devices/:id/install', async (req, res) => {
    const device = await ownPc(res, req.params.id);
    const item = catalogItem(new Body(req.body).raw('catalogId'));
    if (!item) throw new HttpError(400, 'Only the programs in the list can be installed from the console.');
    const open = await pool.query<{ id: string; catalog_id: string }>(
      `SELECT id, catalog_id FROM pc_installs
        WHERE device_id = $1 AND account_id = $2 AND status IN ('waiting','installing') AND created_at > now() - make_interval(hours => $3)`,
      [device.id, device.account_id, INSTALL_WAIT_HOURS],
    );
    let id = open.rows.find((j) => j.catalog_id === item.id)?.id;
    if (!id) {
      if (open.rows.length >= MAX_WAITING_INSTALLS) throw new HttpError(429, 'Lots of installs are waiting for that PC already.');
      const made = await pool.query<{ id: string }>(
        'INSERT INTO pc_installs (account_id, kid_id, device_id, catalog_id, name) VALUES ($1, $2, $3, $4, $5) RETURNING id',
        [device.account_id, device.kid_id, device.id, item.id, item.name],
      );
      id = made.rows[0]?.id;
    }
    await pool.query("UPDATE devices SET fast_until = now() + interval '3 minutes' WHERE id = $1 AND account_id = $2", [device.id, device.account_id]);
    res.status(201).json({ ok: true, id });
  });

  r.post('/devices/:id/browse', async (req, res) => {
    const device = await ownPc(res, req.params.id);
    const path = new Body(req.body).raw('path') ?? '';
    if (!isBrowsePath(path)) throw new HttpError(400, 'Not that folder.');
    const id = crypto.randomUUID();
    await pool.query("UPDATE devices SET browse = $3::jsonb, fast_until = now() + interval '3 minutes' WHERE id = $1 AND account_id = $2", [
      device.id,
      device.account_id,
      JSON.stringify({ id, path, at: new Date().toISOString(), result: null }),
    ]);
    res.status(201).json({ id });
  });

  r.get('/devices/:id/browse/:reqId', async (req, res) => {
    const device = await ownPc(res, req.params.id);
    const job = device.browse;
    if (!job || !isUuid(req.params.reqId) || job.id !== req.params.reqId.toLowerCase()) throw new HttpError(404, 'That request is gone. Try again.');
    if (!job.result) {
      res.json({ waiting: true, since: job.at });
      return;
    }
    res.json({ waiting: false, path: job.result.path, entries: job.result.entries, error: job.result.error });
  });

  return r;
}
