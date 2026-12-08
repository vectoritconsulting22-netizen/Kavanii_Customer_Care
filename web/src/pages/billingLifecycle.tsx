import { useEffect, useState, type FormEvent } from 'react';
import {
  api,
  errorMessage,
  formatDate,
  formatDay,
  type AccountDetail,
  type StripeMismatchList,
  type SubscriptionChange,
  type SubscriptionPolicy,
  type TrialCreditGrant,
} from '../api';
import { useInlineConfirm } from './coreUi';

// Subscription lifecycle (contract 7): history, billing details, trial credits, the policy and the Stripe check.

/** Every change to the account's status or plan, newest first. */
export function HistoryCard({ account }: { account: AccountDetail }) {
  const [items, setItems] = useState<SubscriptionChange[] | null>(null);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    setItems(null);
    setError(null);
    api<{ items: SubscriptionChange[] }>(`/api/billing/accounts/${account.id}/history`)
      .then((r) => setItems(r.items))
      .catch((e) => setError(errorMessage(e)));
  }, [account.id, account.status, account.planCode, account.updatedUtc]);

  return (
    <section className="card" aria-labelledby="history-heading">
      <h3 id="history-heading">Status history</h3>
      {error && (
        <p className="error" role="alert">
          {error}
        </p>
      )}
      {!items && !error && <p className="muted small">Loading…</p>}
      {items && items.length === 0 && <p className="muted small">No changes recorded yet.</p>}
      {items && items.length > 0 && (
        <ol className="ba-timeline">
          {items.map((c) => (
            <li key={c.id}>
              <span className="ba-timeline-dot" aria-hidden="true" />
              <div className="ba-timeline-body">
                <p className="ba-timeline-what">
                  {c.field === 'plan' ? 'Plan: ' : c.field === 'price' ? 'Price: ' : ''}
                  {c.oldLabel ? `${c.oldLabel} to ${c.newLabel ?? 'none'}` : `Started as ${c.newLabel ?? 'none'}`}
                </p>
                <p className="muted small">
                  <time dateTime={c.changedUtc}>{formatDate(c.changedUtc)}</time>
                  {c.changedByName && <> · by {c.changedByName}</>}
                </p>
                {c.reason && <p className="small ba-timeline-why">{c.reason}</p>}
              </div>
            </li>
          ))}
        </ol>
      )}
    </section>
  );
}

