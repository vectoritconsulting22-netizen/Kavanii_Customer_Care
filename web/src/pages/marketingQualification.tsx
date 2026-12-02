// Lead qualification on the lead page: stage (new, MQL, SQL), score with fit and intent reasons, intent signals,
// first-touch attribution, the lead's history (touches, signals, merges, handovers) and the handover to Sales.
import { useState, type FormEvent } from 'react';
import { errorMessage, formatDate, formatDay } from '../api';
import { Markdown } from './knowledgeMarkdown';
import { getOwners, type LeadDetail, type LeadStage, type ScoreReason } from './marketingApi';
import { blank, ErrorText, Icon, Skeleton, useLoad } from './marketingShared';
import {
  addSignal,
  addTouch,
  getQualification,
  handoverLead,
  intentSignalLabels,
  setNextAction,
  type IntentSignal,
  type LeadEvent,
  type LeadQualification,
  type TouchInput,
} from './prospectsApi';
import './marketingProspects.css';

const stageLabels: Record<LeadStage, string> = { new: 'New', mql: 'MQL', sql: 'SQL' };
const stageTitles: Record<LeadStage, string> = {
  new: 'Not qualified yet',
  mql: 'Marketing-qualified: ready to hand to Sales',
  sql: 'Sales-qualified: handed to Sales',
};

export function StageBadge({ stage }: { stage: LeadStage | undefined }) {
  const s = stage ?? 'new';
  return (
    <span className={`badge ${s === 'sql' ? 'ok' : s === 'mql' ? 'info' : 'neutral'}`} title={stageTitles[s]}>
      {stageLabels[s]}
      <span className="visually-hidden"> ({stageTitles[s]})</span>
    </span>
  );
}

const eventLabels: Record<LeadEvent['kind'], string> = {
  touch: 'Visit',
  signal: 'Signal',
  merge: 'Merged',
  stage: 'Stage',
  handover: 'Handover',
};

function Reasons({ items, empty }: { items: ScoreReason[]; empty: string }) {
  if (items.length === 0) return <p className="muted small">{empty}</p>;
  return (
    <ul className="mkt-reasons">
      {items.map((r) => (
        <li key={r.label}>
          <span>{r.label}</span>
          <span className="mkt-points">+{r.points}</span>
        </li>
      ))}
    </ul>
  );
}

