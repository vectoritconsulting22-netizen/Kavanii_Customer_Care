import { useCallback, useEffect, useState } from 'react';
import { errorMessage } from '../api';
import {
  bandLabels,
  explainHealth,
  getHealth,
  type CustomerHealth,
  type HealthBand,
  type HealthList,
  type InsightsOverview,
} from './insightsApi';

const statusLabels: Record<string, string> = { trial: 'Trial', active: 'Active', past_due: 'Past due' };

function bandClass(band: HealthBand): string {
  return band === 'healthy' ? 'ok' : band === 'watch' ? 'warn' : 'bad';
}

/** Customer health: everyone at risk first, with the reasons and what to do next. */
export function HealthView({ overview }: { overview: InsightsOverview }) {
  const [band, setBand] = useState<HealthBand | 'all'>('at-risk');
  const [data, setData] = useState<HealthList | null>(null);
  const [error, setError] = useState<string | null>(null);

  const load = useCallback(() => {
    setData(null);
    getHealth(band === 'all' ? undefined : band)
      .then((d) => {
        setData(d);
        setError(null);
      })
      .catch((e) => setError(errorMessage(e)));
  }, [band]);

  useEffect(load, [load]);

  return (
    <section aria-labelledby="health-heading">
      <h2 id="health-heading">Customer health and retention</h2>
      <p className="muted">
        Every active customer starts at 100 and loses points for each warning sign: payment trouble, a scheduled
        cancellation, lots of tickets or serious ones, low satisfaction, slow onboarding, going quiet, or a legacy price
        ending soon. 70 and over is healthy, 40 to 69 worth watching, under 40 at risk.
      </p>
      {data && (
        <ul className="stats">
          <li className="stat">
            <span className="stat-label">At risk</span>
            <span className="stat-value">{data.atRisk}</span>
          </li>
          <li className="stat">
            <span className="stat-label">Watch</span>
            <span className="stat-value">{data.watch}</span>
          </li>
          <li className="stat">
            <span className="stat-label">Healthy</span>
            <span className="stat-value">{data.healthy}</span>
          </li>
        </ul>
      )}
      <div className="insights-filter" role="group" aria-label="Show">
        {(['at-risk', 'watch', 'healthy', 'all'] as const).map((b) => (
          <button
            key={b}
            type="button"
            className={band === b ? '' : 'secondary'}
            aria-pressed={band === b}
            onClick={() => setBand(b)}
          >
            {b === 'all' ? 'Everyone' : bandLabels[b]}
          </button>
        ))}
      </div>
      {error && (
        <p className="error" role="alert">
          {error}
        </p>
      )}
      {!data && !error && <p>Loading…</p>}
      {data && data.customers.length === 0 && <p className="muted">Nobody here right now.</p>}
      {data && data.customers.length > 0 && (
        <ul className="insights-health-list">
          {data.customers.map((c) => (
            <HealthCard key={c.accountId} customer={c} aiAvailable={overview.aiConnected} />
          ))}
        </ul>
      )}
    </section>
  );
}

function HealthCard({ customer: c, aiAvailable }: { customer: CustomerHealth; aiAvailable: boolean }) {
  const [explanation, setExplanation] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  async function explain() {
    setBusy(true);
    try {
      const r = await explainHealth(c.accountId);
      setExplanation(r.ok ? r.explanation : r.error);
    } catch (e) {
      setExplanation(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  return (
    <li className="card insights-health">
      <div className="insights-health-head">
        <div>
          <a href={`#/customers/${c.accountId}`}>
            <strong>{c.practiceName}</strong>
          </a>{' '}
          <span className="muted">
            {c.orgNumber} · {statusLabels[c.status] ?? c.status}
          </span>
        </div>
        <div className="insights-score">
          <span className={`badge ${bandClass(c.band)}`}>{bandLabels[c.band]}</span>
          <span className="insights-score-value" aria-label={`Score ${c.score} out of 100`}>
            {c.score}
          </span>
          {c.change !== null && c.change !== 0 && (
            <span className="muted small">
              {c.change > 0 ? '+' : ''}
              {c.change} since last night
            </span>
          )}
        </div>
      </div>
      <div className="insights-meter" aria-hidden="true">
        <span className={`insights-meter-fill ${bandClass(c.band)}`} style={{ width: `${c.score}%` }} />
      </div>
      <h3 className="insights-subhead">Why</h3>
      <ul className="insights-reasons">
        {c.reasons.map((r) => (
          <li key={r.label}>
            {r.label}
            {r.points !== 0 && <span className="muted"> ({r.points})</span>}
          </li>
        ))}
      </ul>
      <h3 className="insights-subhead">Suggested next steps</h3>
      <ul className="insights-reasons">
        {c.actions.map((a) => (
          <li key={a}>{a}</li>
        ))}
      </ul>
      {aiAvailable && (
        <div className="insights-explain">
          {explanation ? (
            <p className="notice">{explanation}</p>
          ) : (
            <button type="button" className="secondary" onClick={() => void explain()} disabled={busy}>
              {busy ? 'Explaining…' : 'Explain with AI'}
            </button>
          )}
        </div>
      )}
    </li>
  );
}
