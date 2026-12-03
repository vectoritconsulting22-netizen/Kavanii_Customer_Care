// Results & analytics → Dashboard: progress to the customer target, the funnel for a period against the one before,
// cost per lead and per customer, marketing-sourced MRR and leads by channel. Every number drills down to its list.
import { useState } from 'react';
import { formatDay, formatMoney } from '../api';
import {
  getDashboardDrill,
  getMarketingDashboard,
  type DrillResult,
  type FunnelStageKey,
  type MarketingDashboard,
} from './marketingApi';
import { formatDollars } from './marketingEngageApi';
import { EmptyState, ErrorText, Skeleton, useLoad } from './marketingShared';
import './marketingDashboard.css';

type Preset = 'this-month' | 'last-month' | '30' | '90' | 'quarter' | 'ytd' | 'custom';

const presets: { id: Preset; label: string }[] = [
  { id: 'this-month', label: 'This month' },
  { id: 'last-month', label: 'Last month' },
  { id: '30', label: 'Last 30 days' },
  { id: '90', label: 'Last 90 days' },
  { id: 'quarter', label: 'This quarter' },
  { id: 'ytd', label: 'Year to date' },
  { id: 'custom', label: 'Custom' },
];

function iso(d: Date) {
  return `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}-${String(d.getDate()).padStart(2, '0')}`;
}

/** The from/to dates for a preset, in the browser's (Australian) calendar. */
export function presetRange(p: Exclude<Preset, 'custom'>, today = new Date()): { from: string; to: string } {
  const y = today.getFullYear();
  const m = today.getMonth();
  switch (p) {
    case 'this-month':
      return { from: iso(new Date(y, m, 1)), to: iso(today) };
    case 'last-month':
      return { from: iso(new Date(y, m - 1, 1)), to: iso(new Date(y, m, 0)) };
    case '30':
      return { from: iso(new Date(y, m, today.getDate() - 29)), to: iso(today) };
    case '90':
      return { from: iso(new Date(y, m, today.getDate() - 89)), to: iso(today) };
    case 'quarter':
      return { from: iso(new Date(y, m - (m % 3), 1)), to: iso(today) };
    case 'ytd':
      return { from: iso(new Date(y, 0, 1)), to: iso(today) };
  }
}

const statusInfo: Record<MarketingDashboard['progress']['status'], { label: string; tone: string }> = {
  'on-track': { label: 'On track', tone: 'ok' },
  behind: { label: 'Behind pace', tone: 'bad' },
  reached: { label: 'Target reached', tone: 'ok' },
  passed: { label: 'Target date passed', tone: 'neutral' },
};

const count = new Intl.NumberFormat('en-AU');

/** "↑ 25% on the previous period" in words, so it doesn't rely on colour. */
function Change({
  now,
  before,
  lowerIsBetter = false,
}: {
  now: number | null;
  before: number | null;
  lowerIsBetter?: boolean;
}) {
  if (now == null || before == null) return <span className="ed-change muted">No earlier figure</span>;
  if (before === 0)
    return <span className="ed-change muted">{now === 0 ? 'Same as before' : 'None in the previous period'}</span>;
  const pct = Math.round(((now - before) / before) * 100);
  if (pct === 0) return <span className="ed-change muted">Same as the previous period</span>;
  const up = pct > 0;
  const good = lowerIsBetter ? !up : up;
  return (
    <span className={`ed-change ${good ? 'good' : 'bad'}`}>
      <span aria-hidden="true">{up ? '↑' : '↓'}</span> {up ? 'Up' : 'Down'} {Math.abs(pct)}% on the previous period
    </span>
  );
}

interface DrillTarget {
  stage: FunnelStageKey;
  channel?: string | null;
  channelLabel?: string;
}

