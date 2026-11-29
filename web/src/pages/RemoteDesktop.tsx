/**
 * Remote desktop viewer. Ported from Apex RMM's viewer (RemoteDesktop.tsx + RemoteVideo.ts): the decode and input
 * logic is kept so it stays protocol-compatible with the helper the Windows agent bundles. Reskinned to the Warden
 * dark dashboard, re-authenticated through the fsw_session flow, and trimmed to the relay path (no WebRTC, file
 * transfer, VM or native shortcuts). The kid always sees a banner while a parent is connected; this is shown here
 * and enforced on the device by the agent.
 */
import { useCallback, useEffect, useRef, useState } from 'react';
import { Link, useNavigate, useParams } from 'react-router-dom';
import { useApp, useLoad } from '../app';
import { ApiError } from '../api/client';
import { Loading } from '../components/ui';
import { StreamSettings, VideoSink, drawTileFrame, h264Supported, loadSettings, optMessage } from './remoteVideo';

type Phase = 'confirm' | 'starting' | 'connecting' | 'live' | 'ended' | 'error';
type Mode = 'view' | 'control';
type AgentStats = { mode: string; codec: string; fps: number; kbps: number; rtt: number };

function wsUrl(path: string): string {
  const proto = location.protocol === 'https:' ? 'wss:' : 'ws:';
  return `${proto}//${location.host}${path}`;
}

const SVG = {
  pointer: 'M5 3l15 9-7 1.5L9.5 21z',
  eye: 'M2 12s4-7 10-7 10 7 10 7-4 7-10 7S2 12 2 12z M12 9a3 3 0 100 6 3 3 0 000-6z',
  hand: 'M7 11V6a1.5 1.5 0 013 0v4 M10 10V5a1.5 1.5 0 013 0v5 M13 10V6a1.5 1.5 0 013 0v6c0 4-2 8-6 8s-6-3-6-6l-2-3a1.5 1.5 0 012-2l2 2',
  keyboard: 'M3 6h18v12H3z M7 10h.01 M11 10h.01 M15 10h.01 M8 14h8',
  expand: 'M4 9V4h5 M20 9V4h-5 M4 15v5h5 M20 15v5h-5',
  stop: 'M6 6l12 12 M18 6L6 18',
  refresh: 'M4 12a8 8 0 018-8 8 8 0 017 4 M20 4v4h-4 M20 12a8 8 0 01-8 8 8 8 0 01-7-4 M4 20v-4h4',
};

function RdIcon({ d, size = 16 }: { d: string; size?: number }) {
  return <svg width={size} height={size} viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth={2} strokeLinecap="round" strokeLinejoin="round" aria-hidden="true"><path d={d} /></svg>;
}

