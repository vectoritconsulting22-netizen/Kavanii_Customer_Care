import { useCallback, useEffect, useRef, useState, type FormEvent } from 'react';
import { useChatSound, useNewMessageChime } from './chatSound';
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
import { ChatJourneyCard } from './chatJourney';
import './desk.css';
import './chats.css';

/**
 * Chats: an inbox on the left (search, filter chips, one-click Take), the conversation in the middle with replies,
 * articles, saved replies, files and the AI draft, and the customer card on the right. Every chat is also a ticket.
 */
type ChatFilter = 'open' | 'waiting' | 'mine' | 'ai' | 'others' | 'ended';

const filterLabels: Record<ChatFilter, string> = {
  open: 'All open',
  waiting: 'Waiting',
  mine: 'Mine',
  ai: 'AI agent',
  others: 'Others',
  ended: 'Ended today',
};

const groupEmpty: Record<Exclude<ChatFilter, 'open'>, string> = {
  waiting: 'Nobody is waiting. Nice work.',
  mine: 'You have no chats open.',
  ai: 'The assistant isn’t talking to anyone.',
  others: 'Nobody else has a chat open.',
  ended: 'No chats have ended today yet.',
};

export function ChatsPage({ me, subPath }: { me: Me; subPath: string }) {
  const canAct = canActOnSupport(me);
  const [queue, setQueue] = useState<ChatQueue | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [filter, setFilter] = useState<ChatFilter>('open');
  const [search, setSearch] = useState('');
  const [taking, setTaking] = useState<string | null>(null);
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
  const [sound, setSound] = useChatSound();
  useNewMessageChime(queue?.items ?? null, me.id, sound && canAct);

  const items = queue?.items ?? [];
  const groups: Record<Exclude<ChatFilter, 'open'>, ChatQueueRow[]> = {
    // Longest wait first, so the next person to help is always at the top.
    waiting: items
      .filter((c) => c.state === 'waiting' && c.handler === 'person')
      .sort((a, b) => Date.parse(a.queuedUtc) - Date.parse(b.queuedUtc)),
    mine: items.filter((c) => c.state === 'active' && c.agentId === me.id),
    ai: items.filter((c) => c.state === 'waiting' && c.handler === 'ai'),
    others: items.filter((c) => c.state === 'active' && c.agentId !== me.id),
    ended: items.filter((c) => c.state === 'ended'),
  };
  const current = items.find((c) => c.id === selected) ?? null;
  const atLimit = !!queue && queue.myActive >= queue.maxChatsPerAgent;
  const overdue = groups.waiting.filter((c) => now > Date.parse(c.firstReplyDueUtc)).length;

  const term = search.trim().toLowerCase();
  const matches = (c: ChatQueueRow) =>
    !term ||
    [c.requesterName, c.practiceName, c.number, c.subject, c.lastMessage, c.agentName]
      .some((v) => v?.toLowerCase().includes(term));
  const shownGroups = (filter === 'open' ? (['mine', 'waiting', 'ai', 'others'] as const) : [filter]).map((g) => ({
    key: g,
    chats: groups[g].filter(matches),
  }));
  const visible = shownGroups.flatMap((g) => g.chats);

  // The waiting count in the browser tab, so a new chat is noticed from another tab.
  useEffect(() => {
    const before = document.title;
    return () => {
      document.title = before;
    };
  }, []);
  useEffect(() => {
    const base = document.title.replace(/^\(\d+\) /, '');
    document.title = groups.waiting.length > 0 ? `(${groups.waiting.length}) ${base}` : base;
  }, [groups.waiting.length]);

  // Keyboard: J / K move between chats in the list (/ stays the app-wide search). Ignored while typing.
  const visibleIds = visible.map((c) => c.id).join(',');
  useEffect(() => {
    function onKey(e: KeyboardEvent) {
      const target = e.target as HTMLElement | null;
      if (e.ctrlKey || e.metaKey || e.altKey) return;
      if (target && (target.isContentEditable || /^(INPUT|TEXTAREA|SELECT)$/.test(target.tagName))) return;
      if (e.key !== 'j' && e.key !== 'k') return;
      const ids = visibleIds ? visibleIds.split(',') : [];
      if (ids.length === 0) return;
      const at = selected ? ids.indexOf(selected) : -1;
      const next = e.key === 'j' ? Math.min(ids.length - 1, at + 1) : Math.max(0, at === -1 ? 0 : at - 1);
      window.location.hash = `#/chats/${ids[next]}`;
    }
    window.addEventListener('keydown', onKey);
    return () => window.removeEventListener('keydown', onKey);
  }, [visibleIds, selected]);

  async function take(chat: ChatQueueRow) {
    setTaking(chat.id);
    setError(null);
    try {
      await chatsApi.accept(chat.id);
      window.location.hash = `#/chats/${chat.id}`;
      setFilter('open');
      load();
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setTaking(null);
    }
  }

  const counts: Record<ChatFilter, number> = {
    open: groups.waiting.length + groups.mine.length + groups.ai.length + groups.others.length,
    waiting: groups.waiting.length,
    mine: groups.mine.length,
    ai: groups.ai.length,
    others: groups.others.length,
    ended: groups.ended.length,
  };
  const longest = groups.waiting[0];

  return (
    <>
      <header className="dk-page-head">
        <div className="dk-page-title">
          <h1>Chats</h1>
          <p className="dk-purpose">Live chats from Kavanii and the website. Every chat is also a ticket.</p>
        </div>
        {canAct && (
          <div className="dk-page-actions">
            <button
              type="button"
              className="secondary chats-sound"
              aria-pressed={sound}
              title={sound ? 'A chime plays for new chats and customer messages. Click to turn it off.' : 'Click to turn the chime on.'}
              onClick={() => setSound(!sound)}
            >
              {sound ? '🔔 Sound on' : '🔕 Sound off'}
            </button>
            <PresenceToggle onChanged={load} />
          </div>
        )}
      </header>
      <nav aria-label="Support desk" className="tabs">
        <a href="#/support">Tickets</a>
        <a href="#/chats" aria-current="page">
          Chats
          {counts.waiting > 0 && <span className="chats-tab-count">{counts.waiting}</span>}
        </a>
      </nav>

      {!canAct && <p className="notice">You can look at chats. Only Support staff and Admins can take them.</p>}
      {queue && (
        <div className="chats-stats" role="group" aria-label="Chats at a glance">
          <button
            type="button"
            className={`chats-stat${overdue > 0 ? ' bad' : counts.waiting > 0 ? ' warn' : ''}`}
            aria-pressed={filter === 'waiting'}
            onClick={() => setFilter(filter === 'waiting' ? 'open' : 'waiting')}
          >
            <span className="chats-stat-label">Waiting for a person</span>
            <span className="chats-stat-value">{counts.waiting}</span>
            <span className="chats-stat-note">
              {longest
                ? `Longest ${formatWait(now - Date.parse(longest.queuedUtc))}${overdue > 0 ? ` · ${overdue} overdue` : ''}`
                : 'Nobody waiting'}
            </span>
          </button>
          <button
            type="button"
            className="chats-stat"
            aria-pressed={filter === 'mine'}
            onClick={() => setFilter(filter === 'mine' ? 'open' : 'mine')}
          >
            <span className="chats-stat-label">My chats</span>
            <span className="chats-stat-value">
              {queue.myActive}
              <span className="chats-stat-of"> of {queue.maxChatsPerAgent}</span>
            </span>
            <span className="chats-meter" aria-hidden="true">
              <span
                className={atLimit ? 'full' : ''}
                style={{ width: `${Math.min(100, (queue.myActive / Math.max(1, queue.maxChatsPerAgent)) * 100)}%` }}
              />
            </span>
            <span className="chats-stat-note">{atLimit ? 'At your limit: end one to take more' : 'Room for more'}</span>
          </button>
          <button
            type="button"
            className="chats-stat info"
            aria-pressed={filter === 'ai'}
            onClick={() => setFilter(filter === 'ai' ? 'open' : 'ai')}
          >
            <span className="chats-stat-label">With the AI agent</span>
            <span className="chats-stat-value">{counts.ai}</span>
            <span className="chats-stat-note">You can step in any time</span>
          </button>
          <div className={`chats-stat static${queue.availability.available ? ' ok' : ''}`}>
            <span className="chats-stat-label">
              <span className={`dk-live-dot${live ? ' on' : ''}`} aria-hidden="true" /> Team
            </span>
            <span className="chats-stat-value">
              {queue.availability.agentsOnline}
              <span className="chats-stat-of"> available</span>
            </span>
            <span className="chats-stat-note" role="status">
              {availabilityText(queue.availability)}
            </span>
          </div>
        </div>
      )}
      {error && (
        <p className="error" role="alert">
          {error}
        </p>
      )}
      {!queue && !error && <p aria-busy="true">Loading chats…</p>}

      <div className="chats-grid">
        <section className="card chats-inbox" aria-label="Chat list">
          <div className="chats-search">
            <label htmlFor="chats-search" className="visually-hidden">
              Search chats
            </label>
            <span className="chats-search-icon" aria-hidden="true" />
            <input
              id="chats-search"
              type="search"
              placeholder="Search chats"
              value={search}
              onChange={(e) => setSearch(e.target.value)}
              onKeyDown={(e) => {
                if (e.key === 'Escape') {
                  setSearch('');
                  e.currentTarget.blur();
                }
              }}
            />
          </div>
          <div className="chats-chips" role="tablist" aria-label="Show">
            {(Object.keys(filterLabels) as ChatFilter[]).map((f) => (
              <button
                key={f}
                type="button"
                role="tab"
                aria-selected={filter === f}
                className={`chats-chip${filter === f ? ' on' : ''}${f === 'waiting' && overdue > 0 ? ' alarm' : ''}`}
                onClick={() => setFilter(f)}
              >
                {filterLabels[f]}
                <span className="chats-chip-count">{counts[f]}</span>
              </button>
            ))}
          </div>
          <div className="chats-inbox-list" role="tabpanel" aria-label={filterLabels[filter]}>
            {queue &&
              shownGroups.map((g) =>
                filter === 'open' && g.chats.length === 0 && (term || g.key !== 'waiting') ? null : (
                  <ChatGroup
                    key={g.key}
                    title={filter === 'open' ? filterLabels[g.key] : null}
                    empty={term ? 'No chats match your search.' : groupEmpty[g.key]}
                    chats={g.chats}
                    selected={selected}
                    me={me}
                    now={now}
                    canTake={canAct && !atLimit}
                    taking={taking}
                    onTake={take}
                  />
                ),
              )}
            {queue && filter === 'open' && visible.length === 0 && term && (
              <p className="chats-none">No open chats match “{search.trim()}”.</p>
            )}
          </div>
        </section>
        {selected && queue && !current && (
          <div className="chats-missing dk-empty">
            <p className="dk-empty-title">That chat isn’t in the list any more</p>
            <p className="muted small">It may have ended over a day ago. Its ticket still has the whole conversation.</p>
            <a className="button dk-button secondary" href="#/chats">
              Back to chats
            </a>
          </div>
        )}
        {current && queue && (
          <ChatWorkspace
            key={current.id}
            me={me}
            chat={current}
            canAct={canAct}
            atLimit={atLimit}
            now={now}
            onChanged={load}
          />
        )}
        {!selected && queue && (
          <div className="chats-missing chats-welcome">
            <span className="chats-welcome-art" aria-hidden="true">
              <span />
              <span />
            </span>
            {longest ? (
              <>
                <p className="dk-empty-title">
                  {counts.waiting === 1 ? '1 person is' : `${counts.waiting} people are`} waiting for a reply
                </p>
                <p className="muted small">
                  {longest.requesterName ?? 'Someone'} has waited longest ({formatWait(now - Date.parse(longest.queuedUtc))}).
                </p>
                <div className="row chats-welcome-actions">
                  {canAct && (
                    <button type="button" className="primary" disabled={atLimit || taking !== null} onClick={() => take(longest)}>
                      Take {longest.requesterName?.split(' ')[0] ?? 'the next chat'}’s chat
                    </button>
                  )}
                  <a className="button dk-button secondary" href={`#/chats/${longest.id}`}>
                    Have a look first
                  </a>
                </div>
              </>
            ) : counts.mine > 0 ? (
              <>
                <p className="dk-empty-title">Pick up where you left off</p>
                <p className="muted small">
                  You have {counts.mine === 1 ? 'a chat' : `${counts.mine} chats`} open. Choose one from the list.
                </p>
                <a className="button dk-button primary" href={`#/chats/${groups.mine[0].id}`}>
                  Open {groups.mine[0].requesterName ?? 'my chat'}
                </a>
              </>
            ) : (
              <>
                <p className="dk-empty-title">All quiet for now</p>
                <p className="muted small">
                  New chats appear here the moment they arrive{live ? '' : ' (checked every 5 seconds)'}. The number in
                  the browser tab shows who’s waiting while you work elsewhere.
                </p>
              </>
            )}
            <dl className="chats-shortcuts" aria-label="Keyboard shortcuts">
              <div>
                <dt>
                  <kbd className="chats-kbd">J</kbd> <kbd className="chats-kbd">K</kbd>
                </dt>
                <dd>Next or previous chat</dd>
              </div>
              <div>
                <dt>
                  <kbd className="chats-kbd">Enter</kbd>
                </dt>
                <dd>Send a reply (Shift+Enter for a new line)</dd>
              </div>
            </dl>
          </div>
        )}
      </div>
    </>
  );
}

