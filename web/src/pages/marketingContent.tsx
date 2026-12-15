// Content drafts (AI drafts, second-person approval, recorded publishing).
import { useState, type FormEvent } from 'react';
import { errorMessage, formatDate } from '../api';
import { Markdown } from './knowledgeMarkdown';
import {
  aiDraftContent,
  contentAction,
  contentStatusLabels,
  contentTypeLabels,
  contentTypes,
  createContent,
  getContent,
  getContentDetail,
  publishContent,
  updateContent,
  type Connections,
  type ContentDetail,
  type ContentStatus,
  type ContentType,
} from './marketingApi';
import { ConfirmButton, EmptyState, ErrorText, Icon, Skeleton, useLoad } from './marketingShared';

const steps: ContentStatus[] = ['draft', 'in-review', 'approved', 'published'];

/** Draft → In review → Approved → Published, with the current step marked. */
function StatusStepper({ status }: { status: ContentStatus }) {
  const at = steps.indexOf(status);
  return (
    <ol className="mkt-stepper" aria-label="Approval steps">
      {steps.map((s, i) => {
        const state = status === 'archived' ? '' : i < at || (status === 'published' && i === at) ? 'done' : i === at ? 'current' : '';
        return (
          <li key={s} className={state || undefined} aria-current={i === at ? 'step' : undefined}>
            <span className="mkt-step-dot" aria-hidden="true">
              {state === 'done' ? <Icon name="check" size={13} /> : i + 1}
            </span>
            {contentStatusLabels[s]}
            {state === 'done' && <span className="visually-hidden"> (done)</span>}
          </li>
        );
      })}
      {status === 'archived' && (
        <li className="current">
          <span className="badge neutral">Archived</span>
        </li>
      )}
    </ol>
  );
}

const statusTone: Record<ContentStatus, string> = {
  draft: 'neutral',
  'in-review': 'warn',
  approved: 'ok',
  published: 'ok',
  archived: 'neutral',
};

// ---------- Content ----------

export function ContentTab({ conn, manage, id }: { conn: Connections; manage: boolean; id?: string }) {
  if (id) return <ContentEditor conn={conn} manage={manage} id={id} />;
  return <ContentList conn={conn} manage={manage} />;
}

function ContentList({ conn, manage }: { conn: Connections; manage: boolean }) {
  const [status, setStatus] = useState('');
  const list = useLoad(() => getContent(status || undefined).then((r) => r.items), [status]);
  const [mode, setMode] = useState<'none' | 'blank' | 'ai'>('none');

  return (
    <section aria-labelledby="mkt-content">
      <div className="gx-section-head">
        <div>
          <h2 id="mkt-content">Content</h2>
          <p>
            Every piece needs approval from someone other than its author (Platform Owners may approve their own).
            Publish records where it went live; there's no CMS connection yet.
          </p>
        </div>
        {manage && (
          <div className="row">
            <button type="button" className="secondary" disabled={!conn.ai.connected} aria-expanded={mode === 'ai'} onClick={() => setMode(mode === 'ai' ? 'none' : 'ai')}>
              <Icon name="sparkles" size={16} /> Draft with AI
            </button>
            <button type="button" className="primary" aria-expanded={mode === 'blank'} onClick={() => setMode(mode === 'blank' ? 'none' : 'blank')}>
              New draft
            </button>
          </div>
        )}
      </div>
      {manage && !conn.ai.connected && <p className="muted small">{conn.ai.message}</p>}
      {mode !== 'none' && <NewContent ai={mode === 'ai'} />}
      <div className="gx-toolbar">
        <span className="gx-field">
          <label htmlFor="content-status">Show</label>
          <select id="content-status" value={status} onChange={(e) => setStatus(e.target.value)}>
            <option value="">Everything but archived</option>
            {Object.entries(contentStatusLabels).map(([k, v]) => (
              <option key={k} value={k}>
                {v}
              </option>
            ))}
          </select>
        </span>
      </div>
      <ErrorText error={list.error} />
      {!list.data && !list.error && <Skeleton rows={4} variant="table" label="Loading content…" />}
      {list.data?.length === 0 && (
        <EmptyState icon="edit" title="No content here" text={status ? 'Nothing has this status right now.' : 'Start a draft, or let AI write a first version from a brief.'} />
      )}
      {list.data && list.data.length > 0 && (
        <table className="responsive card">
          <thead>
            <tr>
              <th scope="col">Title</th>
              <th scope="col">Type</th>
              <th scope="col">Status</th>
              <th scope="col">Author</th>
              <th scope="col">Updated</th>
            </tr>
          </thead>
          <tbody>
            {list.data.map((d) => (
              <tr key={d.id}>
                <td data-label="Title">
                  <a href={`#/marketing/content/${d.id}`}>{d.title}</a>
                  {d.aiDrafted && <span className="kb-ai-flag small"> AI draft</span>}
                  {d.targetKeyword && <div className="muted small">Keyword: {d.targetKeyword}</div>}
                </td>
                <td data-label="Type">{contentTypeLabels[d.type]}</td>
                <td data-label="Status">
                  <span className={`badge ${statusTone[d.status]}`}>{contentStatusLabels[d.status]}</span>
                </td>
                <td data-label="Author">{d.ownerName}</td>
                <td data-label="Updated" className="small">
                  {formatDate(d.updatedUtc)}
                </td>
              </tr>
            ))}
          </tbody>
        </table>
      )}
    </section>
  );
}

