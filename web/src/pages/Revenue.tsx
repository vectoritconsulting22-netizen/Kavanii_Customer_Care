import { useCallback, useEffect, useState, type FormEvent } from 'react';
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
import { PageHeader } from './coreUi';
import { Skeleton } from './marketingShared';
import './revenue.css';

function monthText(d: Date): string {
  return `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}`;
}

function defaultRange(): { from: string; to: string } {
  const now = new Date();
  const from = new Date(now.getFullYear(), now.getMonth() - 11, 1);
  return { from: monthText(from), to: monthText(now) };
}

const pct = (v: number | null) => (v === null ? 'Not enough data' : `${v.toFixed(1)}%`);
const money = (v: number | null) => (v === null ? 'Not enough data' : formatMoney(v));

const movementLabels: Record<Movement, string> = {
  new: 'New',
  expansion: 'Expansion',
  contraction: 'Contraction',
  churned: 'Churned',
  reactivation: 'Reactivation',
  paying: 'Paying at the end',
  all: 'All changes',
};

/** Revenue analytics (#/revenue): MRR movements, retention, LTV, trial cohorts, drill-down, exports and methods. */
export function RevenuePage({ me }: { me: Me }) {
  const initial = defaultRange();
  const [from, setFrom] = useState(initial.from);
  const [to, setTo] = useState(initial.to);
  const [compare, setCompare] = useState<Compare>('previous');
  const [data, setData] = useState<RevenueSummary | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [drill, setDrill] = useState<Movement | null>(null);
  const canManage = can(me, P.forecastEdit);

  const load = useCallback(() => {
    setError(null);
    getRevenueSummary(from, to, compare)
      .then(setData)
      .catch((e) => setError(errorMessage(e)));
  }, [from, to, compare]);

  useEffect(load, [load]);

  return (
    <>
      <PageHeader
        title="Revenue analytics"
        sub="Monthly recurring revenue (before GST): where it came from, where it went, and how well we keep customers."
        actions={
          <div className="rv-exports">
            <a className="button secondary" href={exportUrl('csv', from, to, compare)} download>
              CSV
            </a>
            <a className="button secondary" href={exportUrl('xlsx', from, to, compare)} download>
              Excel
            </a>
            <a className="button secondary" href={exportUrl('report', from, to, compare)} target="_blank" rel="noreferrer">
              Printable report
            </a>
          </div>
        }
      />
      <form className="rv-filters" onSubmit={(e) => e.preventDefault()} aria-label="Period">
        <label>
          From
          <input type="month" value={from} max={to} onChange={(e) => e.target.value && setFrom(e.target.value)} />
        </label>
        <label>
          To
          <input type="month" value={to} min={from} onChange={(e) => e.target.value && setTo(e.target.value)} />
        </label>
        <label>
          Compare with
          <select value={compare} onChange={(e) => setCompare(e.target.value as Compare)}>
            <option value="previous">The months just before</option>
            <option value="year">The same months a year earlier</option>
            <option value="none">Nothing</option>
          </select>
        </label>
      </form>
      {error && (
        <p className="error" role="alert">
          {error}
        </p>
      )}
      {!data && !error && <Skeleton rows={6} variant="table" label="Working out revenue…" />}
      {data && (
        <>
          <Headlines period={data.period} comparison={data.comparison} label={data.compareLabel} onDrill={setDrill} />
          <MovementChart months={data.months} />
          <MonthTable months={data.months} />
          {drill && <DrillDown from={data.from} to={data.to} movement={drill} onClose={() => setDrill(null)} />}
          <Cohorts data={data} />
          <Methods data={data} />
          {canManage && <Manage data={data} onChanged={load} />}
        </>
      )}
    </>
  );
}

function Tile({
  label,
  value,
  compare,
  drill,
  onDrill,
}: {
  label: string;
  value: string;
  compare?: string | null;
  drill?: Movement;
  onDrill?: (m: Movement) => void;
}) {
  return (
    <div className="card rv-tile">
      <span className="rv-tile-label">{label}</span>
      <strong className="rv-tile-value">{value}</strong>
      {compare && <span className="muted small">Before: {compare}</span>}
      {drill && onDrill && (
        <button type="button" className="link small" onClick={() => onDrill(drill)}>
          See the customers
        </button>
      )}
    </div>
  );
}

