// SEO → Opportunities (Search Console: low click-through, striking distance, declining pages, cannibalisation and the
// keyword-to-page register), Technical (structure and PageSpeed) and Refresh (decaying pages and the refresh queue).
// Every figure is Search Console's or Google PageSpeed's; positions are averages, never ranks.
import { useState, type FormEvent } from 'react';
import { errorMessage, formatDate, formatDay } from '../api';
import { ConfirmButton, EmptyState, ErrorText, Skeleton, useLoad } from './marketingShared';
import {
  deleteKeywordPage,
  getContentRefresh,
  getKeywordRegister,
  getSearchOpportunities,
  getTechnicalSeo,
  queueContentRefresh,
  refreshSearchOpportunities,
  refreshStatusLabels,
  saveKeywordPage,
  setContentRefreshStatus,
  type KeywordPageRow,
  type RefreshItem,
  type RefreshStatus,
  type SearchOpportunities,
} from './seoGrowthApi';
import './marketingSeoGrowth.css';

const num = new Intl.NumberFormat('en-AU');
const n = (v: number | null | undefined) => (v == null ? '—' : num.format(Math.round(v)));
const pct = (v: number) => `${(v * 100).toFixed(1)}%`;
const pos = (v: number | null | undefined) => (v == null || v === 0 ? '—' : v.toFixed(1));

/** The path of an address, for tables (the full address is the link). */
function Url({ url }: { url: string }) {
  let label = url;
  try {
    const u = new URL(url);
    label = u.pathname + u.search || '/';
  } catch {
    /* keep it as it is */
  }
  return (
    <a href={url} target="_blank" rel="noreferrer noopener" className="break" title={url}>
      {label}
    </a>
  );
}

// ---------- Opportunities ----------

