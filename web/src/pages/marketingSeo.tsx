// The SEO agent (advise-only): overview and switches, site audits and findings, drafted page changes to review and
// export, keyword ideas, backlinks and registered sites. Nothing here publishes to a website.
import { useEffect, useRef, useState, type FormEvent, type ReactNode } from 'react';
import { BacklinkIndexPanel } from './backlinkIndex';
import { errorMessage, formatDate } from '../api';
import { FilterChips, SearchBox } from './coreUi';
import type { Connections } from './marketingApi';
import { SeoTab } from './marketingInsights';
import { OpportunitiesPanel, RefreshPanel, TechnicalPanel } from './marketingSeoGrowth';
import { SeoCompetitorDataPanel, SeoDataPanel } from './marketingSeoData';
import { ConfirmButton, EmptyState, ErrorText, Icon, Skeleton, useLoad } from './marketingShared';
import {
  addSeoSite,
  backlinkStatusLabels,
  checkSeoBacklink,
  decideSeoKeyword,
  decideSeoRecommendation,
  dismissSeoFinding,
  draftSeoRecommendations,
  editSeoRecommendation,
  exportSeoRecommendations,
  fieldLabels,
  getSeoBacklinks,
  getSeoFindings,
  getSeoKeywordIdeas,
  getSeoOverview,
  getSeoRecommendations,
  getSeoRuns,
  importSeoBacklinks,
  readAllSeoAlerts,
  readSeoAlert,
  removeSeoSite,
  reopenSeoFinding,
  runSeoAudit,
  runSeoNow,
  seoOutreachDraft,
  severityLabels,
  suggestSeoBacklinks,
  suggestSeoKeywords,
  updateSeoBacklink,
  updateSeoSettings,
  type BacklinkStatus,
  type DraftPolicy,
  type FindingStatus,
  type RecommendationStatus,
  type SeoBacklink,
  type SeoDraftResult,
  type SeoExportResult,
  type SeoFinding,
  type SeoOverview,
  type SeoRecommendation,
  type Severity,
  type SuggestionStatus,
} from './seoApi';
import './marketingSeo.css';

const subTabs = [
  { id: 'overview', label: 'Overview' },
  { id: 'audit', label: 'Audit & findings' },
  { id: 'recommendations', label: 'Recommendations' },
  { id: 'opportunities', label: 'Opportunities' },
  { id: 'technical', label: 'Technical' },
  { id: 'refresh', label: 'Refresh' },
  { id: 'keywords', label: 'Keywords' },
  { id: 'backlinks', label: 'Backlinks' },
  { id: 'sites', label: 'Sites' },
] as const;
type SubTab = (typeof subTabs)[number]['id'];

/** The SEO tab of Marketing: the agent's areas. Search Console and tracked keywords live under Keywords. */
export function SeoAgentTab({ conn, manage, sub }: { conn: Connections; manage: boolean; sub?: string }) {
  const tab: SubTab = subTabs.some((t) => t.id === sub) ? (sub as SubTab) : 'overview';
  const overview = useLoad(() => getSeoOverview(), []);
  const data = overview.data;

  return (
    <section aria-labelledby="seo-agent-title" className="seo">
      <div className="gx-section-head">
        <div>
          <h2 id="seo-agent-title">SEO</h2>
          <p>Audits your registered sites and suggests fixes for you to approve. It never changes a website itself.</p>
        </div>
      </div>
      {data?.sampleMode && (
        <p className="notice warn seo-sample-note" role="status">
          <strong>Sample mode.</strong> Audits use a built-in demo site, not the internet. Everything it finds is marked
          Sample and is never exported.
        </p>
      )}
      {data?.settings.paused && (
        <p className="notice warn" role="status">
          <Icon name="pause" size={16} /> SEO work is paused. Nothing runs, automatically or by hand, until it's resumed
          in Overview.
        </p>
      )}
      <nav aria-label="SEO sections" className="seo-subtabs">
        {subTabs.map((t) => (
          <a key={t.id} href={`#/marketing/seo/${t.id}`} aria-current={tab === t.id ? 'page' : undefined}>
            {t.label}
            {t.id === 'recommendations' && data && data.counts.toReview > 0 && (
              <span className="seo-count" aria-label={`${data.counts.toReview} to review`}>
                {data.counts.toReview}
              </span>
            )}
          </a>
        ))}
      </nav>
      <ErrorText error={overview.error} />
      {!data && !overview.error && <Skeleton rows={4} variant="cards" label="Loading SEO…" />}
      {data && (
        <>
          {tab === 'overview' && <OverviewPanel data={data} manage={manage} onChanged={overview.reload} />}
          {tab === 'audit' && <AuditPanel data={data} manage={manage} onChanged={overview.reload} />}
          {tab === 'recommendations' && (
            <RecommendationsPanel data={data} manage={manage} onChanged={overview.reload} />
          )}
          {tab === 'keywords' && (
            <>
              <KeywordIdeasPanel data={data} manage={manage} />
              <SeoDataPanel manage={manage} />
              <SeoTab conn={conn} manage={manage} />
              <SeoCompetitorDataPanel manage={manage} />
            </>
          )}
          {tab === 'opportunities' && <OpportunitiesPanel manage={manage} />}
          {tab === 'technical' && <TechnicalPanel />}
          {tab === 'refresh' && <RefreshPanel manage={manage} />}
          {tab === 'backlinks' && <BacklinksPanel data={data} manage={manage} onChanged={overview.reload} />}
          {tab === 'sites' && <SitesPanel data={data} manage={manage} onChanged={overview.reload} />}
        </>
      )}
    </section>
  );
}

interface PanelProps {
  data: SeoOverview;
  manage: boolean;
  onChanged: () => void;
}

/** Choose which registered site to work on (hidden when there's only one). */
function SitePicker({
  data,
  value,
  onChange,
  id,
}: {
  data: SeoOverview;
  value: string;
  onChange: (v: string) => void;
  id: string;
}) {
  if (data.sites.length < 2) return null;
  return (
    <div className="field inline">
      <label htmlFor={id}>Site</label>
      <select id={id} value={value} onChange={(e) => onChange(e.target.value)}>
        {data.sites.map((s) => (
          <option key={s.id} value={s.id}>
            {s.name}
          </option>
        ))}
      </select>
    </div>
  );
}

/** <paramref name="onSites"/>: shown on the Sites page itself, under the form, so no "Go to Sites". */
function NoSites({ manage, onSites = false }: { manage: boolean; onSites?: boolean }) {
  return (
    <EmptyState
      icon="globe"
      title="No sites registered yet"
      text={
        onSites
          ? manage
            ? 'Register your website above (its name and https address) to audit it and check its backlinks.'
            : 'Ask a Marketing lead to register your website here.'
          : manage
            ? 'Only registered sites can be audited. Add your website under Sites to get started.'
            : 'Only registered sites can be audited. Ask a Marketing lead to add your website under Sites.'
      }
      action={
        manage &&
        !onSites && (
          <a className="button primary" href="#/marketing/seo/sites">
            Go to Sites
          </a>
        )
      }
    />
  );
}

function useBusy() {
  const [busy, setBusy] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);
  async function run<T>(key: string, work: () => Promise<T>): Promise<T | undefined> {
    setBusy(key);
    setError(null);
    try {
      return await work();
    } catch (e) {
      setError(errorMessage(e));
      return undefined;
    } finally {
      setBusy(null);
    }
  }
  return { busy, error, setError, run };
}

function CopyButton({ text, label }: { text: string; label: string }) {
  const [done, setDone] = useState<string | null>(null);
  async function copy() {
    try {
      await navigator.clipboard.writeText(text);
      setDone('Copied');
    } catch {
      setDone("Couldn't copy. Select the text and copy it yourself.");
    }
    window.setTimeout(() => setDone(null), 2500);
  }
  return (
    <>
      <button type="button" className="secondary seo-icon-btn" onClick={copy} aria-label={label} title={label}>
        <Icon name="copy" size={16} />
      </button>
      {done && (
        <span className="small muted" role="status">
          {done}
        </span>
      )}
    </>
  );
}

// ---------- Overview ----------

