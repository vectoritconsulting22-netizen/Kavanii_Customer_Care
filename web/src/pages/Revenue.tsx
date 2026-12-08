import { useCallback, useEffect, useMemo, useState, type FormEvent, type ReactNode } from 'react';
import { P, can, errorMessage, formatDate, formatMoney, type Me } from '../api';
import {
  exportUrl,
  getRevenueAccounts,
  getRevenueSummary,
  runSnapshots,
  saveMargin,
  type Compare,
  type MonthFigures,
  type Movement,
  type PeriodMetrics,
  type RevenueAccounts,
  type RevenueSummary,
} from './revenueApi';
import { EmptyState, PageHeader, SearchBox, Skeleton, SkeletonRows, useInlineConfirm } from './coreUi';
import { MovementChart, Sparkline, lossMoney, monthLabel } from './revenueChart';
import './revenue.css';

// ---------- Period, tabs and what the tab remembers ----------

type Tab = 'overview' | 'movements' | 'cohorts' | 'settings';
type Preset = 'last12' | 'last6' | 'last3' | 'thisYear' | 'lastYear' | 'custom';

interface View {
  from: string;
  to: string;
  compare: Compare;
  tab: Tab;
  chart: 'chart' | 'table';
}

const viewKey = 'kbo.revenue.view';

function monthText(d: Date): string {
  return `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}`;
}

function presetRange(p: Exclude<Preset, 'custom'>): { from: string; to: string } {
  const now = new Date();
  const back = (n: number) => monthText(new Date(now.getFullYear(), now.getMonth() - n, 1));
  switch (p) {
    case 'last6':
      return { from: back(5), to: back(0) };
    case 'last3':
      return { from: back(2), to: back(0) };
    case 'thisYear':
      return { from: `${now.getFullYear()}-01`, to: back(0) };
    case 'lastYear':
      return { from: `${now.getFullYear() - 1}-01`, to: `${now.getFullYear() - 1}-12` };
    default:
      return { from: back(11), to: back(0) };
  }
}

const presetLabels: Record<Preset, string> = {
  last12: 'Last 12 months',
  last6: 'Last 6 months',
  last3: 'Last 3 months',
  thisYear: 'This year so far',
  lastYear: 'Last year',
  custom: 'Custom months',
};

function presetOf(from: string, to: string): Preset {
  for (const p of ['last12', 'last6', 'last3', 'thisYear', 'lastYear'] as const) {
    const r = presetRange(p);
    if (r.from === from && r.to === to) return p;
  }
  return 'custom';
}

function loadView(): View {
  const fallback: View = { ...presetRange('last12'), compare: 'previous', tab: 'overview', chart: 'chart' };
  try {
    const raw = sessionStorage.getItem(viewKey);
    if (!raw) return fallback;
    const v = JSON.parse(raw) as Partial<View>;
    return {
      from: typeof v.from === 'string' && /^\d{4}-\d{2}$/.test(v.from) ? v.from : fallback.from,
      to: typeof v.to === 'string' && /^\d{4}-\d{2}$/.test(v.to) ? v.to : fallback.to,
      compare: v.compare === 'year' || v.compare === 'none' ? v.compare : 'previous',
      tab: v.tab === 'movements' || v.tab === 'cohorts' || v.tab === 'settings' ? v.tab : 'overview',
      chart: v.chart === 'table' ? 'table' : 'chart',
    };
  } catch {
    return fallback;
  }
}

// ---------- Formatting ----------

type Kind = 'money' | 'pct' | 'count';

const fmt = (kind: Kind, v: number) => (kind === 'money' ? formatMoney(v) : kind === 'pct' ? `${v.toFixed(1)}%` : String(v));
const pct = (v: number | null) => (v === null ? '—' : `${v.toFixed(1)}%`);
const signedMoney = (cents: number) => (cents < 0 ? lossMoney(-cents) : formatMoney(cents));

const movementLabels: Record<Movement, string> = {
  all: 'All changes',
  new: 'New',
  expansion: 'Expansion',
  contraction: 'Contraction',
  churned: 'Churned',
  reactivation: 'Reactivation',
  paying: 'Paying at the end',
};

/** What the customer list in Movements shows: one kind of change, over the whole period or one month. */
interface Drill {
  movement: Movement;
  month: string | null;
}

// ---------- Page ----------