/** ABN, billing address and billing email. */
export function BillingDetailsAction({
  account: a,
  onDone,
}: {
  account: AccountDetail;
  onDone: (updated: AccountDetail, message: string) => void;
}) {
  const [abn, setAbn] = useState(a.abn ?? '');
  const [address, setAddress] = useState(a.billingAddress ?? '');
  const [email, setEmail] = useState(a.billingEmail ?? '');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    setAbn(a.abn ?? '');
    setAddress(a.billingAddress ?? '');
    setEmail(a.billingEmail ?? '');
  }, [a.abn, a.billingAddress, a.billingEmail]);

  async function submit(event: FormEvent) {
    event.preventDefault();
    setBusy(true);
    setError(null);
    try {
      const updated = await api<AccountDetail>(`/api/billing/accounts/${a.id}/billing-details`, {
        method: 'PUT',
        body: { abn, billingAddress: address, billingEmail: email },
      });
      onDone(updated, 'Billing details saved.');
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  return (
    <form className="action" onSubmit={submit} aria-labelledby="details-heading">
      <p className="muted small">Shown on invoices. Leave a box empty to clear it.</p>
      <div className="field">
        <label htmlFor="bd-abn">ABN</label>
        <input id="bd-abn" inputMode="numeric" autoComplete="off" value={abn} onChange={(e) => setAbn(e.target.value)} />
      </div>
      <div className="field">
        <label htmlFor="bd-address">Billing address</label>
        <textarea id="bd-address" rows={3} maxLength={500} value={address} onChange={(e) => setAddress(e.target.value)} />
      </div>
      <div className="field">
        <label htmlFor="bd-email">Billing email</label>
        <input id="bd-email" type="email" maxLength={254} value={email} onChange={(e) => setEmail(e.target.value)} />
      </div>
      {error && (
        <p className="error" role="alert">
          {error}
        </p>
      )}
      <button type="submit" className="secondary" disabled={busy}>
        {busy ? 'Saving…' : 'Save details'}
      </button>
    </form>
  );
}

function newRequestId(): string {
  return typeof crypto !== 'undefined' && 'randomUUID' in crypto
    ? crypto.randomUUID()
    : '10000000-1000-4000-8000-100000000000'.replace(/[018]/g, (c) =>
        (Number(c) ^ (Math.random() * 16) >> (Number(c) / 4)).toString(16),
      );
}

/** Adds AI credits to a trial practice's wallet in Kavanii. */
export function TrialCreditsAction({ account: a }: { account: AccountDetail }) {
  const [credits, setCredits] = useState('500');
  const [reason, setReason] = useState('');
  // One id per request: trying again after an error reuses it, so Kavanii adds the credits once.
  const [requestId, setRequestId] = useState(newRequestId);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [done, setDone] = useState<string | null>(null);
  const [grants, setGrants] = useState<TrialCreditGrant[]>([]);
  const [ask, confirmUi] = useInlineConfirm();

  useEffect(() => {
    api<{ items: TrialCreditGrant[] }>(`/api/billing/accounts/${a.id}/trial-credits`)
      .then((r) => setGrants(r.items))
      .catch(() => setGrants([]));
  }, [a.id, done]);

  const amount = Number(credits);
  const valid = Number.isInteger(amount) && amount >= 1 && amount <= 10000 && reason.trim().length > 0;

  async function submit(event: FormEvent) {
    event.preventDefault();
    if (!valid) return;
    const ok = await ask(`Add ${amount.toLocaleString('en-AU')} AI credits to ${a.practiceName}'s trial?\n\nThey can be used for AI features in Kavanii. Nothing is charged.`);
    if (!ok) return;
    setBusy(true);
    setError(null);
    setDone(null);
    try {
      const result = await api<{ ok: boolean; message: string }>(`/api/billing/accounts/${a.id}/trial-credits`, {
        method: 'POST',
        body: { credits: amount, reason: reason.trim(), requestId },
      });
      setDone(result.message);
      setReason('');
      setRequestId(newRequestId());
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  return (
    <form className="action" onSubmit={submit} aria-labelledby="credits-heading">
      <p className="muted small">Gives a practice on a trial more AI credits to try AI features. 1 to 10,000 credits.</p>
      <div className="field">
        <label htmlFor="tc-credits">Credits</label>
        <input
          id="tc-credits"
          type="number"
          min={1}
          max={10000}
          step={1}
          required
          value={credits}
          onChange={(e) => {
            setCredits(e.target.value);
            setRequestId(newRequestId());
          }}
        />
      </div>
      <div className="field">
        <label htmlFor="tc-reason">Reason</label>
        <input
          id="tc-reason"
          required
          maxLength={500}
          value={reason}
          onChange={(e) => {
            setReason(e.target.value);
            setRequestId(newRequestId());
          }}
        />
      </div>
      {error && (
        <p className="error" role="alert">
          {error}
        </p>
      )}
      <div role="status">{done && <p className="notice ok small">{done}</p>}</div>
      <button type="submit" className="secondary" disabled={busy || !valid}>
        {busy ? 'Adding…' : 'Add credits'}
      </button>
      {confirmUi}
      {grants.length > 0 && (
        <ul className="muted small">
          {grants.slice(0, 5).map((g) => (
            <li key={g.id}>
              {formatDay(g.createdUtc)}: {g.credits.toLocaleString('en-AU')} credits, {outcomeText(g.outcome)}
              {g.staffName ? ` by ${g.staffName}` : ''}. {g.reason}
            </li>
          ))}
        </ul>
      )}
    </form>
  );
}

function outcomeText(outcome: TrialCreditGrant['outcome']): string {
  switch (outcome) {
    case 'granted':
      return 'added';
    case 'duplicate':
      return 'already added';
    case 'not-on-trial':
      return 'not added (not on a trial)';
    case 'failed':
      return 'not added (error)';
    default:
      return 'sending';
  }
}

/** The subscription policy Kavanii also uses. Everyone with billing access can see it; only Admins change it. */
export function SubscriptionPolicyCard({
  canEdit,
  onLoaded,
}: {
  canEdit: boolean;
  onLoaded?: (policy: SubscriptionPolicy) => void;
}) {
  const [policy, setPolicy] = useState<SubscriptionPolicy | null>(null);
  const [form, setForm] = useState({ trialDays: '', graceDays: '', trialAiCredits: '', unusedTrialRetentionDays: '' });
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [message, setMessage] = useState<string | null>(null);

  function load(p: SubscriptionPolicy) {
    setPolicy(p);
    onLoaded?.(p);
    setForm({
      trialDays: String(p.trialDays),
      graceDays: String(p.graceDays),
      trialAiCredits: String(p.trialAiCredits),
      unusedTrialRetentionDays: String(p.unusedTrialRetentionDays),
    });
  }

  useEffect(() => {
    api<SubscriptionPolicy>('/api/billing/policy')
      .then(load)
      .catch((e) => setError(errorMessage(e)));
  }, []);

  async function submit(event: FormEvent) {
    event.preventDefault();
    setBusy(true);
    setError(null);
    setMessage(null);
    try {
      const saved = await api<SubscriptionPolicy>('/api/billing/policy', {
        method: 'PUT',
        body: {
          trialDays: Number(form.trialDays),
          graceDays: Number(form.graceDays),
          trialAiCredits: Number(form.trialAiCredits),
          unusedTrialRetentionDays: Number(form.unusedTrialRetentionDays),
        },
      });
      load(saved);
      setMessage(saved.message ?? 'Saved.');
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  const fields: { key: keyof typeof form; label: string; help: string; min: number; max: number }[] = [
    { key: 'trialDays', label: 'Trial length (days)', help: '1 to 90. For new sign-ups.', min: 1, max: 90 },
    { key: 'graceDays', label: 'Days to pay after retries (grace)', help: '0 to 60.', min: 0, max: 60 },
    { key: 'trialAiCredits', label: 'AI credits for a new trial', help: '0 to 100,000. 1,000 is about $20.', min: 0, max: 100000 },
    { key: 'unusedTrialRetentionDays', label: 'Keep unused trials (days)', help: '7 to 365. Never erased automatically.', min: 7, max: 365 },
  ];

  return (
    <div className="ba-panel" data-test="subscription-rules">
      <p className="muted small">Kavanii uses these too. Changes are sent to Kavanii straight away, and again every day.</p>
      {error && (
        <p className="error" role="alert">
          {error}
        </p>
      )}
      {policy && (
        <form onSubmit={submit}>
          <div className="bl-policy-grid">
            {fields.map((f) => (
              <div className="field" key={f.key}>
                <label htmlFor={`policy-${f.key}`}>{f.label}</label>
                <input
                  id={`policy-${f.key}`}
                  type="number"
                  min={f.min}
                  max={f.max}
                  step={1}
                  required
                  disabled={!canEdit}
                  value={form[f.key]}
                  onChange={(e) => setForm({ ...form, [f.key]: e.target.value })}
                />
                <span className="muted small">{f.help}</span>
              </div>
            ))}
          </div>
          <p className="muted small">
            {!policy.kavaniiConnected
              ? 'The Kavanii connection isn’t set up on this server.'
              : policy.pushPending
                ? `Waiting to send to Kavanii${policy.lastError ? `: ${policy.lastError}` : '.'}`
                : `Kavanii last got these on ${formatDate(policy.lastSentUtc)}.`}
          </p>
          <div role="status">{message && <p className="notice ok small">{message}</p>}</div>
          {canEdit ? (
            <button type="submit" className="secondary" disabled={busy}>
              {busy ? 'Saving…' : 'Save rules'}
            </button>
          ) : (
            <p className="muted small">Only Admins can change these.</p>
          )}
        </form>
      )}
    </div>
  );
}

/** Differences the daily Stripe check found, for staff to look into. Nothing is changed automatically. */
export function StripeCheckPanel({
  canAct,
  onLoaded,
}: {
  canAct: boolean;
  onLoaded?: (data: StripeMismatchList) => void;
}) {
  const [data, setData] = useState<StripeMismatchList | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const [notes, setNotes] = useState<Record<number, string>>({});
  const [reload, setReload] = useState(0);

  useEffect(() => {
    api<StripeMismatchList>('/api/billing/reconciliation')
      .then((d) => {
        setData(d);
        onLoaded?.(d);
      })
      .catch((e) => setError(errorMessage(e)));
  }, [reload]);

  async function runNow() {
    setBusy(true);
    setError(null);
    try {
      await api('/api/billing/reconciliation/run', { method: 'POST' });
      setReload((r) => r + 1);
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  async function resolve(id: number) {
    setError(null);
    try {
      await api(`/api/billing/reconciliation/${id}/resolve`, { method: 'POST', body: { note: notes[id] ?? '' } });
      setReload((r) => r + 1);
    } catch (e) {
      setError(errorMessage(e));
    }
  }

  if (!data && !error) return <p className="muted small">Checking…</p>;
  return (
    <div className="ba-panel" data-test="stripe-check">
      <p className="muted small">
        Each day the Back Office compares every account’s status, plan and paid-until date with Stripe. Differences are listed
        here to look into. Nothing is changed and no money moves.
        {data?.lastRunUtc ? ` Last checked ${formatDate(data.lastRunUtc)}.` : ' Not checked yet.'}
      </p>
      {error && (
        <p className="error" role="alert">
          {error}
        </p>
      )}
      {/* The result and the button share one row, so the button never sits on top of the result box. */}
      <div className="ba-check-row">
        {data && data.open.length === 0 && <p className="notice ok small">No differences with Stripe.</p>}
        {data && data.open.length > 0 && (
          <p className="notice warn small">
            {data.open.length} {data.open.length === 1 ? 'difference' : 'differences'} with Stripe to look into.
          </p>
        )}
        {canAct && data?.stripeConnected && (
          <button type="button" className="secondary" onClick={runNow} disabled={busy} aria-busy={busy}>
            {busy ? 'Checking…' : 'Check now'}
          </button>
        )}
      </div>
      {data && data.open.length > 0 && (
        <table className="responsive core-table">
          <thead>
            <tr>
              <th scope="col">Practice</th>
              <th scope="col">What</th>
              <th scope="col">Back Office</th>
              <th scope="col">Stripe</th>
              <th scope="col">Since</th>
              {canAct && <th scope="col">Reviewed</th>}
            </tr>
          </thead>
          <tbody>
            {data.open.map((m) => (
              <tr key={m.id}>
                <td data-label="Practice">
                  <a href={`#/billing/accounts/${m.accountId}`}>{m.practiceName}</a>
                </td>
                <td data-label="What">{m.fieldLabel}</td>
                <td data-label="Back Office">{m.backOfficeValue ?? 'None'}</td>
                <td data-label="Stripe">{m.stripeValue ?? 'None'}</td>
                <td data-label="Since">{formatDay(m.foundUtc)}</td>
                {canAct && (
                  <td data-label="Reviewed">
                    <label className="visually-hidden" htmlFor={`mm-note-${m.id}`}>
                      What you found or did
                    </label>
                    <span className="ba-review">
                    <input
                      id={`mm-note-${m.id}`}
                      placeholder="What you found or did"
                      maxLength={500}
                      value={notes[m.id] ?? ''}
                      onChange={(e) => setNotes({ ...notes, [m.id]: e.target.value })}
                    />
                    <button type="button" className="secondary" disabled={!(notes[m.id] ?? '').trim()} onClick={() => resolve(m.id)}>
                      Mark reviewed
                    </button>
                    </span>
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
