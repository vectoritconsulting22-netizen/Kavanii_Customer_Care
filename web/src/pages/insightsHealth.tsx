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
import { EmptyState, Icon, Skeleton } from './marketingShared';

const statusLabels: Record<string, string> = { trial: 'Trial', active: 'Active', past_due: 'Past due' };

function bandClass(band: HealthBand): string {
  return band === 'healthy' ? 'ok' : band === 'watch' ? 'warn' : 'bad';
}

/** Customer health: everyone at risk first, with the reasons and what to do next. */
export function HealthView({ overview }: { overview: InsightsOverview }) {
  const [band, setBand] = useState<HealthBand | 'all'>('at-risk');
  const [data, setData] = useState<HealthList | null>(null);
  const [counts, setCounts] = useState<{ atRisk: number; watch: number; healthy: number } | null>(null);
  const [error, setError] = useState<string | null>(null);

  const load = useCallback(() => {
    setData(null);
    getHealth(band === 'all' ? undefined : band)
      .then((d) => {
        setData(d);
        setCounts({ atRisk: d.atRisk, watch: d.watch, healthy: d.healthy });
        setError(null);
      })
      .catch((e) => setError(errorMessage(e)));
  }, [band]);

  useEffect(load, [load]);

  const countOf = (b: HealthBand | 'all') =>
    !counts
      ? null
      : b === 'at-risk'
        ? counts.atRisk
        : b === 'watch'
          ? counts.watch
          : b === 'healthy'
            ? counts.healthy
            : counts.atRisk + counts.watch + counts.healthy;

  return (
    <section aria-labelledby="health-heading">
      <div className="gx-section-head">
        <div>
          <h2 id="health-heading">Customer health and retention</h2>
          <p>Lowest scores first, with the reasons and what to do next.</p>
        </div>
      </div>
      <details className="insights-how">
        <summary>How the score works</summary>
        <p className="muted">
          Every active customer starts at 100 and loses points for each warning sign: payment trouble, a scheduled
          cancellation, lots of tickets or serious ones, low satisfaction, slow onboarding, going quiet, or a legacy
          price ending soon. 70 and over is healthy, 40 to 69 worth watching, under 40 at risk.
        </p>
      </details>
      <div className="gx-pills insights-filter" role="group" aria-label="Show">
        {(['at-risk', 'watch', 'healthy', 'all'] as const).map((b) => {
          const n = countOf(b);
          return (
            <button
              key={b}
              type="button"
              className={`gx-pill tone-${b === 'all' ? 'neutral' : bandClass(b)}`}
              aria-pressed={band === b}
              onClick={() => setBand(b)}
            >
              {b === 'all' ? 'Everyone' : bandLabels[b]}
              {n !== null && <span className="gx-pill-count">{n}</span>}
            </button>
          );
        })}
      </div>
      {error && (
        <p className="error" role="alert">
          {error}
        </p>
      )}
      {!data && !error && <Skeleton rows={4} variant="table" label="Loading customer health…" />}
      {data && data.customers.length === 0 && (
        <EmptyState
          icon={band === 'at-risk' ? 'heart' : 'users'}
          title={band === 'at-risk' ? 'Nobody is at risk right now' : 'Nobody here right now'}
          text={band === 'at-risk' ? 'Good news. Check the Watch list for customers drifting the wrong way.' : undefined}
        />
      )}
      {data && data.customers.length > 0 && (
        <ol className="insights-health-list">
          {data.customers.map((c, i) => (
            <HealthCard key={c.accountId} rank={i + 1} customer={c} aiAvailable={overview.aiConnected} />
          ))}
        </ol>
      )}
    </section>
  );
}

function HealthCard({ customer: c, rank, aiAvailable }: { customer: CustomerHealth; rank: number; aiAvailable: boolean }) {
  const [explanation, setExplanation] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const [open, setOpen] = useState(rank <= 3);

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

  const tone = bandClass(c.band);
  return (
    <li className={`card insights-health ${tone}`}>
      <div className="insights-health-head">
        <span className="insights-rank" aria-hidden="true">
          {rank}
        </span>
        <div className="insights-health-name">
          <a href={`#/customers/${c.accountId}`}>
            <strong>{c.practiceName}</strong>
          </a>
          <span className="muted small">
            {c.orgNumber} · {statusLabels[c.status] ?? c.status}
          </span>
        </div>
        <div className="insights-score">
          <span className={`badge ${tone}`}>{bandLabels[c.band]}</span>
          <span className="insights-score-value" aria-label={`Score ${c.score} out of 100`}>
            {c.score}
          </span>
          <span className="insights-meter" aria-hidden="true">
            <span className={`insights-meter-fill ${tone}`} style={{ width: `${c.score}%` }} />
          </span>
          {c.change !== null && c.change !== 0 && (
            <span className={`small insights-change ${c.change > 0 ? 'up' : 'down'}`}>
              {c.change > 0 ? '▲ +' : '▼ '}
              {c.change} since last night
            </span>
          )}
        </div>
      </div>
      <ul className="insights-reason-chips" aria-label="Why">
        {c.reasons.map((r) => (
          <li key={r.label}>
            {r.label}
            {r.points !== 0 && <span className="insights-points"> ({r.points})</span>}
          </li>
        ))}
      </ul>
      <button type="button" className="link insights-toggle" aria-expanded={open} onClick={() => setOpen(!open)}>
        {open ? 'Hide next steps' : `Suggested next steps (${c.actions.length})`}
      </button>
      {open && (
        <div className="insights-next">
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
                  <Icon name="sparkles" size={16} /> {busy ? 'Explaining…' : 'Explain with AI'}
                </button>
              )}
            </div>
          )}
        </div>
      )}
    </li>
  );
}