function OverviewPanel({ data, manage, onChanged }: PanelProps) {
  const s = data.settings;
  const { busy, error, run } = useBusy();
  const [brand, setBrand] = useState(s.brandInfo ?? '');
  const [result, setResult] = useState<string | null>(null);

  async function save(input: Parameters<typeof updateSeoSettings>[0], key: string) {
    if (await run(key, () => updateSeoSettings(input))) onChanged();
  }

  async function runNow() {
    const r = await run('run', () => runSeoNow());
    if (!r) return;
    setResult(
      `Done: ${r.sitesAudited} site${r.sitesAudited === 1 ? '' : 's'} audited, ${r.newFindings} new findings, ` +
        `${r.drafted} suggestions drafted (${r.autoApproved} auto-approved), ${r.backlinksChecked} backlinks checked ` +
        `(${r.backlinksLost} lost).${r.note ? ` ${r.note}` : ''}`,
    );
    onChanged();
  }

  const open = data.sites.reduce(
    (t, site) => ({
      high: t.high + site.open.high,
      medium: t.medium + site.open.medium,
      low: t.low + site.open.low,
    }),
    { high: 0, medium: 0, low: 0 },
  );

  return (
    <div className="seo-stack">
      <ul className="stats seo-stats">
        <Stat
          label="Open findings"
          value={data.counts.findingsOpen}
          note={`${data.counts.highOpen} high`}
          href="#/marketing/seo/audit"
          extra={<SeverityBar open={open} />}
        />
        <Stat label="To review" value={data.counts.toReview} href="#/marketing/seo/recommendations" />
        <Stat label="Approved, not exported" value={data.counts.approved} href="#/marketing/seo/recommendations" />
        <Stat
          label="Live backlinks"
          value={data.counts.backlinksLive}
          note={`${data.counts.backlinksLost} lost`}
          href="#/marketing/seo/backlinks"
        />
      </ul>

      <NextSteps data={data} />

      <div className="seo-two">
        <div className="card">
          <h3>How the agent works</h3>
          <ErrorText error={error} />
          <div className="seo-setting">
            <div>
              <p className="seo-setting-label">
                <span className={`seo-dot ${s.paused ? 'warn' : 'ok'}`} aria-hidden="true" /> SEO work
              </p>
              <p className="small muted">
                {s.paused ? 'Paused: audits, drafts and checks are all stopped.' : 'Running normally.'}
              </p>
            </div>
            {manage &&
              (s.paused ? (
                <button
                  type="button"
                  className="primary"
                  disabled={busy !== null}
                  onClick={() => save({ paused: false }, 'pause')}
                >
                  Resume
                </button>
              ) : (
                <ConfirmButton
                  label={
                    <>
                      <Icon name="pause" size={16} /> Pause
                    </>
                  }
                  question="Pause all SEO work? Nothing will run until you resume."
                  confirmLabel="Pause"
                  onConfirm={() => save({ paused: true }, 'pause')}
                />
              ))}
          </div>

          <fieldset className="seo-fieldset" disabled={!manage || busy !== null}>
            <legend className="seo-setting-label">Mode</legend>
            <div className="seo-segment">
              {(
                [
                  ['manual', 'Manual', 'Runs only when you press a button.'],
                  ['auto', 'Auto', 'Audits, drafts suggestions and checks backlinks overnight.'],
                ] as const
              ).map(([value, label, hint]) => (
                <label key={value} className="seo-segment-option">
                  <input
                    type="radio"
                    name="seo-mode"
                    checked={s.mode === value}
                    onChange={() => save({ mode: value }, 'mode')}
                  />
                  <span>
                    <strong>{label}</strong>
                    <span className="small muted">{hint}</span>
                  </span>
                </label>
              ))}
            </div>
          </fieldset>

          {s.mode === 'auto' && (
            <div className="row">
              <div className="field inline">
                <label htmlFor="seo-freq">How often</label>
                <select
                  id="seo-freq"
                  value={s.frequency}
                  disabled={!manage || busy !== null}
                  onChange={(e) => save({ frequency: e.target.value as 'daily' | 'weekly' }, 'freq')}
                >
                  <option value="daily">Daily</option>
                  <option value="weekly">Weekly</option>
                </select>
              </div>
              <div className="field inline">
                <label htmlFor="seo-policy">Drafted changes</label>
                <select
                  id="seo-policy"
                  value={s.draftPolicy}
                  disabled={!manage || busy !== null}
                  onChange={(e) => save({ draftPolicy: e.target.value as DraftPolicy }, 'policy')}
                >
                  <option value="draft-only">Draft only (you approve everything)</option>
                  <option value="auto-approve-gaps">Auto-approve gaps (missing titles and descriptions only)</option>
                </select>
              </div>
            </div>
          )}
          <p className="small muted">
            Headings, keywords and sample items are never approved automatically. Automatic actions show in the audit
            log as auto-seo.
          </p>
          {manage && (
            <div className="row">
              <button
                type="button"
                className="secondary"
                disabled={busy !== null || s.paused || data.sites.length === 0}
                onClick={runNow}
              >
                {busy === 'run' ? 'Running…' : 'Run now'}
              </button>
            </div>
          )}
          {result && (
            <p className="notice ok" role="status">
              {result}
            </p>
          )}
          <p className="small muted">
            Last automatic run: {s.lastAutoRunUtc ? formatDate(s.lastAutoRunUtc) : 'never'}
            {s.lastAutoRunSummary ? `. ${s.lastAutoRunSummary}` : ''}
          </p>
        </div>

        <div className="card">
          <h3>About the brand</h3>
          <p className="small muted">
            A few lines on what you offer, who it's for and where. Used for keyword ideas. Don't include customer
            details.
          </p>
          <form
            onSubmit={(e) => {
              e.preventDefault();
              save({ brandInfo: brand }, 'brand');
            }}
          >
            <div className="field">
              <label htmlFor="seo-brand">Brand description</label>
              <textarea
                id="seo-brand"
                rows={4}
                maxLength={2000}
                value={brand}
                disabled={!manage}
                onChange={(e) => setBrand(e.target.value)}
                placeholder="Practice management software for allied health clinics across Australia…"
              />
            </div>
            {manage && (
              <button type="submit" className="secondary" disabled={busy !== null || brand === (s.brandInfo ?? '')}>
                {busy === 'brand' ? 'Saving…' : 'Save'}
              </button>
            )}
          </form>
          <h3 className="seo-gap">Organic leads by landing page</h3>
          <p className="small muted">{data.organicAttribution.reason}</p>
        </div>
      </div>

      <Alerts data={data} manage={manage} onChanged={onChanged} />
    </div>
  );
}

function Stat({
  label,
  value,
  note,
  href,
  extra,
}: {
  label: string;
  value: number;
  note?: string;
  href: string;
  extra?: ReactNode;
}) {
  return (
    <li className="stat">
      <a href={href} className="seo-stat-link">
        <span className="stat-label">{label}</span>
        <span className="stat-value">{value}</span>
        {note && <span className="small muted">{note}</span>}
        {extra}
      </a>
    </li>
  );
}

/** Open findings split by severity, as one bar. */
function SeverityBar({ open }: { open: { high: number; medium: number; low: number } }) {
  const total = open.high + open.medium + open.low;
  if (total === 0) return null;
  return (
    <span
      className="seo-sevbar"
      role="img"
      aria-label={`${open.high} high, ${open.medium} medium, ${open.low} low`}
      title={`${open.high} high · ${open.medium} medium · ${open.low} low`}
    >
      {(['high', 'medium', 'low'] as Severity[]).map((sev) =>
        open[sev] > 0 ? (
          <span key={sev} className={`seo-sevbar-${sev}`} style={{ width: `${(open[sev] / total) * 100}%` }} />
        ) : null,
      )}
    </span>
  );
}

/** The few things worth doing now, in order, each one click away. */
function NextSteps({ data }: { data: SeoOverview }) {
  const c = data.counts;
  const steps: {
    done: boolean;
    icon: 'globe' | 'alert' | 'sparkles' | 'send' | 'edit' | 'users';
    title: string;
    text: string;
    href: string;
    action: string;
  }[] = [
    {
      done: data.sites.length > 0,
      icon: 'globe',
      title: 'Register your website',
      text:
        data.sites.length > 0
          ? `${data.sites.length} site${data.sites.length === 1 ? '' : 's'} registered.`
          : 'Only registered sites can be audited.',
      href: '#/marketing/seo/sites',
      action: 'Add a site',
    },
    {
      done: c.highOpen === 0,
      icon: 'alert',
      title:
        c.highOpen > 0
          ? `Fix ${c.highOpen} high-priority finding${c.highOpen === 1 ? '' : 's'}`
          : 'No high-priority findings',
      text:
        c.highOpen > 0
          ? 'These stop pages being found or shown well in Google.'
          : 'Run the audit again after changes to the site.',
      href: '#/marketing/seo/audit',
      action: 'See findings',
    },
    {
      done: c.toReview === 0,
      icon: 'sparkles',
      title:
        c.toReview > 0
          ? `Review ${c.toReview} suggested change${c.toReview === 1 ? '' : 's'}`
          : 'Nothing waiting for review',
      text: 'Approve, edit or reject drafted titles, descriptions and headings.',
      href: '#/marketing/seo/recommendations',
      action: 'Review',
    },
    {
      done: c.approved === 0,
      icon: 'send',
      title:
        c.approved > 0
          ? `Send ${c.approved} approved change${c.approved === 1 ? '' : 's'} to the web team`
          : 'No approved changes to send',
      text: 'Export them as a list; nothing changes on the website by itself.',
      href: '#/marketing/seo/recommendations',
      action: 'Export',
    },
    {
      done: !!data.settings.brandInfo?.trim(),
      icon: 'edit',
      title: 'Describe the brand',
      text: 'A few lines on what you offer and who for. Used for keyword ideas.',
      href: '#seo-brand',
      action: 'Write it',
    },
    {
      done: c.backlinksLive > 0,
      icon: 'users',
      title: 'Earn your first backlinks',
      text: 'Find sites that link to businesses like yours and track the links.',
      href: '#/marketing/seo/backlinks',
      action: 'Start',
    },
  ];
  const left = steps.filter((s) => !s.done).length;
  return (
    <div className="card seo-next">
      <div className="seo-card-head">
        <h3>What to do next</h3>
        <span className="small muted">
          {left === 0 ? 'All done. Nice work.' : `${steps.length - left} of ${steps.length} done`}
        </span>
      </div>
      <span className="seo-progress" aria-hidden="true">
        <span style={{ width: `${((steps.length - left) / steps.length) * 100}%` }} />
      </span>
      <ol className="seo-next-list">
        {steps.map((s) => (
          <li key={s.title} className={s.done ? 'done' : ''}>
            <span className="seo-next-icon" aria-hidden="true">
              <Icon name={s.done ? 'check' : s.icon} size={16} />
            </span>
            <span className="seo-next-text">
              <strong>{s.title}</strong>
              <span className="small muted">{s.text}</span>
            </span>
            {!s.done &&
              (s.href.startsWith('#seo-') ? (
                <button
                  type="button"
                  className="secondary"
                  onClick={() => document.getElementById(s.href.slice(1))?.focus()}
                >
                  {s.action}
                </button>
              ) : (
                <a className="button secondary" href={s.href}>
                  {s.action}
                </a>
              ))}
            {s.done && <span className="visually-hidden">Done</span>}
          </li>
        ))}
      </ol>
    </div>
  );
}

