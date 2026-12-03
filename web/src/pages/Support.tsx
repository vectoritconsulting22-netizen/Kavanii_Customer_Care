import { useCallback, useEffect, useState, type FormEvent, type MouseEvent } from 'react';
import { api, P, can, canActOnSupport, errorMessage, formatDate, ticketSourceLabels, ticketPriorityLabels, type Agent, type ImportResult, type Macro, type Me, type PracticeOption, type PracticeSummary, type TicketMessage, type TicketPriority } from '../api';
import { useSupportLive } from '../live';
import { TicketWorkspace } from './TicketWorkspace';
import { CategoriesView, RulesView, SlaView, TeamView } from './supportAdmin';
import {
  deskStatuses,
  formatLeft,
  severityLabels,
  slaStateLabels,
  slaTone,
  statusLabel,
  statusTone,
  type DeskDetail,
  type DeskPage,
  type DeskRow,
  prioritySourceLabels,
} from './supportApi';
import './desk.css';

const adminSections = ['rules', 'team', 'sla', 'categories'] as const;
type AdminSection = (typeof adminSections)[number];

export function SupportPage({ me, subPath }: { me: Me; subPath: string }) {
  const [section, id] = subPath.split('/');
  const view =
    section === 'import'
      ? 'import'
      : section === 'macros'
        ? 'macros'
        : adminSections.includes(section as AdminSection)
          ? (section as AdminSection)
          : section === 'tickets' && id
            ? 'ticket'
            : 'queue';
  const isAdmin = can(me, P.deskSettings);

  // The ticket screen is the full-width three-pane desk.
  if (view === 'ticket') return <TicketWorkspace me={me} id={id} />;

  return (
    <>
      <header className="dk-page-head">
        <div className="dk-page-title">
          <h1>Support desk</h1>
          <p className="dk-purpose">{viewPurpose[view]}</p>
        </div>
        <div className="dk-page-actions">
          <a className="dk-button secondary" href="#/chats">
            Open chats
          </a>
          <a className="dk-button secondary" href="#/knowledge">
            Knowledge base
          </a>
        </div>
      </header>
      <nav aria-label="Support desk" className="tabs">
        <a href="#/support" aria-current={view === 'queue' ? 'page' : undefined}>
          Tickets
        </a>
        <a href="#/chats">Chats</a>
        <a href="#/support/macros" aria-current={view === 'macros' ? 'page' : undefined}>
          Macros
        </a>
        <a href="#/support/rules" aria-current={view === 'rules' ? 'page' : undefined}>
          Assignment rules
        </a>
        <a href="#/support/team" aria-current={view === 'team' ? 'page' : undefined}>
          Team
        </a>
        <a href="#/support/sla" aria-current={view === 'sla' ? 'page' : undefined}>
          SLA targets
        </a>
        <a href="#/support/categories" aria-current={view === 'categories' ? 'page' : undefined}>
          Categories
        </a>
        {isAdmin && (
          <a href="#/support/import" aria-current={view === 'import' ? 'page' : undefined}>
            Import from Zoho Desk
          </a>
        )}
      </nav>
      {!canActOnSupport(me) && (
        <p className="notice dk-gap">You can look at tickets. Only Support staff and Admins can reply or make changes.</p>
      )}
      {view === 'queue' && <TicketQueue />}
      {view === 'macros' && <MacrosView canAct={canActOnSupport(me)} />}
      {view === 'rules' && <RulesView canEdit={isAdmin} />}
      {view === 'team' && <TeamView canEdit={isAdmin} />}
      {view === 'sla' && <SlaView canEdit={isAdmin} />}
      {view === 'categories' && <CategoriesView canEdit={isAdmin} />}
      {view === 'import' && (isAdmin ? <ImportView /> : <p>Only Admins can import tickets.</p>)}
    </>
  );
}

const viewPurpose: Record<string, string> = {
  queue: 'Every ticket from Kavanii, email and chat, newest activity first, with its SLA clock.',
  macros: 'Saved replies the team can drop into a ticket and edit before sending.',
  rules: 'Who new tickets go to, tried in order until one matches.',
  team: 'Who is on the desk, their teams, skills and workload.',
  sla: 'How quickly each severity must be answered and resolved.',
  categories: 'The categories triage suggests, and the words that point to them.',
  import: 'Bring old tickets across from a Zoho Desk export.',
};

