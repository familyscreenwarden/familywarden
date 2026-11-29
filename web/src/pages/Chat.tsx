import { useEffect, useId, useMemo, useRef, useState } from 'react';
import type { FormEvent } from 'react';
import { useApp, useLoad } from '../app';
import { useShell } from '../components/Layout';
import type { ChatMessage, ChatThread } from '../api/types';
import { Card, Confirm, ErrorBox, ICON, Icon, Loading, PageHead, StaleNote } from '../components/ui';
import { safeColor } from '../lib/color';
import { timeAgo } from '../lib/format';

/** The key used in the API and in localStorage for a thread: 'family', or a kid id for a private thread. */
const threadKey = (t: ChatThread): string => t.kidId ?? 'family';
const READ_KEY = 'fsw.chat.lastRead';

function readMap(): Record<string, string> {
  try { return JSON.parse(localStorage.getItem(READ_KEY) ?? '{}') as Record<string, string>; } catch { return {}; }
}
function writeRead(key: string, at: string): void {
  try {
    const m = readMap();
    m[key] = at;
    localStorage.setItem(READ_KEY, JSON.stringify(m));
  } catch { /* storage unavailable: unread badges just won't persist */ }
}

/**
 * Family chat: the conversation list (the family thread and one private thread per kid), the open conversation with
 * sender names, and the composer. Parents can read and post to every thread. Unread badges come from a per-thread
 * last-read timestamp kept in localStorage (no server state).
 */
