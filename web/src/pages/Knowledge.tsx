// Knowledge base and help centre: search, the articles table, and an article page with a Markdown editor, version
// history and approvals. Routes: #/knowledge, #/knowledge/new and #/knowledge/<id>.
import { useCallback, useEffect, useState, type FormEvent } from 'react';
import { P, can, errorMessage, formatDate, formatDay, type Me } from '../api';
import {
  canEditKnowledge,
  kbAudienceLabels,
  kbKindLabels,
  kbStatusLabels,
  kbStatusTone,
  knowledgeApi,
  maxBody,
  maxDraftTickets,
  minDraftTickets,
  resolvedTicketStatuses,
  type AskKavaniiImportResult,
  type KbArticle,
  type KbArticleDetail,
  type KbArticleRequest,
  type KbAudience,
  type KbIssueState,
  type KbKind,
  type KbOwner,
  type KbPage,
  type KbStatus,
  type KbTicketChoice,
  type KbVersion,
} from './knowledgeApi';
import { Markdown } from './knowledgeMarkdown';
import { SearchIcon, rowOpens } from './Support';
import './desk.css';
import './knowledge.css';

const pageSize = 50;

function go(path: string) {
  window.location.hash = `#/knowledge${path ? `/${path}` : ''}`;
}

export function KnowledgePage({ me, subPath }: { me: Me; subPath: string }) {
  const [first] = subPath.split('/');
  if (first === 'new') return canEditKnowledge(me) ? <NewArticle /> : <p>Only Support and Admins write articles.</p>;
  if (first) return <ArticleView key={first} id={first} me={me} />;
  return <KnowledgeList me={me} />;
}

export function KbStatusBadge({ status }: { status: KbStatus }) {
  return <span className={`badge ${kbStatusTone[status]}`}>{kbStatusLabels[status]}</span>;
}

function isOverdue(utc: string | null): boolean {
  return !!utc && new Date(utc).getTime() < Date.now();
}

function useOwners(enabled: boolean): KbOwner[] {
  const [owners, setOwners] = useState<KbOwner[]>([]);
  useEffect(() => {
    if (!enabled) return;
    knowledgeApi
      .owners()
      .then((r) => setOwners(r.items))
      .catch(() => setOwners([]));
  }, [enabled]);
  return owners;
}

// ---------- The list ----------