function Headlines({
  period: p,
  comparison: c,
  label,
  onDrill,
}: {
  period: PeriodMetrics;
  comparison: PeriodMetrics | null;
  label: string | null;
  onDrill: (m: Movement) => void;
}) {
  return (
    <section aria-labelledby="rv-headlines">
      <h2 id="rv-headlines" className="rv-h2">
        {p.from} to {p.to}
        {c && label && <span className="muted small"> · compared with {label.toLowerCase()} ({c.from} to {c.to})</span>}
      </h2>
      <div className="rv-tiles">
        <Tile label="MRR at the end" value={formatMoney(p.closingMrrCents)} compare={c && formatMoney(c.closingMrrCents)} drill="paying" onDrill={onDrill} />
        <Tile label="ARR" value={formatMoney(p.arrCents)} compare={c && formatMoney(c.arrCents)} />
        <Tile label="MRR growth" value={pct(p.mrrGrowthPercent)} compare={c && pct(c.mrrGrowthPercent)} />
        <Tile label="Net revenue retention" value={pct(p.nrrPercent)} compare={c && pct(c.nrrPercent)} />
        <Tile label="Gross revenue retention" value={pct(p.grrPercent)} compare={c && pct(c.grrPercent)} />
        <Tile label="ARPA" value={money(p.arpaCents)} compare={c && money(c.arpaCents)} />
        <Tile label="Customer churn (a month)" value={pct(p.customerChurnPercent)} compare={c && pct(c.customerChurnPercent)} />
        <Tile label="Revenue churn (a month)" value={pct(p.revenueChurnPercent)} compare={c && pct(c.revenueChurnPercent)} />
        <Tile label={`Lifetime value (at ${p.grossMarginPercent}% margin)`} value={money(p.ltvCents)} compare={c && money(c.ltvCents)} />
      </div>
      <div className="rv-tiles rv-tiles-small">
        <Tile label="New" value={formatMoney(p.newMrrCents)} compare={c && formatMoney(c.newMrrCents)} drill="new" onDrill={onDrill} />
        <Tile label="Expansion" value={formatMoney(p.expansionMrrCents)} compare={c && formatMoney(c.expansionMrrCents)} drill="expansion" onDrill={onDrill} />
        <Tile label="Contraction" value={formatMoney(-p.contractionMrrCents)} compare={c && formatMoney(-c.contractionMrrCents)} drill="contraction" onDrill={onDrill} />
        <Tile label="Churned" value={formatMoney(-p.churnedMrrCents)} compare={c && formatMoney(-c.churnedMrrCents)} drill="churned" onDrill={onDrill} />
        <Tile label="Reactivation" value={formatMoney(p.reactivationMrrCents)} compare={c && formatMoney(c.reactivationMrrCents)} drill="reactivation" onDrill={onDrill} />
        <Tile label="Refunds and credit notes" value={formatMoney(p.refundsCents)} compare={c && formatMoney(c.refundsCents)} />
      </div>
    </section>
  );
}

