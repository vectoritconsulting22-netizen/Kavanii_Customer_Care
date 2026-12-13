// Strategy → Scorecard, Roadmap & checks, Costs & channels: the marketing strategy's KPIs against target, the go/no-go
// checks that release each phase's budget, the roadmap, the marketing cost ledger and the planned channel mix.
import { useState, type FormEvent } from 'react';
import { errorMessage, formatDate } from '../api';
import {
  addCost,
  addRoadmapItem,
  deleteCost,
  deleteRoadmapItem,
  getCosts,
  getScorecard,
  saveChannelPlan,
  saveScorecardTargets,
  seedRoadmap,
  updateGate,
  updateRoadmapItem,
  type GateStatus,
  type KpiStatus,
  type KpiUnit,
  type RoadmapItem,
  type RoadmapStatus,
  type Scorecard,
  type ScorecardChannel,
  type ScorecardGate,
  type ScorecardHold,
  type ScorecardKpi,
  type ScorecardPoint,
  type ScorecardTargets,
  type TargetsRequest,
} from './scorecardApi';
import { ConfirmButton, EmptyState, ErrorText, Icon, Skeleton, useLoad } from './marketingShared';
import './scorecard.css';

// ---------- Formatting ----------

const whole = new Intl.NumberFormat('en-AU', { maximumFractionDigits: 0 });
const oneDp = new Intl.NumberFormat('en-AU', { maximumFractionDigits: 1 });

export function formatKpi(unit: KpiUnit, value: number | null | undefined): string {
  if (value == null) return '—';
  switch (unit) {
    case 'money':
      return `$${whole.format(value)}`;
    case 'percent':
      return `${oneDp.format(value)}%`;
    case 'months':
      return `${oneDp.format(value)} mo`;
    default:
      return whole.format(value);
  }
}

const dayFormat = new Intl.DateTimeFormat('en-AU', { day: 'numeric', month: 'short', year: 'numeric' });
/** A yyyy-MM-dd date (no time zone) as "14 Dec 2026". */
export const formatIsoDay = (iso: string | null | undefined, empty = '—') =>
  iso ? dayFormat.format(new Date(`${iso.slice(0, 10)}T00:00:00`)) : empty;

export const kpiStatusInfo: Record<KpiStatus, { label: string; tone: string }> = {
  met: { label: 'On target', tone: 'ok' },
  close: { label: 'Close', tone: 'warn' },
  off: { label: 'Off target', tone: 'bad' },
  'no-data': { label: 'No data yet', tone: 'neutral' },
};

const gateStatusInfo: Record<GateStatus, { label: string; tone: string }> = {
  passed: { label: 'Go: passed', tone: 'ok' },
  met: { label: 'Met so far', tone: 'ok' },
  watch: { label: 'Not met yet', tone: 'warn' },
  missed: { label: 'Missed', tone: 'bad' },
  held: { label: 'On hold', tone: 'bad' },
};

const roadmapStatusInfo: Record<RoadmapStatus, { label: string; tone: string }> = {
  'not-started': { label: 'Not started', tone: 'neutral' },
  'in-progress': { label: 'In progress', tone: 'info' },
  done: { label: 'Done', tone: 'ok' },
  blocked: { label: 'Blocked', tone: 'bad' },
};

function targetText(k: { unit: KpiUnit; direction: 'up' | 'down'; target: number | null }) {
  if (k.target == null) return 'No target';
  return `${k.direction === 'down' ? 'At most' : 'At least'} ${formatKpi(k.unit, k.target)}`;
}

/** The "spend is on hold" banner, shared with the Home card. */
export function HoldBanner({ hold }: { hold: ScorecardHold }) {
  if (!hold.holding) return null;
  return (
    <p className="sc-hold" role="alert">
      <Icon name="alert" size={18} />
      <span>
        <strong>Hold marketing spend at its current level.</strong> {hold.reason}{' '}
        {hold.gates.length > 0 && <span className="muted">Failing: {hold.gates.join(', ')}.</span>}
      </span>
    </p>
  );
}

function Sparkline({ points, unit, label }: { points: ScorecardPoint[]; unit: KpiUnit; label: string }) {
  const values = points.map((p) => p.value);
  const known = values.filter((v): v is number => v != null);
  if (known.length < 2) return <span className="sc-spark-empty muted small">Not enough months for a trend</span>;
  const w = 120;
  const h = 32;
  const min = Math.min(...known);
  const max = Math.max(...known);
  const span = max - min || 1;
  const step = points.length > 1 ? w / (points.length - 1) : w;
  const coords = points
    .map((p, i) => (p.value == null ? null : `${(i * step).toFixed(1)},${(h - 3 - ((p.value - min) / span) * (h - 6)).toFixed(1)}`))
    .filter(Boolean)
    .join(' ');
  const summary = points.map((p) => `${p.label}${p.partial ? ' (so far)' : ''}: ${formatKpi(unit, p.value)}`).join(', ');
  return (
    <svg className="sc-spark" viewBox={`0 0 ${w} ${h}`} width={w} height={h} role="img" aria-label={`${label} by month: ${summary}`}>
      <polyline points={coords} fill="none" stroke="currentColor" strokeWidth="2" strokeLinejoin="round" strokeLinecap="round" />
    </svg>
  );
}

