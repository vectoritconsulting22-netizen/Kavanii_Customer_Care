// The Support Command Centre's ticket screen: summary cards, filters, one section per channel (true totals for every
// matching ticket, each loading its own rows), unread markers, quick actions, and the quick view on the right.
// Counts and rows follow the live updates; nothing here reloads the page.

import { useCallback, useEffect, useMemo, useRef, useState, type FormEvent, type MouseEvent as ReactMouseEvent, type ReactNode } from 'react';
import {
  api,
  can,
  canActOnSupport,
  P,
  errorMessage,
  formatDate,
  ticketPriorityLabels,
  ticketSourceLabels,
  type Me,
  type TicketPriority,
  type TicketSource,
} from '../api';
import { useLiveState, useSupportLive } from '../live';
import { ChannelIcon, TimeAgo, quickViewHref, useDeskNotices } from './notifications';
import { useInlineConfirm } from './coreUi';
import { Icon, type IconName } from './shellIcons';
import { PriorityBy, SearchIcon, SeverityTag, TicketStatusBadge, initials, useAgents } from './Support';
import {
  deskStatuses,
  formatLeft,
  deleteAllJunk,
  deleteJunkTicket,
  markJunk,
  markRead,
  markUnread,
  notJunk,
  severities,
  severityLabels,
  slaStateLabels,
  statusLabel,
  type CardCounts,
  type ChannelSummary,
  type DeskDetail,
  type DeskPage,
  type DeskRow,
  type TicketSort,
  type TicketSummary,
} from './supportApi';
import { PropertiesPanel, TicketMain } from './TicketWorkspace';
import './queue.css';

// ---------- Cards ----------

const cards: { view: string; key: keyof CardCounts; label: string; icon: IconName; tone?: 'new' | 'bad' | 'warn' }[] = [
  { view: '', key: 'all', label: 'All tickets', icon: 'ticket' },
  { view: 'new', key: 'new', label: 'New', icon: 'bell', tone: 'new' },
  { view: 'mine', key: 'mine', label: 'My tickets', icon: 'assign-me' },
  { view: 'unassigned', key: 'unassigned', label: 'Unassigned', icon: 'people' },
  { view: 'overdue', key: 'overdue', label: 'Overdue SLA', icon: 'warning', tone: 'bad' },
  { view: 'due-soon', key: 'dueSoon', label: 'Due soon', icon: 'clock', tone: 'warn' },
  { view: 'pending-customer', key: 'pendingCustomer', label: 'Pending customer', icon: 'history' },
  { view: 'escalated', key: 'escalated', label: 'Escalated', icon: 'flag' },
  { view: 'priority-check', key: 'priorityCheck', label: 'AI unsure', icon: 'help' },
];

// ---------- Filters (remembered in this browser; the sort is kept with the account) ----------

interface Filters {
  view: string;
  status: string;
  assignee: string;
  priority: string;
  source: string;
  severity: string;
  sla: string;
  unread: string;
  from: string;
  to: string;
}

const noFilters: Filters = {
  view: '',
  status: 'active',
  assignee: 'anyone',
  priority: '',
  source: '',
  severity: '',
  sla: '',
  unread: '',
  from: '',
  to: '',
};

const filtersKey = 'kb.support.filters';
const groupedKey = 'kb.support.groupByChannel';
const collapsedKey = 'kb.support.collapsedChannels';
const rowsPerChannel = 25; // D8

function readStored<T>(key: string, fallback: T): T {
  try {
    const raw = localStorage.getItem(key);
    return raw === null ? fallback : { ...fallback, ...JSON.parse(raw) };
  } catch {
    return fallback;
  }
}

function store(key: string, value: unknown) {
  try {
    localStorage.setItem(key, typeof value === 'string' ? value : JSON.stringify(value));
  } catch {
    // Private browsing: remembered until the page closes.
  }
}

function paramsOf(f: Filters, search: string): URLSearchParams {
  const p = new URLSearchParams({ status: f.status, assignee: f.assignee });
  if (f.view) p.set('view', f.view);
  if (f.priority) p.set('priority', f.priority);
  if (f.source) p.set('source', f.source);
  if (f.severity) p.set('severity', f.severity);
  if (f.sla) p.set('sla', f.sla);
  if (f.unread) p.set('unread', f.unread);
  if (f.from) p.set('from', f.from);
  if (f.to) p.set('to', f.to);
  if (search) p.set('search', search);
  return p;
}

const sortLabels: Record<TicketSort, string> = {
  activity: 'Latest activity',
  sla: 'SLA due first',
  priority: 'Priority',
  created: 'Newest created',
};

// ---------- The queue ----------

