// Results & analytics → Growth target: 100 paying customers by 31 Dec 2027 (editable), what the funnel needs each
// month, actuals against it, the path at today's pace and pace alerts. Required numbers are labelled as estimates.
import { useMemo, useState, type FormEvent } from 'react';
import { errorMessage } from '../api';
import {
  getGrowthTarget,
  saveGrowthTarget,
  type GrowthMonth,
  type GrowthNeed,
  type GrowthRate,
  type GrowthTarget,
  type GrowthTargetRequest,
} from './marketingApi';
import { ErrorText, Icon, Skeleton, useLoad } from './marketingShared';
import './marketingTarget.css';

const statusInfo: Record<GrowthTarget['status'], { label: string; tone: string }> = {
  'on-track': { label: 'On track', tone: 'ok' },
  behind: { label: 'Behind pace', tone: 'bad' },
  reached: { label: 'Target reached', tone: 'ok' },
  passed: { label: 'Target date passed', tone: 'warn' },
};

const sourceInfo: Record<GrowthRate['source'], { label: string; tone: string }> = {
  edited: { label: 'Set here', tone: 'info' },
  observed: { label: 'From your data', tone: 'ok' },
  estimate: { label: 'Estimate', tone: 'warn' },
};

const stages: { key: keyof GrowthNeed; actual: keyof GrowthMonth; label: string; hint: string }[] = [
  { key: 'leads', actual: 'leads', label: 'Leads', hint: 'New leads added' },
  { key: 'mqls', actual: 'mqls', label: 'Marketing-qualified', hint: 'Reached the MQL score' },
  { key: 'demos', actual: 'demos', label: 'Demos', hint: 'Status changed to Demo booked' },
  { key: 'trials', actual: 'trials', label: 'Trials', hint: 'Trials started in Billing' },
  { key: 'customers', actual: 'newCustomers', label: 'New customers', hint: 'Trials that became paying' },
];

const whole = (n: number) => Math.ceil(n - 1e-9).toLocaleString('en-AU');
const one = (n: number) => n.toLocaleString('en-AU', { maximumFractionDigits: 1 });
const formatDate = (iso: string) =>
  new Date(`${iso}T00:00:00`).toLocaleDateString('en-AU', { day: 'numeric', month: 'short', year: 'numeric' });