function KnowledgeList({ me }: { me: Me }) {
  const canEdit = canEditKnowledge(me);
  const technical = !can(me, P.knowledgeDrafts);
  const owners = useOwners(!technical);
  const [data, setData] = useState<KbPage | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [loading, setLoading] = useState(true);
  const [search, setSearch] = useState('');
  const [query, setQuery] = useState('');
  const [kind, setKind] = useState('');
  const [status, setStatus] = useState('active');
  const [audience, setAudience] = useState('');
  const [moduleText, setModuleText] = useState('');
  const [module, setModule] = useState('');
  const [owner, setOwner] = useState('');
  const [reviewDue, setReviewDue] = useState('');
  const [page, setPage] = useState(1);
  const [drafting, setDrafting] = useState(false);
  const canImport = can(me, P.knowledgeOversight);
  const [importing, setImporting] = useState(false);
  const [reload, setReload] = useState(0);

  useEffect(() => {
    let cancelled = false;
    setLoading(true);
    const params = new URLSearchParams({ page: String(page), pageSize: String(pageSize), status });
    if (query) params.set('search', query);
    if (kind) params.set('kind', kind);
    if (audience) params.set('audience', audience);
    if (module) params.set('module', module);
    if (owner) params.set('owner', owner);
    if (reviewDue) params.set('reviewDue', reviewDue);
    knowledgeApi
      .list(params)
      .then((r) => {
        if (cancelled) return;
        setData(r);
        setError(null);
      })
      .catch((e) => !cancelled && setError(errorMessage(e)))
      .finally(() => !cancelled && setLoading(false));
    return () => {
      cancelled = true;
    };
  }, [page, status, query, kind, audience, module, owner, reviewDue, reload]);

  function submitSearch(event: FormEvent) {
    event.preventDefault();
    setPage(1);
    setQuery(search.trim());
    setModule(moduleText.trim());
  }

  // Search as you type, a moment after the typing stops.
  useEffect(() => {
    const q = search.trim();
    if (q === query) return;
    const timer = window.setTimeout(() => {
      setPage(1);
      setQuery(q);
    }, 350);
    return () => window.clearTimeout(timer);
  }, [search, query]);

  const filtered =
    query !== '' ||
    kind !== '' ||
    status !== 'active' ||
    audience !== '' ||
    module !== '' ||
    owner !== '' ||
    reviewDue !== '';
  function clearFilters() {
    setPage(1);
    setSearch('');
    setQuery('');
    setKind('');
    setStatus('active');
    setAudience('');
    setModuleText('');
    setModule('');
    setOwner('');
    setReviewDue('');
  }

  function change(set: (v: string) => void) {
    return (value: string) => {
      setPage(1);
      set(value);
    };
  }

  const pages = data ? Math.max(1, Math.ceil(data.total / data.pageSize)) : 1;

  return (
    <>
      <header className="dk-page-head">
        <div className="dk-page-title">
          <h1>Knowledge base</h1>
          <p className="dk-purpose">
            Help articles, FAQs, known issues and release notes for the team, customers and the AI agent.
          </p>
        </div>
        {canEdit && (
          <div className="dk-page-actions">
            {canImport && (
              <button
                type="button"
                className="secondary"
                onClick={() => setImporting((v) => !v)}
                aria-expanded={importing}
              >
                Import from Ask Kavanii
              </button>
            )}
            <button type="button" className="secondary" onClick={() => setDrafting((d) => !d)} aria-expanded={drafting}>
              AI draft from tickets
            </button>
            <button type="button" className="primary" onClick={() => go('new')}>
              New article
            </button>
          </div>
        )}
      </header>
      {technical && <p className="muted small">Technical staff see published articles only.</p>}

      <form className="kb-search dk-search" role="search" onSubmit={submitSearch}>
        <label htmlFor="kb-search" className="visually-hidden">
          Search help, FAQs, known issues and release notes
        </label>
        <SearchIcon />
        <input
          id="kb-search"
          type="search"
          placeholder="Search help, FAQs, known issues, release notes…"
          value={search}
          maxLength={200}
          onChange={(e) => setSearch(e.target.value)}
        />
        <button type="submit" className="primary">
          Search
        </button>
      </form>

      {importing && <AskKavaniiImport onImported={() => setReload((r) => r + 1)} onClose={() => setImporting(false)} />}
      {drafting && <DraftFromTickets onCancel={() => setDrafting(false)} />}

      <section className="card" aria-labelledby="kb-articles-heading" aria-busy={loading}>
        <h2 id="kb-articles-heading" className="visually-hidden">
          Articles
        </h2>
        <div className="dk-toolbar kb-filters">
          <div className="dk-filter">
            <label htmlFor="kb-kind">Kind</label>
            <select id="kb-kind" value={kind} onChange={(e) => change(setKind)(e.target.value)}>
              <option value="">Any</option>
              {Object.entries(kbKindLabels).map(([value, label]) => (
                <option key={value} value={value}>
                  {label}
                </option>
              ))}
            </select>
          </div>
          {!technical && (
            <div className="dk-filter">
              <label htmlFor="kb-status">Status</label>
              <select id="kb-status" value={status} onChange={(e) => change(setStatus)(e.target.value)}>
                <option value="active">Not archived</option>
                <option value="draft">Draft</option>
                <option value="in-review">In review</option>
                <option value="published">Published</option>
                <option value="archived">Archived</option>
                <option value="all">All</option>
              </select>
            </div>
          )}
          <div className="dk-filter">
            <label htmlFor="kb-audience">Audience</label>
            <select id="kb-audience" value={audience} onChange={(e) => change(setAudience)(e.target.value)}>
              <option value="">Any</option>
              {Object.entries(kbAudienceLabels).map(([value, label]) => (
                <option key={value} value={value}>
                  {label}
                </option>
              ))}
            </select>
          </div>
          <div className="dk-filter">
            <label htmlFor="kb-module">Module</label>
            <input
              id="kb-module"
              value={moduleText}
              maxLength={100}
              placeholder="e.g. Appointments"
              onChange={(e) => setModuleText(e.target.value)}
              onBlur={() => change(setModule)(moduleText.trim())}
            />
          </div>
          {!technical && (
            <div className="dk-filter">
              <label htmlFor="kb-owner">Owner</label>
              <select id="kb-owner" value={owner} onChange={(e) => change(setOwner)(e.target.value)}>
                <option value="">Anyone</option>
                <option value="me">Me</option>
                <option value="none">Nobody</option>
                {owners.map((o) => (
                  <option key={o.id} value={o.id}>
                    {o.name}
                  </option>
                ))}
              </select>
            </div>
          )}
          {!technical && (
            <div className="dk-filter">
              <label htmlFor="kb-review">Review</label>
              <select id="kb-review" value={reviewDue} onChange={(e) => change(setReviewDue)(e.target.value)}>
                <option value="">Any time</option>
                <option value="soon">Due in 30 days or overdue</option>
                <option value="overdue">Overdue</option>
              </select>
            </div>
          )}
          {filtered && (
            <button type="button" className="link dk-clear" onClick={clearFilters}>
              Clear filters
            </button>
          )}
        </div>

        {error && (
          <p className="error" role="alert">
            {error}
          </p>
        )}
        {!data && !error && <p className="dk-loading">Loading…</p>}
        {data && data.items.length === 0 && (
          <div className="dk-empty">
            <p className="dk-empty-title">No articles match</p>
            <p className="muted small">
              {filtered ? 'Try other words, or clear the filters.' : 'Nothing written yet.'}
            </p>
            {filtered && (
              <button type="button" className="secondary" onClick={clearFilters}>
                Clear filters
              </button>
            )}
          </div>
        )}
        {data && data.items.length > 0 && (
          <table className={`responsive kb-table dk-table${loading ? ' dk-stale' : ''}`}>
            <thead>
              <tr>
                <th scope="col">Title</th>
                <th scope="col">Kind</th>
                <th scope="col">Owner</th>
                <th scope="col">Review due</th>
                <th scope="col">Status</th>
              </tr>
            </thead>
            <tbody>
              {data.items.map((a) => (
                <ArticleRow key={a.id} a={a} />
              ))}
            </tbody>
          </table>
        )}
        {data && pages > 1 && (
          <div className="row pager">
            <button type="button" className="secondary" disabled={page <= 1} onClick={() => setPage(page - 1)}>
              Previous
            </button>
            <span className="muted small">
              Page {page} of {pages} ({data.total} articles)
            </span>
            <button type="button" className="secondary" disabled={page >= pages} onClick={() => setPage(page + 1)}>
              Next
            </button>
          </div>
        )}
      </section>
    </>
  );
}

