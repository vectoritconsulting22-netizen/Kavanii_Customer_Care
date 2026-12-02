import { useEffect, useState, type FormEvent } from 'react';
import { errorMessage, formatDate, formatMoney } from '../api';
import {
  getForecast,
  saveAssumptions,
  type AssumptionKey,
  type AssumptionsRequest,
  type Forecast,
  type ForecastAssumption,
  type InsightsOverview,
} from './insightsApi';
import { Icon, Skeleton } from './marketingShared';

const sourceTone: Record<ForecastAssumption['source'], string> = {
  edited: 'info',
  observed: 'ok',
  default: 'warn',
};

const sourceLabels: Record<ForecastAssumption['source'], string> = {
  edited: 'Edited',
  observed: 'From the data',
  default: 'Default (not enough data yet)',
};

/** Shown in dollars; stored in cents. */
const isCents = (key: AssumptionKey) => key === 'averageNewMrrCents';

function display(a: ForecastAssumption): string {
  return isCents(a.key) ? formatMoney(a.value) : String(a.value);
}

/** Revenue forecast: a plain model, the assumptions shown, editable by Billing, Admin and Platform Owner. */
export function ForecastView({ overview }: { overview: InsightsOverview }) {
  const [forecast, setForecast] = useState<Forecast | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [editing, setEditing] = useState(false);

  useEffect(() => {
    getForecast()
      .then(setForecast)
      .catch((e) => setError(errorMessage(e)));
  }, []);

  if (error)
    return (
      <p className="error" role="alert">
        {error}
      </p>
    );
  if (!forecast) return <Skeleton rows={5} variant="table" label="Loading the forecast…" />;

  const max = Math.max(forecast.currentMrrCents, ...forecast.months.map((m) => m.endMrrCents), 1);

  return (
    <section aria-labelledby="forecast-heading">
      <div className="gx-section-head">
        <div>
          <h2 id="forecast-heading">Revenue forecast</h2>
          <p>A plain model of monthly recurring revenue (ex GST), built from the assumptions below.</p>
        </div>
        {overview.canEditForecast && !editing && (
          <button type="button" className="secondary" onClick={() => setEditing(true)}>
            <Icon name="edit" size={16} /> Edit assumptions
          </button>
        )}
      </div>
      <ul className="stats">
        <li className="stat">
          <span className="stat-label">MRR today</span>
          <span className="stat-value">{formatMoney(forecast.currentMrrCents)}</span>
        </li>
        {forecast.summary.map((s) => (
          <li key={s.months} className="stat">
            <span className="stat-label">In {s.months} months</span>
            <span className="stat-value">{formatMoney(s.mrrCents)}</span>
            <span className={`small ${s.changeCents < 0 ? 'insights-down' : 'insights-up'}`}>
              {s.changeCents >= 0 ? '▲ +' : '▼ '}
              {formatMoney(s.changeCents)}
            </span>
          </li>
        ))}
      </ul>

      <div className="card">
        <h3>MRR by month (ex GST)</h3>
        <ol className="insights-bars">
          <li className="insights-bars-now">
            <span className="insights-bar-label">Today</span>
            <span className="insights-bar-track" aria-hidden="true">
              <span className="insights-bar now" style={{ width: `${(forecast.currentMrrCents / max) * 100}%` }} />
            </span>
            <span className="insights-bar-value">{formatMoney(forecast.currentMrrCents)}</span>
          </li>
          {forecast.months.map((m) => (
            <li key={m.month}>
              <span className="insights-bar-label">{m.label}</span>
              <span className="insights-bar-track" aria-hidden="true">
                <span className="insights-bar" style={{ width: `${(m.endMrrCents / max) * 100}%` }} />
              </span>
              <span className="insights-bar-value">{formatMoney(m.endMrrCents)}</span>
            </li>
          ))}
        </ol>
      </div>

      <details className="card insights-breakdown">
        <summary>
          <h3>Month by month: what moves the number</h3>
        </summary>
        <div className="insights-table-wrap">
        <table className="responsive insights-forecast-table">
          <thead>
            <tr>
              <th>Month</th>
              <th>Start</th>
              <th>Churn</th>
              <th>Cancellations</th>
              <th>Legacy prices end</th>
              <th>Trials converting</th>
              <th>New trials</th>
              <th>Price change</th>
              <th>End</th>
            </tr>
          </thead>
          <tbody>
            {forecast.months.map((m) => (
              <tr key={m.month}>
                <td data-label="Month">{m.label}</td>
                <td data-label="Start">{formatMoney(m.startMrrCents)}</td>
                <td data-label="Churn">−{formatMoney(m.churnCents)}</td>
                <td data-label="Cancellations">−{formatMoney(m.scheduledCancellationsCents)}</td>
                <td data-label="Legacy prices end">+{formatMoney(m.legacyPriceEndsCents)}</td>
                <td data-label="Trials converting">+{formatMoney(m.trialConversionsCents)}</td>
                <td data-label="New trials">+{formatMoney(m.newTrialConversionsCents)}</td>
                <td data-label="Price change">{formatMoney(m.priceChangeCents)}</td>
                <td data-label="End">
                  <strong>{formatMoney(m.endMrrCents)}</strong>
                </td>
              </tr>
            ))}
          </tbody>
        </table>
        </div>
      </details>

      <div className={`card insights-assumptions-card${editing ? ' editing' : ''}`}>
        <h3>Assumptions</h3>
        {editing ? (
          <AssumptionsForm
            forecast={forecast}
            onSaved={(f) => {
              setForecast(f);
              setEditing(false);
            }}
            onCancel={() => setEditing(false)}
          />
        ) : (
          <>
            <dl className="insights-assumptions">
              {forecast.assumptions.map((a) => (
                <div key={a.key} className="insights-assumption">
                  <dt>{isCents(a.key) ? a.label.replace('(cents)', '($)') : a.label}</dt>
                  <dd>
                    <span className="insights-assumption-value">{display(a)}</span>{' '}
                    <span className={`badge ${sourceTone[a.source]}`}>{sourceLabels[a.source]}</span>
                    <div className="muted small">{a.note}</div>
                  </dd>
                </div>
              ))}
            </dl>
            {forecast.updatedBy && (
              <p className="muted small">
                Last edited by {forecast.updatedBy}, {formatDate(forecast.updatedUtc)}.
              </p>
            )}
            {overview.canEditForecast && (
              <button type="button" className="secondary" onClick={() => setEditing(true)}>
                <Icon name="edit" size={16} /> Edit assumptions
              </button>
            )}
          </>
        )}
        <ul className="muted small insights-notes">
          {forecast.notes.map((n) => (
            <li key={n}>{n}</li>
          ))}
        </ul>
      </div>
    </section>
  );
}

