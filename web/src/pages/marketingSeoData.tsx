// SEO → Keywords, DataForSEO part: volume, CPC, difficulty and intent; true Google ranks in Australia by device with
// SERP features and competitors; our own keyword clusters; competitor keywords; and the backlink gap. Every figure is
// DataForSEO's with the date it was fetched. Without a connection nothing is shown, never an estimate.
import { useState } from 'react';
import { errorMessage, formatDate, formatDay } from '../api';
import { EmptyState, ErrorText, Skeleton, useLoad } from './marketingShared';
import {
  getBacklinkGap,
  getCompetitorKeywords,
  getSeoData,
  getSeoDataCompetitors,
  refreshCompetitorKeywords,
  refreshSeoMetrics,
  refreshSeoRanks,
  runBacklinkGap,
  type CompetitorKeywordRow,
  type Device,
  type KeywordMetric,
  type LatestRank,
  type SeoData,
  type TrackedKeywordData,
} from './seoDataApi';
import './marketingSeoData.css';

const num = new Intl.NumberFormat('en-AU');
const n = (v: number | null | undefined) => (v == null ? '—' : num.format(v));
const money = (v: number | null | undefined) => (v == null ? '—' : `$${v.toFixed(2)}`);
const rank = (r: LatestRank | null) => (r == null ? '—' : r.rank == null ? 'Not in top 100' : `${r.rank}`);
const feature = (f: string) => f.replace(/_/g, ' ');

function useAction() {
  const [busy, setBusy] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [note, setNote] = useState<string | null>(null);
  async function run(key: string, action: () => Promise<string | null>) {
    setBusy(key);
    setError(null);
    setNote(null);
    try {
      setNote(await action());
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(null);
    }
  }
  return { busy, error, note, run };
}

export function SeoDataPanel({ manage }: { manage: boolean }) {
  const load = useLoad(() => getSeoData(), []);
  const act = useAction();
  const data = load.data;

  return (
    <div className="sg sd">
      <div className="gx-section-head">
        <div>
          <h3>Keyword data and true rank (DataForSEO)</h3>
          <p>Search volume, cost per click, difficulty and intent for Australia, and where we really rank in Google.</p>
        </div>
        {manage && data?.connected && (
          <div className="sd-actions">
            <button
              type="button"
              className="secondary"
              disabled={act.busy !== null}
              onClick={() =>
                act.run('metrics', async () => {
                  const r = await refreshSeoMetrics();
                  load.reload();
                  return `Updated ${r.updated} keywords.`;
                })
              }
            >
              {act.busy === 'metrics' ? 'Fetching…' : 'Fetch keyword data'}
            </button>
            <button
              type="button"
              className="secondary"
              disabled={act.busy !== null}
              onClick={() =>
                act.run('ranks', async () => {
                  const r = await refreshSeoRanks();
                  load.reload();
                  return r.message ?? `Checked ${r.checked} ranks.`;
                })
              }
            >
              {act.busy === 'ranks' ? 'Checking Google…' : 'Check ranks now'}
            </button>
          </div>
        )}
      </div>
      <ErrorText error={load.error ?? act.error} />
      {act.note && (
        <p className="small" role="status">
          {act.note}
        </p>
      )}
      {!data && !load.error && <Skeleton rows={4} variant="table" label="Loading keyword data…" />}
      {data && !data.connected && (
        <EmptyState
          icon="search"
          title="DataForSEO isn't connected"
          text="Add the API login in Admin → Settings → DataForSEO. Until then there's no search volume, difficulty or true rank here: nothing is estimated."
        />
      )}
      {data?.connected && <Connected data={data} />}
    </div>
  );
}