export function TargetTab({ manage }: { manage: boolean }) {
  const { data, setData, error } = useLoad(getGrowthTarget, []);
  const [editing, setEditing] = useState(false);
  if (error) return <ErrorText error={error} />;
  if (!data) return <Skeleton rows={6} variant="cards" label="Loading the growth target…" />;
  const status = statusInfo[data.status];
  const current = data.months[data.months.length - 1];
  const progress = Math.min(100, (data.activeCustomers / Math.max(1, data.targetCustomers)) * 100);

  return (
    <div className="gt">
      <section className="card gt-hero" aria-labelledby="gt-title">
        <div className="gt-hero-main">
          <h2 id="gt-title">
            {data.targetCustomers.toLocaleString('en-AU')} paying customers by {formatDate(data.targetDate)}
          </h2>
          <p className="gt-big">
            <strong>{data.activeCustomers.toLocaleString('en-AU')}</strong>
            <span className="muted"> today</span>
            <span className={`badge ${status.tone}`}>{status.label}</span>
          </p>
          <div
            className="gt-progress"
            role="progressbar"
            aria-valuemin={0}
            aria-valuemax={data.targetCustomers}
            aria-valuenow={data.activeCustomers}
            aria-label="Customers against the target"
          >
            <span style={{ width: `${progress}%` }} />
          </div>
          <p className="muted small">
            {data.monthsLeft > 0
              ? `${data.monthsLeft} month${data.monthsLeft === 1 ? '' : 's'} left, counting this one.`
              : 'The target date has passed.'}{' '}
            {!data.saved && 'This is the starting target; change it under Plan.'}
          </p>
        </div>
        <dl className="gt-facts">
          <div>
            <dt>New customers needed a month</dt>
            <dd>{one(data.perMonth.customers)}</dd>
          </div>
          <div>
            <dt>At today’s pace</dt>
            <dd>
              {one(data.newCustomersPerMonthAtPace)}
              <span className="muted small"> from {one(data.newTrialsPerMonthAtPace)} trials a month</span>
            </dd>
          </div>
          <div>
            <dt>By the target date at this pace</dt>
            <dd>{whole(Math.floor(data.projectedAtTargetDate))} customers</dd>
          </div>
          <div>
            <dt>Target reached at this pace</dt>
            <dd>{data.forecastMonth ?? 'Not within 10 years'}</dd>
          </div>
        </dl>
      </section>

      {data.alerts.length > 0 && (
        <ul className="gt-alerts" aria-label="Pace alerts">
          {data.alerts.map((a, i) => (
            <li key={i} className={a.level}>
              <Icon name="alert" size={16} />
              <span>{a.message}</span>
            </li>
          ))}
        </ul>
      )}

      <section className="card" aria-labelledby="gt-funnel">
        <div className="gt-head">
          <div>
            <h3 id="gt-funnel">This month against what’s needed</h3>
            <p className="muted small">
              Needed figures are estimates from the plan’s rates. Bars show {current.label} so far.
            </p>
          </div>
        </div>
        <ol className="gt-funnel">
          {stages.map((s, i) => {
            const need = data.perMonth[s.key];
            const actual = current[s.actual] as number;
            const pct = need > 0 ? Math.min(100, (actual / need) * 100) : 100;
            return (
              <li key={s.key}>
                <span className="gt-step">{i + 1}</span>
                <span className="gt-stage">
                  <strong>{s.label}</strong>
                  <span className="muted small">{s.hint}</span>
                </span>
                <span className="gt-meter" aria-hidden="true">
                  <span style={{ width: `${pct}%` }} />
                </span>
                <span className="gt-count">
                  <strong>{actual.toLocaleString('en-AU')}</strong>
                  <span className="muted"> of ~{whole(need)}</span>
                </span>
              </li>
            );
          })}
        </ol>
      </section>

      {data.projection.length > 1 && <PathChart data={data} />}

      <section className="card" aria-labelledby="gt-months">
        <h3 id="gt-months">Month by month</h3>
        <div className="gt-table">
          <table>
            <thead>
              <tr>
                <th scope="col">Month</th>
                <th scope="col">Leads</th>
                <th scope="col">MQLs</th>
                <th scope="col">Demos</th>
                <th scope="col">Trials</th>
                <th scope="col">New customers</th>
                <th scope="col">Cancelled</th>
                <th scope="col">Active at month end</th>
              </tr>
            </thead>
            <tbody>
              {data.months.map((m) => (
                <tr key={m.month} className={m.partial ? 'gt-now' : undefined}>
                  <th scope="row">
                    {m.label}
                    {m.partial && <span className="muted small"> so far</span>}
                  </th>
                  <td>{m.leads}</td>
                  <td>{m.mqls}</td>
                  <td>{m.demos}</td>
                  <td>{m.trials}</td>
                  <td>{m.newCustomers}</td>
                  <td>{m.cancelled}</td>
                  <td>{m.activeAtEnd}</td>
                </tr>
              ))}
            </tbody>
            <tfoot>
              <tr>
                <th scope="row">Needed a month</th>
                <td>~{whole(data.perMonth.leads)}</td>
                <td>~{whole(data.perMonth.mqls)}</td>
                <td>~{whole(data.perMonth.demos)}</td>
                <td>~{whole(data.perMonth.trials)}</td>
                <td>~{one(data.perMonth.customers)}</td>
                <td colSpan={2} className="muted small">
                  Estimates
                </td>
              </tr>
            </tfoot>
          </table>
        </div>
      </section>

      <section className="card" aria-labelledby="gt-plan">
        <div className="gt-head">
          <div>
            <h3 id="gt-plan">Plan</h3>
            <p className="muted small">
              The target and the conversion rates it’s worked out from.
              {data.updatedBy && data.updatedUtc && ` Last changed by ${data.updatedBy}.`}
            </p>
          </div>
          {manage && !editing && (
            <button type="button" className="secondary" onClick={() => setEditing(true)}>
              <Icon name="edit" size={14} /> Change the plan
            </button>
          )}
        </div>
        {editing ? (
          <PlanForm
            data={data}
            onCancel={() => setEditing(false)}
            onSaved={(d) => {
              setData(d);
              setEditing(false);
            }}
          />
        ) : (
          <ul className="gt-rates">
            {data.rates.map((r) => (
              <li key={r.key}>
                <span>
                  {r.label}
                  <span className="muted small gt-rate-note">{r.note}</span>
                </span>
                <span className="gt-rate-value">
                  <strong>{one(r.percent)}%</strong>
                  <span className={`badge ${sourceInfo[r.source].tone}`}>{sourceInfo[r.source].label}</span>
                </span>
              </li>
            ))}
          </ul>
        )}
      </section>

      <ul className="muted small gt-notes">
        {data.notes.map((n) => (
          <li key={n}>{n}</li>
        ))}
      </ul>
    </div>
  );
}