export function LeadQualificationPanel({ lead, onLeadChanged }: { lead: LeadDetail; onLeadChanged: () => void }) {
  const { data: q, setData, error } = useLoad(() => getQualification(lead.id), [lead.id, lead.updatedUtc]);
  const [busy, setBusy] = useState(false);
  const [actionError, setActionError] = useState<string | null>(null);
  const [note, setNote] = useState<string | null>(null);

  async function act(work: () => Promise<LeadQualification>, done?: string) {
    setBusy(true);
    setActionError(null);
    setNote(null);
    try {
      const next = await work();
      setData(next);
      if (done) setNote(done);
      onLeadChanged();
    } catch (e) {
      setActionError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  if (error) return <ErrorText error={error} />;
  if (!q) return <Skeleton rows={3} variant="cards" label="Loading qualification…" />;

  return (
    <section className="pq-qual" aria-labelledby="pq-qual-title">
      <h3 id="pq-qual-title" className="pq-section-title">
        Qualification and handover
      </h3>
      <ErrorText error={actionError} />
      {note && (
        <p className="notice ok" role="status">
          {note}
        </p>
      )}
      <div className="mkt-two">
        <div className="card">
          <h3 className="pq-card-title">
            <StageBadge stage={q.stage} /> Score {q.score} / 100
          </h3>
          <p className="muted small">
            Leads become marketing-qualified (MQL) at {q.threshold}.{q.mqlUtc && ` Qualified ${formatDay(q.mqlUtc)}.`}
            {q.sqlUtc && ` Handed to Sales ${formatDay(q.sqlUtc)}.`}
          </p>
          <div className="pq-bar" aria-hidden="true">
            <span className="pq-bar-fill" style={{ width: `${Math.min(100, q.score)}%` }} />
            <span className="pq-bar-mark" style={{ left: `${q.threshold}%` }} />
          </div>
          <h4 className="pq-sub">Fit (who they are)</h4>
          <Reasons items={q.fitReasons} empty="No fit signals yet. Add specialty, size, software and website." />
          <h4 className="pq-sub">Intent (what they've done)</h4>
          <Reasons items={q.intentReasons} empty="No intent signals yet." />
          <SignalButtons
            busy={busy}
            onSignal={(kind) => act(() => addSignal(lead.id, kind), `${intentSignalLabels[kind]} recorded.`)}
          />
        </div>
        <HandoverCard q={q} busy={busy} act={act} leadId={lead.id} />
      </div>
      <div className="mkt-two">
        <AttributionCard q={q} busy={busy} onTouch={(t) => act(() => addTouch(lead.id, t), 'Visit recorded.')} />
        <HistoryCard events={q.history} />
      </div>
    </section>
  );
}

function SignalButtons({ busy, onSignal }: { busy: boolean; onSignal: (kind: IntentSignal) => void }) {
  return (
    <div className="pq-signals" role="group" aria-label="Record an intent signal">
      <span className="muted small">Record a signal:</span>
      {(Object.keys(intentSignalLabels) as IntentSignal[]).map((k) => (
        <button key={k} type="button" className="secondary small" disabled={busy} onClick={() => onSignal(k)}>
          {intentSignalLabels[k]}
        </button>
      ))}
    </div>
  );
}

function HandoverCard({
  q,
  busy,
  act,
  leadId,
}: {
  q: LeadQualification;
  busy: boolean;
  act: (work: () => Promise<LeadQualification>, done?: string) => Promise<void>;
  leadId: string;
}) {
  const owners = useLoad(() => getOwners().then((r) => r.items.filter((o) => o.role === 'Sales')), []);
  const [ownerId, setOwnerId] = useState('');
  const [next, setNext] = useState('');
  const [due, setDue] = useState('');
  const [editingNext, setEditingNext] = useState(false);
  const latest = q.briefings[0];

  function submit(e: FormEvent) {
    e.preventDefault();
    void act(
      () =>
        handoverLead(leadId, {
          ownerId,
          nextAction: next.trim() || undefined,
          nextActionDueUtc: due ? new Date(`${due}T09:00:00`).toISOString() : undefined,
        }),
      'Handed to Sales. The briefing is saved below.',
    );
  }

  return (
    <div className="card">
      <h3 className="pq-card-title">Hand to Sales</h3>
      {q.canHandover ? (
        <form className="pq-handover" onSubmit={submit}>
          <p className="muted small">
            We'll write a briefing (who they are, why they qualified, what they've engaged with, and a suggested next
            step), assign the owner and set the next action.
          </p>
          <div className="field">
            <label htmlFor="pq-owner">Sales owner</label>
            <select id="pq-owner" required value={ownerId} onChange={(e) => setOwnerId(e.target.value)}>
              <option value="">Choose someone in Sales</option>
              {owners.data?.map((o) => (
                <option key={o.id} value={o.id}>
                  {o.name}
                </option>
              ))}
            </select>
            {owners.data && owners.data.length === 0 && (
              <p className="muted small">There's no one in the Sales team yet. Add a Sales staff member first.</p>
            )}
          </div>
          <div className="field">
            <label htmlFor="pq-next">Next action (optional)</label>
            <input
              id="pq-next"
              maxLength={500}
              value={next}
              placeholder="Leave blank to use the suggested next step"
              onChange={(e) => setNext(e.target.value)}
            />
          </div>
          <div className="field">
            <label htmlFor="pq-due">Due (optional, default in 2 days)</label>
            <input id="pq-due" type="date" value={due} onChange={(e) => setDue(e.target.value)} />
          </div>
          <button type="submit" className="primary" disabled={busy || !ownerId}>
            <Icon name="send" size={16} /> Hand to Sales
          </button>
        </form>
      ) : (
        <p className={q.stage === 'sql' ? 'muted' : 'notice'}>{q.handoverBlockedReason}</p>
      )}
      {q.stage === 'sql' && (
        <div className="pq-next">
          <h4 className="pq-sub">Next action</h4>
          {editingNext ? (
            <NextActionForm
              initial={q.nextAction ?? ''}
              busy={busy}
              onCancel={() => setEditingNext(false)}
              onSave={(text, dueDate) => {
                setEditingNext(false);
                void act(() => setNextAction(leadId, text, dueDate), 'Next action saved.');
              }}
            />
          ) : (
            <p>
              {blank(q.nextAction, 'None set')}
              {q.nextActionDueUtc && <span className="muted small"> · due {formatDay(q.nextActionDueUtc)}</span>}
              {q.ownerName && <span className="muted small"> · {q.ownerName}</span>}{' '}
              <button type="button" className="link" onClick={() => setEditingNext(true)}>
                Change
              </button>
            </p>
          )}
        </div>
      )}
      {latest && (
        <div className="pq-briefing">
          <h4 className="pq-sub">
            Briefing for {latest.ownerName ?? 'Sales'}{' '}
            {latest.aiDrafted && (
              <span className="badge info">
                <Icon name="sparkles" size={13} /> AI draft
              </span>
            )}
          </h4>
          <div className="kb-ai-card mkt-ai">
            <Markdown source={latest.body} />
          </div>
          <p className="muted small">
            {latest.aiDrafted ? 'Written by AI from the lead record: check it before relying on it. ' : ''}
            By {latest.createdBy}, {formatDate(latest.createdUtc)}, at score {latest.scoreAtHandover}.
          </p>
        </div>
      )}
    </div>
  );
}

function NextActionForm({
  initial,
  busy,
  onSave,
  onCancel,
}: {
  initial: string;
  busy: boolean;
  onSave: (text: string, dueUtc?: string) => void;
  onCancel: () => void;
}) {
  const [text, setText] = useState(initial);
  const [due, setDue] = useState('');
  return (
    <form
      className="pq-inline-form"
      onSubmit={(e) => {
        e.preventDefault();
        onSave(text.trim(), due ? new Date(`${due}T09:00:00`).toISOString() : undefined);
      }}
    >
      <label htmlFor="pq-next-edit" className="visually-hidden">
        Next action
      </label>
      <input id="pq-next-edit" maxLength={500} value={text} onChange={(e) => setText(e.target.value)} />
      <label htmlFor="pq-next-due" className="visually-hidden">
        Due date
      </label>
      <input id="pq-next-due" type="date" value={due} onChange={(e) => setDue(e.target.value)} />
      <button type="submit" className="primary small" disabled={busy}>
        Save
      </button>
      <button type="button" className="secondary small" onClick={onCancel}>
        Cancel
      </button>
    </form>
  );
}

const channelLabels: Record<string, string> = {
  organic: 'Organic search',
  paid: 'Paid ads',
  email: 'Email',
  social: 'Social',
  referral: 'Referral',
  direct: 'Direct',
  research: 'Prospect research',
};

function AttributionCard({
  q,
  busy,
  onTouch,
}: {
  q: LeadQualification;
  busy: boolean;
  onTouch: (t: TouchInput) => void;
}) {
  const a = q.attribution;
  const [form, setForm] = useState<TouchInput>({});
  const set = (k: keyof TouchInput) => (e: { target: { value: string } }) => setForm({ ...form, [k]: e.target.value });
  const utm = [a.utmSource, a.utmMedium, a.utmCampaign].filter(Boolean).join(' / ');
  return (
    <div className="card">
      <h3 className="pq-card-title">Where they came from</h3>
      <dl className="facts">
        <dt>First touch</dt>
        <dd>{a.channel ? (channelLabels[a.channel] ?? a.channel) : '—'}</dd>
        <dt>Landing page</dt>
        <dd className="break">{blank(a.landingPage)}</dd>
        <dt>UTM</dt>
        <dd className="break">{blank(utm)}</dd>
        {a.utmTerm && (
          <>
            <dt>Term</dt>
            <dd className="break">{a.utmTerm}</dd>
          </>
        )}
        <dt>Referrer</dt>
        <dd className="break">{blank(a.referrer)}</dd>
        <dt>When</dt>
        <dd>{a.firstTouchUtc ? formatDate(a.firstTouchUtc) : '—'}</dd>
      </dl>
      <details className="pq-touch">
        <summary>Record a visit</summary>
        <form
          onSubmit={(e) => {
            e.preventDefault();
            onTouch(form);
            setForm({});
          }}
        >
          {(
            [
              ['landingPage', 'Landing page'],
              ['utmSource', 'utm_source'],
              ['utmMedium', 'utm_medium'],
              ['utmCampaign', 'utm_campaign'],
              ['referrer', 'Referrer'],
            ] as [keyof TouchInput, string][]
          ).map(([k, label]) => (
            <div className="field" key={k}>
              <label htmlFor={`pq-touch-${k}`}>{label}</label>
              <input id={`pq-touch-${k}`} maxLength={500} value={form[k] ?? ''} onChange={set(k)} />
            </div>
          ))}
          <button type="submit" className="secondary" disabled={busy}>
            Save visit
          </button>
        </form>
      </details>
    </div>
  );
}

function HistoryCard({ events }: { events: LeadEvent[] }) {
  return (
    <div className="card">
      <h3 className="pq-card-title">History</h3>
      {events.length === 0 ? (
        <p className="muted">Nothing yet. Visits, signals, merges and handovers will show here.</p>
      ) : (
        <ol className="pq-history">
          {events.map((e) => (
            <li key={e.id}>
              <span
                className={`badge ${e.kind === 'merge' ? 'warn' : e.kind === 'handover' || e.kind === 'stage' ? 'info' : 'neutral'}`}
              >
                {eventLabels[e.kind]}
              </span>
              <span className="pq-history-text">
                {e.detail ??
                  [
                    channelLabels[e.code ?? ''] ?? e.code,
                    e.landingPage,
                    [e.utmSource, e.utmMedium, e.utmCampaign].filter(Boolean).join(' / '),
                  ]
                    .filter(Boolean)
                    .join(' · ')}
              </span>
              <span className="muted small">
                {formatDate(e.occurredUtc)} · {e.createdBy}
              </span>
            </li>
          ))}
        </ol>
      )}
    </div>
  );
}
