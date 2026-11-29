import { useEffect, useId, useRef, useState } from 'react';
import type { FormEvent } from 'react';
import { Link } from 'react-router-dom';
import { useApp, useLoad } from '../app';
import type { Device, Kid, PcSetupCode, UnlockCode } from '../api/types';
import { STATUS_COLOR } from '../components/charts';
import { Confirm, ErrorBox, Loading } from '../components/ui';
import { timeAgo } from '../lib/format';
import { clockTime, megabytes, minutesLeft, pcStatusText, spacedCode, watchState, type PcGroup } from '../lib/pc';

/**
 * "Add a PC": download the installer, get a setup code, and the steps to do on the kids' PC.
 * The code is for the whole PC: the setup wizard there matches each kid to a Windows account.
 */
export function AddPc({ kids, devices, onClose, onCheck }: { kids: Kid[]; devices: Device[]; onClose: () => void; onCheck: () => Promise<void> }) {
  const { api, run } = useApp();
  const app = useLoad(() => api.windowsApp(), []);
  const [busy, setBusy] = useState(false);
  const [code, setCode] = useState<PcSetupCode | null>(null);
  const [now, setNow] = useState(() => Date.now());
  const known = useRef<Set<string>>(new Set(devices.map((d) => d.id)));

  useEffect(() => {
    if (!code) return;
    const t = window.setInterval(() => setNow(Date.now()), 1000);
    return () => window.clearInterval(t);
  }, [code]);

  async function getCode() {
    setBusy(true);
    known.current = new Set(devices.map((d) => d.id));
    let fresh: PcSetupCode | null = null;
    await run(async () => { fresh = await api.pcSetupCode(); });
    setNow(Date.now());
    setCode(fresh);
    setBusy(false);
  }

  if (!app.data) {
    return app.error ? <ErrorBox message={app.error} onRetry={() => void app.reload()} /> : <Loading label="Checking the Windows app" />;
  }
  const latest = app.data.latest;
  const added = code ? devices.filter((d) => d.platform === 'windows' && !known.current.has(d.id)) : [];
  const left = code ? minutesLeft(code.expiresAt, now) : 0;
  const expired = Boolean(code) && left <= 0;
  const kidNames = kids.map((k) => k.name);

  return (
    <div className="stack-lg">
      <section className="stack" aria-label="Download">
        <h3 className="step-title"><span className="step-num" aria-hidden="true">1</span>Download the app on the kids' PC</h3>
        {latest ? (
          <>
            <div className="row">
              <a className="btn btn-primary" href={app.data.download} download={app.data.fileName}>Download for Windows</a>
              <span className="small muted">Version {latest.version}, {megabytes(latest.size)}.</span>
            </div>
            <p className="small muted">
              Open this page on the kids' PC, or copy the file ({app.data.fileName}) over. The same file is at
              {' '}<a href="https://familyscreenwarden.com/setup#windows">familyscreenwarden.com/setup</a>.
            </p>
          </>
        ) : (
          <div className="banner banner-warn" role="status">
            <span className="grow">The app for Windows is not published on this server yet, so there is nothing to download. Publish it from GitHub (Actions, "Windows app", Run workflow with Publish ticked), then come back here.</span>
            <button type="button" className="btn btn-ghost" onClick={() => void app.reload()}>Check again</button>
          </div>
        )}
        <div className="banner banner-warn small">
          Windows SmartScreen will warn that it "protected your PC", because the installer is not code-signed yet. Choose "More info", then "Run anyway".
        </div>
      </section>

      <section className="stack" aria-label="Setup code">
        <h3 className="step-title"><span className="step-num" aria-hidden="true">2</span>Get a setup code</h3>
        {added.length > 0 ? (
          <div className="banner banner-info" role="status">
            <span className="grow">
              <strong>{added[0]?.name}</strong> is set up for {added.map((d) => d.kidName).join(' and ')}. Allow their apps under "PC and apps".
            </span>
            <button type="button" className="btn btn-primary" onClick={onClose}>Done</button>
          </div>
        ) : code ? (
          <div>
            <div className="small muted">Setup code for the kids' PC</div>
            <div className="code" aria-label={`Setup code: ${code.code.split('').join(' ')}`}>{spacedCode(code.code)}</div>
            <div className="small" role="status">
              {expired
                ? <span className="hint-error">This code has run out. Get a new one.</span>
                : <>Expires at {clockTime(new Date(code.expiresAt))}, in {left} min. One code sets up the whole PC, for every kid who uses it.</>}
            </div>
            <div className="row" style={{ marginTop: 10 }}>
              {latest && !expired && <a className="btn btn-ghost" href={code.link}>Download with this code filled in</a>}
              <button type="button" className="btn btn-ghost" disabled={busy} onClick={() => void getCode()}>{busy ? 'Getting a code…' : 'Get a new code'}</button>
              <button type="button" className="btn btn-ghost" onClick={() => void onCheck()}>Check for the PC now</button>
            </div>
          </div>
        ) : (
          <div className="row">
            <button type="button" className="btn btn-secondary" disabled={busy} onClick={() => void getCode()}>{busy ? 'Getting a code…' : 'Get a setup code'}</button>
            <span className="small muted">Good for 30 minutes.</span>
          </div>
        )}
      </section>

      <section className="stack" aria-label="On the PC">
        <h3 className="step-title"><span className="step-num" aria-hidden="true">3</span>On the kids' PC</h3>
        <ol className="steps">
          <li>Sign in to Windows as a grown-up with an administrator account, and run the installer as administrator: right-click {app.data.fileName}, then "Run as administrator".</li>
          <li>Type the setup code when the setup wizard asks for it. The server address is {window.location.host}.</li>
          <li>Match each kid ({kidNames.length ? kidNames.join(', ') : 'your kids'}) to their own Windows account. Each kid needs one standard Windows account, not an administrator account, and no two kids share one. The wizard can create an account for a kid.</li>
          <li>Finish the wizard and restart the PC. Each kid's account shows up on this page.</li>
        </ol>
        <p className="small muted">
          The wizard starts with "Only watch for the first day" switched on: nothing is closed or locked yet, and you see here what would have been.
          When the apps you allowed look right, press "Start the rules" on the PC's card.
        </p>
        <p className="small muted">iPhone, iPad, Mac and Chromebook are not supported.</p>
      </section>
    </div>
  );
}