export function TicketQueue({ me, openId, presetView }: { me: Me; openId: string | null; presetView: string | null }) {
  const canAct = canActOnSupport(me);
  const agents = useAgents();
  const notices = useDeskNotices();
  const liveState = useLiveState();

  const [filters, setFilters] = useState<Filters>(() => {
    const saved = readStored<Filters>(filtersKey, noFilters);
    return presetView ? { ...saved, view: presetView } : saved;
  });
  const [search, setSearch] = useState('');
  const [query, setQuery] = useState('');
  const [moreOpen, setMoreOpen] = useState(() =>
    Boolean(filters.source || filters.severity || filters.sla || filters.unread || filters.from || filters.to),
  );
  const [summary, setSummary] = useState<TicketSummary | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [reload, setReload] = useState(0);
  const [localSort, setLocalSort] = useState<TicketSort>('activity');
  const sort = notices?.settings?.notifications.sort ?? localSort;

  const [grouped, setGrouped] = useState(() => {
    try {
      return localStorage.getItem(groupedKey) !== 'off';
    } catch {
      return true;
    }
  });
  const [collapsed, setCollapsed] = useState<TicketSource[]>(() => {
    try {
      const saved = JSON.parse(localStorage.getItem(collapsedKey) ?? '[]');
      return Array.isArray(saved) ? saved : [];
    } catch {
      return [];
    }
  });

  useEffect(() => {
    if (presetView) setFilters((f) => ({ ...f, view: presetView }));
  }, [presetView]);

  useEffect(() => store(filtersKey, filters), [filters]);

  // Search as you type, a moment after the typing stops.
  useEffect(() => {
    const q = search.trim();
    if (q === query) return;
    const timer = window.setTimeout(() => setQuery(q), 350);
    return () => window.clearTimeout(timer);
  }, [search, query]);

  const params = useMemo(() => paramsOf(filters, query), [filters, query]);
  const paramText = params.toString();

  useEffect(() => {
    let cancelled = false;
    api<TicketSummary>(`/api/support/tickets/summary?${paramText}`)
      .then((s) => {
        if (cancelled) return;
        setSummary(s);
        setError(null);
      })
      .catch((e) => !cancelled && setError(errorMessage(e)));
    return () => {
      cancelled = true;
    };
  }, [paramText, reload]);

  // Changes (several at once make one reload), and the agent's own read changes from any of their tabs.
  const timer = useRef<number | null>(null);
  const refresh = useCallback(() => {
    if (timer.current !== null) return;
    timer.current = window.setTimeout(() => {
      timer.current = null;
      setReload((r) => r + 1);
    }, 300);
  }, []);
  useSupportLive((c) => c.kind !== 'presence' && refresh(), refresh, 60000, 15000);

  // Junk: platform owners (support.tickets:delete) clear it out for good.
  const canDelete = can(me, P.ticketsDelete);
  const [askJunk, junkConfirmUi] = useInlineConfirm();
  const [junkMessage, setJunkMessage] = useState<string | null>(null);
  async function deleteAll() {
    setJunkMessage(null);
    if (!(await askJunk('Delete every junk ticket for good?\n\nTheir messages and attachments are removed. This can\'t be undone. ' +
      'Tickets tied to a chat, a callback or a technical case are kept.', { confirmLabel: 'Delete all junk', danger: true })))
      return;
    try {
      const r = await deleteAllJunk();
      setJunkMessage(
        `Deleted ${r.deleted} junk ${r.deleted === 1 ? 'ticket' : 'tickets'}.` +
          (r.kept ? ` ${r.kept} kept (tied to a chat, callback or technical case).` : '') +
          (r.left > r.kept ? ` ${r.left - r.kept} more to go: click Delete all junk again.` : ''),
      );
      refresh();
    } catch (e) {
      setJunkMessage(errorMessage(e));
    }
  }

  function set<K extends keyof Filters>(key: K, value: Filters[K]) {
    setFilters((f) => ({ ...f, [key]: value }));
  }

  const filtered =
    query !== '' ||
    (Object.keys(noFilters) as (keyof Filters)[]).some((k) => filters[k] !== noFilters[k]);

  function clearFilters() {
    setSearch('');
    setQuery('');
    setFilters(noFilters);
  }

  function setGroupedSaved(on: boolean) {
    setGrouped(on);
    store(groupedKey, on ? 'on' : 'off');
  }
  function setCollapsedSaved(next: TicketSource[]) {
    setCollapsed(next);
    store(collapsedKey, next);
  }
  function toggleChannel(source: TicketSource) {
    setCollapsedSaved(collapsed.includes(source) ? collapsed.filter((s) => s !== source) : [...collapsed, source]);
  }

  function changeSort(next: TicketSort) {
    setLocalSort(next);
    const prefs = notices?.settings?.notifications;
    if (prefs) notices!.saveSettings({ ...prefs, sort: next }).catch(() => undefined);
  }

  // The quick view: #/support/q/<id>. Opening one from a toast expands its channel (the agent asked to see it).
  const opener = useRef<HTMLElement | null>(null);
  function open(id: string, event?: ReactMouseEvent) {
    if (event && (event.ctrlKey || event.metaKey)) {
      window.open(`#/support/tickets/${id}`, '_blank', 'noopener');
      return;
    }
    opener.current = document.activeElement as HTMLElement | null;
    window.location.hash = quickViewHref(id);
  }
  function close() {
    window.location.hash = '#/support';
    window.setTimeout(() => opener.current?.focus(), 0);
  }
  const revealed = useRef<string | null>(null);
  const onLoaded = useCallback(
    (t: DeskDetail) => {
      if (revealed.current === t.id) return;
      revealed.current = t.id;
      if (grouped && collapsed.includes(t.source)) setCollapsedSaved(collapsed.filter((s) => s !== t.source));
    },
    // eslint-disable-next-line react-hooks/exhaustive-deps
    [grouped, collapsed],
  );

  const searching = query !== '';
  const channels = summary?.channels ?? [];
  const counts = summary?.cards ?? notices?.summary?.cards ?? null;

  return (
    <div className={`cc${openId ? ' sq-with-view' : ''}`}>
      <section className="card sq-queue" aria-labelledby="queue-heading">
        <div className="dk-card-head">
          <h2 id="queue-heading">Tickets</h2>
          <div className="sq-head-tools">
            <span className={`nc-conn ${liveState}`} role="status">
              <span className="nc-conn-dot" aria-hidden="true" />
              {liveState === 'live' ? 'Live' : liveState === 'reconnecting' ? 'Reconnecting' : 'Offline, checking every 15 s'}
            </span>
            {notices?.enabled && (
              <button type="button" className="secondary sq-small" onClick={notices.openSettings}>
                <Icon name={notices.settings?.notifications.sound ? 'sound' : 'sound-off'} size={16} />
                Notifications
              </button>
            )}
          </div>
        </div>

        <div className="sq-cards" role="group" aria-label="Views">
          {cards.map((c) => {
            const n = counts?.[c.key];
            const on = filters.view === c.view;
            const tone = c.tone && n ? ` ${c.tone}` : '';
            return (
              <button
                key={c.key}
                type="button"
                className={`sq-card${on ? ' on' : ''}${tone}`}
                aria-pressed={on}
                onClick={() => set('view', on && c.view !== '' ? '' : c.view)}
              >
                <span className="sq-card-label">
                  <Icon name={c.icon} size={14} />
                  {c.label}
                </span>
                <span className="sq-card-count">{n ?? '–'}</span>
              </button>
            );
          })}
        </div>

        <form
          className="dk-toolbar sq-toolbar"
          role="search"
          onSubmit={(e: FormEvent) => {
            e.preventDefault();
            setQuery(search.trim());
          }}
        >
          <div className="dk-search">
            <label htmlFor="ticket-search" className="visually-hidden">
              Search by ticket number, subject, practice, name or email
            </label>
            <SearchIcon />
            <input
              id="ticket-search"
              type="search"
              placeholder="Search KAV-2026-000123, subject, practice or email"
              value={search}
              onChange={(e) => setSearch(e.target.value)}
            />
          </div>
          <Select id="f-status" label="Status" value={filters.status} onChange={(v) => set('status', v)}>
            <option value="active">Active (not resolved)</option>
            {deskStatuses.map((s) => (
              <option key={s} value={s}>
                {statusLabel(s)}
              </option>
            ))}
            <option value="all">All</option>
          </Select>
          <Select id="f-assignee" label="Assigned to" value={filters.assignee} onChange={(v) => set('assignee', v)}>
            <option value="anyone">Anyone</option>
            <option value="me">Me</option>
            <option value="none">Nobody yet</option>
            {agents.map((a) => (
              <option key={a.id} value={a.id}>
                {a.name}
              </option>
            ))}
          </Select>
          <Select id="f-priority" label="Priority" value={filters.priority} onChange={(v) => set('priority', v)}>
            <option value="">Any</option>
            {(Object.keys(ticketPriorityLabels) as TicketPriority[]).map((p) => (
              <option key={p} value={p}>
                {ticketPriorityLabels[p]}
              </option>
            ))}
          </Select>
          <Select id="f-sort" label="Sort" value={sort} onChange={(v) => changeSort(v as TicketSort)}>
            {(Object.keys(sortLabels) as TicketSort[]).map((s) => (
              <option key={s} value={s}>
                {sortLabels[s]}
              </option>
            ))}
          </Select>
          <button
            type="button"
            className={`secondary sq-small${moreOpen ? ' on' : ''}`}
            aria-expanded={moreOpen}
            aria-controls="sq-more"
            onClick={() => setMoreOpen(!moreOpen)}
          >
            <Icon name="funnel" size={15} />
            More filters
          </button>
          {filtered && (
            <button type="button" className="link dk-clear" onClick={clearFilters}>
              Clear all filters
            </button>
          )}
          {moreOpen && (
            <div id="sq-more" className="sq-more">
              <Select id="f-source" label="Channel" value={filters.source} onChange={(v) => set('source', v)}>
                <option value="">Any</option>
                {(Object.keys(ticketSourceLabels) as TicketSource[]).map((s) => (
                  <option key={s} value={s}>
                    {ticketSourceLabels[s]}
                  </option>
                ))}
              </Select>
              <Select id="f-severity" label="Severity" value={filters.severity} onChange={(v) => set('severity', v)}>
                <option value="">Any</option>
                {severities.map((s) => (
                  <option key={s} value={s}>
                    {severityLabels[s]}
                  </option>
                ))}
              </Select>
              <Select id="f-sla" label="SLA" value={filters.sla} onChange={(v) => set('sla', v)}>
                <option value="">Any</option>
                <option value="overdue">Overdue</option>
                <option value="due-soon">Due soon</option>
                <option value="on-track">On track</option>
                <option value="none">No SLA running</option>
              </Select>
              <Select id="f-unread" label="Unread" value={filters.unread} onChange={(v) => set('unread', v)}>
                <option value="">Read or unread</option>
                <option value="any">Unread only</option>
                <option value="new">New tickets</option>
                <option value="reply">New customer replies</option>
              </Select>
              <div className="dk-filter">
                <label htmlFor="f-from">Created from</label>
                <input id="f-from" type="date" value={filters.from} onChange={(e) => set('from', e.target.value)} />
              </div>
              <div className="dk-filter">
                <label htmlFor="f-to">to</label>
                <input id="f-to" type="date" value={filters.to} onChange={(e) => set('to', e.target.value)} />
              </div>
            </div>
          )}
        </form>

        {error && (
          <p className="error" role="alert">
            {error}
          </p>
        )}
        {!summary && !error && <p className="dk-loading">Loading tickets…</p>}

        {summary && summary.total === 0 && (
          <div className="dk-empty">
            <p className="dk-empty-title">{filtered ? 'No tickets match' : 'Nothing here right now'}</p>
            <p className="muted small">
              {filtered
                ? searching
                  ? `Nothing matches “${query}” with these filters.`
                  : 'Try another view, or clear the filters.'
                : 'New tickets appear here as they arrive, with a notification.'}
            </p>
            {filtered && (
              <button type="button" className="secondary" onClick={clearFilters}>
                Clear all filters
              </button>
            )}
          </div>
        )}

        {junkConfirmUi}
        {junkMessage && (
          <p className="small sq-message" role="status">
            {junkMessage}
          </p>
        )}
        {summary && summary.total > 0 && (
          <>
            <div className="dk-count-row">
              <p className="muted small dk-count" role="status">
                {summary.total} {summary.total === 1 ? 'ticket' : 'tickets'}
                {filtered ? ' match' : ''}, unread first, then {sortLabels[sort].toLowerCase()}
                {grouped ? ', by channel.' : '.'}
              </p>
              <div className="dk-group-actions">
                {filters.status === 'junk' && canDelete && (
                  <button type="button" className="link sq-danger-link" onClick={deleteAll}>
                    <Icon name="trash" size={14} />
                    Delete all junk
                  </button>
                )}
                {grouped && (
                  <>
                    <button type="button" className="link" onClick={() => setCollapsedSaved([])}>
                      Expand all
                    </button>
                    <button type="button" className="link" onClick={() => setCollapsedSaved(channels.map((c) => c.source))}>
                      Collapse all
                    </button>
                  </>
                )}
                <label className="dk-group-switch">
                  <input type="checkbox" checked={grouped} onChange={(e) => setGroupedSaved(e.target.checked)} />
                  Group by channel
                </label>
              </div>
            </div>

            {grouped ? (
              <div className="sq-channels">
                {channels.map((c) => (
                  <ChannelSection
                    key={c.source}
                    channel={c}
                    // While searching, channels with matches open up (without changing what's remembered).
                    open={searching || !collapsed.includes(c.source)}
                    onToggle={() => toggleChannel(c.source)}
                    params={paramText}
                    sort={sort}
                    reload={reload}
                    arrival={notices?.arrivals[c.source]}
                    selectedId={openId}
                    onOpen={open}
                    me={me}
                    canAct={canAct}
                    onChanged={refresh}
                  />
                ))}
              </div>
            ) : (
              <FlatList
                params={paramText}
                sort={sort}
                reload={reload}
                selectedId={openId}
                onOpen={open}
                me={me}
                canAct={canAct}
                onChanged={refresh}
              />
            )}
          </>
        )}
      </section>

      {openId && <QuickView key={openId} id={openId} me={me} onClose={close} onLoaded={onLoaded} />}
    </div>
  );
}

