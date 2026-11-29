/**
 * Remote desktop relay (windows/REMOTE.md).
 *
 * A signed-in parent views or controls a kid's Windows PC. The server is a dumb relay between two WebSockets and
 * speaks the SAME wire protocol as Apex RMM's desktop helper and viewer, so the helper the Windows agent bundles
 * (Apex's desktop helper) and a reused copy of Apex's viewer both work against this server unchanged:
 *
 *   - viewer socket  (parent):  wss://HOST/api/remote/viewer/:sid   authenticated by the fsw_session cookie.
 *   - host socket    (kid PC):  wss://HOST/api/remote/host?session=:sid&token=:token
 *       authenticated by a per-session single-use secret the server minted when the parent started the session
 *       (NOT the device's long-term token). The token is handed to the PC over its existing sync channel.
 *
 * Binary frames (H.264 or JPEG tiles, clipboard/file messages) are relayed host -> viewer opaquely. JSON input is
 * relayed viewer -> host. In 'view' mode the relay drops input events so a view-only session cannot control the PC
 * (server-side enforcement, not just UI). Everything is kept in memory per session and cleaned up when either side
 * closes; a session is capped and the number of live sessions per account is limited.
 */
import crypto from 'node:crypto';
import type { IncomingMessage, Server as HttpServer } from 'node:http';
import type { Duplex } from 'node:stream';
import { WebSocket, WebSocketServer } from 'ws';
import type { Ctx } from './context';
import { SESSION_COOKIE } from './context';
import { hashSessionToken, randomToken, sha256Hex } from './crypto';
import type { AccountRow, DeviceRow, KidRow } from './state';

export const MAX_SESSIONS_PER_ACCOUNT = 3;
/** The helper must join within this long after the parent starts the session, or the session is dropped. */
const HELPER_WAIT_MS = 90_000;
/** A hard cap on one session's length. */
const SESSION_MAX_MS = 2 * 60 * 60 * 1000;

export type RemoteMode = 'view' | 'control';

/** The start instruction handed to the PC over its sync channel (see windows/REMOTE.md). */
export interface RemoteStartCommand {
  sessionId: string;
  /** Absolute wss:// URL of the host socket, without the query. */
  url: string;
  /** The single-use secret the helper puts in ?token=. */
  token: string;
  mode: RemoteMode;
  /** Always true and non-defeatable: the helper/agent must show the quiet indicator (tray icon + start toast). */
  showIndicator: true;
}

/** Viewer -> host JSON messages that move the mouse/keyboard or move files: dropped in 'view' mode. */
const INPUT_TYPES = new Set([
  'mm', 'md', 'mu', 'wh', 'kd', 'ku', 'type', 'cad', 'paste-keys', 'clip', 'fclip', 'fdrop', 'rtc-offer', 'rtc-stop',
]);

interface Session {
  id: string;
  accountId: string;
  deviceId: string;
  kidId: string;
  startedBy: string;
  mode: RemoteMode;
  tokenHash: string;
  command: RemoteStartCommand;
  createdAt: number;
  delivered: boolean;
  hostConnected: boolean;
  ended: boolean;
  host: WebSocket | null;
  viewer: WebSocket | null;
  bytesToViewer: number;
  bytesToHost: number;
  gc: ReturnType<typeof setTimeout> | null;
}

function parseCookies(header: string | undefined, name: string): string | null {
  if (!header) return null;
  for (const part of header.split(';')) {
    const idx = part.indexOf('=');
    if (idx < 0) continue;
    if (part.slice(0, idx).trim() === name) {
      try {
        return decodeURIComponent(part.slice(idx + 1).trim());
      } catch {
        return null;
      }
    }
  }
  return null;
}

function constEq(a: string, b: string): boolean {
  if (a.length !== b.length) return false;
  try {
    return crypto.timingSafeEqual(Buffer.from(a), Buffer.from(b));
  } catch {
    return false;
  }
}

export class RemoteHub {
  private sessions = new Map<string, Session>();
  private viewerWss = new WebSocketServer({ noServer: true });
  private hostWss = new WebSocketServer({ noServer: true });