export function DashboardTab() {
  const [preset, setPreset] = useState<Preset>('this-month');
  const initial = presetRange('this-month');
  const [custom, setCustom] = useState(initial);
  const range = preset === 'custom' ? custom : presetRange(preset);
  const valid = range.from <= range.to;
  const dash = useLoad(
    () => (valid ? getMarketingDashboard(range.from, range.to) : Promise.resolve(null)),
    [range.from, range.to, valid],
  );
  const [drill, setDrill] = useState<DrillTarget | null>(null);
  const d = dash.data;

  return (
    <section aria-labelledby="ed-title" className="ed">
      <div className="gx-section-head">
        <div>
          <h2 id="ed-title">Marketing dashboard</h2>
          <p>
            Progress to the customer target and what marketing brought in. Select a number to see the list behind it.
          </p>
        </div>
      </div>
      <div className="ed-range" role="group" aria-label="Period">
        <span className="gx-field">
          <label htmlFor="ed-preset">Period</label>
          <select
            id="ed-preset"
            value={preset}
            onChange={(e) => {
              const p = e.target.value as Preset;
              if (p === 'custom') setCustom(range);
              setPreset(p);
              setDrill(null);
            }}
          >
            {presets.map((p) => (
              <option key={p.id} value={p.id}>
                {p.label}
              </option>
            ))}
          </select>
        </span>
        {preset === 'custom' ? (
          <>
            <span className="gx-field">
              <label htmlFor="ed-from">From</label>
              <input
                id="ed-from"
                type="date"
                value={custom.from}
                max={custom.to}
                onChange={(e) => setCustom({ ...custom, from: e.target.value })}
              />
            </span>
            <span className="gx-field">
              <label htmlFor="ed-to">To</label>
              <input
                id="ed-to"
                type="date"
                value={custom.to}
                min={custom.from}
                onChange={(e) => setCustom({ ...custom, to: e.target.value })}
              />
            </span>
          </>
        ) : (
          <span className="muted">
            {formatDay(range.from)} to {formatDay(range.to)}
          </span>
        )}
        {d && (
          <span className="muted small">
            Compared with {formatDay(d.previousFrom)} to {formatDay(d.previousTo)}
          </span>
        )}
      </div>
      {!valid && <ErrorText error="The start date must be on or before the end date." />}
      <ErrorText error={dash.error} />
      {!d && !dash.error && valid && <Skeleton rows={4} variant="cards" label="Loading the dashboard…" />}
      {d && (
        <>
          <Progress d={d} />
          <Kpis d={d} onDrill={setDrill} />
          <div className="ed-two">
            <Funnel d={d} active={drill} onDrill={setDrill} />
            <Channels d={d} onDrill={setDrill} />
          </div>
          {drill && <Drill target={drill} from={range.from} to={range.to} onClose={() => setDrill(null)} />}
          <ul className="ed-notes muted small">
            {d.notes.map((n) => (
              <li key={n}>{n}</li>
            ))}
          </ul>
        </>
      )}
    </section>
  );
}

function Progress({ d }: { d: MarketingDashboard }) {
  const p = d.progress;
  const pct = Math.min(100, Math.round((p.activeCustomers / Math.max(1, p.targetCustomers)) * 100));
  const status = statusInfo[p.status];
  return (
    <div className="card ed-progress">
      <div className="ed-progress-head">
        <div>
          <h3>Progress to {count.format(p.targetCustomers)} customers</h3>
          <p className="muted">
            By {formatDay(p.targetDate)} · {p.monthsLeft} month{p.monthsLeft === 1 ? '' : 's'} left
          </p>
        </div>
        <span className={`badge ${status.tone}`}>{status.label}</span>
      </div>
      <div className="ed-hero">
        <strong>{count.format(p.activeCustomers)}</strong>
        <span>of {count.format(p.targetCustomers)} paying customers</span>
      </div>
      <div
        className="ed-meter"
        role="meter"
        aria-valuemin={0}
        aria-valuemax={p.targetCustomers}
        aria-valuenow={p.activeCustomers}
        aria-label="Paying customers against the target"
      >
        <span style={{ width: `${pct}%` }} />
      </div>
      <dl className="ed-facts">
        <div>
          <dt>Needed a month</dt>
          <dd>{p.neededPerMonth.toFixed(1)} new</dd>
        </div>
        <div>
          <dt>At today's pace</dt>
          <dd>{p.atPacePerMonth.toFixed(1)} a month</dd>
        </div>
        <div>
          <dt>New this month</dt>
          <dd>{count.format(p.newThisMonth)}</dd>
        </div>
        <div>
          <dt>Forecast</dt>
          <dd>
            {p.forecastMonth
              ? `Reached ${p.forecastMonth}`
              : `${Math.round(p.projectedAtTargetDate)} by the target date`}
          </dd>
        </div>
      </dl>
      <a href="#/marketing/target" className="ed-link">
        Growth target details
      </a>
    </div>
  );
}