/** Initials for an avatar: "Desk Tester" → "DT". */
export function initials(name: string | null | undefined): string {
  const parts = (name ?? '').replace(/[^\p{L}\p{N}\s]/gu, ' ').trim().split(/\s+/).filter(Boolean);
  if (parts.length === 0) return '?';
  return ((parts[0][0] ?? '') + (parts.length > 1 ? parts[parts.length - 1][0] : '')).toUpperCase();
}

/** Makes a whole table row open its link, while the real link inside stays the keyboard and screen reader target. */
export function rowOpens(href: string) {
  return (event: MouseEvent<HTMLElement>) => {
    if ((event.target as HTMLElement).closest('a, button, input, select, textarea, label, summary')) return;
    if (window.getSelection()?.toString()) return;
    if (event.ctrlKey || event.metaKey) window.open(href, '_blank', 'noopener');
    else window.location.hash = href;
  };
}

function ClockIcon() {
  return (
    <svg aria-hidden="true" width="12" height="12" viewBox="0 0 16 16" fill="none" stroke="currentColor" strokeWidth="1.8">
      <circle cx="8" cy="8" r="6.5" />
      <path d="M8 4.5V8l2.5 1.5" strokeLinecap="round" />
    </svg>
  );
}

export function TicketStatusBadge({ status }: { status: string }) {
  return <span className={`badge ${statusTone(status)}`}>{statusLabel(status)}</span>;
}

/** S1 to S4 as a small badge in the severity's tone; the full label on hover, or shown with withLabel. */
export function SeverityTag({ severity, withLabel }: { severity: string; withLabel?: boolean }) {
  const label = severityLabels[severity as keyof typeof severityLabels];
  return (
    <span className={`severity ${severity}`} title={label}>
      {withLabel && label ? label : severity.toUpperCase()}
    </span>
  );
}

/** The SLA clock that matters next, as a chip: amber under 30 minutes, red when overdue. */
export function SlaMark({ row }: { row: Pick<DeskRow, 'sla'> }) {
  const { sla } = row;
  if (sla.state === 'none') return <span className="muted small">No SLA</span>;
  const live = sla.minutesLeft !== null && (sla.state === 'running' || sla.state === 'due-soon' || sla.state === 'overdue');
  let tone = slaTone(sla.state);
  if (live && sla.minutesLeft! < 0) tone = 'bad';
  else if (live && sla.minutesLeft! < 30) tone = 'warn';
  return (
    <span className={`sla-chip ${tone}`}>
      <ClockIcon />
      {live ? formatLeft(sla.minutesLeft!) : slaStateLabels[sla.state]}
    </span>
  );
}

const priorityTone: Record<TicketPriority, string> = { none: 'neutral', low: 'neutral', medium: 'info', high: 'warn', urgent: 'bad' };

/** A coloured dot for the priority (nothing for "none"), with the word for screen readers or on request. */
/** "AI", "agent" or "check" beside the priority in the queue: who set it, and whether an agent still needs to. */
function PriorityBy({ info }: { info: DeskRow['priorityInfo'] }) {
  if (!info?.source) return null;
  if (info.checkNeeded)
    return (
      <span className="priority-by check" title="The AI wasn't sure how urgent this is. An agent is to set the priority.">
        Check
      </span>
    );
  return (
    <span className="priority-by" title={prioritySourceLabels[info.source]}>
      {info.source === 'ai' ? '✦ AI' : info.source === 'agent' ? 'Agent' : 'Rules'}
    </span>
  );
}

export function PriorityMark({ priority, withLabel, badge }: { priority: TicketPriority; withLabel?: boolean; badge?: boolean }) {
  if (badge)
    return priority === 'none' ? (
      <span className="muted small">None</span>
    ) : (
      <span className={`badge ${priorityTone[priority]} priority ${priority}`}>
        <span aria-hidden="true" className="priority-dot" />
        {ticketPriorityLabels[priority]}
        <span className="visually-hidden"> priority</span>
      </span>
    );
  if (priority === 'none') return withLabel ? <span>No priority</span> : null;
  return (
    <span className={`priority ${priority}`}>
      <span aria-hidden="true" className="priority-dot" />
      <span className={withLabel ? undefined : 'visually-hidden'}>{ticketPriorityLabels[priority]} priority</span>
    </span>
  );
}

