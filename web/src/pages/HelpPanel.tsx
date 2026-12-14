// Back Office Help: a panel on the right that knows the screen you're on. It shows that screen's help, searches the
// guide as you type, and "Ask help" answers from the guide (AI, Australian-hosted). Opened by the top bar's Help button
// or "?" anywhere outside a field. Admins (AI admin) also see the questions the guide didn't answer.
import { Fragment, useEffect, useMemo, useRef, useState, type FormEvent, type ReactNode } from 'react';
import { errorMessage, formatDate } from '../api';
import {
  askHelp,
  currentRoute,
  loadHelpCatalogue,
  loadHelpGaps,
  rateHelpAnswer,
  screenFor,
  searchHelp,
  searchTerms,
  type HelpAnswer,
  type HelpCatalogue,
  type HelpGaps,
  type HelpGuide,
} from './helpApi';
import { Icon } from './shellIcons';
import './help.css';

/** "Select **Approve**" with the bold parts bold. Nothing else is interpreted. */
function Rich({ text }: { text: string }) {
  const parts = text.split(/\*\*(.+?)\*\*/g);
  return (
    <>
      {parts.map((p, i) => (i % 2 === 1 ? <strong key={i}>{p}</strong> : <Fragment key={i}>{p}</Fragment>))}
    </>
  );
}

function NeedsAccess({ needs }: { needs: string[] }) {
  if (needs.length === 0) return null;
  return (
    <p className="help-needs">
      <Icon name="lock" size={14} /> You need{' '}
      {needs.map((n, i) => (
        <Fragment key={n}>
          {i > 0 && (i === needs.length - 1 ? ' or ' : ', ')}
          <strong>{n}</strong>
        </Fragment>
      ))}{' '}
      access for this. An Admin or Platform owner can give it.
    </p>
  );
}

type View = { kind: 'home' } | { kind: 'guide'; key: string } | { kind: 'gaps' };