const alertLabels: Record<string, string> = {
  'high-finding': 'High-severity finding',
  'broken-link': 'Broken link',
  'lost-backlink': 'Lost backlink',
};

/** Alerts with the same message (one per page) are shown once, with how many there are. */
function Alerts({ data, manage, onChanged }: PanelProps) {
  const { busy, error, run } = useBusy();
  const [showAll, setShowAll] = useState(false);
  const groups = [
    ...data.alerts
      .reduce((m, a) => {
        const key = `${a.kind}|${a.message}`;
        m.set(key, [...(m.get(key) ?? []), a]);
        return m;
      }, new Map<string, typeof data.alerts>())
      .values(),
  ];
  const shown = showAll ? groups : groups.slice(0, 5);

  async function markRead(ids: string[]) {
    await run(ids[0], async () => {
      for (const id of ids) await readSeoAlert(id);
      return true;
    });
    onChanged();
  }

  return (
    <div className="card">
      <div className="seo-card-head">
        <h3>Alerts {data.alerts.length > 0 && <span className="seo-count">{data.alerts.length}</span>}</h3>
        {manage && data.alerts.length > 0 && (
          <button
            type="button"
            className="secondary"
            disabled={busy !== null}
            onClick={async () => (await run('all', () => readAllSeoAlerts()), onChanged())}
          >
            Mark all as read
          </button>
        )}
      </div>
      <ErrorText error={error} />
      {data.alerts.length === 0 ? (
        <p className="muted">No new alerts. New high-severity findings, broken links and lost backlinks show here.</p>
      ) : (
        <>
          <ul className="seo-alerts">
            {shown.map((g) => {
              const a = g[0];
              const pages = g.map((x) => x.url).filter((u): u is string => !!u);
              return (
                <li key={a.id}>
                  <span className={`badge ${a.kind === 'lost-backlink' ? 'warn' : 'bad'}`}>
                    {alertLabels[a.kind] ?? a.kind}
                  </span>
                  {a.isSample && <span className="badge neutral">Sample</span>}
                  <span className="seo-alert-text">
                    {a.message}
                    <span className="small muted">
                      {' '}
                      {g.length > 1 ? `${g.length} pages · ` : ''}
                      {formatDate(a.createdUtc)}
                    </span>
                    {pages.length > 0 && (
                      <details className="seo-alert-pages">
                        <summary className="small">
                          {pages.length === 1 ? 'Show page' : `Show ${pages.length} pages`}
                        </summary>
                        <ul className="small">
                          {pages.map((u) => (
                            <li key={u} className="break">
                              <a href={u} target="_blank" rel="noreferrer noopener">
                                {u}
                              </a>
                            </li>
                          ))}
                        </ul>
                      </details>
                    )}
                  </span>
                  {manage && (
                    <button
                      type="button"
                      className="secondary"
                      disabled={busy !== null}
                      onClick={() => markRead(g.map((x) => x.id))}
                    >
                      {busy === a.id ? 'Marking…' : 'Mark read'}
                    </button>
                  )}
                </li>
              );
            })}
          </ul>
          {groups.length > 5 && (
            <button type="button" className="seo-linkbtn" onClick={() => setShowAll((v) => !v)}>
              {showAll ? 'Show fewer' : `Show ${groups.length - 5} more`}
            </button>
          )}
        </>
      )}
    </div>
  );
}

// ---------- Audit & findings ----------

const severityTone: Record<Severity, string> = {
  high: 'bad',
  medium: 'warn',
  low: 'info',
};

/** Each kind of finding: a plain name and how to fix it. */
const checkInfo: Record<string, { label: string; fix: string }> = {
  'robots-missing': {
    label: 'No robots.txt',
    fix: 'Add a robots.txt file at the site root that points to your sitemap.',
  },
  'robots-unreachable': {
    label: "robots.txt can't be read",
    fix: 'Make sure /robots.txt loads for everyone and answers quickly.',
  },
  'robots-blocks-all': {
    label: 'robots.txt blocks every page',
    fix: 'Remove "Disallow: /" unless the whole site should be hidden from search.',
  },
  'sitemap-missing': {
    label: 'No sitemap',
    fix: 'Publish /sitemap.xml (most website builders can do this) and list it in robots.txt.',
  },
  'title-missing': {
    label: 'Missing page title',
    fix: 'Give every page a unique title of about 30–60 characters.',
  },
  'title-long': {
    label: 'Page title too long',
    fix: 'Shorten the title to under 60 characters, with the key words first.',
  },
  'title-short': {
    label: 'Page title too short',
    fix: 'Write a fuller title that says what the page offers.',
  },
  'title-duplicate': {
    label: 'Same title on several pages',
    fix: 'Make each title unique so Google can tell the pages apart.',
  },
  'meta-missing': {
    label: 'Missing meta description',
    fix: 'Add a 120–155 character summary that makes people want to click.',
  },
  'meta-long': {
    label: 'Meta description too long',
    fix: 'Trim it to about 155 characters so it isn’t cut off in results.',
  },
  'meta-short': {
    label: 'Meta description too short',
    fix: 'Expand it to about 120–155 characters.',
  },
  'meta-duplicate': {
    label: 'Same description on several pages',
    fix: 'Write a unique description for each page.',
  },
  'h1-missing': {
    label: 'No main heading (H1)',
    fix: 'Add one clear H1 heading near the top of the page.',
  },
  'h1-multiple': {
    label: 'More than one H1',
    fix: 'Keep a single H1 and make the others H2 or H3.',
  },
  'canonical-missing': {
    label: 'No canonical link',
    fix: 'Add <link rel="canonical"> pointing at the page’s preferred address.',
  },
  'canonical-offsite': {
    label: 'Canonical points to another site',
    fix: 'Point the canonical link at this site unless that’s intended.',
  },
  noindex: {
    label: 'Hidden from Google (noindex)',
    fix: 'Remove the noindex tag if the page should appear in search.',
  },
  'image-alt': {
    label: 'Images without alt text',
    fix: 'Describe each meaningful image in its alt text.',
  },
  'thin-content': {
    label: 'Not much text',
    fix: 'Add useful detail: what it is, who it’s for, common questions.',
  },
  'jsonld-missing': {
    label: 'No structured data',
    fix: 'Add Organization or Product JSON-LD so Google understands the page.',
  },
  'viewport-missing': {
    label: 'Not set up for mobile',
    fix: 'Add <meta name="viewport" content="width=device-width, initial-scale=1">.',
  },
  'lang-missing': {
    label: 'Page language not set',
    fix: 'Add lang="en-AU" to the <html> tag.',
  },
  'open-graph-missing': {
    label: 'No social share details',
    fix: 'Add og:title and og:description so shared links look good.',
  },
  'broken-link': {
    label: 'Broken links',
    fix: 'Fix or remove links to pages that don’t load.',
  },
  'page-error': {
    label: 'Pages that fail to load',
    fix: 'Fix the page, or redirect it to one that works.',
  },
  'redirect-chain': {
    label: 'Redirect chains',
    fix: 'Link straight to the final address.',
  },
  'offsite-redirect': {
    label: 'Redirects to another website',
    fix: 'Check the redirect is intended.',
  },
  'blocked-address': {
    label: 'Address we won’t check',
    fix: 'The address points to a private network, so it was skipped for safety.',
  },
  'redirect-loop': { label: 'Redirect loops', fix: 'Change the redirect so it ends on a page that loads.' },
  'canonical-other': {
    label: 'Canonical points to another page',
    fix: 'Point the canonical at the page itself unless it really is a duplicate.',
  },
  'orphan-page': { label: 'Pages nothing links to', fix: 'Link to them from related pages or the menu.' },
  'deep-page': { label: 'Pages buried deep', fix: 'Link to them from the home page or a top-level page.' },
  'sitemap-invalid': { label: 'Sitemap not valid', fix: 'Publish a valid XML sitemap and submit it in Search Console.' },
  'sitemap-bad-url': {
    label: 'Sitemap lists the wrong addresses',
    fix: 'List only final, indexable, canonical addresses that load.',
  },
  'no-https': { label: 'Not on HTTPS', fix: 'Serve the site over HTTPS and redirect http:// to https://.' },
  'ssl-invalid': { label: 'Security certificate problem', fix: 'Renew or reissue the certificate.' },
  'ssl-expiring': { label: 'Security certificate expiring', fix: 'Renew it, or check auto-renewal is working.' },
  'slow-page': { label: 'Slow on mobile', fix: 'Compress images, defer scripts and cache static files.' },
  'needs-javascript': {
    label: 'Needs JavaScript to show content',
    fix: 'Put the main text in the page HTML (server-side or pre-rendering) so crawlers can read it.',
  },
  'ai-search-blocked': {
    label: 'AI discoverability: AI search crawlers blocked',
    fix: 'Allow OAI-SearchBot and PerplexityBot in robots.txt. Blocking training bots is a separate choice.',
  },
  'ai-policy-inconsistent': {
    label: 'AI discoverability: mixed AI crawler rules',
    fix: 'Allow AI search crawlers; block training crawlers only if you want to.',
  },
  'ai-opt-out': {
    label: 'AI discoverability: page opts out of AI (noai)',
    fix: 'Remove noai or noimageai if the page should be quoted in AI answers.',
  },
  'ai-llms-missing': {
    label: 'AI discoverability: no llms.txt',
    fix: 'Publish /llms.txt. You can draft one in AI visibility.',
  },
  'ai-no-structured-data': {
    label: 'AI discoverability: no structured data',
    fix: 'Add JSON-LD. Pages published from the studio include it automatically.',
  },
  'poor-core-web-vitals': {
    label: 'Poor Core Web Vitals',
    fix: 'Fix the metric shown: LCP (faster server, smaller hero image), INP (less JavaScript), CLS (set image sizes).',
  },
};

