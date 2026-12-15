// One ticket: the ticket list on the left, the ticket's properties in the middle, and the
// conversation with its tabs (Resolution, Time entry, Attachments, History) on the right.
import { useCallback, useEffect, useMemo, useRef, useState, type FormEvent, type ReactNode } from 'react';
import {
  api,
  can,
  P,
  canActOnSupport,
  isAdminLike,
  errorMessage,
  formatDate,
  formatDay,
  formatMinutes,
  ticketChannelLabels,
  ticketClassificationLabels,
  ticketPriorityLabels,
  type Agent,
  type Macro,
  type Me,
  type TicketClassification,
  type TicketHistoryItem,
  type TicketPriority,
  type TimeEntry,
} from '../api';
import { useSupportLive } from '../live';
import './desk.css';
import { ConvertToLeadPanel, type LeadConversion } from './ticketLead';
import {
  Conversation,
  PracticePanel,
  PriorityMark,
  SearchIcon,
  SeverityTag,
  SlaMark,
  TicketStatusBadge,
  initials,
  sizeOf,
  useAgents,
} from './Support';
import {
  deskStatuses,
  environmentLabels,
  formatLeft,
  isClosedStatus,
  isFinishedStatus,
  kavaniiStatusLabels,
  severities,
  severityLabels,
  slaStateLabels,
  statusLabel,
  type AssignmentDecision,
  type DeskCategory,
  type DeskDetail as TicketDetail,
  type DeskPage as TicketPage,
  prioritySourceLabels,
  type Environment,
  type SlaState,
  markRead,
} from './supportApi';

type Tab = 'conversations' | 'resolution' | 'time' | 'attachments' | 'history';

export function TicketWorkspace({ me, id }: { me: Me; id: string }) {
  const canAct = canActOnSupport(me);
  const agents = useAgents();
  const [ticket, setTicket] = useState<TicketDetail | null>(null);
  const [error, setError] = useState<string | null>(null);

  const load = useCallback(() => {
    api<TicketDetail>(`/api/support/tickets/${id}`)
      .then((t) => {
        setTicket(t);
        setError(null);
        // Shown to the agent: it's read (for them only), including a reply that arrives while it's open.
        if (document.visibilityState === 'visible') markRead(t.id);
      })
      .catch((e) => setError(errorMessage(e)));
  }, [id]);

  useEffect(() => {
    setTicket(null);
    load();
  }, [load]);

  useSupportLive((c) => ((c.kind === 'ticket' && c.id === id) || c.kind === 'chat' ? load() : undefined), load, 60000, 10000);

  return (
    <div className="desk">
      <TicketList currentId={id} />
      {!ticket ? (
        <div className="desk-loading">
          {error ? (
            <p className="error" role="alert">
              {error}
            </p>
          ) : (
            <p aria-busy="true">Loading the ticket…</p>
          )}
        </div>
      ) : (
        <>
          <PropertiesPanel ticket={ticket} agents={agents} canAct={canAct} onChange={setTicket} />
          <TicketMain me={me} ticket={ticket} canAct={canAct} onChange={setTicket} reload={load} />
        </>
      )}
    </div>
  );
}

// ---------- Left: the ticket list ----------

const listViews = ['mine', 'unassigned', 'overdue', 'due-soon', 'pending-customer', 'escalated'];

/** The time now, ticking every 30 seconds, so SLA countdowns move without reloading. */
function useNow(): number {
  const [now, setNow] = useState(() => Date.now());
  useEffect(() => {
    const timer = window.setInterval(() => setNow(Date.now()), 30000);
    return () => window.clearInterval(timer);
  }, []);
  return now;
}

/** One SLA clock: minutes left, amber under 30 minutes, red when overdue. */
function SlaCountdown({ label, due, state, now }: { label: string; due: string | null; state: SlaState; now: number }) {
  const live = state === 'running' || state === 'due-soon' || state === 'overdue';
  const left = due && live ? Math.floor((new Date(due).getTime() - now) / 60000) : null;
  const tone = left === null ? (state === 'breached' ? 'bad' : state === 'met' ? 'ok' : 'neutral') : left < 0 ? 'bad' : left < 30 ? 'warn' : 'neutral';
  return (
    <div className={`sla-clock ${tone}`}>
      <span className="prop-label">{label}</span>
      <strong>{left !== null ? formatLeft(left) : slaStateLabels[state]}</strong>
      {due && <span className="muted small">Due {formatDate(due)}</span>}
    </div>
  );
}

function TicketList({ currentId }: { currentId: string }) {
  const [view, setView] = useState('active');
  const [search, setSearch] = useState('');
  const [query, setQuery] = useState('');
  const [data, setData] = useState<TicketPage | null>(null);
  const [reload, setReload] = useState(0);

  useEffect(() => {
    let cancelled = false;
    const params = new URLSearchParams({ page: '1', pageSize: '50' });
    if (listViews.includes(view)) {
      params.set('status', view === 'pending-customer' || view === 'escalated' ? 'all' : 'active');
      params.set('view', view);
    } else params.set('status', view);
    if (query) params.set('search', query);
    api<TicketPage>(`/api/support/tickets?${params}`)
      .then((r) => !cancelled && setData(r))
      .catch(() => !cancelled && setData(null));
    return () => {
      cancelled = true;
    };
  }, [view, query, reload]);

  const refresh = useCallback(() => setReload((r) => r + 1), []);
  useSupportLive((c) => c.kind !== 'presence' && refresh(), refresh, 60000, 20000);

  // Search as you type, a moment after the typing stops.
  useEffect(() => {
    const q = search.trim();
    if (q === query) return;
    const timer = window.setTimeout(() => setQuery(q), 350);
    return () => window.clearTimeout(timer);
  }, [search, query]);

  return (
    <nav className="desk-list" aria-label="Tickets">
      <div className="desk-list-head">
        <a href="#/support" className="dk-back">
          <span aria-hidden="true">←</span> All tickets
        </a>
        <label htmlFor="desk-view" className="visually-hidden">
          Which tickets
        </label>
        <select id="desk-view" value={view} onChange={(e) => setView(e.target.value)}>
          <option value="active">Active tickets</option>
          <option value="mine">My tickets</option>
          <option value="unassigned">Unassigned</option>
          <option value="overdue">Overdue SLA</option>
          <option value="due-soon">Due soon</option>
          <option value="pending-customer">Pending customer</option>
          <option value="escalated">Escalated</option>
          {deskStatuses.map((x) => (
            <option key={x} value={x}>
              {statusLabel(x)}
            </option>
          ))}
          <option value="all">All tickets</option>
        </select>
        <form
          role="search"
          className="dk-search"
          onSubmit={(e) => {
            e.preventDefault();
            setQuery(search.trim());
          }}
        >
          <label htmlFor="desk-search" className="visually-hidden">
            Search tickets
          </label>
          <SearchIcon />
          <input
            id="desk-search"
            type="search"
            placeholder="Search tickets"
            value={search}
            onChange={(e) => setSearch(e.target.value)}
          />
        </form>
      </div>
      {!data && <p className="muted small">Loading…</p>}
      {data && data.items.length === 0 && <p className="muted small dk-empty-line">No tickets in this view.</p>}
      {data && data.items.length > 0 && (
        <p className="muted small dk-list-count">
          {data.total} {data.total === 1 ? 'ticket' : 'tickets'}
        </p>
      )}
      {data && (
        <ul className="desk-cards">
          {data.items.map((t) => (
            <li key={t.id}>
              <a href={`#/support/tickets/${t.id}`} aria-current={t.id === currentId ? 'true' : undefined}>
                <span className="desk-card-top">
                  <span className="dk-ref">{t.number}</span>
                  <span className="muted small">{formatDay(t.updatedUtc)}</span>
                </span>
                <span className="desk-card-subject">{t.subject}</span>
                <span className="desk-card-who">{t.requesterName ?? t.requesterEmail ?? 'Unknown'}</span>
                <span className="desk-card-foot">
                  <TicketStatusBadge status={t.status} />
                  <SeverityTag severity={t.severity} />
                  <PriorityMark priority={t.priority} />
                  <SlaMark row={t} />
                </span>
              </a>
            </li>
          ))}
        </ul>
      )}
    </nav>
  );
}

// ---------- Middle: ticket properties ----------

