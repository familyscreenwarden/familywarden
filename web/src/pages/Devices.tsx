import { useId, useState } from 'react';
import type { FormEvent } from 'react';
import { Link, useSearchParams } from 'react-router-dom';
import { useApp, useLoad } from '../app';
import type { Device, Kid, Platform } from '../api/types';
import { STATUS_COLOR } from '../components/charts';
import { Card, Confirm, ErrorBox, Loading, PageHead, StaleNote } from '../components/ui';
import { timeAgo } from '../lib/format';
import { groupPcs } from '../lib/pc';
import { AddPc, PcCard } from './PcSetup';
import { EmergencyCode, PhoneApps, PhoneSetup } from './PhoneSetup';

const PLATFORM: Record<Platform, string> = { windows: 'Windows PC', android: 'Android phone' };

export function DevicesPage() {
  const { api } = useApp();
  const [params, setParams] = useSearchParams();
  const adding = params.get('add') === '1' || params.get('add') === 'phone';
  const addingPhone = params.get('add') === 'phone';
  const devices = useLoad(() => api.devices(), [], adding ? 10000 : 30000);
  const kids = useLoad(() => api.kids(), []);
  const list = devices.data?.devices;
  const kidList = kids.data?.kids;
  const error = devices.error ?? kids.error;

  const setAdding = (on: boolean | 'phone') => setParams(on ? { add: on === 'phone' ? 'phone' : '1' } : {}, { replace: true });

  return (
    <>
      <PageHead title="Devices" sub="Windows PCs and Android phones. A phone follows the rules of one kid; on a PC each kid has their own Windows account.">
        {kidList && kidList.length > 0 && !adding && (
          <>
            <button type="button" className="btn btn-secondary" onClick={() => setAdding('phone')}>Add a phone</button>
            <button type="button" className="btn btn-ghost" onClick={() => setAdding(true)}>Add a PC</button>
          </>
        )}
      </PageHead>

      {(!list || !kidList) && (error
        ? <ErrorBox message={error} onRetry={() => { void devices.reload(); void kids.reload(); }} />
        : <Loading label="Loading devices" />)}

      {list && kidList && (
        <>
          {devices.error && <StaleNote message={devices.error} />}
          {kidList.length === 0 ? (
            <Card className="first-run">
              <p>Add a kid first. Then you can pair their PC or phone.</p>
              <div><Link to="/kids/new" className="btn btn-primary">Add a kid</Link></div>
            </Card>
          ) : (
            <>
              {adding && <AddDevice key={addingPhone ? 'phone' : 'pc'} start={addingPhone ? 'android' : 'windows'} kids={kidList} devices={list} onClose={() => setAdding(false)} onPaired={devices.reload} />}
              {list.length === 0 && !adding && (
                <Card className="first-run">
                  <p style={{ fontSize: 16 }}>No devices yet.</p>
                  <p className="muted">Set up an Android phone with a QR code, or a Windows PC with the app for Windows and a setup code from this console. iPhone, iPad, Mac and Chromebook are not supported.</p>
                  <div className="row">
                    <button type="button" className="btn btn-primary" onClick={() => setAdding('phone')}>Add a phone</button>
                    <button type="button" className="btn btn-ghost" onClick={() => setAdding(true)}>Add a PC</button>
                  </div>
                </Card>
              )}
              {list.length > 0 && (
                <div className="grid-300">
                  {groupPcs(list).map((g) => <PcCard key={g.key} group={g} kids={kidList} onChanged={devices.reload} />)}
                  {list.filter((d) => d.platform !== 'windows').map((d) => <DeviceCard key={d.id} device={d} kids={kidList} onChanged={devices.reload} />)}
                </div>
              )}
              <PhoneApps kids={kidList} devices={list} />
            </>
          )}
        </>
      )}
    </>
  );
}