function ArticleRow({ a }: { a: KbArticle }) {
  const overdue = a.status !== 'archived' && isOverdue(a.reviewDueUtc);
  return (
    <tr className="dk-row" onClick={rowOpens(`#/knowledge/${a.id}`)}>
      <td data-label="Title" className="break kb-title-cell">
        <a href={`#/knowledge/${a.id}`} className="dk-subject">
          {a.title}
        </a>
        {a.summary && <div className="muted small kb-row-summary">{a.summary}</div>}
        {a.tags.length > 0 && (
          <div className="kb-tags">
            {a.tags.map((t) => (
              <span key={t} className="kb-tag">
                {t}
              </span>
            ))}
          </div>
        )}
      </td>
      <td data-label="Kind">
        {kbKindLabels[a.kind]}
        {a.kind === 'known-issue' && a.issueState && (
          <div className="small">
            <span className={`badge ${a.issueState === 'active' ? 'bad' : 'ok'}`}>
              {a.issueState === 'active' ? 'Active' : 'Resolved'}
            </span>
          </div>
        )}
        {a.module && <div className="muted small">{a.module}</div>}
      </td>
      <td data-label="Owner">{a.ownerName ?? <span className="muted">Nobody</span>}</td>
      <td data-label="Review due">
        <span className={overdue ? 'kb-overdue' : undefined}>
          {formatDay(a.reviewDueUtc, 'Not set')}
          {overdue && ' (overdue)'}
        </span>
      </td>
      <td data-label="Status">
        <KbStatusBadge status={a.status} />
        {a.publishedVersion !== null && a.status !== 'published' && a.status !== 'archived' && (
          <div className="muted small">v{a.publishedVersion} is live</div>
        )}
        {a.isAiDraft && a.publishedVersion === null && <div className="kb-ai-flag small">✦ AI draft</div>}
      </td>
    </tr>
  );
}

// ---------- AI draft from resolved tickets ----------

function DraftFromTickets({ onCancel }: { onCancel: () => void }) {
  const [search, setSearch] = useState('');
  const [results, setResults] = useState<KbTicketChoice[] | null>(null);
  const [chosen, setChosen] = useState<KbTicketChoice[]>([]);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  async function find(event?: FormEvent) {
    event?.preventDefault();
    setError(null);
    try {
      const r = await knowledgeApi.searchTickets(search.trim());
      setResults(r.items.filter((t) => resolvedTicketStatuses.includes(t.status)));
    } catch (e) {
      setError(errorMessage(e));
    }
  }

  function toggle(t: KbTicketChoice) {
    setChosen((c) => (c.some((x) => x.id === t.id) ? c.filter((x) => x.id !== t.id) : [...c, t]));
  }

  async function draft() {
    setBusy(true);
    setError(null);
    try {
      const d = await knowledgeApi.draftFromTickets(chosen.map((t) => t.id));
      go(d.article.id);
    } catch (e) {
      setError(errorMessage(e));
      setBusy(false);
    }
  }

  const ok = chosen.length >= minDraftTickets && chosen.length <= maxDraftTickets;

  return (
    <section className="card kb-peach" aria-labelledby="kb-draft-heading">
      <h2 id="kb-draft-heading">AI draft from resolved tickets</h2>
      <p className="small">
        Choose {minDraftTickets} to {maxDraftTickets} solved or closed tickets about the same problem. The draft uses
        their subjects, resolutions and our public replies, with names, email addresses and phone numbers removed. It
        stays a draft until the owner approves it, and the AI support agent can't use it before then.
      </p>
      <form className="row" onSubmit={find}>
        <label htmlFor="kb-ticket-search" className="visually-hidden">
          Find tickets
        </label>
        <input
          id="kb-ticket-search"
          type="search"
          placeholder="Ticket number or subject"
          value={search}
          onChange={(e) => setSearch(e.target.value)}
        />
        <button type="submit" className="secondary">
          Find tickets
        </button>
      </form>
      {results && results.length === 0 && <p className="muted small">No solved or closed tickets match.</p>}
      {results && results.length > 0 && (
        <ul className="kb-ticket-list">
          {results.map((t) => (
            <li key={t.id}>
              <label>
                <input type="checkbox" checked={chosen.some((x) => x.id === t.id)} onChange={() => toggle(t)} />{' '}
                <strong>{t.number}</strong> {t.subject}
              </label>
            </li>
          ))}
        </ul>
      )}
      {chosen.length > 0 && (
        <p className="small">
          Chosen: {chosen.map((t) => t.number).join(', ')} ({chosen.length})
        </p>
      )}
      {error && (
        <p className="error" role="alert">
          {error}
        </p>
      )}
      <div className="row">
        <button type="button" className="primary" disabled={!ok || busy} onClick={draft}>
          {busy ? 'Drafting…' : `Draft from ${chosen.length} tickets`}
        </button>
        <button type="button" className="secondary" onClick={onCancel}>
          Cancel
        </button>
      </div>
    </section>
  );
}

