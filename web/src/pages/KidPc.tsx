import { useEffect, useId, useRef, useState } from 'react';
import type { FormEvent } from 'react';
import { Link, useParams } from 'react-router-dom';
import { useApp, useLoad } from '../app';
import type { BrowseAnswer, Device, KidPc, PcApp, PcCatalogItem, PcFolder, PcRules } from '../api/types';
import { KidSections, KidTabs } from '../components/KidNav';
import { Card, Confirm, ErrorBox, Loading, PageHead, Switch } from '../components/ui';
import { formatMinutes, plural, possessive, timeAgo } from '../lib/format';
import { INSTALL_LABEL, childPath, folderSummary, folderViews, parentPath, pcStatusText, watchState, type FolderView } from '../lib/pc';
import { LookCard, type SaveFn } from './KidPhone';
import { LimitOptions, limitPatch, limitValue } from './Kids';

/** /kids/:id/pc: one kid's Windows PCs, what is switched off in their Windows account, and their PC apps in folders. */
export function KidPcPage() {
  const { id = '' } = useParams();
  const { api, run } = useApp();
  const detail = useLoad(() => api.kid(id), [id]);
  const kids = useLoad(() => api.kids(), [id]);
  const pc = useLoad(() => api.kidPc(id), [id], 15000);
  const [busy, setBusy] = useState<string | null>(null);

  const save: SaveFn = async (key, action, okText) => {
    setBusy(key);
    const ok = await run(action, okText);
    await pc.reload();
    setBusy(null);
    return ok;
  };

  const kid = detail.data?.kid;
  const p = pc.data;
  const error = detail.error ?? pc.error;

  if (!kid || !p) {
    return (
      <>
        <PageHead title="PC and apps" />
        {error ? (
          <>
            <ErrorBox message={error} onRetry={() => { void detail.reload(); void pc.reload(); }} />
            <p><Link to="/kids">Back to kids</Link></p>
          </>
        ) : <Loading label="Loading the PC settings" />}
      </>
    );
  }

  return (
    <>
      <PageHead title={`${possessive(kid.name)} PC and apps`}
        sub={p.pcs.length ? `Applies to ${kid.name} on ${[...new Set(p.pcs.map((d) => d.name))].join(', ')}` : `${kid.name} has no Windows PC yet. These settings apply as soon as you add one.`}>
        <KidTabs kids={kids.data?.kids ?? []} currentId={kid.id} section="pc" />
      </PageHead>
      <KidSections kidId={kid.id} current="pc" />

      {p.pcs.length === 0 && (
        <Card className="first-run">
          <p>{kid.name} is not set up on a Windows PC yet.</p>
          <div><Link to="/devices?add=1" className="btn btn-primary">Add a PC</Link></div>
        </Card>
      )}

      <div className="grid-300">
        {p.pcs.length > 0 && <PcsCard kidName={kid.name} pcs={p.pcs} busy={busy} save={save} />}
        <RulesCard key={JSON.stringify(p.rules)} kidId={kid.id} kidName={kid.name} rules={p.rules} busy={busy} save={save} />
        <LookCard kidId={kid.id} kidName={kid.name} look={p.look} busy={busy} save={save} where="on the launcher" title="Launcher colours" />
      </div>

      <AppsCard kidId={kid.id} kidName={kid.name} pc={p} busy={busy} save={save} />

      {(p.found.length > 0 || p.blocked.length > 0) && (
        <div className="grid-300">
          {p.blocked.length > 0 && <BlockedCard kidId={kid.id} kidName={kid.name} pc={p} busy={busy} save={save} />}
          {p.found.length > 0 && <FoundCard kidId={kid.id} kidName={kid.name} pc={p} busy={busy} save={save} />}
        </div>
      )}

      <div className="grid-300">
        <AddAppCard kidId={kid.id} kidName={kid.name} pcs={p.pcs} busy={busy} save={save} />
        <InstallCard kidName={kid.name} catalog={p.catalog} pcs={p.pcs} busy={busy} save={save} />
      </div>
    </>
  );
}

// ---------------------------------------------------------------- the PCs