const checkLabel = (check: string) => checkInfo[check]?.label ?? check.replace(/-/g, ' ');

function elapsed(fromMs: number, nowMs: number): string {
  const s = Math.max(0, Math.round((nowMs - fromMs) / 1000));
  return `${Math.floor(s / 60)}:${String(s % 60).padStart(2, '0')}`;
}

function useNow(active: boolean): number {
  const [now, setNow] = useState(() => Date.now());
  useEffect(() => {
    if (!active) return;
    const t = window.setInterval(() => setNow(Date.now()), 1000);
    return () => window.clearInterval(t);
  }, [active]);
  return now;
}

function AuditPanel({ data, manage, onChanged }: PanelProps) {
  const [siteId, setSiteId] = useState(data.sites[0]?.id ?? '');
  const [status, setStatus] = useState<FindingStatus>('open');
  const [severity, setSeverity] = useState<'' | Severity>('');
  const [find, setFind] = useState('');
  const findings = useLoad(
    () => (siteId ? getSeoFindings({ siteId, status }) : Promise.resolve(null)),
    [siteId, status],
  );
  const runs = useLoad(() => (siteId ? getSeoRuns(siteId) : Promise.resolve(null)), [siteId]);
  const { busy, error, run } = useBusy();
  const [ran, setRan] = useState<{ ok: boolean; text: string } | null>(null);
  const [startedAt, setStartedAt] = useState<number | null>(null);
  const last = runs.data?.items[0];
  const otherRunning = busy !== 'audit' && last?.status === 'running';
  const now = useNow(busy === 'audit' || otherRunning);

  // An audit started elsewhere (or automatically) is still going: check back every few seconds.
  useEffect(() => {
    if (!otherRunning) return;
    const t = window.setInterval(() => {
      runs.reload();
      findings.reload();
    }, 5000);
    return () => window.clearInterval(t);
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [otherRunning]);
  const wasRunning = useRef(false);
  useEffect(() => {
    if (wasRunning.current && !otherRunning) onChanged();
    wasRunning.current = otherRunning;
  }, [otherRunning, onChanged]);

  if (data.sites.length === 0) return <NoSites manage={manage} />;

  async function audit() {
    setRan(null);
    setStartedAt(Date.now());
    const r = await run('audit', () => runSeoAudit(siteId));
    setStartedAt(null);
    runs.reload();
    if (!r) return;
    setRan(
      r.status === 'done'
        ? {
            ok: true,
            text:
              `Audit finished: ${r.pagesCrawled} pages checked, ${r.newFindings} new finding${r.newFindings === 1 ? '' : 's'}, ` +
              `${r.findingsOpen} open in total.`,
          }
        : { ok: false, text: r.error ?? 'The audit stopped early.' },
    );
    findings.reload();
    onChanged();
  }

  const q = find.trim().toLowerCase();
  const items = (findings.data?.items ?? []).filter(
    (f) =>
      (!severity || f.severity === severity) &&
      (!q ||
        f.pageUrl.toLowerCase().includes(q) ||
        f.message.toLowerCase().includes(q) ||
        checkLabel(f.check).toLowerCase().includes(q)),
  );
  const groups = [
    ...items
      .reduce((m, f) => m.set(f.check, [...(m.get(f.check) ?? []), f]), new Map<string, SeoFinding[]>())
      .entries(),
  ]
    .map(([check, list]) => ({ check, list, severity: list[0].severity }))
    .sort(
      (a, b) =>
        ['high', 'medium', 'low'].indexOf(a.severity) - ['high', 'medium', 'low'].indexOf(b.severity) ||
        b.list.length - a.list.length,
    );
  const site = data.sites.find((s) => s.id === siteId);
  const running = busy === 'audit';

  return (
    <div className="seo-stack">
      <div className="card seo-run">
        <div className="seo-run-main">
          <SitePicker data={data} value={siteId} onChange={setSiteId} id="seo-audit-site" />
          <div className="seo-run-status">
            {running ? (
              <>
                <span className="badge info">Auditing</span>
                <span>
                  Reading {site?.name ?? 'the site'}… <strong>{startedAt ? elapsed(startedAt, now) : ''}</strong>
                </span>
              </>
            ) : !last ? (
              <span className="muted">Not audited yet.</span>
            ) : last.status === 'running' ? (
              <>
                <span className="badge info">Running</span>
                <span>
                  Started by {last.startedBy} {elapsed(Date.parse(last.startedUtc), now)} ago. This page updates when it
                  finishes.
                </span>
              </>
            ) : last.status === 'failed' ? (
              <>
                <span className="badge bad">Didn't finish</span>
                <span>
                  {formatDate(last.startedUtc)} by {last.startedBy}. {last.error ?? 'It stopped part way.'}
                </span>
              </>
            ) : (
              <>
                <span className="badge ok">Done</span>
                <span>
                  {formatDate(last.startedUtc)} by {last.startedBy}: <strong>{last.pagesCrawled}</strong> pages checked,{' '}
                  {last.newFindings} new finding
                  {last.newFindings === 1 ? '' : 's'}
                  {last.isSample ? ' (sample)' : ''}.
                </span>
              </>
            )}
          </div>
          {manage && (
            <button
              type="button"
              className="primary"
              disabled={busy !== null || data.settings.paused || last?.status === 'running'}
              onClick={audit}
            >
              <Icon name="search" size={16} /> {running ? 'Auditing…' : last ? 'Run audit again' : 'Run audit'}
            </button>
          )}
        </div>
        {(running || otherRunning) && <span className="seo-indeterminate" aria-hidden="true" />}
        <p className="small muted">
          {running
            ? 'Checks up to 50 pages, a moment apart, so it usually takes under a minute. Stay on this page until it finishes.'
            : 'Reads up to the page limit on this site only, follows robots.txt, waits between pages and doesn’t run JavaScript.'}
        </p>
      </div>
      <ErrorText error={error ?? findings.error} />
      {ran && (
        <p className={`notice ${ran.ok ? 'ok' : 'warn'}`} role="status">
          {ran.text}
        </p>
      )}

      <div className="seo-toolbar">
        <FilterChips
          label="Finding status"
          value={status}
          onChange={(v) => setStatus(v as FindingStatus)}
          options={[
            { value: 'open', label: 'Open' },
            { value: 'dismissed', label: 'Dismissed' },
            { value: 'resolved', label: 'Resolved' },
          ]}
        />
        {findings.data && (
          <FilterChips
            label="Severity"
            value={severity}
            onChange={(v) => setSeverity(v as '' | Severity)}
            options={[
              { value: '', label: 'All', count: findings.data.items.length },
              {
                value: 'high',
                label: 'High',
                count: findings.data.counts.high,
              },
              {
                value: 'medium',
                label: 'Medium',
                count: findings.data.counts.medium,
              },
              { value: 'low', label: 'Low', count: findings.data.counts.low },
            ]}
          />
        )}
        <SearchBox
          id="seo-find"
          label="Search findings"
          placeholder="Search pages or issues"
          value={find}
          onChange={setFind}
        />
      </div>

      {!findings.data && !findings.error && <Skeleton rows={4} variant="cards" label="Loading findings…" />}
      {findings.data && items.length === 0 && (
        <EmptyState
          icon={q ? 'search' : 'check'}
          title={q ? 'No findings match' : status === 'open' ? 'No open findings' : `No ${status} findings`}
          text={
            q
              ? 'Try another word, or clear the search.'
              : status !== 'open'
                ? undefined
                : last?.status === 'done'
                  ? 'Nice work. Run the audit again after changes to the site.'
                  : 'Run an audit to check this site.'
          }
        />
      )}
      {groups.length > 0 && (
        <p className="small muted">
          {items.length} finding{items.length === 1 ? '' : 's'} in {groups.length} kind{groups.length === 1 ? '' : 's'}{' '}
          of issue. Open one to see the pages.
        </p>
      )}
      <div className="seo-groups">
        {groups.map((g) => (
          <FindingGroup
            key={g.check}
            check={g.check}
            severity={g.severity}
            list={g.list}
            manage={manage}
            paused={data.settings.paused}
            onChanged={() => {
              findings.reload();
              onChanged();
            }}
          />
        ))}
      </div>
    </div>
  );
}

/** One kind of issue: how to fix it, and the pages that have it. */
function FindingGroup({
  check,
  severity,
  list,
  manage,
  paused,
  onChanged,
}: {
  check: string;
  severity: Severity;
  list: SeoFinding[];
  manage: boolean;
  paused: boolean;
  onChanged: () => void;
}) {
  const [dismissing, setDismissing] = useState(false);
  const [note, setNote] = useState('');
  const { busy, error, run } = useBusy();
  const info = checkInfo[check];
  const openOnes = list.filter((f) => f.status === 'open');

  async function dismissAll(e: FormEvent) {
    e.preventDefault();
    const ok = await run('all', async () => {
      for (const f of openOnes) await dismissSeoFinding(f.id, note);
      return true;
    });
    if (ok) {
      setDismissing(false);
      setNote('');
      onChanged();
    }
  }

  return (
    <details className={`seo-group sev-${severity}`}>
      <summary>
        <span className={`badge ${severityTone[severity]}`}>{severityLabels[severity]}</span>
        <span className="seo-group-title">{checkLabel(check)}</span>
        <span className="seo-group-count">
          {list.length} page{list.length === 1 ? '' : 's'}
        </span>
        <span className="seo-chevron" aria-hidden="true" />
      </summary>
      <div className="seo-group-body">
        {(list[0]?.fix ?? info?.fix) && (
          <p className="seo-fix">
            <Icon name="sparkles" size={16} />{' '}
            <span>
              {list[0]?.impact && (
                <>
                  <strong>Impact:</strong> {list[0].impact}{' '}
                </>
              )}
              <strong>How to fix:</strong> {list[0]?.fix ?? info?.fix}
            </span>
          </p>
        )}
        <ErrorText error={error} />
        {manage && !paused && openOnes.length > 1 && !dismissing && (
          <button type="button" className="seo-linkbtn" onClick={() => setDismissing(true)}>
            Dismiss all {openOnes.length}…
          </button>
        )}
        {dismissing && (
          <form className="row" onSubmit={dismissAll}>
            <div className="field inline grow">
              <label htmlFor={`dismiss-all-${check}`}>Why dismiss all {openOnes.length}?</label>
              <input
                id={`dismiss-all-${check}`}
                required
                maxLength={1000}
                value={note}
                autoFocus
                onChange={(e) => setNote(e.target.value)}
                placeholder="For example: these pages are meant to be hidden"
              />
            </div>
            <button type="submit" className="primary" disabled={busy !== null || !note.trim()}>
              {busy ? 'Dismissing…' : 'Dismiss all'}
            </button>
            <button type="button" className="secondary" onClick={() => setDismissing(false)}>
              Cancel
            </button>
          </form>
        )}
        <ul className="seo-findings">
          {list.map((f) => (
            <FindingRow key={f.id} f={f} manage={manage} paused={paused} onChanged={onChanged} />
          ))}
        </ul>
      </div>
    </details>
  );
}

function FindingRow({
  f,
  manage,
  paused,
  onChanged,
}: {
  f: SeoFinding;
  manage: boolean;
  paused: boolean;
  onChanged: () => void;
}) {
  const [dismissing, setDismissing] = useState(false);
  const [note, setNote] = useState('');
  const { busy, error, run } = useBusy();

  async function dismiss(e: FormEvent) {
    e.preventDefault();
    if (await run('dismiss', () => dismissSeoFinding(f.id, note))) onChanged();
  }

  return (
    <li className="seo-finding">
      <div className="seo-finding-main">
        <p className="seo-finding-url break">
          <a href={f.pageUrl} target="_blank" rel="noreferrer noopener">
            {f.pageUrl}
          </a>
          {f.isSample && <span className="badge neutral">Sample</span>}
        </p>
        <p>{f.message}</p>
        {f.status === 'dismissed' && (
          <p className="small muted">
            Dismissed by {f.dismissedBy} on {formatDate(f.dismissedUtc)}: “{f.dismissNote}”
          </p>
        )}
        {f.status === 'resolved' && (
          <p className="small muted">Not seen in the latest audit. Last seen {formatDate(f.lastSeenUtc)}.</p>
        )}
        <ErrorText error={error} />
        {dismissing && (
          <form className="row" onSubmit={dismiss}>
            <div className="field inline grow">
              <label htmlFor={`dismiss-${f.id}`}>Why dismiss it?</label>
              <input
                id={`dismiss-${f.id}`}
                required
                maxLength={1000}
                value={note}
                autoFocus
                onChange={(e) => setNote(e.target.value)}
                placeholder="For example: this page is meant to be hidden"
              />
            </div>
            <button type="submit" className="primary" disabled={busy !== null || !note.trim()}>
              Dismiss
            </button>
            <button type="button" className="secondary" onClick={() => setDismissing(false)}>
              Cancel
            </button>
          </form>
        )}
      </div>
      {manage && !dismissing && !paused && (
        <div className="seo-finding-actions">
          {f.status === 'open' && (
            <button type="button" className="secondary" onClick={() => setDismissing(true)}>
              Dismiss
            </button>
          )}
          {f.status === 'dismissed' && (
            <button
              type="button"
              className="secondary"
              disabled={busy !== null}
              onClick={async () => (await run('reopen', () => reopenSeoFinding(f.id))) && onChanged()}
            >
              Reopen
            </button>
          )}
        </div>
      )}
    </li>
  );
}

// ---------- Recommendations ----------

const recTabs: { value: RecommendationStatus; label: string }[] = [
  { value: 'to-review', label: 'To review' },
  { value: 'approved', label: 'Approved' },
  { value: 'exported', label: 'Exported' },
  { value: 'rejected', label: 'Rejected' },
];

function downloadCsv(result: SeoExportResult) {
  if (!result.csv) return;
  const url = URL.createObjectURL(new Blob([result.csv], { type: 'text/csv;charset=utf-8' }));
  const a = document.createElement('a');
  a.href = url;
  a.download = result.fileName;
  document.body.appendChild(a);
  a.click();
  a.remove();
  window.setTimeout(() => URL.revokeObjectURL(url), 1000);
}

function RecommendationsPanel({ data, manage, onChanged }: PanelProps) {
  const [status, setStatus] = useState<RecommendationStatus>('to-review');
  const list = useLoad(() => getSeoRecommendations({ status }), [status]);
  const { busy, error, run } = useBusy();
  const [draft, setDraft] = useState<SeoDraftResult | null>(null);
  const [exported, setExported] = useState<SeoExportResult | null>(null);
  const paused = data.settings.paused;

  function refresh() {
    list.reload();
    onChanged();
  }

  async function makeDrafts() {
    const r = await run('draft', () => draftSeoRecommendations());
    if (!r) return;
    setDraft(r);
    refresh();
  }

  async function doExport() {
    const r = await run('export', () => exportSeoRecommendations());
    if (!r) return;
    setExported(r);
    downloadCsv(r);
    refresh();
  }

  if (data.sites.length === 0) return <NoSites manage={manage} />;

  return (
    <div className="seo-stack">
      <div className="row filters">
        {manage && (
          <button
            type="button"
            className="primary"
            disabled={busy !== null || paused}
            onClick={makeDrafts}
          >
            <Icon name="sparkles" size={16} /> {busy === 'draft' ? 'Drafting…' : 'Draft suggestions'}
          </button>
        )}
        {manage && status === 'approved' && (
          <button
            type="button"
            className="secondary"
            disabled={busy !== null || paused || (list.data?.counts.approved ?? 0) === 0}
            onClick={doExport}
          >
            {busy === 'export' ? 'Exporting…' : 'Export approved changes (CSV)'}
          </button>
        )}
      </div>
      {!data.aiConfigured && (
        <p className="notice warn" role="status">
          AI isn't connected on this server, so only canonical link fixes can be drafted. Titles, descriptions and
          headings need AI. Audits, findings, keywords and backlinks still work.
        </p>
      )}
      <p className="small muted">
        Suggestions are drafts for pages with title, description, heading or canonical link findings. Text is checked for
        length, plain text and claims we can't back up (like “best” or “#1”). A canonical fix points the page at its own
        address: reject it if the page really is a copy of the other page. Approved changes are exported for your web
        team: nothing is changed on the website.
      </p>
      <ErrorText error={error ?? list.error} />
      {draft && (
        <div className="notice ok" role="status">
          <p>
            {draft.created} suggestion{draft.created === 1 ? '' : 's'} drafted
            {draft.skipped.length > 0 ? `, ${draft.skipped.length} skipped` : ''}.
            {draft.message ? ` ${draft.message}` : ''}
          </p>
          {draft.skipped.length > 0 && (
            <details>
              <summary>Why some were skipped</summary>
              <ul className="small">
                {draft.skipped.map((s, i) => (
                  <li key={i} className="break">
                    {fieldLabels[s.field]} for {s.pageUrl}: {s.reason}
                  </li>
                ))}
              </ul>
            </details>
          )}
        </div>
      )}
      {exported && <ExportResult result={exported} />}
      <FilterChips
        label="Review status"
        value={status}
        onChange={(v) => setStatus(v as RecommendationStatus)}
        options={recTabs.map((t) => ({
          ...t,
          count: list.data?.counts[t.value] ?? null,
        }))}
      />
      {!list.data && !list.error && <Skeleton rows={3} variant="cards" label="Loading suggestions…" />}
      {list.data && list.data.groups.length === 0 && (
        <EmptyState
          icon="sparkles"
          title={
            status === 'to-review'
              ? 'Nothing to review'
              : `No ${recTabs.find((t) => t.value === status)?.label.toLowerCase()} suggestions`
          }
          text={
            status === 'to-review'
              ? 'Run an audit, then draft suggestions for the pages it flags.'
              : status === 'approved'
                ? 'Approve suggestions in To review, then export them here for your web team.'
                : undefined
          }
        />
      )}
      {list.data && status === 'to-review' && <ReviewProgress counts={list.data.counts} />}
      {list.data?.groups.map((g) => (
        <div key={`${g.siteId}-${g.pageUrl}`} className="card">
          <div className="seo-card-head">
            <h3 className="seo-page-head break">
              <a href={g.pageUrl} target="_blank" rel="noreferrer noopener">
                {pagePath(g.pageUrl)}
              </a>
              {g.isSample && <span className="badge neutral">Sample</span>}
            </h3>
            {manage && !paused && status === 'to-review' && g.items.length > 1 && (
              <button
                type="button"
                className="secondary"
                disabled={busy !== null}
                onClick={async () => {
                  const ok = await run(`page-${g.pageUrl}`, async () => {
                    for (const r of g.items) await decideSeoRecommendation(r.id, 'approve');
                    return true;
                  });
                  if (ok) refresh();
                }}
              >
                <Icon name="check" size={16} />{' '}
                {busy === `page-${g.pageUrl}` ? 'Approving…' : `Approve all ${g.items.length}`}
              </button>
            )}
          </div>
          <ul className="seo-recs">
            {g.items.map((r) => (
              <RecommendationRow key={r.id} r={r} manage={manage && !paused} onChanged={refresh} />
            ))}
          </ul>
        </div>
      ))}
    </div>
  );
}

/** "https://site/a/b" as "/a/b" (the site is the same for every page). */
function pagePath(url: string): string {
  try {
    const u = new URL(url);
    return `${u.host}${u.pathname === '/' ? '' : u.pathname}${u.search}`;
  } catch {
    return url;
  }
}

function ReviewProgress({ counts }: { counts: Record<RecommendationStatus, number> }) {
  const decided = counts.approved + counts.exported + counts.rejected;
  const total = decided + counts['to-review'];
  if (total === 0) return null;
  return (
    <div className="seo-review-progress">
      <span className="small">
        <strong>{decided}</strong> of {total} suggestions reviewed
        {counts['to-review'] > 0 ? ` · ${counts['to-review']} to go` : ' · all done'}
      </span>
      <span className="seo-progress" aria-hidden="true">
        <span style={{ width: `${(decided / total) * 100}%` }} />
      </span>
    </div>
  );
}

function ExportResult({ result }: { result: SeoExportResult }) {
  if (result.count === 0)
    return (
      <p className="notice" role="status">
        Nothing new to export. Approved, real (not sample) changes appear here once.
      </p>
    );
  return (
    <div className="card">
      <div className="seo-card-head">
        <h3>Change list ({result.count})</h3>
        <button type="button" className="secondary" onClick={() => downloadCsv(result)}>
          Download CSV again
        </button>
      </div>
      <p className="small muted">Send this to whoever updates the website. These changes are now marked exported.</p>
      <table className="responsive">
        <thead>
          <tr>
            <th scope="col">Page</th>
            <th scope="col">Field</th>
            <th scope="col">Now</th>
            <th scope="col">Change to</th>
          </tr>
        </thead>
        <tbody>
          {result.items.map((i, n) => (
            <tr key={n}>
              <td className="break">{i.url}</td>
              <td>{fieldLabels[i.field]}</td>
              <td className="break">{i.current || <span className="muted">Missing</span>}</td>
              <td className="break">{i.proposed}</td>
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  );
}

function RecommendationRow({ r, manage, onChanged }: { r: SeoRecommendation; manage: boolean; onChanged: () => void }) {
  const [editing, setEditing] = useState(false);
  const [text, setText] = useState(r.proposed);
  const { busy, error, run } = useBusy();
  const over = text.length > r.maxLength;
  // A canonical link is an address, so character counts mean nothing to the reader.
  const isLink = r.field === 'canonical';

  async function save(e: FormEvent) {
    e.preventDefault();
    if (await run('save', () => editSeoRecommendation(r.id, text))) {
      setEditing(false);
      onChanged();
    }
  }

  async function decide(decision: 'approve' | 'reject') {
    if (await run(decision, () => decideSeoRecommendation(r.id, decision))) onChanged();
  }

  return (
    <li className="seo-rec">
      <p className="seo-rec-field">
        {fieldLabels[r.field]}
        {r.autoApproved && <span className="badge info">Auto-approved</span>}
        {r.edited && <span className="badge neutral">Edited</span>}
      </p>
      <div className="seo-compare">
        <div>
          <p className="seo-compare-label">Now</p>
          <p className={r.current ? 'break' : 'muted'}>{r.current || 'Missing'}</p>
          {r.current && !isLink && <span className="small muted">{r.current.length} characters</span>}
        </div>
        <div>
          <p className="seo-compare-label">Suggested</p>
          {editing ? (
            <form onSubmit={save}>
              <label htmlFor={`rec-${r.id}`} className="visually-hidden">
                Suggested {fieldLabels[r.field]}
              </label>
              <textarea
                id={`rec-${r.id}`}
                rows={2}
                value={text}
                autoFocus
                onChange={(e) => setText(e.target.value)}
                aria-describedby={`rec-${r.id}-count`}
              />
              <p id={`rec-${r.id}-count`} className={`small ${over ? 'seo-over' : 'muted'}`}>
                {text.length} of {r.maxLength} characters
              </p>
              <div className="row">
                <button type="submit" className="primary" disabled={busy !== null || over || !text.trim()}>
                  Save
                </button>
                <button
                  type="button"
                  className="secondary"
                  onClick={() => {
                    setText(r.proposed);
                    setEditing(false);
                  }}
                >
                  Cancel
                </button>
              </div>
            </form>
          ) : (
            <>
              <p className="seo-proposed break">{r.proposed}</p>
              {!isLink && (
                <span className="small muted">
                  {r.proposed.length} of {r.maxLength} characters
                </span>
              )}{' '}
              <CopyButton text={r.proposed} label={`Copy suggested ${fieldLabels[r.field].toLowerCase()}`} />
            </>
          )}
        </div>
      </div>
      {r.reason && <p className="small muted">Why: {r.reason}</p>}
      {r.decidedBy && (
        <p className="small muted">
          {r.status === 'rejected' ? 'Rejected' : 'Approved'} by {r.decidedBy} on {formatDate(r.decidedUtc)}
          {r.exportedUtc ? `; exported ${formatDate(r.exportedUtc)}` : ''}
        </p>
      )}
      <ErrorText error={error} />
      {manage && !editing && r.status !== 'exported' && (
        <div className="row">
          {r.status !== 'approved' && (
            <button type="button" className="primary" disabled={busy !== null} onClick={() => decide('approve')}>
              <Icon name="check" size={16} /> Approve
            </button>
          )}
          <button type="button" className="secondary" disabled={busy !== null} onClick={() => setEditing(true)}>
            <Icon name="edit" size={16} /> Edit
          </button>
          {r.status !== 'rejected' && (
            <button type="button" className="secondary" disabled={busy !== null} onClick={() => decide('reject')}>
              <Icon name="x" size={16} /> Reject
            </button>
          )}
        </div>
      )}
    </li>
  );
}

// ---------- Keyword ideas ----------

function KeywordIdeasPanel({ data, manage }: { data: SeoOverview; manage: boolean }) {
  const [status, setStatus] = useState<SuggestionStatus>('suggested');
  const list = useLoad(() => getSeoKeywordIdeas(status), [status]);
  const { busy, error, run } = useBusy();
  const [notes, setNotes] = useState<string | null>(null);
  const paused = data.settings.paused;

  async function suggest() {
    const r = await run('suggest', () => suggestSeoKeywords());
    if (!r) return;
    setNotes(`${r.created} new idea${r.created === 1 ? '' : 's'}.${r.notes.length ? ` ${r.notes.join(' ')}` : ''}`);
    list.reload();
  }

  async function decide(id: string, decision: 'approve' | 'reject') {
    if (await run(id, () => decideSeoKeyword(id, decision))) list.reload();
  }

  return (
    <div className="card">
      <div className="seo-card-head">
        <h3>Keyword ideas</h3>
        {manage && (
          <button type="button" className="primary" disabled={busy !== null || paused} onClick={suggest}>
            <Icon name="sparkles" size={16} /> {busy === 'suggest' ? 'Looking…' : 'Suggest keywords'}
          </button>
        )}
      </div>
      <p className="small muted">
        Ideas come from real Search Console searches that already show your site, and from your brand description. We
        never show or guess search volumes. Approving an idea starts tracking it below.
      </p>
      <ErrorText error={error ?? list.error} />
      {notes && (
        <p className="notice" role="status">
          {notes}
        </p>
      )}
      <FilterChips
        label="Keyword idea status"
        value={status}
        onChange={(v) => setStatus(v as SuggestionStatus)}
        options={[
          {
            value: 'suggested',
            label: 'To review',
            count: list.data?.counts.suggested ?? null,
          },
          {
            value: 'approved',
            label: 'Approved',
            count: list.data?.counts.approved ?? null,
          },
          {
            value: 'rejected',
            label: 'Rejected',
            count: list.data?.counts.rejected ?? null,
          },
        ]}
      />
      {!list.data && !list.error && <Skeleton rows={3} label="Loading keyword ideas…" />}
      {list.data && list.data.items.length === 0 && (
        <p className="muted">
          {status === 'suggested'
            ? data.searchConsoleConnected
              ? 'No ideas waiting. Press “Suggest keywords” to look for some.'
              : 'No ideas waiting. Add a brand description in Overview (and connect Search Console) to get ideas.'
            : 'None yet.'}
        </p>
      )}
      {list.data && list.data.items.length > 0 && (
        <table className="responsive">
          <thead>
            <tr>
              <th scope="col">Keyword</th>
              <th scope="col">From</th>
              <th scope="col">Why</th>
              {manage && status === 'suggested' && (
                <th scope="col">
                  <span className="visually-hidden">Actions</span>
                </th>
              )}
            </tr>
          </thead>
          <tbody>
            {list.data.items.map((k) => (
              <tr key={k.id}>
                <td>{k.keyword}</td>
                <td>{k.source === 'search-console' ? 'Search Console' : 'Brand'}</td>
                <td className="small">{k.reason}</td>
                {manage && status === 'suggested' && (
                  <td className="actions">
                    <button
                      type="button"
                      className="primary"
                      disabled={busy !== null || paused}
                      onClick={() => decide(k.id, 'approve')}
                    >
                      Track
                    </button>{' '}
                    <button
                      type="button"
                      className="secondary"
                      disabled={busy !== null || paused}
                      onClick={() => decide(k.id, 'reject')}
                    >
                      Reject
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

// ---------- Backlinks ----------

const backlinkTabs: BacklinkStatus[] = ['idea', 'pursuing', 'live', 'lost', 'skipped'];

function BacklinksPanel({ data, manage }: PanelProps) {
  const [siteId, setSiteId] = useState(data.sites[0]?.id ?? '');
  const [status, setStatus] = useState<BacklinkStatus>('idea');
  const list = useLoad(() => (siteId ? getSeoBacklinks({ siteId, status }) : Promise.resolve(null)), [siteId, status]);
  const { busy, error, run } = useBusy();
  const [importing, setImporting] = useState(false);
  const [pasted, setPasted] = useState('');
  const [message, setMessage] = useState<string | null>(null);
  const paused = data.settings.paused;
  const canAct = manage && !paused;

  if (data.sites.length === 0) return <NoSites manage={manage} />;

  async function suggest() {
    const r = await run('suggest', () => suggestSeoBacklinks(siteId));
    if (!r) return;
    setMessage(r.added === 0 ? 'All the ideas are already on the list.' : `${r.added} ideas added to Ideas.`);
    setStatus('idea');
    list.reload();
  }

  async function doImport(e: FormEvent) {
    e.preventDefault();
    const r = await run('import', () => importSeoBacklinks(siteId, pasted));
    if (!r) return;
    setMessage(`${r.added} added, ${r.duplicates} already listed, ${r.invalid} not recognised.`);
    setPasted('');
    setImporting(false);
    list.reload();
  }

  return (
    <div className="seo-stack">
      <ol className="seo-stepper">
        <li>
          <strong>Find places to look.</strong> “Suggest where to look” adds kinds of sites that often link to
          businesses like yours. We never make up websites.
        </li>
        <li>
          <strong>Reach out.</strong> Move an idea to Pursuing, add the page that should link to you, and use the
          outreach draft (it's never sent for you).
        </li>
        <li>
          <strong>Check the link.</strong> “Check link” reads that page and records whether the link is there. Live
          links are re-checked and alerts show if one disappears.
        </li>
      </ol>
      <div className="row filters">
        <SitePicker data={data} value={siteId} onChange={setSiteId} id="seo-bl-site" />
        {canAct && (
          <>
            <button type="button" className="primary" disabled={busy !== null} onClick={suggest}>
              Suggest where to look
            </button>
            <button
              type="button"
              className="secondary"
              aria-expanded={importing}
              onClick={() => setImporting((v) => !v)}
            >
              Import a list
            </button>
          </>
        )}
      </div>
      <BacklinkIndexPanel siteId={siteId} manage={manage} />
      <ErrorText error={error ?? list.error} />
      {message && (
        <p className="notice" role="status">
          {message}
        </p>
      )}
      {importing && (
        <form className="card" onSubmit={doImport}>
          <div className="field">
            <label htmlFor="seo-bl-import">Web addresses or domains, one per line</label>
            <textarea
              id="seo-bl-import"
              rows={5}
              value={pasted}
              onChange={(e) => setPasted(e.target.value)}
              placeholder={'https://example.org/members\nexample.net'}
            />
          </div>
          <p className="small muted">Duplicates (same domain) are skipped.</p>
          <div className="row">
            <button type="submit" className="primary" disabled={busy !== null || !pasted.trim()}>
              Import
            </button>
            <button type="button" className="secondary" onClick={() => setImporting(false)}>
              Cancel
            </button>
          </div>
        </form>
      )}
      <FilterChips
        label="Backlink status"
        value={status}
        onChange={(v) => setStatus(v as BacklinkStatus)}
        options={backlinkTabs.map((s) => ({
          value: s,
          label: backlinkStatusLabels[s],
          count: list.data?.counts[s] ?? null,
        }))}
      />
      {!list.data && !list.error && <Skeleton rows={3} variant="cards" label="Loading backlinks…" />}
      {list.data && list.data.items.length === 0 && (
        <EmptyState
          icon="globe"
          title={`No ${backlinkStatusLabels[status].toLowerCase()} backlinks`}
          text={status === 'idea' ? 'Press “Suggest where to look” or import a list to get started.' : undefined}
        />
      )}
      <div className="seo-backlinks">
        {list.data?.items.map((b) => (
          <BacklinkCard key={b.id} b={b} manage={canAct} onChanged={list.reload} />
        ))}
      </div>
    </div>
  );
}

function BacklinkCard({ b, manage, onChanged }: { b: SeoBacklink; manage: boolean; onChanged: () => void }) {
  const [pageUrl, setPageUrl] = useState(b.pageUrl ?? '');
  const [notes, setNotes] = useState(b.notes ?? '');
  const [outreach, setOutreach] = useState<string | null>(null);
  const [checked, setChecked] = useState<string | null>(null);
  const { busy, error, run } = useBusy();

  async function update(input: Parameters<typeof updateSeoBacklink>[1]) {
    if (await run('update', () => updateSeoBacklink(b.id, input))) onChanged();
  }

  async function check() {
    const r = await run('check', () => checkSeoBacklink(b.id));
    if (!r) return;
    setChecked(r.result.message);
    onChanged();
  }

  const [expanded, setExpanded] = useState(b.status === 'pursuing');
  const tone: Record<BacklinkStatus, string> = {
    idea: 'neutral',
    pursuing: 'info',
    live: 'ok',
    lost: 'bad',
    skipped: 'neutral',
  };

  return (
    <article className={`card seo-backlink${expanded ? ' open' : ''}`} aria-label={b.title}>
      <div className="seo-backlink-head">
        <span className="seo-avatar" aria-hidden="true">
          {(b.domain ?? b.title)
            .replace(/^www\./, '')
            .charAt(0)
            .toUpperCase()}
        </span>
        <span className="seo-backlink-title">
          <h3 className="break">{b.title}</h3>
          <span className="small muted">
            {b.domain ?? 'Kind of site to look for'}
            {b.lastCheckedUtc ? ` · checked ${formatDate(b.lastCheckedUtc)}` : ''}
          </span>
        </span>
        <span className={`badge ${tone[b.status]}`}>
          {b.status === 'idea' ? 'Idea' : backlinkStatusLabels[b.status]}
        </span>
        <button
          type="button"
          className="secondary seo-icon-btn"
          aria-expanded={expanded}
          aria-label={expanded ? `Close ${b.title}` : `Open ${b.title}`}
          onClick={() => setExpanded((v) => !v)}
        >
          <span className="seo-chevron" aria-hidden="true" />
        </button>
      </div>
      {expanded && (
        <>
          {b.guidance && <p className="small muted">{b.guidance}</p>}
          <dl className="seo-dl">
            {b.domain && (
              <>
                <dt>Domain</dt>
                <dd>{b.domain}</dd>
              </>
            )}
            {b.rel && (
              <>
                <dt>Link</dt>
                <dd>
                  {b.rel}
                  {b.anchorText ? `, “${b.anchorText}”` : ''}
                </dd>
              </>
            )}
            {b.firstSeenUtc && (
              <>
                <dt>First seen</dt>
                <dd>{formatDate(b.firstSeenUtc)}</dd>
              </>
            )}
            {b.lastCheckedUtc && (
              <>
                <dt>Last checked</dt>
                <dd>
                  {formatDate(b.lastCheckedUtc)}
                  {b.lastCheckResult ? `: ${b.lastCheckResult}` : ''}
                </dd>
              </>
            )}
          </dl>
          {b.paidNotSponsored && (
            <p className="notice warn small" role="status">
              This is a paid link but it isn't marked rel="sponsored". Ask the site to add it: Google requires it.
            </p>
          )}
          {checked && (
            <p className="notice small" role="status">
              {checked}
            </p>
          )}
          <ErrorText error={error} />
          {manage ? (
            <>
              <form
                className="row"
                onSubmit={(e) => {
                  e.preventDefault();
                  update({ pageUrl });
                }}
              >
                <div className="field inline grow">
                  <label htmlFor={`bl-url-${b.id}`}>Page that links to you</label>
                  <input
                    id={`bl-url-${b.id}`}
                    value={pageUrl}
                    maxLength={2000}
                    onChange={(e) => setPageUrl(e.target.value)}
                    placeholder="https://…"
                  />
                </div>
                <button type="submit" className="secondary" disabled={busy !== null || pageUrl === (b.pageUrl ?? '')}>
                  Save
                </button>
              </form>
              <div className="row">
                <div className="field inline">
                  <label htmlFor={`bl-status-${b.id}`}>Status</label>
                  <select
                    id={`bl-status-${b.id}`}
                    value={b.status}
                    disabled={busy !== null}
                    onChange={(e) => update({ status: e.target.value as BacklinkStatus })}
                  >
                    {backlinkTabs.map((s) => (
                      <option key={s} value={s}>
                        {s === 'idea' ? 'Idea' : backlinkStatusLabels[s]}
                      </option>
                    ))}
                  </select>
                </div>
                <label className="field checkbox">
                  <input
                    type="checkbox"
                    checked={b.paid}
                    disabled={busy !== null}
                    onChange={(e) => update({ paid: e.target.checked })}
                  />
                  Paid or sponsored
                </label>
              </div>
              <div className="field">
                <label htmlFor={`bl-notes-${b.id}`}>Notes</label>
                <textarea
                  id={`bl-notes-${b.id}`}
                  rows={2}
                  maxLength={4000}
                  value={notes}
                  onChange={(e) => setNotes(e.target.value)}
                  onBlur={() => notes !== (b.notes ?? '') && update({ notes })}
                />
              </div>
              <div className="row">
                <button
                  type="button"
                  className="secondary"
                  disabled={busy !== null || !b.pageUrl}
                  onClick={check}
                  title={b.pageUrl ? undefined : 'Add the page address first'}
                >
                  {busy === 'check' ? 'Checking…' : 'Check link'}
                </button>
                <button
                  type="button"
                  className="secondary"
                  disabled={busy !== null}
                  onClick={async () => {
                    const r = await run('outreach', () => seoOutreachDraft(b.id));
                    if (r) setOutreach(r.draft);
                  }}
                >
                  <Icon name="mail" size={16} /> Outreach draft
                </button>
              </div>
            </>
          ) : (
            b.pageUrl && (
              <p className="small break">
                Page:{' '}
                <a href={b.pageUrl} target="_blank" rel="noreferrer noopener">
                  {b.pageUrl}
                </a>
              </p>
            )
          )}
          {outreach && (
            <div className="seo-outreach">
              <p className="seo-compare-label">
                Outreach draft <span className="badge warn">Not sent</span>
              </p>
              <label htmlFor={`bl-draft-${b.id}`} className="visually-hidden">
                Outreach draft
              </label>
              <textarea id={`bl-draft-${b.id}`} readOnly rows={9} value={outreach} />
              <p className="small muted">
                Nothing has been sent. Copy it into your own email, replace [Your name] and check every detail.{' '}
                <CopyButton text={outreach} label="Copy outreach draft" />
              </p>
            </div>
          )}
        </>
      )}
    </article>
  );
}

// ---------- Sites ----------

function SitesPanel({ data, manage, onChanged }: PanelProps) {
  const [name, setName] = useState('');
  const [url, setUrl] = useState('');
  const { busy, error, run } = useBusy();

  async function add(e: FormEvent) {
    e.preventDefault();
    if (await run('add', () => addSeoSite(name, url))) {
      setName('');
      setUrl('');
      onChanged();
    }
  }

  return (
    <div className="seo-stack">
      <p className="small muted">
        Only sites on this list can be audited or used for backlink checks. Add your own websites only.
      </p>
      {manage && (
        <form className="card" onSubmit={add} aria-labelledby="seo-add-site">
          <h3 id="seo-add-site">Register a site</h3>
          <div className="row">
            <div className="field inline grow">
              <label htmlFor="seo-site-name">Name</label>
              <input
                id="seo-site-name"
                maxLength={200}
                value={name}
                onChange={(e) => setName(e.target.value)}
                placeholder="Kavanii website"
              />
            </div>
            <div className="field inline grow">
              <label htmlFor="seo-site-url">Address</label>
              <input
                id="seo-site-url"
                required
                maxLength={300}
                value={url}
                onChange={(e) => setUrl(e.target.value)}
                placeholder="https://kavanii.com.au"
              />
            </div>
            <button type="submit" className="primary" disabled={busy !== null || !url.trim() || data.settings.paused}>
              Register
            </button>
          </div>
          <ErrorText error={error} />
        </form>
      )}
      {data.sites.length === 0 ? (
        <NoSites manage={manage} onSites />
      ) : (
        <div className="card">
          <table className="responsive">
            <thead>
              <tr>
                <th scope="col">Site</th>
                <th scope="col">Open findings</th>
                <th scope="col">Last audit</th>
                {manage && (
                  <th scope="col">
                    <span className="visually-hidden">Actions</span>
                  </th>
                )}
              </tr>
            </thead>
            <tbody>
              {data.sites.map((s) => (
                <tr key={s.id}>
                  <td>
                    <strong>{s.name}</strong>
                    <br />
                    <span className="small muted break">{s.baseUrl}</span>
                  </td>
                  <td>
                    <SeverityCounts open={s.open} />
                  </td>
                  <td className="small">{s.lastAuditUtc ? formatDate(s.lastAuditUtc) : 'Never'}</td>
                  {manage && (
                    <td className="actions">
                      <ConfirmButton
                        label="Remove"
                        question={`Remove ${s.name}? Its findings, suggestions and backlinks are deleted too.`}
                        confirmLabel="Remove"
                        tone="bad"
                        disabled={data.settings.paused}
                        onConfirm={async () => (await run(s.id, () => removeSeoSite(s.id)), onChanged())}
                      />
                    </td>
                  )}
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
    </div>
  );
}

function SeverityCounts({ open }: { open: { high: number; medium: number; low: number } }): ReactNode {
  if (open.high + open.medium + open.low === 0) return <span className="muted">None</span>;
  return (
    <span className="seo-sev-counts">
      {open.high > 0 && <span className="badge bad">{open.high} high</span>}
      {open.medium > 0 && <span className="badge warn">{open.medium} medium</span>}
      {open.low > 0 && <span className="badge info">{open.low} low</span>}
    </span>
  );
}