function Kpis({ d, onDrill }: { d: MarketingDashboard; onDrill: (t: DrillTarget) => void }) {
  const leads = d.funnel.find((s) => s.key === 'leads')!;
  const customers = d.funnel.find((s) => s.key === 'customers')!;
  const m = d.money;
  return (
    <ul className="ed-kpis" aria-label="Key numbers for the period">
      <li>
        <button type="button" className="ed-kpi" onClick={() => onDrill({ stage: 'leads' })}>
          <span className="ed-kpi-label">New leads</span>
          <strong>{count.format(leads.count)}</strong>
          <Change now={leads.count} before={leads.previous} />
        </button>
      </li>
      <li>
        <button type="button" className="ed-kpi" onClick={() => onDrill({ stage: 'customers' })}>
          <span className="ed-kpi-label">New customers</span>
          <strong>{count.format(customers.count)}</strong>
          <Change now={customers.count} before={customers.previous} />
        </button>
      </li>
      <li>
        <div className="ed-kpi">
          <span className="ed-kpi-label">Cost per lead</span>
          <strong>{formatDollars(m.costPerLead)}</strong>
          <Change now={m.costPerLead} before={m.previousCostPerLead} lowerIsBetter />
        </div>
      </li>
      <li>
        <div className="ed-kpi">
          <span className="ed-kpi-label">Cost per customer (CAC)</span>
          <strong>{formatDollars(m.costPerCustomer)}</strong>
          <Change now={m.costPerCustomer} before={m.previousCostPerCustomer} lowerIsBetter />
        </div>
      </li>
      <li>
        <button type="button" className="ed-kpi" onClick={() => onDrill({ stage: 'customers' })}>
          <span className="ed-kpi-label">Marketing-sourced MRR</span>
          <strong>{formatMoney(m.marketingSourcedMrrCents)}</strong>
          <span className="ed-change muted">
            {m.marketingSourcedCustomers} of {customers.count} new customer{customers.count === 1 ? '' : 's'} · of{' '}
            {formatMoney(m.newMrrCents)} new MRR
          </span>
        </button>
      </li>
      <li>
        <div className="ed-kpi">
          <span className="ed-kpi-label">Ad spend</span>
          <strong>{formatDollars(m.adSpend)}</strong>
          <Change now={m.adSpend} before={m.previousAdSpend} lowerIsBetter />
        </div>
      </li>
    </ul>
  );
}

function Funnel({
  d,
  active,
  onDrill,
}: {
  d: MarketingDashboard;
  active: DrillTarget | null;
  onDrill: (t: DrillTarget) => void;
}) {
  const max = Math.max(1, ...d.funnel.map((s) => s.count));
  return (
    <div className="card ed-funnel">
      <h3>Funnel</h3>
      <p className="muted small">What happened at each stage in the period. Select a stage for its list.</p>
      <ol className="ed-stages">
        {d.funnel.map((s) => {
          const pressed = active?.stage === s.key && !active.channel;
          return (
            <li key={s.key}>
              <button
                type="button"
                className="ed-stage"
                aria-pressed={pressed}
                title={`${s.label}: ${count.format(s.count)} (previous period ${count.format(s.previous)})`}
                onClick={() => onDrill({ stage: s.key })}
              >
                <span className="ed-stage-label">{s.label}</span>
                <span className="ed-bar-track">
                  <span
                    className="ed-bar"
                    style={{ width: `${Math.max(s.count > 0 ? 2 : 0, (s.count / max) * 100)}%` }}
                  />
                </span>
                <span className="ed-stage-count">{count.format(s.count)}</span>
                <span className="ed-stage-meta">
                  {s.fromPrevious != null ? `${s.fromPrevious}% of the stage before · ` : ''}
                  {count.format(s.previous)} in the previous period
                </span>
              </button>
            </li>
          );
        })}
      </ol>
    </div>
  );
}

