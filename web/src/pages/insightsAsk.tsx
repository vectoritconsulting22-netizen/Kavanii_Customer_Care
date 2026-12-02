import { useEffect, useRef, useState, type FormEvent } from 'react';
import { errorMessage } from '../api';
import { ask, type AskResponse, type InsightsOverview } from './insightsApi';
import { Icon, SetupCard } from './marketingShared';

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

/** One question and what came back, kept on this screen only (nothing is stored). */
interface Turn {
  id: number;
  question: string;
  result: AskResponse | null;
  error: string | null;
}

/** "Ask Kavanii Back Office": a question answered by Claude using fixed, read-only look-ups. */
export function AskView({ overview }: { overview: InsightsOverview }) {
  const [question, setQuestion] = useState('');
  const [busy, setBusy] = useState(false);
  const [turns, setTurns] = useState<Turn[]>([]);
  const nextId = useRef(1);
  const endRef = useRef<HTMLDivElement>(null);

  useEffect(() => {
    endRef.current?.scrollIntoView?.({ block: 'nearest', behavior: 'smooth' });
  }, [turns]);

  async function submit(text: string) {
    const q = text.trim();
    if (!q || busy) return;
    const id = nextId.current++;
    setBusy(true);
    setQuestion('');
    setTurns((t) => [...t, { id, question: q, result: null, error: null }]);
    try {
      const result = await ask(q);
      setTurns((t) => t.map((x) => (x.id === id ? { ...x, result } : x)));
    } catch (e) {
      const error = errorMessage(e);
      setTurns((t) => t.map((x) => (x.id === id ? { ...x, error } : x)));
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
      <SetupCard
        icon="sparkles"
        title="Ask needs an approved AI service"
        unlocks="Connecting one lets you ask plain-English questions about customers, trials and support, answered from the Back Office's own figures."
        settingsNote={
          <>
            An Admin sets this up in the server settings (<code>Ai:*</code>):
          </>
        }
        settings={[
          { label: 'An approved AI provider', done: overview.aiConnected, code: false },
          {
            label: "The Australian-hosted AI service (Amazon Bedrock in Sydney), because questions read customer records",
            done: false,
            code: false,
          },
        ]}
        stillWorks={
          <>
            Customer health, the forecast and follow-ups still work without AI.{' '}
            <a href="#/insights/health">See customer health</a>
          </>
        }
      >
        <p className="muted small insights-offline">
          {overview.aiConnected
            ? "AI is connected for other features, but questions read customer records, so they can only go to the Australian-hosted service, which isn't set up yet."
            : 'No AI provider is connected yet.'}
        </p>
      </SetupCard>
    );
  }

  const suggestions = (
    <div className="insights-suggestions" role="group" aria-label="Suggested questions">
      {overview.suggestedQuestions.map((q) => (
        <button
          key={q}
          type="button"
          className="insights-chip"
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
  );

  return (
    <section aria-labelledby="ask-heading" className="card insights-chat">
      <h2 id="ask-heading" className="visually-hidden">
        Ask a question
      </h2>
      <div className="insights-log" aria-live="polite">
        {turns.length === 0 ? (
          <div className="insights-welcome">
            <span className="insights-welcome-icon" aria-hidden="true">
              <Icon name="sparkles" size={22} />
            </span>
            <p className="insights-welcome-title">Ask about customers, trials, support{overview.seesMoney ? ' or revenue' : ''}</p>
            <p className="muted small">Try one of these, or type your own question below.</p>
            {suggestions}
          </div>
        ) : (
          turns.map((t) => <TurnView key={t.id} turn={t} />)
        )}
        <div ref={endRef} />
      </div>

      <form onSubmit={onSubmit} className="insights-ask">
        <label htmlFor="insights-question" className="visually-hidden">
          Ask about customers, trials, support{overview.seesMoney ? ' or revenue' : ''}
        </label>
        <div className="insights-ask-row">
          <input
            id="insights-question"
            value={question}
            maxLength={500}
            onChange={(e) => setQuestion(e.target.value)}
            placeholder="For example: which trials end this week?"
            autoComplete="off"
          />
          <button type="submit" className="primary" disabled={busy || !question.trim()}>
            <Icon name="send" size={16} /> {busy ? 'Asking…' : 'Ask'}
          </button>
        </div>
        {turns.length > 0 && suggestions}
        <p className="muted small insights-ask-note">
          Answers come from the Back Office's own figures through fixed, read-only look-ups. Check anything important
          before acting on it. Questions and answers aren't kept.
        </p>
      </form>
    </section>
  );
}

function TurnView({ turn }: { turn: Turn }) {
  const { result, error } = turn;
  return (
    <div className="insights-turn">
      <p className="insights-q">
        <span className="visually-hidden">You asked: </span>
        {turn.question}
      </p>
      {!result && !error && (
        <div className="insights-a insights-thinking" role="status">
          <span className="insights-dots" aria-hidden="true">
            <span />
            <span />
            <span />
          </span>
          Looking that up…
        </div>
      )}
      {error && (
        <p className="error" role="alert">
          {error}
        </p>
      )}
      {result && !result.connected && <p className="notice">{result.error}</p>}
      {result && result.connected && (
        <div className="insights-a">
          <span className="insights-a-label">
            <Icon name="sparkles" size={14} /> Answer
          </span>
          {result.ok ? (
            <p className="insights-answer-text">{result.answer}</p>
          ) : (
            <p className="error">{result.error ?? 'No answer this time. Try asking another way.'}</p>
          )}
          {result.figures.length > 0 && (
            <div className="insights-figures">
              <h3>Figures used</h3>
              <ul>
                {result.figures.map((f, i) => (
                  <li key={i}>
                    <span className="insights-fig-value">{f.value}</span>
                    <span className="insights-fig-label">{f.label}</span>
                    <span className="insights-fig-from">
                      from <code>{f.tool}</code>
                    </span>
                  </li>
                ))}
              </ul>
            </div>
          )}
          {result.toolsUsed.length > 0 && (
            <p className="muted small insights-tools">
              Looked up:{' '}
              {result.toolsUsed.map((t) => (
                <span key={t.name + t.input} className={`badge ${t.ok ? 'neutral' : 'warn'}`}>
                  {toolLabels[t.name] ?? t.name}
                  {t.ok ? '' : ' (not available)'}
                </span>
              ))}
            </p>
          )}
        </div>
      )}
    </div>
  );
}