  constructor(private ctx: Ctx) {}

  /** The wss:// URL of the host socket, built from the public URL. */
  hostUrl(): string {
    const u = new URL(this.ctx.config.publicUrl);
    u.protocol = u.protocol === 'https:' ? 'wss:' : 'ws:';
    u.pathname = '/api/remote/host';
    u.search = '';
    u.hash = '';
    return u.toString().replace(/\/$/, '');
  }

  liveCountForAccount(accountId: string): number {
    let n = 0;
    for (const s of this.sessions.values()) if (s.accountId === accountId && !s.ended) n++;
    return n;
  }

  /**
   * Starts a session: mints the single-use token, records it, and returns what the viewer needs plus the command
   * the PC must receive over sync. The caller has already checked the PC belongs to one of the parent's kids and
   * that the account has attested.
   */
  async start(account: AccountRow, device: DeviceRow, kid: KidRow, mode: RemoteMode): Promise<{ sessionId: string; viewerUrl: string; command: RemoteStartCommand }> {
    const token = randomToken();
    const startedBy = account.parent_name ?? 'A parent';
    const inserted = await this.ctx.pool.query<{ id: string }>(
      `INSERT INTO remote_sessions (account_id, device_id, kid_id, started_by, mode, token_hash)
       VALUES ($1, $2, $3, $4, $5, $6) RETURNING id`,
      [account.id, device.id, kid.id, startedBy, mode, sha256Hex(token)],
    );
    const id = inserted.rows[0]!.id;
    const command: RemoteStartCommand = { sessionId: id, url: this.hostUrl(), token, mode, showIndicator: true };
    const session: Session = {
      id, accountId: account.id, deviceId: device.id, kidId: kid.id, startedBy, mode,
      tokenHash: sha256Hex(token), command, createdAt: Date.now(), delivered: false, hostConnected: false,
      ended: false, host: null, viewer: null, bytesToViewer: 0, bytesToHost: 0, gc: null,
    };
    session.gc = setTimeout(() => { void this.finish(id, session.hostConnected ? 'timed out' : 'the PC did not start the session'); }, HELPER_WAIT_MS);
    this.sessions.set(id, session);
    // Have the PC check in quickly so it picks up the start command within a couple of seconds.
    await this.ctx.pool.query("UPDATE devices SET fast_until = now() + interval '3 minutes' WHERE id = $1 AND account_id = $2", [device.id, account.id]);
    return { sessionId: id, viewerUrl: `/api/remote/viewer/${id}`, command };
  }

  /**
   * The start command for this PC, if one is waiting and the helper has not joined yet. Re-delivered on every sync
   * until the helper connects (a lost sync answer must not strand the session); the agent ignores a start whose
   * sessionId it is already running (see windows/REMOTE.md).
   */
  pendingStart(deviceId: string): RemoteStartCommand | null {
    for (const s of this.sessions.values()) {
      if (s.deviceId === deviceId && !s.ended && !s.hostConnected && Date.now() - s.createdAt < HELPER_WAIT_MS) {
        s.delivered = true;
        return s.command;
      }
    }
    return null;
  }

  /** True when this PC should keep checking in fast (a session is waiting for its helper to join). */
  deviceWaiting(deviceId: string): boolean {
    for (const s of this.sessions.values()) {
      if (s.deviceId === deviceId && !s.ended && !s.hostConnected && Date.now() - s.createdAt < HELPER_WAIT_MS) return true;
    }
    return false;
  }