/** Revenue analytics (#/revenue): MRR movements, retention, LTV, trial cohorts, drill-down, exports and methods. */
export function RevenuePage({ me }: { me: Me }) {
  const [view, setView] = useState<View>(loadView);
  const { from, to, compare, tab } = view;
  const [data, setData] = useState<RevenueSummary | null>(null);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);
  const [drill, setDrill] = useState<Drill>({ movement: 'all', month: null });
  const canManage = can(me, P.forecastEdit);

  const update = useCallback((patch: Partial<View>) => {
    setView((old) => {
      const next = { ...old, ...patch };
      try {
        sessionStorage.setItem(viewKey, JSON.stringify(next));
      } catch {
        // Private windows can refuse storage; the page still works.
      }
      return next;
    });
  }, []);

  const load = useCallback(() => {
    setLoading(true);
    setError(null);
    getRevenueSummary(from, to, compare)
      .then(setData)
      .catch((e) => setError(errorMessage(e)))
      .finally(() => setLoading(false));
  }, [from, to, compare]);

  useEffect(load, [load]);
  useEffect(() => setDrill((d) => ({ ...d, month: null })), [from, to]);

  function openDrill(movement: Movement, month: string | null = null) {
    setDrill({ movement, month });
    update({ tab: 'movements' });
    document.getElementById('rv-tabs')?.scrollIntoView({ behavior: 'smooth', block: 'start' });
  }

  const tabs: { id: Tab; label: string }[] = [
    { id: 'overview', label: 'Overview' },
    { id: 'movements', label: 'Movements' },
    { id: 'cohorts', label: 'Cohorts' },
    { id: 'settings', label: canManage ? 'Settings' : 'Methods' },
  ];

  return (
    <div className="rv-page">
      <PageHeader
        title="Revenue analytics"
        sub="Monthly recurring revenue (before GST): where it came from, where it went, and how well we keep customers."
      />
      <ControlBar view={view} onChange={update} />
      {data && (
        <p className="rv-context">
          <span>
            Showing <strong>{monthLabel(data.from)}</strong> to <strong>{monthLabel(data.to)}</strong>
            {data.comparison && data.compareLabel && (
              <>
                {' '}
                compared with {data.compareLabel.toLowerCase()} ({monthLabel(data.comparison.from)} to{' '}
                {monthLabel(data.comparison.to)})
              </>
            )}
          </span>
          <span className="muted">Worked out {formatDate(data.lastComputedUtc)}</span>
          {loading && (
            <span className="rv-updating" role="status">
              Updating…
            </span>
          )}
        </p>
      )}
      {error && (
        <p className="error" role="alert">
          {error}
        </p>
      )}
      {!data && !error && (
        <>
          <div className="rv-stats">
            {Array.from({ length: 5 }, (_, i) => (
              <div key={i} className="card rv-stat">
                <Skeleton lines={2} label={i === 0 ? 'Working out revenue…' : ''} />
              </div>
            ))}
          </div>
          <div className="card">
            <Skeleton lines={6} label="" />
          </div>
        </>
      )}
      {data && (
        <>
          <div role="tablist" aria-label="Revenue analytics" className="rv-tabs" id="rv-tabs">
            {tabs.map((x) => (
              <button
                key={x.id}
                type="button"
                role="tab"
                id={`rv-tab-${x.id}`}
                aria-selected={tab === x.id}
                aria-controls="rv-panel"
                onClick={() => update({ tab: x.id })}
              >
                {x.label}
                {x.id === 'cohorts' && data.cohorts.length > 0 && <span className="rv-tab-count">{data.cohorts.length}</span>}
              </button>
            ))}
          </div>
          <div id="rv-panel" role="tabpanel" aria-labelledby={`rv-tab-${tab}`} className={loading ? 'rv-stale' : undefined}>
            {tab === 'overview' && (
              <Overview data={data} chart={view.chart} onChart={(chart) => update({ chart })} onDrill={openDrill} />
            )}
            {tab === 'movements' && <Movements data={data} drill={drill} onDrill={setDrill} />}
            {tab === 'cohorts' && <Cohorts data={data} />}
            {tab === 'settings' && (
              <>
                {canManage && <Manage data={data} onChanged={load} />}
                <Methods data={data} />
              </>
            )}
          </div>
        </>
      )}
    </div>
  );
}

// ---------- Control bar: period, compare, downloads ----------