/** Gains above the line, losses below, one bar each per month. The table below holds the same numbers. */
function MovementChart({ months }: { months: MonthFigures[] }) {
  const [hover, setHover] = useState<string | null>(null);
  const gains = (m: MonthFigures) => m.newMrrCents + m.expansionMrrCents + m.reactivationMrrCents;
  const losses = (m: MonthFigures) => m.contractionMrrCents + m.churnedMrrCents;
  const max = Math.max(1, ...months.map(gains), ...months.map(losses));
  const shown = months.find((m) => m.month === hover);
  return (
    <section className="card rv-chart" aria-labelledby="rv-chart-h">
      <div className="rv-chart-head">
        <h2 id="rv-chart-h" className="rv-h2">
          MRR gained and lost each month
        </h2>
        <ul className="rv-legend">
          <li>
            <span className="rv-swatch gain" aria-hidden="true" /> Gained (new, expansion, reactivation)
          </li>
          <li>
            <span className="rv-swatch loss" aria-hidden="true" /> Lost (contraction, churn)
          </li>
        </ul>
      </div>
      <div className="rv-bars" role="img" aria-label="Bar chart of MRR gained and lost each month. The table below has the numbers.">
        {months.map((m) => (
          <div
            key={m.month}
            className="rv-col"
            onMouseEnter={() => setHover(m.month)}
            onMouseLeave={() => setHover(null)}
            onFocus={() => setHover(m.month)}
            onBlur={() => setHover(null)}
            tabIndex={0}
          >
            <div className="rv-half up">
              <span className="rv-bar gain" style={{ height: `${(gains(m) / max) * 100}%` }} />
            </div>
            <div className="rv-half down">
              <span className="rv-bar loss" style={{ height: `${(losses(m) / max) * 100}%` }} />
            </div>
            <span className="rv-col-label">{m.name.slice(0, 3)}</span>
          </div>
        ))}
      </div>
      <p className="muted small rv-tip" aria-live="polite">
        {shown
          ? `${shown.name}${shown.provisional ? ' (so far)' : ''}: gained ${formatMoney(gains(shown))}, lost ${formatMoney(losses(shown))}, MRR at the end ${formatMoney(shown.closingMrrCents)}.`
          : 'Point at a month to see its numbers.'}
      </p>
    </section>
  );
}

function MonthTable({ months }: { months: MonthFigures[] }) {
  return (
    <section className="card rv-table-card" aria-labelledby="rv-months-h">
      <h2 id="rv-months-h" className="rv-h2">
        Month by month
      </h2>
      <div className="rv-scroll">
        <table className="rv-table">
          <thead>
            <tr>
              <th scope="col">Month</th>
              <th scope="col">Start</th>
              <th scope="col">New</th>
              <th scope="col">Expansion</th>
              <th scope="col">Contraction</th>
              <th scope="col">Churned</th>
              <th scope="col">Reactivation</th>
              <th scope="col">End</th>
              <th scope="col">Customers</th>
              <th scope="col">Refunds</th>
            </tr>
          </thead>
          <tbody>
            {months.map((m) => (
              <tr key={m.month}>
                <th scope="row">
                  {m.name}
                  {m.provisional && <span className="muted small"> (so far)</span>}
                </th>
                <td>{formatMoney(m.openingMrrCents)}</td>
                <td>{formatMoney(m.newMrrCents)}</td>
                <td>{formatMoney(m.expansionMrrCents)}</td>
                <td>{formatMoney(-m.contractionMrrCents)}</td>
                <td>{formatMoney(-m.churnedMrrCents)}</td>
                <td>{formatMoney(m.reactivationMrrCents)}</td>
                <td>{formatMoney(m.closingMrrCents)}</td>
                <td>{m.customersEnd}</td>
                <td>{formatMoney(m.refundsCents)}</td>
              </tr>
            ))}
          </tbody>
        </table>
      </div>
    </section>
  );
}