// ---------- Scorecard ----------

export function ScorecardTab({ manage }: { manage: boolean }) {
  const { data, setData, error, reload } = useLoad(getScorecard, []);
  const [editing, setEditing] = useState(false);
  if (error && !data) return <ErrorText error={error} />;
  if (!data) return <Skeleton rows={6} variant="cards" label="Loading the scorecard…" />;
  const counts = data.kpis.reduce(
    (acc, k) => ({ ...acc, [k.status]: (acc[k.status] ?? 0) + 1 }),
    {} as Partial<Record<KpiStatus, number>>,
  );

  return (
    <div className="sc">
      <HoldBanner hold={data.hold} />
      <section className="card sc-hero" aria-labelledby="sc-title">
        <div>
          <h2 id="sc-title">
            {whole.format(data.targetCustomers)} paying practices and {formatKpi('money', data.targets.targetMrrDollars)} MRR by{' '}
            {formatIsoDay(data.targetDate)}
          </h2>
          <p className="muted small">
            KPIs from the marketing strategy, measured over {data.window.toLowerCase()} unless the card says otherwise. Updated{' '}
            {formatDate(data.generatedUtc)}.
          </p>
        </div>
        <ul className="sc-counts" aria-label="KPIs by status">
          {(['met', 'close', 'off', 'no-data'] as KpiStatus[]).map((s) => (
            <li key={s}>
              <strong>{counts[s] ?? 0}</strong>
              <span className={`badge ${kpiStatusInfo[s].tone}`}>{kpiStatusInfo[s].label}</span>
            </li>
          ))}
        </ul>
      </section>

      <ul className="sc-kpis" aria-label="Strategy KPIs">
        {data.kpis.map((k) => (
          <KpiCard key={k.key} k={k} />
        ))}
      </ul>

      <section className="card" aria-labelledby="sc-funnel">
        <h3 id="sc-funnel">This month’s funnel</h3>
        <p className="muted small">
          “Due by now” is the monthly need scaled to how far through the month we are. Needs come from the growth target and
          the strategy’s rates.
        </p>
        <table className="responsive">
          <thead>
            <tr>
              <th scope="col">Stage</th>
              <th scope="col">This month</th>
              <th scope="col">Due by now</th>
              <th scope="col">Needed a month</th>
            </tr>
          </thead>
          <tbody>
            {data.funnel.map((f) => {
              const behind = f.dueByNow != null && f.thisMonth < f.dueByNow;
              return (
                <tr key={f.key}>
                  <th scope="row" data-label="Stage">
                    {f.label}
                  </th>
                  <td data-label="This month">
                    <strong>{whole.format(f.thisMonth)}</strong>{' '}
                    {f.dueByNow != null && (
                      <span className={`badge ${behind ? 'warn' : 'ok'}`}>{behind ? 'Behind' : 'On pace'}</span>
                    )}
                  </td>
                  <td data-label="Due by now">{f.dueByNow == null ? '—' : oneDp.format(f.dueByNow)}</td>
                  <td data-label="Needed a month">{f.neededPerMonth == null ? '—' : oneDp.format(f.neededPerMonth)}</td>
                </tr>
              );
            })}
          </tbody>
        </table>
      </section>

      <section className="card" aria-labelledby="sc-targets">
        <div className="sc-head">
          <div>
            <h3 id="sc-targets">Targets</h3>
            <p className="muted small">
              {data.targets.saved
                ? `Set by ${data.targets.updatedBy ?? 'staff'} on ${formatDate(data.targets.updatedUtc)}.`
                : 'These are the strategy document’s numbers. Change them here if the plan changes.'}{' '}
              The customer count and date are set on the Growth target tab.
            </p>
          </div>
          {manage && !editing && (
            <button type="button" className="secondary" onClick={() => setEditing(true)}>
              Change targets
            </button>
          )}
        </div>
        {editing ? (
          <TargetsForm
            targets={data.targets}
            onCancel={() => setEditing(false)}
            onSaved={(t) => {
              setData({ ...data, targets: t });
              setEditing(false);
              reload();
            }}
          />
        ) : (
          <TargetsList t={data.targets} />
        )}
      </section>

      {data.notes.length > 0 && (
        <ul className="sc-notes muted small" aria-label="How these numbers are worked out">
          {data.notes.map((n, i) => (
            <li key={i}>{n}</li>
          ))}
        </ul>
      )}
    </div>
  );
}

