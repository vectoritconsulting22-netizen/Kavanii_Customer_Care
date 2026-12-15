// Competitors, SEO (Search Console and tracked keywords), GA4, Google Ads and AI search visibility.
import { useRef, useState, type FormEvent } from 'react';
import './marketingVisibility.css';
import { GoogleAiPanel } from './visibilityGoogle';
import { errorMessage, formatDate, formatDay } from '../api';
import { Markdown } from './knowledgeMarkdown';
import {
  addCheck,
  addKeyword,
  addPrompt,
  competitorBrief,
  createCompetitor,
  deleteCompetitor,
  deleteKeyword,
  formatAud,
  formatNumber,
  formatPercent,
  getAds,
  getAnalytics,
  getCompetitors,
  getKeywords,
  getSearchConsole,
  getVisibility,
  isNotConnected,
  togglePrompt,
  updateCompetitor,
  visibilitySuggest,
  type Competitor,
  type CompetitorInput,
  type Connections,
  type TrackedKeyword,
  type VisibilityPrompt,
} from './marketingApi';
import { Bars, blank, ConfirmButton, ConnectedNote, EmptyState, ErrorText, Icon, NotConnected, Skeleton, useLoad } from './marketingShared';

// ---------- Competitors ----------

/** How long since a competitor was last looked at, as a badge. */
function freshness(lastReviewedUtc: string | null): {
  tone: string;
  text: string;
} {
  if (!lastReviewedUtc) return { tone: 'warn', text: 'Never reviewed' };
  const days = Math.floor((Date.now() - Date.parse(lastReviewedUtc)) / 86_400_000);
  if (days > 90)
    return {
      tone: 'warn',
      text: `Review due (${Math.floor(days / 30)} months)`,
    };
  if (days === 0) return { tone: 'ok', text: 'Reviewed today' };
  return {
    tone: 'ok',
    text: `Reviewed ${days} day${days === 1 ? '' : 's'} ago`,
  };
}

function hostOf(url: string | null): string | null {
  if (!url) return null;
  try {
    return new URL(url.includes('://') ? url : `https://${url}`).host.replace(/^www\./, '');
  } catch {
    return url;
  }
}

function tags(text: string | null): string[] {
  return (text ?? '')
    .split(/[,;\n]/)
    .map((t) => t.trim())
    .filter(Boolean);
}

