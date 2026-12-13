import { useCallback, useEffect, useState, type FormEvent } from 'react';
import { errorMessage, formatDay, formatMoney } from '../api';
import { Skeleton } from './coreUi';
import { getAccountReferrals, linkReferral, referralStatusTone, type AccountReferrals } from './referralsApi';
import './referrals.css';

/**
 * Customer 360 → Referrals: the practice's code and link (staff copy it to send), who referred it, the practices it
 * referred and the rewards. Staff with growth.referrals:edit can link a referral by hand (a phone or sales sign-up).
 */
export function ReferralsCard({ accountId }: { accountId: string }) {
  const [data, setData] = useState<AccountReferrals | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [copied, setCopied] = useState(false);
  const [code, setCode] = useState('');
  const [busy, setBusy] = useState(false);
  const [message, setMessage] = useState<{ text: string; ok: boolean } | null>(null);

  const load = useCallback(() => {
    getAccountReferrals(accountId)
      .then((d) => {
        setData(d);
        setError(null);
      })
      .catch((e) => setError(errorMessage(e)));
  }, [accountId]);

  useEffect(load, [load]);

  async function copy() {
    if (!data?.link) return;
    try {
      await navigator.clipboard.writeText(data.link);
      setCopied(true);
      window.setTimeout(() => setCopied(false), 2000);
    } catch {
      setMessage({ ok: false, text: 'Copying was blocked by the browser. Select the link and copy it instead.' });
    }
  }

  async function link(event: FormEvent) {
    event.preventDefault();
    if (!code.trim()) return setMessage({ ok: false, text: "Enter the referrer's code, for example HARBOUR-7K2." });
    setBusy(true);
    setMessage(null);
    try {
      const res = await linkReferral(accountId, code.trim());
      setMessage({ ok: true, text: res.message });
      setCode('');
      load();
    } catch (e) {
      setMessage({ ok: false, text: errorMessage(e) });
    } finally {
      setBusy(false);
    }
  }

  return (
    <section className="card" aria-labelledby="customer-referrals-heading">
      <div className="core-card-head">
        <h2 id="customer-referrals-heading">Referrals</h2>
        <a className="customers-card-link" href="#/referrals/all">
          All referrals
        </a>
      </div>
      {error && (
        <p className="error" role="alert">
          {error}
        </p>
      )}
      {!data && !error && <Skeleton lines={3} label="Loading referrals…" />}
      {data && (
        <>
          {data.code ? (
            <>
              <div className="rf-code-row">
                <span className="rf-code">{data.code}</span>
                {data.link && !data.codeDisabledReason && (
                  <button type="button" className="secondary" onClick={copy}>
                    {copied ? 'Copied' : 'Copy link'}
                  </button>
                )}
              </div>
              {data.codeDisabledReason ? (
                <p className="muted small">Code turned off: {data.codeDisabledReason}</p>
              ) : (
                data.link && (
                  <p className="muted small">
                    <span className="sr-only">Referral link: </span>
                    {data.link}
                  </p>
                )
              )}
            </>
          ) : (
            <p className="muted small">Gets a referral code once it's on a paid plan.</p>
          )}
          {!data.enabled && <p className="muted small">The referral program is switched off.</p>}

          <dl className="facts">
            <dt>Referred by</dt>
            <dd>
              {data.referredBy ? (
                <>
                  <a href={`#/customers/${data.referredBy.referrerAccountId}`}>{data.referredBy.referrerName}</a>{' '}
                  <span className={`badge ${referralStatusTone[data.referredBy.status]}`}>{data.referredBy.statusLabel}</span>
                </>
              ) : (
                'Nobody'
              )}
            </dd>
            <dt>Rewards earned</dt>
            <dd>
              {formatMoney(data.earnedCents)}
              {data.pendingCents > 0 && <span className="muted small"> ({formatMoney(data.pendingCents)} on the way)</span>}
            </dd>
          </dl>

          {data.referrals.length > 0 && (
            <>
              <h3 className="small">Practices they referred</h3>
              <ul className="rf-card-list">
                {data.referrals.map((r) => (
                  <li key={r.id}>
                    <a href={`#/customers/${r.referredAccountId}`}>{r.referredName}</a>
                    <span>
                      <span className={`badge ${referralStatusTone[r.status]}`}>{r.statusLabel}</span>{' '}
                      <span className="muted small">{formatDay(r.createdUtc)}</span>
                    </span>
                  </li>
                ))}
              </ul>
            </>
          )}

          {data.canEdit && !data.referredBy && (
            <form className="rf-link-form" onSubmit={link}>
              <label className="field">
                <span>Link a referral: the referrer's code</span>
                <input value={code} onChange={(e) => setCode(e.target.value)} placeholder="HARBOUR-7K2" autoComplete="off" />
              </label>
              <button type="submit" className="secondary" disabled={busy}>
                {busy ? 'Linking…' : 'Link'}
              </button>
            </form>
          )}
          {message && (
            <p className={message.ok ? 'rf-msg ok' : 'rf-msg bad'} role="status">
              {message.text}
            </p>
          )}
        </>
      )}
    </section>
  );
}