function Select({
  id,
  label,
  value,
  onChange,
  children,
}: {
  id: string;
  label: string;
  value: string;
  onChange: (v: string) => void;
  children: ReactNode;
}) {
  return (
    <div className="dk-filter">
      <label htmlFor={id}>{label}</label>
      <select id={id} value={value} onChange={(e) => onChange(e.target.value)}>
        {children}
      </select>
    </div>
  );
}

// ---------- One channel ----------

interface RowsProps {
  params: string;
  sort: TicketSort;
  reload: number;
  selectedId: string | null;
  onOpen: (id: string, event?: ReactMouseEvent) => void;
  me: Me;
  canAct: boolean;
  onChanged: () => void;
}

function ChannelSection({
  channel: c,
  open,
  onToggle,
  arrival,
  ...rows
}: RowsProps & { channel: ChannelSummary; open: boolean; onToggle: () => void; arrival?: number }) {
  // A new ticket just arrived here: the header pulses for a few seconds (the violet stays while any are new).
  const [pulse, setPulse] = useState(false);
  useEffect(() => {
    if (!arrival || Date.now() - arrival > 10000) return;
    setPulse(true);
    const timer = window.setTimeout(() => setPulse(false), 6000);
    return () => window.clearTimeout(timer);
  }, [arrival]);

  const label = ticketSourceLabels[c.source] ?? c.source;
  const marked = Math.max(0, c.unread - c.new - c.replies);
  const id = `ch-${c.source}`;
  return (
    <section className={`sq-channel${c.new > 0 ? ' hot' : ''}${pulse ? ' pulse' : ''}`} aria-labelledby={`${id}-head`}>
      <h3 className="sq-channel-head" id={`${id}-head`}>
        <button type="button" aria-expanded={open} aria-controls={`${id}-rows`} onClick={onToggle}>
          <span className={`dk-chevron${open ? ' open' : ''}`} aria-hidden="true" />
          <span className="sq-channel-name">
            <ChannelIcon source={c.source} />
            {label}
          </span>
          <span className="sq-channel-count">
            {c.total} {c.total === 1 ? 'ticket' : 'tickets'}
          </span>
          {c.new > 0 && <span className="sq-tag new">{c.new} NEW</span>}
          {c.replies > 0 && (
            <span className="sq-tag reply">
              {c.replies} new {c.replies === 1 ? 'reply' : 'replies'}
            </span>
          )}
          {marked > 0 && <span className="sq-tag marked">{marked} unread</span>}
          {c.unassigned > 0 && <span className="sq-tag none">{c.unassigned} unassigned</span>}
          {c.overdue > 0 && (
            <span className="sq-tag bad">
              <Icon name="warning" size={12} />
              {c.overdue} overdue
            </span>
          )}
          {c.dueSoon > 0 && <span className="sq-tag warn">{c.dueSoon} due soon</span>}
          <span className="sq-channel-when muted small">{c.latestUtc ? <TimeAgo utc={c.latestUtc} /> : null}</span>
        </button>
      </h3>
      {open && (
        <div id={`${id}-rows`}>
          <ChannelRows source={c.source} total={c.total} {...rows} />
        </div>
      )}
    </section>
  );
}