export function OpportunitiesPanel({ manage }: { manage: boolean }) {
  const load = useLoad(() => getSearchOpportunities(), []);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  async function refresh() {
    setBusy(true);
    setError(null);
    try {
      load.setData(await refreshSearchOpportunities());
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  const data = load.data;
  return (
    <div className="sg">
      <div className="gx-section-head">
        <div>
          <h3>Search opportunities</h3>
          <p>
            Pages to improve before writing anything new: they already show in Google. Update the existing page first.
          </p>
        </div>
        {manage && data?.connected && (
          <button type="button" className="secondary" onClick={refresh} disabled={busy}>
            {busy ? 'Fetching from Search Console…' : 'Fetch latest'}
          </button>
        )}
      </div>
      <ErrorText error={load.error ?? error} />
      {!data && !load.error && <Skeleton rows={4} variant="table" label="Loading opportunities…" />}
      {data && <Opportunities data={data} />}
      <RegisterPanel manage={manage} />
    </div>
  );
}

function Opportunities({ data }: { data: SearchOpportunities }) {
  const r = data.report;
  if (!data.connected && !r.hasData)
    return (
      <EmptyState
        icon="search"
        title="Search Console isn't connected"
        text="Connect Google in Admin → Settings → Google. Opportunities come only from real Search Console data."
      />
    );
  if (!r.hasData)
    return (
      <EmptyState
        icon="search"
        title="No Search Console data yet"
        text="The daily upkeep fetches it each night, or use Fetch latest."
      />
    );
  return (
    <>
      <p className="small muted">
        Search Console, {formatDay(r.from)} to {formatDay(r.to)} (compared with the 28 days before). Fetched{' '}
        {formatDate(r.fetchedUtc)}.
      </p>

      <div className="card">
        <h4>Seen a lot, clicked little</h4>
        <p className="small muted">A clearer title and description usually earns more clicks for the same position.</p>
        {r.lowCtr.length === 0 ? (
          <p className="muted">No pages well below the usual click-through for their position.</p>
        ) : (
          <table className="responsive">
            <thead>
              <tr>
                <th scope="col">Page</th>
                <th scope="col">Impressions</th>
                <th scope="col">Clicks</th>
                <th scope="col">Click-through</th>
                <th scope="col" title="Average position in Google results, not a rank">
                  Avg. position
                </th>
                <th scope="col">Typical click-through</th>
              </tr>
            </thead>
            <tbody>
              {r.lowCtr.map((p) => (
                <tr key={p.page}>
                  <th scope="row" data-label="Page">
                    <Url url={p.page} />
                  </th>
                  <td data-label="Impressions">{n(p.impressions)}</td>
                  <td data-label="Clicks">{n(p.clicks)}</td>
                  <td data-label="Click-through">{pct(p.ctr)}</td>
                  <td data-label="Avg. position">{pos(p.position)}</td>
                  <td data-label="Typical click-through">about {pct(p.expectedCtr)}</td>
                </tr>
              ))}
            </tbody>
          </table>
        )}
      </div>

      <div className="card">
        <h4>Close to page one (average position 4 to 20)</h4>
        {r.strikingDistance.length === 0 ? (
          <p className="muted">No searches in striking distance.</p>
        ) : (
          <table className="responsive">
            <thead>
              <tr>
                <th scope="col">Search</th>
                <th scope="col">Page</th>
                <th scope="col">Impressions</th>
                <th scope="col">Clicks</th>
                <th scope="col" title="Average position in Google results, not a rank">
                  Avg. position
                </th>
              </tr>
            </thead>
            <tbody>
              {r.strikingDistance.map((q) => (
                <tr key={`${q.query}|${q.page}`}>
                  <th scope="row" data-label="Search">
                    {q.query}
                  </th>
                  <td data-label="Page">
                    <Url url={q.page} />
                  </td>
                  <td data-label="Impressions">{n(q.impressions)}</td>
                  <td data-label="Clicks">{n(q.clicks)}</td>
                  <td data-label="Avg. position">{pos(q.position)}</td>
                </tr>
              ))}
            </tbody>
          </table>
        )}
      </div>

      <div className="card">
        <h4>Losing clicks</h4>
        <p className="small muted">
          Queue these for a refresh in the <a href="#/marketing/seo/refresh">Refresh</a> section.
        </p>
        {r.declining.length === 0 ? (
          <p className="muted">No page lost 30% or more of its clicks.</p>
        ) : (
          <table className="responsive">
            <thead>
              <tr>
                <th scope="col">Page</th>
                <th scope="col">Clicks before</th>
                <th scope="col">Clicks now</th>
                <th scope="col">Change</th>
                <th scope="col">Avg. position (before → now)</th>
              </tr>
            </thead>
            <tbody>
              {r.declining.map((d) => (
                <tr key={d.page}>
                  <th scope="row" data-label="Page">
                    <Url url={d.page} />
                  </th>
                  <td data-label="Clicks before">{n(d.previousClicks)}</td>
                  <td data-label="Clicks now">{n(d.clicks)}</td>
                  <td data-label="Change">
                    <span className="badge warn">{d.changePercent}%</span>
                  </td>
                  <td data-label="Avg. position (before → now)">
                    {pos(d.previousPosition)} → {pos(d.position)}
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        )}
      </div>

      <div className="card">
        <h4>Pages competing for the same search</h4>
        <p className="small muted">Choose one page per search in the register below, and link the others to it.</p>
        {r.cannibalisation.length === 0 ? (
          <p className="muted">No searches split across several pages.</p>
        ) : (
          <ul className="sg-cannibal">
            {r.cannibalisation.map((c) => (
              <li key={c.query}>
                <p>
                  <strong>“{c.query}”</strong> <span className="small muted">{n(c.impressions)} impressions</span>
                </p>
                <ul>
                  {c.pages.map((p) => (
                    <li key={p.page}>
                      <Url url={p.page} />{' '}
                      <span className="small muted">
                        {n(p.impressions)} impressions · {n(p.clicks)} clicks · avg. position {pos(p.position)}
                      </span>
                    </li>
                  ))}
                </ul>
              </li>
            ))}
          </ul>
        )}
      </div>
      <ul className="small muted sg-notes">
        {r.notes.map((t) => (
          <li key={t}>{t}</li>
        ))}
      </ul>
    </>
  );
}

function RegisterPanel({ manage }: { manage: boolean }) {
  const load = useLoad(() => getKeywordRegister(), []);
  const [editing, setEditing] = useState<KeywordPageRow | 'new' | null>(null);
  const [error, setError] = useState<string | null>(null);

  async function remove(id: string) {
    setError(null);
    try {
      await deleteKeywordPage(id);
      load.reload();
    } catch (e) {
      setError(errorMessage(e));
    }
  }

  return (
    <div className="card">
      <div className="sg-head">
        <div>
          <h4>Keyword-to-page register</h4>
          <p className="small muted">
            One page for each keyword we target. The page Google actually shows comes from Search Console, so a mismatch
            or two pages competing stands out.
          </p>
        </div>
        {manage && editing === null && (
          <button type="button" className="secondary" onClick={() => setEditing('new')}>
            Add keyword
          </button>
        )}
      </div>
      <ErrorText error={load.error ?? error} />
      {editing === 'new' && (
        <RegisterForm
          onDone={() => {
            setEditing(null);
            load.reload();
          }}
          onCancel={() => setEditing(null)}
        />
      )}
      {!load.data && !load.error && <Skeleton rows={3} variant="table" label="Loading the register…" />}
      {load.data && load.data.items.length === 0 && editing !== 'new' && (
        <p className="muted">No keywords yet. Add the searches you want each page to be found for.</p>
      )}
      {load.data && load.data.items.length > 0 && (
        <table className="responsive">
          <thead>
            <tr>
              <th scope="col">Keyword</th>
              <th scope="col">Our page for it</th>
              <th scope="col">Page Google shows</th>
              <th scope="col" title="Average position in Google results, not a rank">
                Avg. position
              </th>
              <th scope="col">Impressions</th>
              {manage && (
                <th scope="col">
                  <span className="visually-hidden">Actions</span>
                </th>
              )}
            </tr>
          </thead>
          <tbody>
            {load.data.items.map((k) =>
              editing !== 'new' && editing?.id === k.id ? (
                <tr key={k.id}>
                  <td colSpan={manage ? 6 : 5}>
                    <RegisterForm
                      row={k}
                      onDone={() => {
                        setEditing(null);
                        load.reload();
                      }}
                      onCancel={() => setEditing(null)}
                    />
                  </td>
                </tr>
              ) : (
                <tr key={k.id}>
                  <th scope="row" data-label="Keyword">
                    {k.keyword}
                    {k.note && <span className="small muted sg-note">{k.note}</span>}
                  </th>
                  <td data-label="Our page for it">
                    {k.targetUrl ? <Url url={k.targetUrl} /> : <span className="muted">Not chosen</span>}
                  </td>
                  <td data-label="Page Google shows">
                    {k.rankingUrl ? <Url url={k.rankingUrl} /> : <span className="muted">Not showing</span>}
                    {k.mismatch && <span className="badge warn sg-flag">Different page</span>}
                    {k.cannibalised && <span className="badge warn sg-flag">{k.pagesShowing} pages compete</span>}
                  </td>
                  <td data-label="Avg. position">{pos(k.position)}</td>
                  <td data-label="Impressions">{n(k.impressions)}</td>
                  {manage && (
                    <td className="actions">
                      <button type="button" className="secondary" onClick={() => setEditing(k)}>
                        Edit
                      </button>
                      <ConfirmButton
                        label="Remove"
                        question={`Remove “${k.keyword}” from the register?`}
                        confirmLabel="Remove"
                        onConfirm={() => remove(k.id)}
                      />
                    </td>
                  )}
                </tr>
              ),
            )}
          </tbody>
        </table>
      )}
    </div>
  );
}

function RegisterForm({ row, onDone, onCancel }: { row?: KeywordPageRow; onDone: () => void; onCancel: () => void }) {
  const [keyword, setKeyword] = useState(row?.keyword ?? '');
  const [target, setTarget] = useState(row?.targetUrl ?? '');
  const [note, setNote] = useState(row?.note ?? '');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  async function submit(e: FormEvent) {
    e.preventDefault();
    setBusy(true);
    setError(null);
    try {
      await saveKeywordPage(keyword.trim(), target.trim() || null, note.trim() || null);
      onDone();
    } catch (err) {
      setError(errorMessage(err));
    } finally {
      setBusy(false);
    }
  }

  return (
    <form className="sg-form" onSubmit={submit}>
      <div className="field">
        <label htmlFor="kp-keyword">Keyword</label>
        <input
          id="kp-keyword"
          required
          maxLength={200}
          value={keyword}
          disabled={!!row}
          onChange={(e) => setKeyword(e.target.value)}
          placeholder="physio practice software"
        />
      </div>
      <div className="field">
        <label htmlFor="kp-target">Our page for it</label>
        <input
          id="kp-target"
          type="url"
          maxLength={500}
          value={target}
          onChange={(e) => setTarget(e.target.value)}
          placeholder="https://www.kavanii.com.au/…"
        />
      </div>
      <div className="field">
        <label htmlFor="kp-note">Note</label>
        <input id="kp-note" maxLength={500} value={note} onChange={(e) => setNote(e.target.value)} />
      </div>
      <ErrorText error={error} />
      <div className="row">
        <button type="submit" className="primary" disabled={busy || !keyword.trim()}>
          Save
        </button>
        <button type="button" className="secondary" onClick={onCancel}>
          Cancel
        </button>
      </div>
    </form>
  );
}

// ---------- Technical ----------

export function TechnicalPanel() {
  const load = useLoad(() => getTechnicalSeo(), []);
  const data = load.data;
  if (load.error) return <ErrorText error={load.error} />;
  if (!data) return <Skeleton rows={4} variant="table" label="Loading technical SEO…" />;
  const total = data.depth.reduce((s, d) => s + d.count, 0);
  return (
    <div className="sg">
      <div className="gx-section-head">
        <div>
          <h3>Technical SEO</h3>
          <p>
            How the site is built for search, from the latest audit: how many clicks each page is from the home page,
            the links pointing to it, and Google's speed test. Problems are listed in Audit &amp; findings with how to
            fix them.
          </p>
        </div>
      </div>
      {data.pages.length === 0 ? (
        <EmptyState
          icon="globe"
          title="No audit yet"
          text="Run an audit in Audit & findings to see the site's structure."
        />
      ) : data.pages.every((p) => p.depth == null && p.inlinks === 0) ? (
        // A real crawl always has the home page at depth 0: these pages come from an audit before structure was kept.
        <EmptyState
          icon="globe"
          title="Structure not measured yet"
          text="The latest audit ran before click depth and internal links were recorded. Run a new audit in Audit & findings."
        />
      ) : (
        <div className="card">
          <h4>Clicks from the home page</h4>
          <ul className="sg-depth" aria-label="Pages by clicks from the home page">
            {data.depth.map((d) => (
              <li key={d.label} className={d.label === '4+ clicks' || d.label === 'Not linked' ? 'warn' : ''}>
                <span className="sg-depth-count">{d.count}</span>
                <span className="small">{d.label}</span>
                <span className="sg-depth-bar" aria-hidden="true">
                  <span style={{ width: `${total ? (d.count / total) * 100 : 0}%` }} />
                </span>
              </li>
            ))}
          </ul>
          <p className="small muted">Pages more than {data.maxDepth} clicks deep, or not linked at all, are flagged.</p>
          <details>
            <summary>All {data.pages.length} pages</summary>
            <table className="responsive">
              <thead>
                <tr>
                  <th scope="col">Page</th>
                  <th scope="col">Status</th>
                  <th scope="col">Clicks from home</th>
                  <th scope="col">Links to it</th>
                  <th scope="col">In sitemap</th>
                  <th scope="col">Words</th>
                </tr>
              </thead>
              <tbody>
                {data.pages.map((p) => (
                  <tr key={`${p.siteId}|${p.url}`}>
                    <th scope="row" data-label="Page">
                      <Url url={p.url} />
                    </th>
                    <td data-label="Status">
                      <span className={`badge ${p.statusCode === 200 ? 'ok' : 'bad'}`}>{p.statusCode}</span>
                    </td>
                    <td data-label="Clicks from home">
                      {p.depth == null ? (
                        <span className="badge warn">Not linked</span>
                      ) : p.depth > data.maxDepth ? (
                        <span className="badge warn">{p.depth}</span>
                      ) : (
                        p.depth
                      )}
                    </td>
                    <td data-label="Links to it">{p.inlinks}</td>
                    <td data-label="In sitemap">{p.inSitemap ? 'Yes' : <span className="muted">No</span>}</td>
                    <td data-label="Words">{num.format(p.wordCount)}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </details>
        </div>
      )}

      <div className="card">
        <h4>Speed and Core Web Vitals (mobile)</h4>
        {data.speed.length === 0 ? (
          <p className="muted">
            No PageSpeed results yet. They're taken during each live audit for the home page and the most-linked pages
            (not in sample mode).
          </p>
        ) : (
          <table className="responsive">
            <thead>
              <tr>
                <th scope="col">Page</th>
                <th scope="col">Score</th>
                <th scope="col" title="Largest Contentful Paint: poor above 4 seconds">
                  LCP
                </th>
                <th scope="col" title="Interaction to Next Paint: poor above 500 ms">
                  INP
                </th>
                <th scope="col" title="Cumulative Layout Shift: poor above 0.25">
                  CLS
                </th>
                <th scope="col">Measured by</th>
              </tr>
            </thead>
            <tbody>
              {data.speed.map((s) => (
                <tr key={`${s.siteId}|${s.url}`}>
                  <th scope="row" data-label="Page">
                    <Url url={s.url} />
                    <span className="small muted sg-note">Checked {formatDate(s.checkedUtc)}</span>
                  </th>
                  <td data-label="Score">
                    {s.score == null ? (
                      '—'
                    ) : (
                      <span className={`badge ${s.score >= 90 ? 'ok' : s.score >= 50 ? 'warn' : 'bad'}`}>
                        {s.score}
                      </span>
                    )}
                  </td>
                  <td data-label="LCP">
                    <Vital value={s.lcpMs == null ? null : `${(s.lcpMs / 1000).toFixed(1)}s`} poor={s.lcpPoor} />
                  </td>
                  <td data-label="INP">
                    <Vital value={s.inpMs == null ? null : `${s.inpMs}ms`} poor={s.inpPoor} />
                  </td>
                  <td data-label="CLS">
                    <Vital value={s.cls == null ? null : s.cls.toFixed(2)} poor={s.clsPoor} />
                  </td>
                  <td data-label="Measured by">
                    {s.fieldData ? 'Real visitors' : "Google's lab test"}
                    {s.overall && <span className="small muted"> · {s.overall.toLowerCase()}</span>}
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        )}
        <p className="small muted">{data.note}</p>
      </div>
    </div>
  );
}

function Vital({ value, poor }: { value: string | null; poor: boolean }) {
  if (value == null) return <span className="muted">—</span>;
  return poor ? <span className="badge bad">{value} · poor</span> : <span>{value}</span>;
}

// ---------- Refresh ----------

export function RefreshPanel({ manage }: { manage: boolean }) {
  const load = useLoad(() => getContentRefresh(), []);
  const [busy, setBusy] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [url, setUrl] = useState('');

  async function queue(page: string, reason?: string) {
    setBusy(page);
    setError(null);
    try {
      await queueContentRefresh(page, reason);
      setUrl('');
      load.reload();
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(null);
    }
  }

  const data = load.data;
  const open = data?.items.filter((i) => i.status !== 'dismissed') ?? [];
  return (
    <div className="sg">
      <div className="gx-section-head">
        <div>
          <h3>Content refresh</h3>
          <p>
            Pages losing search clicks, a queue to update them, and the before and after from Search Console once a full
            period has passed.
          </p>
        </div>
      </div>
      <ErrorText error={load.error ?? error} />
      {!data && !load.error && <Skeleton rows={4} variant="table" label="Loading the refresh queue…" />}
      {data && (
        <>
          <div className="card">
            <h4>Losing clicks</h4>
            {!data.hasData ? (
              <p className="muted">No Search Console data yet, so decay can't be measured.</p>
            ) : data.decaying.length === 0 ? (
              <p className="muted">
                No page lost 30% or more of its clicks ({formatDay(data.from)} to {formatDay(data.to)}).
              </p>
            ) : (
              <table className="responsive">
                <thead>
                  <tr>
                    <th scope="col">Page</th>
                    <th scope="col">Clicks before → now</th>
                    <th scope="col">Change</th>
                    <th scope="col">Avg. position</th>
                    {manage && (
                      <th scope="col">
                        <span className="visually-hidden">Actions</span>
                      </th>
                    )}
                  </tr>
                </thead>
                <tbody>
                  {data.decaying.map((d) => (
                    <tr key={d.page}>
                      <th scope="row" data-label="Page">
                        <Url url={d.page} />
                        {d.content && <span className="small muted sg-note">Our content: {d.content.title}</span>}
                      </th>
                      <td data-label="Clicks before → now">
                        {n(d.previousClicks)} → {n(d.clicks)}
                      </td>
                      <td data-label="Change">
                        <span className="badge warn">{d.changePercent}%</span>
                      </td>
                      <td data-label="Avg. position">
                        {pos(d.previousPosition)} → {pos(d.position)}
                      </td>
                      {manage && (
                        <td className="actions">
                          {d.queued ? (
                            <span className="badge neutral">In the queue</span>
                          ) : (
                            <button
                              type="button"
                              className="secondary"
                              disabled={busy !== null}
                              onClick={() =>
                                queue(
                                  d.page,
                                  `Clicks fell ${Math.abs(d.changePercent)}% between the last two 28-day periods.`,
                                )
                              }
                            >
                              {busy === d.page ? 'Queuing…' : 'Queue refresh'}
                            </button>
                          )}
                        </td>
                      )}
                    </tr>
                  ))}
                </tbody>
              </table>
            )}
            {manage && (
              <form
                className="row sg-queue"
                onSubmit={(e) => {
                  e.preventDefault();
                  void queue(url.trim());
                }}
              >
                <div className="field inline grow">
                  <label htmlFor="rf-url">Queue another page</label>
                  <input
                    id="rf-url"
                    type="url"
                    maxLength={2000}
                    value={url}
                    onChange={(e) => setUrl(e.target.value)}
                    placeholder="https://www.kavanii.com.au/…"
                  />
                </div>
                <button type="submit" className="secondary" disabled={busy !== null || !url.trim()}>
                  Queue
                </button>
              </form>
            )}
          </div>

          <h4 className="sg-subhead">Refresh queue</h4>
          {open.length === 0 ? (
            <EmptyState icon="inbox" title="Nothing queued" text="Queue a page above to plan its refresh." />
          ) : (
            <ul className="sg-queue-list">
              {open.map((i) => (
                <RefreshCard key={i.id} item={i} manage={manage} hasCrawl={data.hasCrawl} onChanged={load.reload} />
              ))}
            </ul>
          )}
          <p className="small muted">{data.note}</p>
        </>
      )}
    </div>
  );
}

const nextSteps: Partial<Record<RefreshStatus, { status: RefreshStatus; label: string }[]>> = {
  queued: [
    { status: 'in-progress', label: 'Start' },
    { status: 'refreshed', label: 'Mark refreshed' },
  ],
  'in-progress': [
    { status: 'refreshed', label: 'Mark refreshed' },
    { status: 'queued', label: 'Back to queue' },
  ],
  refreshed: [],
  measured: [],
};

function RefreshCard({
  item,
  manage,
  hasCrawl,
  onChanged,
}: {
  item: RefreshItem;
  manage: boolean;
  hasCrawl: boolean;
  onChanged: () => void;
}) {
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  async function set(status: RefreshStatus) {
    setBusy(true);
    setError(null);
    try {
      await setContentRefreshStatus(item.id, status);
      onChanged();
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  const tone = item.status === 'measured' ? 'ok' : item.status === 'refreshed' ? 'info' : 'neutral';
  return (
    <li className="card sg-item">
      <div className="sg-item-head">
        <span className={`badge ${tone}`}>{refreshStatusLabels[item.status]}</span>
        <Url url={item.url} />
        {item.title && <span className="small muted">{item.title}</span>}
      </div>
      <p className="small">{item.reason}</p>
      <dl className="sg-ba">
        <div>
          <dt>Before</dt>
          <dd>
            {item.beforeClicks == null ? (
              <span className="muted">No Search Console figures</span>
            ) : (
              <>
                {n(item.beforeClicks)} clicks · avg. position {pos(item.beforePosition)}
                <span className="small muted">
                  {' '}
                  ({formatDay(item.beforeFrom)} to {formatDay(item.beforeTo)}
                  {item.peakClicks != null && `; ${n(item.peakClicks)} clicks the period before`})
                </span>
              </>
            )}
          </dd>
        </div>
        <div>
          <dt>After</dt>
          <dd>
            {item.measure ? (
              <>
                {item.measure.summary}
                <span className="small muted">
                  {' '}
                  ({formatDay(item.afterFrom)} to {formatDay(item.afterTo)})
                </span>
              </>
            ) : item.status === 'refreshed' ? (
              <span className="muted">
                Refreshed {formatDay(item.refreshedUtc)}
                {item.refreshedBy && ` by ${item.refreshedBy}`}. The after figures appear once a full 28-day period has
                passed.
              </span>
            ) : (
              <span className="muted">Measured after it's marked refreshed.</span>
            )}
          </dd>
        </div>
      </dl>
      {item.links.length > 0 && (
        <details className="sg-links">
          <summary>Internal link ideas ({item.links.length})</summary>
          <ul>
            {item.links.map((l) => (
              <li key={l.fromUrl}>
                From <Url url={l.fromUrl} />
                {l.fromTitle && <span className="small muted"> ({l.fromTitle})</span>}, link the words{' '}
                <strong>“{l.anchor}”</strong>. <span className="small muted">{l.why}</span>
              </li>
            ))}
          </ul>
          <p className="small muted">
            The audit doesn't keep each page's links, so check the link isn't already there.
          </p>
        </details>
      )}
      {item.links.length === 0 && (item.status === 'queued' || item.status === 'in-progress') && (
        <p className="small muted">
          {hasCrawl
            ? 'No internal link ideas: no other audited page mentions the searches this page is found for.'
            : 'Run an audit to get internal link ideas.'}
        </p>
      )}
      <ErrorText error={error} />
      {manage && (
        <div className="row sg-actions">
          {(nextSteps[item.status] ?? []).map((s) => (
            <button key={s.status} type="button" className="secondary" disabled={busy} onClick={() => set(s.status)}>
              {s.label}
            </button>
          ))}
          {(item.status === 'queued' || item.status === 'in-progress') && (
            <ConfirmButton
              label="Dismiss"
              question="Take this page out of the queue?"
              confirmLabel="Dismiss"
              disabled={busy}
              onConfirm={() => set('dismissed')}
            />
          )}
        </div>
      )}
    </li>
  );
}
