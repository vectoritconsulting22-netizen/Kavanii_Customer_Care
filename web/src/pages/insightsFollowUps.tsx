import { useCallback, useEffect, useRef, useState } from 'react';
import { errorMessage, formatDate } from '../api';
import {
  createDraft,
  getFollowUps,
  updateDraft,
  type FollowUpDraft,
  type FollowUps,
  type FollowUpSuggestion,
  type InsightsOverview,
} from './insightsApi';
import { EmptyState, Icon, Skeleton } from './marketingShared';

const kindTone: Record<FollowUpSuggestion['kind'], string> = { trial: 'info', 'at-risk': 'bad', lead: 'neutral' };

const kindLabels: Record<FollowUpSuggestion['kind'], string> = {
  trial: 'Trial',
  'at-risk': 'At-risk customer',
  lead: 'Lead',
};

/** Who to contact next, with a short email drafted for a person to edit and send themselves. */
export function FollowUpsView({ overview }: { overview: InsightsOverview }) {
  void overview;
  const [data, setData] = useState<FollowUps | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [busyKey, setBusyKey] = useState<string | null>(null);
  const [openId, setOpenId] = useState<string | null>(null);

  const load = useCallback(() => {
    getFollowUps()
      .then((d) => {
        setData(d);
        setError(null);
      })
      .catch((e) => setError(errorMessage(e)));
  }, []);

  useEffect(load, [load]);

  async function draft(s: FollowUpSuggestion) {
    setBusyKey(s.key);
    try {
      const d = await createDraft(s.kind, s.accountId, s.leadId);
      setOpenId(d.id);
      load();
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusyKey(null);
    }
  }

  if (error && !data)
    return (
      <p className="error" role="alert">
        {error}
      </p>
    );
  if (!data) return <Skeleton rows={4} variant="cards" label="Loading follow-ups…" />;

  return (
    <section aria-labelledby="follow-heading">
      <div className="gx-section-head">
        <div>
          <h2 id="follow-heading">Sales follow-ups</h2>
          <p>Who to contact next, with a short email drafted for you to edit and send yourself.</p>
        </div>
      </div>
      <p className="notice insights-nothing-sent">
        <Icon name="shield" size={16} /> <span>{data.note}</span>
      </p>
      {!data.aiAvailable && (
        <p className="muted small">AI isn't connected for this, so drafts start from a plain template.</p>
      )}
      {error && (
        <p className="error" role="alert">
          {error}
        </p>
      )}

      {data.drafts.length > 0 && (
        <>
          <h3 className="insights-group">
            Drafts waiting for you <span className="badge info">{data.drafts.length}</span>
          </h3>
          <ul className="insights-drafts">
            {data.drafts.map((d) => (
              <DraftCard
                key={d.id}
                draft={d}
                open={openId === d.id}
                onToggle={() => setOpenId(openId === d.id ? null : d.id)}
                onChanged={load}
              />
            ))}
          </ul>
        </>
      )}

      <h3 className="insights-group">
        Suggested next actions <span className="badge neutral">{data.suggestions.length}</span>
      </h3>
      {data.suggestions.length === 0 && <EmptyState icon="check" title="Nothing to follow up right now" />}
      {data.suggestions.length > 0 && (
        <ul className="insights-suggest-list">
          {data.suggestions.map((s) => (
            <li key={s.key} className="insights-suggest">
              <div className="insights-suggest-main">
                <p className="insights-suggest-who">
                  {s.accountId ? <a href={`#/customers/${s.accountId}`}>{s.practiceName}</a> : <strong>{s.practiceName}</strong>}{' '}
                  <span className={`badge ${kindTone[s.kind]}`}>{kindLabels[s.kind]}</span>
                  {s.orgNumber && <span className="muted small">{s.orgNumber}</span>}
                </p>
                <p className="small">
                  <span className="muted">Why: </span>
                  {s.reason}
                </p>
                <p className="small">
                  <span className="muted">Next: </span>
                  {s.action}
                </p>
              </div>
              <div className="insights-suggest-action">
                {s.draftId ? (
                  <button type="button" className="secondary" onClick={() => setOpenId(s.draftId)}>
                    See draft
                  </button>
                ) : (
                  <button type="button" className="primary" onClick={() => void draft(s)} disabled={busyKey !== null}>
                    <Icon name="mail" size={16} /> {busyKey === s.key ? 'Drafting…' : 'Draft an email'}
                  </button>
                )}
              </div>
            </li>
          ))}
        </ul>
      )}
    </section>
  );
}

