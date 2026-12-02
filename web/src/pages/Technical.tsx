// The technical team's workspace: views with counts on the left, the ticket list, and one sanitised ticket with the
// technical record (reproduction steps, investigation, root cause, permanent fix), work items and release. Technical
// staff never see customer records or write to the customer; questions go to Support as an internal note.
import { useCallback, useEffect, useId, useState, type FormEvent } from 'react';
import { errorMessage, formatDate, type Me } from '../api';
import './desk.css';
import './technical.css';
import { SearchIcon, initials } from './Support';
import {
  environmentLabels,
  formatLeft,
  severityLabels,
  slaStateLabels,
  slaTone,
  statusLabel,
  statusTone,
  type Environment,
  type Sla,
} from './supportApi';
import {
  technicalApi,
  type TechnicalDetail,
  type TechnicalRecordInput,
  type TechnicalRow,
  type TechnicalStatus,
  type TechnicalView,
  type TechnicalViewKey,
  type WorkItemInput,
} from './technicalApi';

const fallbackViews: TechnicalView[] = [
  { key: 'mine', label: 'My assigned', count: 0 },
  { key: 'unassigned', label: 'Unassigned', count: 0 },
  { key: 'critical', label: 'Critical incidents', count: 0 },
  { key: 'overdue', label: 'Overdue', count: 0 },
  { key: 'investigate', label: 'Needs investigation', count: 0 },
  { key: 'pending-customer', label: 'Pending customer', count: 0 },
  { key: 'defects', label: 'Defects', count: 0 },
  { key: 'features', label: 'Feature requests', count: 0 },
  { key: 'release', label: 'Release-related', count: 0 },
  { key: 'recent', label: 'Recently resolved', count: 0 },
];

const viewStorageKey = 'technical.view';

function savedView(): TechnicalViewKey {
  try {
    const v = localStorage.getItem(viewStorageKey);
    if (v && fallbackViews.some((f) => f.key === v)) return v as TechnicalViewKey;
  } catch {
    // Storage blocked: start on My assigned.
  }
  return 'mine';
}