function PlanForm({
  data,
  onCancel,
  onSaved,
}: {
  data: GrowthTarget;
  onCancel: () => void;
  onSaved: (d: GrowthTarget) => void;
}) {
  const [customers, setCustomers] = useState(String(data.targetCustomers));
  const [date, setDate] = useState(data.targetDate);
  // Empty = use the data (or the estimate).
  const [rates, setRates] = useState<Record<string, string>>(() =>
    Object.fromEntries(data.rates.map((r) => [r.key, r.source === 'edited' ? String(r.percent) : ''])),
  );
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  async function submit(e: FormEvent) {
    e.preventDefault();
    setBusy(true);
    setError(null);
    try {
      const body: GrowthTargetRequest = { targetCustomers: Number(customers), targetDate: date };
      for (const r of data.rates) body[r.key] = rates[r.key].trim() === '' ? null : Number(rates[r.key]);
      onSaved(await saveGrowthTarget(body));
    } catch (err) {
      setError(errorMessage(err));
    } finally {
      setBusy(false);
    }
  }

  return (
    <form className="gt-form" onSubmit={submit}>
      <div className="gt-form-grid">
        <div className="field">
          <label htmlFor="gt-customers">Paying customers</label>
          <input
            id="gt-customers"
            type="number"
            min={1}
            required
            value={customers}
            onChange={(e) => setCustomers(e.target.value)}
          />
        </div>
        <div className="field">
          <label htmlFor="gt-date">By</label>
          <input id="gt-date" type="date" required value={date} onChange={(e) => setDate(e.target.value)} />
        </div>
        {data.rates.map((r) => (
          <div className="field" key={r.key}>
            <label htmlFor={`gt-${r.key}`}>{r.label}</label>
            <input
              id={`gt-${r.key}`}
              type="number"
              step="0.1"
              min={r.key === 'monthlyChurnPercent' ? 0 : 0.1}
              max={100}
              value={rates[r.key]}
              placeholder={`${one(r.source === 'edited' ? (r.observed ?? r.percent) : r.percent)} (${r.source === 'observed' ? 'from your data' : r.source === 'estimate' ? 'estimate' : 'from your data'})`}
              aria-describedby={`gt-${r.key}-help`}
              onChange={(e) => setRates({ ...rates, [r.key]: e.target.value })}
            />
            <span id={`gt-${r.key}-help`} className="muted small">
              {r.observed !== null
                ? `Your data: ${one(r.observed)}%${r.sample ? ` from ${r.sample}` : ''}.`
                : r.sample !== null
                  ? `Not enough data yet (${r.sample}; needs 10).`
                  : r.note}{' '}
              Leave empty to use the data.
            </span>
          </div>
        ))}
      </div>
      <ErrorText error={error} />
      <div className="gt-form-actions">
        <button type="submit" className="primary" disabled={busy}>
          {busy ? 'Saving…' : 'Save plan'}
        </button>
        <button type="button" className="secondary" disabled={busy} onClick={onCancel}>
          Cancel
        </button>
      </div>
    </form>
  );
}

// ---------- Chart: the path needed against the path at today's pace ----------

const W = 1000;
const H = 300;
const PAD = { top: 16, right: 110, bottom: 28, left: 40 };