export function HelpPanel({ open, onClose }: { open: boolean; onClose: () => void }) {
  const [catalogue, setCatalogue] = useState<HelpCatalogue | null>(null);
  const [loadError, setLoadError] = useState('');
  const [route, setRoute] = useState(currentRoute());
  const [query, setQuery] = useState('');
  const [view, setView] = useState<View>({ kind: 'home' });
  const [answer, setAnswer] = useState<HelpAnswer | null>(null);
  const [asked, setAsked] = useState('');
  const [asking, setAsking] = useState(false);
  const [askError, setAskError] = useState('');
  const input = useRef<HTMLInputElement>(null);
  const panel = useRef<HTMLElement>(null);

  useEffect(() => {
    if (!open || catalogue) return;
    loadHelpCatalogue()
      .then((c) => {
        setCatalogue(c);
        setLoadError('');
      })
      .catch((e) => setLoadError(errorMessage(e)));
  }, [open, catalogue]);

  // Follow the page: a new screen shows its own help (unless a guide or answer is open).
  useEffect(() => {
    const onHash = () => setRoute(currentRoute());
    window.addEventListener('hashchange', onHash);
    return () => window.removeEventListener('hashchange', onHash);
  }, []);

  useEffect(() => {
    if (open) window.setTimeout(() => input.current?.focus(), 30);
  }, [open]);

  useEffect(() => {
    if (!open) return;
    const onKey = (e: KeyboardEvent) => {
      if (e.key === 'Escape') onClose();
    };
    window.addEventListener('keydown', onKey);
    return () => window.removeEventListener('keydown', onKey);
  }, [open, onClose]);

  const screen = catalogue ? screenFor(catalogue, route) : null;
  const guideByKey = useMemo(() => new Map(catalogue?.guides.map((g) => [g.key, g]) ?? []), [catalogue]);
  const term = query.trim();
  const results = useMemo(() => (catalogue && term ? searchHelp(catalogue, term) : []), [catalogue, term]);
  const termHits = useMemo(() => (catalogue && term ? searchTerms(catalogue, term) : []), [catalogue, term]);

  if (!open) return null;

  const openGuide = (key: string) => {
    setView({ kind: 'guide', key });
    panel.current?.querySelector('.help-body')?.scrollTo(0, 0);
  };

  const ask = async (e?: FormEvent) => {
    e?.preventDefault();
    const q = query.trim();
    if (!q || asking) return;
    setAsking(true);
    setAskError('');
    setAnswer(null);
    setAsked(q);
    setView({ kind: 'home' });
    try {
      setAnswer(await askHelp(q, route));
    } catch (err) {
      setAskError(errorMessage(err));
    } finally {
      setAsking(false);
    }
  };

  const clear = () => {
    setQuery('');
    setAnswer(null);
    setAsked('');
    setAskError('');
    input.current?.focus();
  };

  const guideRow = (g: HelpGuide, showArea = false) => (
    <li key={g.key}>
      <button type="button" className="help-guide-row" onClick={() => openGuide(g.key)}>
        <span className="help-guide-title">{g.title}</span>
        <span className="help-guide-sub">
          {showArea ? `${g.area} · ` : ''}
          {g.summary}
        </span>
        {!g.canDo && (
          <span className="help-lock" title="You don't have the access this needs">
            <Icon name="lock" size={12} />
          </span>
        )}
      </button>
    </li>
  );

  let body: ReactNode;
  if (loadError) {
    body = <p className="help-error">Help couldn't load: {loadError}</p>;
  } else if (!catalogue) {
    body = <p className="muted">Loading help…</p>;
  } else if (view.kind === 'guide') {
    const g = guideByKey.get(view.key);
    body = g ? (
      <GuideView
        guide={g}
        catalogue={catalogue}
        onBack={() => setView({ kind: 'home' })}
        onOpen={openGuide}
        onNavigate={onClose}
      />
    ) : (
      <p className="muted">That guide isn't there any more.</p>
    );
  } else if (view.kind === 'gaps') {
    body = <GapsView onBack={() => setView({ kind: 'home' })} />;
  } else if (asked || asking || askError) {
    body = (
      <AnswerView
        question={asked}
        answer={answer}
        asking={asking}
        error={askError}
        catalogue={catalogue}
        onOpen={openGuide}
        onClear={clear}
        onNavigate={onClose}
      />
    );
  } else if (term) {
    body = (
      <section aria-label="Search results">
        {termHits.map((t) => (
          <div key={t.term} className="help-term-card">
            <strong>{t.term}</strong> <Rich text={t.meaning} />
          </div>
        ))}
        {results.length > 0 ? (
          <ul className="help-guides">{results.map((g) => guideRow(g, true))}</ul>
        ) : (
          termHits.length === 0 && <p className="muted">No guide matches that yet.</p>
        )}
        <div className="help-ask-hint">
          {catalogue.askAvailable ? (
            <>
              Not what you need?{' '}
              <button type="button" className="link" onClick={() => void ask()}>
                Ask help: “{term}”
              </button>
            </>
          ) : (
            <span className="muted small">{catalogue.askOffReason}</span>
          )}
        </div>
      </section>
    );
  } else {
    const screenGuides = (screen?.guides ?? []).map((k) => guideByKey.get(k)).filter((g): g is HelpGuide => !!g);
    const starters = catalogue.guides.filter((g) => g.starter && g.canDo && g.canOpen).slice(0, 8);
    const screenTerms = screen
      ? catalogue.terms.filter((t) => t.screen && (t.screen === screen.route || t.screen.startsWith(screen.route + '/')))
      : [];
    body = (
      <>
        {screen ? (
          <section className="help-section" aria-labelledby="help-here">
            <h3 id="help-here">On this screen: {screen.label}</h3>
            <p>{screen.purpose}</p>
            {!screen.canOpen && <NeedsAccess needs={screen.needs} />}
            {screenGuides.length > 0 && <ul className="help-guides">{screenGuides.map((g) => guideRow(g))}</ul>}
          </section>
        ) : (
          <section className="help-section">
            <h3>On this screen</h3>
            <p className="muted">There's no guide for this screen yet. Search or ask below.</p>
          </section>
        )}
        {screenTerms.length > 0 && (
          <section className="help-section" aria-labelledby="help-terms">
            <h3 id="help-terms">Words on this screen</h3>
            <dl className="help-terms">
              {screenTerms.map((t) => (
                <div key={t.term}>
                  <dt>{t.term}</dt>
                  <dd>
                    <Rich text={t.meaning} />
                  </dd>
                </div>
              ))}
            </dl>
          </section>
        )}
        {starters.length > 0 && (
          <section className="help-section" aria-labelledby="help-role">
            <h3 id="help-role">For your role</h3>
            <ul className="help-guides">{starters.map((g) => guideRow(g, true))}</ul>
          </section>
        )}
        <section className="help-section help-elsewhere">
          <h3>Other help</h3>
          <ul>
            {catalogue.seesKnowledge && (
              <li>
                <a href="#/knowledge" onClick={onClose}>
                  Knowledge base
                </a>{' '}
                <span className="muted small">for how the Kavanii practice app works</span>
              </li>
            )}
            <li>
              <a href="#/insights" onClick={onClose}>
                Ask &amp; insights
              </a>{' '}
              <span className="muted small">for live figures, such as MRR or trials this month</span>
            </li>
            {catalogue.seesGaps && (
              <li>
                <button type="button" className="link" onClick={() => setView({ kind: 'gaps' })}>
                  Help gaps
                </button>{' '}
                <span className="muted small">questions the guide didn't answer</span>
              </li>
            )}
          </ul>
        </section>
      </>
    );
  }

  return (
    <>
      <div className="help-scrim" onClick={onClose} aria-hidden="true" />
      <aside className="help-panel" role="dialog" aria-modal="false" aria-labelledby="help-title" ref={panel}>
        <header className="help-head">
          <h2 id="help-title">
            <Icon name="help" size={18} /> Help
          </h2>
          <button type="button" className="help-close" aria-label="Close help" onClick={onClose}>
            <Icon name="close" size={18} />
          </button>
        </header>
        <form className="help-search" onSubmit={ask} role="search">
          <Icon name="search" size={16} />
          <input
            ref={input}
            type="search"
            value={query}
            placeholder="How do I…?"
            aria-label="Search help or ask a question"
            maxLength={500}
            onChange={(e) => {
              setQuery(e.target.value);
              if (asked) {
                setAsked('');
                setAnswer(null);
                setAskError('');
              }
              if (view.kind !== 'home') setView({ kind: 'home' });
            }}
          />
          <button
            type="submit"
            className="primary"
            disabled={!term || asking || !catalogue?.askAvailable}
            title={catalogue?.askAvailable ? 'Ask help (answers from the guide)' : (catalogue?.askOffReason ?? '')}
          >
            {asking ? 'Asking…' : 'Ask'}
          </button>
        </form>
        <div className="help-body">{body}</div>
        <footer className="help-foot muted small">
          Press <kbd>?</kbd> to open help anywhere · <kbd>Esc</kbd> to close
        </footer>
      </aside>
    </>
  );
}

