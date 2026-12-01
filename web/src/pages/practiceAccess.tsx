// Practice master password reset, run by support (Phase 2, screen 10).
// Support never sees, sets or reads a password: Kavanii emails a one-time reset link to the registered address.
import { useCallback, useEffect, useState, type FormEvent, type ReactNode } from 'react';
import { api, errorMessage, formatDate, type Me } from '../api';
import {
  activeRequest,
  riskLabels,
  stateLabels,
  type PasswordReset,
  type PracticeAccessOverview,
  type ResetCheck,
  type SendResetInput,
} from './practiceAccessApi';
import './practiceAccess.css';

const base = '/api/practice-access';

function Tick({ done, children }: { done: boolean; children: ReactNode }) {
  return (
    <li className={done ? 'pa-check pa-check-done' : 'pa-check'}>
      <span className="pa-tick" aria-hidden="true">
        {done ? '✓' : '○'}
      </span>
      <span>{children}</span>
      <span className="visually-hidden">{done ? ' (passed)' : ' (not yet)'}</span>
    </li>
  );
}

export function PracticePasswordReset({
  accountId,
  me,
  ticketId,
  callRef: initialCallRef,
  callerPhone: initialCallerPhone,
}: {
  accountId: string;
  me: Me;
  ticketId?: string;
  callRef?: string;
  callerPhone?: string;
}) {
  const [overview, setOverview] = useState<PracticeAccessOverview | null>(null);
  const [request, setRequest] = useState<PasswordReset | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [message, setMessage] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  // Column 1 inputs
  const [callerPhone, setCallerPhone] = useState(initialCallerPhone ?? '');
  const [callRef, setCallRef] = useState(initialCallRef ?? '');
  const [nameOk, setNameOk] = useState(false);
  const [abnLast3, setAbnLast3] = useState('');
  const [code, setCode] = useState('');

  // Column 2 inputs
  const [emailChanged, setEmailChanged] = useState(false);
  const [newEmail, setNewEmail] = useState('');
  const [signOutAll, setSignOutAll] = useState(true);
  const [resetMfa, setResetMfa] = useState(false);
  const [reason, setReason] = useState('');

  const allowed = me.role === 'Support' || me.role === 'Admin' || me.role === 'PlatformOwner';

  const load = useCallback(() => {
    setError(null);
    api<PracticeAccessOverview>(`${base}/accounts/${accountId}`)
      .then((o) => {
        setOverview(o);
        setRequest((current) => current ?? activeRequest(o.requests));
      })
      .catch((e) => setError(errorMessage(e)));
  }, [accountId]);

  useEffect(() => {
    if (allowed) load();
  }, [allowed, load]);

  async function run(action: () => Promise<PasswordReset>, done?: string) {
    setBusy(true);
    setError(null);
    setMessage(null);
    try {
      const r = await action();
      setRequest(r);
      if (done) setMessage(done);
    } catch (e) {
      setError(errorMessage(e));
      // The request may have changed (a wrong code, a lock, a Kavanii failure): show its current state.
      if (request) api<PasswordReset>(`${base}/requests/${request.id}`).then(setRequest).catch(() => undefined);
    } finally {
      setBusy(false);
    }
  }

  if (!allowed) {
    return (
      <p className="error" role="alert">
        Only Support, Admins and Platform Owners can reset practice access.
      </p>
    );
  }

  const r = request;
  const passed = (c: ResetCheck) => r?.checksPassed.includes(c) ?? false;
  const verifying = r?.state === 'verifying';
  const url = r ? `${base}/requests/${r.id}` : '';

  const start = () =>
    run(
      () =>
        api<PasswordReset>(`${base}/requests`, {
          method: 'POST',
          body: {
            accountId,
            ticketId: ticketId ?? null,
            callRef: callRef.trim() || null,
            callerPhone: callerPhone.trim() || null,
          },
        }),
      'Verification started.',
    ).then(() => {
      setNameOk(false);
      setAbnLast3('');
      setCode('');
    });

  const submitChecks = (e: FormEvent) => {
    e.preventDefault();
    run(
      () =>
        api<PasswordReset>(`${url}/checks`, {
          method: 'POST',
          body: { nameOnAccount: nameOk, abnLast3: abnLast3.trim() || null },
        }),
      'Checks saved.',
    );
  };

  const sendCode = () =>
    run(
      () => api<PasswordReset>(`${url}/send-code`, { method: 'POST' }),
      "Code emailed to the owner's registered address. Ask the caller to read it out.",
    );

  const verify = (e: FormEvent) => {
    e.preventDefault();
    run(() => api<PasswordReset>(`${url}/verify-code`, { method: 'POST', body: { code: code.trim() } }), 'Caller verified.').then(
      () => setCode(''),
    );
  };

  const needsApproval = emailChanged || resetMfa || (r?.suggestTeamLeadApproval ?? false);

  const sendLink = (e: FormEvent) => {
    e.preventDefault();
    if (!reason.trim()) {
      setError('Give a reason.');
      return;
    }
    const body: SendResetInput = {
      reason: reason.trim(),
      signOutAllSessions: signOutAll,
      resetMfa,
      emailChanged,
      newEmail: emailChanged ? newEmail.trim() : null,
    };
    run(
      () => api<PasswordReset>(`${url}/reset`, { method: 'POST', body }),
      needsApproval ? 'Sent to a team lead for approval.' : 'Kavanii is emailing the reset link.',
    );
  };

  const approve = () =>
    run(() => api<PasswordReset>(`${url}/approve`, { method: 'POST' }), 'Approved. Kavanii is emailing the reset link.');

  const retry = () => run(() => api<PasswordReset>(`${url}/retry`, { method: 'POST' }), 'Tried again.');

  const resend = () => {
    if (!window.confirm('Send a new reset link? The earlier link will stop working.')) return;
    run(() => api<PasswordReset>(`${url}/resend`, { method: 'POST' }), 'A new link is on its way.');
  };

  const revoke = () => {
    const why = window.prompt('Why revoke this request? (optional)') ?? undefined;
    if (why === undefined) return;
    run(
      () => api<PasswordReset>(`${url}/revoke`, { method: 'POST', body: { reason: why.trim() || null } }),
      'Revoked.',
    );
  };

  const master = overview?.master;

  return (
    <section className="pa-root" aria-labelledby="pa-heading">
      <h2 id="pa-heading" className="pa-heading">
        Reset practice master password
        {overview && (
          <span className="pa-heading-sub">
            {' '}
            · {overview.orgNumberText} {overview.practiceName}
          </span>
        )}
      </h2>

      <p className="pa-note">
        Support never sees, sets or reads a password. Kavanii emails a one-time reset link to the owner's registered
        address and alerts them by email and SMS. Never ask for, or write down, a password or the code.
      </p>

      {r?.suggestTeamLeadApproval && (
        <div className="pa-risk" role="note">
          <strong>Suggest team lead approval</strong>
          <ul>
            {r.riskFlags.map((f) => (
              <li key={f}>{riskLabels[f]}</li>
            ))}
          </ul>
        </div>
      )}

      <div role="status">{message && <p className="notice">{message}</p>}</div>
      {error && (
        <p className="error" role="alert">
          {error}
        </p>
      )}
      {overview?.kavaniiError && (
        <p className="error" role="alert">
          {overview.kavaniiError}
        </p>
      )}

      <div className="pa-columns">
        {/* ---------- 1 · Verify requester ---------- */}
        <div className="pa-col" aria-labelledby="pa-col1">
          <h3 id="pa-col1">1 · Verify requester</h3>
          {!r || r.state === 'locked' || r.state === 'revoked' ? (
            <div className="pa-stack">
              {r?.state === 'locked' && (
                <p className="error">The last request was locked after 3 wrong codes. Start a new one if appropriate.</p>
              )}
              <div className="field">
                <label htmlFor="pa-phone">Caller's number (if on a call)</label>
                <input id="pa-phone" inputMode="tel" value={callerPhone} onChange={(e) => setCallerPhone(e.target.value)} />
              </div>
              <div className="field">
                <label htmlFor="pa-callref">Call reference</label>
                <input id="pa-callref" value={callRef} onChange={(e) => setCallRef(e.target.value)} />
              </div>
              <button type="button" onClick={start} disabled={busy || !master}>
                Start verification
              </button>
            </div>
          ) : (
            <>
              <ul className="pa-checks">
                <Tick done={passed('name')}>Name on account ({r.ownerName})</Tick>
                <Tick done={passed('abn-last3')}>ABN last 3 digits</Tick>
                <Tick done={passed('email-code')}>Email code (required)</Tick>
              </ul>
              {verifying && (
                <>
                  {(!passed('name') || !passed('abn-last3')) && (
                    <form className="pa-stack" onSubmit={submitChecks}>
                      {!passed('name') && (
                        <label className="pa-option">
                          <input type="checkbox" checked={nameOk} onChange={(e) => setNameOk(e.target.checked)} />
                          The caller gave the name on the account
                        </label>
                      )}
                      {!passed('abn-last3') && (
                        <div className="field">
                          <label htmlFor="pa-abn">Last 3 digits of the ABN, as the caller says them</label>
                          <input
                            id="pa-abn"
                            inputMode="numeric"
                            maxLength={3}
                            autoComplete="off"
                            value={abnLast3}
                            onChange={(e) => setAbnLast3(e.target.value.replace(/\D/g, ''))}
                          />
                        </div>
                      )}
                      <button type="submit" className="secondary" disabled={busy}>
                        Check
                      </button>
                    </form>
                  )}
                  <div className="pa-stack">
                    <button
                      type="button"
                      onClick={sendCode}
                      disabled={busy || !passed('name') || !passed('abn-last3')}
                    >
                      {r.codeSent ? 'Send a new code' : 'Send code'}
                    </button>
                    {r.codeSent && (
                      <form className="pa-stack" onSubmit={verify}>
                        <div className="field">
                          <label htmlFor="pa-code">6-digit code the caller reads out</label>
                          <input
                            id="pa-code"
                            inputMode="numeric"
                            maxLength={6}
                            autoComplete="one-time-code"
                            value={code}
                            onChange={(e) => setCode(e.target.value.replace(/\D/g, ''))}
                          />
                        </div>
                        <p className="muted pa-small">
                          Expires {formatDate(r.codeExpiresUtc)} · {r.codeTriesLeft}{' '}
                          {r.codeTriesLeft === 1 ? 'try' : 'tries'} left
                        </p>
                        <button type="submit" disabled={busy || code.length !== 6}>
                          Verify
                        </button>
                      </form>
                    )}
                  </div>
                </>
              )}
            </>
          )}
        </div>

        {/* ---------- 2 · Reset ---------- */}
        <div className="pa-col" aria-labelledby="pa-col2">
          <h3 id="pa-col2">2 · Reset</h3>
          <dl className="pa-facts">
            <div>
              <dt>Registered email</dt>
              <dd>{r?.targetEmailMasked ?? master?.emailMasked ?? '—'}</dd>
            </div>
            <div>
              <dt>Practice master</dt>
              <dd>{r?.ownerName ?? master?.name ?? '—'}</dd>
            </div>
            <div>
              <dt>MFA</dt>
              <dd>{(r?.mfaEnabled ?? master?.mfaEnabled) ? 'On' : 'Off'}</dd>
            </div>
            <div>
              <dt>Last sign-in</dt>
              <dd>{formatDate(r?.lastLoginUtc ?? master?.lastLoginUtc ?? null)}</dd>
            </div>
            <div>
              <dt>Failed sign-ins today</dt>
              <dd>{r?.failedLoginsToday ?? master?.failedLoginsToday ?? 0}</dd>
            </div>
          </dl>

          {r?.state === 'needs-approval' ? (
            <div className="pa-stack">
              <p className="pa-waiting">
                Waiting for team lead approval: {r.approvalReasons.join(', ')}. Requested by {r.requestedByName}.
              </p>
              {r.canApprove ? (
                <button type="button" onClick={approve} disabled={busy}>
                  Approve and send link
                </button>
              ) : (
                <p className="muted pa-small">A team lead, Admin or Platform Owner other than the requester approves.</p>
              )}
            </div>
          ) : (
            <form className="pa-stack" onSubmit={sendLink}>
              <fieldset className="pa-options" disabled={r?.state !== 'ready' || busy}>
                <legend>Options</legend>
                <label className="pa-option">
                  <input type="checkbox" checked readOnly disabled /> Email a one-time reset link
                </label>
                <label className="pa-option">
                  <input type="checkbox" checked={emailChanged} onChange={(e) => setEmailChanged(e.target.checked)} />{' '}
                  Email changed: team lead approves
                </label>
                {emailChanged && (
                  <div className="field">
                    <label htmlFor="pa-newemail">New email for the master</label>
                    <input
                      id="pa-newemail"
                      type="email"
                      value={newEmail}
                      onChange={(e) => setNewEmail(e.target.value)}
                    />
                  </div>
                )}
                <label className="pa-option">
                  <input type="checkbox" checked={signOutAll} onChange={(e) => setSignOutAll(e.target.checked)} /> Sign
                  out all sessions
                </label>
                <label className="pa-option">
                  <input type="checkbox" checked={resetMfa} onChange={(e) => setResetMfa(e.target.checked)} /> Reset MFA
                  (team lead)
                </label>
                <div className="field">
                  <label htmlFor="pa-reason">Reason (required)</label>
                  <textarea
                    id="pa-reason"
                    rows={3}
                    maxLength={500}
                    required
                    value={reason}
                    onChange={(e) => setReason(e.target.value)}
                  />
                </div>
                <button type="submit">{needsApproval ? 'Send for approval' : 'Send reset link'}</button>
              </fieldset>
              {r?.state !== 'ready' && <p className="muted pa-small">Verify the caller first, including the email code.</p>}
            </form>
          )}
        </div>

        {/* ---------- 3 · Result & audit ---------- */}
        <div className="pa-col" aria-labelledby="pa-col3">
          <h3 id="pa-col3">3 · Result &amp; audit</h3>
          <dl className="pa-facts">
            <div>
              <dt>Status</dt>
              <dd>
                <span className={`pa-state pa-state-${r?.state ?? 'none'}`}>{r ? stateLabels[r.state] : 'Not started'}</span>
              </dd>
            </div>
            <div>
              <dt>Link sent</dt>
              <dd>{formatDate(r?.linkSentUtc ?? null)}</dd>
            </div>
            <div>
              <dt>Expires</dt>
              <dd>{formatDate(r?.linkExpiresUtc ?? null)}</dd>
            </div>
            <div>
              <dt>Owner alerted</dt>
              <dd>{r?.ownerAlerted ? 'Yes, by Kavanii (email and SMS)' : 'Not yet'}</dd>
            </div>
            <div>
              <dt>Logged</dt>
              <dd>{r ? `Yes, audit log and Customer 360 timeline (${r.requestedByName})` : '—'}</dd>
            </div>
            {r?.approvedByName && (
              <div>
                <dt>Approved by</dt>
                <dd>
                  {r.approvedByName}, {formatDate(r.approvedUtc)}
                </dd>
              </div>
            )}
          </dl>
          {r?.error && (
            <p className="error" role="alert">
              {r.error}
            </p>
          )}
          <div className="pa-actions">
            {r?.state === 'failed' && (
              <button type="button" onClick={retry} disabled={busy}>
                Try again
              </button>
            )}
            <button type="button" className="secondary" onClick={resend} disabled={busy || !r?.canResend}>
              Resend
            </button>
            <button
              type="button"
              className="secondary"
              onClick={revoke}
              disabled={busy || !r || r.state === 'revoked' || r.state === 'locked'}
            >
              Revoke
            </button>
          </div>
          {r?.checksValidUntilUtc && (
            <p className="muted pa-small">Checks can be reused for a resend until {formatDate(r.checksValidUntilUtc)}.</p>
          )}
        </div>
      </div>
    </section>
  );
}