function DraftCard({
  draft,
  open,
  onToggle,
  onChanged,
}: {
  draft: FollowUpDraft;
  open: boolean;
  onToggle: () => void;
  onChanged: () => void;
}) {
  const [subject, setSubject] = useState(draft.subject);
  const [body, setBody] = useState(draft.body);
  const [busy, setBusy] = useState(false);
  const [message, setMessage] = useState<string | null>(null);
  const ref = useRef<HTMLLIElement>(null);

  useEffect(() => {
    if (open) ref.current?.scrollIntoView?.({ block: 'nearest' });
  }, [open]);

  async function save(status?: FollowUpDraft['status']) {
    setBusy(true);
    setMessage(null);
    try {
      await updateDraft(draft.id, { subject, body, status });
      setMessage(status ? null : 'Saved.');
      if (status) onChanged();
    } catch (e) {
      setMessage(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  async function copy() {
    try {
      await navigator.clipboard.writeText(`Subject: ${subject}\n\n${body}`);
      setMessage('Copied. Paste it into your email.');
    } catch {
      setMessage("Couldn't copy. Select the text and copy it yourself.");
    }
  }

  return (
    <li ref={ref} className={`card insights-draft${open ? ' open' : ''}`}>
      <div className="insights-draft-head">
        <div>
          <p className="insights-draft-to">
            <strong>{draft.practiceName}</strong>
            {draft.contactName ? <span className="muted"> · To {draft.contactName}</span> : ''}
          </p>
          <p className="muted small">
            {draft.reason} · {draft.source === 'ai' ? 'Drafted by AI' : 'From a template'} for {draft.createdByName},{' '}
            {formatDate(draft.createdUtc)}
          </p>
        </div>
        <span className={`badge ${draft.source === 'ai' ? 'info' : 'neutral'}`}>{draft.source === 'ai' ? 'AI draft' : 'Template'}</span>
      </div>
      {!open && (
        <div className="insights-draft-preview">
          <p className="insights-draft-subject">{subject}</p>
          <p className="insights-draft-body">{body}</p>
        </div>
      )}
      {open && (
        <div className="grid-form insights-draft-edit">
          <label className="field">
            Subject
            <input value={subject} maxLength={200} onChange={(e) => setSubject(e.target.value)} />
          </label>
          <label className="field">
            Email
            <textarea rows={9} value={body} maxLength={4000} onChange={(e) => setBody(e.target.value)} />
          </label>
        </div>
      )}
      <div className="insights-draft-actions">
        <button type="button" className="primary" onClick={() => void copy()}>
          <Icon name="copy" size={16} /> Copy to send yourself
        </button>
        <button type="button" className="secondary" aria-expanded={open} onClick={onToggle}>
          <Icon name="edit" size={16} /> {open ? 'Close editor' : 'Edit'}
        </button>
        {open && (
          <button type="button" className="secondary" onClick={() => void save()} disabled={busy}>
            Save changes
          </button>
        )}
        <span className="insights-draft-end">
          <button type="button" className="secondary" onClick={() => void save('done')} disabled={busy}>
            <Icon name="check" size={16} /> I've sent it
          </button>
          <button type="button" className="link insights-dismiss" onClick={() => void save('dismissed')} disabled={busy}>
            Dismiss
          </button>
        </span>
      </div>
      {message && (
        <p className="muted small" role="status">
          {message}
        </p>
      )}
    </li>
  );
}
