import { useCallback, useEffect, useState } from 'react';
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
  if (!data) return <p>Loading…</p>;

  return (
    <section aria-labelledby="follow-heading">
      <h2 id="follow-heading">Sales follow-ups</h2>
      <p className="notice">{data.note}</p>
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
          <h3>Drafts waiting for you</h3>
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

      <h3>Suggested next actions</h3>
      {data.suggestions.length === 0 && <p className="muted">Nothing to follow up right now.</p>}
      {data.suggestions.length > 0 && (
        <table className="responsive">
          <thead>
            <tr>
              <th>Who</th>
              <th>Why</th>
              <th>Next action</th>
              <th>
                <span className="visually-hidden">Draft</span>
              </th>
            </tr>
          </thead>
          <tbody>
            {data.suggestions.map((s) => (
              <tr key={s.key}>
                <td data-label="Who">
                  {s.accountId ? <a href={`#/customers/${s.accountId}`}>{s.practiceName}</a> : s.practiceName}
                  <div className="muted small">
                    {kindLabels[s.kind]}
                    {s.orgNumber ? ` · ${s.orgNumber}` : ''}
                  </div>
                </td>
                <td data-label="Why">{s.reason}</td>
                <td data-label="Next action">{s.action}</td>
                <td className="actions">
                  {s.draftId ? (
                    <button type="button" className="secondary" onClick={() => setOpenId(s.draftId)}>
                      See draft
                    </button>
                  ) : (
                    <button type="button" onClick={() => void draft(s)} disabled={busyKey !== null}>
                      {busyKey === s.key ? 'Drafting…' : 'Draft an email'}
                    </button>
                  )}
                </td>
              </tr>
            ))}
          </tbody>
        </table>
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
    <li className="card insights-draft">
      <button type="button" className="insights-link" aria-expanded={open} onClick={onToggle}>
        <strong>{draft.practiceName}</strong> · {draft.subject}
      </button>
      <div className="muted small">
        {draft.reason} · {draft.source === 'ai' ? 'Drafted by AI' : 'From a template'} for {draft.createdByName},{' '}
        {formatDate(draft.createdUtc)}
        {draft.contactName ? ` · To ${draft.contactName}` : ''}
      </div>
      {open && (
        <div className="grid-form insights-draft-edit">
          <label>
            Subject
            <input value={subject} maxLength={200} onChange={(e) => setSubject(e.target.value)} />
          </label>
          <label>
            Email
            <textarea rows={9} value={body} maxLength={4000} onChange={(e) => setBody(e.target.value)} />
          </label>
          <div>
            <button type="button" onClick={() => void copy()}>
              Copy to send yourself
            </button>{' '}
            <button type="button" className="secondary" onClick={() => void save()} disabled={busy}>
              Save changes
            </button>{' '}
            <button type="button" className="secondary" onClick={() => void save('done')} disabled={busy}>
              I've sent it
            </button>{' '}
            <button type="button" className="secondary" onClick={() => void save('dismissed')} disabled={busy}>
              Dismiss
            </button>
          </div>
          {message && <p className="muted small">{message}</p>}
        </div>
      )}
    </li>
  );
}
