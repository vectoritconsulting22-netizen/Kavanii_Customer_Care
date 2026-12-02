import { useEffect, useState } from 'react';
import { errorMessage, formatDay } from '../api';
import { getAiStatus, getAiUsage, purposeLabels, type AiStatus, type AiUsage } from './insightsApi';

const number = new Intl.NumberFormat('en-AU');

/** AI settings (read-only; they live in the server configuration) and token use this month. Admin and Platform Owner. */
export function AiSettingsView() {
  const [status, setStatus] = useState<AiStatus | null>(null);
  const [usage, setUsage] = useState<AiUsage | null>(null);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    getAiStatus()
      .then(setStatus)
      .catch((e) => setError(errorMessage(e)));
    getAiUsage()
      .then(setUsage)
      .catch((e) => setError(errorMessage(e)));
  }, []);

  if (error)
    return (
      <p className="error" role="alert">
        {error}
      </p>
    );
  if (!status) return <p>Loading…</p>;

  return (
    <section aria-labelledby="ai-heading">
      <h2 id="ai-heading">AI settings and usage</h2>
      <p className="muted">
        These come from the server configuration (<code>Ai:*</code>) and can't be changed here. Model:{' '}
        <code>{status.model}</code>.
      </p>
      <p className={`notice ${status.sensitiveProvider ? '' : 'insights-warn'}`}>
        <strong>Australian hosting for customer-sensitive features: </strong>
        {status.sensitiveProvider ? 'On. ' : 'Not set up. '}
        {status.note}
      </p>

      <h3>Providers</h3>
      <table className="responsive">
        <thead>
          <tr>
            <th>Provider</th>
            <th>Where</th>
            <th>Australian-hosted</th>
            <th>Status</th>
          </tr>
        </thead>
        <tbody>
          {status.providers.map((p) => (
            <tr key={p.name}>
              <td data-label="Provider">
                {p.name === 'bedrock' ? 'Amazon Bedrock' : 'Claude API'} <code className="small">{p.model}</code>
              </td>
              <td data-label="Where">{p.location}</td>
              <td data-label="Australian-hosted">{p.australianHosted ? 'Yes' : 'No'}</td>
              <td data-label="Status">
                <span className={`badge ${p.configured ? 'ok' : 'neutral'}`}>
                  {p.configured ? 'Connected' : 'Not set up'}
                </span>
                {status.defaultRoute === p.name && <span className="muted small"> · used for other features</span>}
              </td>
            </tr>
          ))}
        </tbody>
      </table>

      <h3>Features this month (from {formatDay(status.monthStartUtc)})</h3>
      <table className="responsive">
        <thead>
          <tr>
            <th>Feature</th>
            <th>Switch</th>
            <th>Where it can go</th>
            <th>Tokens used</th>
            <th>Monthly allowance</th>
          </tr>
        </thead>
        <tbody>
          {status.features.map((f) => (
            <tr key={f.purpose}>
              <td data-label="Feature">{purposeLabels[f.purpose] ?? f.purpose}</td>
              <td data-label="Switch">
                <span className={`badge ${f.on ? 'ok' : 'neutral'}`}>{f.on ? 'On' : 'Off'}</span>
              </td>
              <td data-label="Where it can go">{f.customerSensitive ? 'Australian-hosted only' : 'Default provider'}</td>
              <td data-label="Tokens used">{number.format(f.usedThisMonth)}</td>
              <td data-label="Monthly allowance">
                {f.monthlyTokenBudget > 0 ? number.format(f.monthlyTokenBudget) : 'No limit'}
                {f.monthlyTokenBudget > 0 && (
                  <span className="insights-bar-track insights-budget" aria-hidden="true">
                    <span
                      className={`insights-bar ${f.usedThisMonth >= f.monthlyTokenBudget ? 'bad' : ''}`}
                      style={{ width: `${Math.min(100, (f.usedThisMonth / f.monthlyTokenBudget) * 100)}%` }}
                    />
                  </span>
                )}
              </td>
            </tr>
          ))}
        </tbody>
      </table>

      {usage && (
        <>
          <h3>Calls by feature and provider ({usage.month})</h3>
          {usage.rows.length === 0 ? (
            <p className="muted">No AI calls this month.</p>
          ) : (
            <table className="responsive">
              <thead>
                <tr>
                  <th>Feature</th>
                  <th>Provider</th>
                  <th>Calls</th>
                  <th>Failed or refused</th>
                  <th>Input tokens</th>
                  <th>Output tokens</th>
                </tr>
              </thead>
              <tbody>
                {usage.rows.map((r) => (
                  <tr key={`${r.purpose}|${r.provider}`}>
                    <td data-label="Feature">{purposeLabels[r.purpose] ?? r.purpose}</td>
                    <td data-label="Provider">{r.provider === 'none' ? 'Not sent' : r.provider}</td>
                    <td data-label="Calls">{number.format(r.calls)}</td>
                    <td data-label="Failed or refused">{number.format(r.failed)}</td>
                    <td data-label="Input tokens">{number.format(r.inputTokens)}</td>
                    <td data-label="Output tokens">{number.format(r.outputTokens)}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          )}
          <p className="muted small">
            Only token counts and outcomes are recorded, never what was asked or answered. Total this month:{' '}
            {number.format(usage.totalTokens)} tokens.
          </p>
        </>
      )}
    </section>
  );
}