export function TechnicalPage({ me, subPath }: { me: Me; subPath: string }) {
  const ticketId = /^[0-9a-f-]{36}$/i.test(subPath) ? subPath : null;
  const [view, setView] = useState<TechnicalViewKey>(savedView);
  const [views, setViews] = useState<TechnicalView[]>(fallbackViews);
  const [rows, setRows] = useState<TechnicalRow[] | null>(null);
  const [search, setSearch] = useState('');
  const [query, setQuery] = useState('');
  const [error, setError] = useState<string | null>(null);

  const loadViews = useCallback(() => {
    technicalApi
      .views()
      .then((r) => setViews(r.items))
      .catch((e) => setError(errorMessage(e)));
  }, []);

  const loadRows = useCallback(() => {
    technicalApi
      .tickets(view, query)
      .then((r) => {
        setRows(r.items);
        setError(null);
      })
      .catch((e) => setError(errorMessage(e)));
  }, [view, query]);

  useEffect(loadViews, [loadViews]);
  useEffect(loadRows, [loadRows]);

  // Search as you type, a moment after the typing stops.
  useEffect(() => {
    const q = search.trim();
    if (q === query) return;
    const timer = window.setTimeout(() => setQuery(q), 350);
    return () => window.clearTimeout(timer);
  }, [search, query]);

  function choose(key: TechnicalViewKey) {
    setView(key);
    setRows(null);
    try {
      localStorage.setItem(viewStorageKey, key);
    } catch {
      // Only a convenience.
    }
  }

  function onSearch(e: FormEvent) {
    e.preventDefault();
    setQuery(search.trim());
  }

  const changed = useCallback(() => {
    loadViews();
    loadRows();
  }, [loadViews, loadRows]);

  return (
    <div className="tech">
      <header className="dk-page-head">
        <div className="dk-page-title">
          <h1 className="tech-title">Technical workspace</h1>
          <p className="dk-purpose">Defects, incidents and feature requests that need the technical team, sanitised.</p>
        </div>
        <div className="dk-page-actions">
          <a className="dk-button secondary" href="#/knowledge">
            Knowledge base
          </a>
        </div>
      </header>
      <p className="tech-privacy notice warn" role="note">
        No access to practice databases or patient information. You see only what the customer sent, sanitised.
      </p>
      {error && (
        <p className="error" role="alert">
          {error}
        </p>
      )}
      <div className="tech-grid">
        <nav className="tech-views" aria-label="Technical views">
          <ul>
            {views.map((v) => (
              <li key={v.key}>
                <button
                  type="button"
                  className={`tech-view${v.key === view ? ' on' : ''}${v.key === 'critical' && v.count > 0 ? ' alarm' : ''}`}
                  aria-pressed={v.key === view}
                  onClick={() => choose(v.key)}
                >
                  <span>{v.label}</span>
                  <span className="tech-count dk-pill-count">{v.count}</span>
                </button>
              </li>
            ))}
          </ul>
        </nav>

        <section className="tech-list" aria-label="Tickets">
          <form className="tech-search dk-search" onSubmit={onSearch} role="search">
            <label htmlFor="tech-search" className="sr-only">
              Search by ticket number or subject
            </label>
            <SearchIcon />
            <input
              id="tech-search"
              type="search"
              placeholder="KAV-2026-… or subject"
              value={search}
              onChange={(e) => setSearch(e.target.value)}
            />
            <button type="submit" className="visually-hidden">
              Search
            </button>
          </form>
          {rows === null ? (
            <p className="muted dk-loading">Loading…</p>
          ) : rows.length === 0 ? (
            <div className="dk-empty">
              <p className="dk-empty-title">Nothing here</p>
              <p className="muted small">No tickets in this view{query ? ' match the search' : ''}.</p>
            </div>
          ) : (
            <ul className="tech-cards">
              {rows.map((r) => (
                <li key={r.id}>
                  <a href={`#/technical/${r.id}`} aria-current={r.id === ticketId ? 'true' : undefined}>
                    <span className="tech-card-top">
                      <span className="dk-ref">{r.number}</span>
                      <span className={`severity ${r.severity}`}>{r.severity.toUpperCase()}</span>
                    </span>
                    <span className="tech-card-subject">{r.subject}</span>
                    <span className="tech-card-foot">
                      <span className={`badge ${statusTone(r.status)}`}>{statusLabel(r.status)}</span>
                      {r.module && <span className="muted small">{r.module}</span>}
                      <SlaText sla={r.sla} />
                    </span>
                  </a>
                </li>
              ))}
            </ul>
          )}
        </section>

        <section className="tech-panel" aria-label="Ticket">
          {ticketId ? (
            <TicketPanel key={ticketId} id={ticketId} me={me} onChanged={changed} />
          ) : (
            <div className="dk-empty">
              <p className="dk-empty-title">Choose a ticket</p>
              <p className="muted small">Pick one from the list to see the diagnostics and the technical record.</p>
            </div>
          )}
        </section>
      </div>
    </div>
  );
}

function SlaText({ sla }: { sla: Sla }) {
  if (sla.state === 'none') return null;
  const tone = slaTone(sla.state);
  return (
    <span className={`sla-chip ${tone}`}>
      {sla.minutesLeft !== null && (sla.state === 'running' || sla.state === 'due-soon' || sla.state === 'overdue')
        ? formatLeft(sla.minutesLeft)
        : slaStateLabels[sla.state]}
    </span>
  );
}

function recordInput(d: TechnicalDetail): TechnicalRecordInput {
  return {
    reproductionSteps: d.record.reproductionSteps ?? '',
    investigationNotes: d.record.investigationNotes ?? '',
    rootCause: d.record.rootCause ?? '',
    permanentFix: d.record.permanentFix ?? '',
    release: d.record.release ?? '',
  };
}

const emptyWorkItem: WorkItemInput = { ref: '', title: '', url: '', status: '', release: '' };