function GuideView({
  guide,
  catalogue,
  onBack,
  onOpen,
  onNavigate,
}: {
  guide: HelpGuide;
  catalogue: HelpCatalogue;
  onBack: () => void;
  onOpen: (key: string) => void;
  onNavigate: () => void;
}) {
  const screen = catalogue.screens.find((s) => s.route === guide.screen);
  const related = guide.related
    .map((k) => catalogue.guides.find((g) => g.key === k))
    .filter((g): g is HelpGuide => !!g);
  return (
    <article className="help-guide">
      <button type="button" className="link help-back" onClick={onBack}>
        ← Back
      </button>
      <h3>{guide.title}</h3>
      <p className="muted small">
        {guide.area}
        {screen ? ` · ${screen.label}` : ''}
      </p>
      {guide.summary && (
        <p>
          <Rich text={guide.summary} />
        </p>
      )}
      {!guide.canDo && <NeedsAccess needs={guide.needs} />}
      {guide.steps.length > 0 && (
        <ol className="help-steps">
          {guide.steps.map((s, i) => (
            <li key={i}>
              <Rich text={s} />
            </li>
          ))}
        </ol>
      )}
      {guide.tips.map((t, i) => (
        <p key={i} className="help-tip">
          <strong>Tip:</strong> <Rich text={t} />
        </p>
      ))}
      {guide.faqs.length > 0 && (
        <div className="help-faqs">
          {guide.faqs.map((f, i) => (
            <details key={i}>
              <summary>{f.q}</summary>
              <p>
                <Rich text={f.a} />
              </p>
            </details>
          ))}
        </div>
      )}
      {screen && guide.canOpen && (
        <p>
          <a className="help-open" href={`#/${screen.route}`} onClick={onNavigate}>
            Open {screen.label} →
          </a>
        </p>
      )}
      {related.length > 0 && (
        <>
          <h4>Related</h4>
          <ul className="help-related">
            {related.map((g) => (
              <li key={g.key}>
                <button type="button" className="link" onClick={() => onOpen(g.key)}>
                  {g.title}
                </button>
              </li>
            ))}
          </ul>
        </>
      )}
    </article>
  );
}

