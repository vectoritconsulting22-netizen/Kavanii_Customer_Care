import { useCallback, useEffect, useRef, useState, type FormEvent } from 'react';
import {
  api,
  canActOnSupport,
  errorMessage,
  formatDate,
  type Availability,
  type Macro,
  type Me,
  type Presence,
  type TicketDetail,
  type TicketMessage,
} from '../api';
import { useSupportLive } from '../live';
import { initials, sizeOf, useAgents } from './Support';
import type { KbArticle } from './knowledgeApi';
import {
  articleLink,
  chatSourceLabels,
  chatsApi,
  formatWait,
  readBase64,
  type ChatContext,
  type ChatQueue,
  type ChatQueueRow,
} from './chatsApi';
import './desk.css';
import './chats.css';

/**
 * Chats: three columns. Left, the queues (Waiting, Mine, With AI agent). Middle, the conversation with replies, articles,
 * saved replies, files and the AI draft. Right, the customer card. Every chat is also a ticket.
 */
export function ChatsPage({ me, subPath }: { me: Me; subPath: string }) {
  const canAct = canActOnSupport(me);
  const [queue, setQueue] = useState<ChatQueue | null>(null);
  const [error, setError] = useState<string | null>(null);
  const selected = subPath.split('/')[0] || null;
  const now = useNow();

  const load = useCallback(() => {
    chatsApi
      .queue()
      .then((q) => {
        setQueue(q);
        setError(null);
      })
      .catch((e) => setError(errorMessage(e)));
  }, []);

  useEffect(load, [load]);
  const live = useSupportLive(load, load, 30000, 5000);

  const items = queue?.items ?? [];
  const waiting = items.filter((c) => c.state === 'waiting' && c.handler === 'person');
  const mine = items.filter((c) => c.state === 'active' && c.agentId === me.id);
  const withAi = items.filter((c) => c.state === 'waiting' && c.handler === 'ai');
  const others = items.filter((c) => c.state === 'active' && c.agentId !== me.id);
  const ended = items.filter((c) => c.state === 'ended');
  const current = items.find((c) => c.id === selected) ?? null;

  return (
    <>
      <header className="dk-page-head">
        <div className="dk-page-title">
          <h1>Chats</h1>
          <p className="dk-purpose">Live chats from Kavanii and the website. Every chat is also a ticket.</p>
        </div>
        {canAct && (
          <div className="dk-page-actions">
            <PresenceToggle onChanged={load} />
          </div>
        )}
      </header>
      <nav aria-label="Support desk" className="tabs">
        <a href="#/support">Tickets</a>
        <a href="#/chats" aria-current="page">
          Chats
        </a>
      </nav>
      <div className="chats-top">
        {!canAct && <p className="notice">You can look at chats. Only Support staff and Admins can take them.</p>}
        {queue && (
          <p className="chats-status small" role="status">
            <span className={`dk-live-dot${live ? ' on' : ''}`} aria-hidden="true" />
            <span>
              {availabilityText(queue.availability)} You have{' '}
              <strong>
                {queue.myActive} of {queue.maxChatsPerAgent}
              </strong>{' '}
              chats. {live ? 'Updates as they happen.' : 'Checks for updates every 5 seconds.'}
            </span>
          </p>
        )}
      </div>
      {error && (
        <p className="error" role="alert">
          {error}
        </p>
      )}
      {!queue && !error && <p aria-busy="true">Loading chats…</p>}

      <div className="chats-grid">
        <div className="chats-lists">
          <ChatList title="Waiting" empty="Nobody is waiting." chats={waiting} selected={selected} me={me} now={now} />
          <ChatList title="Mine" empty="You have no chats open." chats={mine} selected={selected} me={me} now={now} />
          <ChatList title="With AI agent" empty="None." chats={withAi} selected={selected} me={me} now={now} />
          <details className="card chats-more">
            <summary>
              Others’ chats ({others.length}) and ended today ({ended.length})
            </summary>
            <ChatList title="Others’ chats" empty="None." chats={others} selected={selected} me={me} now={now} plain />
            <ChatList title="Ended today" empty="None yet." chats={ended} selected={selected} me={me} now={now} plain />
          </details>
        </div>
        {selected && queue && !current && (
          <p className="chats-missing">That chat isn't in the list any more. It may have ended over a day ago.</p>
        )}
        {current && queue && (
          <ChatWorkspace
            key={current.id}
            me={me}
            chat={current}
            canAct={canAct}
            atLimit={queue.myActive >= queue.maxChatsPerAgent}
            now={now}
            onChanged={load}
          />
        )}
        {!selected && queue && (
          <div className="chats-missing dk-empty">
            <p className="dk-empty-title">Choose a chat</p>
            <p className="muted small">Pick someone from Waiting or Mine to see the conversation and the customer here.</p>
          </div>
        )}
      </div>
    </>
  );
}