function ControlBar({ view, onChange }: { view: View; onChange: (patch: Partial<View>) => void }) {
  const { from, to, compare } = view;
  const preset = presetOf(from, to);
  return (
    <div className="card rv-controls">
      <form className="rv-controls-fields" onSubmit={(e) => e.preventDefault()} aria-label="Period">
        <label className="rv-field">
          <span>Period</span>
          <select
            value={preset}
            onChange={(e) => {
              const p = e.target.value as Preset;
              if (p !== 'custom') onChange(presetRange(p));
            }}
          >
            {(Object.keys(presetLabels) as Preset[]).map((p) => (
              <option key={p} value={p} disabled={p === 'custom'}>
                {presetLabels[p]}
              </option>
            ))}
          </select>
        </label>
        <label className="rv-field rv-field-month">
          <span>From</span>
          <input type="month" value={from} max={to} onChange={(e) => e.target.value && onChange({ from: e.target.value })} />
        </label>
        <label className="rv-field rv-field-month">
          <span>To</span>
          <input type="month" value={to} min={from} onChange={(e) => e.target.value && onChange({ to: e.target.value })} />
        </label>
        <label className="rv-field">
          <span>Compare with</span>
          <select value={compare} onChange={(e) => onChange({ compare: e.target.value as Compare })}>
            <option value="previous">The months just before</option>
            <option value="year">The same months a year earlier</option>
            <option value="none">Nothing</option>
          </select>
        </label>
      </form>
      <div className="rv-downloads" role="group" aria-label="Download these numbers">
        <span className="rv-downloads-label">Download</span>
        <a className="rv-dl" href={exportUrl('csv', from, to, compare)} download>
          CSV
        </a>
        <a className="rv-dl" href={exportUrl('xlsx', from, to, compare)} download>
          Excel
        </a>
        <a className="rv-dl" href={exportUrl('report', from, to, compare)} target="_blank" rel="noreferrer">
          Printable report
        </a>
      </div>
    </div>
  );
}

// ---------- Overview ----------

function Stat({
  label,
  value,
  before,
  kind,
  upIsGood = true,
  spark,
  note,
  action,
}: {
  label: string;
  value: number | null;
  /** undefined: nothing to compare with. null: the comparison period had too little data. */
  before?: number | null;
  kind: Kind;
  upIsGood?: boolean;
  spark?: number[];
  note?: ReactNode;
  action?: ReactNode;
}) {
  let delta: ReactNode = null;
  if (before !== undefined) {
    if (value === null || before === null) {
      delta = <span className="rv-delta neutral">Before: {before === null ? 'not enough data' : fmt(kind, before)}</span>;
    } else {
      const diff = Math.round((value - before) * 100) / 100;
      if (diff === 0) {
        delta = <span className="rv-delta neutral">No change · before {fmt(kind, before)}</span>;
      } else {
        const up = diff > 0;
        const good = up === upIsGood;
        const size =
          kind === 'money'
            ? formatMoney(Math.abs(diff))
            : kind === 'pct'
              ? `${Math.abs(diff).toFixed(1)} pts`
              : String(Math.abs(diff));
        const rel = kind === 'money' && before > 0 ? ` (${up ? '+' : '-'}${((Math.abs(diff) / before) * 100).toFixed(0)}%)` : '';
        delta = (
          <span className={`rv-delta ${good ? 'good' : 'bad'}`}>
            <span aria-hidden="true">{up ? '▲' : '▼'}</span>
            <span className="visually-hidden">{up ? 'Up' : 'Down'}</span> {size}
            {rel}
            <span className="rv-delta-before"> · before {fmt(kind, before)}</span>
          </span>
        );
      }
    }
  }
  return (
    <div className="card rv-stat">
      <span className="rv-stat-label">{label}</span>
      {value === null ? (
        <span className="rv-stat-empty">Not enough data yet</span>
      ) : (
        <span className="rv-stat-row">
          <strong className="rv-stat-value">{fmt(kind, value)}</strong>
          {spark && <Sparkline values={spark} label={`${label}, month by month`} />}
        </span>
      )}
      {delta}
      {note && <span className="rv-stat-note">{note}</span>}
      {action}
    </div>
  );
}

