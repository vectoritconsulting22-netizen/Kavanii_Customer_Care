import { useEffect, useState } from 'react';
import { errorMessage, formatDay } from '../api';
import { EmptyState, Icon, Skeleton } from './marketingShared';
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
  if (!status) return <Skeleton rows={5} variant="table" label="Loading AI settings…" />;

  return (
    <section aria-labelledby="ai-heading">
      <div className="gx-section-head">
        <div>
          <h2 id="ai-heading">AI settings and usage</h2>
          <p>
            These come from the server configuration (<code>Ai:*</code>) and can't be changed here. Model:{' '}
            <code>{status.model}</code>.
          </p>
        </div>
      </div>
      <p className={`notice ${status.sensitiveProvider ? 'ok' : 'warn'}`}>
        <strong>Australian hosting for customer-sensitive features: </strong>
        {status.sensitiveProvider ? 'On. ' : 'Not set up. '}
        {status.note}
      </p>

      {status.growthProvider && status.growthRoute !== status.growthProvider && (
        <p className="notice warn">
          <strong>Growth AI: </strong>
          {status.growthProvider === 'openai' ? 'OpenAI' : status.growthProvider} isn't set up, so Growth{' '}
          {status.growthRoute ? `uses ${providerLabel(status.growthRoute)} for now` : 'has no AI'}. Add{' '}
          <code>Ai:OpenAI:ApiKey</code> to power campaigns, copy and graphics with OpenAI.
        </p>
      )}

      <div className="card insights-rows-card">
        <h3>Providers</h3>
        <ul className="insights-rows">
          {status.providers.map((p) => (
            <li key={p.name} className="insights-row">
              <span className={`insights-row-icon ${p.configured ? 'ok' : ''}`} aria-hidden="true">
                <Icon name={p.configured ? 'check' : 'plug'} size={16} />
              </span>
              <div className="insights-row-main">
                <p className="insights-row-title">
                  {providerLabel(p.name)} <code className="small">{p.model}</code>
                </p>
                <p className="muted small">
                  {p.location}
                  {status.growthRoute === p.name && ' · powers Growth (campaigns, content and graphics)'}
                  {status.defaultRoute === p.name && ' · used for other features'}
                </p>
              </div>
              <div className="insights-row-badges">
                <span className={`badge ${p.australianHosted ? 'info' : 'neutral'}`}>
                  {p.australianHosted ? 'Australian-hosted' : 'Not Australian-hosted'}
                </span>
                <span className={`badge ${p.configured ? 'ok' : 'neutral'}`}>{p.configured ? 'Connected' : 'Not set up'}</span>
              </div>
            </li>
          ))}
        </ul>
      </div>

      <div className="card insights-rows-card">
        <h3>Features this month (from {formatDay(status.monthStartUtc)})</h3>
        <ul className="insights-rows">
          {status.features.map((f) => {
            const over = f.monthlyTokenBudget > 0 && f.usedThisMonth >= f.monthlyTokenBudget;
            return (
              <li key={f.purpose} className="insights-row">
                <span className={`insights-row-icon ${f.on ? 'ok' : ''}`} aria-hidden="true">
                  <Icon name={f.on ? 'check' : 'x'} size={16} />
                </span>
                <div className="insights-row-main">
                  <p className="insights-row-title">{purposeLabels[f.purpose] ?? f.purpose}</p>
                  <p className="muted small">{f.customerSensitive ? 'Australian-hosted only' : 'Default provider'}</p>
                </div>
                <div className="insights-row-usage">
                  <span className="small">
                    {number.format(f.usedThisMonth)} tokens used
                    <span className="muted">
                      {f.monthlyTokenBudget > 0 ? ` of ${number.format(f.monthlyTokenBudget)}` : ' · no limit'}
                    </span>
                  </span>
                  {f.monthlyTokenBudget > 0 && (
                    <span className="insights-bar-track insights-budget" aria-hidden="true">
                      <span
                        className={`insights-bar ${over ? 'bad' : ''}`}
                        style={{ width: `${Math.min(100, (f.usedThisMonth / f.monthlyTokenBudget) * 100)}%` }}
                      />
                    </span>
                  )}
                </div>
                <div className="insights-row-badges">
                  {over && <span className="badge bad">Allowance used</span>}
                  <span className={`badge ${f.on ? 'ok' : 'neutral'}`}>{f.on ? 'On' : 'Off'}</span>
                </div>
              </li>
            );
          })}
        </ul>
      </div>

      {usage && (
        <>
          <h3>Calls by feature and provider ({usage.month})</h3>
          {usage.rows.length === 0 ? (
            <EmptyState icon="chart" title="No AI calls this month" />
          ) : (
            <table className="responsive card">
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

function providerLabel(name: string): string {
  return name === 'bedrock' ? 'Amazon Bedrock' : name === 'openai' ? 'OpenAI' : 'Claude API';
}
