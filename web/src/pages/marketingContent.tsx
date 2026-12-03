// Content drafts (AI drafts, second-person approval, recorded publishing) and campaigns (consent-checked audiences).
import { useState, type FormEvent } from 'react';
import { errorMessage, formatDate } from '../api';
import { Markdown } from './knowledgeMarkdown';
import {
  aiDraftContent,
  australianStates,
  campaignChannels,
  cancelCampaign,
  channelLabels,
  contentAction,
  contentStatusLabels,
  contentTypeLabels,
  contentTypes,
  createCampaign,
  createContent,
  getCampaign,
  getCampaigns,
  getContent,
  getContentDetail,
  leadStatusLabels,
  leadStatuses,
  previewCampaign,
  publishContent,
  sendCampaign,
  specialties,
  updateCampaign,
  updateContent,
  type AudiencePreview,
  type Campaign,
  type CampaignInput,
  type ComplianceCheck,
  type Connections,
  type ContentDetail,
  type ContentStatus,
  type ContentType,
} from './marketingApi';
import { blank, ConfirmButton, ConnectedNote, EmptyState, ErrorText, Icon, NotConnected, Skeleton, useLoad } from './marketingShared';

const campaignTone: Record<Campaign['status'], string> = {
  draft: 'neutral',
  scheduled: 'info',
  recorded: 'ok',
  sent: 'ok',
  cancelled: 'bad',
};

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

// ---------- Campaigns ----------

export function CampaignsTab({ conn, manage, id }: { conn: Connections; manage: boolean; id?: string }) {
  const list = useLoad(() => getCampaigns().then((r) => r.items), []);
  const [adding, setAdding] = useState(false);
  if (id) return <CampaignView conn={conn} manage={manage} id={id} />;
  return (
    <section aria-labelledby="mkt-campaigns">
      <div className="gx-section-head">
        <div>
          <h2 id="mkt-campaigns">Email sends</h2>
          <p>
            One email or SMS to a consent-checked audience. Only people who agreed get it, and every send is checked
            against the Spam Act first. Plan whole campaigns in the Campaigns tab.
          </p>
        </div>
        {manage && (
          <button type="button" className="primary" aria-expanded={adding} onClick={() => setAdding(!adding)}>
            {adding ? 'Close' : 'New email send'}
          </button>
        )}
      </div>
      <SenderStatus conn={conn} />
      {adding && (
        <CampaignForm
          onSaved={(c) => {
            window.location.hash = `#/marketing/campaigns/${c.id}`;
          }}
        />
      )}
      <ErrorText error={list.error} />
      {!list.data && !list.error && <Skeleton rows={3} variant="table" label="Loading email sends…" />}
      {list.data?.length === 0 && <EmptyState icon="send" title="No email sends yet" text="Make one from approved content, then check who would get it." />}
      {list.data && list.data.length > 0 && (
        <table className="responsive card">
          <thead>
            <tr>
              <th scope="col">Email send</th>
              <th scope="col">Channel</th>
              <th scope="col">Audience</th>
              <th scope="col">Status</th>
              <th scope="col">Recorded sends</th>
            </tr>
          </thead>
          <tbody>
            {list.data.map((c) => (
              <tr key={c.id}>
                <td data-label="Email send">
                  <a href={`#/marketing/campaigns/${c.id}`}>{c.name}</a>
                  <div className="muted small">{c.contentTitle ? `Content: ${c.contentTitle}` : 'No content linked'}</div>
                </td>
                <td data-label="Channel">{channelLabels[c.channel]}</td>
                <td data-label="Audience" className="small">
                  {audienceText(c)}
                </td>
                <td data-label="Status">
                  <span className={`badge ${campaignTone[c.status] ?? 'neutral'}`}>{c.status}</span>
                </td>
                <td data-label="Recorded sends">{c.sends}</td>
              </tr>
            ))}
          </tbody>
        </table>
      )}
    </section>
  );
}