function PcsCard({ kidName, pcs, busy, save }: { kidName: string; pcs: Device[]; busy: string | null; save: SaveFn }) {
  const { api } = useApp();
  const [off, setOff] = useState<Device | null>(null);
  return (
    <Card title={pcs.length === 1 ? 'The PC' : 'The PCs'} action={<Link to="/devices" className="small">All devices</Link>}>
      {pcs.map((d) => {
        const watching = watchState(d) === 'watching';
        const rowBusy = busy === `pc-${d.id}`;
        return (
          <div key={d.id} className="stack" style={{ gap: 6 }} role="group" aria-label={d.name}>
            <div className="row-between" style={{ alignItems: 'flex-start' }}>
              <div className="grow">
                <div style={{ fontSize: 15, fontWeight: 500, overflowWrap: 'anywhere' }}>{d.name}</div>
                <div className="tiny muted" style={{ overflowWrap: 'anywhere' }}>
                  {[d.windowsUser ? `Windows account: ${d.windowsUser}` : null, d.appVersion ? `app ${d.appVersion}` : null].filter(Boolean).join(' · ') || 'Windows PC'}
                </div>
              </div>
              <span className={`pill ${watching ? 'pill-warn' : 'pill-deep'}`}>{watching ? 'Only watching' : 'Rules on'}</span>
            </div>
            <div className="small muted">{pcStatusText(d)}{d.lastSeenAt ? `, seen ${timeAgo(d.lastSeenAt)}` : ''}</div>
            <div className="row">
              <button type="button" className="btn btn-ghost" disabled={rowBusy}
                onClick={() => void save(`pc-${d.id}`, () => api.watchOnly(d.id, !watching), watching ? 'The rules start within a minute.' : 'Only watching from the next check-in.')}>
                {watching ? 'Start the rules' : 'Only watch'}
              </button>
              {d.turningOff
                ? <button type="button" className="btn btn-ghost" disabled={rowBusy} onClick={() => void save(`pc-${d.id}`, () => api.turnOff(d.id, true), 'The PC stays on.')}>Do not turn off</button>
                : <button type="button" className="btn btn-ghost" disabled={rowBusy || d.status === 'off'} onClick={() => setOff(d)}>Turn off</button>}
              <Link to={`/kids/${d.kidId}/pc/remote/${d.id}`} className="btn btn-ghost">Remote desktop</Link>
            </div>
          </div>
        );
      })}
      <p className="tiny muted">
        Only watch: nothing is closed and the launcher stays off, but you still see what {kidName} uses. Good for the first days.
        Lock now, more time and bedtime are on the <Link to={`/kids/${pcs[0]?.kidId ?? ''}`}>Time, apps and websites</Link> page.
      </p>
      <Confirm open={off !== null} title={`Turn off ${off?.name ?? 'the PC'}?`} confirmLabel="Turn off" busy={busy !== null}
        body={`${kidName} sees a warning for 60 seconds, then the PC shuts down. Unsaved work in open programs can be lost.`}
        onCancel={() => setOff(null)}
        onConfirm={() => { if (off) void save(`pc-${off.id}`, () => api.turnOff(off.id), 'Turning off in about a minute.').then(() => setOff(null)); }} />
    </Card>
  );
}

// ---------------------------------------------------------------- lock-downs

const LOCKS: { key: keyof Omit<PcRules, 'launcher'>; label: string; help: string }[] = [
  { key: 'taskManager', label: 'Task Manager', help: 'Task Manager does not open.' },
  { key: 'settings', label: 'Windows Settings, Control Panel and Registry Editor', help: 'Windows settings stay as you set them.' },
  { key: 'store', label: 'Microsoft Store', help: 'The Store does not open.' },
  { key: 'commandLine', label: 'Command Prompt and PowerShell', help: 'No command line. Batch files that games start by themselves still run.' },
];

