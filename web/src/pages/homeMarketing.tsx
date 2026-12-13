// Home → the marketing card: progress to the customer target and this month's funnel, linking to the dashboard.
import { useEffect, useState } from 'react';
import { errorMessage } from '../api';
import { getMarketingDashboard, type MarketingDashboard } from './marketingApi';
import { presetRange } from './marketingDashboard';
import { Skeleton } from './coreUi';
import { getScorecardSummary, type ScorecardSummary } from './scorecardApi';
import { formatKpi, HoldBanner, kpiStatusInfo } from './marketingScorecard';
import './marketingDashboard.css';
import './scorecard.css';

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

/** Home → the strategy scorecard: KPIs on and off target, a held spend, and the KPIs that most need attention. */
export function ScorecardSummaryCard() {
  const [data, setData] = useState<ScorecardSummary | null>(null);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    let live = true;
    getScorecardSummary()
      .then((d) => live && setData(d))
      .catch((e) => live && setError(errorMessage(e)));
    return () => {
      live = false;
    };
  }, []);

  return (
    <section className="card ed home-scorecard" aria-labelledby="home-sc-heading">
      <div className="core-card-head">
        <h2 id="home-sc-heading">Strategy scorecard</h2>
        <a href="#/marketing/scorecard">Open the scorecard</a>
      </div>
      {!data && !error && <Skeleton lines={2} label="Loading the scorecard…" />}
      {error && <p className="error">{error}</p>}
      {data && (
        <>
          <HoldBanner hold={data.hold} />
          <p>
            <strong>{count.format(data.met)}</strong> KPIs on target · <strong>{count.format(data.off)}</strong> off target
            {data.noData > 0 && <span className="muted"> · {count.format(data.noData)} without data yet</span>}
            <span className="muted small">
              {' '}
              · MRR {formatKpi('money', data.mrr)} of {formatKpi('money', data.targetMrr)}
            </span>
          </p>
          {data.attention.length > 0 && (
            <ul className="sc-attention small" aria-label="KPIs needing attention">
              {data.attention.map((k) => (
                <li key={k.key}>
                  <a href={k.link}>{k.label}</a>
                  <span>
                    {formatKpi(k.unit, k.actual)}{' '}
                    <span className="muted">
                      ({k.direction === 'down' ? 'at most' : 'at least'} {formatKpi(k.unit, k.target)})
                    </span>{' '}
                    <span className={`badge ${kpiStatusInfo[k.status].tone}`}>{kpiStatusInfo[k.status].label}</span>
                  </span>
                </li>
              ))}
            </ul>
          )}
        </>
      )}
    </section>
  );
}