function Section({ title, children }: { title: string; children: ReactNode }) {
  return (
    <details className="prop-section" open>
      <summary>
        <span>{title}</span>
        <span className="prop-chevron" aria-hidden="true" />
      </summary>
      <div className="prop-body">{children}</div>
    </details>
  );
}

function Prop({ label, children, wide }: { label: string; children: ReactNode; wide?: boolean }) {
  return (
    <div className={`prop${wide ? ' wide' : ''}`}>
      <span className="prop-label">{label}</span>
      <span className="prop-value">{children}</span>
    </div>
  );
}

function Empty() {
  return <span className="muted">-</span>;
}

export function PropertiesPanel({
  ticket: t,
  agents,
  canAct,
  onChange,
}: {
  ticket: TicketDetail;
  agents: Agent[];
  canAct: boolean;
  onChange: (t: TicketDetail) => void;
}) {
  const [editing, setEditing] = useState(false);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [form, setForm] = useState({ subject: '', name: '', email: '', phone: '', product: '' });
  const [newTag, setNewTag] = useState('');
  const [newCc, setNewCc] = useState('');

  useEffect(() => {
    setEditing(false);
    setError(null);
  }, [t.id]);

  async function post(path: string, body: unknown) {
    setBusy(true);
    setError(null);
    try {
      onChange(await api<TicketDetail>(`/api/support/tickets/${t.id}/${path}`, { method: 'POST', body }));
      return true;
    } catch (e) {
      setError(errorMessage(e));
      return false;
    } finally {
      setBusy(false);
    }
  }

  const properties = (body: Record<string, unknown>) => post('properties', body);

  function startEdit() {
    setForm({
      subject: t.subject,
      name: t.requesterName ?? '',
      email: t.requesterEmail ?? '',
      phone: t.phone ?? '',
      product: t.productName ?? '',
    });
    setEditing(true);
  }

  async function saveEdit(event: FormEvent) {
    event.preventDefault();
    const ok = await properties({
      subject: form.subject,
      requesterName: form.name,
      requesterEmail: form.email,
      phone: form.phone,
      productName: form.product,
    });
    if (ok) setEditing(false);
  }

  async function addTag(event: FormEvent) {
    event.preventDefault();
    const tag = newTag.trim().toLowerCase();
    if (!tag) return;
    if (await properties({ tags: [...t.tags, tag] })) setNewTag('');
  }

  async function addCc(event: FormEvent) {
    event.preventDefault();
    const cc = newCc.trim().toLowerCase();
    if (!cc) return;
    if (await properties({ ccEmails: [...t.ccEmails, cc] })) setNewCc('');
  }

  const closedOrSolved = isClosedStatus(t.status) ? t.closedUtc : isFinishedStatus(t.status) ? (t.resolvedUtc ?? t.solvedUtc) : null;
  const now = useNow();
  const [categories, setCategories] = useState<DeskCategory[]>([]);
  const [team, setTeam] = useState(t.assignedTeam ?? '');
  const [module, setModule] = useState(t.module ?? '');
  useEffect(() => {
    setTeam(t.assignedTeam ?? '');
    setModule(t.module ?? '');
  }, [t.id, t.assignedTeam, t.module]);
  useEffect(() => {
    api<{ items: DeskCategory[] }>('/api/support/categories')
      .then((r) => setCategories(r.items))
      .catch(() => setCategories([]));
  }, []);

  return (
    <aside className="desk-props" aria-labelledby="props-heading">
      <div className="desk-props-head">
        <h2 id="props-heading">Ticket properties</h2>
        {canAct && !editing && (
          <button type="button" className="secondary small-button" onClick={startEdit}>
            Edit
          </button>
        )}
      </div>
      {error && (
        <p className="error" role="alert">
          {error}
        </p>
      )}

      {editing ? (
        <form onSubmit={saveEdit} className="prop-edit">
          <div className="field">
            <label htmlFor="p-subject">Subject</label>
            <input id="p-subject" value={form.subject} maxLength={300} required onChange={(e) => setForm({ ...form, subject: e.target.value })} />
          </div>
          <div className="field">
            <label htmlFor="p-name">Contact name</label>
            <input id="p-name" value={form.name} maxLength={200} onChange={(e) => setForm({ ...form, name: e.target.value })} />
          </div>
          <div className="field">
            <label htmlFor="p-email">Contact email</label>
            <input id="p-email" type="email" value={form.email} maxLength={256} onChange={(e) => setForm({ ...form, email: e.target.value })} />
            {t.kavaniiUserId && <span className="muted small">Replies also reach the person in Kavanii.</span>}
          </div>
          <div className="field">
            <label htmlFor="p-phone">Phone</label>
            <input id="p-phone" type="tel" value={form.phone} maxLength={40} onChange={(e) => setForm({ ...form, phone: e.target.value })} />
          </div>
          <div className="field">
            <label htmlFor="p-product">Product name</label>
            <input id="p-product" value={form.product} maxLength={100} placeholder="For example Appointments" onChange={(e) => setForm({ ...form, product: e.target.value })} />
          </div>
          <div className="row">
            <button type="submit" className="primary" disabled={busy}>
              {busy ? 'Saving…' : 'Save'}
            </button>
            <button type="button" className="secondary" onClick={() => setEditing(false)}>
              Cancel
            </button>
          </div>
        </form>
      ) : (
        <Section title="Contact info">
          <Prop label="Name" wide>
            <strong>{t.requesterName ?? 'Unknown'}</strong>
          </Prop>
          <Prop label="Email" wide>
            {t.requesterEmail ? <a href={`mailto:${t.requesterEmail}`}>{t.requesterEmail}</a> : <Empty />}
          </Prop>
          <Prop label="Phone" wide>
            {t.phone ? <a href={`tel:${t.phone}`}>{t.phone}</a> : <Empty />}
          </Prop>
        </Section>
      )}

      <Section title="Key information">
        <div className="prop">
          <label className="prop-label" htmlFor="p-owner">
            Ticket owner
          </label>
          {canAct ? (
            <select
              id="p-owner"
              value={t.assigneeId ?? ''}
              disabled={busy}
              onChange={(e) => post('assign', { staffId: e.target.value || null })}
            >
              <option value="">Unassigned</option>
              {agents.map((a) => (
                <option key={a.id} value={a.id}>
                  {a.name}
                </option>
              ))}
            </select>
          ) : (
            <span className="prop-value">{t.assigneeName ?? 'Unassigned'}</span>
          )}
        </div>
        <div className="prop">
          <label className="prop-label" htmlFor="p-status">
            Status
          </label>
          {canAct ? (
            <select
              id="p-status"
              value={t.status}
              disabled={busy}
              className={`status-select ${t.status}`}
              onChange={(e) => post('status', { status: e.target.value })}
            >
              {deskStatuses.map((s) => (
                <option key={s} value={s}>
                  {statusLabel(s)}
                </option>
              ))}
            </select>
          ) : (
            <TicketStatusBadge status={t.status} />
          )}
        </div>
        {closedOrSolved && (
          <Prop label={isClosedStatus(t.status) ? 'Closed time' : 'Resolved time'}>{formatDate(closedOrSolved)}</Prop>
        )}
        <Prop label="Kavanii shows">{kavaniiStatusLabels[t.kavaniiStatus]}</Prop>
        {t.reopenedCount > 0 && <Prop label="Reopened">{t.reopenedCount === 1 ? 'Once' : `${t.reopenedCount} times`}</Prop>}
        <Prop label="Created">{formatDate(t.createdUtc)}</Prop>
        <div className="prop wide stack">
          <span className="prop-label" id="tags-label">
            Tags
          </span>
          <ul className="chips" aria-labelledby="tags-label">
            {t.tags.length === 0 && (
              <li>
                <Empty />
              </li>
            )}
            {t.tags.map((tag) => (
              <li key={tag} className="chip">
                {tag}
                {canAct && (
                  <button
                    type="button"
                    className="chip-remove"
                    aria-label={`Remove tag ${tag}`}
                    disabled={busy}
                    onClick={() => properties({ tags: t.tags.filter((x) => x !== tag) })}
                  >
                    ×
                  </button>
                )}
              </li>
            ))}
          </ul>
          {canAct && (
            <form onSubmit={addTag} className="chip-add">
              <label htmlFor="p-tag" className="visually-hidden">
                Add a tag
              </label>
              <input id="p-tag" placeholder="Add a tag" maxLength={40} value={newTag} onChange={(e) => setNewTag(e.target.value)} />
              <button type="submit" className="secondary small-button" disabled={busy || !newTag.trim()}>
                Add
              </button>
            </form>
          )}
        </div>
      </Section>

      <Section title="Service desk">
        <div className="prop">
          <label className="prop-label" htmlFor="p-severity">
            Severity
          </label>
          {canAct ? (
            <select id="p-severity" value={t.severity} disabled={busy} onChange={(e) => properties({ severity: e.target.value })}>
              {severities.map((x) => (
                <option key={x} value={x}>
                  {severityLabels[x]}
                </option>
              ))}
            </select>
          ) : (
            <span className="prop-value">{severityLabels[t.severity]}</span>
          )}
        </div>
        <div className="prop">
          <label className="prop-label" htmlFor="p-category">
            Category
          </label>
          {canAct ? (
            <select id="p-category" value={t.deskCategory ?? ''} disabled={busy} onChange={(e) => properties({ deskCategory: e.target.value })}>
              <option value="">-None-</option>
              {categories.map((c) => (
                <option key={c.key} value={c.key}>
                  {c.name}
                </option>
              ))}
              {t.deskCategory && !categories.some((c) => c.key === t.deskCategory) && (
                <option value={t.deskCategory}>{t.deskCategoryName ?? t.deskCategory}</option>
              )}
            </select>
          ) : (
            <span className="prop-value">{t.deskCategoryName ?? <Empty />}</span>
          )}
        </div>
        <div className="prop">
          <label className="prop-label" htmlFor="p-module">
            Module
          </label>
          {canAct ? (
            <input
              id="p-module"
              placeholder="Add a module"
              maxLength={60}
              value={module}
              disabled={busy}
              onChange={(e) => setModule(e.target.value)}
              onBlur={() => module !== (t.module ?? '') && properties({ module })}
            />
          ) : (
            <span className="prop-value">{t.module ?? <Empty />}</span>
          )}
        </div>
        <div className="prop">
          <label className="prop-label" htmlFor="p-env">
            Environment
          </label>
          {canAct ? (
            <select id="p-env" value={t.environment} disabled={busy} onChange={(e) => properties({ environment: e.target.value })}>
              {(Object.keys(environmentLabels) as Environment[]).map((x) => (
                <option key={x} value={x}>
                  {environmentLabels[x]}
                </option>
              ))}
            </select>
          ) : (
            <span className="prop-value">{environmentLabels[t.environment]}</span>
          )}
        </div>
        <div className="prop wide">
          <label className="prop-label" htmlFor="p-team">
            Team
          </label>
          {canAct ? (
            <input
              id="p-team"
              placeholder="Add a team"
              maxLength={60}
              value={team}
              disabled={busy}
              onChange={(e) => setTeam(e.target.value)}
              onBlur={() => team !== (t.assignedTeam ?? '') && properties({ assignedTeam: team })}
            />
          ) : (
            <span className="prop-value">{t.assignedTeam ?? <Empty />}</span>
          )}
        </div>
        <div className="prop wide stack sla-clocks" aria-live="polite">
          <SlaCountdown
            label="Respond"
            due={t.sla.responseDueUtc}
            state={t.sla.firstResponseUtc ? 'met' : t.sla.responseState}
            now={now}
          />
          <SlaCountdown label="Resolve" due={t.sla.resolveDueUtc} state={t.sla.resolveState} now={now} />
        </div>
        <p className="muted small prop wide stack">
          {t.sla.policy ?? 'No SLA target for this severity.'}
          {t.sla.pausedUtc && ` Paused since ${formatDate(t.sla.pausedUtc)}.`}
          {t.sla.pausedMinutes > 0 && ` Paused ${formatMinutes(t.sla.pausedMinutes)} so far.`}
          {t.sla.firstResponseUtc && ` First reply ${formatDate(t.sla.firstResponseUtc)}.`}
        </p>
      </Section>

      <LinksSection ticket={t} canAct={canAct} onChange={onChange} />
      <WorkItemsSection ticket={t} canAct={canAct} onChange={onChange} />
      {(t.csatScore !== null || t.canBeRated) && <CsatSection ticket={t} canAct={canAct} onChange={onChange} />}

      <Section title="Ticket information">
        <Prop label="Product name">{t.productName ?? <Empty />}</Prop>
        <Prop label="Channel">{ticketChannelLabels[t.source]}</Prop>
        <div className="prop wide stack">
          <span className="prop-label" id="cc-label">
            Secondary contacts (CCs)
          </span>
          <ul className="chips" aria-labelledby="cc-label">
            {t.ccEmails.length === 0 && (
              <li>
                <Empty />
              </li>
            )}
            {t.ccEmails.map((cc) => (
              <li key={cc} className="chip">
                {cc}
                {canAct && (
                  <button
                    type="button"
                    className="chip-remove"
                    aria-label={`Remove ${cc}`}
                    disabled={busy}
                    onClick={() => properties({ ccEmails: t.ccEmails.filter((x) => x !== cc) })}
                  >
                    ×
                  </button>
                )}
              </li>
            ))}
          </ul>
          {canAct && (
            <form onSubmit={addCc} className="chip-add">
              <label htmlFor="p-cc" className="visually-hidden">
                Add a secondary contact
              </label>
              <input id="p-cc" type="email" placeholder="name@example.com" value={newCc} onChange={(e) => setNewCc(e.target.value)} />
              <button type="submit" className="secondary small-button" disabled={busy || !newCc.trim()}>
                Add
              </button>
            </form>
          )}
        </div>
        {(t.module || t.route) && (
          <Prop label="Screen in Kavanii" wide>
            {t.module}
            {t.route && <span className="muted small"> {t.route}</span>}
          </Prop>
        )}
        {t.appVersion && <Prop label="Kavanii version">{t.appVersion}</Prop>}
        {t.externalRef && <Prop label="Old help desk ticket">#{t.externalRef.replace(/^import:/, '')}</Prop>}
      </Section>

      <Section title="Additional information">
        <div className="prop">
          <label className="prop-label" htmlFor="p-priority">
            Priority
          </label>
          {canAct ? (
            <select id="p-priority" value={t.priority} disabled={busy} onChange={(e) => properties({ priority: e.target.value })}>
              {(Object.keys(ticketPriorityLabels) as TicketPriority[]).map((p) => (
                <option key={p} value={p}>
                  {p === 'none' ? '-None-' : ticketPriorityLabels[p]}
                </option>
              ))}
            </select>
          ) : (
            <span className="prop-value">{ticketPriorityLabels[t.priority]}</span>
          )}
        </div>
        <div className="prop">
          <label className="prop-label" htmlFor="p-class">
            Classification
          </label>
          {canAct ? (
            <select
              id="p-class"
              value={t.classification ?? ''}
              disabled={busy}
              onChange={(e) => properties({ classification: e.target.value })}
            >
              <option value="">-None-</option>
              {(Object.keys(ticketClassificationLabels) as TicketClassification[]).map((c) => (
                <option key={c} value={c}>
                  {ticketClassificationLabels[c]}
                </option>
              ))}
            </select>
          ) : (
            <span className="prop-value">{t.classification ? ticketClassificationLabels[t.classification] : <Empty />}</span>
          )}
        </div>
        {t.category && (
          <Prop label="Category (from Kavanii)">
            {t.category}
            {t.impact && ` · ${t.impact} impact`}
          </Prop>
        )}
      </Section>

      <PracticePanel ticket={t} canAct={canAct} onDone={onChange} />
    </aside>
  );
}

// ---------- Right: header, tabs, conversation ----------

function useTimer(ticketId: string) {
  const [seconds, setSeconds] = useState(0);
  const [running, setRunning] = useState(true);
  useEffect(() => {
    setSeconds(0);
    setRunning(true);
  }, [ticketId]);
  useEffect(() => {
    if (!running) return;
    const timer = window.setInterval(() => setSeconds((s) => s + 1), 1000);
    return () => window.clearInterval(timer);
  }, [running]);
  return { seconds, running, setRunning, reset: () => setSeconds(0) };
}

function clock(seconds: number): string {
  const pad = (n: number) => String(n).padStart(2, '0');
  return `${pad(Math.floor(seconds / 3600))} : ${pad(Math.floor((seconds % 3600) / 60))} : ${pad(seconds % 60)}`;
}

function fillMacro(text: string, t: TicketDetail, me: Me): string {
  const name = t.requesterName ?? 'there';
  return text
    .replace(/\{\{\s*requester\.name\s*\}\}/g, name)
    .replace(/\{\{\s*requester\.firstName\s*\}\}/g, name.split(' ')[0])
    .replace(/\{\{\s*ticket\.number\s*\}\}/g, t.number)
    .replace(/\{\{\s*ticket\.subject\s*\}\}/g, t.subject)
    .replace(/\{\{\s*agent\.name\s*\}\}/g, me.name.split(' ')[0]);
}

type ComposerMode = 'reply' | 'replyAll' | 'note';

export function TicketMain({
  me,
  ticket: t,
  canAct,
  onChange,
  reload,
}: {
  me: Me;
  ticket: TicketDetail;
  canAct: boolean;
  onChange: (t: TicketDetail) => void;
  reload: () => void;
}) {
  const [tab, setTab] = useState<Tab>('conversations');
  const [composer, setComposer] = useState<{ mode: ComposerMode; text: string; status: string } | null>(null);
  const [macros, setMacros] = useState<Macro[]>([]);
  const [notice, setNotice] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);
  const timer = useTimer(t.id);
  const heading = useRef<HTMLHeadingElement>(null);

  useEffect(() => {
    setTab('conversations');
    setComposer(null);
    setNotice(null);
    setError(null);
    setEscalating(null);
    setConverting(false);
    setConverted(null);
    heading.current?.focus();
  }, [t.id]);

  useEffect(() => {
    if (!canAct) return;
    api<{ items: Macro[] }>('/api/support/macros')
      .then((r) => setMacros(r.items))
      .catch(() => setMacros([]));
  }, [canAct]);

  const attachments = useMemo(
    () => t.messages.flatMap((m) => m.attachments.map((a) => ({ ...a, author: m.author, createdUtc: m.createdUtc }))),
    [t.messages],
  );
  const publicCount = t.messages.filter((m) => m.from !== 'system').length;
  const finished = isFinishedStatus(t.status);
  const closed = isClosedStatus(t.status);
  const [duplicateOf, setDuplicateOf] = useState<string | null>(null);
  const [converting, setConverting] = useState(false);
  const [converted, setConverted] = useState<Omit<LeadConversion, 'ticket'> | null>(null);

  async function act(path: string, body: unknown, done: string) {
    setError(null);
    try {
      onChange(await api<TicketDetail>(`/api/support/tickets/${t.id}/${path}`, { method: 'POST', body }));
      setNotice(done);
      return true;
    } catch (e) {
      setError(errorMessage(e));
      return false;
    }
  }

  const [escalating, setEscalating] = useState<string | null>(null);

  async function escalate(event: FormEvent) {
    event.preventDefault();
    if (await act('escalate', { note: escalating ?? '' }, 'Escalated to the team lead.')) setEscalating(null);
  }

  function open(mode: ComposerMode, text = '', status = '') {
    setTab('conversations');
    setComposer({ mode, text, status });
  }

  function applyMacro(id: string) {
    const macro = macros.find((m) => m.id === id);
    if (!macro) return;
    const text = fillMacro(macro.text, t, me);
    const mode: ComposerMode = composer?.mode ?? (t.ccEmails.length > 0 ? 'replyAll' : 'reply');
    open(mode === 'note' ? 'reply' : mode, composer?.text ? `${composer.text}\n\n${text}` : text, macro.setStatus ?? '');
  }

  async function reopen() {
    setError(null);
    try {
      onChange(await api<TicketDetail>(`/api/support/tickets/${t.id}/status`, { method: 'POST', body: { status: 'reopened' } }));
      setNotice('Ticket reopened.');
    } catch (e) {
      setError(errorMessage(e));
    }
  }

  async function logTimer() {
    const minutes = Math.max(1, Math.ceil(timer.seconds / 60));
    setError(null);
    try {
      await api(`/api/support/tickets/${t.id}/time-entries`, { method: 'POST', body: { minutes, note: 'Timer' } });
      timer.reset();
      setNotice(`Logged ${formatMinutes(minutes)}.`);
      reload();
    } catch (e) {
      setError(errorMessage(e));
    }
  }

  const tabs: { id: Tab; label: string; count?: string }[] = [
    { id: 'conversations', label: publicCount === 1 ? 'Conversation' : 'Conversations', count: String(publicCount) },
    { id: 'resolution', label: 'Resolution' },
    { id: 'time', label: 'Time entry', count: t.timeMinutes > 0 ? formatMinutes(t.timeMinutes) : undefined },
    { id: 'attachments', label: 'Attachments', count: String(attachments.length) },
    { id: 'history', label: 'History' },
  ];

  return (
    <section className="desk-main" aria-labelledby="ticket-heading">
      <header className="desk-main-head">
        <div className="desk-title">
          <p className="desk-kicker">
            <span className="ticket-number">{t.number}</span>
            <TicketStatusBadge status={t.status} />
            <SeverityTag severity={t.severity} withLabel />
            {t.priority !== 'none' && <PriorityMark priority={t.priority} badge />}
          </p>
          <h2 id="ticket-heading" ref={heading} tabIndex={-1}>
            {t.subject}
          </h2>
          <p className="muted small desk-meta">
            <span className="dk-avatar sm" aria-hidden="true">
              {initials(t.requesterName ?? t.requesterEmail)}
            </span>
            <span>
              {t.requesterName ?? t.requesterEmail ?? 'Unknown'}
              {' · '}opened {formatDate(t.createdUtc)}
              {t.assigneeName ? ` · owner ${t.assigneeName}` : ' · no owner yet'}
            </span>
          </p>
        </div>
        <div className="desk-actions">
          {canAct && (
            <div className="timer" role="group" aria-label="Time spent on this ticket">
              <button
                type="button"
                className="timer-toggle"
                onClick={() => timer.setRunning(!timer.running)}
                aria-label={timer.running ? 'Pause the timer' : 'Start the timer'}
              >
                {timer.running ? '❚❚' : '▶'}
              </button>
              <span className="timer-clock" aria-live="off">
                {clock(timer.seconds)}
              </span>
              <button type="button" className="timer-log" disabled={timer.seconds < 1} onClick={logTimer}>
                Log time
              </button>
            </div>
          )}
          {canAct && !closed && (
            <>
              <button type="button" className="primary" onClick={() => open(t.ccEmails.length > 0 ? 'replyAll' : 'reply')}>
                {t.ccEmails.length > 0 ? 'Reply all' : 'Reply'}
              </button>
              <button type="button" className="secondary" onClick={() => open('note')}>
                Add note
              </button>
            </>
          )}
          {canAct && !finished && t.status !== 'escalated' && (
            <button
              type="button"
              className="secondary"
              aria-expanded={escalating !== null}
              onClick={() => {
                setDuplicateOf(null);
                setConverting(false);
                setEscalating(escalating === null ? '' : null);
              }}
            >
              Escalate
            </button>
          )}
          {canAct && !closed && (
            <button
              type="button"
              className="secondary"
              aria-expanded={duplicateOf !== null}
              onClick={() => {
                setEscalating(null);
                setConverting(false);
                setDuplicateOf(duplicateOf === null ? '' : null);
              }}
            >
              Mark duplicate
            </button>
          )}
          {canAct && !closed && (
            <button
              type="button"
              className="secondary"
              aria-expanded={converting}
              onClick={() => {
                setEscalating(null);
                setDuplicateOf(null);
                setConverting(!converting);
              }}
            >
              Convert to lead
            </button>
          )}
          {canAct && t.status === 'junk' && (
            <button type="button" className="secondary" onClick={() => act('not-junk', undefined, 'Back in the queue.')}>
              Not junk
            </button>
          )}
          {canAct && !closed && (
            <button
              type="button"
              className="secondary"
              onClick={() => act('junk', undefined, 'Moved to Junk. Nothing was sent to the sender.')}
            >
              Mark as junk
            </button>
          )}
        </div>
      </header>

      {escalating !== null && canAct && (
        <form className="duplicate-form dk-inline-panel" onSubmit={escalate} aria-label="Escalate to the team lead">
          <label htmlFor="esc-note">Note for the team lead (optional, staff only)</label>
          <input
            id="esc-note"
            maxLength={2000}
            value={escalating}
            onChange={(e) => setEscalating(e.target.value)}
            autoFocus
          />
          <button type="submit" className="primary small-button">
            Escalate
          </button>
          <button type="button" className="secondary small-button" onClick={() => setEscalating(null)}>
            Cancel
          </button>
        </form>
      )}

      {duplicateOf !== null && canAct && (
        <form
          className="duplicate-form dk-inline-panel"
          onSubmit={async (e) => {
            e.preventDefault();
            if (await act('duplicate', { of: duplicateOf }, 'Marked as a duplicate.')) setDuplicateOf(null);
          }}
        >
          <label htmlFor="dup-of">Duplicate of ticket</label>
          <input id="dup-of" required placeholder="KAV-2026-000123" value={duplicateOf} onChange={(e) => setDuplicateOf(e.target.value)} />
          <button type="submit" className="primary small-button">
            Mark duplicate
          </button>
          <button type="button" className="secondary small-button" onClick={() => setDuplicateOf(null)}>
            Cancel
          </button>
          <span className="muted small">Kavanii will show this ticket as closed.</span>
        </form>
      )}

      {converting && canAct && (
        <ConvertToLeadPanel
          ticketId={t.id}
          onCancel={() => setConverting(false)}
          onDone={({ ticket, ...lead }) => {
            onChange(ticket);
            setConverting(false);
            setConverted(lead);
          }}
        />
      )}

      {converted && (
        <p className="notice desk-banner" role="status">
          {converted.merged ? 'Added to the existing lead' : 'Converted to a lead'}{' '}
          {can(me, P.marketingView) ? <a href={`#/marketing/leads/${converted.leadId}`}>{converted.leadName}</a> : converted.leadName}.
        </p>
      )}

      {t.duplicateOf && (
        <p className="notice desk-banner">
          Duplicate of <a href={`#/support/tickets/${t.duplicateOf.id}`}>{t.duplicateOf.number}</a> {t.duplicateOf.subject}.
        </p>
      )}

      {t.priorityInfo?.source && <PriorityCard ticket={t} canAct={canAct} onChange={onChange} />}
      {t.suggestion && <SuggestionCard ticket={t} canAct={canAct} onChange={onChange} />}

      {t.chat && t.chat.state !== 'ended' && (
        <p className="notice desk-banner">
          This ticket has a {t.chat.state === 'waiting' ? 'chat waiting for someone to take it' : 'live chat'}.{' '}
          <a href={`#/chats/${t.chat.id}`}>Open it in Chats</a>.
        </p>
      )}

      <div role="tablist" aria-label="Ticket" className="desk-tabs">
        {tabs.map((x) => (
          <button
            key={x.id}
            type="button"
            role="tab"
            id={`tab-${x.id}`}
            aria-selected={tab === x.id}
            aria-controls={`panel-${x.id}`}
            onClick={() => setTab(x.id)}
          >
            {x.label}
            {x.count !== undefined && <span className="desk-tab-count">{x.count}</span>}
          </button>
        ))}
      </div>

      <div className="desk-panel" role="tabpanel" id={`panel-${tab}`} aria-labelledby={`tab-${tab}`}>
        <div role="status">{notice && <p className="notice">{notice}</p>}</div>
        {error && (
          <p className="error" role="alert">
            {error}
          </p>
        )}
        {tab === 'conversations' && <Conversation ticketId={t.id} messages={[...t.messages].reverse()} />}
        {tab === 'resolution' && <ResolutionTab ticket={t} canAct={canAct} onChange={onChange} />}
        {tab === 'time' && <TimeTab me={me} ticket={t} canAct={canAct} onChanged={reload} />}
        {tab === 'attachments' &&
          (attachments.length === 0 ? (
            <p className="muted">No attachments on this ticket.</p>
          ) : (
            <table className="responsive">
              <thead>
                <tr>
                  <th scope="col">File</th>
                  <th scope="col">Size</th>
                  <th scope="col">From</th>
                  <th scope="col">Added</th>
                </tr>
              </thead>
              <tbody>
                {attachments.map((a) => (
                  <tr key={a.id}>
                    <td data-label="File" className="break">
                      <a href={`/api/support/tickets/${t.id}/attachments/${a.id}`} download={a.fileName}>
                        {a.fileName}
                      </a>
                    </td>
                    <td data-label="Size">{sizeOf(a.size)}</td>
                    <td data-label="From">{a.author}</td>
                    <td data-label="Added">{formatDate(a.createdUtc)}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          ))}
        {tab === 'history' && <HistoryTab ticket={t} />}
      </div>

      {canAct && (
        <footer className={`desk-foot${composer && tab === 'conversations' ? ' composing' : ''}`}>
          {composer && tab === 'conversations' ? (
            <Composer
              key={`${t.id}-${composer.mode}-${composer.text.length}`}
              ticket={t}
              initial={composer}
              onCancel={() => setComposer(null)}
              onSent={(updated, message) => {
                onChange(updated);
                setComposer(null);
                setNotice(message);
              }}
            />
          ) : (
            !closed && (
              <div className="desk-reply-bar">
                <button type="button" className="desk-reply-prompt" onClick={() => open(t.ccEmails.length > 0 ? 'replyAll' : 'reply')}>
                  <span className="dk-avatar sm me" aria-hidden="true">
                    {initials(me.name)}
                  </span>
                  Reply to {t.requesterName ?? t.requesterEmail ?? 'the customer'}…
                </button>
                <button type="button" className="secondary small-button" onClick={() => open('note')}>
                  Internal note
                </button>
              </div>
            )
          )}
          <div className="desk-foot-row">
          <div className="field inline">
            <label htmlFor="apply-macro">Apply macro</label>
            <select
              id="apply-macro"
              value=""
              disabled={macros.length === 0 || closed}
              onChange={(e) => applyMacro(e.target.value)}
            >
              <option value="">{macros.length === 0 ? 'No macros yet' : 'Choose a macro…'}</option>
              {macros.map((m) => (
                <option key={m.id} value={m.id}>
                  {m.name}
                </option>
              ))}
            </select>
            <a href="#/support/macros" className="small">
              Manage
            </a>
          </div>
          {finished && (
            <button type="button" className="secondary" onClick={reopen}>
              Reopen ticket
            </button>
          )}
          </div>
        </footer>
      )}
    </section>
  );
}

function Composer({
  ticket: t,
  initial,
  onCancel,
  onSent,
}: {
  ticket: TicketDetail;
  initial: { mode: ComposerMode; text: string; status: string };
  onCancel: () => void;
  onSent: (t: TicketDetail, message: string) => void;
}) {
  const [mode, setMode] = useState<ComposerMode>(initial.mode);
  const [text, setText] = useState(initial.text);
  const [status, setStatus] = useState(initial.status);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const box = useRef<HTMLTextAreaElement>(null);
  const isNote = mode === 'note';
  const liveChat = t.chat && t.chat.state !== 'ended';

  useEffect(() => box.current?.focus(), []);

  const recipients = [
    t.kavaniiUserId ? 'the person in Kavanii' : null,
    t.canEmailRequester && !liveChat ? t.requesterEmail : null,
    ...(mode === 'replyAll' && !liveChat ? t.ccEmails.filter((c) => c !== t.requesterEmail) : []),
  ].filter(Boolean) as string[];

  async function send(event: FormEvent) {
    event.preventDefault();
    if (!text.trim()) {
      setError(isNote ? 'Write a note first.' : 'Write a reply first.');
      return;
    }
    setBusy(true);
    setError(null);
    try {
      const updated = await api<TicketDetail>(`/api/support/tickets/${t.id}/replies`, {
        method: 'POST',
        body: { text: text.trim(), internal: isNote, status: status || null, replyAll: mode === 'replyAll' },
      });
      onSent(updated, isNote ? 'Note added.' : 'Reply sent.');
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  return (
    <form className={`composer${isNote ? ' note' : ''}`} onSubmit={send} aria-label={isNote ? 'Add a note' : 'Reply'}>
      <div className="composer-head">
        <div role="radiogroup" aria-label="What is it?" className="segmented">
          {(
            [
              ['reply', 'Reply'],
              ['replyAll', 'Reply all'],
              ['note', 'Internal note'],
            ] as [ComposerMode, string][]
          ).map(([value, label]) => (
            <label key={value} className={mode === value ? 'on' : undefined}>
              <input
                type="radio"
                name="composer-mode"
                value={value}
                checked={mode === value}
                disabled={value === 'replyAll' && t.ccEmails.length === 0}
                onChange={() => setMode(value)}
              />
              {label}
            </label>
          ))}
        </div>
        <p className="muted small" id="composer-to">
          {isNote
            ? 'Staff only. Never sent to the customer.'
            : recipients.length > 0
              ? `To: ${recipients.join(', ')}`
              : "There's no email address or Kavanii person on this ticket, so a reply won't reach anyone."}
        </p>
      </div>
      <label htmlFor="composer-text" className="visually-hidden">
        {isNote ? 'Note' : 'Reply'}
      </label>
      <textarea
        id="composer-text"
        ref={box}
        rows={5}
        maxLength={20000}
        value={text}
        onChange={(e) => setText(e.target.value)}
        aria-describedby="composer-to"
      />
      {error && (
        <p className="error" role="alert">
          {error}
        </p>
      )}
      <div className="composer-foot">
        <div className="field inline">
          <label htmlFor="composer-status">Then set status</label>
          <select id="composer-status" value={status} onChange={(e) => setStatus(e.target.value)}>
            <option value="">Leave as {statusLabel(t.status)}</option>
            {deskStatuses
              .filter((x) => x !== t.status && x !== 'duplicate' && x !== 'junk' && x !== 'new')
              .map((x) => (
                <option key={x} value={x}>
                  {statusLabel(x)}
                </option>
              ))}
          </select>
        </div>
        <div className="row">
          <button type="button" className="secondary" onClick={onCancel}>
            Cancel
          </button>
          <button type="submit" className="primary" disabled={busy}>
            {busy ? 'Sending…' : isNote ? 'Add note' : 'Send'}
          </button>
        </div>
      </div>
    </form>
  );
}

function ResolutionTab({
  ticket: t,
  canAct,
  onChange,
}: {
  ticket: TicketDetail;
  canAct: boolean;
  onChange: (t: TicketDetail) => void;
}) {
  const [text, setText] = useState(t.resolution ?? '');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [done, setDone] = useState(false);

  useEffect(() => setText(t.resolution ?? ''), [t.resolution]);

  async function save(event: FormEvent) {
    event.preventDefault();
    setBusy(true);
    setError(null);
    setDone(false);
    try {
      onChange(await api<TicketDetail>(`/api/support/tickets/${t.id}/resolution`, { method: 'POST', body: { text } }));
      setDone(true);
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  if (!canAct)
    return t.resolution ? (
      <>
        <p className="message-text">{t.resolution}</p>
        <p className="muted small">
          {t.resolutionBy}, {formatDate(t.resolutionUtc)}
        </p>
      </>
    ) : (
      <p className="muted">No resolution written yet.</p>
    );

  return (
    <form onSubmit={save}>
      <p className="muted small">
        How it was fixed, for the team. Staff only: never sent to the customer.
        {t.resolutionBy && ` Last saved by ${t.resolutionBy}, ${formatDate(t.resolutionUtc)}.`}
      </p>
      <div className="field">
        <label htmlFor="resolution-text">Resolution</label>
        <textarea id="resolution-text" rows={8} maxLength={20000} value={text} onChange={(e) => setText(e.target.value)} />
      </div>
      {error && (
        <p className="error" role="alert">
          {error}
        </p>
      )}
      <div role="status">{done && <p className="notice">Resolution saved.</p>}</div>
      <button type="submit" className="primary" disabled={busy || text === (t.resolution ?? '')}>
        {busy ? 'Saving…' : 'Save resolution'}
      </button>
    </form>
  );
}

function today(): string {
  const d = new Date();
  return `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}-${String(d.getDate()).padStart(2, '0')}`;
}

function TimeTab({
  me,
  ticket: t,
  canAct,
  onChanged,
}: {
  me: Me;
  ticket: TicketDetail;
  canAct: boolean;
  onChanged: () => void;
}) {
  const [items, setItems] = useState<TimeEntry[] | null>(null);
  const [hours, setHours] = useState('0');
  const [minutes, setMinutes] = useState('15');
  const [day, setDay] = useState(today);
  const [note, setNote] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  const load = useCallback(() => {
    api<{ items: TimeEntry[] }>(`/api/support/tickets/${t.id}/time-entries`)
      .then((r) => setItems(r.items))
      .catch((e) => setError(errorMessage(e)));
  }, [t.id]);

  useEffect(load, [load, t.timeMinutes]);

  async function add(event: FormEvent) {
    event.preventDefault();
    const total = (parseInt(hours, 10) || 0) * 60 + (parseInt(minutes, 10) || 0);
    setBusy(true);
    setError(null);
    try {
      await api(`/api/support/tickets/${t.id}/time-entries`, {
        method: 'POST',
        body: { minutes: total, note: note.trim() || null, workDate: day },
      });
      setNote('');
      onChanged();
      load();
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  const [confirming, setConfirming] = useState<string | null>(null);

  async function remove(entry: TimeEntry) {
    setConfirming(null);
    setError(null);
    try {
      await api(`/api/support/tickets/${t.id}/time-entries/${entry.id}`, { method: 'DELETE' });
      onChanged();
      load();
    } catch (e) {
      setError(errorMessage(e));
    }
  }

  return (
    <>
      {canAct && (
        <form onSubmit={add} className="time-form">
          <div className="field">
            <label htmlFor="time-hours">Hours</label>
            <input id="time-hours" type="number" min={0} max={24} value={hours} onChange={(e) => setHours(e.target.value)} />
          </div>
          <div className="field">
            <label htmlFor="time-minutes">Minutes</label>
            <input id="time-minutes" type="number" min={0} max={59} value={minutes} onChange={(e) => setMinutes(e.target.value)} />
          </div>
          <div className="field">
            <label htmlFor="time-day">Day</label>
            <input id="time-day" type="date" value={day} max={today()} onChange={(e) => setDay(e.target.value)} />
          </div>
          <div className="field grow">
            <label htmlFor="time-note">Note (optional)</label>
            <input id="time-note" maxLength={500} value={note} onChange={(e) => setNote(e.target.value)} />
          </div>
          <button type="submit" className="primary" disabled={busy}>
            Log time
          </button>
        </form>
      )}
      {error && (
        <p className="error" role="alert">
          {error}
        </p>
      )}
      {!items && <p className="muted">Loading…</p>}
      {items && items.length === 0 && <p className="muted">No time logged yet.</p>}
      {items && items.length > 0 && (
        <>
          <p className="muted small">Total {formatMinutes(items.reduce((s, e) => s + e.minutes, 0))}.</p>
          <table className="responsive">
            <thead>
              <tr>
                <th scope="col">Day</th>
                <th scope="col">Who</th>
                <th scope="col">Time</th>
                <th scope="col">Note</th>
                {canAct && <th scope="col">Actions</th>}
              </tr>
            </thead>
            <tbody>
              {items.map((e) => (
                <tr key={e.id}>
                  <td data-label="Day">{formatDay(e.workDateUtc)}</td>
                  <td data-label="Who">{e.staffName}</td>
                  <td data-label="Time">{formatMinutes(e.minutes)}</td>
                  <td data-label="Note" className="break">
                    {e.note ?? <span className="muted">-</span>}
                  </td>
                  {canAct && (
                    <td data-label="Actions" className="actions">
                      {(e.staffId === me.id || isAdminLike(me)) &&
                        (confirming === e.id ? (
                          <span className="dk-confirm" role="group" aria-label="Confirm removal">
                            <span>
                              Remove {formatMinutes(e.minutes)} logged by {e.staffName}?
                            </span>
                            <button type="button" className="danger small-button" onClick={() => remove(e)}>
                              Remove
                            </button>
                            <button type="button" className="secondary small-button" onClick={() => setConfirming(null)}>
                              Keep
                            </button>
                          </span>
                        ) : (
                          <button type="button" className="link" onClick={() => setConfirming(e.id)}>
                            Remove
                          </button>
                        ))}
                    </td>
                  )}
                </tr>
              ))}
            </tbody>
          </table>
        </>
      )}
    </>
  );
}

const historyLabels: Record<string, string> = {
  'support.reply': 'Replied',
  'support.note': 'Added a note',
  'support.assign': 'Changed the owner',
  'support.status': 'Changed the status',
  'support.link-practice': 'Changed the practice',
  'support.properties': 'Edited properties',
  'support.resolution': 'Resolution',
  'support.time-add': 'Logged time',
  'support.time-remove': 'Removed time',
  'support.chat-accept': 'Took the chat',
  'support.chat-message': 'Chat message',
  'support.chat-end': 'Ended the chat',
  'support.email-in': 'Email received',
  'support.escalate': 'Escalated',
  'support.duplicate': 'Marked as a duplicate',
  'support.convert-to-lead': 'Converted to a lead',
  'support.link': 'Related tickets',
  'support.work-item': 'Development work',
  'support.triage': 'Triage suggestion',
  'support.csat': 'Customer rating',
  'support.auto-close': 'Closed automatically',
  'service.call': 'Kavanii',
};

const decisionLabels: Record<AssignmentDecision['kind'], string> = {
  auto: 'Assignment rules',
  leave: 'Reassigned (owner away)',
  escalation: 'Escalation',
  manual: 'Assigned by hand',
};

type HistoryRow =
  | { type: 'audit'; at: string; item: TicketHistoryItem }
  | { type: 'decision'; at: string; item: AssignmentDecision };

function HistoryTab({ ticket: t }: { ticket: TicketDetail }) {
  const [items, setItems] = useState<HistoryRow[] | null>(null);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    api<{ items: TicketHistoryItem[]; decisions?: AssignmentDecision[] }>(`/api/support/tickets/${t.id}/history`)
      .then((r) => {
        const rows: HistoryRow[] = [
          ...r.items.filter((h) => h.action !== 'support.auto-assign').map((h) => ({ type: 'audit' as const, at: h.occurredUtc, item: h })),
          ...(r.decisions ?? []).map((d) => ({ type: 'decision' as const, at: d.createdUtc, item: d })),
        ];
        rows.sort((a, b) => b.at.localeCompare(a.at));
        setItems(rows);
      })
      .catch((e) => setError(errorMessage(e)));
  }, [t.id, t.updatedUtc]);

  if (error)
    return (
      <p className="error" role="alert">
        {error}
      </p>
    );
  if (!items) return <p className="muted">Loading…</p>;
  return (
    <ol className="history">
      {items.map((row) =>
        row.type === 'audit' ? (
          <li key={`a${row.item.id}`}>
            <span className="history-when muted small">{formatDate(row.item.occurredUtc)}</span>
            <span>
              <strong>{row.item.actorName ?? (row.item.actorType === 'service' ? 'Kavanii' : 'System')}</strong>{' '}
              {historyLabels[row.item.action] ?? row.item.action}
              {row.item.detail && row.item.action !== 'service.call' && <span className="muted">: {row.item.detail}</span>}
            </span>
          </li>
        ) : (
          <li key={`d${row.item.id}`} className="history-decision">
            <span className="history-when muted small">{formatDate(row.item.createdUtc)}</span>
            <span>
              <strong>{decisionLabels[row.item.kind]}</strong>
              {row.item.ruleName && <span className="muted"> ({row.item.ruleName})</span>}:{' '}
              {row.item.chosenName ? `assigned to ${row.item.chosenName}` : 'Unassigned queue'}
              {row.item.team && <span className="muted"> · team {row.item.team}</span>}
              <span className="muted small history-why">{row.item.reason}</span>
              {row.item.candidates && <span className="muted small history-why">Considered: {row.item.candidates}</span>}
            </span>
          </li>
        ),
      )}
      <li>
        <span className="history-when muted small">{formatDate(t.createdUtc)}</span>
        <span>
          <strong>Ticket created</strong> <span className="muted">({ticketChannelLabels[t.source]})</span>
        </span>
      </li>
    </ol>
  );
}

// ---------- Service desk: suggestion, related tickets, development work, CSAT ----------

/**
 * Who set the priority and why. The AI sets it once, when the ticket arrives; after that it's the agent's to change,
 * with a reason. When the AI wasn't sure, the ticket went to the least busy agent, who sets it here.
 */
function PriorityCard({
  ticket: t,
  canAct,
  onChange,
}: {
  ticket: TicketDetail;
  canAct: boolean;
  onChange: (t: TicketDetail) => void;
}) {
  const info = t.priorityInfo!;
  const [changing, setChanging] = useState(false);
  const [priority, setPriority] = useState<TicketPriority>(t.priority);
  const [reason, setReason] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  function open() {
    setPriority(t.priority === 'none' ? 'medium' : t.priority);
    setReason('');
    setError(null);
    setChanging(true);
  }

  async function save(e: FormEvent) {
    e.preventDefault();
    setBusy(true);
    setError(null);
    try {
      onChange(
        await api<TicketDetail>(`/api/support/tickets/${t.id}/properties`, {
          method: 'POST',
          body: { priority, priorityReason: reason.trim() },
        }),
      );
      setChanging(false);
    } catch (err) {
      setError(errorMessage(err));
    } finally {
      setBusy(false);
    }
  }

  const by = info.source ? prioritySourceLabels[info.source] : 'Priority';
  return (
    <aside className={`suggestion priority-card${info.checkNeeded ? ' priority-check' : ''}`} aria-label="Priority">
      <p className="suggestion-line">
        <span className="suggestion-tag">
          {info.source === 'ai' && <span aria-hidden="true">✦ </span>}
          {by}:
        </span>{' '}
        {t.priority === 'none' ? 'No priority yet' : ticketPriorityLabels[t.priority]}
        {info.source === 'ai' && info.confidence != null && (
          <span className="muted small"> ({Math.round(info.confidence * 100)}% sure)</span>
        )}
        {info.setUtc && <span className="muted small"> · {formatDate(info.setUtc)}</span>}
      </p>
      {info.checkNeeded && (
        <p className="small">
          <strong>The AI wasn't sure how urgent this is.</strong> Please read the ticket and set the priority.
        </p>
      )}
      {info.reasons.length > 0 && (
        <ul className="muted small priority-reasons">
          {info.reasons.map((r) => (
            <li key={r}>{r}</li>
          ))}
        </ul>
      )}
      {canAct && !changing && (
        <div className="row">
          <button type="button" className={info.checkNeeded ? 'primary small-button' : 'secondary small-button'} onClick={open}>
            {info.checkNeeded ? 'Set priority' : 'Change priority'}
          </button>
        </div>
      )}
      {canAct && changing && (
        <form className="priority-form" onSubmit={save}>
          <label htmlFor="pc-priority">Priority</label>
          <select id="pc-priority" value={priority} disabled={busy} onChange={(e) => setPriority(e.target.value as TicketPriority)}>
            {(Object.keys(ticketPriorityLabels) as TicketPriority[])
              .filter((p) => p !== 'none')
              .map((p) => (
                <option key={p} value={p}>
                  {ticketPriorityLabels[p]}
                </option>
              ))}
          </select>
          <label htmlFor="pc-reason">Why (optional)</label>
          <input
            id="pc-reason"
            maxLength={500}
            placeholder="For example: the whole practice can't send invoices"
            value={reason}
            disabled={busy}
            onChange={(e) => setReason(e.target.value)}
          />
          <div className="row">
            <button type="submit" className="primary small-button" disabled={busy}>
              Save
            </button>
            <button type="button" className="secondary small-button" disabled={busy} onClick={() => setChanging(false)}>
              Cancel
            </button>
          </div>
        </form>
      )}
      {error && (
        <p className="error" role="alert">
          {error}
        </p>
      )}
    </aside>
  );
}

/** "Suggested: Messaging · S2 · High → Priya [Accept] [Change]". Keyword triage, no AI service is called. */
function SuggestionCard({
  ticket: t,
  canAct,
  onChange,
}: {
  ticket: TicketDetail;
  canAct: boolean;
  onChange: (t: TicketDetail) => void;
}) {
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const s = t.suggestion!;

  async function send(action: 'accept' | 'dismiss') {
    setBusy(true);
    setError(null);
    try {
      onChange(await api<TicketDetail>(`/api/support/tickets/${t.id}/triage`, { method: 'POST', body: { action } }));
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  return (
    <aside className="suggestion" aria-label="Suggested triage">
      <p className="suggestion-line">
        <span className="suggestion-tag">
          <span aria-hidden="true">✦ </span>Suggested:
        </span> {s.categoryName} · {s.severity.toUpperCase()} ·{' '}
        {ticketPriorityLabels[s.priority]}
        {s.assigneeName && <> → {s.assigneeName}</>}
        <span className="muted small"> ({Math.round(s.confidence * 100)}% sure)</span>
      </p>
      {s.reasons.length > 0 && <p className="muted small suggestion-why">{s.reasons.join(' ')}</p>}
      {canAct && (
        <div className="row">
          <button type="button" className="primary small-button" disabled={busy} onClick={() => send('accept')}>
            Accept
          </button>
          <button
            type="button"
            className="secondary small-button"
            disabled={busy}
            onClick={() => document.getElementById('p-severity')?.focus()}
          >
            Change
          </button>
          <button type="button" className="link small" disabled={busy} onClick={() => send('dismiss')}>
            Dismiss
          </button>
        </div>
      )}
      {error && (
        <p className="error" role="alert">
          {error}
        </p>
      )}
    </aside>
  );
}

function useTicketAction(t: TicketDetail, onChange: (t: TicketDetail) => void) {
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  async function run(path: string, method: 'POST' | 'PUT' | 'DELETE', body?: unknown): Promise<boolean> {
    setBusy(true);
    setError(null);
    try {
      onChange(await api<TicketDetail>(`/api/support/tickets/${t.id}/${path}`, { method, body }));
      return true;
    } catch (e) {
      setError(errorMessage(e));
      return false;
    } finally {
      setBusy(false);
    }
  }
  return { busy, error, run };
}

function LinksSection({ ticket: t, canAct, onChange }: { ticket: TicketDetail; canAct: boolean; onChange: (t: TicketDetail) => void }) {
  const { busy, error, run } = useTicketAction(t, onChange);
  const [other, setOther] = useState('');

  return (
    <Section title={`Related tickets${t.links.length ? ` (${t.links.length})` : ''}`}>
      <ul className="link-list prop wide stack">
        {t.links.length === 0 && (
          <li>
            <Empty />
          </li>
        )}
        {t.links.map((l) => (
          <li key={l.id}>
            <a href={`#/support/tickets/${l.ticket.id}`}>{l.ticket.number}</a> <span className="break">{l.ticket.subject}</span>{' '}
            <span className="muted small">
              {l.kind === 'duplicate' ? (l.direction === 'to' ? 'this duplicates it' : 'duplicate of this') : 'related'} ·{' '}
              {statusLabel(l.ticket.status)}
            </span>
            {canAct && l.kind === 'related' && (
              <button type="button" className="chip-remove" aria-label={`Remove link to ${l.ticket.number}`} disabled={busy} onClick={() => run(`links/${l.id}`, 'DELETE')}>
                ×
              </button>
            )}
          </li>
        ))}
      </ul>
      {canAct && (
        <form
          className="chip-add prop wide stack"
          onSubmit={async (e) => {
            e.preventDefault();
            if (await run('links', 'POST', { ticket: other.trim(), kind: 'related' })) setOther('');
          }}
        >
          <label htmlFor="p-link" className="visually-hidden">
            Related ticket number
          </label>
          <input id="p-link" placeholder="KAV-2026-000123" value={other} onChange={(e) => setOther(e.target.value)} />
          <button type="submit" className="secondary small-button" disabled={busy || !other.trim()}>
            Link
          </button>
        </form>
      )}
      {error && (
        <p className="error prop wide stack" role="alert">
          {error}
        </p>
      )}
    </Section>
  );
}

function WorkItemsSection({ ticket: t, canAct, onChange }: { ticket: TicketDetail; canAct: boolean; onChange: (t: TicketDetail) => void }) {
  const { busy, error, run } = useTicketAction(t, onChange);
  const blank = { ref: '', title: '', url: '', status: '', release: '' };
  const [form, setForm] = useState(blank);
  const [adding, setAdding] = useState(false);

  return (
    <Section title={`Development work${t.workItems.length ? ` (${t.workItems.length})` : ''}`}>
      <ul className="link-list prop wide stack">
        {t.workItems.length === 0 && (
          <li>
            <Empty />
          </li>
        )}
        {t.workItems.map((w) => (
          <li key={w.id}>
            {w.url ? (
              <a href={w.url} target="_blank" rel="noreferrer noopener">
                <strong>{w.ref}</strong>
              </a>
            ) : (
              <strong>{w.ref}</strong>
            )}{' '}
            {w.title && <span className="break">{w.title}</span>}{' '}
            <span className="muted small">
              {[w.status, w.release && `release ${w.release}`].filter(Boolean).join(' · ')}
            </span>
            {canAct && (
              <button type="button" className="chip-remove" aria-label={`Remove ${w.ref}`} disabled={busy} onClick={() => run(`work-items/${w.id}`, 'DELETE')}>
                ×
              </button>
            )}
          </li>
        ))}
      </ul>
      {canAct && !adding && (
        <button type="button" className="secondary small-button" onClick={() => setAdding(true)}>
          Link work item
        </button>
      )}
      {canAct && adding && (
        <form
          className="prop wide stack work-form"
          onSubmit={async (e) => {
            e.preventDefault();
            if (await run('work-items', 'POST', form)) {
              setForm(blank);
              setAdding(false);
            }
          }}
        >
          <div className="field">
            <label htmlFor="w-ref">Reference</label>
            <input id="w-ref" required maxLength={40} placeholder="DEV-1182" value={form.ref} onChange={(e) => setForm({ ...form, ref: e.target.value })} />
          </div>
          <div className="field">
            <label htmlFor="w-title">Title</label>
            <input id="w-title" maxLength={200} value={form.title} onChange={(e) => setForm({ ...form, title: e.target.value })} />
          </div>
          <div className="field">
            <label htmlFor="w-url">Link</label>
            <input id="w-url" type="url" maxLength={500} placeholder="https://" value={form.url} onChange={(e) => setForm({ ...form, url: e.target.value })} />
          </div>
          <div className="field">
            <label htmlFor="w-status">Status</label>
            <input id="w-status" maxLength={40} placeholder="In progress" value={form.status} onChange={(e) => setForm({ ...form, status: e.target.value })} />
          </div>
          <div className="field">
            <label htmlFor="w-release">Release</label>
            <input id="w-release" maxLength={40} placeholder="2026.12" value={form.release} onChange={(e) => setForm({ ...form, release: e.target.value })} />
          </div>
          <div className="row">
            <button type="submit" className="primary small-button" disabled={busy}>
              Save
            </button>
            <button type="button" className="secondary small-button" onClick={() => setAdding(false)}>
              Cancel
            </button>
          </div>
        </form>
      )}
      {error && (
        <p className="error prop wide stack" role="alert">
          {error}
        </p>
      )}
    </Section>
  );
}

function CsatSection({ ticket: t, canAct, onChange }: { ticket: TicketDetail; canAct: boolean; onChange: (t: TicketDetail) => void }) {
  const { busy, error, run } = useTicketAction(t, onChange);
  const [score, setScore] = useState('5');
  const [comment, setComment] = useState('');

  return (
    <Section title="Customer satisfaction">
      {t.csatScore !== null ? (
        <Prop label="Rating" wide>
          <span className="csat" aria-label={`${t.csatScore} out of 5`}>
            {'★'.repeat(t.csatScore)}
            <span className="muted">{'★'.repeat(5 - t.csatScore)}</span>
          </span>{' '}
          {t.csatScore} out of 5{t.csatUtc && <span className="muted small">, {formatDate(t.csatUtc)}</span>}
          {t.csatComment && <span className="break csat-comment">“{t.csatComment}”</span>}
        </Prop>
      ) : (
        <p className="muted small prop wide stack">
          Not rated yet. The customer can rate it in Kavanii now that it&apos;s {isClosedStatus(t.status) ? 'closed' : 'resolved'}.
        </p>
      )}
      {canAct && t.csatScore === null && (
        <form
          className="chip-add prop wide stack"
          onSubmit={(e) => {
            e.preventDefault();
            run('csat', 'POST', { score: parseInt(score, 10), comment });
          }}
        >
          <label htmlFor="csat-score" className="visually-hidden">
            Rating the customer gave
          </label>
          <select id="csat-score" value={score} onChange={(e) => setScore(e.target.value)}>
            {[5, 4, 3, 2, 1].map((n) => (
              <option key={n} value={n}>
                {n} out of 5
              </option>
            ))}
          </select>
          <label htmlFor="csat-comment" className="visually-hidden">
            Comment
          </label>
          <input id="csat-comment" maxLength={1000} placeholder="Comment (optional)" value={comment} onChange={(e) => setComment(e.target.value)} />
          <button type="submit" className="secondary small-button" disabled={busy}>
            Record
          </button>
        </form>
      )}
      {error && (
        <p className="error prop wide stack" role="alert">
          {error}
        </p>
      )}
    </Section>
  );
}