function DeviceCard({ device, kids, onChanged }: { device: Device; kids: Kid[]; onChanged: () => Promise<void> }) {
  const { api, run } = useApp();
  const [renaming, setRenaming] = useState(false);
  const [name, setName] = useState(device.name);
  const [busy, setBusy] = useState(false);
  const [confirm, setConfirm] = useState(false);
  const nameId = useId(), kidId = useId();
  const st = STATUS_COLOR[device.status];
  const facts = [PLATFORM[device.platform], device.model, device.osVersion, device.appVersion ? `app ${device.appVersion}` : null].filter(Boolean);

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
    if (clean === device.name) { setRenaming(false); return; }
    if (await act(() => api.updateDevice(device.id, { name: clean }), `Renamed to ${clean}.`)) setRenaming(false);
  }

  return (
    <section className="card" aria-label={device.name}>
      {renaming ? (
        <form className="stack" onSubmit={(e) => void rename(e)}>
          <div className="field">
            <label htmlFor={nameId}>Device name</label>
            <input id={nameId} className="input" value={name} maxLength={60} autoFocus autoComplete="off" onChange={(e) => setName(e.target.value)} />
          </div>
          <div className="row">
            <button type="submit" className="btn btn-primary" disabled={busy || !name.trim()}>{busy ? 'Saving…' : 'Save name'}</button>
            <button type="button" className="btn btn-ghost" onClick={() => { setName(device.name); setRenaming(false); }}>Cancel</button>
          </div>
        </form>
      ) : (
        <div className="row-between" style={{ alignItems: 'flex-start' }}>
          <div className="grow">
            <h2 style={{ fontSize: 18, fontWeight: 500, overflowWrap: 'anywhere' }}>{device.name}</h2>
            <div className="small muted">{facts.join(' · ')}</div>
          </div>
          <span className="row small" style={{ gap: 6 }}>
            <span className="dot" style={{ background: st.dot }} aria-hidden="true" />{st.label}
          </span>
        </div>
      )}
      <div className="small muted">
        {device.status === 'off' ? `Last seen ${timeAgo(device.lastSeenAt)}` : `Online, seen ${timeAgo(device.lastSeenAt)}`}
      </div>
      <div className="row-between">
        <label htmlFor={kidId}>Follows the rules of</label>
        <select id={kidId} className="select w-180" value={device.kidId} disabled={busy}
          onChange={(e) => {
            const target = kids.find((k) => k.id === e.target.value);
            if (target) void act(() => api.updateDevice(device.id, { kidId: target.id }), `${device.name} now follows ${target.name}'s rules.`);
          }}>
          {!kids.some((k) => k.id === device.kidId) && <option value={device.kidId}>{device.kidName}</option>}
          {kids.map((k) => <option key={k.id} value={k.id}>{k.name}</option>)}
        </select>
      </div>
      {!renaming && (
        <div className="row">
          <button type="button" className="btn btn-ghost" onClick={() => setRenaming(true)} aria-label={`Rename ${device.name}`}>Rename</button>
          <button type="button" className="btn btn-danger" onClick={() => setConfirm(true)} aria-label={`Remove ${device.name}`}>Remove</button>
          {device.platform === 'android' && <Link to={`/kids/${device.kidId}/phone`} className="btn btn-ghost">Phone rules</Link>}
          {device.platform === 'windows' && <Link to={`/kids/${device.kidId}/pc/remote/${device.id}`} className="btn btn-ghost">Remote desktop</Link>}
        </div>
      )}
      {!renaming && device.platform === 'android' && <EmergencyCode device={device} />}
      <Confirm open={confirm} title={`Remove ${device.name}?`} confirmLabel="Remove device" danger busy={busy}
        body="The device is unpaired from your family and stops getting rule changes from this console. To use it again you need to pair it with a new code."
        onCancel={() => setConfirm(false)}
        onConfirm={() => void act(() => api.deleteDevice(device.id), `${device.name} was removed.`).then(() => setConfirm(false))} />
    </section>
  );
}

function AddDevice({ kids, devices, onClose, onPaired, start }: {
  kids: Kid[]; devices: Device[]; onClose: () => void; onPaired: () => Promise<void>; start: Platform;
}) {
  const [kidId, setKidId] = useState(kids[kids.length - 1]?.id ?? '');
  return (
    <Card title={start === 'android' ? 'Add a phone' : 'Add a PC'} action={<button type="button" className="btn btn-ghost" onClick={onClose}>Close</button>}>
      {start === 'android'
        ? <PhoneSetup kids={kids} kidId={kidId} onKid={setKidId} devices={devices} onClose={onClose} onCheck={onPaired} />
        : <AddPc kids={kids} devices={devices} onClose={onClose} onCheck={onPaired} />}
    </Card>
  );
}