function useRows(path: string | null, reload: number) {
  const [data, setData] = useState<DeskPage | null>(null);
  const [fetchedAt, setFetchedAt] = useState(() => Date.now());
  const [error, setError] = useState<string | null>(null);
  const [loading, setLoading] = useState(false);
  useEffect(() => {
    if (!path) return;
    let cancelled = false;
    setLoading(true);
    api<DeskPage>(path)
      .then((r) => {
        if (cancelled) return;
        setData(r);
        setFetchedAt(Date.now());
        setError(null);
      })
      .catch((e) => !cancelled && setError(errorMessage(e)))
      .finally(() => !cancelled && setLoading(false));
    return () => {
      cancelled = true;
    };
  }, [path, reload]);
  return { data, setData, fetchedAt, error, loading };
}

function ChannelRows({ source, total, params, sort, reload, ...rest }: RowsProps & { source: TicketSource; total: number }) {
  const [limit, setLimit] = useState(rowsPerChannel);
  const path = `/api/support/tickets?${params}&source=${source}&page=1&pageSize=${limit}&sort=${sort}&unreadFirst=true`;
  const { data, setData, fetchedAt, error, loading } = useRows(path, reload);
  if (error)
    return (
      <p className="error sq-pad" role="alert">
        {error}
      </p>
    );
  if (!data) return <p className="dk-loading sq-pad">Loading…</p>;
  return (
    <>
      <TicketTable rows={data.items} fetchedAt={fetchedAt} stale={loading} onRow={(r) => setData({ ...data, items: r })} {...rest} />
      {data.items.length < total && limit < 200 && (
        <p className="sq-more-rows">
          <button type="button" className="secondary sq-small" onClick={() => setLimit((l) => Math.min(200, l + rowsPerChannel))}>
            Show {Math.min(rowsPerChannel, total - data.items.length)} more
          </button>
          <span className="muted small">
            {data.items.length} of {total}
          </span>
        </p>
      )}
    </>
  );
}