function TicketPanel({ id, me, onChanged }: { id: string; me: Me; onChanged: () => void }) {
  const [detail, setDetail] = useState<TechnicalDetail | null>(null);
  const [record, setRecord] = useState<TechnicalRecordInput | null>(null);
  const [dirty, setDirty] = useState(false);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [notice, setNotice] = useState<string | null>(null);
  const [asking, setAsking] = useState(false);
  const [question, setQuestion] = useState('');
  const [resolving, setResolving] = useState(false);
  const [resolution, setResolution] = useState('');
  const [workItem, setWorkItem] = useState<WorkItemInput>(emptyWorkItem);
  const [related, setRelated] = useState('');

  useEffect(() => {
    let live = true;
    technicalApi
      .ticket(id)
      .then((d) => {
        if (!live) return;
        setDetail(d);
        setRecord(recordInput(d));
      })
      .catch((e) => live && setError(errorMessage(e)));
    return () => {
      live = false;
    };
  }, [id]);

  async function run(action: () => Promise<TechnicalDetail>, done: string, keepRecord = false) {
    setBusy(true);
    setError(null);
    setNotice(null);
    try {
      const d = await action();
      setDetail(d);
      if (!keepRecord || !dirty) {
        setRecord(recordInput(d));
        setDirty(false);
      }
      setNotice(done);
      onChanged();
      return true;
    } catch (e) {
      setError(errorMessage(e));
      return false;
    } finally {
      setBusy(false);
    }
  }

  if (!detail || !record) {
    return error ? (
      <p className="error" role="alert">
        {error}
      </p>
    ) : (
      <p className="muted">Loading…</p>
    );
  }

  const d = detail;
  const hasFix = record.rootCause.trim() !== '' && record.permanentFix.trim() !== '';
  const diag = d.diagnostics;
  const diagParts = [
    diag.module && `module ${diag.module}`,
    diag.appVersion && `v${diag.appVersion}`,
    environmentLabels[diag.environment as Environment] ?? diag.environment,
    diag.browser,
    diag.route && `route ${diag.route}`,
  ].filter(Boolean);

  function edit(field: keyof TechnicalRecordInput, value: string) {
    setRecord((r) => (r ? { ...r, [field]: value } : r));
    setDirty(true);
  }

  async function saveRecord(e: FormEvent) {
    e.preventDefault();
    if (record) await run(() => technicalApi.saveRecord(d.id, record), 'Technical record saved.');
  }

  async function ask(e: FormEvent) {
    e.preventDefault();
    const ok = await run(
      () => technicalApi.requestInfo(d.id, question),
      d.ownerIsSupport
        ? 'Sent to Support as an internal note; the ticket is now Pending customer.'
        : 'Posted as an internal note for Support to send to the customer.',
      true,
    );
    if (ok) {
      setQuestion('');
      setAsking(false);
    }
  }

  async function resolve(e: FormEvent) {
    e.preventDefault();
    if (dirty && record) {
      try {
        await technicalApi.saveRecord(d.id, record);
        setDirty(false);
      } catch (err) {
        setError(errorMessage(err));
        return;
      }
    }
    const ok = await run(() => technicalApi.resolve(d.id, resolution.trim()), 'Resolved.');
    if (ok) {
      setResolving(false);
      setResolution('');
    }
  }

  async function addWorkItem(e: FormEvent) {
    e.preventDefault();
    const ok = await run(() => technicalApi.addWorkItem(d.id, workItem), `Linked ${workItem.ref.toUpperCase()}.`, true);
    if (ok) setWorkItem(emptyWorkItem);
  }

  async function addLink(e: FormEvent) {
    e.preventDefault();
    const ok = await run(() => technicalApi.addLink(d.id, related.trim()), 'Related ticket linked.', true);
    if (ok) setRelated('');
  }

  const setStatus = (status: TechnicalStatus, done: string) => run(() => technicalApi.setStatus(d.id, status), done, true);

  return (
    <article className="tech-ticket">
      <header className="tech-ticket-head">
        <p className="desk-kicker">
          <span className="ticket-number">{d.number}</span>
          <span className={`badge ${statusTone(d.status)}`}>{statusLabel(d.status)}</span>
          <span className={`severity ${d.severity}`}>{severityLabels[d.severity]}</span>
        </p>
        <h2>
          <span className="visually-hidden">{d.number} </span>
          {d.subject}
          <span className="visually-hidden"> · {d.severity.toUpperCase()}</span>
        </h2>
        <p className="tech-meta small">
          {d.orgNumber && <span>{d.orgNumber}</span>}
          <span>Owner: {d.assigneeName ?? 'nobody'}</span>
          {d.deskCategoryName && <span>{d.deskCategoryName}</span>}
          {d.classification && <span>{d.classification}</span>}
        </p>
      </header>

      <p className="tech-diag">
        <strong>Diagnostics (sanitised)</strong> {diagParts.length > 0 ? diagParts.join(', ') : 'none sent'}
      </p>

      <div className="sla-clocks tech-sla">
        <div className={`sla-clock ${slaTone(d.sla.responseState)}`}>
          <span className="prop-label">Response due</span>
          <span>{d.sla.responseDueUtc ? formatDate(d.sla.responseDueUtc) : 'No target'}</span>
          <span className="small">{slaStateLabels[d.sla.responseState]}</span>
        </div>
        <div className={`sla-clock ${slaTone(d.sla.resolveState)}`}>
          <span className="prop-label">Resolve due</span>
          <span>{d.sla.resolveDueUtc ? formatDate(d.sla.resolveDueUtc) : 'No target'}</span>
          <span className="small">
            {d.sla.resolveMinutesLeft !== null && d.isActive && !d.sla.pausedUtc
              ? formatLeft(d.sla.resolveMinutesLeft)
              : slaStateLabels[d.sla.resolveState]}
          </span>
        </div>
      </div>
      {d.sla.policy && <p className="muted small">{d.sla.policy}</p>}

      {error && (
        <p className="error" role="alert">
          {error}
        </p>
      )}
      {notice && (
        <p className="notice" role="status">
          {notice}
        </p>
      )}

      {d.isActive && (
        <div className="tech-actions">
          <button type="button" className="secondary" disabled={busy} onClick={() => setAsking((a) => !a)} aria-expanded={asking}>
            Ask Support for customer info
          </button>
          <button
            type="button"
            className="secondary"
            disabled={busy || d.status === 'pending-third-party'}
            onClick={() => setStatus('pending-third-party', 'Now Pending third party.')}
          >
            Pending third party
          </button>
          <button
            type="button"
            className="secondary"
            disabled={busy || d.status === 'in-progress'}
            onClick={() => setStatus('in-progress', 'Now In progress.')}
          >
            In progress
          </button>
          <button
            type="button"
            className="secondary"
            disabled={busy || d.status === 'pending-technical'}
            onClick={() => setStatus('pending-technical', 'Now Pending technical team.')}
          >
            Pending technical
          </button>
          <button type="button" className="primary" disabled={busy} onClick={() => setResolving((r) => !r)} aria-expanded={resolving}>
            Resolve
          </button>
        </div>
      )}

      {asking && (
        <form className="tech-box note" onSubmit={ask}>
          <label className="field">
            <span>What do you need from the customer?</span>
            <textarea rows={3} value={question} onChange={(e) => setQuestion(e.target.value)} maxLength={5000} required />
          </label>
          <p className="muted small">
            {d.ownerIsSupport
              ? `Goes to ${d.assigneeName} as an internal note, and the ticket moves to Pending customer.`
              : 'Nobody from Support owns this ticket, so it is posted as an internal note for Support to send.'}{' '}
            The technical team never writes to the customer.
          </p>
          <div className="row">
            <button type="submit" className="primary" disabled={busy || question.trim() === ''}>
              Send to Support
            </button>
            <button type="button" className="secondary" onClick={() => setAsking(false)}>
              Cancel
            </button>
          </div>
        </form>
      )}

      {resolving && (
        <form className="tech-box" onSubmit={resolve}>
          {hasFix ? (
            <p className="small">
              The root cause and permanent fix will be saved as the ticket's resolution (staff only) unless you write one.
            </p>
          ) : (
            <p className="small">Record the root cause and permanent fix below, or write a resolution, to resolve.</p>
          )}
          <label className="field">
            <span>Resolution (optional)</span>
            <textarea rows={3} value={resolution} onChange={(e) => setResolution(e.target.value)} maxLength={20000} />
          </label>
          <div className="row">
            <button type="submit" className="primary" disabled={busy || (!hasFix && resolution.trim() === '' && !d.resolution)}>
              Mark resolved
            </button>
            <button type="button" className="secondary" onClick={() => setResolving(false)}>
              Cancel
            </button>
          </div>
        </form>
      )}

      <form className="tech-record" onSubmit={saveRecord}>
        <RecordField label="Reproduction steps" value={record.reproductionSteps} onChange={(v) => edit('reproductionSteps', v)} />
        <RecordField label="Investigation notes" value={record.investigationNotes} onChange={(v) => edit('investigationNotes', v)} />
        <RecordField label="Root cause" value={record.rootCause} onChange={(v) => edit('rootCause', v)} />
        <RecordField label="Permanent fix" value={record.permanentFix} onChange={(v) => edit('permanentFix', v)} />
        <div className="row tech-record-foot">
          <button type="submit" className="primary" disabled={busy || !dirty}>
            Save technical record
          </button>
          {d.record.updatedBy && d.record.updatedUtc && (
            <span className="muted small">
              Last saved by {d.record.updatedBy}, {formatDate(d.record.updatedUtc)}
            </span>
          )}
        </div>

        <section className="tech-section">
          <h3>Linked work items and release</h3>
          <label className="field tech-release">
            <span>Release</span>
            <input value={record.release} maxLength={40} placeholder="2026.12" onChange={(e) => edit('release', e.target.value)} />
          </label>
          {d.workItems.length === 0 ? (
            <p className="muted small">No work items linked.</p>
          ) : (
            <ul className="link-list">
              {d.workItems.map((w) => (
                <li key={w.id}>
                  {w.url ? (
                    <a href={w.url} target="_blank" rel="noreferrer noopener">
                      {w.ref}
                    </a>
                  ) : (
                    <strong>{w.ref}</strong>
                  )}
                  {w.title && ` ${w.title}`}
                  {w.status && <span className="muted"> · {w.status}</span>}
                  {w.release && <span className="muted"> · release {w.release}</span>}
                </li>
              ))}
            </ul>
          )}
        </section>
      </form>

      <form className="tech-inline" onSubmit={addWorkItem} aria-label="Link a work item">
        <input
          aria-label="Work item reference"
          placeholder="DEV-1182"
          value={workItem.ref}
          maxLength={40}
          onChange={(e) => setWorkItem({ ...workItem, ref: e.target.value })}
        />
        <input
          aria-label="Title"
          placeholder="Title"
          value={workItem.title}
          maxLength={200}
          onChange={(e) => setWorkItem({ ...workItem, title: e.target.value })}
        />
        <input
          aria-label="Link"
          placeholder="https://…"
          value={workItem.url}
          maxLength={500}
          onChange={(e) => setWorkItem({ ...workItem, url: e.target.value })}
        />
        <input
          aria-label="Work item release"
          placeholder="Release"
          value={workItem.release}
          maxLength={40}
          onChange={(e) => setWorkItem({ ...workItem, release: e.target.value })}
        />
        <button type="submit" className="secondary small-button" disabled={busy || workItem.ref.trim() === ''}>
          Link work item
        </button>
      </form>

      <section className="tech-section">
        <h3>Related tickets</h3>
        {d.links.length === 0 ? (
          <p className="muted small">None.</p>
        ) : (
          <ul className="link-list">
            {d.links.map((l) => (
              <li key={l.id}>
                <a href={`#/technical/${l.ticketId}`}>{l.number}</a> {l.subject}{' '}
                <span className="muted">
                  · {statusLabel(l.status)}
                  {l.kind === 'duplicate' ? ' · duplicate' : ''}
                </span>
              </li>
            ))}
          </ul>
        )}
        <form className="tech-inline" onSubmit={addLink}>
          <input
            aria-label="Related ticket number"
            placeholder="KAV-2026-000123"
            value={related}
            onChange={(e) => setRelated(e.target.value)}
          />
          <button type="submit" className="secondary small-button" disabled={busy || related.trim() === ''}>
            Link ticket
          </button>
        </form>
      </section>

      {d.resolution && (
        <section className="tech-section">
          <h3>Resolution (staff only)</h3>
          <p className="tech-pre">{d.resolution}</p>
        </section>
      )}

      <section className="tech-section">
        <h3>What the customer sent (sanitised)</h3>
        <ol className="tech-messages">
          {d.messages.map((m) => (
            <li key={m.id} className={`message tech-message ${m.visibility} ${m.from}`}>
              <p className="message-head small">
                <span className={`dk-avatar sm ${m.visibility === 'internal' ? 'internal' : m.from === 'customer' ? 'customer' : 'support'}`} aria-hidden="true">
                  {initials(m.author)}
                </span>
                <strong>{m.author}</strong>
                {m.visibility === 'internal' && <span className="badge warn">Internal note</span>}
                <span className="muted">{formatDate(m.createdUtc)}</span>
                {m.attachments > 0 && (
                  <span className="muted">
                    · {m.attachments} attachment{m.attachments === 1 ? '' : 's'} (not shown here)
                  </span>
                )}
              </p>
              <p className="tech-pre">{m.text}</p>
            </li>
          ))}
        </ol>
      </section>
      {me.role === 'Technical' && (
        <p className="muted small">Replies to the customer are sent by Support. Use Ask Support for customer info.</p>
      )}
    </article>
  );
}

function RecordField({ label, value, onChange }: { label: string; value: string; onChange: (v: string) => void }) {
  const id = useId();
  return (
    <section className="tech-section">
      <h3>
        <label htmlFor={id}>{label}</label>
      </h3>
      <textarea id={id} rows={3} value={value} maxLength={10000} onChange={(e) => onChange(e.target.value)} />
    </section>
  );
}