function Overview({
  data,
  chart,
  onChart,
  onDrill,
}: {
  data: RevenueSummary;
  chart: 'chart' | 'table';
  onChart: (v: 'chart' | 'table') => void;
  onDrill: (m: Movement, month?: string | null) => void;
}) {
  const p = data.period;
  const c = data.comparison;
  const b = <T,>(pick: (x: PeriodMetrics) => T): T | undefined => (c ? pick(c) : undefined);
  const months = data.months;
  const mrrLine = months.map((m) => m.closingMrrCents);
  const customersLine = months.map((m) => m.customersEnd);
  const arpaLine = months.filter((m) => m.customersEnd > 0).map((m) => Math.round(m.closingMrrCents / m.customersEnd));

  return (
    <>
      <h2 className="visually-hidden">Key numbers</h2>
      <p className="rv-group-label">Size and growth</p>
      <div className="rv-stats">
        <Stat
          label="MRR at the end"
          value={p.closingMrrCents}
          before={b((x) => x.closingMrrCents)}
          kind="money"
          spark={mrrLine}
          action={
            <button type="button" className="rv-stat-link" onClick={() => onDrill('paying')}>
              See paying customers
            </button>
          }
        />
        <Stat label="ARR" value={p.arrCents} before={b((x) => x.arrCents)} kind="money" spark={mrrLine.map((v) => v * 12)} note="MRR at the end × 12" />
        <Stat label="MRR growth" value={p.mrrGrowthPercent} before={b((x) => x.mrrGrowthPercent)} kind="pct" note="Start of the period to the end" />
        <Stat
          label="Paying customers"
          value={p.customersEnd}
          before={b((x) => x.customersEnd)}
          kind="count"
          spark={customersLine}
          note={`${p.newCustomers} new · ${p.churnedCustomers} left · ${p.reactivatedCustomers} came back`}
        />
        <Stat label="ARPA" value={p.arpaCents} before={b((x) => x.arpaCents)} kind="money" spark={arpaLine} note="Average MRR per paying customer" />
      </div>
      <p className="rv-group-label">Keeping customers</p>
      <div className="rv-stats">
        <Stat label="Net revenue retention" value={p.nrrPercent} before={b((x) => x.nrrPercent)} kind="pct" note="Counts expansion" />
        <Stat label="Gross revenue retention" value={p.grrPercent} before={b((x) => x.grrPercent)} kind="pct" note="Losses only" />
        <Stat
          label="Customer churn (a month)"
          value={p.customerChurnPercent}
          before={b((x) => x.customerChurnPercent)}
          kind="pct"
          upIsGood={false}
        />
        <Stat
          label="Revenue churn (a month)"
          value={p.revenueChurnPercent}
          before={b((x) => x.revenueChurnPercent)}
          kind="pct"
          upIsGood={false}
        />
        <Stat
          label="Lifetime value"
          value={p.ltvCents}
          before={b((x) => x.ltvCents)}
          kind="money"
          note={`At ${p.grossMarginPercent}% gross margin`}
        />
      </div>

      <div className={`rv-overview-grid${chart === 'table' ? ' wide' : ''}`}>
        <section className="card rv-card" aria-labelledby="rv-chart-h">
          <div className="rv-card-head">
            <div>
              <h2 id="rv-chart-h" className="rv-h2">
                MRR gained and lost each month
              </h2>
              {chart === 'chart' && (
                <ul className="rv-legend" aria-label="Legend">
                  <li>
                    <span className="rv-swatch gain" aria-hidden="true" /> Gained (new, expansion, reactivation)
                  </li>
                  <li>
                    <span className="rv-swatch loss" aria-hidden="true" /> Lost (contraction, churn)
                  </li>
                </ul>
              )}
            </div>
            <div className="rv-seg" role="group" aria-label="Show as">
              <button type="button" aria-pressed={chart === 'chart'} onClick={() => onChart('chart')}>
                Chart
              </button>
              <button type="button" aria-pressed={chart === 'table'} onClick={() => onChart('table')}>
                Table
              </button>
            </div>
          </div>
          {chart === 'chart' ? (
            <MovementChart months={months} onPick={(m) => onDrill('all', m.month)} />
          ) : (
            <MonthTable months={months} onPick={(m) => onDrill('all', m.month)} />
          )}
        </section>
        <Bridge data={data} onDrill={onDrill} />
      </div>
    </>
  );
}

