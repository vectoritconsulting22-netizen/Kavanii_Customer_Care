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
import { blank, ConnectedNote, ErrorText, NotConnected, useLoad } from './marketingShared';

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
      <div className="toolbar">
        <h2 id="mkt-content">Content</h2>
        {manage && (
          <div className="row">
            <button type="button" className="primary" onClick={() => setMode(mode === 'blank' ? 'none' : 'blank')}>
              New draft
            </button>
            <button type="button" className="secondary" disabled={!conn.ai.connected} onClick={() => setMode(mode === 'ai' ? 'none' : 'ai')}>
              Draft with AI
            </button>
          </div>
        )}
      </div>
      <p className="muted">
        Every piece needs approval from someone other than its author (Platform Owners may approve their own). Publish
        records where it went live; there's no CMS connection yet.
      </p>
      {manage && !conn.ai.connected && <p className="muted small">{conn.ai.message}</p>}
      {mode !== 'none' && <NewContent ai={mode === 'ai'} />}
      <div className="field inline">
        <label htmlFor="content-status">Show</label>
        <select id="content-status" value={status} onChange={(e) => setStatus(e.target.value)}>
          <option value="">Everything but archived</option>
          {Object.entries(contentStatusLabels).map(([k, v]) => (
            <option key={k} value={k}>
              {v}
            </option>
          ))}
        </select>
      </div>
      <ErrorText error={list.error} />
      {list.data?.length === 0 && <p className="muted">No content here.</p>}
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
                <td>
                  <a href={`#/marketing/content/${d.id}`}>{d.title}</a>
                  {d.aiDrafted && <span className="kb-ai-flag small"> AI draft</span>}
                  {d.targetKeyword && <div className="muted small">Keyword: {d.targetKeyword}</div>}
                </td>
                <td>{contentTypeLabels[d.type]}</td>
                <td>
                  <span className={`badge ${statusTone[d.status]}`}>{contentStatusLabels[d.status]}</span>
                </td>
                <td>{d.ownerName}</td>
                <td className="small">{formatDate(d.updatedUtc)}</td>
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
  if (!data) return <p>Loading…</p>;
  const d = data.draft;
  const editable = manage && d.status !== 'published' && d.status !== 'archived';

  return (
    <section aria-labelledby="mkt-draft-title">
      <p>
        <a href="#/marketing/content">← All content</a>
      </p>
      <div className="toolbar">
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
              <button type="button" className="secondary" disabled={busy} onClick={() => act(() => contentAction(d.id, 'archive'))}>
                Archive
              </button>
            )}
          </div>
        )}
      </div>
      <p className="muted small">
        {contentTypeLabels[d.type]} · v{d.version} · by {d.ownerName}
        {d.aiDrafted && ' (AI draft)'}
        {d.approverName && ` · approved by ${d.approverName} ${formatDate(d.approvedUtc)}`}
        {d.targetKeyword && ` · keyword “${d.targetKeyword}”`}
      </p>
      {data.approveBlockedReason && <p className="notice">{data.approveBlockedReason}</p>}
      <ErrorText error={actionError} />
      {d.status === 'published' && (
        <p className="notice">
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
          </div>
          <button type="submit" className="primary" disabled={busy}>
            Record as published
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
      <div className="toolbar">
        <h2 id="mkt-campaigns">Campaigns</h2>
        {manage && (
          <button type="button" className="primary" onClick={() => setAdding(!adding)}>
            {adding ? 'Close' : 'New campaign'}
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
      {list.data?.length === 0 && <p className="muted">No campaigns yet.</p>}
      {list.data && list.data.length > 0 && (
        <table className="responsive card">
          <thead>
            <tr>
              <th scope="col">Campaign</th>
              <th scope="col">Channel</th>
              <th scope="col">Audience</th>
              <th scope="col">Status</th>
              <th scope="col">Recorded sends</th>
            </tr>
          </thead>
          <tbody>
            {list.data.map((c) => (
              <tr key={c.id}>
                <td>
                  <a href={`#/marketing/campaigns/${c.id}`}>{c.name}</a>
                  <div className="muted small">{c.contentTitle ? `Content: ${c.contentTitle}` : 'No content linked'}</div>
                </td>
                <td>{channelLabels[c.channel]}</td>
                <td className="small">{audienceText(c)}</td>
                <td>
                  <span className="badge neutral">{c.status}</span>
                </td>
                <td>{c.sends}</td>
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
      <p className="notice">
        No email or SMS sender is connected, so campaigns are never actually sent from here: “Send” checks everything and
        records who it would go to.
      </p>
      {conn.sender.connected ? (
        <ConnectedNote status={conn.sender} />
      ) : (
        <NotConnected
          status={conn.sender}
          what="The Spam Act needs every commercial email or SMS to say who sent it and to carry a working unsubscribe link."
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
          <strong>
            {c.passed ? '✓' : '✗'} {c.label}
          </strong>{' '}
          <span className="small">{c.detail}</span>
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
    if (!window.confirm('Run the checks and record this campaign? Nothing is sent while no sender is connected.')) return;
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
  if (!data) return <p>Loading…</p>;
  const c = data.campaign;
  const open = c.status === 'draft' || c.status === 'scheduled';

  return (
    <section aria-labelledby="mkt-campaign-title">
      <p>
        <a href="#/marketing/campaigns">← All campaigns</a>
      </p>
      <div className="toolbar">
        <h2 id="mkt-campaign-title">
          {c.name} <span className="badge neutral">{c.status}</span>
        </h2>
        <div className="row">
          <button type="button" className="secondary" disabled={busy} onClick={runPreview}>
            Who would get this?
          </button>
          {manage && open && (
            <>
              <button type="button" className="secondary" onClick={() => setEditing(!editing)}>
                {editing ? 'Close' : 'Edit'}
              </button>
              <button type="button" className="primary" disabled={busy} onClick={send}>
                Send (record only)
              </button>
              <button
                type="button"
                className="danger"
                disabled={busy}
                onClick={() => cancelCampaign(id).then(setData, (e) => setMessage(errorMessage(e)))}
              >
                Cancel campaign
              </button>
            </>
          )}
        </div>
      </div>
      {message && <p className="notice">{message}</p>}
      <p className="muted small">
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
      {!conn.sender.connected && (c.channel === 'email' || c.channel === 'sms') && <NotConnected status={conn.sender} />}
      <div className="card">
        <h3>Checks before it can go out</h3>
        <Checks checks={data.checks} />
        {data.sends.length > 0 && (
          <p className="small">
            Recorded: {data.sends.map((s) => `${s.count} ${s.status === 'not-sent' ? 'recorded, not sent' : s.status}`).join(', ')}
          </p>
        )}
      </div>
      {preview && (
        <div className="card">
          <h3>Dry run</h3>
          {preview.note ? (
            <p>{preview.note}</p>
          ) : (
            <>
              <p>
                <strong>{preview.included}</strong> would get this; <strong>{preview.excluded}</strong> left out.
              </p>
              {preview.footer && (
                <p className="small">
                  Footer on every message: <code className="break">{preview.footer}</code>
                </p>
              )}
              <div className="mkt-two">
                <div>
                  <h4>Included</h4>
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
                  <h4>Left out</h4>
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