function AssumptionsForm({
  forecast,
  onSaved,
  onCancel,
}: {
  forecast: Forecast;
  onSaved: (f: Forecast) => void;
  onCancel: () => void;
}) {
  const [values, setValues] = useState<Record<AssumptionKey, string>>(() => {
    const v = {} as Record<AssumptionKey, string>;
    for (const a of forecast.assumptions)
      v[a.key] = a.source === 'edited' ? String(isCents(a.key) ? a.value / 100 : a.value) : '';
    return v;
  });
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  async function submit(e: FormEvent) {
    e.preventDefault();
    const body = {} as AssumptionsRequest;
    for (const a of forecast.assumptions) {
      const text = values[a.key].trim();
      if (text === '') {
        body[a.key] = null;
        continue;
      }
      const n = Number(text.replace(/[$,]/g, ''));
      if (!Number.isFinite(n)) {
        setError(`${a.label}: enter a number, or leave it empty to use the data.`);
        return;
      }
      body[a.key] = isCents(a.key) ? Math.round(n * 100) : a.key === 'priceChangeMonth' ? Math.round(n) : n;
    }
    setBusy(true);
    setError(null);
    try {
      onSaved(await saveAssumptions(body));
    } catch (err) {
      setError(errorMessage(err));
    } finally {
      setBusy(false);
    }
  }

  return (
    <form onSubmit={submit} className="grid-form insights-assumptions-form">
      <p className="muted">Leave a box empty to use what the data shows.</p>
      {forecast.assumptions.map((a) => (
        <label key={a.key} className="field">
          {isCents(a.key) ? a.label.replace('(cents)', '($)') : a.label}
          <input
            inputMode="decimal"
            value={values[a.key]}
            placeholder={a.observed !== null ? `Data: ${isCents(a.key) ? (a.observed / 100).toFixed(2) : a.observed}` : 'None'}
            onChange={(e) => setValues({ ...values, [a.key]: e.target.value })}
          />
        </label>
      ))}
      {error && (
        <p className="error" role="alert">
          {error}
        </p>
      )}
      <div>
        <button type="submit" className="primary" disabled={busy}>
          {busy ? 'Saving…' : 'Save and recalculate'}
        </button>{' '}
        <button type="button" className="secondary" onClick={onCancel} disabled={busy}>
          Cancel
        </button>
      </div>
    </form>
  );
}