  /** Session status for the GET endpoint, account-scoped. Reads the database so a finished session is still visible. */
  async status(sid: string, accountId: string): Promise<Record<string, unknown> | null> {
    const found = await this.ctx.pool.query(
      `SELECT id, device_id, kid_id, started_by, mode, started_at, ended_at, ended_reason, host_connected_at,
              bytes_to_viewer, bytes_to_host
         FROM remote_sessions WHERE id = $1 AND account_id = $2`,
      [sid, accountId],
    );
    const row = found.rows[0];
    if (!row) return null;
    const live = this.sessions.get(sid);
    const state = row.ended_at ? 'ended' : live?.hostConnected ? 'live' : 'starting';
    return {
      id: row.id,
      deviceId: row.device_id,
      kidId: row.kid_id,
      startedBy: row.started_by,
      mode: row.mode,
      state,
      startedAt: row.started_at.toISOString(),
      endedAt: row.ended_at ? row.ended_at.toISOString() : null,
      endedReason: row.ended_reason,
      hostConnectedAt: row.host_connected_at ? row.host_connected_at.toISOString() : null,
      bytesToViewer: Number(row.bytes_to_viewer),
      bytesToHost: Number(row.bytes_to_host),
    };
  }

  /** Ends a session on behalf of the parent (account-scoped). Returns false when it is not the parent's. */
  async endByParent(sid: string, accountId: string): Promise<boolean> {
    const live = this.sessions.get(sid);
    if (live && live.accountId !== accountId) return false;
    if (!live) {
      const owned = await this.ctx.pool.query('SELECT 1 FROM remote_sessions WHERE id = $1 AND account_id = $2', [sid, accountId]);
      if (!owned.rowCount) return false;
      await this.ctx.pool.query("UPDATE remote_sessions SET ended_at = COALESCE(ended_at, now()), ended_reason = COALESCE(ended_reason, 'ended by parent') WHERE id = $1 AND account_id = $2", [sid, accountId]);
      return true;
    }
    await this.finish(sid, 'ended by parent');
    return true;
  }

  /** Changes the session mode (view/control). The relay enforces it on every input message. */
  setMode(sid: string, accountId: string, mode: RemoteMode): boolean {
    const s = this.sessions.get(sid);
    if (!s || s.accountId !== accountId || s.ended) return false;
    s.mode = mode;
    return true;
  }

  /** Winds a session down: closes both sockets and records the end once. */
  private async finish(sid: string, reason: string): Promise<void> {
    const s = this.sessions.get(sid);
    if (!s) return;
    if (s.ended) return;
    s.ended = true;
    if (s.gc) clearTimeout(s.gc);
    this.sessions.delete(sid);
    try { s.viewer?.close(); } catch { /* ignore */ }
    try { s.host?.close(); } catch { /* ignore */ }
    try {
      await this.ctx.pool.query(
        `UPDATE remote_sessions SET ended_at = COALESCE(ended_at, now()), ended_reason = COALESCE(ended_reason, $2),
            bytes_to_viewer = $3, bytes_to_host = $4 WHERE id = $1`,
        [sid, reason, s.bytesToViewer, s.bytesToHost],
      );
    } catch {
      /* best effort */
    }
  }

  // ---------------------------------------------------------------- the WebSocket upgrade

  /** Attaches to an HTTP server's `upgrade` event. Only remote-desktop paths are handled; others are left alone. */
  attach(server: HttpServer): void {
    server.on('upgrade', (req, socket, head) => {
      let pathname = '';
      try {
        pathname = new URL(req.url ?? '', 'http://localhost').pathname;
      } catch {
        return;
      }
      if (pathname === '/api/remote/host' || pathname.startsWith('/api/remote/viewer/')) {
        void this.handleUpgrade(pathname, req, socket, head);
      }
      // Any other path (e.g. a future chat socket) is ignored, so this relay never steals another handler's upgrade.
    });
  }

  private reject(socket: Duplex, status: number, message: string): void {
    socket.write(`HTTP/1.1 ${status} ${message}\r\nConnection: close\r\nContent-Length: 0\r\n\r\n`);
    socket.destroy();
  }