// ---------- Import from Ask Kavanii ----------

/** The numbers an import did, or would, change, in words. */
function importSummary(r: AskKavaniiImportResult): string[] {
  const lines = [`${r.created} new`, `${r.updated} updated`, `${r.unchanged} already up to date`];
  if (r.keptEdits > 0) lines.push(`${r.keptEdits} kept as your team edited them`);
  if (r.archived > 0) lines.push(`${r.archived} archived because Ask Kavanii no longer has them`);
  if (r.skippedArchived > 0) lines.push(`${r.skippedArchived} left archived`);
  return lines;
}

function AskKavaniiImport({ onImported, onClose }: { onImported: () => void; onClose: () => void }) {
  const [preview, setPreview] = useState<AskKavaniiImportResult | null>(null);
  const [done, setDone] = useState<AskKavaniiImportResult | null>(null);
  const [catalogue, setCatalogue] = useState<unknown | null>(null);
  const [fileName, setFileName] = useState<string | null>(null);
  const [publish, setPublish] = useState(true);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    let cancelled = false;
    setError(null);
    setDone(null);
    knowledgeApi
      .askKavaniiImport(publish, catalogue, true)
      .then((r) => !cancelled && setPreview(r))
      .catch((e) => !cancelled && setError(errorMessage(e)));
    return () => {
      cancelled = true;
    };
  }, [catalogue, publish]);

  async function chooseFile(file: File | undefined) {
    if (!file) return;
    setError(null);
    try {
      setCatalogue(JSON.parse(await file.text()));
      setFileName(file.name);
    } catch {
      setError("That file isn't valid JSON. Choose Ask Kavanii's help-articles.json.");
    }
  }

  function useBundled() {
    setCatalogue(null);
    setFileName(null);
  }

  async function run() {
    setBusy(true);
    setError(null);
    try {
      const r = await knowledgeApi.askKavaniiImport(publish, catalogue, false);
      setDone(r);
      setPreview(null);
      onImported();
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  const shown = done ?? preview;
  const changes = shown ? shown.created + shown.updated + shown.archived : 0;

  return (
    <section className="card kb-peach" aria-labelledby="kb-import-heading">
      <h2 id="kb-import-heading">Import from Ask Kavanii</h2>
      <p className="small">
        Ask Kavanii is the help panel inside Kavanii. Its guides are written from Kavanii's screens and checked before
        each release. Importing adds one article per guide, a screen overview for each area, the popular tasks by role
        and what Kavanii doesn't do. They're for customers, and the AI support agent can use them. Articles your team
        has edited are never overwritten.
      </p>
      <p className="small">
        <strong>Catalogue:</strong>{' '}
        {fileName ? (
          <>
            {fileName}{' '}
            <button type="button" className="link" onClick={useBundled}>
              Use the one built in
            </button>
          </>
        ) : (
          'the copy built into this version of the Back Office'
        )}
        {shown?.catalogueVersion && (
          <>
            {' '}
            · version {shown.catalogueVersion}
            {shown.appVersion ? `, Kavanii ${shown.appVersion}` : ''}
            {shown.reviewed ? `, checked ${shown.reviewed}` : ''}
          </>
        )}
      </p>
      <div className="field checkbox">
        <input
          id="kb-import-publish"
          type="checkbox"
          checked={publish}
          onChange={(e) => setPublish(e.target.checked)}
        />
        <label htmlFor="kb-import-publish">Publish them straight away</label>
      </div>
      <div className="field">
        <label htmlFor="kb-import-file">Use a newer help-articles.json (optional)</label>
        <input
          id="kb-import-file"
          type="file"
          accept=".json,application/json"
          onChange={(e) => chooseFile(e.target.files?.[0])}
        />
      </div>
      {!publish && (
        <p className="muted small">They'll be drafts. Each one needs approving before readers or the AI see it.</p>
      )}

      {shown && (
        <div role="status">
          <p className="small">
            <strong>{done ? 'Imported:' : `${shown.total} articles. This import would make:`}</strong>{' '}
            {importSummary(shown).join(' · ')}.
          </p>
          {shown.keptEditTitles.length > 0 && (
            <p className="muted small">Kept as edited: {shown.keptEditTitles.join('; ')}</p>
          )}
        </div>
      )}
      {!shown && !error && <p className="muted small">Checking what would change…</p>}
      {error && (
        <p className="error" role="alert">
          {error}
        </p>
      )}
      <div className="row">
        {!done && (
          <button type="button" className="primary" disabled={busy || !preview || changes === 0} onClick={run}>
            {busy ? 'Importing…' : changes === 0 && preview ? 'Already up to date' : `Import ${changes} changes`}
          </button>
        )}
        <button type="button" className="secondary" onClick={onClose}>
          {done ? 'Close' : 'Cancel'}
        </button>
      </div>
    </section>
  );
}

// ---------- New article ----------

function NewArticle() {
  return (
    <>
      <p className="kb-crumb">
        <a href="#/knowledge" className="dk-back">
          <span aria-hidden="true">←</span> Knowledge base
        </a>
      </p>
      <header className="dk-page-head">
        <div className="dk-page-title">
          <h1>New article</h1>
          <p className="dk-purpose">Saved as a draft. The owner approves it before readers or the AI agent see it.</p>
        </div>
      </header>
      <ArticleForm detail={null} onSaved={(d) => go(d.article.id)} onCancel={() => go('')} />
    </>
  );
}

// ---------- The article page ----------

function ArticleView({ id, me }: { id: string; me: Me }) {
  const [detail, setDetail] = useState<KbArticleDetail | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [actionError, setActionError] = useState<string | null>(null);
  const [editing, setEditing] = useState(false);
  const [busy, setBusy] = useState(false);
  const [shown, setShown] = useState<KbVersion | null>(null);
  const [comment, setComment] = useState('');

  const load = useCallback(() => {
    knowledgeApi
      .get(id)
      .then((d) => {
        setDetail(d);
        setError(null);
      })
      .catch((e) => setError(errorMessage(e)));
  }, [id]);
  useEffect(load, [load]);

  const [confirmArchive, setConfirmArchive] = useState(false);

  async function act(run: () => Promise<KbArticleDetail>) {
    setConfirmArchive(false);
    setBusy(true);
    setActionError(null);
    try {
      setDetail(await run());
      setShown(null);
      setComment('');
    } catch (e) {
      setActionError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  async function showVersion(version: number) {
    setActionError(null);
    try {
      setShown(await knowledgeApi.version(id, version));
    } catch (e) {
      setActionError(errorMessage(e));
    }
  }

  if (error)
    return (
      <>
        <p className="kb-crumb">
          <a href="#/knowledge" className="dk-back">
            <span aria-hidden="true">←</span> Knowledge base
          </a>
        </p>
        <p className="error" role="alert">
          {error}
        </p>
      </>
    );
  if (!detail) return <p className="dk-loading">Loading…</p>;

  const a = detail.article;
  const editor = canEditKnowledge(me);
  const reading: KbVersion = shown ?? detail.current;
  const showAiCard = a.isAiDraft && a.publishedVersion === null;

  return (
    <>
      <p className="kb-crumb">
        <a href="#/knowledge" className="dk-back">
          <span aria-hidden="true">←</span> Knowledge base
        </a>
      </p>
      <header className="dk-page-head kb-head">
        <div className="dk-page-title">
          <h1 className="break">{a.title}</h1>
          <p className="kb-meta-line small">
            <span>{kbKindLabels[a.kind]}</span>
            <span>{kbAudienceLabels[a.audience]}</span>
            {a.module && <span>{a.module}</span>}
            <span>Owner {a.ownerName ?? 'nobody'}</span>
            <span>
              Review due{' '}
              <span className={isOverdue(a.reviewDueUtc) ? 'kb-overdue' : undefined}>
                {formatDay(a.reviewDueUtc, 'not set')}
              </span>
            </span>
            <span>{a.aiUsable ? 'Used by the AI support agent' : 'Not used by the AI support agent'}</span>
          </p>
        </div>
        <div className="dk-page-actions">
          <KbStatusBadge status={a.status} />
          {a.kind === 'known-issue' && a.issueState && (
            <span className={`badge ${a.issueState === 'active' ? 'bad' : 'ok'}`}>
              {a.issueState === 'active' ? 'Active issue' : 'Resolved issue'}
            </span>
          )}
          {editor && detail.canEdit && a.status !== 'archived' && !editing && (
            <button type="button" className="primary" onClick={() => setEditing(true)}>
              Edit article
            </button>
          )}
        </div>
      </header>
      <StatusStepper status={a.status} publishedVersion={a.publishedVersion} currentVersion={a.currentVersion} />

      {showAiCard && (
        <aside className="kb-peach kb-ai-card" aria-label="AI draft">
          <strong>AI draft from {a.aiSourceTicketCount} resolved tickets</strong> — the owner approves it before it's
          published or used by the AI support agent.
        </aside>
      )}

      {actionError && (
        <p className="error" role="alert">
          {actionError}
        </p>
      )}

      {editing ? (
        <ArticleForm
          detail={detail}
          onSaved={(d) => {
            setDetail(d);
            setEditing(false);
            setShown(null);
          }}
          onCancel={() => setEditing(false)}
        />
      ) : (
        <div className="kb-layout">
          <article className="card kb-article" aria-label="Article">
            {shown && (
              <p className="kb-version-note small">
                Showing version {shown.version} by {shown.authorName}, {formatDate(shown.createdUtc)}.{' '}
                <button type="button" className="link" onClick={() => setShown(null)}>
                  Back to the latest
                </button>
              </p>
            )}
            {!shown && detail.published && detail.published.version !== detail.current.version && (
              <p className="kb-version-note small">
                Version {detail.current.version} is a {kbStatusLabels[a.status].toLowerCase()}; readers still see
                version {detail.published.version}.{' '}
                <button type="button" className="link" onClick={() => setShown(detail.published)}>
                  Show the published version
                </button>
              </p>
            )}
            {reading.summary && <p className="kb-summary">{reading.summary}</p>}
            <Markdown source={reading.body} />
            {a.externalHelpUrl && (
              <p className="kb-help-link">
                Kavanii help guide:{' '}
                <a href={a.externalHelpUrl} target="_blank" rel="noopener noreferrer">
                  {a.externalHelpUrl}
                </a>
              </p>
            )}
          </article>

          <aside className="kb-side">
            {editor && a.status !== 'archived' && (
              <section className="card" aria-labelledby="kb-actions-heading">
                <h2 id="kb-actions-heading">Actions</h2>
                <div className="kb-actions">
                  {a.status === 'draft' && a.publishedVersion !== a.currentVersion && (
                    <button
                      type="button"
                      className="primary"
                      disabled={busy}
                      onClick={() => act(() => knowledgeApi.submit(id))}
                    >
                      Submit for review
                    </button>
                  )}
                  {a.kind === 'known-issue' && (
                    <button
                      type="button"
                      className="secondary"
                      disabled={busy}
                      onClick={() =>
                        act(() => knowledgeApi.issueState(id, a.issueState === 'active' ? 'resolved' : 'active'))
                      }
                    >
                      {a.issueState === 'active' ? 'Mark resolved' : 'Mark active again'}
                    </button>
                  )}
                  {!confirmArchive && (
                    <button
                      type="button"
                      className="secondary danger"
                      disabled={busy}
                      onClick={() => setConfirmArchive(true)}
                    >
                      Archive
                    </button>
                  )}
                </div>
                {confirmArchive && (
                  <div className="dk-confirm kb-confirm" role="group" aria-label="Confirm archive">
                    <span>Archive this article? It stops showing in search and to the AI agent.</span>
                    <button
                      type="button"
                      className="danger small-button"
                      disabled={busy}
                      onClick={() => act(() => knowledgeApi.archive(id))}
                    >
                      Archive
                    </button>
                    <button type="button" className="secondary small-button" onClick={() => setConfirmArchive(false)}>
                      Keep
                    </button>
                  </div>
                )}
                {a.status === 'in-review' && (
                  <div className="kb-review">
                    <p className="small">
                      Version {a.currentVersion} is waiting for review
                      {a.reviewRequestedBy && ` (sent by ${a.reviewRequestedBy})`}.
                    </p>
                    <div className="field">
                      <label htmlFor="kb-comment">Comment</label>
                      <textarea
                        id="kb-comment"
                        rows={3}
                        maxLength={2000}
                        value={comment}
                        onChange={(e) => setComment(e.target.value)}
                      />
                    </div>
                    <div className="row">
                      <button
                        type="button"
                        className="primary"
                        disabled={busy || !detail.canApprove}
                        onClick={() => act(() => knowledgeApi.approve(id, comment))}
                      >
                        Approve and publish
                      </button>
                      <button
                        type="button"
                        className="secondary"
                        disabled={busy || !comment.trim()}
                        onClick={() => act(() => knowledgeApi.requestChanges(id, comment))}
                      >
                        Request changes
                      </button>
                    </div>
                    {!detail.canApprove && detail.approveNote && <p className="muted small">{detail.approveNote}</p>}
                  </div>
                )}
              </section>
            )}

            <section className="card" aria-labelledby="kb-versions-heading">
              <h2 id="kb-versions-heading">Version history</h2>
              <ol className="kb-versions">
                {detail.versions.map((v) => (
                  <li key={v.version}>
                    <button type="button" className="link" onClick={() => showVersion(v.version)}>
                      Version {v.version}
                    </button>
                    {v.version === a.publishedVersion && <span className="badge ok">Live</span>}
                    <div className="muted small">
                      {v.authorName}, {formatDate(v.createdUtc)}
                    </div>
                    {v.changeNote && <div className="small">{v.changeNote}</div>}
                  </li>
                ))}
              </ol>
            </section>

            {detail.approvals.length > 0 && (
              <section className="card" aria-labelledby="kb-approvals-heading">
                <h2 id="kb-approvals-heading">Approvals</h2>
                <ul className="kb-versions">
                  {detail.approvals.map((x, i) => (
                    <li key={i}>
                      <strong>{x.decision === 'approved' ? 'Approved' : 'Changes requested'}</strong> · version{' '}
                      {x.version}
                      <div className="muted small">
                        {x.approvedBy}, {formatDate(x.utc)}
                      </div>
                      {x.comment && <div className="small break">{x.comment}</div>}
                    </li>
                  ))}
                </ul>
              </section>
            )}

            {(detail.tickets.length > 0 || editor) && can(me, P.knowledgeDrafts) && (
              <section className="card" aria-labelledby="kb-tickets-heading">
                <h2 id="kb-tickets-heading">Tickets it answered</h2>
                {detail.tickets.length === 0 && <p className="muted small">None linked yet.</p>}
                <ul className="kb-versions">
                  {detail.tickets.map((t) => (
                    <li key={t.ticketId}>
                      <a href={`#/support/tickets/${t.ticketId}`}>{t.number}</a> {t.subject}
                      {editor && a.status !== 'archived' && (
                        <button
                          type="button"
                          className="link small"
                          disabled={busy}
                          onClick={() => act(() => knowledgeApi.unlinkTicket(id, t.ticketId))}
                        >
                          Remove
                        </button>
                      )}
                    </li>
                  ))}
                </ul>
              </section>
            )}
          </aside>
        </div>
      )}
    </>
  );
}

/** Draft → In review → Published, with the current step marked. Archived greys the steps out. */
function StatusStepper({
  status,
  publishedVersion,
  currentVersion,
}: {
  status: KbStatus;
  publishedVersion: number | null;
  currentVersion: number;
}) {
  const steps: { key: KbStatus; label: string; hint: string }[] = [
    { key: 'draft', label: 'Draft', hint: 'Being written' },
    { key: 'in-review', label: 'In review', hint: 'Waiting for the owner' },
    {
      key: 'published',
      label: 'Published',
      hint: publishedVersion !== null ? `Version ${publishedVersion} is live` : 'Readers see it',
    },
  ];
  const at = status === 'archived' ? -1 : steps.findIndex((s) => s.key === status);
  return (
    <div className={`kb-stepper${status === 'archived' ? ' archived' : ''}`}>
      <ol aria-label="Publishing status">
        {steps.map((s, i) => {
          const state = at < 0 ? 'off' : i < at ? 'done' : i === at ? 'current' : 'todo';
          return (
            <li key={s.key} className={`kb-step ${state}`} aria-current={state === 'current' ? 'step' : undefined}>
              <span className="kb-step-mark" aria-hidden="true">
                {state === 'done' ? '✓' : i + 1}
              </span>
              <span className="kb-step-text">
                <span className="kb-step-label">
                  {s.label}
                  <span className="visually-hidden">
                    {state === 'done'
                      ? ' (done)'
                      : state === 'current'
                        ? ' (current)'
                        : state === 'todo'
                          ? ' (to do)'
                          : ''}
                  </span>
                </span>
                <span className="kb-step-hint">
                  {s.key === 'draft' && state === 'current' ? `Version ${currentVersion}` : s.hint}
                </span>
              </span>
            </li>
          );
        })}
      </ol>
      {status === 'archived' && (
        <p className="kb-step-note small">Archived: hidden from search and from the AI agent.</p>
      )}
    </div>
  );
}

// ---------- The editor ----------

function toRequest(detail: KbArticleDetail | null): KbArticleRequest {
  if (!detail)
    return {
      title: '',
      body: '',
      summary: null,
      changeNote: null,
      kind: 'guide',
      audience: 'staff',
      module: null,
      ownerId: null,
      reviewDueUtc: null,
      externalHelpUrl: null,
      tags: [],
      usableByAi: false,
      issueState: null,
    };
  const a = detail.article;
  return {
    title: detail.current.title,
    body: detail.current.body,
    summary: detail.current.summary,
    changeNote: null,
    kind: a.kind,
    audience: a.audience,
    module: a.module,
    ownerId: a.ownerId,
    reviewDueUtc: a.reviewDueUtc,
    externalHelpUrl: a.externalHelpUrl,
    tags: a.tags,
    usableByAi: a.usableByAi,
    issueState: a.issueState,
  };
}

function ArticleForm({
  detail,
  onSaved,
  onCancel,
}: {
  detail: KbArticleDetail | null;
  onSaved: (d: KbArticleDetail) => void;
  onCancel: () => void;
}) {
  const owners = useOwners(true);
  const [form, setForm] = useState<KbArticleRequest>(() => toRequest(detail));
  const [tagText, setTagText] = useState(form.tags.join(', '));
  const [tab, setTab] = useState<'write' | 'preview'>('write');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  function set<K extends keyof KbArticleRequest>(key: K, value: KbArticleRequest[K]) {
    setForm((f) => ({ ...f, [key]: value }));
  }

  async function save(event: FormEvent) {
    event.preventDefault();
    setBusy(true);
    setError(null);
    const body: KbArticleRequest = {
      ...form,
      tags: tagText
        .split(',')
        .map((t) => t.trim())
        .filter((t) => t.length > 0),
      issueState: form.kind === 'known-issue' ? (form.issueState ?? 'active') : null,
    };
    try {
      onSaved(detail ? await knowledgeApi.edit(detail.article.id, body) : await knowledgeApi.create(body));
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  const dueDay = form.reviewDueUtc ? form.reviewDueUtc.slice(0, 10) : '';

  return (
    <form onSubmit={save} className="card kb-form" aria-label={detail ? 'Edit article' : 'New article'}>
      <div className="field">
        <label htmlFor="kb-title">Title</label>
        <input
          id="kb-title"
          required
          maxLength={200}
          value={form.title}
          onChange={(e) => set('title', e.target.value)}
        />
      </div>
      <div className="kb-meta">
        <div className="field">
          <label htmlFor="kb-f-kind">Kind</label>
          <select id="kb-f-kind" value={form.kind} onChange={(e) => set('kind', e.target.value as KbKind)}>
            {Object.entries(kbKindLabels).map(([value, label]) => (
              <option key={value} value={value}>
                {label}
              </option>
            ))}
          </select>
        </div>
        <div className="field">
          <label htmlFor="kb-f-audience">Audience</label>
          <select
            id="kb-f-audience"
            value={form.audience}
            onChange={(e) => set('audience', e.target.value as KbAudience)}
          >
            {Object.entries(kbAudienceLabels).map(([value, label]) => (
              <option key={value} value={value}>
                {label}
              </option>
            ))}
          </select>
        </div>
        <div className="field">
          <label htmlFor="kb-f-module">{form.kind === 'known-issue' ? 'Affects module' : 'Module'}</label>
          <input
            id="kb-f-module"
            maxLength={100}
            value={form.module ?? ''}
            onChange={(e) => set('module', e.target.value || null)}
          />
        </div>
        {form.kind === 'known-issue' && (
          <div className="field">
            <label htmlFor="kb-f-issue">Issue</label>
            <select
              id="kb-f-issue"
              value={form.issueState ?? 'active'}
              onChange={(e) => set('issueState', e.target.value as KbIssueState)}
            >
              <option value="active">Active</option>
              <option value="resolved">Resolved</option>
            </select>
          </div>
        )}
        <div className="field">
          <label htmlFor="kb-f-owner">Owner</label>
          <select id="kb-f-owner" value={form.ownerId ?? ''} onChange={(e) => set('ownerId', e.target.value || null)}>
            <option value="">{detail ? 'Keep' : 'Me'}</option>
            {owners.map((o) => (
              <option key={o.id} value={o.id}>
                {o.name}
              </option>
            ))}
          </select>
        </div>
        <div className="field">
          <label htmlFor="kb-f-due">Review due</label>
          <input
            id="kb-f-due"
            type="date"
            value={dueDay}
            onChange={(e) => set('reviewDueUtc', e.target.value ? `${e.target.value}T00:00:00Z` : null)}
          />
        </div>
      </div>
      <div className="field">
        <label htmlFor="kb-f-tags">Tags</label>
        <input
          id="kb-f-tags"
          value={tagText}
          placeholder="sms, reminders"
          onChange={(e) => setTagText(e.target.value)}
          aria-describedby="kb-f-tags-help"
        />
        <span id="kb-f-tags-help" className="muted small">
          Separate with commas.
        </span>
      </div>
      <div className="field">
        <label htmlFor="kb-f-url">Link to existing Kavanii help</label>
        <input
          id="kb-f-url"
          type="url"
          maxLength={500}
          placeholder="https://"
          value={form.externalHelpUrl ?? ''}
          onChange={(e) => set('externalHelpUrl', e.target.value || null)}
          aria-describedby="kb-f-url-help"
        />
        <span id="kb-f-url-help" className="muted small">
          Link to the guide already in Kavanii's help rather than copying it here.
        </span>
      </div>
      <div className="field">
        <label htmlFor="kb-f-summary">Summary</label>
        <input
          id="kb-f-summary"
          maxLength={500}
          value={form.summary ?? ''}
          onChange={(e) => set('summary', e.target.value || null)}
        />
      </div>

      <div className="kb-editor">
        <div className="kb-editor-tabs" role="group" aria-label="Write or preview">
          <button
            type="button"
            className={tab === 'write' ? 'primary' : 'secondary'}
            onClick={() => setTab('write')}
            aria-pressed={tab === 'write'}
          >
            Write
          </button>
          <button
            type="button"
            className={tab === 'preview' ? 'primary' : 'secondary'}
            onClick={() => setTab('preview')}
            aria-pressed={tab === 'preview'}
          >
            Preview
          </button>
          <span className="muted small">
            Markdown: # heading, **bold**, *italic*, - list, 1. steps, &gt; note, `code`, [link](https://…).{' '}
            {form.body.length.toLocaleString('en-AU')} / {maxBody.toLocaleString('en-AU')}
          </span>
        </div>
        <div className={`kb-editor-panes ${tab}`}>
          <div className="field kb-pane-write">
            <label htmlFor="kb-f-body" className="visually-hidden">
              Article
            </label>
            <textarea
              id="kb-f-body"
              rows={22}
              maxLength={maxBody}
              value={form.body}
              onChange={(e) => set('body', e.target.value)}
            />
          </div>
          <div className="kb-pane-preview" aria-label="Preview">
            <Markdown source={form.body} />
          </div>
        </div>
      </div>

      <div className="field checkbox">
        <input
          id="kb-f-ai"
          type="checkbox"
          checked={form.usableByAi}
          onChange={(e) => set('usableByAi', e.target.checked)}
        />
        <label htmlFor="kb-f-ai">The AI support agent may use this once it's published</label>
      </div>
      {detail && (
        <div className="field">
          <label htmlFor="kb-f-note">What changed</label>
          <input
            id="kb-f-note"
            maxLength={500}
            value={form.changeNote ?? ''}
            onChange={(e) => set('changeNote', e.target.value || null)}
          />
          <span className="muted small">
            Changing the title, summary or words makes a new version that needs approval.
          </span>
        </div>
      )}
      {error && (
        <p className="error" role="alert">
          {error}
        </p>
      )}
      <div className="row">
        <button type="submit" className="primary" disabled={busy}>
          {busy ? 'Saving…' : detail ? 'Save' : 'Save draft'}
        </button>
        <button type="button" className="secondary" onClick={onCancel}>
          Cancel
        </button>
      </div>
    </form>
  );
}