function FlatList({ params, sort, reload, ...rest }: RowsProps) {
  const [page, setPage] = useState(1);
  useEffect(() => setPage(1), [params, sort]);
  const path = `/api/support/tickets?${params}&page=${page}&pageSize=50&sort=${sort}&unreadFirst=true`;
  const { data, setData, fetchedAt, error, loading } = useRows(path, reload);
  if (error)
    return (
      <p className="error" role="alert">
        {error}
      </p>
    );
  if (!data) return <p className="dk-loading">Loading…</p>;
  const pages = Math.max(1, Math.ceil(data.total / data.pageSize));
  return (
    <>
      <TicketTable rows={data.items} fetchedAt={fetchedAt} stale={loading} showChannel onRow={(r) => setData({ ...data, items: r })} {...rest} />
      {pages > 1 && (
        <div className="row pager">
          <button type="button" className="secondary" disabled={page <= 1} onClick={() => setPage((p) => p - 1)}>
            Previous
          </button>
          <span>
            Page {page} of {pages}
          </span>
          <button type="button" className="secondary" disabled={page >= pages} onClick={() => setPage((p) => p + 1)}>
            Next
          </button>
        </div>
      )}
    </>
  );
}

// ---------- Rows ----------

/** The time now, every 30 seconds, so SLA countdowns move without reloading. */
function useNow(): number {
  const [now, setNow] = useState(() => Date.now());
  useEffect(() => {
    const timer = window.setInterval(() => setNow(Date.now()), 30000);
    return () => window.clearInterval(timer);
  }, []);
  return now;
}

