// The sales side of a lead (demo, opportunity value, expected close, lost reason) and the daily follow-up list.
import { useState, type FormEvent } from 'react';
import { formatDate, formatDay, formatMoney, type Me } from '../api';
import {
  demoOutcome,
  getOwners,
  getToday,
  leadStatusLabels,
  lostReasonLabels,
  lostReasons,
  scheduleDemo,
  setOpportunity,
  type LeadDetail,
  type LostReason,
  type TodayItem,
  type TodayKind,
} from './marketingApi';
import { EmptyState, ErrorText, Icon, Skeleton, useLoad } from './marketingShared';
import './marketingPipeline.css';

const closedStatuses = ['won', 'lost', 'not-interested', 'do-not-contact'];

/** A UTC ISO time as the value of a datetime-local input (the browser's local time). */
function toLocalInput(utc: string | null): string {
  if (!utc) return '';
  const d = new Date(utc);
  const pad = (n: number) => String(n).padStart(2, '0');
  return `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}T${pad(d.getHours())}:${pad(d.getMinutes())}`;
}

/** Tomorrow at 10am local, the usual first suggestion for a demo. */
function tomorrowAtTen(): string {
  const d = new Date();
  d.setDate(d.getDate() + 1);
  d.setHours(10, 0, 0, 0);
  return toLocalInput(d.toISOString());
}

/** Demo, opportunity value and expected close, on the lead page. */
export function PipelineCard({
  lead,
  busy,
  act,
}: {
  lead: LeadDetail;
  busy: boolean;
  act: (work: () => Promise<LeadDetail>) => Promise<void>;
}) {
  const p = lead.pipeline;
  const closed = closedStatuses.includes(lead.status);
  const demoPending = !!p?.demoAtUtc && !p.demoCompletedUtc;
  const [booking, setBooking] = useState(false);
  const [at, setAt] = useState(() => (demoPending ? toLocalInput(p!.demoAtUtc) : tomorrowAtTen()));
  const [note, setNote] = useState('');
  const [value, setValue] = useState(p?.opportunityValueCents != null ? String(p.opportunityValueCents / 100) : '');
  const [close, setClose] = useState(p?.expectedCloseDate ?? '');
  const [localError, setLocalError] = useState<string | null>(null);

  async function book(e: FormEvent) {
    e.preventDefault();
    if (!at) return setLocalError('Choose the demo date and time.');
    setLocalError(null);
    await act(() => scheduleDemo(lead.id, new Date(at).toISOString(), note.trim() || undefined));
    setBooking(false);
    setNote('');
  }

  async function saveOpportunity(e: FormEvent) {
    e.preventDefault();
    const v = value.trim() === '' ? null : Number(value);
    if (v !== null && (!Number.isFinite(v) || v < 0)) return setLocalError('Enter the monthly value in dollars.');
    setLocalError(null);
    await act(() => setOpportunity(lead.id, v, close || null));
  }

  const changed =
    (value.trim() === '' ? null : Math.round(Number(value) * 100)) !== (p?.opportunityValueCents ?? null) ||
    (close || null) !== (p?.expectedCloseDate ?? null);

  return (
    <div className="card pl-card">
      <h3>Opportunity</h3>
      <ErrorText error={localError} />
      {(lead.status === 'lost' || lead.status === 'not-interested') && p?.lostReason && (
        <p className="notice">
          {leadStatusLabels[lead.status]}: {lostReasonLabels[p.lostReason]}
          {p.lostNote && <> — {p.lostNote}</>}
        </p>
      )}
      {p?.nextAction && !closed && (
        <p className="pl-next">
          <Icon name="clock" size={15} />
          <span>
            <strong>Next:</strong> {p.nextAction}
            {p.nextActionDueUtc && <span className="muted"> · due {formatDate(p.nextActionDueUtc)}</span>}
          </span>
        </p>
      )}

      <h4>Demo</h4>
      {demoPending && !booking && (
        <div className="pl-demo">
          <span>
            Booked for <strong>{formatDate(p!.demoAtUtc)}</strong>
          </span>
          <div className="row">
            <button
              type="button"
              className="primary"
              disabled={busy}
              onClick={() => void act(() => demoOutcome(lead.id, 'completed'))}
            >
              It happened
            </button>
            <button
              type="button"
              className="secondary"
              disabled={busy}
              onClick={() => void act(() => demoOutcome(lead.id, 'no-show'))}
            >
              No-show
            </button>
            <button type="button" className="secondary" disabled={busy} onClick={() => setBooking(true)}>
              Move
            </button>
          </div>
        </div>
      )}
      {p?.demoCompletedUtc && !booking && <p className="muted">Demo completed {formatDay(p.demoCompletedUtc)}.</p>}
      {!demoPending && !booking && !closed && (
        <button type="button" className="secondary" disabled={busy} onClick={() => setBooking(true)}>
          <Icon name="clock" size={15} /> {p?.demoCompletedUtc ? 'Book another demo' : 'Book a demo'}
        </button>
      )}
      {booking && (
        <form className="pl-form" onSubmit={book}>
          <div className="field">
            <label htmlFor="pl-demo-at">Date and time</label>
            <input id="pl-demo-at" type="datetime-local" value={at} onChange={(e) => setAt(e.target.value)} required />
          </div>
          <div className="field">
            <label htmlFor="pl-demo-note">Note (optional)</label>
            <input
              id="pl-demo-note"
              maxLength={200}
              value={note}
              onChange={(e) => setNote(e.target.value)}
              placeholder="e.g. Practice manager and two physios"
            />
          </div>
          <div className="row">
            <button type="submit" className="primary" disabled={busy}>
              {demoPending ? 'Move the demo' : 'Book the demo'}
            </button>
            <button type="button" className="secondary" onClick={() => setBooking(false)}>
              Cancel
            </button>
          </div>
        </form>
      )}

      <h4>Value and close</h4>
      <form className="pl-form pl-opp" onSubmit={saveOpportunity}>
        <div className="field">
          <label htmlFor="pl-value">Monthly value ($, ex GST)</label>
          <input
            id="pl-value"
            type="number"
            min={0}
            step="1"
            inputMode="decimal"
            value={value}
            onChange={(e) => setValue(e.target.value)}
          />
        </div>
        <div className="field">
          <label htmlFor="pl-close">Expected close</label>
          <input id="pl-close" type="date" value={close} onChange={(e) => setClose(e.target.value)} />
        </div>
        <button type="submit" className="secondary" disabled={busy || !changed}>
          Save
        </button>
      </form>
    </div>
  );
}