export function useAgents(): Agent[] {
  const [agents, setAgents] = useState<Agent[]>([]);
  useEffect(() => {
    api<{ items: Agent[] }>('/api/support/agents')
      .then((r) => setAgents(r.items))
      .catch(() => setAgents([]));
  }, []);
  return agents;
}

const pageSize = 50;

// ---------- The queue ----------

const queueViews: { value: string; label: string }[] = [
  { value: '', label: 'All tickets' },
  { value: 'mine', label: 'My tickets' },
  { value: 'unassigned', label: 'Unassigned' },
  { value: 'priority-check', label: 'AI unsure, agent to set' },
  { value: 'overdue', label: 'Overdue SLA' },
  { value: 'due-soon', label: 'Due soon' },
  { value: 'pending-customer', label: 'Pending customer' },
  { value: 'escalated', label: 'Escalated' },
];

function TicketQueue() {
  const agents = useAgents();
  const [data, setData] = useState<DeskPage | null>(null);
  const [queue, setQueue] = useState('');
  const [error, setError] = useState<string | null>(null);
  const [loading, setLoading] = useState(true);
  const [status, setStatus] = useState('active');
  const [assignee, setAssignee] = useState('anyone');
  const [priority, setPriority] = useState('');
  const [search, setSearch] = useState('');
  const [query, setQuery] = useState('');
  const [page, setPage] = useState(1);
  const [reload, setReload] = useState(0);
  const [counts, setCounts] = useState<Record<string, number>>({});

  useEffect(() => {
    let cancelled = false;
    setLoading(true);
    const params = new URLSearchParams({ page: String(page), pageSize: String(pageSize), status, assignee });
    if (query) params.set('search', query);
    if (priority) params.set('priority', priority);
    if (queue) params.set('view', queue);
    api<DeskPage>(`/api/support/tickets?${params}`)
      .then((r) => {
        if (cancelled) return;
        setData(r);
        setError(null);
      })
      .catch((e) => !cancelled && setError(errorMessage(e)))
      .finally(() => !cancelled && setLoading(false));
    return () => {
      cancelled = true;
    };
  }, [page, status, assignee, priority, query, queue, reload]);

  // How many active tickets sit in each saved view, for the counts on the pills.
  useEffect(() => {
    let cancelled = false;
    Promise.all(
      queueViews.map((v) => {
        const params = new URLSearchParams({
          page: '1',
          pageSize: '1',
          status: v.value === 'pending-customer' || v.value === 'escalated' ? 'all' : 'active',
        });
        if (v.value) params.set('view', v.value);
        return api<DeskPage>(`/api/support/tickets?${params}`)
          .then((r) => [v.value, r.total] as [string, number])
          .catch(() => null);
      }),
    ).then((rows) => {
      if (!cancelled) setCounts(Object.fromEntries(rows.filter((r): r is [string, number] => r !== null)));
    });
    return () => {
      cancelled = true;
    };
  }, [reload]);

  // Search as you type, a moment after the typing stops.
  useEffect(() => {
    const q = search.trim();
    if (q === query) return;
    const timer = window.setTimeout(() => {
      setPage(1);
      setQuery(q);
    }, 350);
    return () => window.clearTimeout(timer);
  }, [search, query]);

  const refresh = useCallback(() => setReload((r) => r + 1), []);
  const live = useSupportLive((c) => c.kind !== 'presence' && refresh(), refresh, 60000, 15000);

  function submitSearch(event: FormEvent) {
    event.preventDefault();
    setPage(1);
    setQuery(search.trim());
  }

  const filtered = query !== '' || status !== 'active' || assignee !== 'anyone' || priority !== '';
  function clearFilters() {
    setPage(1);
    setSearch('');
    setQuery('');
    setStatus('active');
    setAssignee('anyone');
    setPriority('');
  }

  const pages = data ? Math.max(1, Math.ceil(data.total / data.pageSize)) : 1;

  return (
    <section className="card dk-queue" aria-labelledby="queue-heading" aria-busy={loading}>
      <div className="dk-card-head">
        <h2 id="queue-heading">Tickets</h2>
        <p className="dk-live small">
          <span className={`dk-live-dot${live ? ' on' : ''}`} aria-hidden="true" />
          {live ? 'Updates as they happen.' : 'Checks for updates every 15 seconds.'}
        </p>
      </div>
      <div className="dk-pills" role="group" aria-label="Views">
        {queueViews.map((v) => (
          <button
            key={v.value}
            type="button"
            className={`dk-pill${queue === v.value ? ' on' : ''}${v.value === 'overdue' && (counts[v.value] ?? 0) > 0 ? ' alarm' : ''}`}
            aria-pressed={queue === v.value}
            onClick={() => {
              setPage(1);
              setQueue(v.value);
            }}
          >
            {v.label}
            {counts[v.value] !== undefined && (
              <span className="dk-pill-count">
                {counts[v.value]}
                <span className="visually-hidden"> active</span>
              </span>
            )}
          </button>
        ))}
      </div>
      <form className="dk-toolbar" onSubmit={submitSearch} role="search">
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
          <button type="submit" className="visually-hidden">
            Search
          </button>
        </div>
        <div className="dk-filter">
          <label htmlFor="ticket-status">Status</label>
          <select
            id="ticket-status"
            value={status}
            onChange={(e) => {
              setPage(1);
              setStatus(e.target.value);
            }}
          >
            <option value="active">Active (not resolved)</option>
            {deskStatuses.map((s) => (
              <option key={s} value={s}>
                {statusLabel(s)}
              </option>
            ))}
            <option value="all">All</option>
          </select>
        </div>
        <div className="dk-filter">
          <label htmlFor="ticket-assignee">Assigned to</label>
          <select
            id="ticket-assignee"
            value={assignee}
            onChange={(e) => {
              setPage(1);
              setAssignee(e.target.value);
            }}
          >
            <option value="anyone">Anyone</option>
            <option value="me">Me</option>
            <option value="none">Nobody yet</option>
            {agents.map((a) => (
              <option key={a.id} value={a.id}>
                {a.name}
              </option>
            ))}
          </select>
        </div>
        <div className="dk-filter">
          <label htmlFor="ticket-priority">Priority</label>
          <select
            id="ticket-priority"
            value={priority}
            onChange={(e) => {
              setPage(1);
              setPriority(e.target.value);
            }}
          >
            <option value="">Any</option>
            {(Object.keys(ticketPriorityLabels) as TicketPriority[]).map((p) => (
              <option key={p} value={p}>
                {ticketPriorityLabels[p]}
              </option>
            ))}
          </select>
        </div>
        {filtered && (
          <button type="button" className="link dk-clear" onClick={clearFilters}>
            Clear filters
          </button>
        )}
      </form>

      {error && (
        <p className="error" role="alert">
          {error}
        </p>
      )}
      {loading && !data && <p className="dk-loading">Loading tickets…</p>}
      {data && data.items.length === 0 && (
        <div className="dk-empty">
          <p className="dk-empty-title">No tickets match</p>
          <p className="muted small">
            {filtered ? 'Try another view, or clear the search and filters.' : 'Nothing in this view right now.'}
          </p>
          {filtered && (
            <button type="button" className="secondary" onClick={clearFilters}>
              Clear filters
            </button>
          )}
        </div>
      )}
      {data && data.items.length > 0 && (
        <>
          <p className="muted small dk-count" role="status">
            {data.total} {data.total === 1 ? 'ticket' : 'tickets'}, latest activity first.
          </p>
          <table className={`responsive dk-table${loading ? ' dk-stale' : ''}`}>
            <thead>
              <tr>
                <th scope="col">Ticket</th>
                <th scope="col">Status</th>
                <th scope="col">Severity</th>
                <th scope="col">Priority</th>
                <th scope="col">SLA</th>
                <th scope="col">Assigned to</th>
                <th scope="col">Last activity</th>
              </tr>
            </thead>
            <tbody>
              {data.items.map((t) => (
                <tr key={t.id} className="dk-row" onClick={rowOpens(`#/support/tickets/${t.id}`)}>
                  <td data-label="Ticket" className="dk-ticket-cell">
                    <span className="dk-ref">{t.number}</span>
                    <a href={`#/support/tickets/${t.id}`} className="dk-subject">
                      {t.subject}
                    </a>
                    <span className="dk-requester">
                      {t.requesterName ?? t.requesterEmail ?? 'Unknown requester'}
                      <span className="muted">
                        {' · '}
                        {t.practiceName ?? 'No practice linked'}
                        {' · '}
                        {ticketSourceLabels[t.source]}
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
                    <PriorityMark priority={t.priority} badge />
                    <PriorityBy info={t.priorityInfo} />
                  </td>
                  <td data-label="SLA">
                    <SlaMark row={t} />
                  </td>
                  <td data-label="Assigned to">
                    {t.assigneeName ? (
                      <span className="dk-person">
                        <span className="dk-avatar sm" aria-hidden="true">
                          {initials(t.assigneeName)}
                        </span>
                        {t.assigneeName}
                      </span>
                    ) : (
                      <span className="muted">Nobody</span>
                    )}
                  </td>
                  <td data-label="Last activity" className="dk-when">
                    {formatDate(t.updatedUtc)}
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </>
      )}
      {data && pages > 1 && (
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
    </section>
  );
}

export function SearchIcon() {
  return (
    <svg className="dk-search-icon" aria-hidden="true" width="16" height="16" viewBox="0 0 16 16" fill="none" stroke="currentColor" strokeWidth="1.8">
      <circle cx="7" cy="7" r="5" />
      <path d="m11 11 3.5 3.5" strokeLinecap="round" />
    </svg>
  );
}

// ---------- One ticket ----------

export function Conversation({ ticketId, messages }: { ticketId: string; messages: TicketMessage[] }) {
  if (messages.length === 0) return <p className="muted dk-empty-line">No messages yet.</p>;
  return (
    <ol className="dk-thread" aria-label="Conversation">
      {messages.map((m) => {
        const internal = m.visibility === 'internal';
        const kind = internal ? 'internal' : m.from;
        const name = m.from === 'system' ? 'Kavanii support desk' : m.author;
        return (
          <li key={m.id} className={`dk-msg ${kind}`}>
            <span className={`dk-avatar ${kind}`} aria-hidden="true">
              {m.from === 'system' ? 'K' : initials(m.author)}
            </span>
            <div className="dk-msg-card">
              <p className="dk-msg-head">
                <strong className="dk-msg-author">{name}</strong>
                <span className={`dk-msg-kind ${kind}`}>
                  {internal ? 'Internal note (staff only)' : m.from === 'customer' ? 'Customer' : m.from === 'system' ? 'Automatic' : 'Support'}
                </span>
                <span className="muted small dk-msg-meta">
                  {!internal && <>{labelFor(m)} · </>}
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

function labelFor(m: TicketMessage): string {
  if (m.from === 'support') return m.channel === 'agent' ? 'Reply' : 'Support';
  if (m.from === 'system') return 'Automatic, shown to the customer';
  switch (m.channel) {
    case 'email':
      return 'By email';
    case 'chat':
      return 'In chat';
    case 'zoho-import':
      return 'From Zoho Desk';
    default:
      return 'In Kavanii';
  }
}

export function sizeOf(bytes: number): string {
  return bytes >= 1024 * 1024 ? `${(bytes / 1024 / 1024).toFixed(1)} MB` : `${Math.max(1, Math.round(bytes / 1024))} KB`;
}

export function PracticePanel({
  ticket,
  canAct,
  onDone,
}: {
  ticket: DeskDetail;
  canAct: boolean;
  onDone: (t: DeskDetail) => void;
}) {
  const [summary, setSummary] = useState<PracticeSummary | null>(null);
  const [summaryError, setSummaryError] = useState<string | null>(null);
  const [search, setSearch] = useState('');
  const [options, setOptions] = useState<PracticeOption[] | null>(null);
  const [chosen, setChosen] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const fromKavanii = ticket.kavaniiUserId !== null;

  useEffect(() => {
    setSummary(null);
    setSummaryError(null);
  }, [ticket.practiceId]);

  async function showSummary() {
    if (!ticket.practiceId) return;
    setSummaryError(null);
    try {
      setSummary(await api<PracticeSummary>(`/api/support/practices/${ticket.practiceId}/summary`));
    } catch (e) {
      setSummaryError(errorMessage(e));
    }
  }

  async function find(event: FormEvent) {
    event.preventDefault();
    setError(null);
    try {
      const r = await api<{ items: PracticeOption[] }>(`/api/support/practices?search=${encodeURIComponent(search.trim())}`);
      setOptions(r.items);
      setChosen(r.items[0]?.practiceId ?? '');
    } catch (e) {
      setError(errorMessage(e));
    }
  }

  async function link(practiceId: string | null) {
    setBusy(true);
    setError(null);
    try {
      onDone(await api<DeskDetail>(`/api/support/tickets/${ticket.id}/practice`, { method: 'POST', body: { practiceId } }));
      setOptions(null);
      setSearch('');
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  return (
    <section className="card" aria-labelledby="practice-heading">
      <h3 id="practice-heading">Practice</h3>
      {ticket.practiceId ? (
        <>
          <p>
            <strong>{ticket.practiceName ?? 'Unnamed practice'}</strong>
          </p>
          <button type="button" className="secondary" onClick={showSummary}>
            Show the practice in Kavanii
          </button>
          {summaryError && (
            <p className="error" role="alert">
              {summaryError}
            </p>
          )}
          {summary && (
            <dl className="facts" aria-live="polite">
              <dt>Owners</dt>
              <dd>{summary.owners.map((o) => `${o.name} (${o.email})`).join(', ') || 'None listed'}</dd>
              <dt>Practitioners</dt>
              <dd>{summary.activePractitioners}</dd>
              <dt>Staff</dt>
              <dd>{summary.activeStaff}</dd>
              <dt>Locations</dt>
              <dd>{summary.locations}</dd>
              <dt>Subscription</dt>
              <dd>
                {summary.subscription?.status ?? 'Unknown'}
                {summary.subscription?.planCode && ` · ${summary.subscription.planCode}`}
              </dd>
            </dl>
          )}
          {canAct && !fromKavanii && (
            <button type="button" className="link" disabled={busy} onClick={() => link(null)}>
              Remove the practice link
            </button>
          )}
        </>
      ) : (
        <p className="muted">Not linked to a practice yet.</p>
      )}
      {canAct && !fromKavanii && (
        <form onSubmit={find} className="action">
          <div className="field">
            <label htmlFor="practice-search">{ticket.practiceId ? 'Link to another practice' : 'Link to a practice'}</label>
            <input
              id="practice-search"
              type="search"
              placeholder="Practice name or id"
              value={search}
              onChange={(e) => setSearch(e.target.value)}
            />
          </div>
          <button type="submit" className="secondary">
            Find
          </button>
          {options && options.length === 0 && <p className="muted">No practices match.</p>}
          {options && options.length > 0 && (
            <>
              <div className="field action">
                <label htmlFor="practice-choice">Practice</label>
                <select id="practice-choice" value={chosen} onChange={(e) => setChosen(e.target.value)}>
                  {options.map((o) => (
                    <option key={o.practiceId} value={o.practiceId}>
                      {o.name}
                    </option>
                  ))}
                </select>
              </div>
              <button type="button" className="primary" disabled={busy || !chosen} onClick={() => link(chosen)}>
                Link this practice
              </button>
            </>
          )}
        </form>
      )}
      {error && (
        <p className="error" role="alert">
          {error}
        </p>
      )}
    </section>
  );
}

// ---------- Macros (saved replies) ----------

const macroStatusLabels: Record<string, string> = {
  '': 'Leave the status',
  ...Object.fromEntries(deskStatuses.filter((x) => x !== 'closed' && x !== 'duplicate').map((x) => [x, statusLabel(x)])),
};

function MacrosView({ canAct }: { canAct: boolean }) {
  const [items, setItems] = useState<Macro[] | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [editing, setEditing] = useState<Macro | 'new' | null>(null);

  const load = useCallback(() => {
    api<{ items: Macro[] }>('/api/support/macros?all=true')
      .then((r) => setItems(r.items))
      .catch((e) => setError(errorMessage(e)));
  }, []);
  useEffect(load, [load]);

  return (
    <section className="card" aria-labelledby="macros-heading">
      <div className="toolbar">
        <h2 id="macros-heading">Macros</h2>
        {canAct && !editing && (
          <button type="button" className="primary" onClick={() => setEditing('new')}>
            New macro
          </button>
        )}
      </div>
      <p className="muted small">
        Saved replies for the questions that come up again and again. On a ticket, <strong>Apply macro</strong> puts the
        text in the reply box (you can still change it before sending) and can set the status. Write{' '}
        <code>{'{{requester.firstName}}'}</code>, <code>{'{{requester.name}}'}</code>, <code>{'{{ticket.number}}'}</code>,{' '}
        <code>{'{{ticket.subject}}'}</code> or <code>{'{{agent.name}}'}</code> and they are filled in.
      </p>
      {error && (
        <p className="error" role="alert">
          {error}
        </p>
      )}
      {editing && (
        <MacroForm
          key={editing === 'new' ? 'new' : editing.id}
          macro={editing === 'new' ? null : editing}
          onDone={() => {
            setEditing(null);
            load();
          }}
        />
      )}
      {!items && <p>Loading…</p>}
      {items && items.length === 0 && !editing && <p>No macros yet.</p>}
      {items && items.length > 0 && (
        <table className="responsive dk-table">
          <thead>
            <tr>
              <th scope="col">Name</th>
              <th scope="col">Reply</th>
              <th scope="col">Sets status</th>
              <th scope="col">In use</th>
              {canAct && <th scope="col">Actions</th>}
            </tr>
          </thead>
          <tbody>
            {items.map((m) => (
              <tr key={m.id}>
                <td data-label="Name">
                  <strong>{m.name}</strong>
                </td>
                <td data-label="Reply" className="break dk-clamp">
                  {m.text.length > 140 ? `${m.text.slice(0, 140)}…` : m.text}
                </td>
                <td data-label="Sets status">{macroStatusLabels[m.setStatus ?? ''] ?? statusLabel(m.setStatus ?? '')}</td>
                <td data-label="In use">{m.isActive ? <span className="badge ok">In use</span> : <span className="badge neutral">Turned off</span>}</td>
                {canAct && (
                  <td data-label="Actions" className="actions">
                    <button type="button" className="secondary" onClick={() => setEditing(m)}>
                      Edit
                    </button>
                  </td>
                )}
              </tr>
            ))}
          </tbody>
        </table>
      )}
    </section>
  );
}

function MacroForm({ macro, onDone }: { macro: Macro | null; onDone: () => void }) {
  const [name, setName] = useState(macro?.name ?? '');
  const [text, setText] = useState(macro?.text ?? 'Hi {{requester.firstName}},\n\n');
  const [setStatus, setSetStatus] = useState<string>(macro?.setStatus ?? '');
  const [isActive, setIsActive] = useState(macro?.isActive ?? true);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  async function save(event: FormEvent) {
    event.preventDefault();
    setBusy(true);
    setError(null);
    try {
      await api(macro ? `/api/support/macros/${macro.id}` : '/api/support/macros', {
        method: macro ? 'PUT' : 'POST',
        body: { name, text, setStatus: setStatus || null, isActive },
      });
      onDone();
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  return (
    <form onSubmit={save} className="card highlight" aria-label={macro ? `Edit macro ${macro.name}` : 'New macro'}>
      <div className="field">
        <label htmlFor="macro-name">Name</label>
        <input id="macro-name" maxLength={100} required value={name} onChange={(e) => setName(e.target.value)} />
      </div>
      <div className="field">
        <label htmlFor="macro-text">Reply</label>
        <textarea id="macro-text" rows={8} maxLength={20000} required value={text} onChange={(e) => setText(e.target.value)} />
      </div>
      <div className="field">
        <label htmlFor="macro-status">Then set the status to</label>
        <select id="macro-status" value={setStatus} onChange={(e) => setSetStatus(e.target.value)}>
          {Object.entries(macroStatusLabels).map(([value, label]) => (
            <option key={value} value={value}>
              {label}
            </option>
          ))}
        </select>
      </div>
      <div className="field checkbox">
        <input id="macro-active" type="checkbox" checked={isActive} onChange={(e) => setIsActive(e.target.checked)} />
        <label htmlFor="macro-active">In use (shown under Apply macro)</label>
      </div>
      {error && (
        <p className="error" role="alert">
          {error}
        </p>
      )}
      <div className="row">
        <button type="submit" className="primary" disabled={busy}>
          {busy ? 'Saving…' : 'Save macro'}
        </button>
        <button type="button" className="secondary" onClick={onDone}>
          Cancel
        </button>
      </div>
    </form>
  );
}

// ---------- Zoho Desk import (Admin) ----------

function ImportView() {
  const [fileName, setFileName] = useState<string | null>(null);
  const [csv, setCsv] = useState<string | null>(null);
  const [result, setResult] = useState<ImportResult | null>(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  async function pick(file: File | undefined) {
    setResult(null);
    setError(null);
    if (!file) return;
    if (file.size > 20 * 1024 * 1024) {
      setError('That file is over 20 MB. Export fewer tickets at a time.');
      return;
    }
    setFileName(file.name);
    setCsv(await file.text());
  }

  async function run(dryRun: boolean) {
    if (!csv) return;
    setBusy(true);
    setError(null);
    try {
      setResult(
        await api<ImportResult>(`/api/support/import/zoho?dryRun=${dryRun}`, {
          method: 'POST',
          raw: { text: csv, contentType: 'text/csv' },
        }),
      );
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  return (
    <section className="card" aria-labelledby="import-heading">
      <h2 id="import-heading">Import tickets from Zoho Desk</h2>
      <p>
        In Zoho Desk, export the tickets (Setup, Data Administration, Export, Tickets, as CSV). Choose the file here and
        check it first: nothing is saved until you press Import. Each ticket keeps its Zoho ticket number, so the same file
        can be imported again without making copies.
      </p>
      <div className="field">
        <label htmlFor="import-file">Zoho Desk export (CSV)</label>
        <input id="import-file" type="file" accept=".csv,text/csv" onChange={(e) => pick(e.target.files?.[0])} />
      </div>
      <button type="button" className="secondary" disabled={!csv || busy} onClick={() => run(true)}>
        {busy && !result ? 'Checking…' : 'Check the file'}
      </button>
      {error && (
        <p className="error" role="alert">
          {error}
        </p>
      )}

      <div role="status" aria-live="polite">
        {result && (
          <div className="action">
            <h3>{result.dryRun ? `What importing ${fileName ?? 'the file'} would do` : 'Import finished'}</h3>
            <ul className="stats" aria-label="Import summary">
              <li className="stat">
                <span className="stat-label">Rows</span>
                <span className="stat-value">{result.rows}</span>
              </li>
              <li className="stat">
                <span className="stat-label">{result.dryRun ? 'To import' : 'Imported'}</span>
                <span className="stat-value">{result.toImport}</span>
              </li>
              <li className="stat">
                <span className="stat-label">Already imported</span>
                <span className="stat-value">{result.alreadyImported}</span>
              </li>
              <li className="stat">
                <span className="stat-label">Skipped</span>
                <span className="stat-value">{result.skipped.length}</span>
              </li>
            </ul>
          </div>
        )}
      </div>

      {result && (
        <>
          <h4>Columns used</h4>
          <ul>
            {Object.entries(result.columns).map(([field, header]) => (
              <li key={field}>
                {header} <span className="muted small">({field})</span>
              </li>
            ))}
          </ul>
          {result.ignoredColumns.length > 0 && (
            <p className="muted small">Not used: {result.ignoredColumns.join(', ')}.</p>
          )}
          {result.skipped.length > 0 && (
            <>
              <h4>Skipped rows</h4>
              <ul>
                {result.skipped.slice(0, 50).map((s) => (
                  <li key={s.row}>
                    Row {s.row}: {s.reason}
                  </li>
                ))}
              </ul>
            </>
          )}
          {result.preview.length > 0 && (
            <>
              <h4>The first {result.preview.length} tickets</h4>
              <table className="responsive dk-table">
                <thead>
                  <tr>
                    <th scope="col">Zoho number</th>
                    <th scope="col">Subject</th>
                    <th scope="col">Status</th>
                    <th scope="col">From</th>
                    <th scope="col">Practice</th>
                    <th scope="col">Created</th>
                  </tr>
                </thead>
                <tbody>
                  {result.preview.map((p) => (
                    <tr key={p.row}>
                      <td data-label="Zoho number">
                        #{p.zohoNumber}
                        {p.alreadyImported && <div className="muted small">Already imported</div>}
                      </td>
                      <td data-label="Subject" className="break">
                        {p.subject}
                      </td>
                      <td data-label="Status">
                        <TicketStatusBadge status={p.status} />
                      </td>
                      <td data-label="From" className="break">
                        {p.requesterName ?? p.requesterEmail ?? <span className="muted">Unknown</span>}
                      </td>
                      <td data-label="Practice">{p.practiceName ?? <span className="muted">Not linked</span>}</td>
                      <td data-label="Created">{formatDate(p.createdUtc)}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </>
          )}
          {result.dryRun && result.toImport > 0 && (
            <div className="action">
              <p>
                Importing adds {result.toImport} {result.toImport === 1 ? 'ticket' : 'tickets'} to the desk. Nobody is
                emailed or told in Kavanii.
              </p>
              <button type="button" className="primary" disabled={busy} onClick={() => run(false)}>
                {busy ? 'Importing…' : `Import ${result.toImport} ${result.toImport === 1 ? 'ticket' : 'tickets'}`}
              </button>
            </div>
          )}
        </>
      )}
    </section>
  );
}