function RulesCard({ kidId, kidName, rules, busy, save }: { kidId: string; kidName: string; rules: PcRules; busy: string | null; save: SaveFn }) {
  const { api } = useApp();
  const saving = busy === 'pc-rules';
  const put = (next: PcRules, okText: string) => save('pc-rules', () => api.savePcRules(kidId, next), okText);
  return (
    <Card title="Windows lock-downs">
      <p className="small muted">What is switched off in {possessive(kidName)} Windows account. Your own account is not touched.</p>
      <div className="row-between" style={{ flexWrap: 'nowrap' }}>
        <div className="grow">
          <div>Launcher instead of the desktop</div>
          <div className="tiny muted">{kidName} sees the Family Screen Warden launcher with the allowed apps, not the Windows desktop.</div>
        </div>
        <Switch checked={rules.launcher} disabled={saving} label="Launcher instead of the desktop"
          onChange={(v) => void put({ ...rules, launcher: v }, v ? 'The launcher replaces the desktop.' : `${kidName} gets the normal Windows desktop. Only allowed apps still open.`)} />
      </div>
      {LOCKS.map((l) => (
        <div key={l.key} className="row-between" style={{ flexWrap: 'nowrap' }}>
          <div className="grow">
            <div>{l.label}</div>
            <div className="tiny muted">{l.help}</div>
          </div>
          <Switch checked={rules[l.key]} disabled={saving} label={`Block: ${l.label}`}
            onChange={(v) => void put({ ...rules, [l.key]: v }, `${l.label}: ${v ? 'blocked' : 'allowed'}.`)} />
        </div>
      ))}
      <p className="tiny muted">Changes reach the PC within a minute while it is on.</p>
    </Card>
  );
}

// ---------------------------------------------------------------- apps in folders

function AppsCard({ kidId, kidName, pc, busy, save }: { kidId: string; kidName: string; pc: KidPc; busy: string | null; save: SaveFn }) {
  const { api } = useApp();
  const [name, setName] = useState('');
  const [adding, setAdding] = useState(false);
  const nameId = useId();
  const views = folderViews(pc.folders, pc.apps);

  async function addFolder(e: FormEvent) {
    e.preventDefault();
    const clean = name.trim();
    if (!clean) return;
    if (await save('folder-new', () => api.createFolder(kidId, clean), `Folder "${clean}" added.`)) { setName(''); setAdding(false); }
  }

  return (
    <Card title="Apps on the PC" action={(
      <button type="button" className="btn btn-secondary" aria-expanded={adding} onClick={() => setAdding((v) => !v)}>New folder</button>
    )}>
      <p className="small muted">
        Only the apps switched on here open on the PC; everything else is closed. An app with a daily limit also counts toward {possessive(kidName)} time for the day.
        "Free" apps never count.
      </p>
      {adding && (
        <form className="row" onSubmit={(e) => void addFolder(e)}>
          <label htmlFor={nameId} className="sr-only">Folder name</label>
          <input id={nameId} className="input w-180" value={name} maxLength={40} autoFocus autoComplete="off" placeholder="Folder name" onChange={(e) => setName(e.target.value)} />
          <button type="submit" className="btn btn-primary" disabled={busy === 'folder-new' || !name.trim()}>Add folder</button>
        </form>
      )}
      {views.length === 0
        ? <p className="empty">No PC apps yet. Allow some from "Recently blocked" or "Found on the PC" below, or add one by name.</p>
        : views.map((v) => <FolderBlock key={v.folder.id} kidId={kidId} view={v} folders={pc.folders} busy={busy} save={save} />)}
    </Card>
  );
}