function availabilityText(a: Availability): string {
  if (a.available) return `Chat is on offer: ${a.agentsOnline} ${a.agentsOnline === 1 ? 'person' : 'people'} available.`;
  return a.withinHours
    ? 'Nobody is available, so Kavanii offers "leave a message" and website visitors are told we\'ll email.'
    : `Outside support hours (${a.hours.text}).`;
}

/** The time now, ticking every second (for wait times and the first-reply timer). */
function useNow(): number {
  const [now, setNow] = useState(() => Date.now());
  useEffect(() => {
    const t = window.setInterval(() => setNow(Date.now()), 1000);
    return () => window.clearInterval(t);
  }, []);
  return now;
}

function ChatList({
  title,
  empty,
  chats,
  selected,
  me,
  now,
  plain,
}: {
  title: string;
  empty: string;
  chats: ChatQueueRow[];
  selected: string | null;
  me: Me;
  now: number;
  plain?: boolean;
}) {
  const id = `chats-${title.replace(/\W+/g, '-').toLowerCase()}`;
  const body = (
    <>
      <h2 id={id} className="chats-list-title">
        <span>{title}</span>
        <span className="dk-pill-count">{chats.length}</span>
      </h2>
      {chats.length === 0 ? (
        <p className="muted small">{empty}</p>
      ) : (
        <ul className="chat-list">
          {chats.map((c) => (
            <li key={c.id}>
              <a href={`#/chats/${c.id}`} aria-current={c.id === selected ? 'true' : undefined}>
                <span className="chats-row-top">
                  <span className="dk-avatar sm customer" aria-hidden="true">
                    {initials(c.requesterName ?? 'Someone')}
                  </span>
                  <strong className="chats-row-name">{c.requesterName ?? 'Someone'}</strong>
                  <WaitBadge c={c} now={now} />
                </span>
                <span className="chats-tags">
                  <span className={`chats-tag ${c.source}`}>{chatSourceLabels[c.source]}</span>
                  {c.source === 'website' && !c.verified && <span className="chats-tag">Not verified</span>}
                  {c.offeredToId === me.id && c.state === 'waiting' && <span className="chats-tag offer">Offered to you</span>}
                </span>
                {c.practiceName && <span className="muted small">{c.practiceName}</span>}
                <span className="small break chats-row-last">{c.lastMessage ?? c.subject}</span>
                <span className="muted small">
                  {c.number} · {rowTiming(c, now)}
                  {c.agentName && c.state !== 'waiting' && ` · ${c.agentName}`}
                </span>
              </a>
            </li>
          ))}
        </ul>
      )}
    </>
  );
  return plain ? (
    <section aria-labelledby={id}>{body}</section>
  ) : (
    <section className="card" aria-labelledby={id}>
      {body}
    </section>
  );
}

/** How long they've waited, as a badge: amber while waiting, red once the first reply is overdue. */
function WaitBadge({ c, now }: { c: ChatQueueRow; now: number }) {
  if (c.state === 'ended') return <span className="badge neutral chats-wait">Ended</span>;
  if (c.state === 'active') return <span className="badge ok chats-wait">Live</span>;
  if (c.handler === 'ai') return <span className="badge info chats-wait">AI {formatWait(now - Date.parse(c.startedUtc))}</span>;
  const overdue = now > Date.parse(c.firstReplyDueUtc);
  return (
    <span className={`badge ${overdue ? 'bad' : 'warn'} chats-wait`}>
      {formatWait(now - Date.parse(c.queuedUtc))}
      <span className="visually-hidden"> waiting</span>
    </span>
  );
}

function rowTiming(c: ChatQueueRow, now: number): string {
  if (c.state === 'ended') return `ended ${formatDate(c.endedUtc ?? c.lastActivityUtc)}`;
  if (c.handler === 'ai' && c.state === 'waiting') return `with the assistant for ${formatWait(now - Date.parse(c.startedUtc))}`;
  if (c.state === 'waiting') {
    const due = Date.parse(c.firstReplyDueUtc);
    const wait = `waiting ${formatWait(now - Date.parse(c.queuedUtc))}`;
    return now > due ? `${wait} (first reply overdue)` : wait;
  }
  return formatDate(c.lastActivityUtc);
}

