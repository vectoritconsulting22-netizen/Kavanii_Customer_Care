// Competitors, SEO (Search Console and tracked keywords), GA4, Google Ads and AI search visibility.
import { useState, type FormEvent } from 'react';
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

export function CompetitorsTab({ conn, manage }: { conn: Connections; manage: boolean }) {
  const list = useLoad(() => getCompetitors().then((r) => r.items), []);
  const [editing, setEditing] = useState<Competitor | 'new' | null>(null);
  const [open, setOpen] = useState<string | null>(null);

  return (
    <section aria-labelledby="mkt-comp">
      <div className="gx-section-head">
        <div>
          <h2 id="mkt-comp">Competitors</h2>
          <p>
            Researched by hand. The AI brief only summarises text you paste in; the Back Office never browses or scrapes
            competitor sites.
          </p>
        </div>
        {manage && (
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
      {!list.data && !list.error && <Skeleton rows={3} variant="table" label="Loading competitors…" />}
      {list.data?.length === 0 && <EmptyState icon="chart" title="No competitors yet" text="Add the products practices compare us with, and what you've learned about them." />}
      {list.data?.map((c) => (
        <article key={c.id} className="card">
          <div className="toolbar">
            <h3>
              {c.name}{' '}
              {c.website && (
                <a className="small" href={c.website} target="_blank" rel="noreferrer noopener">
                  website
                </a>
              )}
            </h3>
            <div className="row">
              <button type="button" className="secondary" onClick={() => setOpen(open === c.id ? null : c.id)}>
                {open === c.id ? 'Hide' : 'Details'}
              </button>
              {manage && (
                <button type="button" className="secondary" onClick={() => setEditing(c)}>
                  Edit
                </button>
              )}
            </div>
          </div>
          <p className="muted small">
            {blank(c.segments, 'Segments not noted')} · last reviewed {formatDay(c.lastReviewedUtc, 'never')}
          </p>
          {open === c.id && <CompetitorDetail c={c} conn={conn} manage={manage} onChanged={list.reload} />}
        </article>
      ))}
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
    <form className="card grid-form" onSubmit={submit}>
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
                      <th scope="col">Position</th>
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
        Positions come from Search Console and are saved once a day by the daily upkeep, so you can see the trend.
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
              <th scope="col">Position</th>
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
                <td>{k.currentPosition != null ? k.currentPosition.toFixed(1) : 'Not ranking'}</td>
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

export function VisibilityTab({ conn, manage }: { conn: Connections; manage: boolean }) {
  const data = useLoad(() => getVisibility(), []);
  const [text, setText] = useState('');
  const [suggestions, setSuggestions] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  async function add(e: FormEvent) {
    e.preventDefault();
    try {
      await addPrompt(text);
      setText('');
      data.reload();
    } catch (err) {
      setError(errorMessage(err));
    }
  }

  async function suggest() {
    setBusy(true);
    setError(null);
    try {
      setSuggestions((await visibilitySuggest()).suggestions);
    } catch (err) {
      setError(errorMessage(err));
    } finally {
      setBusy(false);
    }
  }

  return (
    <section aria-labelledby="mkt-vis">
      <div className="gx-section-head">
        <div>
          <h2 id="mkt-vis">AI search visibility</h2>
          <p>
            Questions people might ask AI assistants. Ask them yourself (or, later, through an approved provider) and
            record the answers here. The Back Office never calls AI search engines directly.
          </p>
        </div>
      </div>
      {data.data && (
        <ul className="stats">
          <li className="stat">
            <span className="stat-label">Checks recorded</span>
            <span className="stat-value">{data.data.totalChecks}</span>
          </li>
          <li className="stat">
            <span className="stat-label">Kavanii mentioned</span>
            <span className="stat-value">{formatPercent(data.data.mentionRate)}</span>
          </li>
        </ul>
      )}
      {manage && (
        <form className="row" onSubmit={add}>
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
          <button type="submit" className="primary">
            Add
          </button>
        </form>
      )}
      <ErrorText error={error ?? data.error} />
      {data.data?.items.map((p) => (
        <PromptCard key={p.id} p={p} manage={manage} onChanged={data.reload} />
      ))}
      {manage && (
        <div className="card">
          <h3>How to improve visibility</h3>
          <button type="button" className="secondary" disabled={busy || !conn.ai.connected} onClick={suggest}>
            <Icon name="sparkles" size={16} /> Suggest improvements with AI
          </button>
          {!conn.ai.connected && <p className="muted small">{conn.ai.message}</p>}
          {suggestions && (
            <div className="kb-ai-card mkt-ai">
              <Markdown source={suggestions} />
              <span className="muted small">AI suggestions from the recorded answers.</span>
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
  const [open, setOpen] = useState(false);
  const [error, setError] = useState<string | null>(null);

  async function record(e: FormEvent) {
    e.preventDefault();
    try {
      await addCheck(p.id, { engine, resultText: result });
      setResult('');
      onChanged();
    } catch (err) {
      setError(errorMessage(err));
    }
  }

  return (
    <article className={`card${p.active ? '' : ' mkt-paused'}`}>
      <div className="toolbar">
        <h3>“{p.text}”</h3>
        <div className="row">
          <span className={`badge ${p.mentioned > 0 ? 'ok' : 'neutral'}`}>
            Mentioned {p.mentioned} of {p.checks}
          </span>
          <button type="button" className="secondary" onClick={() => setOpen(!open)}>
            {open ? 'Hide' : 'Answers'}
          </button>
          {manage && (
            <button type="button" className="secondary" onClick={() => togglePrompt(p.id).then(onChanged, (e) => setError(errorMessage(e)))}>
              {p.active ? 'Pause' : 'Resume'}
            </button>
          )}
        </div>
      </div>
      {open && (
        <>
          {p.recent.map((c) => (
            <details key={c.id} className="mkt-check">
              <summary>
                {formatDate(c.checkedUtc)} · {c.engine} ·{' '}
                {c.kavaniiMentioned ? <span className="badge ok">Kavanii mentioned</span> : <span className="badge warn">Not mentioned</span>}
                {c.competitorsMentioned && <span className="muted small"> · {c.competitorsMentioned}</span>}
              </summary>
              <p className="mkt-pre">{c.resultText}</p>
              <p className="muted small">Recorded by {c.recordedBy}</p>
            </details>
          ))}
          {manage && (
            <form onSubmit={record}>
              <div className="row">
                <div className="field inline">
                  <label htmlFor={`eng-${p.id}`}>Assistant</label>
                  <select id={`eng-${p.id}`} value={engine} onChange={(e) => setEngine(e.target.value)}>
                    {['ChatGPT', 'Gemini', 'Perplexity', 'Copilot', 'Claude', 'Google AI Overview', 'Other'].map((x) => (
                      <option key={x}>{x}</option>
                    ))}
                  </select>
                </div>
              </div>
              <div className="field">
                <label htmlFor={`res-${p.id}`}>Paste its answer</label>
                <textarea id={`res-${p.id}`} rows={4} required maxLength={20000} value={result} onChange={(e) => setResult(e.target.value)} />
              </div>
              <ErrorText error={error} />
              <button type="submit" className="primary">
                Record answer
              </button>
              <p className="muted small">Mentions of Kavanii and of saved competitors are found automatically.</p>
            </form>
          )}
        </>
      )}
    </article>
  );
}
