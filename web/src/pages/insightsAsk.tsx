import { useState, type FormEvent } from 'react';
import { errorMessage } from '../api';
import { ask, type AskResponse, type InsightsOverview } from './insightsApi';

const toolLabels: Record<string, string> = {
  get_revenue_summary: 'Revenue summary',
  list_trials: 'Trials',
  get_customer: 'Customer record',
  list_open_tickets: 'Open tickets',
  ticket_stats: 'Support numbers',
  list_failed_payments: 'Failed payments',
  get_customer_health: 'Customer health',
  list_at_risk_customers: 'At-risk customers',
};

/** "Ask Kavanii Back Office": a question answered by Claude using fixed, read-only look-ups. */
export function AskView({ overview }: { overview: InsightsOverview }) {
  const [question, setQuestion] = useState('');
  const [busy, setBusy] = useState(false);
  const [result, setResult] = useState<AskResponse | null>(null);
  const [error, setError] = useState<string | null>(null);

  async function submit(text: string) {
    const q = text.trim();
    if (!q || busy) return;
    setBusy(true);
    setError(null);
    setResult(null);
    try {
      setResult(await ask(q));
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  function onSubmit(e: FormEvent) {
    e.preventDefault();
    void submit(question);
  }

  if (!overview.askAvailable) {
    return (
      <div className="notice insights-offline">
        <p>
          <strong>AI isn't connected for this feature.</strong>{' '}
          {overview.aiConnected
            ? 'Questions read customer records, so they can only go to the Australian-hosted AI service (Amazon Bedrock in Sydney), which isn\'t set up yet.'
            : 'An Admin can add an approved AI provider in the server settings.'}
        </p>
        <p className="muted">Customer health, the forecast and follow-ups still work without AI.</p>
      </div>
    );
  }

  return (
    <section aria-labelledby="ask-heading">
      <h2 id="ask-heading" className="visually-hidden">
        Ask a question
      </h2>
      <form onSubmit={onSubmit} className="insights-ask">
        <label htmlFor="insights-question">Ask about customers, trials, support{overview.seesMoney ? ' or revenue' : ''}</label>
        <div className="insights-ask-row">
          <input
            id="insights-question"
            value={question}
            maxLength={500}
            onChange={(e) => setQuestion(e.target.value)}
            placeholder="For example: which trials end this week?"
          />
          <button type="submit" disabled={busy || !question.trim()}>
            {busy ? 'Asking…' : 'Ask'}
          </button>
        </div>
      </form>
      <div className="insights-suggestions" aria-label="Suggested questions">
        {overview.suggestedQuestions.map((q) => (
          <button
            key={q}
            type="button"
            className="secondary"
            disabled={busy}
            onClick={() => {
              setQuestion(q);
              void submit(q);
            }}
          >
            {q}
          </button>
        ))}
      </div>
      <p className="muted small">
        Answers come from the Back Office's own figures through fixed, read-only look-ups. Check anything important
        before acting on it. Questions and answers aren't kept.
      </p>

      {error && (
        <p className="error" role="alert">
          {error}
        </p>
      )}
      {result && !result.connected && <p className="notice">{result.error}</p>}
      {result && result.connected && (
        <div className="card insights-answer" aria-live="polite">
          {result.ok ? (
            <p className="insights-answer-text">{result.answer}</p>
          ) : (
            <p className="error">{result.error ?? 'No answer this time. Try asking another way.'}</p>
          )}
          {result.figures.length > 0 && (
            <>
              <h3>Figures used</h3>
              <table className="responsive">
                <thead>
                  <tr>
                    <th>Figure</th>
                    <th>Value</th>
                    <th>From</th>
                  </tr>
                </thead>
                <tbody>
                  {result.figures.map((f, i) => (
                    <tr key={i}>
                      <td data-label="Figure">{f.label}</td>
                      <td data-label="Value">{f.value}</td>
                      <td data-label="From">
                        <code>{f.tool}</code>
                      </td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </>
          )}
          {result.toolsUsed.length > 0 && (
            <p className="muted small">
              Looked up:{' '}
              {result.toolsUsed
                .map((t) => `${toolLabels[t.name] ?? t.name}${t.ok ? '' : ' (not available)'}`)
                .join(', ')}
            </p>
          )}
        </div>
      )}
    </section>
  );
}