/** One Windows PC on the Devices page: its name, and each kid's Windows account on it with the quick actions. */
export function PcCard({ group, kids, onChanged }: { group: PcGroup; kids: Kid[]; onChanged: () => Promise<void> }) {
  const { api, run } = useApp();
  const [renaming, setRenaming] = useState(false);
  const [name, setName] = useState(group.name);
  const [busy, setBusy] = useState(false);
  const nameId = useId();
  const first = group.accounts[0];
  const facts = ['Windows PC', first?.model, first?.osVersion, first?.appVersion ? `app ${first.appVersion}` : null].filter(Boolean);

  async function act(action: () => Promise<unknown>, okText: string): Promise<boolean> {
    setBusy(true);
    const ok = await run(action, okText);
    await onChanged();
    setBusy(false);
    return ok;
  }

  async function rename(e: FormEvent) {
    e.preventDefault();
    const clean = name.trim();
    if (!clean) return;
    if (clean === group.name) { setRenaming(false); return; }
    // The name belongs to the PC: every kid's place on it gets it.
    if (await act(() => Promise.all(group.accounts.map((d) => api.updateDevice(d.id, { name: clean }))), `Renamed to ${clean}.`)) setRenaming(false);
  }

  return (
    <section className="card" aria-label={group.name}>
      {renaming ? (
        <form className="stack" onSubmit={(e) => void rename(e)}>
          <div className="field">
            <label htmlFor={nameId}>PC name</label>
            <input id={nameId} className="input" value={name} maxLength={60} autoFocus autoComplete="off" onChange={(e) => setName(e.target.value)} />
          </div>
          <div className="row">
            <button type="submit" className="btn btn-primary" disabled={busy || !name.trim()}>{busy ? 'Saving…' : 'Save name'}</button>
            <button type="button" className="btn btn-ghost" onClick={() => { setName(group.name); setRenaming(false); }}>Cancel</button>
          </div>
        </form>
      ) : (
        <div className="row-between" style={{ alignItems: 'flex-start' }}>
          <div className="grow">
            <h2 style={{ fontSize: 18, fontWeight: 500, overflowWrap: 'anywhere' }}>{group.name}</h2>
            <div className="small muted">{facts.join(' · ')}</div>
          </div>
          <button type="button" className="btn btn-ghost" onClick={() => setRenaming(true)} aria-label={`Rename ${group.name}`}>Rename</button>
        </div>
      )}
      {group.accounts.map((d) => <PcAccount key={d.id} device={d} kids={kids} busy={busy} act={act} />)}
    </section>
  );
}