function AnswerView({
  question,
  answer,
  asking,
  error,
  catalogue,
  onOpen,
  onClear,
  onNavigate,
}: {
  question: string;
  answer: HelpAnswer | null;
  asking: boolean;
  error: string;
  catalogue: HelpCatalogue;
  onOpen: (key: string) => void;
  onClear: () => void;
  onNavigate: () => void;
}) {
  const [rated, setRated] = useState<boolean | null>(null);
  const [note, setNote] = useState('');
  const [noteSent, setNoteSent] = useState(false);
  useEffect(() => {
    setRated(null);
    setNote('');
    setNoteSent(false);
  }, [answer]);

  const sources = (answer?.sources ?? [])
    .map((k) => catalogue.guides.find((g) => g.key === k))
    .filter((g): g is HelpGuide => !!g);

  const rate = (helpful: boolean, withNote?: string) => {
    if (!answer?.id) return;
    setRated(helpful);
    void rateHelpAnswer(answer.id, helpful, withNote).catch(() => undefined);
  };

  return (
    <section className="help-answer" aria-live="polite">
      <p className="help-asked">
        <span className="muted small">You asked</span>
        <br />“{question}”
      </p>
      {asking && <p className="muted">Looking through the guide…</p>}
      {error && <p className="help-error">{error}</p>}
      {answer && (
        <>
          {answer.outcome === 'answered' || answer.outcome === 'not-available' ? (
            <div className="help-answer-card">
              {answer.answer && (
                <p>
                  <Rich text={answer.answer} />
                </p>
              )}
              {answer.steps.length > 0 && (
                <ol className="help-steps">
                  {answer.steps.map((s, i) => (
                    <li key={i}>
                      <Rich text={s} />
                    </li>
                  ))}
                </ol>
              )}
              {answer.note && (
                <p className="help-tip">
                  <Rich text={answer.note} />
                </p>
              )}
            </div>
          ) : (
            <p className="help-not-covered">
              {answer.error
                ? answer.error
                : answer.outcome === 'not-covered'
                  ? "The guide doesn't cover that yet, so Help won't guess. It's been noted so a guide can be written."
                  : 'Here are the closest guides.'}
            </p>
          )}
          {answer.links.length > 0 && (
            <p className="help-links">
              {answer.links.map((l) => (
                <a key={l.href} className="help-open" href={l.href} onClick={onNavigate}>
                  Open {l.label} →
                </a>
              ))}
            </p>
          )}
          {sources.length > 0 && (
            <>
              <h4>{answer.outcome === 'answered' ? 'From the guide' : 'Closest guides'}</h4>
              <ul className="help-related">
                {sources.map((g) => (
                  <li key={g.key}>
                    <button type="button" className="link" onClick={() => onOpen(g.key)}>
                      {g.title}
                    </button>
                  </li>
                ))}
              </ul>
            </>
          )}
          {answer.elsewhere.length > 0 && (
            <>
              <h4>Also try</h4>
              <ul className="help-related">
                {answer.elsewhere.map((l) => (
                  <li key={l.href}>
                    <a href={l.href} onClick={onNavigate}>
                      {l.label}
                    </a>
                  </li>
                ))}
              </ul>
            </>
          )}
          {answer.id && answer.outcome !== 'not-covered' && (
            <div className="help-rate">
              {rated === null ? (
                <>
                  <span className="muted small">Did this help?</span>
                  <button type="button" className="secondary" onClick={() => rate(true)} aria-label="Yes, this helped">
                    👍
                  </button>
                  <button type="button" className="secondary" onClick={() => rate(false)} aria-label="No, it didn't help">
                    👎
                  </button>
                </>
              ) : rated ? (
                <span className="muted small">Thanks.</span>
              ) : noteSent ? (
                <span className="muted small">Thanks. It's been passed on so the guide can be fixed.</span>
              ) : (
                <form
                  className="help-note"
                  onSubmit={(e) => {
                    e.preventDefault();
                    rate(false, note);
                    setNoteSent(true);
                  }}
                >
                  <label className="muted small" htmlFor="help-note">
                    What was wrong or missing? (optional)
                  </label>
                  <input id="help-note" value={note} maxLength={500} onChange={(e) => setNote(e.target.value)} />
                  <button type="submit" className="secondary">
                    Send
                  </button>
                </form>
              )}
            </div>
          )}
        </>
      )}
      <button type="button" className="link" onClick={onClear}>
        Clear and ask something else
      </button>
    </section>
  );
}

