// Results → Revenue and return: new paying customers, MRR, CAC and first-year ROI by channel and campaign, first- or
// last-touch, with unattributed customers shown plainly (closed-loop attribution).
import { useState } from 'react';
import { formatDollars, getRevenue, type AttributionRow } from './marketingEngageApi';
import { ErrorText, Skeleton, useLoad } from './marketingShared';

const money = (cents: number) =>
  (cents / 100).toLocaleString('en-AU', { style: 'currency', currency: 'AUD', maximumFractionDigits: 0 });
const pct = (n: number | null) => (n === null ? '—' : `${n > 0 ? '+' : ''}${n.toLocaleString('en-AU')}%`);

export function RevenueSection({ from, to }: { from: string; to: string }) {
  const [model, setModel] = useState<'first' | 'last'>('first');
  const [view, setView] = useState<'channels' | 'campaigns'>('channels');
  const { data, error } = useLoad(() => getRevenue(from, to, model), [from, to, model]);

  return (
    <section className="card eng-card rev" aria-labelledby="rev-title">
      <div className="rev-head">
        <div>
          <h3 id="rev-title" className="eng-h3">
            Revenue and return
          </h3>
          <p className="muted small">New paying customers in this period, what they pay and what they cost to win.</p>
        </div>
        <div className="rev-toggles">
          <div className="rev-seg" role="group" aria-label="Credit">
            <button type="button" aria-pressed={model === 'first'} onClick={() => setModel('first')}>
              First touch
            </button>
            <button type="button" aria-pressed={model === 'last'} onClick={() => setModel('last')}>
              Last touch
            </button>
          </div>
          <div className="rev-seg" role="group" aria-label="Group by">
            <button type="button" aria-pressed={view === 'channels'} onClick={() => setView('channels')}>
              By channel
            </button>
            <button type="button" aria-pressed={view === 'campaigns'} onClick={() => setView('campaigns')}>
              By campaign
            </button>
          </div>
        </div>
      </div>
      <ErrorText error={error} />
      {!data && !error && <Skeleton rows={3} label="Loading revenue…" />}
      {data && (
        <>
          <ul className="eng-stats" aria-label="Revenue totals">
            <li className="eng-stat">
              <strong>{data.totals.customers}</strong>
              <span>New customers</span>
            </li>
            <li className="eng-stat">
              <strong>{money(data.totals.mrrCents)}</strong>
              <span>MRR won</span>
            </li>
            <li className="eng-stat">
              <strong>{formatDollars(data.totals.cacDollars)}</strong>
              <span>Cost per customer (CAC)</span>
            </li>
            <li className="eng-stat">
              <strong>{pct(data.totals.roiPercent)}</strong>
              <span>First-year ROI on ads</span>
            </li>
            <li className={`eng-stat${data.totals.unattributedCustomers > 0 ? ' rev-unattributed' : ''}`}>
              <strong>{data.totals.unattributedCustomers}</strong>
              <span>Unattributed ({money(data.totals.unattributedMrrCents)} MRR)</span>
            </li>
          </ul>
          <RevenueTable rows={view === 'channels' ? data.channels : data.campaigns} view={view} />
          <ul className="muted small rev-notes">
            {data.notes.map((n) => (
              <li key={n}>{n}</li>
            ))}
          </ul>
        </>
      )}
    </section>
  );
}

function RevenueTable({ rows, view }: { rows: AttributionRow[]; view: 'channels' | 'campaigns' }) {
  if (rows.length === 0) return <p className="muted">No leads or new customers in this period yet.</p>;
  return (
    <div className="eng-scroll">
      <table className="responsive rev-table">
        <thead>
          <tr>
            <th scope="col">{view === 'channels' ? 'Channel' : 'Campaign'}</th>
            <th scope="col">Leads</th>
            <th scope="col">Trials</th>
            <th scope="col">Customers</th>
            <th scope="col">MRR won</th>
            <th scope="col">Ad spend</th>
            <th scope="col">CAC</th>
            <th scope="col">First-year ROI</th>
          </tr>
        </thead>
        <tbody>
          {rows.map((r) => (
            <tr key={r.key} className={r.key === 'unattributed' ? 'rev-unattributed' : undefined}>
              <th scope="row" data-label={view === 'channels' ? 'Channel' : 'Campaign'}>
                {r.key === 'unattributed' ? <em>{r.label}</em> : r.label}
              </th>
              <td data-label="Leads">{r.leads}</td>
              <td data-label="Trials">{r.trials}</td>
              <td data-label="Customers">{r.customers}</td>
              <td data-label="MRR won">{money(r.mrrCents)}</td>
              <td data-label="Ad spend">{r.adSpend > 0 ? formatDollars(r.adSpend) : '—'}</td>
              <td data-label="CAC">{formatDollars(r.cacDollars)}</td>
              <td data-label="First-year ROI">{pct(r.roiPercent)}</td>
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  );
}