export function RemoteDesktopPage() {
  const { id = '', deviceId = '' } = useParams();
  const { api, toast } = useApp();
  const navigate = useNavigate();
  const me = useLoad(() => api.me(), []);
  const pc = useLoad(() => api.kidPc(id), [id]);

  const canvas = useRef<HTMLCanvasElement>(null);
  const wsRef = useRef<WebSocket | null>(null);
  const sinkRef = useRef<VideoSink | null>(null);
  const sidRef = useRef<string>('');
  const vcRef = useRef(false);
  const settingsRef = useRef<StreamSettings>(loadSettings());
  const modeRef = useRef<Mode>('control');

  const [phase, setPhase] = useState<Phase>('confirm');
  const [mode, setMode] = useState<Mode>('control');
  const [error, setError] = useState('');
  const [attesting, setAttesting] = useState(false);
  const [agent, setAgent] = useState<AgentStats | null>(null);
  const [stats, setStats] = useState({ fps: 0, kbps: 0 });
  const [gen, setGen] = useState(0);

  modeRef.current = mode;
  const device = pc.data?.pcs.find((d) => d.id === deviceId);
  const kidName = device?.kidName;
  const attested = !!me.data?.account.guardianAttestedAt;

  const send = useCallback((m: unknown) => {
    const ws = wsRef.current;
    if (ws && ws.readyState === 1) ws.send(JSON.stringify(m));
  }, []);

  // ---------- the session, once started ----------
  const connect = useCallback(() => {
    let closed = false;
    let frames = 0;
    let bytes = 0;
    setError('');
    setPhase('starting');
    const statTimer = window.setInterval(() => { setStats({ fps: frames, kbps: Math.round((bytes * 8) / 1000) }); frames = 0; bytes = 0; }, 1000);

    (async () => {
      let start;
      try {
        start = await api.startRemote(deviceId, modeRef.current);
      } catch (e) {
        setError(e instanceof ApiError ? e.message : 'Could not start the session.');
        setPhase('error');
        return;
      }
      if (closed) { void api.endRemote(start.sessionId).catch(() => undefined); return; }
      sidRef.current = start.sessionId;
      setPhase('connecting');
      const vc = await h264Supported();
      vcRef.current = vc;
      if (closed) return;
      const ws = new WebSocket(wsUrl(start.viewerUrl));
      ws.binaryType = 'arraybuffer';
      wsRef.current = ws;
      let queue = Promise.resolve();
      const video = new VideoSink(
        () => canvas.current,
        (seq) => { frames++; if (ws.readyState === 1) ws.send(`{"t":"vack","i":${seq}}`); },
        () => { if (ws.readyState === 1) ws.send('{"t":"key"}'); },
      );
      sinkRef.current = video;
      ws.onmessage = (ev) => {
        if (typeof ev.data === 'string') {
          const m = JSON.parse(ev.data);
          if (m.t === 'hello') {
            ws.send(JSON.stringify(optMessage(settingsRef.current, vc)));
            ws.send(JSON.stringify({ t: 'mode', mode: modeRef.current }));
            setPhase('live');
          } else if (m.t === 'size') {
            const c = canvas.current;
            if (c) { c.width = m.w; c.height = m.h; }
            if (m.video) video.reset();
          } else if (m.t === 'stats') {
            setAgent({ mode: m.mode, codec: m.codec, fps: m.fps, kbps: m.kbps, rtt: m.rtt });
          } else if (m.t === 'error') {
            setError(m.error);
          }
          return;
        }
        bytes += (ev.data as ArrayBuffer).byteLength;
        const buf = ev.data as ArrayBuffer;
        if (new Uint8Array(buf, 0, 1)[0] === 3) { video.push(buf); return; }
        queue = queue.then(() => drawTileFrame(canvas.current, buf)).then(() => { frames++; if (ws.readyState === 1) ws.send('{"t":"ack"}'); }).catch(() => undefined);
      };
      ws.onclose = () => { video.close(); if (!closed) setPhase('ended'); };
      ws.onerror = () => { if (!closed) { setError('The connection to the device was lost.'); } };
    })();

    return () => {
      closed = true;
      window.clearInterval(statTimer);
      const sid = sidRef.current;
      if (sid) void api.endRemote(sid).catch(() => undefined);
      wsRef.current?.close();
      wsRef.current = null;
      sinkRef.current?.close();
    };
  }, [api, deviceId]);

  useEffect(() => {
    if (phase === 'confirm') return;
    return connect();
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [gen]);

  // ---------- input (ported from Apex) ----------
  const posOf = (e: MouseEvent) => {
    const c = canvas.current!;
    const r = c.getBoundingClientRect();
    const scale = Math.min(r.width / c.width, r.height / c.height);
    const dw = c.width * scale, dh = c.height * scale;
    const ox = (r.width - dw) / 2, oy = (r.height - dh) / 2;
    const x = Math.round(((e.clientX - r.left - ox) / dw) * c.width);
    const y = Math.round(((e.clientY - r.top - oy) / dh) * c.height);
    return { x: Math.max(0, Math.min(c.width - 1, x)), y: Math.max(0, Math.min(c.height - 1, y)) };
  };

  useEffect(() => {
    const c = canvas.current;
    if (!c || phase !== 'live') return;
    const control = () => modeRef.current === 'control';
    let raf = 0; let pending: { x: number; y: number } | null = null;
    const mm = (e: MouseEvent) => { if (!control()) return; pending = posOf(e); if (!raf) raf = requestAnimationFrame(() => { raf = 0; if (pending) send({ t: 'mm', ...pending }); }); };
    const md = (e: MouseEvent) => { e.preventDefault(); c.focus(); if (control()) send({ t: 'md', b: e.button, ...posOf(e) }); };
    const mu = (e: MouseEvent) => { e.preventDefault(); if (control()) send({ t: 'mu', b: e.button, ...posOf(e) }); };
    let acc = 0;
    const wh = (e: WheelEvent) => { e.preventDefault(); if (!control()) return; acc += e.deltaMode === 1 ? e.deltaY * 33 : e.deltaY; const notches = Math.trunc(acc / 60); if (notches !== 0) { acc -= notches * 60; send({ t: 'wh', dx: 0, dy: Math.max(-5, Math.min(5, notches)) }); } };
    const cm = (e: Event) => e.preventDefault();
    const kd = (e: KeyboardEvent) => { if (document.activeElement !== c || !control()) return; e.preventDefault(); send({ t: 'kd', code: e.code }); };
    const ku = (e: KeyboardEvent) => { if (document.activeElement !== c || !control()) return; e.preventDefault(); send({ t: 'ku', code: e.code }); };
    const blur = () => ['ShiftLeft', 'ControlLeft', 'AltLeft', 'MetaLeft'].forEach((code) => send({ t: 'ku', code }));
    c.addEventListener('mousemove', mm);
    c.addEventListener('mousedown', md);
    c.addEventListener('mouseup', mu);
    c.addEventListener('wheel', wh, { passive: false });
    c.addEventListener('contextmenu', cm);
    c.addEventListener('blur', blur);
    window.addEventListener('keydown', kd);
    window.addEventListener('keyup', ku);
    return () => {
      c.removeEventListener('mousemove', mm);
      c.removeEventListener('mousedown', md);
      c.removeEventListener('mouseup', mu);
      c.removeEventListener('wheel', wh);
      c.removeEventListener('contextmenu', cm);
      c.removeEventListener('blur', blur);
      window.removeEventListener('keydown', kd);
      window.removeEventListener('keyup', ku);
    };
  }, [phase, send]);

  const changeMode = (m: Mode) => { setMode(m); send({ t: 'mode', mode: m }); if (m === 'control') canvas.current?.focus(); };
  const fullscreen = () => { if (document.fullscreenElement) void document.exitFullscreen(); else void document.documentElement.requestFullscreen().catch(() => undefined); };
  const endSession = () => { const sid = sidRef.current; if (sid) void api.endRemote(sid).catch(() => undefined); wsRef.current?.close(); setPhase('ended'); };

  const startFlow = async () => {
    if (!attested) {
      setAttesting(true);
      try {
        await api.attestGuardian();
        await me.reload();
      } catch (e) {
        toast('error', e instanceof ApiError ? e.message : 'Could not save the confirmation.');
        setAttesting(false);
        return;
      }
      setAttesting(false);
    }
    setGen((n) => n + 1);
    setPhase('starting');
  };

  if (me.loading || pc.loading) return <Loading label="Loading" />;

  const name = device ? device.name : 'this PC';
  const statusLabel = phase === 'live' ? 'Live' : phase === 'ended' ? 'Disconnected' : phase === 'error' ? 'Error' : phase === 'confirm' ? 'Not started' : 'Connecting…';

  return (
    <div className="rd">
      <header className="rd-bar">
        <div className="rd-title">
          <RdIcon d={SVG.pointer} size={16} />
          <strong>{name}</strong>
          <span className={`rd-status ${phase}`}><span className="rd-dot" />{statusLabel}</span>
          {phase === 'live' && <span className="rd-statline">{agent?.mode === 'h264' ? 'H.264' : 'Images'} · {stats.fps} fps{agent && agent.rtt > 0 ? ` · ${agent.rtt} ms` : ''}</span>}
        </div>
        <div className="rd-tools" role="toolbar" aria-label="Remote controls">
          <div className="rd-seg" role="group" aria-label="Input mode">
            <button type="button" className={mode === 'view' ? 'on' : ''} aria-pressed={mode === 'view'} onClick={() => changeMode('view')} disabled={phase !== 'live'}><RdIcon d={SVG.eye} size={15} /> View only</button>
            <button type="button" className={mode === 'control' ? 'on' : ''} aria-pressed={mode === 'control'} onClick={() => changeMode('control')} disabled={phase !== 'live'}><RdIcon d={SVG.hand} size={15} /> Take control</button>
          </div>
          <button type="button" className="btn btn-ghost" onClick={() => send({ t: 'cad' })} disabled={phase !== 'live' || mode !== 'control'} title="Send Ctrl+Alt+Del"><RdIcon d={SVG.keyboard} /> Ctrl+Alt+Del</button>
          <button type="button" className="btn btn-ghost" onClick={() => send({ t: 'refresh' })} disabled={phase !== 'live'} title="Refresh screen"><RdIcon d={SVG.refresh} /></button>
          <button type="button" className="btn btn-ghost" onClick={fullscreen} title="Full screen"><RdIcon d={SVG.expand} /> Full screen</button>
          <button type="button" className="btn btn-danger" onClick={endSession} disabled={phase === 'ended' || phase === 'confirm'}><RdIcon d={SVG.stop} /> End</button>
        </div>
      </header>

      <div className="rd-warn" role="note"><strong>{kidName ? kidName : 'Your child'} can see a banner on their screen</strong> while you are connected. The device always shows it; it cannot be turned off.</div>

      <div className="rd-main">
        <div className="rd-stage">
          <canvas ref={canvas} tabIndex={0} className={phase === 'live' ? '' : 'rd-hidden'} aria-label={`Screen of ${name}`} />
          {phase !== 'live' && (
            <div className="rd-overlay">
              {phase === 'confirm' ? (
                <div className="rd-card">
                  <h2>Remote desktop</h2>
                  <p className="muted">You are about to view{mode === 'control' ? ' and control' : ''} <strong>{name}</strong>.</p>
                  {!attested && (
                    <p className="rd-attest">By continuing you confirm that you are the parent or guardian of the people whose devices you manage, and that you have told them you can view their screen.</p>
                  )}
                  <p className="muted small">A banner stays on the device's screen the whole time you are connected.</p>
                  <div className="rd-card-actions">
                    <Link to={`/kids/${id}/pc`} className="btn btn-ghost">Cancel</Link>
                    <button type="button" className="btn btn-primary" onClick={startFlow} disabled={attesting}>{attesting ? 'Saving…' : attested ? 'Start session' : 'I confirm — start'}</button>
                  </div>
                </div>
              ) : phase === 'error' ? (
                <div className="rd-card">
                  <h2>Couldn't connect</h2>
                  <p className="muted">{error}</p>
                  <div className="rd-card-actions">
                    <Link to={`/kids/${id}/pc`} className="btn btn-ghost">Back</Link>
                    <button type="button" className="btn btn-primary" onClick={() => setGen((n) => n + 1)}>Try again</button>
                  </div>
                </div>
              ) : phase === 'ended' ? (
                <div className="rd-card">
                  <h2>Session ended</h2>
                  {error && <p className="muted">{error}</p>}
                  <div className="rd-card-actions">
                    <button type="button" className="btn btn-ghost" onClick={() => navigate(`/kids/${id}/pc`)}>Done</button>
                    <button type="button" className="btn btn-primary" onClick={() => setGen((n) => n + 1)}>Reconnect</button>
                  </div>
                </div>
              ) : (
                <div className="rd-card">
                  <span className="rd-spinner" />
                  <h2>Starting session…</h2>
                  <p className="muted">Waiting for {name} to start the helper.</p>
                </div>
              )}
            </div>
          )}
        </div>

        <aside className="rd-side" aria-label="Session details">
          <h2>Session</h2>
          <dl className="rd-dl">
            <dt>PC</dt><dd>{name}</dd>
            {kidName && <><dt>Child</dt><dd>{kidName}</dd></>}
            <dt>Mode</dt><dd>{mode === 'control' ? 'Controlling' : 'View only'}</dd>
            <dt>State</dt><dd>{statusLabel}</dd>
            {phase === 'live' && <><dt>Frame rate</dt><dd>{stats.fps} fps</dd><dt>Bandwidth</dt><dd>{stats.kbps >= 1000 ? (stats.kbps / 1000).toFixed(1) + ' Mbit/s' : stats.kbps + ' kbit/s'}</dd></>}
            {agent && agent.rtt > 0 && <><dt>Round trip</dt><dd>{agent.rtt} ms</dd></>}
          </dl>
          <p className="rd-side-note muted small">Frames come through the Family Screen Warden relay. The device shows a banner the whole time.</p>
        </aside>
      </div>
    </div>
  );
}