function KpiCard({ k }: { k: ScorecardKpi }) {
  const s = kpiStatusInfo[k.status];
  return (
    <li className={`card sc-kpi ${s.tone}`}>
      <div className="sc-kpi-head">
        <h3>{k.label}</h3>
        <span className={`badge ${s.tone}`}>{s.label}</span>
      </div>
      <p className="sc-kpi-value">
        <strong>{formatKpi(k.unit, k.actual)}</strong>
        <span className="muted small">{targetText(k)}</span>
      </p>
      <Sparkline points={k.trend} unit={k.unit} label={k.label} />
      {k.detail && <p className="small">{k.detail}</p>}
      <details className="small">
        <summary>How it’s measured ({k.window.toLowerCase()})</summary>
        <p className="muted">{k.howMeasured}</p>
      </details>
      <a className="small" href={k.link}>
        See the detail
      </a>
    </li>
  );
}

const targetFields: { key: keyof TargetsRequest; label: string; unit: KpiUnit; hint?: string }[] = [
  { key: 'targetMrrDollars', label: 'MRR target', unit: 'money' },
  { key: 'visitorToTrialPercent', label: 'Visitor → trial', unit: 'percent' },
  { key: 'activationPercent', label: 'Trials activated within 7 days', unit: 'percent' },
  { key: 'trialToPaidPercent', label: 'Trial → paid', unit: 'percent' },
  { key: 'costPerTrialMaxDollars', label: 'Cost per trial, at most', unit: 'money' },
  { key: 'cacMaxDollars', label: 'CAC, at most', unit: 'money' },
  { key: 'paybackMaxMonths', label: 'Payback, at most', unit: 'months' },
  { key: 'monthlyChurnMaxPercent', label: 'Monthly churn, at most', unit: 'percent' },
  { key: 'nrrMinPercent', label: 'Net revenue retention, at least', unit: 'percent' },
  { key: 'creditRevenuePerPracticeDollars', label: 'Credit revenue per practice a month', unit: 'money' },
  { key: 'salesLedLeadToDemoPercent', label: 'Sales-led lead → demo', unit: 'percent' },
  { key: 'salesLedMinPractitioners', label: 'Sales-led: practitioners from', unit: 'count', hint: 'Practices this size get a sales call.' },
];

function TargetsList({ t }: { t: ScorecardTargets }) {
  return (
    <dl className="sc-targets">
      {targetFields.map((f) => (
        <div key={f.key}>
          <dt>{f.label}</dt>
          <dd>{formatKpi(f.unit, t[f.key] as number)}</dd>
        </div>
      ))}
    </dl>
  );
}

function TargetsForm({
  targets,
  onCancel,
  onSaved,
}: {
  targets: ScorecardTargets;
  onCancel: () => void;
  onSaved: (t: ScorecardTargets) => void;
}) {
  const [values, setValues] = useState<Record<string, string>>(() =>
    Object.fromEntries(targetFields.map((f) => [f.key, String(targets[f.key] ?? '')])),
  );
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  async function submit(e: FormEvent) {
    e.preventDefault();
    const body: TargetsRequest = {};
    for (const f of targetFields) {
      const n = Number(values[f.key]);
      if (values[f.key].trim() === '' || !Number.isFinite(n) || n < 0) {
        setError(`Enter a number of 0 or more for “${f.label}”.`);
        return;
      }
      body[f.key] = n;
    }
    setBusy(true);
    setError(null);
    try {
      onSaved(await saveScorecardTargets(body));
    } catch (err) {
      setError(errorMessage(err));
    } finally {
      setBusy(false);
    }
  }

  return (
    <form className="grid-form" onSubmit={submit}>
      {targetFields.map((f) => (
        <div className="field" key={f.key}>
          <label htmlFor={`sct-${f.key}`}>
            {f.label}
            {f.unit === 'money' ? ' ($)' : f.unit === 'percent' ? ' (%)' : f.unit === 'months' ? ' (months)' : ''}
          </label>
          <input
            id={`sct-${f.key}`}
            type="number"
            min={0}
            step="any"
            inputMode="decimal"
            value={values[f.key]}
            onChange={(e) => setValues({ ...values, [f.key]: e.target.value })}
          />
          {f.hint && <span className="muted small">{f.hint}</span>}
        </div>
      ))}
      <ErrorText error={error} />
      <div className="row">
        <button type="submit" className="primary" disabled={busy}>
          {busy ? 'Saving…' : 'Save targets'}
        </button>
        <button type="button" className="secondary" onClick={onCancel} disabled={busy}>
          Cancel
        </button>
      </div>
    </form>
  );
}

// ---------- Roadmap and go/no-go checks ----------