function GapsView({ onBack }: { onBack: () => void }) {
  const [gaps, setGaps] = useState<HelpGaps | null>(null);
  const [error, setError] = useState('');
  useEffect(() => {
    loadHelpGaps()
      .then(setGaps)
      .catch((e) => setError(errorMessage(e)));
  }, []);
  return (
    <section className="help-gaps">
      <button type="button" className="link help-back" onClick={onBack}>
        ← Back
      </button>
      <h3>Help gaps</h3>
      <p className="muted small">
        Questions from the last 90 days that the guide didn't answer, or that someone marked 👎. Questions are stored
        with personal details removed. Add or fix the guide in Help/Catalogue to close a gap.
      </p>
      {error && <p className="help-error">{error}</p>}
      {!gaps && !error && <p className="muted">Loading…</p>}
      {gaps && (
        <>
          <p className="help-gap-stats">
            <span>
              <strong>{gaps.asked}</strong> asked
            </span>
            <span>
              <strong>{gaps.answered}</strong> answered
            </span>
            <span>
              <strong>{gaps.notCovered}</strong> not covered
            </span>
            <span>
              <strong>{gaps.helpful}</strong> 👍 · <strong>{gaps.notHelpful}</strong> 👎
            </span>
          </p>
          {gaps.groups.length === 0 && <p className="muted">No gaps. Every question was answered.</p>}
          {gaps.groups.map((g) => (
            <details key={g.screen ?? 'none'} open={gaps.groups.length <= 3}>
              <summary>
                {g.label} <span className="badge neutral">{g.count}</span>
              </summary>
              <ul className="help-gap-list">
                {g.items.map((q) => (
                  <li key={q.id}>
                    <span>“{q.question}”</span>
                    <span className="muted small">
                      {formatDate(q.createdUtc)} ·{' '}
                      {q.rating === -1 ? `👎${q.feedbackNote ? `: ${q.feedbackNote}` : ''}` : 'not covered'}
                    </span>
                  </li>
                ))}
              </ul>
            </details>
          ))}
        </>
      )}
    </section>
  );
}