/** Asks why, when a lead is marked lost or not interested. */
export function LostReasonPrompt({
  status,
  busy,
  onConfirm,
  onCancel,
}: {
  status: 'lost' | 'not-interested';
  busy: boolean;
  onConfirm: (reason: LostReason | undefined, note: string | undefined) => void;
  onCancel: () => void;
}) {
  const [reason, setReason] = useState<LostReason | ''>('');
  const [note, setNote] = useState('');
  const required = status === 'lost';
  return (
    <div className="pl-lost" role="group" aria-label={`Why ${leadStatusLabels[status].toLowerCase()}`}>
      <div className="field">
        <label htmlFor="pl-lost-reason">Why {required ? '' : '(optional)'}</label>
        <select id="pl-lost-reason" value={reason} onChange={(e) => setReason(e.target.value as LostReason | '')}>
          <option value="">Choose a reason</option>
          {lostReasons.map((r) => (
            <option key={r} value={r}>
              {lostReasonLabels[r]}
            </option>
          ))}
        </select>
      </div>
      <div className="field">
        <label htmlFor="pl-lost-note">Note (optional)</label>
        <input id="pl-lost-note" maxLength={500} value={note} onChange={(e) => setNote(e.target.value)} />
      </div>
      <div className="row">
        <button
          type="button"
          className="primary"
          disabled={busy || (required && !reason)}
          onClick={() => onConfirm(reason || undefined, note.trim() || undefined)}
        >
          Mark {leadStatusLabels[status].toLowerCase()}
        </button>
        <button type="button" className="secondary" onClick={onCancel}>
          Cancel
        </button>
      </div>
    </div>
  );
}