export function ChatPage() {
  const { api, run } = useApp();
  const { account } = useShell();
  const threads = useLoad(() => api.chatThreads(), [], 10000);
  const [active, setActive] = useState<string>('family');
  const chat = useLoad(() => api.chat(active), [active], 10000);
  const [text, setText] = useState('');
  const [busy, setBusy] = useState(false);
  const [removing, setRemoving] = useState<ChatMessage | null>(null);
  // Bumped whenever we mark a thread read, so the unread badges recompute without another server call.
  const [readTick, setReadTick] = useState(0);
  const input = useId();
  const end = useRef<HTMLLIElement>(null);
  const list = chat.data?.messages;
  const max = chat.data?.maxLength ?? 300;
  const lastId = list?.[list.length - 1]?.id;
  const parentName = account.parentName?.trim() || 'Parent';

  const rows = threads.data?.threads ?? [];
  const activeThread = rows.find((t) => threadKey(t) === active);
  // Newest-activity first; threads with no messages yet fall to the bottom (the family thread stays available).
  const ordered = useMemo(
    () => [...rows].sort((a, b) => (b.lastAt ? Date.parse(b.lastAt) : 0) - (a.lastAt ? Date.parse(a.lastAt) : 0)),
    [rows],
  );

  // Mark the open thread read whenever its newest message changes while it is open.
  useEffect(() => {
    if (!list) return;
    const newestAt = list[list.length - 1]?.at ?? activeThread?.lastAt ?? null;
    if (newestAt) { writeRead(active, newestAt); setReadTick((n) => n + 1); }
    end.current?.scrollIntoView({ block: 'nearest' });
  }, [lastId, active]); // eslint-disable-line react-hooks/exhaustive-deps

  const reads = useMemo(() => readMap(), [readTick, active]);
  const unread = (t: ChatThread): boolean => {
    const key = threadKey(t);
    if (key === active || !t.lastAt) return false;
    const seen = reads[key];
    return !seen || Date.parse(t.lastAt) > Date.parse(seen);
  };

  async function send(e: FormEvent) {
    e.preventDefault();
    const clean = text.trim();
    if (!clean) return;
    setBusy(true);
    if (await run(() => api.sendChat(clean, active))) setText('');
    await chat.reload();
    await threads.reload();
    setBusy(false);
  }

  const title = activeThread ? (activeThread.kidId ? `${activeThread.name} (private)` : 'Family chat') : 'Family chat';

  return (
    <>
      <PageHead title="Family chat" sub="The family thread everyone sees, and a private thread with each kid. Your kids read and write from the home screen of their device." />
      {!threads.data && (threads.error ? <ErrorBox message={threads.error} onRetry={() => void threads.reload()} /> : <Loading label="Loading your chats" />)}
      {threads.data && (
        <div className="chat-layout">
          <Card title="Conversations" className="chat-threads">
            {threads.error && <StaleNote message={threads.error} />}
            <ul className="thread-list" aria-label="Conversations">
              {ordered.map((t) => {
                const key = threadKey(t);
                return (
                  <li key={key}>
                    <button type="button" className={`thread-row ${key === active ? 'on' : ''}`} aria-current={key === active} onClick={() => setActive(key)}>
                      <span className="dot" style={{ background: t.kidId ? safeColor(t.color ?? '#8e9ac0') : '#4f61b8' }} aria-hidden="true" />
                      <span className="thread-text">
                        <span className="thread-name">{t.kidId ? t.name : 'Family chat'}</span>
                        <span className="tiny muted thread-peek">{t.lastText ? t.lastText.slice(0, 48) : 'No messages yet'}</span>
                      </span>
                      {unread(t) && <span className="thread-badge" aria-label="New messages">New</span>}
                    </button>
                  </li>
                );
              })}
            </ul>
          </Card>

          <Card title={title} className="chat-open">
            {!list && (chat.error ? <ErrorBox message={chat.error} onRetry={() => void chat.reload()} /> : <Loading label="Loading the chat" />)}
            {list && (
              <>
                {chat.error && <StaleNote message={chat.error} />}
                {list.length === 0
                  ? <p className="empty">{activeThread?.kidId ? `No messages yet. Write privately to ${activeThread.name}.` : 'No messages yet. Say hello: your kids see it on their home screen.'}</p>
                  : (
                    <ol className="bubbles chat-box" aria-label={`${title} messages`} tabIndex={0}>
                      {list.map((m, i) => (
                        <li key={m.id} ref={i === list.length - 1 ? end : undefined} className={`bubble ${m.kidId ? 'in' : 'out'}`}>
                          <div className="chat-meta">
                            <span className="tiny muted">
                              {m.kidId && <span className="dot" style={{ background: safeColor(m.color ?? '#8e9ac0'), marginRight: 6 }} aria-hidden="true" />}
                              {m.kidId ? m.from : `${m.from} (you)`} · {timeAgo(m.at)}
                            </span>
                            <button type="button" className="link-btn tiny" aria-label={`Remove the message from ${m.from}: ${m.text.slice(0, 40)}`} onClick={() => setRemoving(m)}>
                              <Icon d={ICON.trash} size={14} />
                            </button>
                          </div>
                          <div style={{ overflowWrap: 'anywhere', whiteSpace: 'pre-wrap' }}>{m.text}</div>
                        </li>
                      ))}
                    </ol>
                  )}
                <form className="chat-form" onSubmit={(e) => void send(e)}>
                  <label htmlFor={input} className="sr-only">{activeThread?.kidId ? `Private message to ${activeThread.name}` : 'Message to the family'}</label>
                  <input id={input} className="input" value={text} maxLength={max} autoComplete="off"
                    placeholder={activeThread?.kidId ? `Write privately to ${activeThread.name}` : 'Write to the family'}
                    onChange={(e) => setText(e.target.value)} />
                  <button type="submit" className="btn btn-primary" disabled={busy || !text.trim()}>{busy ? 'Sending…' : 'Send'}</button>
                </form>
                <p className="tiny muted">You are chatting as {parentName}. Change this on the Settings page. Messages can be {max} characters long.</p>
              </>
            )}
          </Card>
        </div>
      )}
      <Confirm open={removing !== null} title="Remove this message?" confirmLabel="Remove message" danger busy={busy}
        body={<>It disappears here and on your kids' devices: “{removing?.text.slice(0, 120)}”</>}
        onCancel={() => setRemoving(null)}
        onConfirm={() => {
          if (!removing) return;
          const m = removing;
          setBusy(true);
          void run(() => api.deleteChat(m.id), 'The message was removed.').then(async () => { await chat.reload(); await threads.reload(); setBusy(false); setRemoving(null); });
        }} />
    </>
  );
}
