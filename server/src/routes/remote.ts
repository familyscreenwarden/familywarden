/**
 * Remote desktop: the parents' side (cookie session, every query scoped to the signed-in family).
 *
 *   POST /api/account/attest                     set the one-line guardian attestation (needed before remote use)
 *   POST /api/devices/:id/remote {mode?}         start a session for a PC; tells the PC to run the helper (sync),
 *                                                returns the session id + viewer WSS path
 *   GET  /api/remote/:sid                        status of a session
 *   POST /api/remote/:sid/end                    end a session
 *   POST /api/remote/:sid/mode {mode}            switch view / control (server-enforced)
 *
 * The relay itself (the two WebSockets) lives in remote.ts and is attached to the HTTP server, not mounted here.
 */
import { Router, type Response } from 'express';
import { account, type Ctx } from '../context';
import { Body, HttpError, isUuid, notFound } from '../http';
import type { RemoteHub, RemoteMode } from '../remote';
import { MAX_SESSIONS_PER_ACCOUNT } from '../remote';
import { accountJson, type DeviceRow, type KidRow } from '../state';

function readMode(body: Body): RemoteMode {
  const m = body.optOneOf('mode', 'The mode', ['view', 'control'] as const);
  return m ?? 'control';
}

export function remoteRoutes(ctx: Ctx, hub: RemoteHub): Router {
  const r = Router();
  const pool = ctx.pool;

  async function ownPc(res: Response, rawId: unknown): Promise<DeviceRow> {
    if (!isUuid(rawId)) throw notFound('device');
    const found = await pool.query<DeviceRow>('SELECT * FROM devices WHERE id = $1 AND account_id = $2', [rawId.toLowerCase(), account(res).id]);
    const device = found.rows[0];
    if (!device) throw notFound('device');
    if (device.platform !== 'windows') throw new HttpError(400, 'Remote desktop is only for Windows PCs.');
    return device;
  }

  // ---------- the guardian attestation

  r.post('/account/attest', async (_req, res) => {
    const updated = await pool.query(
      'UPDATE accounts SET guardian_attested_at = COALESCE(guardian_attested_at, now()) WHERE id = $1 RETURNING *',
      [account(res).id],
    );
    const row = updated.rows[0];
    if (!row) throw new HttpError(401, 'Please sign in.');
    res.json({ account: accountJson(row, ctx.now(), ctx.config.billingEnabled) });
  });

  // ---------- sessions

  r.post('/devices/:id/remote', async (req, res) => {
    const acc = account(res);
    if (!acc.guardian_attested_at) {
      throw new HttpError(403, 'Please confirm you are the parent or guardian of the people whose devices you manage before using remote desktop.', { needsAttestation: true });
    }
    const device = await ownPc(res, req.params.id);
    const kidFound = await pool.query<KidRow>('SELECT * FROM kids WHERE id = $1 AND account_id = $2', [device.kid_id, acc.id]);
    const kid = kidFound.rows[0];
    if (!kid) throw notFound('device');
    if (hub.liveCountForAccount(acc.id) >= MAX_SESSIONS_PER_ACCOUNT) {
      throw new HttpError(429, 'You already have the most remote sessions open at once. End one and try again.');
    }
    const mode = readMode(new Body(req.body));
    const { sessionId, viewerUrl, command } = await hub.start(acc, device, kid, mode);
    res.status(201).json({
      sessionId,
      mode,
      // What the viewer needs. The single-use token goes to the PC, never to the browser.
      viewerUrl,
      deviceId: device.id,
      kidId: kid.id,
      // Handy for tests / debugging the handshake; carries no secret.
      hostUrl: command.url,
    });
  });

  r.get('/remote/:sid', async (req, res) => {
    if (!isUuid(req.params.sid)) throw notFound('session');
    const status = await hub.status(req.params.sid.toLowerCase(), account(res).id);
    if (!status) throw notFound('session');
    res.json(status);
  });

  r.post('/remote/:sid/end', async (req, res) => {
    if (!isUuid(req.params.sid)) throw notFound('session');
    const ok = await hub.endByParent(req.params.sid.toLowerCase(), account(res).id);
    if (!ok) throw notFound('session');
    res.json({ ok: true });
  });

  r.post('/remote/:sid/mode', async (req, res) => {
    if (!isUuid(req.params.sid)) throw notFound('session');
    const mode = new Body(req.body).oneOf('mode', 'The mode', ['view', 'control'] as const);
    const ok = hub.setMode(req.params.sid.toLowerCase(), account(res).id, mode);
    if (!ok) throw notFound('session');
    res.json({ ok: true, mode });
  });

  return r;
}
