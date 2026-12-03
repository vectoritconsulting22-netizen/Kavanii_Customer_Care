// Home → the marketing card: progress to the customer target and this month's funnel, linking to the dashboard.
import { useEffect, useState } from 'react';
import { errorMessage } from '../api';
import { getMarketingDashboard, type MarketingDashboard } from './marketingApi';
import { presetRange } from './marketingDashboard';
import { Skeleton } from './coreUi';
import './marketingDashboard.css';

const count = new Intl.NumberFormat('en-AU');

export function MarketingProgressCard() {
  const [data, setData] = useState<MarketingDashboard | null>(null);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    const { from, to } = presetRange('this-month');
    let live = true;
    getMarketingDashboard(from, to)
      .then((d) => live && setData(d))
      .catch((e) => live && setError(errorMessage(e)));
    return () => {
      live = false;
    };
  }, []);

  const p = data?.progress;
  const pct = p ? Math.min(100, Math.round((p.activeCustomers / Math.max(1, p.targetCustomers)) * 100)) : 0;
  return (
    <section className="card ed home-marketing" aria-labelledby="home-mkt-heading">
      <div className="core-card-head">
        <h2 id="home-mkt-heading">Growth target</h2>
        <a href="#/marketing/dashboard">Marketing dashboard</a>
      </div>
      {!data && !error && <Skeleton lines={2} label="Loading marketing…" />}
      {error && <p className="error">{error}</p>}
      {p && data && (
        <>
          <div className="ed-hero">
            <strong>{count.format(p.activeCustomers)}</strong>
            <span>
              of {count.format(p.targetCustomers)} paying customers ·{' '}
              {p.status === 'on-track'
                ? 'on track'
                : p.status === 'behind'
                  ? 'behind pace'
                  : p.status.replace('-', ' ')}
            </span>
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
          <p className="muted small">
            This month:{' '}
            {data.funnel.map((s, i) => (
              <span key={s.key}>
                {i > 0 && ' · '}
                {count.format(s.count)} {s.label.toLowerCase()}
              </span>
            ))}
          </p>
        </>
      )}
    </section>
  );
}