function SenderStatus({ conn }: { conn: Connections }) {
  return (
    <>
      {conn.sender.connected ? (
        <>
          <p className="notice">
            No email or SMS sender is connected, so campaigns are never actually sent from here: “Send” checks everything
            and records who it would go to.
          </p>
          <ConnectedNote status={conn.sender} />
        </>
      ) : (
        <NotConnected
          status={conn.sender}
          what="The Spam Act needs every commercial email or SMS to say who sent it and to carry a working unsubscribe link."
          still="Campaigns still work in record-only mode: “Send” runs every check and records who it would go to, but nothing is actually sent from here."
        />
      )}
    </>
  );
}

function audienceText(c: Campaign): string {
  if (c.channel === 'ads' || c.channel === 'social') return 'Run in the ad or social platform';
  const parts =
    c.audienceKind === 'customers'
      ? ['Customers', c.planCode && `plan ${c.planCode}`, c.specialty]
      : ['Leads', c.leadStatuses ?? 'open statuses', c.specialty, c.suburb, c.state];
  return parts.filter(Boolean).join(' · ');
}

function CampaignForm({ campaign, onSaved }: { campaign?: Campaign; onSaved: (c: Campaign) => void }) {
  const approved = useLoad(
    () => getContent().then((r) => r.items.filter((d) => d.status === 'approved' || d.status === 'published' || d.id === campaign?.contentDraftId)),
    [],
  );
  const [form, setForm] = useState<CampaignInput>({
    name: campaign?.name ?? '',
    channel: campaign?.channel ?? 'email',
    audienceKind: campaign?.audienceKind ?? 'leads',
    leadStatuses: campaign?.leadStatuses ?? '',
    specialty: campaign?.specialty ?? '',
    state: campaign?.state ?? '',
    suburb: campaign?.suburb ?? '',
    planCode: campaign?.planCode ?? '',
    scheduledUtc: campaign?.scheduledUtc ?? null,
    contentDraftId: campaign?.contentDraftId ?? null,
  });
  const [error, setError] = useState<string | null>(null);
  const chosen = new Set((form.leadStatuses ?? '').split(',').filter(Boolean));

  async function submit(e: FormEvent) {
    e.preventDefault();
    setError(null);
    try {
      const r = campaign ? await updateCampaign(campaign.id, form) : await createCampaign(form);
      onSaved(r.campaign);
    } catch (err) {
      setError(errorMessage(err));
    }
  }

  const toggleStatus = (s: string) => {
    const next = new Set(chosen);
    if (next.has(s)) next.delete(s);
    else next.add(s);
    setForm({ ...form, leadStatuses: [...next].join(',') });
  };

  return (
    <form className="card grid-form" onSubmit={submit}>
      <div className="field">
        <label htmlFor="cf-name">Name</label>
        <input id="cf-name" required maxLength={200} value={form.name} onChange={(e) => setForm({ ...form, name: e.target.value })} />
      </div>
      <div className="field">
        <label htmlFor="cf-channel">Channel</label>
        <select id="cf-channel" value={form.channel} onChange={(e) => setForm({ ...form, channel: e.target.value as CampaignInput['channel'] })}>
          {campaignChannels.map((c) => (
            <option key={c} value={c}>
              {channelLabels[c]}
            </option>
          ))}
        </select>
      </div>
      <div className="field">
        <label htmlFor="cf-content">Content (approved)</label>
        <select id="cf-content" value={form.contentDraftId ?? ''} onChange={(e) => setForm({ ...form, contentDraftId: e.target.value || null })}>
          <option value="">None yet</option>
          {approved.data?.map((d) => (
            <option key={d.id} value={d.id}>
              {d.title} ({contentStatusLabels[d.status]})
            </option>
          ))}
        </select>
      </div>
      <div className="field">
        <label htmlFor="cf-when">Schedule (optional)</label>
        <input
          id="cf-when"
          type="datetime-local"
          value={form.scheduledUtc ? toLocalInput(form.scheduledUtc) : ''}
          onChange={(e) => setForm({ ...form, scheduledUtc: e.target.value ? new Date(e.target.value).toISOString() : null })}
        />
      </div>
      {(form.channel === 'email' || form.channel === 'sms') && (
        <fieldset>
          <legend>Audience</legend>
          <div className="row">
            <label className="choice">
              <input type="radio" checked={form.audienceKind === 'leads'} onChange={() => setForm({ ...form, audienceKind: 'leads' })} /> Leads
            </label>
            <label className="choice">
              <input type="radio" checked={form.audienceKind === 'customers'} onChange={() => setForm({ ...form, audienceKind: 'customers' })} />{' '}
              Customers
            </label>
          </div>
          {form.audienceKind === 'leads' ? (
            <>
              <p className="small muted">Lead statuses (none ticked = all open leads). Do-not-contact leads are never included.</p>
              <div className="row">
                {leadStatuses
                  .filter((s) => s !== 'do-not-contact')
                  .map((s) => (
                    <label key={s} className="choice">
                      <input type="checkbox" checked={chosen.has(s)} onChange={() => toggleStatus(s)} /> {leadStatusLabels[s]}
                    </label>
                  ))}
              </div>
              <div className="row">
                <div className="field inline">
                  <label htmlFor="cf-suburb">Suburb</label>
                  <input id="cf-suburb" value={form.suburb ?? ''} onChange={(e) => setForm({ ...form, suburb: e.target.value })} />
                </div>
                <div className="field inline">
                  <label htmlFor="cf-state">State</label>
                  <select id="cf-state" value={form.state ?? ''} onChange={(e) => setForm({ ...form, state: e.target.value })}>
                    <option value="">Any</option>
                    {australianStates.map((s) => (
                      <option key={s}>{s}</option>
                    ))}
                  </select>
                </div>
              </div>
            </>
          ) : (
            <div className="field inline">
              <label htmlFor="cf-plan">Plan code</label>
              <input id="cf-plan" value={form.planCode ?? ''} onChange={(e) => setForm({ ...form, planCode: e.target.value })} placeholder="KAV102" />
            </div>
          )}
          <div className="field inline">
            <label htmlFor="cf-specialty">Specialty</label>
            <select id="cf-specialty" value={form.specialty ?? ''} onChange={(e) => setForm({ ...form, specialty: e.target.value })}>
              <option value="">Any</option>
              {specialties.map((s) => (
                <option key={s}>{s}</option>
              ))}
            </select>
          </div>
        </fieldset>
      )}
      <ErrorText error={error} />
      <div className="row">
        <button type="submit" className="primary">
          Save campaign
        </button>
      </div>
    </form>
  );
}