function FolderBlock({ kidId, view, folders, busy, save }: { kidId: string; view: FolderView; folders: PcFolder[]; busy: string | null; save: SaveFn }) {
  const { api } = useApp();
  const { folder, apps } = view;
  const [renaming, setRenaming] = useState(false);
  const [name, setName] = useState(folder.name);
  const [removing, setRemoving] = useState(false);
  const nameId = useId();
  const key = `folder-${folder.id}`;
  const allOn = apps.length > 0 && view.allowed === apps.length;

  async function rename(e: FormEvent) {
    e.preventDefault();
    const clean = name.trim();
    if (!clean || clean === folder.name) { setRenaming(false); return; }
    if (await save(key, () => api.renameFolder(folder.id, clean), `Folder renamed to "${clean}".`)) setRenaming(false);
  }

  return (
    <details className="folder" open={!folder.hidden}>
      <summary>
        <span className="folder-name">{folder.name}</span>
        <span className="small muted">{folderSummary(view)}</span>
      </summary>
      <div className="stack">
        {folder.hidden && <p className="small muted">Windows' own admin tools. They stay off the launcher and are switched off when moved here.</p>}
        <div className="row">
          {apps.length > 0 && !folder.hidden && (
            <button type="button" className="btn btn-ghost" disabled={busy === key}
              onClick={() => void save(key, () => api.allowFolder(kidId, folder.id, !allOn), allOn ? `Everything in ${folder.name} is blocked.` : `Everything in ${folder.name} is allowed.`)}>
              {allOn ? 'Block all' : 'Allow all'}
            </button>
          )}
          {folder.own && !renaming && <button type="button" className="btn btn-ghost" onClick={() => setRenaming(true)} aria-label={`Rename folder ${folder.name}`}>Rename</button>}
          {folder.own && !renaming && <button type="button" className="btn btn-danger" onClick={() => setRemoving(true)} aria-label={`Remove folder ${folder.name}`}>Remove folder</button>}
        </div>
        {renaming && (
          <form className="row" onSubmit={(e) => void rename(e)}>
            <label htmlFor={nameId} className="sr-only">Folder name</label>
            <input id={nameId} className="input w-180" value={name} maxLength={40} autoFocus autoComplete="off" onChange={(e) => setName(e.target.value)} />
            <button type="submit" className="btn btn-primary" disabled={busy === key || !name.trim()}>Save</button>
            <button type="button" className="btn btn-ghost" onClick={() => { setName(folder.name); setRenaming(false); }}>Cancel</button>
          </form>
        )}
        {apps.length === 0 ? <p className="empty">Empty. Move apps here with "Folder" on an app.</p> : (
          <ul className="plain-list app-list" aria-label={`Apps in ${folder.name}`}>
            {apps.map((a) => <AppRow key={a.id} kidId={kidId} app={a} folder={folder} folders={folders} busy={busy} save={save} />)}
          </ul>
        )}
      </div>
      <Confirm open={removing} title={`Remove the folder ${folder.name}?`} confirmLabel="Remove folder" danger busy={busy === key}
        body="The apps in it are kept. They go back to the folder of their kind."
        onCancel={() => setRemoving(false)}
        onConfirm={() => void save(key, () => api.deleteFolder(folder.id), `Folder "${folder.name}" removed.`).then(() => setRemoving(false))} />
    </details>
  );
}

function AppRow({ kidId, app, folder, folders, busy, save }: { kidId: string; app: PcApp; folder: PcFolder; folders: PcFolder[]; busy: string | null; save: SaveFn }) {
  const { api } = useApp();
  const [removing, setRemoving] = useState(false);
  const ids = { limit: useId(), folder: useId() };
  const key = `app-${app.id}`;
  const rowBusy = busy === key;
  const used = app.usedMinutes > 0 ? `${formatMinutes(app.usedMinutes)} today` : null;

  return (
    <li className="app-row">
      <div className="app-main">
        <div style={{ overflowWrap: 'anywhere', fontWeight: 500 }}>{app.name}</div>
        <div className="tiny muted" style={{ overflowWrap: 'anywhere' }}>{[app.exes.join(', '), used].filter(Boolean).join(' · ')}</div>
      </div>
      <Switch checked={app.allowed} disabled={rowBusy} label={`Allow ${app.name}`}
        onChange={(v) => void save(key, () => api.updateApp(app.id, { allowed: v }), `${app.name}: ${v ? 'allowed' : 'blocked'}.`)} />
      <div className="app-controls">
        <span>
          <label htmlFor={ids.limit} className="sr-only">Daily limit for {app.name}</label>
          <select id={ids.limit} className="select w-180" value={limitValue(app)} disabled={rowBusy || !app.allowed}
            onChange={(e) => void save(key, () => api.updateApp(app.id, limitPatch(e.target.value)), `${app.name}: limit changed.`)}>
            <LimitOptions current={app.limitMinutes} />
          </select>
        </span>
        <span>
          <label htmlFor={ids.folder} className="sr-only">Folder for {app.name}</label>
          <select id={ids.folder} className="select w-180" value={folder.id} disabled={rowBusy}
            onChange={(e) => {
              const to = folders.find((f) => f.id === e.target.value);
              if (to) void save(key, () => api.movePcApps(kidId, [app.id], to.id), `${app.name} moved to ${to.name}.`);
            }}>
            {folders.map((f) => <option key={f.id} value={f.id}>Folder: {f.name}</option>)}
          </select>
        </span>
        <button type="button" className="btn btn-ghost" disabled={rowBusy} onClick={() => setRemoving(true)} aria-label={`Remove ${app.name} from the list`}>Remove</button>
      </div>
      <Confirm open={removing} title={`Remove ${app.name}?`} confirmLabel="Remove" danger busy={rowBusy}
        body="It leaves the list and is blocked on the PC, like any program that is not listed. Its time on earlier days stays in the reports."
        onCancel={() => setRemoving(false)}
        onConfirm={() => void save(key, () => api.deleteApp(app.id), `${app.name} was removed.`).then(() => setRemoving(false))} />
    </li>
  );
}

// ---------------------------------------------------------------- what the PC closed and what it found

function BlockedCard({ kidId, kidName, pc, busy, save }: { kidId: string; kidName: string; pc: KidPc; busy: string | null; save: SaveFn }) {
  const { api } = useApp();
  return (
    <Card title="Recently blocked">
      <p className="small muted">Programs the PC closed because they are not allowed for {kidName}.</p>
      <ul className="plain-list" aria-label="Recently blocked programs">
        {pc.blocked.map((b) => (
          <li key={b.exe} className="setting-row">
            <div className="grow" style={{ minWidth: 0 }}>
              <div style={{ overflowWrap: 'anywhere' }}>{b.name}</div>
              <div className="tiny muted" style={{ overflowWrap: 'anywhere' }}>{b.exe}{b.at ? ` · ${timeAgo(b.at)}` : ''} · {b.deviceName}</div>
            </div>
            <button type="button" className="btn btn-ghost" disabled={busy === `add-${b.exe}`} aria-label={`Allow ${b.name}`}
              onClick={() => void save(`add-${b.exe}`, () => api.addPcApp(kidId, { name: b.name, exe: b.exe, category: b.category === 'system' ? 'other' : b.category }), `${b.name} is allowed for ${kidName}.`)}>
              Allow
            </button>
          </li>
        ))}
      </ul>
    </Card>
  );
}

function FoundCard({ kidId, kidName, pc, busy, save }: { kidId: string; kidName: string; pc: KidPc; busy: string | null; save: SaveFn }) {
  const { api } = useApp();
  const [all, setAll] = useState(false);
  const suggested = pc.found.filter((f) => f.action === 'allow');
  const shown = all ? pc.found : suggested.slice(0, 12);
  const rest = pc.found.length - shown.length;
  return (
    <Card title="Found on the PC">
      <p className="small muted">Programs installed on the PC that are not in {possessive(kidName)} list. Nothing is allowed until you allow it.</p>
      {shown.length === 0 ? <p className="empty">Nothing that looks like a game, a browser or a school tool.</p> : (
        <ul className="plain-list" aria-label="Programs found on the PC">
          {shown.map((f) => (
            <li key={f.identifier} className="setting-row">
              <div className="grow" style={{ minWidth: 0 }}>
                <div style={{ overflowWrap: 'anywhere' }}>{f.name}</div>
                <div className="tiny muted" style={{ overflowWrap: 'anywhere' }}>{f.reason}</div>
              </div>
              <button type="button" className="btn btn-ghost" disabled={busy === `add-${f.identifier}`} aria-label={`Allow ${f.name}`}
                onClick={() => void save(`add-${f.identifier}`, () => api.addPcApp(kidId, { name: f.name, exe: f.exe, category: f.category === 'system' ? 'other' : f.category }), `${f.name} is allowed for ${kidName}.`)}>
                Allow
              </button>
            </li>
          ))}
        </ul>
      )}
      {(rest > 0 || all) && (
        <div>
          <button type="button" className="btn btn-ghost" aria-expanded={all} onClick={() => setAll((v) => !v)}>
            {all ? 'Show only the suggestions' : `Show ${plural(rest, 'more program', 'more programs')}`}
          </button>
        </div>
      )}
    </Card>
  );
}

// ---------------------------------------------------------------- add an app by name, or from the PC's folders

function AddAppCard({ kidId, kidName, pcs, busy, save }: { kidId: string; kidName: string; pcs: Device[]; busy: string | null; save: SaveFn }) {
  const { api } = useApp();
  const [name, setName] = useState('');
  const [exe, setExe] = useState('');
  const ids = { name: useId(), exe: useId() };

  async function add(e: FormEvent) {
    e.preventDefault();
    const clean = name.trim();
    if (!clean) return;
    if (await save('add-by-name', () => api.addPcApp(kidId, { name: clean, exe: exe.trim() || null }), `${clean} is allowed for ${kidName}.`)) { setName(''); setExe(''); }
  }

  return (
    <Card title="Add an app">
      <form className="stack" onSubmit={(e) => void add(e)}>
        <div className="form-grid">
          <div className="field">
            <label htmlFor={ids.name}>Name</label>
            <input id={ids.name} className="input" value={name} maxLength={80} autoComplete="off" placeholder="Minecraft" onChange={(e) => setName(e.target.value)} />
          </div>
          <div className="field">
            <label htmlFor={ids.exe}>Program name (optional)</label>
            <input id={ids.exe} className="input" value={exe} maxLength={120} autoComplete="off" autoCapitalize="none" spellCheck={false} placeholder="minecraft.exe" onChange={(e) => setExe(e.target.value)} />
          </div>
        </div>
        <div><button type="submit" className="btn btn-secondary" disabled={busy === 'add-by-name' || !name.trim()}>Allow this app</button></div>
        <p className="tiny muted">Without a program name the PC goes by the app's name, which works for most games. If the app still gets closed, allow it from "Recently blocked".</p>
      </form>
      {pcs.length > 0 && <Browse kidId={kidId} kidName={kidName} pcs={pcs} save={save} />}
    </Card>
  );
}

/** Looks through a PC's folders, one folder at a time: the PC lists a folder at its next check-in (a few seconds). */
function Browse({ kidId, kidName, pcs, save }: { kidId: string; kidName: string; pcs: Device[]; save: SaveFn }) {
  const { api, run } = useApp();
  const [pcId, setPcId] = useState(pcs[0]?.id ?? '');
  const [open, setOpen] = useState(false);
  const [answer, setAnswer] = useState<Extract<BrowseAnswer, { waiting: false }> | null>(null);
  const [waiting, setWaiting] = useState(false);
  const [slow, setSlow] = useState(false);
  const ask = useRef(0);
  const sel = useId();
  useEffect(() => () => { ask.current++; }, []);

  async function list(path: string) {
    const mine = ++ask.current;
    setWaiting(true);
    setSlow(false);
    let reqId = '';
    const ok = await run(async () => { reqId = (await api.browsePc(pcId, path)).id; });
    if (!ok || mine !== ask.current) { if (mine === ask.current) setWaiting(false); return; }
    // The PC answers at its next check-in: every 2 seconds while a parent is looking.
    for (let i = 0; i < 45 && mine === ask.current; i++) {
      await new Promise((r) => window.setTimeout(r, 1500));
      if (mine !== ask.current) return;
      try {
        const got = await api.browseAnswer(pcId, reqId);
        if (!got.waiting) { setAnswer(got); setWaiting(false); return; }
      } catch { break; }
      if (i === 8) setSlow(true);
    }
    if (mine === ask.current) { setWaiting(false); setSlow(true); }
  }

  if (!open) {
    return (
      <div className="stack" style={{ borderTop: '1px solid var(--line)', paddingTop: 12 }}>
        <p className="small muted">Or pick the program from the PC itself. The PC must be on.</p>
        <div className="row">
          {pcs.length > 1 && (
            <>
              <label htmlFor={sel} className="sr-only">Which PC</label>
              <select id={sel} className="select w-180" value={pcId} onChange={(e) => setPcId(e.target.value)}>
                {pcs.map((d) => <option key={d.id} value={d.id}>{d.name}</option>)}
              </select>
            </>
          )}
          <button type="button" className="btn btn-ghost" onClick={() => { setOpen(true); void list(''); }}>Look through the PC's folders</button>
        </div>
      </div>
    );
  }

  const path = answer?.path ?? '';
  return (
    <div className="stack" style={{ borderTop: '1px solid var(--line)', paddingTop: 12 }}>
      <div className="row-between">
        <div className="small" style={{ overflowWrap: 'anywhere' }} role="status">{waiting ? 'Asking the PC…' : path ? path : 'Drives of the PC'}</div>
        <div className="row">
          {path && <button type="button" className="btn btn-ghost" disabled={waiting} onClick={() => void list(parentPath(path))}>Up</button>}
          <button type="button" className="btn btn-ghost" onClick={() => { ask.current++; setOpen(false); setAnswer(null); setWaiting(false); }}>Close</button>
        </div>
      </div>
      {slow && waiting && <p className="small muted">Still waiting. The PC answers when it is on and {kidName} is signed in or the app is running.</p>}
      {slow && !waiting && !answer && <div className="banner banner-warn small">The PC did not answer. It may be off. Try again when it is on.</div>}
      {answer?.error && <div className="banner banner-warn small">{answer.error}</div>}
      {answer && !answer.error && answer.entries.length === 0 && <p className="empty">Nothing to show in this folder.</p>}
      {answer && answer.entries.length > 0 && (
        <ul className="plain-list browse-list" aria-label="Folders and programs">
          {answer.entries.map((e) => (
            <li key={`${e.kind}-${e.name}`} className="setting-row">
              <div className="grow" style={{ minWidth: 0 }}>
                <div style={{ overflowWrap: 'anywhere' }}>{e.kind === 'exe' ? (e.label || e.name) : (e.label || e.name)}</div>
                <div className="tiny muted" style={{ overflowWrap: 'anywhere' }}>{e.kind === 'exe' ? `Program: ${e.name}` : e.kind === 'drive' ? 'Drive' : 'Folder'}</div>
              </div>
              {e.kind === 'exe' ? (
                <button type="button" className="btn btn-ghost" disabled={waiting} aria-label={`Allow ${e.label || e.name}`}
                  onClick={() => void save(`add-${e.name}`, () => api.addPcApp(kidId, { name: (e.label || e.name.replace(/\.exe$/i, '')).slice(0, 80), exe: e.name }), `${e.label || e.name} is allowed for ${kidName}.`)}>
                  Allow
                </button>
              ) : (
                <button type="button" className="btn btn-ghost" disabled={waiting} aria-label={`Open ${e.label || e.name}`} onClick={() => void list(childPath(path, e.name, e.kind))}>Open</button>
              )}
            </li>
          ))}
        </ul>
      )}
    </div>
  );
}

// ---------------------------------------------------------------- programs the PC can install by itself

function InstallCard({ kidName, catalog, pcs, busy, save }: { kidName: string; catalog: PcCatalogItem[]; pcs: Device[]; busy: string | null; save: SaveFn }) {
  const { api } = useApp();
  return (
    <Card title="Install a program">
      <p className="small muted">
        The PC installs these by itself with Windows' own package manager (winget) and allows them for {kidName}. Only the programs in this list can be installed from here.
      </p>
      {pcs.length === 0 && <p className="empty">Add a PC first.</p>}
      <ul className="plain-list" aria-label="Programs that can be installed">
        {catalog.map((c) => (
          <li key={c.id} className="install-row">
            <div className="grow" style={{ minWidth: 0 }}>
              <div style={{ overflowWrap: 'anywhere' }}>{c.name} <span className="tiny muted">by {c.by}</span></div>
              <div className="tiny muted" style={{ overflowWrap: 'anywhere' }}>{c.about} winget id: {c.wingetId}</div>
            </div>
            <div className="stack" style={{ gap: 6, alignItems: 'flex-end' }}>
              {pcs.map((d) => {
                const on = c.on.find((x) => x.deviceId === d.id);
                const label = on?.status ? INSTALL_LABEL[on.status] : null;
                const key = `install-${c.id}-${d.id}`;
                const going = on?.status === 'waiting' || on?.status === 'installing';
                return (
                  <div key={d.id} className="row" style={{ gap: 8, justifyContent: 'flex-end' }}>
                    {label && <span className={`pill ${label.cls}`} title={on?.message ?? undefined}>{label.text}{pcs.length > 1 ? ` on ${d.name}` : ''}</span>}
                    {on?.status !== 'done' && (
                      <button type="button" className="btn btn-ghost" disabled={busy === key || going} aria-label={`Install ${c.name} on ${d.name}`}
                        onClick={() => void save(key, () => api.installOnPc(d.id, c.id), `${c.name} will be installed on ${d.name} when the PC is on.`)}>
                        {pcs.length > 1 ? `Install on ${d.name}` : on?.status === 'failed' ? 'Try again' : 'Install'}
                      </button>
                    )}
                  </div>
                );
              })}
            </div>
          </li>
        ))}
      </ul>
    </Card>
  );
}