function PathChart({ data }: { data: GrowthTarget }) {
  const [hover, setHover] = useState<number | null>(null);
  const points = data.projection;
  const { x, y, ticks } = useMemo(() => {
    const max = Math.max(data.targetCustomers, ...points.map((p) => Math.max(p.required, p.atPace)));
    const top = Math.ceil((max * 1.05) / 10) * 10;
    const step = top <= 50 ? 10 : top <= 200 ? 25 : Math.ceil(top / 5 / 50) * 50;
    const ticks: number[] = [];
    for (let v = 0; v <= top; v += step) ticks.push(v);
    const span = Math.max(1, points.length - 1);
    return {
      x: (i: number) => PAD.left + (i / span) * (W - PAD.left - PAD.right),
      y: (v: number) => PAD.top + (1 - v / top) * (H - PAD.top - PAD.bottom),
      ticks,
    };
  }, [points, data.targetCustomers]);

  const line = (key: 'required' | 'atPace') =>
    points.map((p, i) => `${i === 0 ? 'M' : 'L'}${x(i).toFixed(1)},${y(p[key]).toFixed(1)}`).join(' ');
  const last = points.length - 1;
  const labelEvery = Math.max(1, Math.ceil(points.length / 7));
  const h = hover === null ? null : points[hover];

  function onMove(e: React.PointerEvent<SVGRectElement>) {
    const box = e.currentTarget.getBoundingClientRect();
    const rel = ((e.clientX - box.left) / box.width) * (W - PAD.left - PAD.right);
    const i = Math.round((rel / (W - PAD.left - PAD.right)) * last);
    setHover(Math.max(0, Math.min(last, i)));
  }

  // Keep end labels apart.
  let reqY = y(points[last].required);
  let paceY = y(points[last].atPace);
  if (Math.abs(reqY - paceY) < 16) {
    const mid = (reqY + paceY) / 2;
    [reqY, paceY] = reqY <= paceY ? [mid - 8, mid + 8] : [mid + 8, mid - 8];
  }

  return (
    <section className="card" aria-labelledby="gt-chart">
      <div className="gt-head">
        <div>
          <h3 id="gt-chart">Customers: the path needed and today’s pace</h3>
          <p className="muted small">Both start from today’s customers and lose the same churn each month.</p>
        </div>
        <ul className="gt-legend" aria-label="Legend">
          <li>
            <span className="gt-key needed" /> Needed
          </li>
          <li>
            <span className="gt-key pace" /> At today’s pace
          </li>
          <li>
            <span className="gt-key target" /> Target
          </li>
        </ul>
      </div>
      <div className="gt-chart">
        <svg
          viewBox={`0 0 ${W} ${H}`}
          role="img"
          aria-label="Customers needed each month against customers at today’s pace"
        >
          {ticks.map((t) => (
            <g key={t}>
              <line className="gt-grid" x1={PAD.left} x2={W - PAD.right} y1={y(t)} y2={y(t)} />
              <text className="gt-axis" x={PAD.left - 8} y={y(t)} dy="0.32em" textAnchor="end">
                {t}
              </text>
            </g>
          ))}
          {points.map(
            (p, i) =>
              (i % labelEvery === 0 || i === last) && (
                <text key={p.month} className="gt-axis" x={x(i)} y={H - 8} textAnchor="middle">
                  {p.label.replace(' 20', ' ’')}
                </text>
              ),
          )}
          <line
            className="gt-target"
            x1={PAD.left}
            x2={W - PAD.right}
            y1={y(data.targetCustomers)}
            y2={y(data.targetCustomers)}
          />
          <path className="gt-line needed" d={line('required')} />
          <path className="gt-line pace" d={line('atPace')} />
          <text className="gt-end" x={x(last) + 8} y={reqY} dy="0.32em">
            Needed {Math.round(points[last].required)}
          </text>
          <text className="gt-end" x={x(last) + 8} y={paceY} dy="0.32em">
            Pace {Math.floor(points[last].atPace)}
          </text>
          {h && hover !== null && (
            <g>
              <line className="gt-cross" x1={x(hover)} x2={x(hover)} y1={PAD.top} y2={H - PAD.bottom} />
              <circle className="gt-dot needed" cx={x(hover)} cy={y(h.required)} r={4.5} />
              <circle className="gt-dot pace" cx={x(hover)} cy={y(h.atPace)} r={4.5} />
            </g>
          )}
          <rect
            className="gt-hit"
            x={PAD.left}
            y={PAD.top}
            width={W - PAD.left - PAD.right}
            height={H - PAD.top - PAD.bottom}
            onPointerMove={onMove}
            onPointerLeave={() => setHover(null)}
          />
        </svg>
        {h && hover !== null && (
          <div
            className="gt-tip"
            role="status"
            style={{
              left: `${(x(hover) / W) * 100}%`,
              transform: hover > last / 2 ? 'translateX(calc(-100% - 12px))' : 'translateX(12px)',
            }}
          >
            <strong>End of {h.label}</strong>
            <span>
              <span className="gt-key needed" /> Needed {one(h.required)}
            </span>
            <span>
              <span className="gt-key pace" /> At pace {one(h.atPace)}
            </span>
          </div>
        )}
      </div>
    </section>
  );
}