/** Start MRR, each movement, end MRR: the period's breakdown. Each movement opens its customers. */
function Bridge({ data, onDrill }: { data: RevenueSummary; onDrill: (m: Movement) => void }) {
  const p = data.period;
  const c = data.comparison;
  const rows: { movement: Movement; label: string; value: number; before?: number; sign: '+' | '-' }[] = [
    { movement: 'new', label: 'New', value: p.newMrrCents, before: c?.newMrrCents, sign: '+' },
    { movement: 'expansion', label: 'Expansion', value: p.expansionMrrCents, before: c?.expansionMrrCents, sign: '+' },
    { movement: 'reactivation', label: 'Reactivation', value: p.reactivationMrrCents, before: c?.reactivationMrrCents, sign: '+' },
    { movement: 'contraction', label: 'Contraction', value: p.contractionMrrCents, before: c?.contractionMrrCents, sign: '-' },
    { movement: 'churned', label: 'Churned', value: p.churnedMrrCents, before: c?.churnedMrrCents, sign: '-' },
  ];
  const show = (sign: '+' | '-', v: number) => (sign === '-' ? lossMoney(v) : formatMoney(v));
  return (
    <section className="card rv-card rv-bridge" aria-labelledby="rv-bridge-h">
      <h2 id="rv-bridge-h" className="rv-h2">
        Where MRR moved
      </h2>
      <div className="rv-bridge-row rv-bridge-headrow" aria-hidden="true">
        <span />
        <span className="rv-bridge-col">This period</span>
        {c && <span className="rv-bridge-col">Before</span>}
      </div>
      <ul>
        <li className="rv-bridge-row rv-bridge-total">
          <span>MRR at the start</span>
          <strong>{formatMoney(p.openingMrrCents)}</strong>
          {c && <span className="rv-bridge-before">{formatMoney(c.openingMrrCents)}</span>}
        </li>
        {rows.map((r) => (
          <li key={r.movement}>
            <button type="button" className="rv-bridge-row" onClick={() => onDrill(r.movement)}>
              <span className={`rv-bridge-name ${r.sign === '+' ? 'gain' : 'loss'}`}>
                <span className="rv-bridge-sign" aria-hidden="true">
                  {r.sign === '+' ? '+' : '−'}
                </span>
                {r.label}
                <span className="visually-hidden">: see the customers</span>
              </span>
              <strong>{show(r.sign, r.value)}</strong>
              {r.before !== undefined && <span className="rv-bridge-before">{show(r.sign, r.before)}</span>}
            </button>
          </li>
        ))}
        <li className="rv-bridge-row rv-bridge-total end">
          <span>MRR at the end</span>
          <strong>{formatMoney(p.closingMrrCents)}</strong>
          {c && <span className="rv-bridge-before">{formatMoney(c.closingMrrCents)}</span>}
        </li>
        <li className="rv-bridge-row rv-bridge-net">
          <span>Net new MRR</span>
          <strong>{signedMoney(p.netNewMrrCents)}</strong>
          {c && <span className="rv-bridge-before">{signedMoney(c.netNewMrrCents)}</span>}
        </li>
        <li className="rv-bridge-row rv-bridge-net">
          <span>Refunds and credit notes</span>
          <strong>{formatMoney(p.refundsCents)}</strong>
          {c && <span className="rv-bridge-before">{formatMoney(c.refundsCents)}</span>}
        </li>
      </ul>
      <p className="rv-quiet small">Choose a movement to see the customers behind it.</p>
    </section>
  );
}