function Connected({ data }: { data: SeoData }) {
  const [open, setOpen] = useState<string | null>(null);
  return (
    <>
      <p className="small muted">
        This month: US${data.spentUsd.toFixed(2)} of the US$
        {data.budgetUsd.toFixed(2)} budget, {n(data.rankChecks)} of {n(data.maxRankChecks)} rank checks. {data.rankNote}
      </p>

      <div className="card">
        <h4>Monthly limits by feature</h4>
        <p className="small muted">Each feature stops at its own limit. Change them in Admin → Settings → DataForSEO.</p>
        <ul className="small">
          {data.features.map((f) => (
            <li key={f.key}>
              {f.label}: US${f.spentUsd.toFixed(2)} of {f.limitUsd == null ? 'no set limit' : `US$${f.limitUsd.toFixed(2)}`}
            </li>
          ))}
        </ul>
      </div>

      <div className="card">
        <h4>Tracked keywords</h4>
        {data.keywords.length === 0 ? (
          <p className="muted">Track keywords below to see their data and rank.</p>
        ) : (
          <table className="responsive">
            <thead>
              <tr>
                <th scope="col">Keyword</th>
                <th scope="col">Searches / month</th>
                <th scope="col">CPC</th>
                <th scope="col" title="DataForSEO keyword difficulty, 0–100">
                  Difficulty
                </th>
                <th scope="col">Intent</th>
                <th scope="col" title="DataForSEO live check of Google Australia">
                  Rank (desktop)
                </th>
                <th scope="col" title="DataForSEO live check of Google Australia">
                  Rank (mobile)
                </th>
                <th scope="col" title="Search Console average position: not a rank">
                  Avg. position (GSC)
                </th>
                <th scope="col">
                  <span className="visually-hidden">Details</span>
                </th>
              </tr>
            </thead>
            <tbody>
              {data.keywords.map((k) => (
                <KeywordRow
                  key={k.id}
                  k={k}
                  open={open === k.id}
                  onToggle={() => setOpen(open === k.id ? null : k.id)}
                />
              ))}
            </tbody>
          </table>
        )}
      </div>

      {data.clusters.length > 0 && (
        <div className="card">
          <h4>Keyword clusters</h4>
          <p className="small muted">{data.clusterNote}</p>
          <ul className="sd-clusters">
            {data.clusters.map((c) => (
              <li key={c.name}>
                <strong>{c.name}</strong>{' '}
                <span className="muted small">
                  {c.volume == null ? 'no volume data' : `${n(c.volume)} searches / month`}
                  {c.intent ? `, mostly ${c.intent}` : ''}
                </span>
                <div className="small">{c.keywords.join(', ')}</div>
              </li>
            ))}
          </ul>
        </div>
      )}

      {data.suggestions.length > 0 && (
        <div className="card">
          <h4>Suggested keywords</h4>
          <table className="responsive">
            <thead>
              <tr>
                <th scope="col">Keyword</th>
                <th scope="col">Searches / month</th>
                <th scope="col">CPC</th>
                <th scope="col">Difficulty</th>
                <th scope="col">Intent</th>
                <th scope="col">Fetched</th>
              </tr>
            </thead>
            <tbody>
              {data.suggestions.map((s) => (
                <tr key={s.keyword}>
                  <th scope="row" data-label="Keyword">
                    {s.keyword}
                  </th>
                  <MetricCells m={s.metric} />
                  <td data-label="Fetched">{s.metric ? formatDay(s.metric.fetchedUtc) : 'Not yet'}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
    </>
  );
}

function MetricCells({ m }: { m: KeywordMetric | null }) {
  return (
    <>
      <td data-label="Searches / month">{n(m?.searchVolume)}</td>
      <td data-label="CPC">{money(m?.cpc)}</td>
      <td data-label="Difficulty">{n(m?.difficulty)}</td>
      <td data-label="Intent">{m?.intent ?? '—'}</td>
    </>
  );
}

function KeywordRow({ k, open, onToggle }: { k: TrackedKeywordData; open: boolean; onToggle: () => void }) {
  return (
    <>
      <tr>
        <th scope="row" data-label="Keyword">
          {k.keyword}
        </th>
        <MetricCells m={k.metric} />
        <td data-label="Rank (desktop)">{rank(k.desktop)}</td>
        <td data-label="Rank (mobile)">{rank(k.mobile)}</td>
        <td data-label="Avg. position (GSC)">{k.gscPosition == null ? '—' : k.gscPosition.toFixed(1)}</td>
        <td>
          <button type="button" className="link" aria-expanded={open} onClick={onToggle}>
            {open ? 'Hide' : 'Details'}
          </button>
        </td>
      </tr>
      {open && (
        <tr className="sd-detail">
          <td colSpan={9}>
            <KeywordDetail k={k} />
          </td>
        </tr>
      )}
    </>
  );
}

function KeywordDetail({ k }: { k: TrackedKeywordData }) {
  const devices: [Device, LatestRank | null][] = [
    ['desktop', k.desktop],
    ['mobile', k.mobile],
  ];
  return (
    <div className="sd-detail-body">
      <RankHistory history={k.history} />
      {devices.map(([device, r]) => (
        <div key={device}>
          <h5>
            {device === 'desktop' ? 'Desktop' : 'Mobile'}
            {r ? `, ${formatDay(r.date)}` : ''}
          </h5>
          {!r ? (
            <p className="muted small">Not checked yet.</p>
          ) : (
            <>
              <p className="small">
                {r.rank == null
                  ? 'Not in the top 100.'
                  : `Position ${r.rank} (${r.rankAbsolute} counting every result).`}{' '}
                {r.url && (
                  <a href={r.url} target="_blank" rel="noreferrer noopener" className="break">
                    {r.url}
                  </a>
                )}
              </p>
              <p className="small">
                On the page: {r.features.length === 0 ? 'organic results only' : r.features.map(feature).join(', ')}
              </p>
              <ul className="small sd-competitors">
                {r.competitors.map((c) => (
                  <li key={c.domain}>
                    {c.domain}: {c.rank == null ? 'not in top 100' : c.rank}
                    {c.tracked ? '' : ' (top result, not a tracked competitor)'}
                  </li>
                ))}
              </ul>
            </>
          )}
        </div>
      ))}
      {k.metric?.monthly && k.metric.monthly.length > 0 && (
        <p className="small muted">
          Monthly searches: {k.metric.monthly.map((m) => `${m.month} ${n(m.volume)}`).join(', ')} (DataForSEO,{' '}
          {formatDate(k.metric.fetchedUtc)}).
        </p>
      )}
    </div>
  );
}

/** Rank over the last 90 days, desktop solid and mobile dashed; lower is better. Days not in the top 100 are gaps. */
function RankHistory({ history }: { history: TrackedKeywordData['history'] }) {
  if (history.length === 0) return <p className="muted small">No rank history yet.</p>;
  const dates = [...new Set(history.map((h) => h.date))].sort();
  const worst = Math.max(10, ...history.map((h) => h.rank ?? 0));
  const w = 320;
  const h = 90;
  const x = (d: string) => (dates.length === 1 ? w / 2 : (dates.indexOf(d) / (dates.length - 1)) * (w - 20) + 10);
  const y = (r: number) => ((r - 1) / (worst - 1 || 1)) * (h - 20) + 10;
  const line = (device: Device) =>
    history
      .filter((p) => p.device === device && p.rank != null)
      .map((p) => `${x(p.date).toFixed(1)},${y(p.rank!).toFixed(1)}`)
      .join(' ');
  const summary = (['desktop', 'mobile'] as Device[])
    .map((d) => {
      const pts = history.filter((p) => p.device === d);
      const last = pts[pts.length - 1];
      return last ? `${d} ${last.rank ?? 'not in top 100'}` : null;
    })
    .filter(Boolean)
    .join(', ');
  return (
    <figure className="sd-history">
      <svg
        viewBox={`0 0 ${w} ${h}`}
        role="img"
        aria-label={`Rank history since ${formatDay(dates[0])}: latest ${summary}`}
      >
        <line x1="10" x2={w - 10} y1={y(10)} y2={y(10)} className="sd-top10" />
        <polyline points={line('desktop')} className="sd-desktop" />
        <polyline points={line('mobile')} className="sd-mobile" />
      </svg>
      <figcaption className="small muted">
        Rank since {formatDay(dates[0])}: desktop solid, mobile dashed, the line marks the top 10. Latest {summary}.
      </figcaption>
    </figure>
  );
}

// ---------- Competitor keywords and backlink gap ----------

export function SeoCompetitorDataPanel({ manage }: { manage: boolean }) {
  const competitors = useLoad(() => getSeoDataCompetitors(), []);
  const gap = useLoad(() => getBacklinkGap(), []);
  const data = useLoad(() => getSeoData(), []);
  const [selected, setSelected] = useState<string | null>(null);
  const act = useAction();
  if (data.data && !data.data.connected) return null; // the panel above already says it isn't connected

  return (
    <div className="sg sd">
      <div className="card">
        <h4>Competitor keywords</h4>
        <p className="small muted">
          What competitors rank for in Google Australia (DataForSEO). Add competitors with their website under Insights.
        </p>
        <ErrorText error={competitors.error ?? act.error} />
        {act.note && (
          <p className="small" role="status">
            {act.note}
          </p>
        )}
        {!competitors.data && !competitors.error && <Skeleton rows={2} />}
        {competitors.data && competitors.data.items.length === 0 && <p className="muted">No competitors yet.</p>}
        {competitors.data && competitors.data.items.length > 0 && (
          <ul className="sd-comp-list">
            {competitors.data.items.map((c) => (
              <li key={c.id}>
                <button
                  type="button"
                  className="link"
                  aria-expanded={selected === c.id}
                  onClick={() => setSelected(selected === c.id ? null : c.id)}
                  disabled={c.keywords === 0}
                >
                  {c.name}
                </button>{' '}
                <span className="small muted">
                  {c.domain ?? 'no website'}
                  {c.keywords > 0 ? `, ${n(c.keywords)} keywords, ${formatDay(c.fetchedUtc)}` : ''}
                </span>{' '}
                {manage && c.domain && (
                  <button
                    type="button"
                    className="secondary small"
                    disabled={act.busy !== null}
                    onClick={() =>
                      act.run(c.id, async () => {
                        const r = await refreshCompetitorKeywords(c.id);
                        competitors.reload();
                        setSelected(c.id);
                        return `${c.name}: ${r.keywords} keywords.`;
                      })
                    }
                  >
                    {act.busy === c.id ? 'Fetching…' : c.keywords > 0 ? 'Refresh' : 'Fetch keywords'}
                  </button>
                )}
              </li>
            ))}
          </ul>
        )}
        {selected && <CompetitorKeywords id={selected} />}
      </div>

      <div className="card">
        <div className="gx-section-head">
          <div>
            <h4>Backlink gap</h4>
            <p className="small muted">
              Sites that link to our competitors but not to us (DataForSEO). Each becomes a backlink idea in Backlinks.
            </p>
          </div>
          {manage && (
            <button
              type="button"
              className="secondary"
              disabled={act.busy !== null}
              onClick={() =>
                act.run('gap', async () => {
                  const r = await runBacklinkGap();
                  gap.reload();
                  return `${r.added} new backlink ideas.`;
                })
              }
            >
              {act.busy === 'gap' ? 'Comparing…' : 'Find the gap'}
            </button>
          )}
        </div>
        <ErrorText error={gap.error} />
        {gap.data && gap.data.items.length === 0 && <p className="muted">No gap ideas yet.</p>}
        {gap.data && gap.data.items.length > 0 && (
          <table className="responsive">
            <thead>
              <tr>
                <th scope="col">Site</th>
                <th scope="col">Why</th>
                <th scope="col">Status</th>
                <th scope="col">Found</th>
              </tr>
            </thead>
            <tbody>
              {gap.data.items.map((g) => (
                <tr key={g.id}>
                  <th scope="row" data-label="Site">
                    {g.domain}
                  </th>
                  <td data-label="Why" className="small">
                    {g.guidance}
                  </td>
                  <td data-label="Status">{g.status}</td>
                  <td data-label="Found">{formatDay(g.createdUtc)}</td>
                </tr>
              ))}
            </tbody>
          </table>
        )}
      </div>
    </div>
  );
}

function CompetitorKeywords({ id }: { id: string }) {
  const load = useLoad(() => getCompetitorKeywords(id), [id]);
  const rows: CompetitorKeywordRow[] = load.data?.items ?? [];
  return (
    <>
      <ErrorText error={load.error} />
      {!load.data && !load.error && <Skeleton rows={3} variant="table" />}
      {load.data && (
        <table className="responsive">
          <thead>
            <tr>
              <th scope="col">Keyword</th>
              <th scope="col">Their rank</th>
              <th scope="col">Searches / month</th>
              <th scope="col">CPC</th>
              <th scope="col">We track it</th>
            </tr>
          </thead>
          <tbody>
            {rows.slice(0, 100).map((r) => (
              <tr key={r.keyword}>
                <th scope="row" data-label="Keyword">
                  {r.url ? (
                    <a href={r.url} target="_blank" rel="noreferrer noopener">
                      {r.keyword}
                    </a>
                  ) : (
                    r.keyword
                  )}
                </th>
                <td data-label="Their rank">{n(r.rank)}</td>
                <td data-label="Searches / month">{n(r.searchVolume)}</td>
                <td data-label="CPC">{money(r.cpc)}</td>
                <td data-label="We track it">{r.tracked ? 'Yes' : 'No'}</td>
              </tr>
            ))}
          </tbody>
        </table>
      )}
    </>
  );
}