  private async handleUpgrade(pathname: string, req: IncomingMessage, socket: Duplex, head: Buffer): Promise<void> {
    try {
      if (pathname === '/api/remote/host') {
        const q = new URL(req.url ?? '', 'http://localhost').searchParams;
        const sid = q.get('session') ?? '';
        const token = q.get('token') ?? '';
        const s = this.sessions.get(sid);
        if (!s || s.ended || s.hostConnected || !token || !constEq(s.tokenHash, sha256Hex(token))) {
          this.reject(socket, 401, 'Unauthorized');
          return;
        }
        this.hostWss.handleUpgrade(req, socket, head, (ws) => this.onHost(s, ws));
        return;
      }
      // viewer: /api/remote/viewer/:sid, cookie-authenticated.
      const sid = pathname.slice('/api/remote/viewer/'.length);
      const s = this.sessions.get(sid);
      if (!s || s.ended) {
        this.reject(socket, 404, 'Not Found');
        return;
      }
      const cookie = parseCookies(req.headers.cookie, SESSION_COOKIE);
      if (!cookie || cookie.length > 200) {
        this.reject(socket, 401, 'Unauthorized');
        return;
      }
      const hash = hashSessionToken(cookie, this.ctx.config.sessionSecret);
      const found = await this.ctx.pool.query<{ account_id: string }>(
        'SELECT account_id FROM sessions WHERE token_hash = $1 AND expires_at > now()',
        [hash],
      );
      const accountId = found.rows[0]?.account_id;
      if (!accountId || accountId !== s.accountId) {
        this.reject(socket, 403, 'Forbidden');
        return;
      }
      if (s.viewer) {
        this.reject(socket, 409, 'Conflict');
        return;
      }
      this.viewerWss.handleUpgrade(req, socket, head, (ws) => this.onViewer(s, ws));
    } catch {
      this.reject(socket, 500, 'Server Error');
    }
  }

  private onHost(s: Session, ws: WebSocket): void {
    if (s.ended) { try { ws.close(); } catch { /* ignore */ } return; }
    s.host = ws;
    s.hostConnected = true;
    void this.ctx.pool.query('UPDATE remote_sessions SET host_connected_at = COALESCE(host_connected_at, now()) WHERE id = $1', [s.id]).catch(() => undefined);
    // From now on the session may run up to the hard cap.
    if (s.gc) clearTimeout(s.gc);
    s.gc = setTimeout(() => { void this.finish(s.id, 'session time limit reached'); }, SESSION_MAX_MS);
    ws.on('message', (data: Buffer, isBinary: boolean) => {
      const v = s.viewer;
      s.bytesToViewer += data.length;
      if (v && v.readyState === WebSocket.OPEN) v.send(data, { binary: isBinary });
    });
    ws.on('close', () => { void this.finish(s.id, 'the PC ended the session'); });
    ws.on('error', () => { void this.finish(s.id, 'the PC connection failed'); });
  }

  private onViewer(s: Session, ws: WebSocket): void {
    if (s.ended) { try { ws.close(); } catch { /* ignore */ } return; }
    s.viewer = ws;
    ws.on('message', (data: Buffer, isBinary: boolean) => {
      if (isBinary) {
        // Binary from the viewer is a file upload; only in control mode, and only once the host is there.
        if (s.mode !== 'control') return;
        const h = s.host;
        s.bytesToHost += data.length;
        if (h && h.readyState === WebSocket.OPEN) h.send(data, { binary: true });
        return;
      }
      let type = '';
      try {
        type = String((JSON.parse(data.toString('utf8')) as { t?: unknown }).t ?? '');
      } catch {
        return;
      }
      // The viewer toggling view/control is handled here and not forwarded.
      if (type === 'mode') {
        try {
          const m = (JSON.parse(data.toString('utf8')) as { mode?: unknown }).mode;
          if (m === 'view' || m === 'control') s.mode = m;
        } catch { /* ignore */ }
        return;
      }
      // In view mode, drop anything that would move the mouse, type, or move files.
      if (s.mode !== 'control' && INPUT_TYPES.has(type)) return;
      const h = s.host;
      s.bytesToHost += data.length;
      if (h && h.readyState === WebSocket.OPEN) h.send(data, { binary: false });
    });
    ws.on('close', () => { void this.finish(s.id, 'the parent closed the viewer'); });
    ws.on('error', () => { void this.finish(s.id, 'the viewer connection failed'); });
  }

  /** Ends every live session (used on shutdown / in tests). */
  async closeAll(): Promise<void> {
    const ids = [...this.sessions.keys()];
    for (const id of ids) await this.finish(id, 'server stopped');
  }
}