function PcAccount({ device, kids, busy, act }: {
  device: Device; kids: Kid[]; busy: boolean; act: (action: () => Promise<unknown>, okText: string) => Promise<boolean>;
}) {
  const { api } = useApp();
  const [confirm, setConfirm] = useState<'remove' | 'off' | null>(null);
  const kidSel = useId();
  const st = STATUS_COLOR[device.status];
  const watching = watchState(device) === 'watching';

  return (
    <div className="inset stack" role="group" aria-label={`${device.kidName} on ${device.name}`}>
      <div className="row-between" style={{ alignItems: 'flex-start' }}>
        <div className="grow">
          <div style={{ fontWeight: 500, overflowWrap: 'anywhere' }}>{device.kidName}</div>
          <div className="small muted" style={{ overflowWrap: 'anywhere' }}>
            {device.windowsUser ? <>Windows account: {device.windowsUser}</> : 'Paired with a one-kid code'}
          </div>
        </div>
        <span className="row small" style={{ gap: 6 }}>
          <span className="dot" style={{ background: st.dot }} aria-hidden="true" />{pcStatusText(device)}
        </span>
      </div>
      <div className="small muted">
        {device.status === 'off' ? `Last seen ${timeAgo(device.lastSeenAt)}` : `Online, seen ${timeAgo(device.lastSeenAt)}`}
        {' · '}{watching ? 'Only watching: nothing is closed' : 'Rules on'}
      </div>
      <div className="row-between">
        <label htmlFor={kidSel}>Follows the rules of</label>
        <select id={kidSel} className="select w-180" value={device.kidId} disabled={busy}
          onChange={(e) => {
            const target = kids.find((k) => k.id === e.target.value);
            if (target) void act(() => api.updateDevice(device.id, { kidId: target.id }), `${device.windowsUser ?? device.name} now follows ${target.name}'s rules.`);
          }}>
          {!kids.some((k) => k.id === device.kidId) && <option value={device.kidId}>{device.kidName}</option>}
          {kids.map((k) => <option key={k.id} value={k.id}>{k.name}</option>)}
        </select>
      </div>
      <div className="row">
        <Link to={`/kids/${device.kidId}/pc`} className="btn btn-ghost">PC rules and apps</Link>
        <button type="button" className="btn btn-ghost" disabled={busy}
          onClick={() => void act(() => api.watchOnly(device.id, !watching), watching ? 'The rules start within a minute.' : 'Only watching from the next check-in.')}>
          {watching ? 'Start the rules' : 'Only watch'}
        </button>
        {device.turningOff
          ? <button type="button" className="btn btn-ghost" disabled={busy} onClick={() => void act(() => api.turnOff(device.id, true), 'The PC stays on.')}>Do not turn off</button>
          : <button type="button" className="btn btn-ghost" disabled={busy || device.status === 'off'} onClick={() => setConfirm('off')}>Turn off</button>}
        <button type="button" className="btn btn-danger" disabled={busy} onClick={() => setConfirm('remove')} aria-label={`Remove ${device.kidName} from ${device.name}`}>Remove</button>
      </div>
      {device.canUnlock && <PcEmergencyCode device={device} />}
      <Confirm open={confirm === 'off'} title={`Turn off ${device.name}?`} confirmLabel="Turn off" busy={busy}
        body={`${device.kidName} sees a warning for 60 seconds, then the PC shuts down. Unsaved work in open programs can be lost.`}
        onCancel={() => setConfirm(null)}
        onConfirm={() => void act(() => api.turnOff(device.id), 'Turning off in about a minute.').then(() => setConfirm(null))} />
      <Confirm open={confirm === 'remove'} title={`Remove ${device.kidName} from ${device.name}?`} confirmLabel="Remove" danger busy={busy}
        body="This Windows account stops getting rule changes from this console and keeps its last rules. To take the app off the PC, uninstall it there as an administrator. To use the account again, run the setup wizard with a new code."
        onCancel={() => setConfirm(null)}
        onConfirm={() => void act(() => api.deleteDevice(device.id), `${device.kidName} was removed from ${device.name}.`).then(() => setConfirm(null))} />
    </div>
  );
}

/** An 8-digit code the PC checks by itself (also with no internet), for when a kid is locked out and you are not near. */
function PcEmergencyCode({ device }: { device: Device }) {
  const { api, run } = useApp();
  const [busy, setBusy] = useState(false);
  const [code, setCode] = useState<UnlockCode | null>(null);

  async function get() {
    setBusy(true);
    let fresh: UnlockCode | null = null;
    await run(async () => { fresh = await api.unlockCode(device.id); });
    setCode(fresh);
    setBusy(false);
  }

  if (code) {
    return (
      <div className="stack" role="status">
        <div className="small muted">Emergency code for {device.kidName} on {device.name}</div>
        <div className="code code-small" aria-label={`Emergency code: ${code.code.split('').join(' ')}`}>{code.code.slice(0, 4)} {code.code.slice(4)}</div>
        <div className="small">Typed on the PC's lock screen, it lifts the lock on that PC for 60 minutes. It works once, also without internet, and runs out in 24 hours.</div>
        <div><button type="button" className="btn btn-ghost" onClick={() => setCode(null)}>Hide</button></div>
      </div>
    );
  }
  return (
    <div>
      <button type="button" className="btn btn-ghost" disabled={busy} onClick={() => void get()} aria-label={`Emergency code for ${device.kidName} on ${device.name}`}>
        {busy ? 'Getting a code…' : 'Emergency code'}
      </button>
    </div>
  );
}