function TicketTable({
  rows,
  fetchedAt,
  stale,
  showChannel,
  onRow,
  selectedId,
  onOpen,
  me,
  canAct,
  onChanged,
}: Omit<RowsProps, 'params' | 'sort' | 'reload'> & {
  rows: DeskRow[];
  fetchedAt: number;
  stale: boolean;
  showChannel?: boolean;
  onRow: (rows: DeskRow[]) => void;
}) {
  const now = useNow();
  const [message, setMessageState] = useState<{ text: string; undo?: DeskRow } | null>(null);
  const setMessage = (text: string | null, undo?: DeskRow) => setMessageState(text === null ? null : { text, undo });
  const canDelete = can(me, P.ticketsDelete);
  const [ask, confirmUi] = useInlineConfirm();

  // Bring the open ticket into view (from a toast, it may be further down).
  useEffect(() => {
    if (!selectedId) return;
    document.getElementById(`row-${selectedId}`)?.scrollIntoView({ block: 'nearest' });
  }, [selectedId, rows]);

  function update(id: string, change: Partial<DeskRow>) {
    onRow(rows.map((r) => (r.id === id ? { ...r, ...change } : r)));
  }

  async function assignToMe(t: DeskRow) {
    setMessage(null);
    try {
      await api(`/api/support/tickets/${t.id}/assign`, { method: 'POST', body: { staffId: me.id } });
      update(t.id, { assigneeId: me.id, assigneeName: me.name });
      setMessage(`${t.number} is yours now.`);
      onChanged();
    } catch (e) {
      setMessage(errorMessage(e));
    }
  }

  async function toggleRead(t: DeskRow) {
    setMessage(null);
    try {
      if (t.unread) {
        await markRead(t.id);
        update(t.id, { unread: null });
      } else {
        await markUnread(t.id);
        update(t.id, { unread: 'unread' });
      }
      onChanged();
    } catch (e) {
      setMessage(errorMessage(e));
    }
  }

  function without(id: string) {
    onRow(rows.filter((r) => r.id !== id));
  }

  async function junk(t: DeskRow) {
    setMessage(null);
    try {
      await markJunk(t.id);
      without(t.id);
      setMessage(`${t.number} moved to Junk. Nothing was sent to the sender.`, t);
      onChanged();
    } catch (e) {
      setMessage(errorMessage(e));
    }
  }

  async function restore(t: DeskRow, undoing = false) {
    setMessage(null);
    try {
      await notJunk(t.id);
      if (!undoing) without(t.id);
      setMessage(`${t.number} is back in the queue.`);
      onChanged();
    } catch (e) {
      setMessage(errorMessage(e));
    }
  }

  async function remove(t: DeskRow) {
    setMessage(null);
    if (!(await ask(`Delete ${t.number} for good?\n\n"${t.subject}" and all its messages and attachments are removed. This can't be undone.`, {
      confirmLabel: 'Delete for good',
      danger: true,
    })))
      return;
    try {
      await deleteJunkTicket(t.id);
      without(t.id);
      setMessage(`Deleted ${t.number}.`);
      onChanged();
    } catch (e) {
      setMessage(errorMessage(e));
    }
  }

  return (
    <>
      {confirmUi}
      {message && (
        <p className="small sq-pad sq-message" role="status">
          {message.text}
          {message.undo && (
            <button type="button" className="link" onClick={() => restore(message.undo!, true)}>
              Undo
            </button>
          )}
        </p>
      )}
      <table className={`responsive dk-table sq-table${stale ? ' dk-stale' : ''}`}>
        <thead>
          <tr>
            <th scope="col" className="sq-col-dot">
              <span className="visually-hidden">Unread</span>
            </th>
            <th scope="col">Ticket</th>
            <th scope="col">Status</th>
            <th scope="col">Severity</th>
            <th scope="col">Priority</th>
            <th scope="col">SLA</th>
            <th scope="col">Assigned to</th>
            <th scope="col">Last activity</th>
            <th scope="col" className="sq-col-actions">
              <span className="visually-hidden">Actions</span>
            </th>
          </tr>
        </thead>
        <tbody>
          {rows.map((t) => {
            const selected = t.id === selectedId;
            return (
              <tr
                key={t.id}
                id={`row-${t.id}`}
                className={`dk-row sq-row${t.unread ? ' unread' : ''}${selected ? ' selected' : ''}`}
                aria-current={selected ? 'true' : undefined}
                onClick={(e) => {
                  if ((e.target as HTMLElement).closest('a, button, input, select, label')) return;
                  if (window.getSelection()?.toString()) return;
                  onOpen(t.id, e);
                }}
              >
                <td data-label="Unread" className="sq-col-dot">
                  {t.unread && <span className="sq-dot" title="Unread" aria-hidden="true" />}
                </td>
                <td data-label="Ticket" className="dk-ticket-cell">
                  <span className="dk-ref">
                    {t.number}
                    <UnreadBadge kind={t.unread} />
                  </span>
                  <a
                    href={quickViewHref(t.id)}
                    className="dk-subject"
                    onClick={(e) => {
                      e.preventDefault();
                      onOpen(t.id, e);
                    }}
                  >
                    {t.subject}
                  </a>
                  <span className="dk-requester">
                    {t.practiceName ?? 'No practice linked'}
                    <span className="muted">
                      {' · '}
                      {t.requesterName ?? t.requesterEmail ?? 'Unknown requester'}
                      {showChannel && ` · ${ticketSourceLabels[t.source]}`}
                      {t.chatState === 'waiting' && ' · chat waiting'}
                      {t.chatState === 'active' && ' · chat in progress'}
                    </span>
                  </span>
                </td>
                <td data-label="Status">
                  <TicketStatusBadge status={t.status} />
                </td>
                <td data-label="Severity">
                  <SeverityTag severity={t.severity} />
                </td>
                <td data-label="Priority">
                  <PriorityFlag priority={t.priority} info={t.priorityInfo} />
                </td>
                <td data-label="SLA">
                  <SlaLive row={t} elapsedMinutes={Math.floor((now - fetchedAt) / 60000)} />
                </td>
                <td data-label="Assigned to">
                  {t.assigneeName ? (
                    <span className="dk-person">
                      <span className="dk-avatar sm" aria-hidden="true">
                        {initials(t.assigneeName)}
                      </span>
                      {t.assigneeId === me.id ? 'Me' : t.assigneeName}
                    </span>
                  ) : (
                    <span className="sq-tag none">
                      <Icon name="people" size={12} />
                      Unassigned
                    </span>
                  )}
                </td>
                <td data-label="Last activity" className="dk-when" title={formatDate(t.updatedUtc)}>
                  <TimeAgo utc={t.updatedUtc} />
                </td>
                <td data-label="Actions" className="sq-col-actions">
                  <span className="sq-actions">
                    {canAct && t.assigneeId !== me.id && (
                      <button type="button" className="sq-icon" title="Assign to me" onClick={() => assignToMe(t)}>
                        <Icon name="assign-me" size={15} />
                        <span className="visually-hidden">Assign {t.number} to me</span>
                      </button>
                    )}
                    <button
                      type="button"
                      className="sq-icon"
                      title={t.unread ? 'Mark as read' : 'Mark as unread'}
                      onClick={() => toggleRead(t)}
                    >
                      <Icon name={t.unread ? 'check' : 'eye'} size={15} />
                      <span className="visually-hidden">
                        Mark {t.number} as {t.unread ? 'read' : 'unread'}
                      </span>
                    </button>
                    <a className="sq-icon" href={`#/support/tickets/${t.id}`} title="Open the full ticket">
                      <Icon name="window" size={15} />
                      <span className="visually-hidden">Open {t.number} in the full ticket workspace</span>
                    </a>
                    {canAct && t.status !== 'junk' && (
                      <button type="button" className="sq-icon" title="Mark as junk" onClick={() => junk(t)}>
                        <Icon name="junk" size={15} />
                        <span className="visually-hidden">Mark {t.number} as junk</span>
                      </button>
                    )}
                    {canAct && t.status === 'junk' && (
                      <button type="button" className="sq-icon" title="Not junk: put it back in the queue" onClick={() => restore(t)}>
                        <Icon name="restore" size={15} />
                        <span className="visually-hidden">{t.number} isn't junk: put it back in the queue</span>
                      </button>
                    )}
                    {canDelete && t.status === 'junk' && (
                      <button type="button" className="sq-icon danger" title="Delete for good" onClick={() => remove(t)}>
                        <Icon name="trash" size={15} />
                        <span className="visually-hidden">Delete {t.number} for good</span>
                      </button>
                    )}
                  </span>
                </td>
              </tr>
            );
          })}
        </tbody>
      </table>
    </>
  );
}