function NewContent({ ai }: { ai: boolean }) {
  const [type, setType] = useState<ContentType>('blog');
  const [title, setTitle] = useState('');
  const [brief, setBrief] = useState('');
  const [keyword, setKeyword] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  async function submit(e: FormEvent) {
    e.preventDefault();
    setBusy(true);
    setError(null);
    try {
      const d = ai
        ? await aiDraftContent({ type, brief, targetKeyword: keyword || undefined, title: title || undefined })
        : await createContent({ type, title, brief, targetKeyword: keyword, body: '' });
      window.location.hash = `#/marketing/content/${d.draft.id}`;
    } catch (err) {
      setError(errorMessage(err));
      setBusy(false);
    }
  }

  return (
    <form className="card grid-form" onSubmit={submit}>
      <div className="field">
        <label htmlFor="nc-type">Type</label>
        <select id="nc-type" value={type} onChange={(e) => setType(e.target.value as ContentType)}>
          {contentTypes.map((t) => (
            <option key={t} value={t}>
              {contentTypeLabels[t]}
            </option>
          ))}
        </select>
      </div>
      <div className="field">
        <label htmlFor="nc-title">Title{ai ? ' (optional)' : ''}</label>
        <input id="nc-title" required={!ai} maxLength={300} value={title} onChange={(e) => setTitle(e.target.value)} />
      </div>
      <div className="field">
        <label htmlFor="nc-keyword">Target keyword</label>
        <input id="nc-keyword" maxLength={200} value={keyword} onChange={(e) => setKeyword(e.target.value)} />
      </div>
      <div className="field">
        <label htmlFor="nc-brief">Brief{ai ? '' : ' (optional)'}</label>
        <textarea id="nc-brief" rows={3} required={ai} maxLength={4000} value={brief} onChange={(e) => setBrief(e.target.value)} />
      </div>
      <ErrorText error={error} />
      <div className="row">
        <button type="submit" className="primary" disabled={busy}>
          {ai ? (busy ? 'Drafting…' : 'Draft with AI') : 'Create draft'}
        </button>
      </div>
    </form>
  );
}