function PresenceToggle({ onChanged }: { onChanged: () => void }) {
  const [presence, setPresence] = useState<Presence | null>(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    api<Presence>('/api/support/presence')
      .then(setPresence)
      .catch((e) => setError(errorMessage(e)));
    // Check in every minute while the screen is open, so this person keeps counting as online.
    const t = window.setInterval(() => {
      api<Presence>('/api/support/presence', { method: 'POST', body: {} })
        .then(setPresence)
        .catch(() => undefined);
    }, 60000);
    return () => window.clearInterval(t);
  }, []);

  async function set(status: 'available' | 'away') {
    setBusy(true);
    setError(null);
    try {
      setPresence(await api<Presence>('/api/support/presence', { method: 'POST', body: { status } }));
      onChanged();
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  const available = presence?.status === 'available';
  return (
    <div className="chats-presence">
      <span role="status" className={`chats-presence-state${available ? ' on' : ''}`}>
        <span className="chats-presence-dot" aria-hidden="true" />
        {presence === null ? 'Checking…' : available ? 'You are Available for chats.' : 'You are Away.'}
      </span>
      <button
        type="button"
        className={available ? 'secondary' : 'primary'}
        disabled={busy || presence === null}
        onClick={() => set(available ? 'away' : 'available')}
      >
        {available ? 'Set me to Away' : 'Set me to Available'}
      </button>
      {error && (
        <span className="error" role="alert">
          {error}
        </span>
      )}
    </div>
  );
}

// ---------- The conversation and the customer card ----------

function ChatWorkspace({
  me,
  chat,
  canAct,
  atLimit,
  now,
  onChanged,
}: {
  me: Me;
  chat: ChatQueueRow;
  canAct: boolean;
  atLimit: boolean;
  now: number;
  onChanged: () => void;
}) {
  const [ticket, setTicket] = useState<TicketDetail | null>(null);
  const [context, setContext] = useState<ChatContext | null>(null);
  const [error, setError] = useState<string | null>(null);

  const load = useCallback(() => {
    chatsApi
      .ticket(chat.ticketId)
      .then(setTicket)
      .catch((e) => setError(errorMessage(e)));
    chatsApi
      .context(chat.id)
      .then(setContext)
      .catch((e) => setError(errorMessage(e)));
  }, [chat.id, chat.ticketId]);

  useEffect(load, [load, chat.lastActivityUtc, chat.state, chat.handler]);
  useSupportLive((c) => (c.id === chat.ticketId || c.id === chat.id ? load() : undefined), load, 30000, 4000);

  function changed(t?: TicketDetail) {
    if (t) setTicket(t);
    load();
    onChanged();
  }

  return (
    <>
      <ChatConversation
        me={me}
        chat={chat}
        ticket={ticket}
        context={context}
        canAct={canAct}
        atLimit={atLimit}
        error={error}
        onChanged={changed}
      />
      <CustomerCard me={me} chat={chat} context={context} canAct={canAct} now={now} onChanged={() => changed()} />
    </>
  );
}

function ChatConversation({
  me,
  chat,
  ticket,
  context,
  canAct,
  atLimit,
  error: loadError,
  onChanged,
}: {
  me: Me;
  chat: ChatQueueRow;
  ticket: TicketDetail | null;
  context: ChatContext | null;
  canAct: boolean;
  atLimit: boolean;
  error: string | null;
  onChanged: (t?: TicketDetail) => void;
}) {
  const [text, setText] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [tool, setTool] = useState<'article' | 'macro' | null>(null);
  const log = useRef<HTMLDivElement>(null);
  const box = useRef<HTMLTextAreaElement>(null);
  const file = useRef<HTMLInputElement>(null);
  const mine = chat.state === 'active' && chat.agentId === me.id;

  const count = ticket?.messages.length ?? 0;
  useEffect(() => {
    const el = log.current;
    if (el) el.scrollTop = el.scrollHeight;
  }, [count]);

  async function run(action: () => Promise<TicketDetail>) {
    setBusy(true);
    setError(null);
    try {
      onChanged(await action());
      return true;
    } catch (e) {
      setError(errorMessage(e));
      return false;
    } finally {
      setBusy(false);
    }
  }

  async function send(event?: FormEvent, value = text) {
    event?.preventDefault();
    if (!value.trim()) return;
    if (await run(() => chatsApi.send(chat.id, value.trim()))) setText('');
  }

  function insert(snippet: string) {
    setText((t) => (t.trim() ? `${t.trimEnd()}\n\n${snippet}` : snippet));
    setTool(null);
    window.setTimeout(() => box.current?.focus(), 0);
  }

  async function attach(files: FileList | null) {
    if (!files || files.length === 0) return;
    try {
      const attachments = await Promise.all(
        Array.from(files)
          .slice(0, 3)
          .map(async (f) => ({ fileName: f.name, contentBase64: await readBase64(f) })),
      );
      if (await run(() => chatsApi.attach(chat.id, text.trim(), attachments))) setText('');
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      if (file.current) file.current.value = '';
    }
  }

  const suggestion = mine ? context?.suggestion : null;

  return (
    <section className="card chats-conversation" aria-labelledby="chat-heading">
      <div className="chats-conv-head">
        <span className="dk-avatar customer" aria-hidden="true">
          {initials(chat.requesterName ?? 'Chat')}
        </span>
        <div className="chats-conv-title">
          <h2 id="chat-heading" className="account-title">
            <span>
              {chat.requesterName ?? 'Chat'}
              {chat.practiceName && <span className="muted"> · {chat.practiceName}</span>}
            </span>
            <span className={`chats-tag ${chat.source}`}>{chatSourceLabels[chat.source]}</span>
          </h2>
          <p className="muted small">
            {chat.number} · {chat.subject}
          </p>
        </div>
      </div>
      {chat.handler === 'person' && chat.handoverReason && (
        <p className="chats-handover" role="note">
          <strong>AI agent handed over: needs a person.</strong> {chat.handoverReason}
        </p>
      )}
      {chat.handler === 'ai' && chat.state === 'waiting' && (
        <p className="notice small">Kavanii’s assistant is answering. Take the chat to step in.</p>
      )}

      <div className="chat-log" ref={log} tabIndex={0} aria-label="Chat messages" aria-live="polite">
        {ticket ? <ChatMessages ticketId={ticket.id} messages={ticket.messages} /> : <p>Loading the chat…</p>}
      </div>

      {(error || loadError) && (
        <p className="error" role="alert">
          {error ?? loadError}
        </p>
      )}

      {canAct && chat.state === 'waiting' && (
        <div className="row chats-take">
          <button type="button" className="primary" disabled={busy || atLimit} onClick={() => run(() => chatsApi.accept(chat.id))}>
            {chat.handler === 'ai' ? 'Take over from the assistant' : 'Take this chat'}
          </button>
          {atLimit && <span className="muted small">You have as many chats as you can take. End one first.</span>}
        </div>
      )}

      {suggestion && (
        <div className="chats-draft" role="note">
          <p>
            <strong>AI draft from article “{suggestion.articleTitle}”.</strong>{' '}
            <span className="muted small">Check it before sending.</span>
          </p>
          <p className="chats-draft-text">{suggestion.draft}</p>
          <div className="row">
            <button type="button" className="primary" disabled={busy} onClick={() => send(undefined, suggestion.draft)}>
              Use
            </button>
            <button type="button" className="secondary" onClick={() => insert(suggestion.draft)}>
              Edit
            </button>
          </div>
        </div>
      )}

      {canAct && mine && (
        <form onSubmit={send} className="chat-form">
          <div className="chats-tools" role="toolbar" aria-label="Insert">
            <button type="button" className="secondary" aria-expanded={tool === 'article'} onClick={() => setTool(tool === 'article' ? null : 'article')}>
              Article
            </button>
            <button type="button" className="secondary" aria-expanded={tool === 'macro'} onClick={() => setTool(tool === 'macro' ? null : 'macro')}>
              Saved reply
            </button>
            <button type="button" className="secondary" disabled={busy} onClick={() => file.current?.click()}>
              Attach
            </button>
            <input
              ref={file}
              type="file"
              accept="image/png,image/jpeg,application/pdf"
              multiple
              hidden
              onChange={(e) => attach(e.target.files)}
            />
          </div>
          {tool === 'article' && <ArticlePicker baseUrl={context?.articleBaseUrl ?? null} onPick={insert} />}
          {tool === 'macro' && ticket && <MacroPicker me={me} ticket={ticket} onPick={insert} />}
          <div className="field">
            <label htmlFor="chat-text" className="visually-hidden">
              Reply
            </label>
            <textarea
              id="chat-text"
              ref={box}
              rows={3}
              maxLength={2000}
              value={text}
              onChange={(e) => setText(e.target.value)}
              placeholder="Write a reply…"
              onKeyDown={(e) => {
                if (e.key === 'Enter' && !e.shiftKey) {
                  e.preventDefault();
                  void send();
                }
              }}
            />
          </div>
          <div className="row chats-send-row">
            <span className="muted small chats-hint">Enter sends; Shift+Enter starts a new line. Never paste patient details.</span>
            <button type="submit" className="primary" disabled={busy || !text.trim()}>
              Send
            </button>
            <button type="button" className="secondary" disabled={busy} onClick={() => run(() => chatsApi.end(chat.id))}>
              End the chat
            </button>
          </div>
        </form>
      )}
      {chat.state === 'active' && !mine && <p className="muted">{chat.agentName ?? 'Someone else'} is looking after this chat.</p>}
      {chat.state === 'ended' && <p className="muted">This chat has ended. Reply on the ticket if more is needed.</p>}
    </section>
  );
}

function ChatMessages({ ticketId, messages }: { ticketId: string; messages: TicketMessage[] }) {
  if (messages.length === 0) return <p className="muted">No messages yet.</p>;
  return (
    <ol className="chat-thread" aria-label="Conversation">
      {messages.map((m) => {
        const ai = m.channel === 'ai';
        const kind = m.visibility === 'internal' ? 'internal' : ai ? 'ai' : m.from;
        const side = m.from === 'customer' || ai ? 'left' : m.from === 'system' ? 'centre' : 'right';
        const name = ai ? 'Kavanii’s assistant (automated)' : m.from === 'system' ? 'Kavanii support desk' : m.author;
        return (
          <li key={m.id} className={`chat-row ${side} ${kind}`}>
            {side !== 'centre' && (
              <span className={`dk-avatar sm ${kind === 'internal' ? 'internal' : side === 'right' ? 'support' : 'customer'}`} aria-hidden="true">
                {ai ? 'AI' : initials(m.author)}
              </span>
            )}
            <div className="chat-bubble">
              <p className="chat-bubble-head">
                <strong>{name}</strong>
                <span className="small chat-bubble-meta">
                  {m.visibility === 'internal' ? 'Internal note (staff only)' : ai ? 'Automated answer' : m.from === 'customer' ? 'Customer' : m.from === 'system' ? 'Automatic' : 'Reply'}
                  {' · '}
                  {formatDate(m.createdUtc)}
                </span>
              </p>
              <p className="message-text">{m.text}</p>
              {m.attachments.length > 0 && (
                <ul className="dk-attachments" aria-label="Attachments">
                  {m.attachments.map((a) => (
                    <li key={a.id}>
                      <a href={`/api/support/tickets/${ticketId}/attachments/${a.id}`} download={a.fileName}>
                        {a.fileName}
                      </a>{' '}
                      <span className="muted small">({sizeOf(a.size)})</span>
                    </li>
                  ))}
                </ul>
              )}
            </div>
          </li>
        );
      })}
    </ol>
  );
}

function ArticlePicker({ baseUrl, onPick }: { baseUrl: string | null; onPick: (text: string) => void }) {
  const [search, setSearch] = useState('');
  const [items, setItems] = useState<KbArticle[] | null>(null);
  const [error, setError] = useState<string | null>(null);

  async function find(event: FormEvent) {
    event.preventDefault();
    setError(null);
    try {
      const r = await chatsApi.articles(search.trim());
      setItems(r.items.filter((a) => a.audience !== 'staff'));
    } catch (e) {
      setError(errorMessage(e));
    }
  }

  return (
    <div className="chats-picker">
      <form onSubmit={find} className="row">
        <label htmlFor="chat-article-search" className="visually-hidden">
          Search published articles
        </label>
        <input
          id="chat-article-search"
          placeholder="Search published articles"
          value={search}
          onChange={(e) => setSearch(e.target.value)}
        />
        <button type="submit" className="secondary">
          Search
        </button>
      </form>
      {error && <p className="error small">{error}</p>}
      {items && items.length === 0 && <p className="muted small">No published customer articles match.</p>}
      {items && items.length > 0 && (
        <ul>
          {items.map((a) => {
            const link = articleLink(a, baseUrl);
            return (
              <li key={a.id}>
                <button type="button" className="link" onClick={() => onPick(link ? `“${a.title}”: ${link}` : `“${a.title}”`)}>
                  {a.title}
                </button>
                {!link && <span className="muted small"> (no public link yet: the title is inserted)</span>}
              </li>
            );
          })}
        </ul>
      )}
    </div>
  );
}

function MacroPicker({ me, ticket, onPick }: { me: Me; ticket: TicketDetail; onPick: (text: string) => void }) {
  const [macros, setMacros] = useState<Macro[] | null>(null);
  useEffect(() => {
    api<{ items: Macro[] }>('/api/support/macros')
      .then((r) => setMacros(r.items.filter((m) => m.isActive)))
      .catch(() => setMacros([]));
  }, []);

  if (macros === null) return <p className="muted small">Loading saved replies…</p>;
  if (macros.length === 0)
    return (
      <p className="muted small">
        No saved replies yet. <a href="#/support/macros">Add one</a>.
      </p>
    );
  const name = ticket.requesterName ?? 'there';
  const fill = (text: string) =>
    text
      .replace(/\{\{\s*requester\.name\s*\}\}/g, name)
      .replace(/\{\{\s*requester\.firstName\s*\}\}/g, name.split(' ')[0])
      .replace(/\{\{\s*ticket\.number\s*\}\}/g, ticket.number)
      .replace(/\{\{\s*ticket\.subject\s*\}\}/g, ticket.subject)
      .replace(/\{\{\s*agent\.name\s*\}\}/g, me.name.split(' ')[0]);
  return (
    <div className="chats-picker">
      <ul>
        {macros.map((m) => (
          <li key={m.id}>
            <button type="button" className="link" onClick={() => onPick(fill(m.text))}>
              {m.name}
            </button>
          </li>
        ))}
      </ul>
    </div>
  );
}

function CustomerCard({
  me,
  chat,
  context,
  canAct,
  now,
  onChanged,
}: {
  me: Me;
  chat: ChatQueueRow;
  context: ChatContext | null;
  canAct: boolean;
  now: number;
  onChanged: () => void;
}) {
  const [issues, setIssues] = useState<KbArticle[] | null>(null);
  const [panel, setPanel] = useState<'callback' | 'transfer' | 'link' | null>(null);
  const module = context?.module ?? null;

  useEffect(() => {
    chatsApi
      .knownIssues(module)
      .then((r) => setIssues(r.items))
      .catch(() => setIssues([]));
  }, [module]);

  if (!context) return <aside className="card chats-customer" aria-busy="true">Loading the customer…</aside>;
  const c = context.customer;
  const mine = chat.state === 'active' && chat.agentId === me.id;

  return (
    <aside className="card chats-customer" aria-labelledby="customer-heading">
      <h2 id="customer-heading">Customer</h2>
      {c ? (
        <dl className="chats-facts">
          <dt>Organisation</dt>
          <dd>
            {c.name}
            {c.orgNumber && <span className="muted small"> · {c.orgNumber}</span>}
          </dd>
          <dt>Plan</dt>
          <dd>{c.planName ?? c.planCode ?? 'None'}</dd>
          <dt>Status</dt>
          <dd>{c.status.replace('_', ' ')}</dd>
        </dl>
      ) : (
        <>
          <dl className="chats-facts">
            <dt>Visitor</dt>
            <dd>{context.visitor.name ?? 'Unknown'}</dd>
            <dt>Email</dt>
            <dd className="break">{context.visitor.email ?? 'None given'}</dd>
          </dl>
          <p className="notice small">
            Not verified. They see no account details until you check who they are and link the chat to a customer.
          </p>
          {canAct && (
            <button type="button" className="secondary" onClick={() => setPanel(panel === 'link' ? null : 'link')}>
              Link to customer
            </button>
          )}
          {panel === 'link' && <LinkCustomer ticketId={context.ticketId} onDone={() => { setPanel(null); onChanged(); }} />}
        </>
      )}

      <div className="chats-actions" role="group" aria-label="Quick actions">
        <a className="button dk-button secondary" href={`#/support/tickets/${context.ticketId}`} title="This chat is already a ticket: this opens it">
          Make ticket
        </a>
        {canAct && (
          <button type="button" className="secondary" onClick={() => setPanel(panel === 'callback' ? null : 'callback')}>
            Call back
          </button>
        )}
        {canAct && chat.state !== 'ended' && (mine || chat.state === 'waiting') && (
          <button type="button" className="secondary" onClick={() => setPanel(panel === 'transfer' ? null : 'transfer')}>
            Transfer chat
          </button>
        )}
        {c ? (
          <a className="button dk-button secondary" href={`#/customers/${c.accountId}`}>
            Open Customer 360
          </a>
        ) : (
          <button type="button" className="secondary" disabled title="Link the chat to a customer first">
            Open Customer 360
          </button>
        )}
      </div>
      <p className="muted small chats-actions-note">Make ticket: every chat is already ticket {context.number}; this opens it.</p>
      {panel === 'callback' && (
        <CallbackForm ticketId={context.ticketId} name={context.visitor.name} onDone={() => { setPanel(null); onChanged(); }} />
      )}
      {panel === 'transfer' && <TransferForm chatId={chat.id} me={me} onDone={() => { setPanel(null); onChanged(); }} />}

      <h3>Open tickets ({context.openTickets.length})</h3>
      {context.openTickets.length === 0 ? (
        <p className="muted small">No other open tickets.</p>
      ) : (
        <ul className="chats-plain">
          {context.openTickets.map((t) => (
            <li key={t.id}>
              <a href={`#/support/tickets/${t.id}`}>{t.number}</a> <span className="small">{t.subject}</span>
            </li>
          ))}
        </ul>
      )}

      <h3>Known incidents{module ? ` (${module})` : ''}</h3>
      {issues === null ? (
        <p className="muted small">Checking…</p>
      ) : issues.length === 0 ? (
        <p className="muted small">None active.</p>
      ) : (
        <ul className="chats-plain">
          {issues.slice(0, 5).map((i) => (
            <li key={i.id}>
              <a href={`#/knowledge/${i.id}`}>{i.title}</a>
            </li>
          ))}
        </ul>
      )}

      {context.callbacks.length > 0 && (
        <>
          <h3>Call-backs</h3>
          <ul className="chats-plain">
            {context.callbacks.map((cb) => (
              <li key={cb.id}>
                {cb.phone}
                {cb.preferredTime && ` · ${cb.preferredTime}`} <span className="muted small">by {cb.requestedBy}</span>{' '}
                {cb.doneUtc ? (
                  <span className="muted small">· done</span>
                ) : (
                  canAct && (
                    <button type="button" className="link" onClick={() => chatsApi.callbackDone(cb.id).then(onChanged)}>
                      Mark done
                    </button>
                  )
                )}
              </li>
            ))}
          </ul>
        </>
      )}

      <h3>First reply SLA</h3>
      <FirstReply context={context} now={now} />

      <h3>CSAT asked at the end</h3>
      <p className="small">
        {context.csat.how}{' '}
        {context.csat.score !== null ? (
          <strong>
            Rated {context.csat.score} out of 5{context.csat.comment ? `: “${context.csat.comment}”` : '.'}
          </strong>
        ) : (
          <span className="muted">No rating yet.</span>
        )}
      </p>
    </aside>
  );
}

function FirstReply({ context, now }: { context: ChatContext; now: number }) {
  const { sla } = context;
  if (sla.withAssistant) return <p className="muted small">Starts when the assistant hands over (target {sla.seconds} s).</p>;
  const queued = Date.parse(sla.queuedUtc);
  const due = Date.parse(sla.dueUtc);
  if (sla.firstReplyUtc) {
    const took = Date.parse(sla.firstReplyUtc) - queued;
    const met = Date.parse(sla.firstReplyUtc) <= due;
    return (
      <p className={`chats-sla ${met ? 'ok' : 'bad'}`}>
        {met ? 'Met' : 'Missed'}: first reply after {formatWait(took)} (target {sla.seconds} s).
      </p>
    );
  }
  if (context.state === 'ended') return <p className="muted small">The chat ended before a reply.</p>;
  const left = due - now;
  return (
    <p className={`chats-sla ${left >= 0 ? 'warn' : 'bad'}`} role="timer" aria-live="off">
      {left >= 0 ? `Reply within ${formatWait(left)}` : `Overdue by ${formatWait(-left)}`} (target {sla.seconds} s).
    </p>
  );
}

function CallbackForm({ ticketId, name, onDone }: { ticketId: string; name: string | null; onDone: () => void }) {
  const [phone, setPhone] = useState('');
  const [when, setWhen] = useState('');
  const [note, setNote] = useState('');
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  async function save(event: FormEvent) {
    event.preventDefault();
    setBusy(true);
    setError(null);
    try {
      await chatsApi.callback(ticketId, { name, phone: phone.trim(), preferredTime: when.trim() || null, note: note.trim() || null });
      onDone();
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  return (
    <form className="chats-picker" onSubmit={save}>
      <div className="field">
        <label htmlFor="cb-phone">Phone</label>
        <input id="cb-phone" type="tel" value={phone} onChange={(e) => setPhone(e.target.value)} required />
      </div>
      <div className="field">
        <label htmlFor="cb-when">When suits them</label>
        <input id="cb-when" value={when} maxLength={100} onChange={(e) => setWhen(e.target.value)} placeholder="After 2 pm today" />
      </div>
      <div className="field">
        <label htmlFor="cb-note">Note (no patient details)</label>
        <textarea id="cb-note" rows={2} maxLength={1000} value={note} onChange={(e) => setNote(e.target.value)} />
      </div>
      {error && (
        <p className="error small" role="alert">
          {error}
        </p>
      )}
      <button type="submit" className="primary" disabled={busy || !phone.trim()}>
        Create call-back task
      </button>
    </form>
  );
}

function TransferForm({ chatId, me, onDone }: { chatId: string; me: Me; onDone: () => void }) {
  const agents = useAgents().filter((a) => a.online && a.id !== me.id);
  const [staffId, setStaffId] = useState('');
  const [note, setNote] = useState('');
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  async function save(event: FormEvent) {
    event.preventDefault();
    if (!staffId) return;
    setBusy(true);
    setError(null);
    try {
      await chatsApi.transfer(chatId, staffId, note.trim() || null);
      onDone();
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  return (
    <form className="chats-picker" onSubmit={save}>
      {agents.length === 0 ? (
        <p className="muted small">Nobody else is available for chats right now.</p>
      ) : (
        <>
          <div className="field">
            <label htmlFor="tr-agent">Transfer to</label>
            <select id="tr-agent" value={staffId} onChange={(e) => setStaffId(e.target.value)}>
              <option value="">Choose someone…</option>
              {agents.map((a) => (
                <option key={a.id} value={a.id}>
                  {a.name}
                </option>
              ))}
            </select>
          </div>
          <div className="field">
            <label htmlFor="tr-note">Note for them (staff only)</label>
            <input id="tr-note" maxLength={500} value={note} onChange={(e) => setNote(e.target.value)} />
          </div>
          <button type="submit" className="primary" disabled={busy || !staffId}>
            Transfer
          </button>
        </>
      )}
      {error && (
        <p className="error small" role="alert">
          {error}
        </p>
      )}
    </form>
  );
}

function LinkCustomer({ ticketId, onDone }: { ticketId: string; onDone: () => void }) {
  const [search, setSearch] = useState('');
  const [options, setOptions] = useState<{ practiceId: string; name: string }[] | null>(null);
  const [error, setError] = useState<string | null>(null);

  async function find(event: FormEvent) {
    event.preventDefault();
    setError(null);
    try {
      setOptions((await chatsApi.practices(search.trim())).items);
    } catch (e) {
      setError(errorMessage(e));
    }
  }

  async function link(practiceId: string) {
    setError(null);
    try {
      await chatsApi.linkPractice(ticketId, practiceId);
      onDone();
    } catch (e) {
      setError(errorMessage(e));
    }
  }

  return (
    <div className="chats-picker">
      <p className="small">Check who they are first (for example, a call back to the number on the customer’s record).</p>
      <form onSubmit={find} className="row">
        <label htmlFor="link-search" className="visually-hidden">
          Practice name
        </label>
        <input id="link-search" placeholder="Practice name or id" value={search} onChange={(e) => setSearch(e.target.value)} />
        <button type="submit" className="secondary">
          Find
        </button>
      </form>
      {options && options.length === 0 && <p className="muted small">No practice matches.</p>}
      {options && options.length > 0 && (
        <ul>
          {options.map((o) => (
            <li key={o.practiceId}>
              <button type="button" className="link" onClick={() => link(o.practiceId)}>
                {o.name}
              </button>
            </li>
          ))}
        </ul>
      )}
      {error && (
        <p className="error small" role="alert">
          {error}
        </p>
      )}
    </div>
  );
}