function MonthTable({ months, onPick }: { months: MonthFigures[]; onPick: (m: MonthFigures) => void }) {
  return (
    <div className="rv-scroll">
      <table className="rv-table">
        <caption className="visually-hidden">MRR month by month</caption>
        <thead>
          <tr>
            <th scope="col">Month</th>
            <th scope="col">Start</th>
            <th scope="col">New</th>
            <th scope="col">Expansion</th>
            <th scope="col">Contraction</th>
            <th scope="col">Churned</th>
            <th scope="col">Reactivation</th>
            <th scope="col">Net</th>
            <th scope="col">End</th>
            <th scope="col">Customers</th>
            <th scope="col">Refunds</th>
          </tr>
        </thead>
        <tbody>
          {months.map((m) => (
            <tr key={m.month}>
              <th scope="row">
                <button type="button" className="rv-inline-link" onClick={() => onPick(m)} title={`See the customers for ${m.name}`}>
                  {m.name}
                </button>
                {m.provisional && <span className="rv-sub">so far</span>}
              </th>
              <td>{formatMoney(m.openingMrrCents)}</td>
              <td>{formatMoney(m.newMrrCents)}</td>
              <td>{formatMoney(m.expansionMrrCents)}</td>
              <td>{lossMoney(m.contractionMrrCents)}</td>
              <td>{lossMoney(m.churnedMrrCents)}</td>
              <td>{formatMoney(m.reactivationMrrCents)}</td>
              <td>{signedMoney(m.netNewMrrCents)}</td>
              <td>
                <strong>{formatMoney(m.closingMrrCents)}</strong>
              </td>
              <td>{m.customersEnd}</td>
              <td>{formatMoney(m.refundsCents)}</td>
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  );
}

// ---------- Movements: the customers behind each number ----------

function Movements({ data, drill, onDrill }: { data: RevenueSummary; drill: Drill; onDrill: (d: Drill) => void }) {
  const p = data.period;
  const monthFigures = drill.month ? data.months.find((m) => m.month === drill.month) : undefined;
  const src = monthFigures ?? p;
  const amounts: Record<Movement, string> = {
    all: monthFigures ? `${signedMoney(monthFigures.netNewMrrCents)} net` : `${signedMoney(p.netNewMrrCents)} net`,
    new: formatMoney(src.newMrrCents),
    expansion: formatMoney(src.expansionMrrCents),
    contraction: lossMoney(src.contractionMrrCents),
    churned: lossMoney(src.churnedMrrCents),
    reactivation: formatMoney(src.reactivationMrrCents),
    paying: formatMoney(src.closingMrrCents),
  };
  const from = drill.month ?? data.from;
  const to = drill.month ?? data.to;

  return (
    <section className="card rv-card" aria-labelledby="rv-drill-h">
      <div className="rv-card-head">
        <div>
          <h2 id="rv-drill-h" className="rv-h2">
            {movementLabels[drill.movement]}: customers
          </h2>
          <p className="rv-quiet small">
            {drill.month ? (
              <>
                {monthLabel(drill.month)} only.{' '}
                <button type="button" className="rv-inline-link" onClick={() => onDrill({ ...drill, month: null })}>
                  Show the whole period
                </button>
              </>
            ) : (
              <>
                {monthLabel(data.from)} to {monthLabel(data.to)}. Choose a month to narrow it down.
              </>
            )}
          </p>
        </div>
        <label className="rv-field rv-month-pick">
          <span>Month</span>
          <select value={drill.month ?? ''} onChange={(e) => onDrill({ ...drill, month: e.target.value || null })}>
            <option value="">Whole period</option>
            {data.months.map((m) => (
              <option key={m.month} value={m.month}>
                {m.name}
                {m.provisional ? ' (so far)' : ''}
              </option>
            ))}
          </select>
        </label>
      </div>
      <div className="core-chips rv-movement-chips" role="group" aria-label="Kind of change">
        {(Object.keys(movementLabels) as Movement[]).map((m) => (
          <button
            key={m}
            type="button"
            className="core-chip"
            aria-pressed={drill.movement === m}
            onClick={() => onDrill({ ...drill, movement: m })}
          >
            {movementLabels[m]}
            <span className="core-chip-count">{amounts[m]}</span>
          </button>
        ))}
      </div>
      <DrillTable from={from} to={to} movement={drill.movement} />
      <p className="rv-quiet small">
        Refunds and credit notes {drill.month ? 'that month' : 'in this period'}: {formatMoney(src.refundsCents)}. They don't
        change MRR.
      </p>
    </section>
  );
}

function DrillTable({ from, to, movement }: { from: string; to: string; movement: Movement }) {
  const [data, setData] = useState<RevenueAccounts | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [search, setSearch] = useState('');

  useEffect(() => {
    let live = true;
    setData(null);
    setError(null);
    getRevenueAccounts(from, to, movement)
      .then((d) => live && setData(d))
      .catch((e) => live && setError(errorMessage(e)));
    return () => {
      live = false;
    };
  }, [from, to, movement]);

  const rows = useMemo(() => {
    if (!data) return [];
    const q = search.trim().toLowerCase();
    if (!q) return data.rows;
    return data.rows.filter(
      (r) =>
        r.practiceName.toLowerCase().includes(q) ||
        (r.orgNumber ?? '').toLowerCase().includes(q) ||
        (r.planCode ?? '').toLowerCase().includes(q),
    );
  }, [data, search]);
  const totalChange = rows.reduce((s, r) => s + r.changeCents, 0);

  return (
    <>
      <div className="rv-filterbar">
        <SearchBox id="rv-drill-search" label="Filter customers" placeholder="Practice, ORG or plan" value={search} onChange={setSearch} />
        {search && (
          <button type="button" className="rv-inline-link" onClick={() => setSearch('')}>
            Clear filters
          </button>
        )}
        {data && (
          <span className="rv-quiet small rv-filterbar-count" aria-live="polite">
            {rows.length === data.rows.length
              ? `${data.total} ${data.total === 1 ? 'row' : 'rows'}`
              : `${rows.length} of ${data.rows.length} shown`}
            {movement !== 'paying' && rows.length > 0 && <> · change {signedMoney(totalChange)}</>}
          </span>
        )}
      </div>
      {error && <p className="error">{error}</p>}
      {!data && !error && (
        <table className="rv-table">
          <SkeletonRows columns={6} rows={4} />
        </table>
      )}
      {data && rows.length === 0 && (
        <EmptyState title={search ? 'No customers match that filter' : 'No customers here in this period'}>
          {search ? 'Try a different name or clear the filter.' : 'Pick another kind of change or a longer period.'}
        </EmptyState>
      )}
      {data && rows.length > 0 && (
        <>
          {data.truncated && (
            <p className="rv-quiet small">
              Showing the first {data.rows.length} of {data.total}. Download the CSV for all of them.
            </p>
          )}
          <div className="rv-scroll rv-scroll-tall">
            <table className="rv-table rv-table-drill">
              <thead>
                <tr>
                  <th scope="col">Customer</th>
                  <th scope="col" className="rv-wide-only">Month</th>
                  <th scope="col" className="rv-wide-only">Plan</th>
                  <th scope="col">Before</th>
                  <th scope="col">After</th>
                  <th scope="col">Change</th>
                </tr>
              </thead>
              <tbody>
                {rows.map((r) => (
                  <tr key={`${r.month}-${r.accountId}`}>
                    <th scope="row">
                      <a href={`#/billing/accounts/${r.accountId}`}>{r.practiceName}</a>
                      {r.orgNumber && <span className="rv-sub">{r.orgNumber}</span>}
                      <span className="rv-sub rv-narrow-only">
                        {monthLabel(r.month)} · {r.planCode ?? 'No plan'}
                      </span>
                    </th>
                    <td className="rv-wide-only">{monthLabel(r.month)}</td>
                    <td className="rv-wide-only">{r.planCode ?? '—'}</td>
                    <td>{formatMoney(r.previousMrrCents)}</td>
                    <td>{formatMoney(r.mrrCents)}</td>
                    <td>
                      {r.changeCents > 0 && (
                        <span className="rv-change up">
                          <span aria-hidden="true">▲ </span>+{formatMoney(r.changeCents)}
                        </span>
                      )}
                      {r.changeCents < 0 && (
                        <span className="rv-change down">
                          <span aria-hidden="true">▼ </span>
                          {formatMoney(r.changeCents)}
                        </span>
                      )}
                      {r.changeCents === 0 && formatMoney(0)}
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        </>
      )}
    </>
  );
}

// ---------- Trial cohorts ----------

/** Heat cell: one violet hue, lighter to darker with the rate; the number is always printed. */
function HeatCell({ value, title }: { value: number | null; title: string }) {
  if (value === null) return <td className="rv-heat none">—</td>;
  const v = Math.max(0, Math.min(100, value));
  const step = Math.min(5, Math.floor(v / 20)); // 0..5
  return (
    <td className={`rv-heat h${step}`} title={title}>
      {value.toFixed(1)}%
    </td>
  );
}

function Cohorts({ data }: { data: RevenueSummary }) {
  const totals = data.cohorts.reduce(
    (t, c) => ({
      started: t.started + c.started,
      converted: t.converted + c.converted,
      still: t.still + c.stillOnTrial,
      not: t.not + c.notConverted,
    }),
    { started: 0, converted: 0, still: 0, not: 0 },
  );
  const decided = totals.started - totals.still;
  return (
    <section className="card rv-card" aria-labelledby="rv-cohorts-h">
      <div className="rv-card-head">
        <div>
          <h2 id="rv-cohorts-h" className="rv-h2">
            Trial conversion by start month
          </h2>
          <p className="rv-quiet small">Each row is the trials that started that month. "Of decided" leaves out trials still running.</p>
        </div>
        {data.cohorts.length > 0 && (
          <div className="rv-heat-legend" aria-hidden="true">
            <span>0%</span>
            {[0, 1, 2, 3, 4, 5].map((s) => (
              <span key={s} className={`rv-heat-key h${s}`} />
            ))}
            <span>100%</span>
          </div>
        )}
      </div>
      {data.cohorts.length === 0 ? (
        <EmptyState title="No trials started in this period">Choose a longer period above to see trial cohorts.</EmptyState>
      ) : (
        <div className="rv-scroll">
          <table className="rv-table rv-table-cohorts">
            <thead>
              <tr>
                <th scope="col">Started in</th>
                <th scope="col">Trials</th>
                <th scope="col">Converted</th>
                <th scope="col">Still on trial</th>
                <th scope="col">Didn't convert</th>
                <th scope="col">Conversion</th>
                <th scope="col">Of decided</th>
                <th scope="col">Median days to pay</th>
              </tr>
            </thead>
            <tbody>
              {data.cohorts.map((c) => (
                <tr key={c.month}>
                  <th scope="row">{c.name}</th>
                  <td>{c.started}</td>
                  <td>{c.converted}</td>
                  <td>{c.stillOnTrial}</td>
                  <td>{c.notConverted}</td>
                  <HeatCell
                    value={c.conversionPercent}
                    title={`${c.name}: ${c.converted} of ${c.started} trials converted (${pct(c.conversionPercent)})`}
                  />
                  <HeatCell
                    value={c.decidedConversionPercent}
                    title={`${c.name}: ${pct(c.decidedConversionPercent)} of the trials that have finished converted`}
                  />
                  <td>{c.medianDaysToConvert ?? '—'}</td>
                </tr>
              ))}
            </tbody>
            <tfoot>
              <tr>
                <th scope="row">All months</th>
                <td>{totals.started}</td>
                <td>{totals.converted}</td>
                <td>{totals.still}</td>
                <td>{totals.not}</td>
                <td>{totals.started ? `${((totals.converted / totals.started) * 100).toFixed(1)}%` : '—'}</td>
                <td>{decided > 0 ? `${((totals.converted / decided) * 100).toFixed(1)}%` : '—'}</td>
                <td />
              </tr>
            </tfoot>
          </table>
        </div>
      )}
    </section>
  );
}

// ---------- Settings and methods ----------

function Methods({ data }: { data: RevenueSummary }) {
  return (
    <section className="card rv-card" aria-labelledby="rv-methods-h">
      <h2 id="rv-methods-h" className="rv-h2">
        How each number is worked out
      </h2>
      <dl className="rv-methods">
        {data.methods.map((m) => (
          <div key={m.name}>
            <dt>{m.name}</dt>
            <dd>{m.text}</dd>
          </div>
        ))}
      </dl>
      {data.notes.length > 0 && (
        <ul className="rv-notes">
          {data.notes.map((n) => (
            <li key={n}>{n}</li>
          ))}
        </ul>
      )}
      <p className="rv-quiet small">
        Refunds come from: {data.refundSources.join(', ') || 'nothing yet'}. Last worked out {formatDate(data.lastComputedUtc)}.
        {data.historyKeptSinceUtc && <> History kept since {formatDate(data.historyKeptSinceUtc)}.</>}
      </p>
    </section>
  );
}

function Manage({ data, onChanged }: { data: RevenueSummary; onChanged: () => void }) {
  const [margin, setMargin] = useState(String(data.settings.grossMarginPercent));
  const [busy, setBusy] = useState<'save' | 'rebuild' | null>(null);
  const [message, setMessage] = useState<{ text: string; ok: boolean } | null>(null);
  const [ask, confirmUi] = useInlineConfirm();

  async function save(e: FormEvent) {
    e.preventDefault();
    setBusy('save');
    setMessage(null);
    try {
      const r = await saveMargin(Number(margin));
      setMessage({ text: `Gross margin saved: ${r.grossMarginPercent}%.`, ok: true });
      onChanged();
    } catch (err) {
      setMessage({ text: errorMessage(err), ok: false });
    } finally {
      setBusy(null);
    }
  }

  async function rebuild() {
    const ok = await ask('Work out every month again?\n\nThis rebuilds the monthly numbers from billing history. It can take a little while.', {
      confirmLabel: 'Work them out again',
    });
    if (!ok) return;
    setBusy('rebuild');
    setMessage(null);
    try {
      const r = await runSnapshots(true);
      setMessage({ text: `Worked out ${r.monthsWritten} months again (${r.firstMonth} to ${r.lastMonth}).`, ok: true });
      onChanged();
    } catch (err) {
      setMessage({ text: errorMessage(err), ok: false });
    } finally {
      setBusy(null);
    }
  }

  return (
    <section className="card rv-card" aria-labelledby="rv-manage-h">
      <h2 id="rv-manage-h" className="rv-h2">
        Settings
      </h2>
      <div className="rv-manage">
        <form className="rv-manage-block" onSubmit={save}>
          <label className="rv-field">
            <span>Gross margin for lifetime value (%)</span>
            <input type="number" min={1} max={100} step={0.1} value={margin} onChange={(e) => setMargin(e.target.value)} />
          </label>
          <button type="submit" className="primary" disabled={busy !== null}>
            {busy === 'save' ? 'Saving…' : 'Save'}
          </button>
          {data.settings.default && <p className="rv-quiet small rv-wide">80% is a starting estimate. Set your own from the accounts.</p>}
        </form>
        <div className="rv-manage-block">
          <p className="rv-quiet small rv-wide">Numbers are worked out every night. Rebuild them after fixing billing history.</p>
          <button type="button" className="secondary" disabled={busy !== null} onClick={rebuild}>
            {busy === 'rebuild' ? 'Working it out…' : 'Work out all months again'}
          </button>
        </div>
      </div>
      {confirmUi}
      {message && (
        <p className={message.ok ? 'rv-ok' : 'error'} role="status">
          {message.text}
        </p>
      )}
    </section>
  );
}