export function UnreadBadge({ kind }: { kind: DeskRow['unread'] }) {
  if (!kind) return null;
  if (kind === 'new') return <span className="sq-tag new">NEW</span>;
  if (kind === 'reply') return <span className="sq-tag reply">NEW REPLY</span>;
  return <span className="sq-tag marked">Unread</span>;
}

/** A flag and the word: red for urgent, orange for high, amber dot for medium, plain for low. */
function PriorityFlag({ priority, info }: { priority: TicketPriority; info: DeskRow['priorityInfo'] }) {
  const label = ticketPriorityLabels[priority];
  return (
    <span className={`sq-priority ${priority}`}>
      <span className="sq-priority-label">
        {priority === 'urgent' || priority === 'high' ? (
          <Icon name="flag" size={13} />
        ) : priority === 'medium' ? (
          <span className="sq-priority-dot" aria-hidden="true" />
        ) : null}
        {priority === 'none' ? <span className="muted">None</span> : label}
      </span>
      <PriorityBy info={info} />
    </span>
  );
}

/** The SLA clock that matters next, counting down between reloads: green on track, orange due soon, red overdue. */
function SlaLive({ row, elapsedMinutes }: { row: DeskRow; elapsedMinutes: number }) {
  const { sla } = row;
  if (sla.state === 'none') return <span className="muted small">No SLA</span>;
  const running = sla.minutesLeft !== null && (sla.state === 'running' || sla.state === 'due-soon' || sla.state === 'overdue');
  if (!running) return <span className={`sla-chip ${sla.state === 'breached' ? 'bad' : 'neutral'}`}>{slaStateLabels[sla.state]}</span>;
  const left = sla.minutesLeft! - (sla.pausedUtc ? 0 : elapsedMinutes);
  const tone = left < 0 ? 'bad' : left < 30 ? 'warn' : 'ok';
  return (
    <span className={`sla-chip ${tone}`}>
      <Icon name={left < 0 ? 'warning' : 'clock'} size={12} />
      <span className="visually-hidden">{left < 0 ? 'Overdue: ' : left < 30 ? 'Due soon: ' : 'On track: '}</span>
      {formatLeft(left)}
    </span>
  );
}