function availabilityText(a: Availability): string {
  if (a.available) return 'Chat is on offer to customers.';
  return a.withinHours
    ? 'Nobody is available, so customers are offered “leave a message”.'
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

function ChatGroup({
  title,
  empty,
  chats,
  selected,
  me,
  now,
  canTake,
  taking,
  onTake,
}: {
  title: string | null;
  empty: string;
  chats: ChatQueueRow[];
  selected: string | null;
  me: Me;
  now: number;
  canTake: boolean;
  taking: string | null;
  onTake: (c: ChatQueueRow) => void;
}) {
  return (
    <div className="chats-group">
      {title && (
        <h2 className="chats-list-title">
          <span>{title}</span>
          <span className="dk-pill-count">{chats.length}</span>
        </h2>
      )}
      {chats.length === 0 ? (
        <p className="chats-none">{empty}</p>
      ) : (
        <ul className="chat-list">
          {chats.map((c) => {
            const waiting = c.state === 'waiting';
            const late = waiting && c.handler === 'person' && now > Date.parse(c.firstReplyDueUtc);
            return (
              <li key={c.id} className={`chats-row${late ? ' late' : ''}${waiting && canTake ? ' takeable' : ''}`}>
                <a href={`#/chats/${c.id}`} aria-current={c.id === selected ? 'true' : undefined}>
                  <span className="chats-row-top">
                    <span className="dk-avatar sm customer" aria-hidden="true">
                      {initials(c.requesterName ?? 'Someone')}
                    </span>
                    <strong className="chats-row-name">{c.requesterName ?? 'Someone'}</strong>
                    <WaitBadge c={c} now={now} />
                  </span>
                  <span className="small break chats-row-last">{c.lastMessage ?? c.subject}</span>
                  <span className="chats-tags">
                    <span className={`chats-tag ${c.source}`}>{chatSourceLabels[c.source]}</span>
                    {c.source === 'website' && !c.verified && <span className="chats-tag">Not verified</span>}
                    {c.offeredToId === me.id && waiting && <span className="chats-tag offer">Offered to you</span>}
                    {c.handoverReason && c.handler === 'person' && waiting && (
                      <span className="chats-tag handover">From the AI agent</span>
                    )}
                  </span>
                  <span className="muted small chats-row-meta">
                    {c.practiceName && <>{c.practiceName} · </>}
                    {c.number}
                    {c.agentName && c.state !== 'waiting' && ` · ${c.agentName}`}
                    {c.state === 'ended' && ` · ${rowTiming(c, now)}`}
                  </span>
                </a>
                {waiting && canTake && (
                  <button
                    type="button"
                    className="primary chats-row-take"
                    disabled={taking !== null}
                    onClick={() => onTake(c)}
                    aria-label={`Take the chat with ${c.requesterName ?? 'this person'}`}
                  >
                    {taking === c.id ? 'Taking…' : c.handler === 'ai' ? 'Step in' : 'Take'}
                  </button>
                )}
              </li>
            );
          })}
        </ul>
      )}
    </div>
  );
}

/** How long they've waited, as a badge: amber while waiting, red once the first reply is overdue. */
function WaitBadge({ c, now }: { c: ChatQueueRow; now: number }) {
  if (c.state === 'ended') return <span className="badge neutral chats-wait">Ended</span>;
  if (c.state === 'active') return <span className="badge ok chats-wait">Live</span>;
  if (c.handler === 'ai') return <span className="badge info chats-wait">AI {formatWait(now - Date.parse(c.startedUtc))}</span>;
  const overdue = now > Date.parse(c.firstReplyDueUtc);
  return (
    <span className={`badge ${overdue ? 'bad' : 'warn'} chats-wait`} title={overdue ? 'First reply overdue' : 'Waiting'}>
      {formatWait(now - Date.parse(c.queuedUtc))}
      <span className="visually-hidden">{overdue ? ' waiting, first reply overdue' : ' waiting'}</span>
    </span>
  );
}

function rowTiming(c: ChatQueueRow, now: number): string {
  if (c.state === 'ended') return `ended ${formatDate(c.endedUtc ?? c.lastActivityUtc)}`;
  if (c.handler === 'ai' && c.state === 'waiting') return `with the assistant for ${formatWait(now - Date.parse(c.startedUtc))}`;
  if (c.state === 'waiting') return `waiting ${formatWait(now - Date.parse(c.queuedUtc))}`;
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
      <button
        type="button"
        role="switch"
        aria-checked={available}
        className={`chats-switch${available ? ' on' : ''}`}
        disabled={busy || presence === null}
        onClick={() => set(available ? 'away' : 'available')}
      >
        <span className="chats-switch-track" aria-hidden="true">
          <span className="chats-switch-thumb" />
        </span>
        <span className="chats-switch-text">
          <strong>{presence === null ? 'Checking…' : available ? 'Available for chats' : 'Away'}</strong>
          <span className="small">{available ? 'New chats can come to you' : 'Turn on to receive chats'}</span>
        </span>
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
          <button type="button" className="secondary" disabled={busy} onClick={() => run(() => chatsApi.end(chat.id))}>
            End the chat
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

      <ChatJourneyCard chatId={chat.id} />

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