function DrillDown({ from, to, movement, onClose }: { from: string; to: string; movement: Movement; onClose: () => void }) {
  const [data, setData] = useState<RevenueAccounts | null>(null);
  const [error, setError] = useState<string | null>(null);
  useEffect(() => {
    setData(null);
    getRevenueAccounts(from, to, movement)
      .then(setData)
      .catch((e) => setError(errorMessage(e)));
  }, [from, to, movement]);
  return (
    <section className="card rv-table-card" aria-labelledby="rv-drill-h">
      <div className="rv-chart-head">
        <h2 id="rv-drill-h" className="rv-h2">
          {movementLabels[movement]}: customers ({from} to {to})
        </h2>
        <button type="button" className="secondary" onClick={onClose}>
          Close
        </button>
      </div>
      {error && <p className="error">{error}</p>}
      {!data && !error && <Skeleton rows={3} label="Loading customers…" />}
      {data && data.rows.length === 0 && <p className="muted">No customers here in this period.</p>}
      {data && data.rows.length > 0 && (
        <div className="rv-scroll">
          {data.truncated && <p className="muted small">Showing the first {data.rows.length} of {data.total}.</p>}
          <table className="rv-table">
            <thead>
              <tr>
                <th scope="col">Month</th>
                <th scope="col">Customer</th>
                <th scope="col">Plan</th>
                <th scope="col">Before</th>
                <th scope="col">After</th>
                <th scope="col">Change</th>
              </tr>
            </thead>
            <tbody>
              {data.rows.map((r) => (
                <tr key={`${r.month}-${r.accountId}`}>
                  <td>{r.month}</td>
                  <th scope="row">
                    <a href={`#/billing/accounts/${r.accountId}`}>{r.practiceName}</a>
                    {r.orgNumber && <span className="muted small"> {r.orgNumber}</span>}
                  </th>
                  <td>{r.planCode ?? '—'}</td>
                  <td>{formatMoney(r.previousMrrCents)}</td>
                  <td>{formatMoney(r.mrrCents)}</td>
                  <td>{formatMoney(r.changeCents)}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
    </section>
  );
}

function Cohorts({ data }: { data: RevenueSummary }) {
  return (
    <section className="card rv-table-card" aria-labelledby="rv-cohorts-h">
      <h2 id="rv-cohorts-h" className="rv-h2">
        Trial conversion by start month
      </h2>
      {data.cohorts.length === 0 ? (
        <p className="muted">No trials started in this period.</p>
      ) : (
        <div className="rv-scroll">
          <table className="rv-table">
            <thead>
              <tr>
                <th scope="col">Started in</th>
                <th scope="col">Trials</th>
                <th scope="col">Converted</th>
                <th scope="col">Still on trial</th>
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
                  <td>{pct(c.conversionPercent)}</td>
                  <td>{pct(c.decidedConversionPercent)}</td>
                  <td>{c.medianDaysToConvert ?? '—'}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
    </section>
  );
}

function Methods({ data }: { data: RevenueSummary }) {
  return (
    <details className="card rv-methods">
      <summary>How each number is worked out</summary>
      <dl>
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
      <p className="muted small">
        Refunds come from: {data.refundSources.join(', ') || 'nothing yet'}. Last worked out{' '}
        {formatDate(data.lastComputedUtc)}.
      </p>
    </details>
  );
}

function Manage({ data, onChanged }: { data: RevenueSummary; onChanged: () => void }) {
  const [margin, setMargin] = useState(String(data.settings.grossMarginPercent));
  const [busy, setBusy] = useState(false);
  const [message, setMessage] = useState<string | null>(null);

  async function save(e: FormEvent) {
    e.preventDefault();
    setBusy(true);
    try {
      const r = await saveMargin(Number(margin));
      setMessage(`Gross margin saved: ${r.grossMarginPercent}%.`);
      onChanged();
    } catch (err) {
      setMessage(errorMessage(err));
    } finally {
      setBusy(false);
    }
  }

  async function rebuild() {
    setBusy(true);
    try {
      const r = await runSnapshots(true);
      setMessage(`Worked out ${r.monthsWritten} months again (${r.firstMonth} to ${r.lastMonth}).`);
      onChanged();
    } catch (err) {
      setMessage(errorMessage(err));
    } finally {
      setBusy(false);
    }
  }

  return (
    <section className="card rv-manage" aria-labelledby="rv-manage-h">
      <h2 id="rv-manage-h" className="rv-h2">
        Settings
      </h2>
      <form className="rv-filters" onSubmit={save}>
        <label>
          Gross margin for lifetime value (%)
          <input type="number" min={1} max={100} step={0.1} value={margin} onChange={(e) => setMargin(e.target.value)} />
        </label>
        <button type="submit" className="primary" disabled={busy}>
          Save
        </button>
        <button type="button" className="secondary" disabled={busy} onClick={rebuild}>
          Work out all months again
        </button>
      </form>
      {data.settings.default && <p className="muted small">80% is a starting estimate. Set your own from the accounts.</p>}
      {message && (
        <p className="muted" role="status">
          {message}
        </p>
      )}
    </section>
  );
}