function toLocalInput(iso: string): string {
  const d = new Date(iso);
  const pad = (n: number) => String(n).padStart(2, '0');
  return `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}T${pad(d.getHours())}:${pad(d.getMinutes())}`;
}

function Checks({ checks }: { checks: ComplianceCheck[] }) {
  return (
    <ul className="mkt-checks">
      {checks.map((c) => (
        <li key={c.id} className={c.passed ? 'ok' : 'bad'}>
          <Icon name={c.passed ? 'check' : 'x'} size={16} />
          <span>
            <strong>
              <span className="visually-hidden">{c.passed ? 'Passed: ' : 'Failed: '}</span>
              {c.label}
            </strong>{' '}
            <span className="small">{c.detail}</span>
          </span>
        </li>
      ))}
    </ul>
  );
}

function CampaignView({ conn, manage, id }: { conn: Connections; manage: boolean; id: string }) {
  const { data, setData, error, reload } = useLoad(() => getCampaign(id), [id]);
  const [preview, setPreview] = useState<AudiencePreview | null>(null);
  const [editing, setEditing] = useState(false);
  const [message, setMessage] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  async function runPreview() {
    setBusy(true);
    setMessage(null);
    try {
      setPreview(await previewCampaign(id));
    } catch (e) {
      setMessage(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  async function send() {
    setBusy(true);
    try {
      setMessage((await sendCampaign(id)).message);
      reload();
    } catch (e) {
      setMessage(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  if (error) return <ErrorText error={error} />;
  if (!data) return <Skeleton rows={4} label="Loading the campaign…" />;
  const c = data.campaign;
  const passed = data.checks.filter((x) => x.passed).length;
  const open = c.status === 'draft' || c.status === 'scheduled';

  return (
    <section aria-labelledby="mkt-campaign-title">
      <a className="gx-back" href="#/marketing/campaigns">
        <Icon name="back" size={16} /> All email sends
      </a>
      <div className="gx-section-head">
        <h2 id="mkt-campaign-title">
          {c.name} <span className={`badge ${campaignTone[c.status] ?? 'neutral'}`}>{c.status}</span>
        </h2>
        <div className="row">
          <button type="button" className="secondary" disabled={busy} onClick={runPreview}>
            <Icon name="users" size={16} /> Who would get this?
          </button>
          {manage && open && (
            <>
              <button type="button" className="secondary" aria-expanded={editing} onClick={() => setEditing(!editing)}>
                {editing ? 'Close' : 'Edit'}
              </button>
              <ConfirmButton
                className="primary"
                disabled={busy}
                label="Send (record only)"
                question="Run the checks and record this campaign? Nothing is sent while no sender is connected."
                confirmLabel="Run checks and record"
                onConfirm={() => void send()}
              />
              <ConfirmButton
                className="danger"
                tone="bad"
                disabled={busy}
                label="Cancel campaign"
                question="Cancel this campaign? It can't be sent afterwards."
                confirmLabel="Yes, cancel it"
                onConfirm={() => void cancelCampaign(id).then(setData, (e) => setMessage(errorMessage(e)))}
              />
            </>
          )}
        </div>
      </div>
      {message && (
        <p className="notice" role="status">
          {message}
        </p>
      )}
      <p className="mkt-meta">
        {channelLabels[c.channel]} · {audienceText(c)} · content {blank(c.contentTitle, 'not linked')} ·{' '}
        {c.scheduledUtc ? `scheduled ${formatDate(c.scheduledUtc)}` : 'not scheduled'} · created by {c.createdBy}
      </p>
      {editing && (
        <CampaignForm
          campaign={c}
          onSaved={() => {
            setEditing(false);
            reload();
          }}
        />
      )}
      {!conn.sender.connected && (c.channel === 'email' || c.channel === 'sms') && (
        <NotConnected
          status={conn.sender}
          what="Until a sender is connected, “Send” only runs the checks below and records who it would go to."
        />
      )}
      <div className="card">
        <h3>
          Checks before it can go out{' '}
          <span className={`badge ${passed === data.checks.length ? 'ok' : 'bad'}`}>
            {passed} of {data.checks.length} pass
          </span>
        </h3>
        <Checks checks={data.checks} />
        {data.sends.length > 0 && (
          <p className="small">
            Recorded: {data.sends.map((s) => `${s.count} ${s.status === 'not-sent' ? 'recorded, not sent' : s.status}`).join(', ')}
          </p>
        )}
      </div>
      {preview && (
        <div className="card" aria-live="polite">
          <h3>Who would get this (dry run)</h3>
          {preview.note ? (
            <p>{preview.note}</p>
          ) : (
            <>
              <div className="mkt-audience">
                <p className="mkt-audience-stat ok">
                  <strong>{preview.included}</strong> <span>would get this</span>
                </p>
                <p className="mkt-audience-stat warn">
                  <strong>{preview.excluded}</strong> <span>left out, with the reason below</span>
                </p>
                <p className="mkt-audience-stat">
                  <strong>{channelLabels[c.channel]}</strong> <span>{audienceText(c)}</span>
                </p>
              </div>
              {preview.footer && (
                <div className="mkt-footer-preview">
                  <strong>Footer on every message:</strong> <code className="break">{preview.footer}</code>
                </div>
              )}
              <div className="mkt-two">
                <div>
                  <h4>Included ({preview.recipients.length})</h4>
                  {preview.recipients.length === 0 && <p className="muted small">Nobody.</p>}
                  <ul className="mkt-list small">
                    {preview.recipients.map((r) => (
                      <li key={r.recipientId + r.address}>
                        {r.name} · <span className="break">{r.address}</span>
                        <div className="muted">{r.basis}</div>
                      </li>
                    ))}
                  </ul>
                </div>
                <div>
                  <h4>Left out ({preview.exclusions.length})</h4>
                  {preview.exclusions.length === 0 && <p className="muted small">Nobody.</p>}
                  <ul className="mkt-list small">
                    {preview.exclusions.map((x, i) => (
                      <li key={i}>
                        {x.name} {x.address && <span className="break">· {x.address}</span>} — <strong>{x.reason}</strong>
                      </li>
                    ))}
                  </ul>
                </div>
              </div>
            </>
          )}
        </div>
      )}
    </section>
  );
}