// ---------- Today ----------

const kindHeadings: Record<TodayKind, { title: string; tone: string }> = {
  demo: { title: 'Demos today', tone: 'info' },
  overdue: { title: 'Overdue follow-ups', tone: 'bad' },
  today: { title: 'Due today', tone: 'warn' },
  'trial-ending': { title: 'Trials ending soon', tone: 'warn' },
  'trial-expired': { title: 'Trials ended without paying', tone: 'bad' },
  'close-date': { title: 'Past their expected close', tone: 'neutral' },
};
const kindOrder = Object.keys(kindHeadings) as TodayKind[];

/** The daily follow-up list: what each owner needs to do today. */
export function TodayTab({ me }: { me: Me }) {
  const [owner, setOwner] = useState('me');
  const today = useLoad(() => getToday(owner), [owner]);
  const owners = useLoad(() => getOwners().then((r) => r.items), []);
  const items = today.data?.items ?? [];
  const groups = kindOrder
    .map((k) => ({ kind: k, items: items.filter((i) => i.kind === k) }))
    .filter((g) => g.items.length > 0);

  return (
    <section aria-labelledby="pl-today" className="pl-today">
      <div className="gx-section-head">
        <div>
          <h2 id="pl-today">Today</h2>
          <p>Demos, follow-ups that are due, and trials that need a call. Set a lead's next action to put it here.</p>
        </div>
        <span className="gx-field">
          <label htmlFor="pl-owner">Showing</label>
          <select id="pl-owner" value={owner} onChange={(e) => setOwner(e.target.value)}>
            <option value="me">My list ({me.name})</option>
            <option value="all">Everyone</option>
            {owners.data
              ?.filter((o) => o.id !== me.id)
              .map((o) => (
                <option key={o.id} value={o.id}>
                  {o.name}
                </option>
              ))}
          </select>
        </span>
      </div>
      <ErrorText error={today.error} />
      {!today.data && !today.error && <Skeleton rows={4} variant="table" label="Loading today's list…" />}
      {today.data && owner === 'all' && today.data.byOwner.length > 0 && (
        <div className="pl-owners" aria-label="Due by owner">
          {today.data.byOwner.map((o) => (
            <span key={o.owner} className="pl-owner-count">
              {o.owner} <strong>{o.count}</strong>
            </span>
          ))}
        </div>
      )}
      {today.data && items.length === 0 && (
        <EmptyState
          icon="check"
          title="Nothing due today"
          text={
            owner === 'me'
              ? 'No demos, due follow-ups or trials needing a call on your leads.'
              : 'No demos, due follow-ups or trials needing a call.'
          }
          action={
            <a className="gx-empty-link" href="#/marketing/leads">
              Open leads
            </a>
          }
        />
      )}
      {groups.map((g) => (
        <div key={g.kind} className="card pl-group">
          <h3>
            <span className={`badge ${kindHeadings[g.kind].tone}`}>{g.items.length}</span> {kindHeadings[g.kind].title}
          </h3>
          <ul className="pl-list">
            {g.items.map((i) => (
              <TodayRow key={`${i.kind}-${i.leadId}`} item={i} showOwner={owner !== 'me'} />
            ))}
          </ul>
        </div>
      ))}
    </section>
  );
}

function TodayRow({ item, showOwner }: { item: TodayItem; showOwner: boolean }) {
  return (
    <li>
      <a href={`#/marketing/leads/${item.leadId}`} className="pl-row">
        <span className="pl-row-main">
          <strong>{item.practiceName}</strong>
          <span>{item.what}</span>
        </span>
        <span className="pl-row-meta">
          <span className="badge neutral">{leadStatusLabels[item.status]}</span>
          {item.opportunityValueCents != null && <span>{formatMoney(item.opportunityValueCents)}/mo</span>}
          {item.dueUtc && (
            <span className="muted">
              {item.kind === 'trial-ending' ? formatDay(item.dueUtc) : formatDate(item.dueUtc)}
            </span>
          )}
          {showOwner && <span className="muted">{item.ownerName ?? 'Unassigned'}</span>}
        </span>
      </a>
    </li>
  );
}