export function CompetitorsTab({ conn, manage }: { conn: Connections; manage: boolean }) {
  const list = useLoad(() => getCompetitors().then((r) => r.items), []);
  const [editing, setEditing] = useState<Competitor | 'new' | null>(null);
  const [open, setOpen] = useState<string | null>(null);
  const [view, setView] = useState<'cards' | 'compare'>('cards');
  const [find, setFind] = useState('');

  const q = find.trim().toLowerCase();
  const items = (list.data ?? []).filter(
    (c) =>
      !q ||
      [c.name, c.website, c.segments, c.pricingNotes, c.strengths, c.weaknesses].some((v) =>
        v?.toLowerCase().includes(q),
      ),
  );
  const due = (list.data ?? []).filter((c) => freshness(c.lastReviewedUtc).tone === 'warn').length;

  return (
    <section aria-labelledby="mkt-comp" className="comp">
      <div className="gx-section-head">
        <div>
          <h2 id="mkt-comp">Competitors</h2>
          <p>
            What you know about the products practices compare Kavanii with. Researched by hand: the AI brief only
            summarises text you paste in, and the Back Office never browses competitor sites.
          </p>
        </div>
        {manage && !!list.data?.length && (
          <button type="button" className="primary" onClick={() => setEditing('new')}>
            Add competitor
          </button>
        )}
      </div>
      {editing && (
        <CompetitorForm
          competitor={editing === 'new' ? null : editing}
          onDone={() => {
            setEditing(null);
            list.reload();
          }}
        />
      )}
      <ErrorText error={list.error} />
      {!list.data && !list.error && <Skeleton rows={3} variant="cards" label="Loading competitors…" />}
      {list.data?.length === 0 && !editing && (
        <EmptyState
          icon="chart"
          title="No competitors yet"
          text="Add the products practices compare us with: their pricing, strengths and weaknesses."
          action={
            manage && (
              <button type="button" className="primary" onClick={() => setEditing('new')}>
                Add your first competitor
              </button>
            )
          }
        />
      )}
      {list.data && list.data.length > 0 && (
        <>
          <div className="comp-toolbar">
            <div className="comp-search">
              <label htmlFor="comp-find" className="visually-hidden">
                Search competitors
              </label>
              <Icon name="search" size={16} />
              <input
                id="comp-find"
                type="search"
                placeholder="Search names, segments, notes"
                value={find}
                onChange={(e) => setFind(e.target.value)}
              />
            </div>
            <div className="comp-view" role="group" aria-label="View">
              <button type="button" aria-pressed={view === 'cards'} onClick={() => setView('cards')}>
                Cards
              </button>
              <button type="button" aria-pressed={view === 'compare'} onClick={() => setView('compare')}>
                Compare side by side
              </button>
            </div>
            <span className="small muted">
              {list.data.length} competitor{list.data.length === 1 ? '' : 's'}
              {due > 0 ? ` · ${due} due for review` : ''}
            </span>
          </div>
          {items.length === 0 && <EmptyState icon="search" title="No competitors match" text="Try another word." />}
          {view === 'cards' ? (
            <div className="comp-grid">
              {items.map((c) => {
                const f = freshness(c.lastReviewedUtc);
                const isOpen = open === c.id;
                return (
                  <article key={c.id} className={`card comp-card${isOpen ? ' open' : ''}`}>
                    <div className="comp-card-head">
                      <span className="comp-avatar" aria-hidden="true">
                        {c.name.trim().charAt(0).toUpperCase()}
                      </span>
                      <div className="comp-card-title">
                        <h3>{c.name}</h3>
                        {c.website ? (
                          <a
                            className="small"
                            href={c.website.includes('://') ? c.website : `https://${c.website}`}
                            target="_blank"
                            rel="noreferrer noopener"
                          >
                            {hostOf(c.website)} <span aria-hidden="true">↗</span>
                          </a>
                        ) : (
                          <span className="small muted">No website noted</span>
                        )}
                      </div>
                      <span className={`badge ${f.tone}`}>{f.text}</span>
                    </div>
                    {tags(c.segments).length > 0 && (
                      <ul className="comp-tags" aria-label="Segments">
                        {tags(c.segments).map((t) => (
                          <li key={t}>{t}</li>
                        ))}
                      </ul>
                    )}
                    {!isOpen && (
                      <dl className="comp-peek">
                        <div>
                          <dt>Pricing</dt>
                          <dd>{blank(c.pricingNotes, 'Not noted')}</dd>
                        </div>
                        <div>
                          <dt>Strengths</dt>
                          <dd>{blank(c.strengths, 'Not noted')}</dd>
                        </div>
                      </dl>
                    )}
                    <div className="row">
                      <button
                        type="button"
                        className="secondary"
                        aria-expanded={isOpen}
                        onClick={() => setOpen(isOpen ? null : c.id)}
                      >
                        {isOpen ? 'Close' : 'Open'}
                      </button>
                      {manage && (
                        <button type="button" className="secondary" onClick={() => setEditing(c)}>
                          <Icon name="edit" size={16} /> Edit
                        </button>
                      )}
                      {c.researchBrief && <span className="badge info">AI brief</span>}
                    </div>
                    {isOpen && <CompetitorDetail c={c} conn={conn} manage={manage} onChanged={list.reload} />}
                  </article>
                );
              })}
            </div>
          ) : (
            items.length > 0 && (
              <div className="card comp-compare">
                <table>
                  <thead>
                    <tr>
                      <th scope="col">
                        <span className="visually-hidden">Detail</span>
                      </th>
                      {items.map((c) => (
                        <th key={c.id} scope="col">
                          {c.name}
                        </th>
                      ))}
                    </tr>
                  </thead>
                  <tbody>
                    {(
                      [
                        ['Segments', (c: Competitor) => blank(c.segments)],
                        ['Pricing', (c: Competitor) => blank(c.pricingNotes)],
                        ['Strengths', (c: Competitor) => blank(c.strengths)],
                        ['Weaknesses', (c: Competitor) => blank(c.weaknesses)],
                        ['Last reviewed', (c: Competitor) => freshness(c.lastReviewedUtc).text],
                      ] as const
                    ).map(([label, value]) => (
                      <tr key={label}>
                        <th scope="row">{label}</th>
                        {items.map((c) => (
                          <td key={c.id} className="mkt-pre">
                            {value(c)}
                          </td>
                        ))}
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            )
          )}
        </>
      )}
    </section>
  );
}

function CompetitorDetail({ c, conn, manage, onChanged }: { c: Competitor; conn: Connections; manage: boolean; onChanged: () => void }) {
  const [paste, setPaste] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  async function brief(e: FormEvent) {
    e.preventDefault();
    setBusy(true);
    setError(null);
    try {
      await competitorBrief(c.id, paste);
      setPaste('');
      onChanged();
    } catch (err) {
      setError(errorMessage(err));
    } finally {
      setBusy(false);
    }
  }

  return (
    <>
      <dl className="facts">
        <dt>Pricing</dt>
        <dd className="mkt-pre">{blank(c.pricingNotes)}</dd>
        <dt>Strengths</dt>
        <dd className="mkt-pre">{blank(c.strengths)}</dd>
        <dt>Weaknesses</dt>
        <dd className="mkt-pre">{blank(c.weaknesses)}</dd>
        <dt>Sources</dt>
        <dd className="mkt-pre break">{blank(c.sourceLinks)}</dd>
      </dl>
      {c.researchBrief && (
        <div className="kb-ai-card mkt-ai">
          <h4>Research brief ({formatDate(c.briefUtc)})</h4>
          <Markdown source={c.researchBrief} />
          <span className="muted small">AI summary of pasted text. Check it against the sources.</span>
        </div>
      )}
      {manage && (
        <form onSubmit={brief}>
          <div className="field">
            <label htmlFor={`paste-${c.id}`}>Paste text to summarise (their pricing page, your notes)</label>
            <textarea id={`paste-${c.id}`} rows={5} maxLength={30000} required value={paste} onChange={(e) => setPaste(e.target.value)} />
          </div>
          <ErrorText error={error} />
          <div className="row">
            <button type="submit" className="secondary" disabled={busy || !conn.ai.connected}>
              Write AI research brief
            </button>
            {!conn.ai.connected && <span className="muted small">{conn.ai.message}</span>}
            <ConfirmButton
              className="danger"
              tone="bad"
              label="Remove"
              question={`Remove ${c.name}?`}
              confirmLabel="Yes, remove"
              onConfirm={async () => {
                try {
                  await deleteCompetitor(c.id);
                  onChanged();
                } catch (err) {
                  setError(errorMessage(err));
                }
              }}
            />
          </div>
        </form>
      )}
    </>
  );
}

function CompetitorForm({ competitor, onDone }: { competitor: Competitor | null; onDone: () => void }) {
  const [form, setForm] = useState<CompetitorInput>({
    name: competitor?.name ?? '',
    website: competitor?.website ?? '',
    segments: competitor?.segments ?? '',
    pricingNotes: competitor?.pricingNotes ?? '',
    strengths: competitor?.strengths ?? '',
    weaknesses: competitor?.weaknesses ?? '',
    sourceLinks: competitor?.sourceLinks ?? '',
    markReviewed: true,
  });
  const [error, setError] = useState<string | null>(null);
  const area = (k: keyof CompetitorInput, label: string) => (
    <div className="field">
      <label htmlFor={`comp-${k}`}>{label}</label>
      <textarea id={`comp-${k}`} rows={3} maxLength={4000} value={(form[k] as string) ?? ''} onChange={(e) => setForm({ ...form, [k]: e.target.value })} />
    </div>
  );
  async function submit(e: FormEvent) {
    e.preventDefault();
    try {
      if (competitor) await updateCompetitor(competitor.id, form);
      else await createCompetitor(form);
      onDone();
    } catch (err) {
      setError(errorMessage(err));
    }
  }
  return (
    <form className="card grid-form comp-form" onSubmit={submit} aria-labelledby="comp-form-title">
      <h3 id="comp-form-title">{competitor ? `Edit ${competitor.name}` : 'Add a competitor'}</h3>
      <div className="field">
        <label htmlFor="comp-name">Name</label>
        <input id="comp-name" required value={form.name} onChange={(e) => setForm({ ...form, name: e.target.value })} />
      </div>
      <div className="field">
        <label htmlFor="comp-website">Website</label>
        <input id="comp-website" value={form.website ?? ''} onChange={(e) => setForm({ ...form, website: e.target.value })} />
      </div>
      <div className="field">
        <label htmlFor="comp-segments">Segments</label>
        <input id="comp-segments" value={form.segments ?? ''} onChange={(e) => setForm({ ...form, segments: e.target.value })} placeholder="physio, multi-site" />
      </div>
      {area('pricingNotes', 'Pricing notes')}
      {area('strengths', 'Strengths')}
      {area('weaknesses', 'Weaknesses')}
      {area('sourceLinks', 'Source links (one per line)')}
      <label className="field checkbox">
        <input type="checkbox" checked={!!form.markReviewed} onChange={(e) => setForm({ ...form, markReviewed: e.target.checked })} /> Mark as
        reviewed today
      </label>
      <ErrorText error={error} />
      <div className="row">
        <button type="submit" className="primary">
          Save
        </button>
        <button type="button" className="secondary" onClick={onDone}>
          Cancel
        </button>
      </div>
    </form>
  );
}

// ---------- SEO ----------

export function SeoTab({ conn, manage }: { conn: Connections; manage: boolean }) {
  const [days, setDays] = useState(28);
  const [dimension, setDimension] = useState<'query' | 'page'>('query');
  const report = useLoad(
    () => (conn.searchConsole.connected ? getSearchConsole(days, dimension) : Promise.resolve(null)),
    [days, dimension, conn.searchConsole.connected],
  );

  return (
    <section aria-labelledby="mkt-seo">
      <div className="gx-section-head">
        <div>
          <h2 id="mkt-seo">Search Console</h2>
          <p>How kavanii.com.au shows up in Google search, and the keywords we track.</p>
        </div>
      </div>
      {conn.searchConsole.connected ? (
        <>
          <ConnectedNote status={conn.searchConsole} />
          <div className="row filters">
            <div className="field inline">
              <label htmlFor="sc-days">Period</label>
              <select id="sc-days" value={days} onChange={(e) => setDays(Number(e.target.value))}>
                <option value={28}>28 days</option>
                <option value={90}>90 days</option>
              </select>
            </div>
            <div className="field inline">
              <label htmlFor="sc-dim">By</label>
              <select id="sc-dim" value={dimension} onChange={(e) => setDimension(e.target.value as 'query' | 'page')}>
                <option value="query">Search query</option>
                <option value="page">Page</option>
              </select>
            </div>
          </div>
          <ErrorText error={report.error} />
          {report.data && (
            <>
              <ul className="stats">
                <li className="stat">
                  <span className="stat-label">Clicks</span>
                  <span className="stat-value">{formatNumber(report.data.totals.clicks)}</span>
                </li>
                <li className="stat">
                  <span className="stat-label">Impressions</span>
                  <span className="stat-value">{formatNumber(report.data.totals.impressions)}</span>
                </li>
                <li className="stat">
                  <span className="stat-label">Click-through rate</span>
                  <span className="stat-value">{formatPercent(report.data.totals.ctr)}</span>
                </li>
              </ul>
              <p className="muted small">
                {formatDay(report.data.startDate)} to {formatDay(report.data.endDate)} (Search Console data is about 3 days behind).
              </p>
              <div className="mkt-two">
                <div className="card">
                  <h3>Top movers up</h3>
                  <Movers rows={report.data.moversUp} />
                </div>
                <div className="card">
                  <h3>Top movers down</h3>
                  <Movers rows={report.data.moversDown} />
                </div>
              </div>
              <div className="card">
                <h3>Clicks by {dimension === 'query' ? 'query' : 'page'}</h3>
                <table className="responsive">
                  <thead>
                    <tr>
                      <th scope="col">{dimension === 'query' ? 'Query' : 'Page'}</th>
                      <th scope="col">Clicks</th>
                      <th scope="col">Impressions</th>
                      <th scope="col">CTR</th>
                      <th scope="col" title="Search Console's average position across every search it showed for, not a rank">
                        Avg. position
                      </th>
                    </tr>
                  </thead>
                  <tbody>
                    {report.data.rows.slice(0, 50).map((r) => (
                      <tr key={r.key}>
                        <td className="break">{r.key}</td>
                        <td>{formatNumber(r.clicks)}</td>
                        <td>{formatNumber(r.impressions)}</td>
                        <td>{formatPercent(r.ctr)}</td>
                        <td>{r.position.toFixed(1)}</td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            </>
          )}
        </>
      ) : (
        <NotConnected
          status={conn.searchConsole}
          what="Queries, pages, clicks and positions for kavanii.com.au come from Search Console."
          still="Tracked keywords below still work; positions fill in once it's connected."
        />
      )}
      <Keywords manage={manage} />
    </section>
  );
}

function Movers({ rows }: { rows: { query: string; previousPosition: number | null; currentPosition: number; change: number }[] }) {
  if (rows.length === 0) return <p className="muted">No changes.</p>;
  return (
    <ul className="mkt-reasons">
      {rows.map((m) => (
        <li key={m.query}>
          <span className="break">{m.query}</span>
          <span className={m.change > 0 ? 'mkt-up' : 'mkt-down'}>
            {m.previousPosition?.toFixed(1)} → {m.currentPosition.toFixed(1)}
          </span>
        </li>
      ))}
    </ul>
  );
}

function Keywords({ manage }: { manage: boolean }) {
  const list = useLoad(() => getKeywords(), []);
  const [keyword, setKeyword] = useState('');
  const [page, setPage] = useState('');
  const [error, setError] = useState<string | null>(null);

  async function add(e: FormEvent) {
    e.preventDefault();
    try {
      await addKeyword(keyword, page);
      setKeyword('');
      setPage('');
      list.reload();
    } catch (err) {
      setError(errorMessage(err));
    }
  }

  return (
    <div className="card">
      <h3>Tracked keywords</h3>
      <p className="muted small">
        Average positions come from Search Console (the mean position across every search the page showed for, so
        not a rank) and are saved once a day by the daily upkeep, so you can see the trend.
      </p>
      {manage && (
        <form className="row" onSubmit={add}>
          <div className="field inline grow">
            <label htmlFor="kw-new">Keyword</label>
            <input id="kw-new" required maxLength={200} value={keyword} onChange={(e) => setKeyword(e.target.value)} placeholder="physio practice software" />
          </div>
          <div className="field inline grow">
            <label htmlFor="kw-page">Target page</label>
            <input id="kw-page" maxLength={500} value={page} onChange={(e) => setPage(e.target.value)} placeholder="/physiotherapy" />
          </div>
          <button type="submit" className="primary">
            Track
          </button>
        </form>
      )}
      <ErrorText error={error ?? list.error} />
      {list.data && list.data.items.length === 0 && <p className="muted">No keywords tracked yet.</p>}
      {list.data && list.data.items.length > 0 && (
        <table className="responsive">
          <thead>
            <tr>
              <th scope="col">Keyword</th>
              <th scope="col">Target page</th>
              <th scope="col" title="Search Console's average position over the last 7 days, not a rank">
                Avg. position
              </th>
              <th scope="col">Trend (90 days)</th>
              <th scope="col">Checked</th>
              {manage && <th scope="col" />}
            </tr>
          </thead>
          <tbody>
            {list.data.items.map((k) => (
              <tr key={k.id}>
                <td>{k.keyword}</td>
                <td className="break">{blank(k.targetPage)}</td>
                <td>{k.currentPosition != null ? k.currentPosition.toFixed(1) : 'No impressions'}</td>
                <td>
                  <Trend history={k.history} />
                </td>
                <td className="small">{formatDay(k.lastCheckedUtc, 'Never')}</td>
                {manage && (
                  <td className="actions">
                    <button
                      type="button"
                      className="secondary"
                      onClick={async () => {
                        await deleteKeyword(k.id).catch((e) => setError(errorMessage(e)));
                        list.reload();
                      }}
                    >
                      Stop tracking
                    </button>
                  </td>
                )}
              </tr>
            ))}
          </tbody>
        </table>
      )}
    </div>
  );
}

/** A tiny column chart of position history (higher bar = better position). */
function Trend({ history }: { history: TrackedKeyword['history'] }) {
  const points = history.filter((h) => h.position != null).slice(-30);
  if (points.length < 2) return <span className="muted small">Not enough data</span>;
  const worst = Math.max(...points.map((p) => p.position!));
  return (
    <span className="mkt-trend" role="img" aria-label={`Position from ${points[0].position} to ${points[points.length - 1].position}`}>
      {points.map((p) => (
        <span key={p.date} style={{ height: `${Math.max(8, 100 - ((p.position! - 1) / Math.max(worst, 2)) * 90)}%` }} title={`${p.date}: ${p.position}`} />
      ))}
    </span>
  );
}

// ---------- GA4 ----------

export function AnalyticsTab({ conn }: { conn: Connections }) {
  const [days, setDays] = useState(28);
  const report = useLoad(() => (conn.analytics.connected ? getAnalytics(days) : Promise.resolve(null)), [days, conn.analytics.connected]);
  if (!conn.analytics.connected)
    return (
      <NotConnected
        status={conn.analytics}
        what="Sessions, users, key events and trial sign-ups come from Google Analytics 4."
        still="Leads, content and campaigns don't need it."
      />
    );
  const d = report.data;
  return (
    <section aria-labelledby="mkt-ga">
      <h2 id="mkt-ga">Website analytics (GA4)</h2>
      <ConnectedNote status={conn.analytics} />
      <div className="field inline">
        <label htmlFor="ga-days">Period</label>
        <select id="ga-days" value={days} onChange={(e) => setDays(Number(e.target.value))}>
          <option value={7}>7 days</option>
          <option value={28}>28 days</option>
          <option value={90}>90 days</option>
        </select>
      </div>
      <ErrorText error={isNotConnected(report.raw) ? null : report.error} />
      {d && (
        <>
          <ul className="stats">
            <li className="stat">
              <span className="stat-label">Sessions</span>
              <span className="stat-value">{formatNumber(d.totals.sessions)}</span>
            </li>
            <li className="stat">
              <span className="stat-label">Users</span>
              <span className="stat-value">{formatNumber(d.totals.users)}</span>
            </li>
            <li className="stat">
              <span className="stat-label">Key events</span>
              <span className="stat-value">{formatNumber(d.totals.keyEvents)}</span>
            </li>
            <li className="stat">
              <span className="stat-label">Trial sign-ups ({d.trialEvent})</span>
              <span className="stat-value">{formatNumber(d.totals.trialSignups)}</span>
            </li>
            <li className="stat">
              <span className="stat-label">Trial conversion</span>
              <span className="stat-value">{formatPercent(d.totals.trialConversionRate)}</span>
            </li>
          </ul>
          <div className="mkt-two">
            <div className="card">
              <h3>Sessions by channel</h3>
              <Bars
                label="Sessions by channel"
                rows={d.byChannel.map((r) => ({ key: r.key, value: r.sessions, note: `${formatNumber(r.trialSignups)} trials` }))}
                format={formatNumber}
              />
            </div>
            <div className="card">
              <h3>Trial sign-ups by channel</h3>
              <Bars label="Trial sign-ups by channel" rows={d.byChannel.map((r) => ({ key: r.key, value: r.trialSignups }))} format={formatNumber} />
            </div>
          </div>
          <div className="card">
            <h3>Landing pages</h3>
            <table className="responsive">
              <thead>
                <tr>
                  <th scope="col">Page</th>
                  <th scope="col">Sessions</th>
                  <th scope="col">Users</th>
                  <th scope="col">Key events</th>
                  <th scope="col">Trials</th>
                </tr>
              </thead>
              <tbody>
                {d.byLandingPage.map((r) => (
                  <tr key={r.key}>
                    <td className="break">{r.key}</td>
                    <td>{formatNumber(r.sessions)}</td>
                    <td>{formatNumber(r.users)}</td>
                    <td>{formatNumber(r.keyEvents)}</td>
                    <td>{formatNumber(r.trialSignups)}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        </>
      )}
    </section>
  );
}

// ---------- Google Ads ----------

export function AdsTab({ conn }: { conn: Connections }) {
  const [days, setDays] = useState(30);
  const report = useLoad(() => (conn.ads.connected ? getAds(days) : Promise.resolve(null)), [days, conn.ads.connected]);
  if (!conn.ads.connected)
    return (
      <NotConnected
        status={conn.ads}
        what="Campaign spend, clicks and cost per trial come from Google Ads (read only)."
        still="Leads, content and campaigns don't need it."
      />
    );
  const d = report.data;
  return (
    <section aria-labelledby="mkt-ads">
      <h2 id="mkt-ads">Google Ads</h2>
      <ConnectedNote status={conn.ads} />
      <div className="field inline">
        <label htmlFor="ads-days">Period</label>
        <select id="ads-days" value={days} onChange={(e) => setDays(Number(e.target.value))}>
          <option value={7}>7 days</option>
          <option value={30}>30 days</option>
          <option value={90}>90 days</option>
        </select>
      </div>
      <ErrorText error={report.error} />
      {d && (
        <>
          <ul className="stats">
            <li className="stat">
              <span className="stat-label">Spend</span>
              <span className="stat-value">{formatAud(d.totals.cost)}</span>
            </li>
            <li className="stat">
              <span className="stat-label">Clicks</span>
              <span className="stat-value">{formatNumber(d.totals.clicks)}</span>
            </li>
            <li className="stat">
              <span className="stat-label">Conversions</span>
              <span className="stat-value">{d.totals.conversions.toFixed(1)}</span>
            </li>
            <li className="stat">
              <span className="stat-label">Cost per trial</span>
              <span className="stat-value">{d.totals.costPerTrial != null ? formatAud(d.totals.costPerTrial) : '—'}</span>
            </li>
          </ul>
          <p className="muted small">{d.note}</p>
          <div className="card">
            <h3>Spend by campaign</h3>
            <Bars label="Spend by campaign" rows={d.items.map((c) => ({ key: c.name, value: c.cost }))} format={formatAud} />
            <table className="responsive">
              <thead>
                <tr>
                  <th scope="col">Campaign</th>
                  <th scope="col">Status</th>
                  <th scope="col">Spend</th>
                  <th scope="col">Clicks</th>
                  <th scope="col">Conversions</th>
                  <th scope="col">Cost per trial</th>
                </tr>
              </thead>
              <tbody>
                {d.items.map((c) => (
                  <tr key={c.id}>
                    <td>{c.name}</td>
                    <td>{c.status.toLowerCase()}</td>
                    <td>{formatAud(c.cost)}</td>
                    <td>{formatNumber(c.clicks)}</td>
                    <td>{c.conversions.toFixed(1)}</td>
                    <td>{c.costPerConversion != null ? formatAud(c.costPerConversion) : '—'}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        </>
      )}
    </section>
  );
}

// ---------- AI search visibility ----------

const assistants = ['ChatGPT', 'Gemini', 'Perplexity', 'Copilot', 'Claude', 'Google AI Overview', 'Other'];

/** Open the question in an assistant the person uses themselves (the Back Office never calls them). */
const askLinks: {
  engine: string;
  label: string;
  url: (q: string) => string;
}[] = [
  {
    engine: 'ChatGPT',
    label: 'ChatGPT',
    url: (q) => `https://chatgpt.com/?q=${encodeURIComponent(q)}`,
  },
  {
    engine: 'Perplexity',
    label: 'Perplexity',
    url: (q) => `https://www.perplexity.ai/search?q=${encodeURIComponent(q)}`,
  },
  {
    engine: 'Copilot',
    label: 'Copilot',
    url: (q) => `https://copilot.microsoft.com/?q=${encodeURIComponent(q)}`,
  },
  {
    engine: 'Google AI Overview',
    label: 'Google',
    url: (q) => `https://www.google.com/search?q=${encodeURIComponent(q)}`,
  },
];

const starterQuestions = [
  'best practice management software for physios in Australia',
  'what software do allied health clinics in Australia use for bookings and billing',
  'easy to use clinic software for Australian allied health practices',
  'practice management software with NDIS and Medicare claiming',
  'best clinic software for psychologists in Australia',
  'affordable practice management software for a small allied health clinic',
];

export function VisibilityTab({ conn, manage }: { conn: Connections; manage: boolean }) {
  const data = useLoad(() => getVisibility(), []);
  const [text, setText] = useState('');
  const [suggestions, setSuggestions] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState<string | null>(null);

  async function addQuestion(question: string) {
    setBusy(question);
    setError(null);
    try {
      await addPrompt(question);
      setText('');
      data.reload();
    } catch (err) {
      setError(errorMessage(err));
    } finally {
      setBusy(null);
    }
  }

  async function suggest() {
    setBusy('suggest');
    setError(null);
    try {
      setSuggestions((await visibilitySuggest()).suggestions);
    } catch (err) {
      setError(errorMessage(err));
    } finally {
      setBusy(null);
    }
  }

  const items = data.data?.items ?? [];
  const existing = new Set(items.map((p) => p.text.trim().toLowerCase()));
  const starters = starterQuestions.filter((q) => !existing.has(q.toLowerCase()));
  // Mentions by assistant, from the recent answers recorded.
  const byEngine = [
    ...items
      .flatMap((p) => p.recent)
      .reduce((m, c) => {
        const e = m.get(c.engine) ?? { total: 0, mentioned: 0 };
        e.total++;
        if (c.kavaniiMentioned) e.mentioned++;
        return m.set(c.engine, e);
      }, new Map<string, { total: number; mentioned: number }>())
      .entries(),
  ].sort((a, b) => b[1].total - a[1].total);
  const rate = data.data?.mentionRate ?? 0;

  return (
    <section aria-labelledby="mkt-vis" className="vis">
      <div className="gx-section-head">
        <div>
          <h2 id="mkt-vis">AI search visibility</h2>
          <p>
            Does Kavanii come up when people ask AI assistants? Track the questions. Google's AI answers are checked
            automatically when DataForSEO is connected. For ChatGPT, Perplexity and the rest, ask them yourself and
            paste the answers here: the Back Office never asks those or shows them as search results.
          </p>
        </div>
      </div>

      {data.data && (
        <ul className="stats vis-stats">
          <li className="stat">
            <span className="stat-label">Questions tracked</span>
            <span className="stat-value">{items.filter((p) => p.active).length}</span>
            <span className="small muted">{items.length - items.filter((p) => p.active).length} paused</span>
          </li>
          <li className="stat">
            <span className="stat-label">Answers recorded</span>
            <span className="stat-value">{data.data.totalChecks}</span>
          </li>
          <li className="stat">
            <span className="stat-label">Kavanii mentioned</span>
            <span className="stat-value">{data.data.totalChecks ? formatPercent(rate) : '—'}</span>
            <span className="vis-meter" aria-hidden="true">
              <span style={{ width: `${Math.min(100, rate * 100)}%` }} />
            </span>
          </li>
        </ul>
      )}

      <GoogleAiPanel manage={manage} />

      <ol className="vis-how">
        <li>
          <strong>Add a question</strong> people might ask an AI assistant.
        </li>
        <li>
          <strong>Ask it</strong> with one click in ChatGPT, Perplexity, Copilot or Google.
        </li>
        <li>
          <strong>Paste the answer.</strong> Mentions of Kavanii and your competitors are found automatically.
        </li>
      </ol>

      {manage && (
        <div className="card">
          <form
            className="row"
            onSubmit={(e) => {
              e.preventDefault();
              void addQuestion(text);
            }}
          >
            <div className="field inline grow">
              <label htmlFor="vis-new">New question</label>
              <input
                id="vis-new"
                required
                maxLength={500}
                value={text}
                onChange={(e) => setText(e.target.value)}
                placeholder="best practice management software for physios in Australia"
              />
            </div>
            <button type="submit" className="primary" disabled={busy !== null || !text.trim()}>
              Add question
            </button>
          </form>
          {starters.length > 0 && (
            <div className="vis-starters">
              <span className="small muted">Ideas to start with:</span>
              {starters.slice(0, items.length === 0 ? 6 : 3).map((q) => (
                <button
                  key={q}
                  type="button"
                  className="vis-chip"
                  disabled={busy !== null}
                  onClick={() => addQuestion(q)}
                  title="Add this question"
                >
                  + {q}
                </button>
              ))}
            </div>
          )}
        </div>
      )}
      <ErrorText error={error ?? data.error} />
      {!data.data && !data.error && <Skeleton rows={3} variant="cards" label="Loading questions…" />}
      {data.data && items.length === 0 && (
        <EmptyState
          icon="sparkles"
          title="No questions yet"
          text={
            manage
              ? 'Add a question above, or pick one of the ideas.'
              : 'Ask a Marketing lead to add the questions to track.'
          }
        />
      )}

      <div className="vis-list">
        {items.map((p) => (
          <PromptCard key={p.id} p={p} manage={manage} onChanged={data.reload} />
        ))}
      </div>

      {(byEngine.length > 0 || manage) && (
        <div className="vis-two">
          {byEngine.length > 0 && (
            <div className="card">
              <h3>By assistant</h3>
              <p className="small muted">How often Kavanii was mentioned in the recent answers from each.</p>
              <Bars
                label="Mention rate by assistant"
                rows={byEngine.map(([engine, e]) => ({
                  key: engine,
                  value: Math.round((e.mentioned / e.total) * 100),
                  note: `${e.mentioned} of ${e.total}`,
                }))}
                format={(n) => `${n}%`}
              />
            </div>
          )}
          {manage && (
            <div className="card">
              <h3>How to improve visibility</h3>
              <p className="small muted">
                AI reads the answers you've recorded and suggests what to publish or change.
              </p>
              <button
                type="button"
                className="secondary"
                disabled={busy !== null || !conn.ai.connected || !data.data?.totalChecks}
                onClick={suggest}
              >
                <Icon name="sparkles" size={16} /> {busy === 'suggest' ? 'Thinking…' : 'Suggest improvements with AI'}
              </button>
              {!conn.ai.connected && <p className="muted small">{conn.ai.message}</p>}
              {conn.ai.connected && !data.data?.totalChecks && (
                <p className="muted small">Record a few answers first, so there's something to learn from.</p>
              )}
              {suggestions && (
                <div className="kb-ai-card mkt-ai">
                  <Markdown source={suggestions} />
                  <span className="muted small">AI suggestions from the recorded answers.</span>
                </div>
              )}
            </div>
          )}
        </div>
      )}
    </section>
  );
}

function PromptCard({ p, manage, onChanged }: { p: VisibilityPrompt; manage: boolean; onChanged: () => void }) {
  const [engine, setEngine] = useState('ChatGPT');
  const [result, setResult] = useState('');
  const [recording, setRecording] = useState(false);
  const [showAnswers, setShowAnswers] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [copied, setCopied] = useState(false);
  const [saving, setSaving] = useState(false);
  const answerBox = useRef<HTMLTextAreaElement>(null);

  async function record(e: FormEvent) {
    e.preventDefault();
    setSaving(true);
    setError(null);
    try {
      await addCheck(p.id, { engine, resultText: result });
      setResult('');
      setRecording(false);
      setShowAnswers(true);
      onChanged();
    } catch (err) {
      setError(errorMessage(err));
    } finally {
      setSaving(false);
    }
  }

  function ask(link: (typeof askLinks)[number]) {
    window.open(link.url(p.text), '_blank', 'noopener,noreferrer');
    if (!manage) return;
    setEngine(link.engine);
    setRecording(true);
    window.setTimeout(() => answerBox.current?.focus(), 50);
  }

  async function copy() {
    try {
      await navigator.clipboard.writeText(p.text);
      setCopied(true);
      window.setTimeout(() => setCopied(false), 2000);
    } catch {
      setError("Couldn't copy. Select the question and copy it yourself.");
    }
  }

  const recent = [...p.recent].sort((a, b) => a.checkedUtc.localeCompare(b.checkedUtc)).slice(-10);

  return (
    <article className={`card vis-card${p.active ? '' : ' mkt-paused'}`}>
      <div className="vis-card-head">
        <h3>“{p.text}”</h3>
        <span className={`badge ${p.checks === 0 ? 'neutral' : p.mentioned > 0 ? 'ok' : 'warn'}`}>
          {p.checks === 0 ? 'Not asked yet' : `Mentioned ${p.mentioned} of ${p.checks}`}
        </span>
      </div>
      {recent.length > 0 && (
        <div
          className="vis-dots"
          role="img"
          aria-label={`Last ${recent.length} answers: ${recent.filter((c) => c.kavaniiMentioned).length} mention Kavanii`}
        >
          {recent.map((c) => (
            <span
              key={c.id}
              className={c.kavaniiMentioned ? 'yes' : 'no'}
              title={`${c.engine}, ${formatDate(c.checkedUtc)}: ${c.kavaniiMentioned ? 'Kavanii mentioned' : 'not mentioned'}`}
            />
          ))}
          <span className="small muted">recent answers, oldest first</span>
        </div>
      )}
      {p.active && (
        <div className="vis-ask">
          <span className="small muted">Ask it in:</span>
          {askLinks.map((l) => (
            <button key={l.engine} type="button" className="vis-ask-btn" onClick={() => ask(l)}>
              {l.label} <span aria-hidden="true">↗</span>
              <span className="visually-hidden"> (opens in a new tab)</span>
            </button>
          ))}
          <button type="button" className="vis-ask-btn" onClick={copy}>
            <Icon name="copy" size={14} /> {copied ? 'Copied' : 'Copy question'}
          </button>
        </div>
      )}
      <ErrorText error={error} />
      {recording && manage && (
        <form className="vis-record" onSubmit={record}>
          <div className="row">
            <div className="field inline">
              <label htmlFor={`eng-${p.id}`}>Assistant</label>
              <select id={`eng-${p.id}`} value={engine} onChange={(e) => setEngine(e.target.value)}>
                {assistants.map((x) => (
                  <option key={x}>{x}</option>
                ))}
              </select>
            </div>
          </div>
          <div className="field">
            <label htmlFor={`res-${p.id}`}>Paste its answer</label>
            <textarea
              id={`res-${p.id}`}
              ref={answerBox}
              rows={5}
              required
              maxLength={20000}
              value={result}
              onChange={(e) => setResult(e.target.value)}
              placeholder="Copy the whole answer from the assistant and paste it here."
            />
          </div>
          <div className="row">
            <button type="submit" className="primary" disabled={saving || !result.trim()}>
              {saving ? 'Saving…' : 'Save answer'}
            </button>
            <button type="button" className="secondary" onClick={() => setRecording(false)}>
              Cancel
            </button>
            <span className="muted small">Mentions of Kavanii and saved competitors are found automatically.</span>
          </div>
        </form>
      )}
      <div className="row vis-actions">
        {manage && !recording && p.active && (
          <button type="button" className="secondary" onClick={() => setRecording(true)}>
            <Icon name="edit" size={16} /> Record an answer
          </button>
        )}
        {p.recent.length > 0 && (
          <button
            type="button"
            className="secondary"
            aria-expanded={showAnswers}
            onClick={() => setShowAnswers(!showAnswers)}
          >
            {showAnswers ? 'Hide answers' : `Show answers (${p.recent.length})`}
          </button>
        )}
        {manage && (
          <button
            type="button"
            className="secondary"
            onClick={() => togglePrompt(p.id).then(onChanged, (e) => setError(errorMessage(e)))}
          >
            <Icon name={p.active ? 'pause' : 'check'} size={16} /> {p.active ? 'Pause' : 'Resume'}
          </button>
        )}
      </div>
      {showAnswers &&
        p.recent.map((c) => (
          <details key={c.id} className="mkt-check">
            <summary>
              {formatDate(c.checkedUtc)} · {c.engine} ·{' '}
              {c.kavaniiMentioned ? (
                <span className="badge ok">Kavanii mentioned</span>
              ) : (
                <span className="badge warn">Not mentioned</span>
              )}
              {c.competitorsMentioned && <span className="muted small"> · {c.competitorsMentioned}</span>}
            </summary>
            <p className="mkt-pre">{c.resultText}</p>
            <p className="muted small">Recorded by {c.recordedBy}</p>
          </details>
        ))}
    </article>
  );
}