export function RoadmapTab({ manage }: { manage: boolean }) {
  const { data, error, reload } = useLoad(getScorecard, []);
  const [note, setNote] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const [adding, setAdding] = useState(false);
  if (error && !data) return <ErrorText error={error} />;
  if (!data) return <Skeleton rows={6} variant="table" label="Loading the roadmap…" />;
  const empty = data.roadmap.length === 0 && data.gates.length === 0;

  async function seed() {
    setBusy(true);
    try {
      const r = await seedRoadmap();
      setNote(`Added ${r.items} roadmap items and ${r.gates} go/no-go checks from the strategy.`);
      reload();
    } catch (e) {
      setNote(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  const phases = [...new Set(data.roadmap.map((r) => r.phase))].sort((a, b) => a - b);
  return (
    <div className="sc">
      <HoldBanner hold={data.hold} />
      {note && (
        <p className="notice" role="status">
          {note}
        </p>
      )}
      {empty ? (
        <EmptyState
          icon="chart"
          title="No roadmap yet"
          text="Start from the strategy’s 90-day plan and phase checks. You can change, add or remove items afterwards."
          action={
            manage && (
              <button type="button" className="primary" onClick={seed} disabled={busy}>
                {busy ? 'Adding…' : 'Add the strategy’s roadmap and checks'}
              </button>
            )
          }
        />
      ) : (
        <>
          <section className="card" aria-labelledby="sc-gates">
            <h3 id="sc-gates">Go/no-go checks</h3>
            <p className="muted small">
              Each check decides whether the next phase gets its budget. If a check is missed, the strategy says hold spend at
              its current level and fix that stage first.
            </p>
            {data.gates.length === 0 ? (
              <p className="muted">No checks.</p>
            ) : (
              <table className="responsive">
                <thead>
                  <tr>
                    <th scope="col">Check</th>
                    <th scope="col">Needs</th>
                    <th scope="col">Now</th>
                    <th scope="col">Check date</th>
                    <th scope="col">Status</th>
                    {manage && <th scope="col">Decision</th>}
                  </tr>
                </thead>
                <tbody>
                  {data.gates.map((g) => (
                    <GateRow key={g.id} g={g} manage={manage} onDone={reload} />
                  ))}
                </tbody>
              </table>
            )}
          </section>

          <section className="card" aria-labelledby="sc-roadmap">
            <div className="sc-head">
              <h3 id="sc-roadmap">Roadmap</h3>
              {manage && !adding && (
                <button type="button" className="secondary" onClick={() => setAdding(true)}>
                  Add an item
                </button>
              )}
            </div>
            {adding && (
              <RoadmapForm
                onCancel={() => setAdding(false)}
                onSave={async (body) => {
                  await addRoadmapItem(body);
                  setAdding(false);
                  reload();
                }}
              />
            )}
            {phases.map((phase) => {
              const items = data.roadmap.filter((r) => r.phase === phase);
              const done = items.filter((r) => r.status === 'done').length;
              return (
                <div key={phase} className="sc-phase">
                  <h4>
                    {items[0].phaseLabel}{' '}
                    <span className="muted small">
                      {done} of {items.length} done
                    </span>
                  </h4>
                  <ul className="sc-items">
                    {items.map((r) => (
                      <RoadmapRow key={r.id} r={r} manage={manage} onDone={reload} />
                    ))}
                  </ul>
                </div>
              );
            })}
          </section>
        </>
      )}
    </div>
  );
}

function GateRow({ g, manage, onDone }: { g: ScorecardGate; manage: boolean; onDone: () => void }) {
  const s = gateStatusInfo[g.status];
  const [error, setError] = useState<string | null>(null);
  const [noteText, setNoteText] = useState('');
  const [deciding, setDeciding] = useState<'go' | 'hold' | null>(null);

  async function save(body: Parameters<typeof updateGate>[1]) {
    setError(null);
    try {
      await updateGate(g.id, body);
      setDeciding(null);
      setNoteText('');
      onDone();
    } catch (e) {
      setError(errorMessage(e));
    }
  }

  return (
    <tr>
      <th scope="row" data-label="Check">
        {g.name}
        <span className="muted small sc-block">Opens {g.opensPhaseLabel}</span>
      </th>
      <td data-label="Needs">
        {g.kpiLabel}: {g.direction === 'down' ? 'at most' : 'at least'} {formatKpi(g.unit, g.threshold)}
      </td>
      <td data-label="Now">{formatKpi(g.unit, g.actual)}</td>
      <td data-label="Check date">{formatIsoDay(g.checkDate)}</td>
      <td data-label="Status">
        <span className={`badge ${s.tone}`}>{s.label}</span>
        {g.decision && (
          <span className="muted small sc-block">
            {g.decidedBy} on {formatDate(g.decidedUtc)}
            {g.decisionNote && `: ${g.decisionNote}`}
          </span>
        )}
      </td>
      {manage && (
        <td data-label="Decision">
          {deciding ? (
            <form
              className="sc-decide"
              onSubmit={(e) => {
                e.preventDefault();
                void save({ decision: deciding, note: noteText.trim() || undefined });
              }}
            >
              <label className="visually-hidden" htmlFor={`gate-note-${g.id}`}>
                Why
              </label>
              <input
                id={`gate-note-${g.id}`}
                placeholder="Why (optional)"
                value={noteText}
                maxLength={500}
                onChange={(e) => setNoteText(e.target.value)}
              />
              <button type="submit" className={deciding === 'go' ? 'primary' : 'danger'}>
                {deciding === 'go' ? 'Record go' : 'Record hold'}
              </button>
              <button type="button" className="secondary" onClick={() => setDeciding(null)}>
                Cancel
              </button>
            </form>
          ) : g.decision ? (
            <button type="button" className="secondary" onClick={() => void save({ clearDecision: true })}>
              Clear decision
            </button>
          ) : (
            <span className="row">
              <button type="button" className="secondary" onClick={() => setDeciding('go')}>
                Go
              </button>
              <button type="button" className="secondary" onClick={() => setDeciding('hold')}>
                Hold
              </button>
            </span>
          )}
          <ErrorText error={error} />
        </td>
      )}
    </tr>
  );
}

function RoadmapRow({ r, manage, onDone }: { r: RoadmapItem; manage: boolean; onDone: () => void }) {
  const [editing, setEditing] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const s = roadmapStatusInfo[r.status];

  async function setStatus(status: RoadmapStatus) {
    setError(null);
    try {
      await updateRoadmapItem(r.id, { status });
      onDone();
    } catch (e) {
      setError(errorMessage(e));
    }
  }

  if (editing)
    return (
      <li>
        <RoadmapForm
          item={r}
          onCancel={() => setEditing(false)}
          onSave={async (body) => {
            await updateRoadmapItem(r.id, body);
            setEditing(false);
            onDone();
          }}
        />
      </li>
    );
  return (
    <li className={`sc-item ${r.overdue ? 'overdue' : ''}`}>
      <div className="sc-item-main">
        <strong className={r.status === 'done' ? 'sc-done' : undefined}>{r.title}</strong>
        <span className="muted small">
          {r.owner ? `${r.owner} · ` : ''}
          {r.dueDate ? `Due ${formatIsoDay(r.dueDate)}` : 'No due date'}
          {r.overdue && <span className="badge bad sc-gap">Overdue</span>}
        </span>
        {r.note && <span className="small">{r.note}</span>}
      </div>
      <div className="sc-item-actions">
        {manage ? (
          <>
            <label className="visually-hidden" htmlFor={`rm-status-${r.id}`}>
              Status of {r.title}
            </label>
            <select id={`rm-status-${r.id}`} value={r.status} onChange={(e) => void setStatus(e.target.value as RoadmapStatus)}>
              {(Object.keys(roadmapStatusInfo) as RoadmapStatus[]).map((k) => (
                <option key={k} value={k}>
                  {roadmapStatusInfo[k].label}
                </option>
              ))}
            </select>
            <button type="button" className="secondary" aria-label={`Edit ${r.title}`} onClick={() => setEditing(true)}>
              Edit
            </button>
            <ConfirmButton
              label="Remove"
              question="Remove this item?"
              confirmLabel="Remove"
              tone="bad"
              onConfirm={async () => {
                try {
                  await deleteRoadmapItem(r.id);
                  onDone();
                } catch (e) {
                  setError(errorMessage(e));
                }
              }}
            />
          </>
        ) : (
          <span className={`badge ${s.tone}`}>{s.label}</span>
        )}
      </div>
      <ErrorText error={error} />
    </li>
  );
}

function RoadmapForm({
  item,
  onCancel,
  onSave,
}: {
  item?: RoadmapItem;
  onCancel: () => void;
  onSave: (body: Parameters<typeof addRoadmapItem>[0]) => Promise<void>;
}) {
  const [phase, setPhase] = useState(String(item?.phase ?? 1));
  const [title, setTitle] = useState(item?.title ?? '');
  const [owner, setOwner] = useState(item?.owner ?? '');
  const [due, setDue] = useState(item?.dueDate?.slice(0, 10) ?? '');
  const [noteText, setNoteText] = useState(item?.note ?? '');
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const id = item?.id ?? 'new';

  async function submit(e: FormEvent) {
    e.preventDefault();
    if (!title.trim()) {
      setError('Enter what needs doing.');
      return;
    }
    setBusy(true);
    setError(null);
    try {
      await onSave({ phase: Number(phase), title: title.trim(), owner: owner.trim(), dueDate: due || null, note: noteText.trim() });
    } catch (err) {
      setError(errorMessage(err));
      setBusy(false);
    }
  }

  return (
    <form className="grid-form sc-form" onSubmit={submit}>
      <div className="field">
        <label htmlFor={`rm-title-${id}`}>What needs doing</label>
        <input id={`rm-title-${id}`} value={title} maxLength={300} onChange={(e) => setTitle(e.target.value)} />
      </div>
      <div className="field">
        <label htmlFor={`rm-phase-${id}`}>Phase</label>
        <select id={`rm-phase-${id}`} value={phase} onChange={(e) => setPhase(e.target.value)}>
          <option value="1">1. Foundations (Jan–Mar 2027)</option>
          <option value="2">2. EOFY switch push (Apr–Jun 2027)</option>
          <option value="3">3. Claim everything (Jul–Sep 2027)</option>
          <option value="4">4. Evenings back (Oct–Dec 2027)</option>
        </select>
      </div>
      <div className="field">
        <label htmlFor={`rm-owner-${id}`}>Owner</label>
        <input id={`rm-owner-${id}`} value={owner} maxLength={100} onChange={(e) => setOwner(e.target.value)} />
      </div>
      <div className="field">
        <label htmlFor={`rm-due-${id}`}>Due</label>
        <input id={`rm-due-${id}`} type="date" value={due} onChange={(e) => setDue(e.target.value)} />
      </div>
      <div className="field">
        <label htmlFor={`rm-note-${id}`}>Note</label>
        <input id={`rm-note-${id}`} value={noteText} maxLength={1000} onChange={(e) => setNoteText(e.target.value)} />
      </div>
      <ErrorText error={error} />
      <div className="row">
        <button type="submit" className="primary" disabled={busy}>
          {busy ? 'Saving…' : item ? 'Save' : 'Add'}
        </button>
        <button type="button" className="secondary" onClick={onCancel} disabled={busy}>
          Cancel
        </button>
      </div>
    </form>
  );
}

// ---------- Costs and channel plan ----------

function thisMonth(): string {
  const d = new Date();
  return `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}`;
}

const monthFormat = new Intl.DateTimeFormat('en-AU', { month: 'short', year: 'numeric' });
const formatMonth = (m: string) => monthFormat.format(new Date(`${m}-01T00:00:00`));

export function CostsTab({ manage }: { manage: boolean }) {
  const costs = useLoad(() => getCosts(), []);
  const card = useLoad(getScorecard, []);
  const [editingPlan, setEditingPlan] = useState(false);
  const error = costs.error ?? card.error;
  if (error && (!costs.data || !card.data)) return <ErrorText error={error} />;
  if (!costs.data || !card.data) return <Skeleton rows={6} variant="table" label="Loading costs…" />;
  const ledger = costs.data;
  const totalAll = ledger.months.reduce((s, m) => s + m.total, 0);

  return (
    <div className="sc">
      <section className="card" aria-labelledby="sc-mix">
        <div className="sc-head">
          <div>
            <h3 id="sc-mix">Channel plan against spend</h3>
            <p className="muted small">
              Planned share of the marketing budget against what was spent over {card.data.window.toLowerCase()} (ad spend
              plus the cost ledger).
              {!card.data.channelPlanSaved && ' The plan is the strategy’s starting mix.'}
            </p>
          </div>
          {manage && !editingPlan && (
            <button type="button" className="secondary" onClick={() => setEditingPlan(true)}>
              Change the plan
            </button>
          )}
        </div>
        {editingPlan ? (
          <ChannelPlanForm
            channels={card.data.channels}
            onCancel={() => setEditingPlan(false)}
            onSaved={() => {
              setEditingPlan(false);
              card.reload();
            }}
          />
        ) : (
          <ChannelTable channels={card.data.channels} />
        )}
      </section>

      <section className="card" aria-labelledby="sc-ledger">
        <h3 id="sc-ledger">Marketing cost ledger</h3>
        <p className="muted small">
          Costs that aren’t imported ad spend: agency fees, tools, events, content, sponsorships, and ad spend on platforms we
          don’t import. They count towards CAC; agency and unimported ad costs also count towards cost per trial.
        </p>
        <table className="responsive sc-months">
          <thead>
            <tr>
              <th scope="col">Month</th>
              <th scope="col">Imported ad spend</th>
              <th scope="col">Ledger</th>
              <th scope="col">Total</th>
            </tr>
          </thead>
          <tbody>
            {ledger.months.map((m) => (
              <tr key={m.month}>
                <th scope="row" data-label="Month">
                  {formatMonth(m.month)}
                </th>
                <td data-label="Imported ad spend">{formatKpi('money', m.ads)}</td>
                <td data-label="Ledger">{formatKpi('money', m.ledger)}</td>
                <td data-label="Total">
                  <strong>{formatKpi('money', m.total)}</strong>
                </td>
              </tr>
            ))}
          </tbody>
          <tfoot>
            <tr>
              <th scope="row">All months</th>
              <td />
              <td />
              <td>
                <strong>{formatKpi('money', totalAll)}</strong>
              </td>
            </tr>
          </tfoot>
        </table>

        {manage && <CostForm ledger={ledger} onAdded={() => { costs.reload(); card.reload(); }} />}

        {ledger.items.length === 0 ? (
          <p className="muted">No costs entered for these months.</p>
        ) : (
          <table className="responsive">
            <thead>
              <tr>
                <th scope="col">Month</th>
                <th scope="col">Channel</th>
                <th scope="col">Kind</th>
                <th scope="col">Amount</th>
                <th scope="col">Note</th>
                {manage && <th scope="col"><span className="visually-hidden">Actions</span></th>}
              </tr>
            </thead>
            <tbody>
              {ledger.items.map((c) => (
                <tr key={c.id}>
                  <th scope="row" data-label="Month">
                    {formatMonth(c.month)}
                  </th>
                  <td data-label="Channel">{c.channelLabel}</td>
                  <td data-label="Kind">{c.kindLabel}</td>
                  <td data-label="Amount">{formatKpi('money', c.amount)}</td>
                  <td data-label="Note">
                    {c.note ?? '—'}
                    <span className="muted small sc-block">
                      {c.createdBy}, {formatDate(c.createdUtc)}
                    </span>
                  </td>
                  {manage && (
                    <td data-label="Actions">
                      <ConfirmButton
                        label="Remove"
                        question="Remove this cost?"
                        confirmLabel="Remove"
                        tone="bad"
                        onConfirm={async () => {
                          await deleteCost(c.id).catch(() => undefined);
                          costs.reload();
                          card.reload();
                        }}
                      />
                    </td>
                  )}
                </tr>
              ))}
            </tbody>
          </table>
        )}
      </section>
    </div>
  );
}

function ChannelTable({ channels }: { channels: ScorecardChannel[] }) {
  if (channels.length === 0) return <p className="muted">No channels in the plan.</p>;
  return (
    <table className="responsive">
      <thead>
        <tr>
          <th scope="col">Channel</th>
          <th scope="col">Planned share</th>
          <th scope="col">Spend share</th>
          <th scope="col">Spend</th>
          <th scope="col">Customers</th>
          <th scope="col">Cost per customer</th>
        </tr>
      </thead>
      <tbody>
        {channels.map((c) => {
          const drift = c.spendShare - c.plannedShare;
          return (
            <tr key={c.key}>
              <th scope="row" data-label="Channel">
                {c.label}
                {c.monthlyBudget != null && (
                  <span className="muted small sc-block">Budget {formatKpi('money', c.monthlyBudget)} a month</span>
                )}
              </th>
              <td data-label="Planned share">{formatKpi('percent', c.plannedShare)}</td>
              <td data-label="Spend share">
                {formatKpi('percent', c.spendShare)}
                {Math.abs(drift) >= 10 && (
                  <span className={`badge warn sc-gap`}>{drift > 0 ? 'Over plan' : 'Under plan'}</span>
                )}
              </td>
              <td data-label="Spend">{formatKpi('money', c.spend)}</td>
              <td data-label="Customers">{c.customers ?? '—'}</td>
              <td data-label="Cost per customer">
                {formatKpi('money', c.costPerCustomer)}
                {c.mapping && <span className="muted small sc-block">{c.mapping}</span>}
              </td>
            </tr>
          );
        })}
      </tbody>
    </table>
  );
}

function ChannelPlanForm({
  channels,
  onCancel,
  onSaved,
}: {
  channels: ScorecardChannel[];
  onCancel: () => void;
  onSaved: () => void;
}) {
  const [rows, setRows] = useState(() =>
    channels.map((c) => ({
      key: c.key as string | undefined,
      label: c.label,
      share: String(c.plannedShare),
      budget: c.monthlyBudget == null ? '' : String(c.monthlyBudget),
    })),
  );
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const total = rows.reduce((s, r) => s + (Number(r.share) || 0), 0);

  async function submit(e: FormEvent) {
    e.preventDefault();
    setBusy(true);
    setError(null);
    try {
      await saveChannelPlan(
        rows.map((r) => ({
          key: r.key,
          label: r.label.trim(),
          sharePercent: Number(r.share) || 0,
          monthlyBudgetDollars: r.budget.trim() === '' ? null : Number(r.budget),
        })),
      );
      onSaved();
    } catch (err) {
      setError(errorMessage(err));
      setBusy(false);
    }
  }

  const set = (i: number, patch: Partial<(typeof rows)[number]>) =>
    setRows(rows.map((r, j) => (i === j ? { ...r, ...patch } : r)));

  return (
    <form onSubmit={submit}>
      <table className="responsive sc-plan">
        <thead>
          <tr>
            <th scope="col">Channel</th>
            <th scope="col">Share (%)</th>
            <th scope="col">Monthly budget ($, optional)</th>
            <th scope="col">
              <span className="visually-hidden">Remove</span>
            </th>
          </tr>
        </thead>
        <tbody>
          {rows.map((r, i) => (
            <tr key={i}>
              <td data-label="Channel">
                <input aria-label="Channel name" value={r.label} maxLength={100} onChange={(e) => set(i, { label: e.target.value })} />
              </td>
              <td data-label="Share (%)">
                <input
                  aria-label={`Share for ${r.label || 'this channel'}`}
                  type="number"
                  min={0}
                  max={100}
                  step="any"
                  value={r.share}
                  onChange={(e) => set(i, { share: e.target.value })}
                />
              </td>
              <td data-label="Monthly budget">
                <input
                  aria-label={`Monthly budget for ${r.label || 'this channel'}`}
                  type="number"
                  min={0}
                  step="any"
                  value={r.budget}
                  onChange={(e) => set(i, { budget: e.target.value })}
                />
              </td>
              <td data-label="Remove">
                <button type="button" className="secondary" onClick={() => setRows(rows.filter((_, j) => j !== i))}>
                  Remove
                </button>
              </td>
            </tr>
          ))}
        </tbody>
      </table>
      <p className={`small ${Math.abs(total - 100) > 0.5 ? 'sc-warn' : 'muted'}`} role="status">
        Shares add up to {oneDp.format(total)}%{Math.abs(total - 100) > 0.5 ? ' — they should add up to 100%.' : '.'}
      </p>
      <ErrorText error={error} />
      <div className="row">
        <button
          type="button"
          className="secondary"
          onClick={() => setRows([...rows, { key: undefined, label: '', share: '0', budget: '' }])}
        >
          Add a channel
        </button>
        <button type="submit" className="primary" disabled={busy}>
          {busy ? 'Saving…' : 'Save the plan'}
        </button>
        <button type="button" className="secondary" onClick={onCancel} disabled={busy}>
          Cancel
        </button>
      </div>
    </form>
  );
}

function CostForm({ ledger, onAdded }: { ledger: { kinds: { key: string; label: string }[]; channels: { key: string; label: string }[] }; onAdded: () => void }) {
  const [month, setMonth] = useState(thisMonth());
  const [channel, setChannel] = useState(ledger.channels[0]?.key ?? '');
  const [kind, setKind] = useState(ledger.kinds[0]?.key ?? '');
  const [amount, setAmount] = useState('');
  const [noteText, setNoteText] = useState('');
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  async function submit(e: FormEvent) {
    e.preventDefault();
    const n = Number(amount);
    if (!amount.trim() || !Number.isFinite(n) || n <= 0) {
      setError('Enter an amount above 0, in dollars excluding GST.');
      return;
    }
    setBusy(true);
    setError(null);
    try {
      await addCost({ month, channel, kind, amount: n, note: noteText.trim() || undefined });
      setAmount('');
      setNoteText('');
      onAdded();
    } catch (err) {
      setError(errorMessage(err));
    } finally {
      setBusy(false);
    }
  }

  return (
    <form className="grid-form sc-form" onSubmit={submit} aria-label="Add a cost">
      <div className="field">
        <label htmlFor="cost-month">Month</label>
        <input id="cost-month" type="month" value={month} onChange={(e) => setMonth(e.target.value)} required />
      </div>
      <div className="field">
        <label htmlFor="cost-channel">Channel</label>
        <select id="cost-channel" value={channel} onChange={(e) => setChannel(e.target.value)}>
          {ledger.channels.map((c) => (
            <option key={c.key} value={c.key}>
              {c.label}
            </option>
          ))}
        </select>
      </div>
      <div className="field">
        <label htmlFor="cost-kind">Kind</label>
        <select id="cost-kind" value={kind} onChange={(e) => setKind(e.target.value)}>
          {ledger.kinds.map((k) => (
            <option key={k.key} value={k.key}>
              {k.label}
            </option>
          ))}
        </select>
      </div>
      <div className="field">
        <label htmlFor="cost-amount">Amount ($, ex GST)</label>
        <input id="cost-amount" type="number" min={0} step="any" inputMode="decimal" value={amount} onChange={(e) => setAmount(e.target.value)} />
      </div>
      <div className="field">
        <label htmlFor="cost-note">Note</label>
        <input id="cost-note" value={noteText} maxLength={500} onChange={(e) => setNoteText(e.target.value)} />
      </div>
      <ErrorText error={error} />
      <div className="row">
        <button type="submit" className="primary" disabled={busy}>
          {busy ? 'Adding…' : 'Add cost'}
        </button>
      </div>
    </form>
  );
}

export type { Scorecard };