// ---------- The quick view ----------

function QuickView({ id, me, onClose, onLoaded }: { id: string; me: Me; onClose: () => void; onLoaded: (t: DeskDetail) => void }) {
  const canAct = canActOnSupport(me);
  const agents = useAgents();
  const [ticket, setTicket] = useState<DeskDetail | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [tab, setTab] = useState<'conversation' | 'details'>('conversation');
  const [message, setMessage] = useState<string | null>(null);
  const heading = useRef<HTMLHeadingElement>(null);

  const load = useCallback(() => {
    api<DeskDetail>(`/api/support/tickets/${id}`)
      .then((t) => {
        setTicket(t);
        setError(null);
        // Viewed: read, for this agent only. Expanding a channel or seeing a toast never does this.
        if (document.visibilityState === 'visible') markRead(t.id);
      })
      .catch((e) => setError(errorMessage(e)));
  }, [id]);

  useEffect(load, [load]);
  useEffect(() => {
    if (ticket) onLoaded(ticket);
  }, [ticket, onLoaded]);
  useEffect(() => {
    heading.current?.focus();
  }, [ticket?.id]);
  useSupportLive((c) => ((c.kind === 'ticket' && c.id === id) || c.kind === 'chat' ? load() : undefined), load, 60000, 15000);

  useEffect(() => {
    const onKey = (e: KeyboardEvent) => {
      if (e.key !== 'Escape' || e.defaultPrevented) return;
      if ((e.target as HTMLElement).closest('textarea, input, select, [role="alertdialog"], dialog')) return;
      onClose();
    };
    window.addEventListener('keydown', onKey);
    return () => window.removeEventListener('keydown', onKey);
  }, [onClose]);

  async function assignToMe() {
    if (!ticket) return;
    setMessage(null);
    try {
      setTicket(await api<DeskDetail>(`/api/support/tickets/${ticket.id}/assign`, { method: 'POST', body: { staffId: me.id } }));
      setMessage('Assigned to you.');
    } catch (e) {
      setMessage(errorMessage(e));
    }
  }

  async function unread() {
    if (!ticket) return;
    try {
      await markUnread(ticket.id);
      onClose();
    } catch (e) {
      setMessage(errorMessage(e));
    }
  }

  return (
    <aside className="sq-view" aria-labelledby="sq-view-title">
      <header className="sq-view-head">
        <div className="sq-view-meta">
          {ticket && (
            <>
              <span className="dk-ref">{ticket.number}</span>
              <span className="muted small">
                <ChannelIcon source={ticket.source} size={13} /> {ticketSourceLabels[ticket.source]} ·{' '}
                <TimeAgo utc={ticket.createdUtc} />
              </span>
            </>
          )}
        </div>
        <button type="button" className="top-icon-button sq-view-close" onClick={onClose} aria-label="Close the quick view">
          <Icon name="close" size={18} />
        </button>
        <h2 id="sq-view-title" ref={heading} tabIndex={-1} className="visually-hidden">
          {ticket ? `Quick view: ${ticket.number} ${ticket.subject}` : 'Quick view'}
        </h2>
        {ticket && (
          <div className="sq-view-actions">
            {canAct && ticket.assigneeId !== me.id && (
              <button type="button" className="primary sq-small" onClick={assignToMe}>
                <Icon name="assign-me" size={15} />
                Assign to me
              </button>
            )}
            <button type="button" className="secondary sq-small" onClick={unread}>
              <Icon name="eye" size={15} />
              Mark as unread
            </button>
            <a className="dk-button secondary sq-small" href={`#/support/tickets/${ticket.id}`}>
              <Icon name="window" size={15} />
              Open full ticket
            </a>
          </div>
        )}
        {message && (
          <p className="small" role="status">
            {message}
          </p>
        )}
        <div className="sq-view-tabs" role="tablist" aria-label="Quick view">
          <button type="button" role="tab" aria-selected={tab === 'conversation'} onClick={() => setTab('conversation')}>
            Conversation and actions
          </button>
          <button type="button" role="tab" aria-selected={tab === 'details'} onClick={() => setTab('details')}>
            Details, SLA and AI
          </button>
        </div>
      </header>
      <div className="sq-view-body">
        {error && (
          <p className="error sq-pad" role="alert">
            {error}
          </p>
        )}
        {!ticket && !error && <p className="sq-pad" aria-busy="true">Loading the ticket…</p>}
        {ticket && tab === 'conversation' && (
          <TicketMain me={me} ticket={ticket} canAct={canAct} onChange={setTicket} reload={load} />
        )}
        {ticket && tab === 'details' && (
          <PropertiesPanel ticket={ticket} agents={agents} canAct={canAct} onChange={setTicket} />
        )}
      </div>
    </aside>
  );
}