function Channels({ d, onDrill }: { d: MarketingDashboard; onDrill: (t: DrillTarget) => void }) {
  return (
    <div className="card ed-channels">
      <h3>Leads by channel</h3>
      {d.channels.length === 0 ? (
        <p className="muted">No leads or new customers in this period.</p>
      ) : (
        <table className="responsive">
          <thead>
            <tr>
              <th scope="col">Channel</th>
              <th scope="col">Leads</th>
              <th scope="col">MQL+</th>
              <th scope="col">Customers</th>
              <th scope="col">MRR</th>
            </tr>
          </thead>
          <tbody>
            {d.channels.map((c) => (
              <tr key={c.key}>
                <th scope="row" data-label="Channel">
                  {c.key === 'unattributed' ? <span className="muted">{c.label}</span> : c.label}
                </th>
                <td data-label="Leads">
                  <button
                    type="button"
                    className="link"
                    onClick={() => onDrill({ stage: 'leads', channel: c.key, channelLabel: c.label })}
                  >
                    {c.leads}
                  </button>
                </td>
                <td data-label="MQL+">{c.qualified}</td>
                <td data-label="Customers">
                  <button
                    type="button"
                    className="link"
                    onClick={() => onDrill({ stage: 'customers', channel: c.key, channelLabel: c.label })}
                  >
                    {c.customers}
                  </button>
                </td>
                <td data-label="MRR">{formatMoney(c.mrrCents)}</td>
              </tr>
            ))}
          </tbody>
        </table>
      )}
      <a href="#/marketing/results" className="ed-link">
        Results by campaign
      </a>
    </div>
  );
}

function Drill({ target, from, to, onClose }: { target: DrillTarget; from: string; to: string; onClose: () => void }) {
  const list = useLoad<DrillResult>(
    () => getDashboardDrill(target.stage, from, to, target.channel),
    [target.stage, target.channel, from, to],
  );
  const r = list.data;
  return (
    <div className="card ed-drill" aria-live="polite">
      <div className="ed-progress-head">
        <h3>
          {r?.label ?? 'Loading'}
          {target.channelLabel && <> · {target.channelLabel}</>}
        </h3>
        <button type="button" className="secondary" onClick={onClose}>
          Close
        </button>
      </div>
      <ErrorText error={list.error} />
      {!r && !list.error && <Skeleton rows={3} variant="table" label="Loading the list…" />}
      {r && r.items.length === 0 && <EmptyState icon="inbox" title="Nothing here" text="None in this period." />}
      {r && r.items.length > 0 && (
        <table className="responsive">
          <thead>
            <tr>
              <th scope="col">Practice</th>
              <th scope="col">Status</th>
              <th scope="col">Channel</th>
              <th scope="col">When</th>
              {r.items.some((i) => i.kind === 'account') && <th scope="col">MRR</th>}
            </tr>
          </thead>
          <tbody>
            {r.items.map((i) => (
              <tr key={i.kind + i.id}>
                <th scope="row" data-label="Practice">
                  <a href={i.kind === 'lead' ? `#/marketing/leads/${i.id}` : `#/customers/${i.id}`}>{i.name}</a>
                  {i.kind === 'account' && i.leadId && (
                    <>
                      {' '}
                      <a className="muted small" href={`#/marketing/leads/${i.leadId}`}>
                        (lead)
                      </a>
                    </>
                  )}
                </th>
                <td data-label="Status">{i.status.replace(/-/g, ' ')}</td>
                <td data-label="Channel">{i.channelLabel ?? <span className="muted">No lead</span>}</td>
                <td data-label="When">{formatDay(i.when)}</td>
                {r.items.some((x) => x.kind === 'account') && (
                  <td data-label="MRR">{i.mrrCents != null ? formatMoney(i.mrrCents) : '—'}</td>
                )}
              </tr>
            ))}
          </tbody>
        </table>
      )}
      {r?.more && <p className="muted small">Showing the latest 500.</p>}
    </div>
  );
}