function ContentEditor({ manage, id }: { conn: Connections; manage: boolean; id: string }) {
  const { data, setData, error } = useLoad(() => getContentDetail(id), [id]);
  const [edit, setEdit] = useState<{ title: string; brief: string; body: string; targetKeyword: string } | null>(null);
  const [url, setUrl] = useState('');
  const [busy, setBusy] = useState(false);
  const [actionError, setActionError] = useState<string | null>(null);

  async function act(work: () => Promise<ContentDetail>) {
    setBusy(true);
    setActionError(null);
    try {
      setData(await work());
      setEdit(null);
    } catch (e) {
      setActionError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  if (error) return <ErrorText error={error} />;
  if (!data) return <Skeleton rows={4} label="Loading the draft…" />;
  const d = data.draft;
  const editable = manage && d.status !== 'published' && d.status !== 'archived';

  return (
    <section aria-labelledby="mkt-draft-title">
      <a className="gx-back" href="#/marketing/content">
        <Icon name="back" size={16} /> All content
      </a>
      <div className="gx-section-head">
        <h2 id="mkt-draft-title">
          {d.title} <span className={`badge ${statusTone[d.status]}`}>{contentStatusLabels[d.status]}</span>
        </h2>
        {manage && (
          <div className="row">
            {editable && !edit && (
              <button
                type="button"
                className="secondary"
                onClick={() => setEdit({ title: d.title, brief: d.brief ?? '', body: d.body, targetKeyword: d.targetKeyword ?? '' })}
              >
                Edit
              </button>
            )}
            {d.status === 'draft' && (
              <button type="button" className="primary" disabled={busy} onClick={() => act(() => contentAction(d.id, 'submit'))}>
                Send for review
              </button>
            )}
            {d.status === 'in-review' && data.canApprove && (
              <button type="button" className="primary" disabled={busy} onClick={() => act(() => contentAction(d.id, 'approve'))}>
                Approve
              </button>
            )}
            {(d.status === 'in-review' || d.status === 'approved') && (
              <button type="button" className="secondary" disabled={busy} onClick={() => act(() => contentAction(d.id, 'reject'))}>
                Send back to draft
              </button>
            )}
            {d.status !== 'archived' && (
              <ConfirmButton
                disabled={busy}
                label="Archive"
                question="Archive this piece? It leaves the content list."
                confirmLabel="Yes, archive"
                onConfirm={() => void act(() => contentAction(d.id, 'archive'))}
              />
            )}
          </div>
        )}
      </div>
      <StatusStepper status={d.status} />
      <p className="mkt-meta">
        {contentTypeLabels[d.type]} · v{d.version} · by {d.ownerName}
        {d.aiDrafted && ' (AI draft)'}
        {d.approverName && ` · approved by ${d.approverName} ${formatDate(d.approvedUtc)}`}
        {d.targetKeyword && ` · keyword “${d.targetKeyword}”`}
      </p>
      {data.approveBlockedReason && <p className="notice">{data.approveBlockedReason}</p>}
      {data.checks.length > 0 && d.status !== 'published' && d.status !== 'archived' && (
        <div className="notice warn" role="status">
          <strong>Fix before it can be approved:</strong>
          <ul className="mkt-checks">
            {data.checks.map((c, i) => (
              <li key={i}>{c.message}</li>
            ))}
          </ul>
          <span className="small">
            Checked against the brand profile in <a href="#/settings/brand">Admin → Settings → Brand &amp; product</a>.
          </span>
        </div>
      )}
      {data.message && (
        <p className="notice" role="status">
          {data.message}
        </p>
      )}
      <ErrorText error={actionError} />
      {d.status === 'published' && (
        <p className="notice ok">
          Published {formatDate(d.publishedUtc)}
          {d.publishedUrl && (
            <>
              {' '}
              at{' '}
              <a href={d.publishedUrl} target="_blank" rel="noreferrer noopener">
                {d.publishedUrl}
              </a>
            </>
          )}
          .
        </p>
      )}
      {manage && d.status === 'approved' && (
        <form
          className="card row"
          onSubmit={(e) => {
            e.preventDefault();
            void act(() => publishContent(d.id, url));
          }}
        >
          <div className="field inline grow">
            <label htmlFor="pub-url">Published at</label>
            <input id="pub-url" type="url" value={url} onChange={(e) => setUrl(e.target.value)} placeholder="https://kavanii.com.au/blog/..." />
            {(d.type === 'blog' || d.type === 'landing-page') && (
              <span className="muted small">
                Leave it empty to publish it to the website through GitHub (set up in Admin → Settings).
              </span>
            )}
          </div>
          <button type="submit" className="primary" disabled={busy}>
            {url.trim() ? 'Record as published' : 'Publish'}
          </button>
        </form>
      )}
      {edit ? (
        <form
          className="card"
          onSubmit={(e) => {
            e.preventDefault();
            void act(() => updateContent(d.id, edit));
          }}
        >
          {d.status === 'approved' && <p className="notice">Saving changes sends this back to draft; it must be approved again.</p>}
          <div className="field">
            <label htmlFor="ed-title">Title</label>
            <input id="ed-title" required maxLength={300} value={edit.title} onChange={(e) => setEdit({ ...edit, title: e.target.value })} />
          </div>
          <div className="field">
            <label htmlFor="ed-keyword">Target keyword</label>
            <input id="ed-keyword" maxLength={200} value={edit.targetKeyword} onChange={(e) => setEdit({ ...edit, targetKeyword: e.target.value })} />
          </div>
          <div className="field">
            <label htmlFor="ed-brief">Brief</label>
            <textarea id="ed-brief" rows={2} maxLength={4000} value={edit.brief} onChange={(e) => setEdit({ ...edit, brief: e.target.value })} />
          </div>
          <div className="field">
            <label htmlFor="ed-body">Body (Markdown)</label>
            <textarea id="ed-body" rows={18} value={edit.body} onChange={(e) => setEdit({ ...edit, body: e.target.value })} />
          </div>
          <div className="row">
            <button type="submit" className="primary" disabled={busy}>
              Save new version
            </button>
            <button type="button" className="secondary" onClick={() => setEdit(null)}>
              Cancel
            </button>
          </div>
        </form>
      ) : (
        <div className={`card${d.aiDrafted && d.status !== 'approved' && d.status !== 'published' ? ' kb-peach' : ''}`}>
          {d.brief && <p className="muted">Brief: {d.brief}</p>}
          {d.body ? <Markdown source={d.body} /> : <p className="muted">No body yet.</p>}
        </div>
      )}
      {data.versions.length > 1 && (
        <details className="card">
          <summary>Versions ({data.versions.length})</summary>
          <ul>
            {data.versions.map((v) => (
              <li key={v.version}>
                v{v.version} · {v.title} · {v.createdBy} · {formatDate(v.createdUtc)}
              </li>
            ))}
          </ul>
        </details>
      )}
    </section>
  );
}
