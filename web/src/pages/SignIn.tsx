import { useEffect, useRef, useState, type FormEvent } from 'react';
import QRCode from 'qrcode';
import { api, errorMessage, type EnrolStart, type Me, type SignInStep } from '../api';

type Stage =
  | { kind: 'password' }
  | { kind: 'mfa'; mfaToken: string }
  | { kind: 'enrol'; mfaToken: string; setup: EnrolStart | null; qr: string | null };

export function SignIn({ notice, onSignedIn }: { notice: string | null; onSignedIn: (me: Me) => void }) {
  const [stage, setStage] = useState<Stage>({ kind: 'password' });
  const [email, setEmail] = useState('');
  const [password, setPassword] = useState('');
  const [code, setCode] = useState('');
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const heading = useRef<HTMLHeadingElement>(null);

  // Move focus to the new heading at each step so screen readers announce it.
  useEffect(() => {
    heading.current?.focus();
  }, [stage.kind]);

  // First-time set-up: ask for a new secret and draw the QR code.
  // Each call makes a new secret, so start only once per sign-in (React's StrictMode runs effects twice).
  const enrolToken = stage.kind === 'enrol' && !stage.setup ? stage.mfaToken : null;
  const startedFor = useRef<string | null>(null);
  useEffect(() => {
    if (!enrolToken || startedFor.current === enrolToken) return;
    startedFor.current = enrolToken;
    (async () => {
      try {
        const setup = await api<EnrolStart>('/api/auth/mfa/enrol/start', {
          method: 'POST',
          body: { mfaToken: enrolToken },
          quiet401: true,
        });
        let qr: string | null = null;
        try {
          qr = await QRCode.toDataURL(setup.otpauthUri, { margin: 1, width: 220 });
        } catch {
          qr = null; // the key is still shown as text
        }
        setStage((s) => (s.kind === 'enrol' && s.mfaToken === enrolToken ? { ...s, setup, qr } : s));
      } catch (e) {
        setError(errorMessage(e));
        setStage({ kind: 'password' });
      }
    })();
  }, [enrolToken]);

  async function submitPassword(event: FormEvent) {
    event.preventDefault();
    setBusy(true);
    setError(null);
    try {
      const result = await api<SignInStep>('/api/auth/sign-in', {
        method: 'POST',
        body: { email, password },
        quiet401: true,
      });
      setPassword('');
      setCode('');
      setStage(
        result.step === 'mfa'
          ? { kind: 'mfa', mfaToken: result.mfaToken }
          : { kind: 'enrol', mfaToken: result.mfaToken, setup: null, qr: null },
      );
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  async function submitCode(event: FormEvent) {
    event.preventDefault();
    if (stage.kind === 'password') return;
    setBusy(true);
    setError(null);
    try {
      const me = await api<Me>(stage.kind === 'mfa' ? '/api/auth/mfa' : '/api/auth/mfa/enrol/confirm', {
        method: 'POST',
        body: { mfaToken: stage.mfaToken, code },
        quiet401: true,
      });
      onSignedIn(me);
    } catch (e) {
      setError(errorMessage(e));
      setCode('');
    } finally {
      setBusy(false);
    }
  }

  function startAgain() {
    setStage({ kind: 'password' });
    setError(null);
    setCode('');
  }

  const codeField = (
    <div className="field">
      <label htmlFor="code">6-digit code from your authenticator app</label>
      <input
        id="code"
        name="code"
        inputMode="numeric"
        autoComplete="one-time-code"
        pattern="[0-9 ]{6,7}"
        maxLength={7}
        required
        value={code}
        onChange={(e) => setCode(e.target.value)}
        aria-describedby={error ? 'sign-in-error' : undefined}
      />
    </div>
  );

  return (
    <main className="sign-in">
      <div className="card sign-in-card">
        <p className="brand">Kavanii Back Office</p>

        {notice && stage.kind === 'password' && !error && (
          <p className="notice" role="status">
            {notice}
          </p>
        )}
        {error && (
          <p id="sign-in-error" className="error" role="alert">
            {error}
          </p>
        )}

        {stage.kind === 'password' && (
          <form onSubmit={submitPassword} noValidate={false}>
            <h1 ref={heading} tabIndex={-1}>
              Sign in
            </h1>
            <p className="muted">For Kavanii staff only.</p>
            <div className="field">
              <label htmlFor="email">Email</label>
              <input
                id="email"
                type="email"
                autoComplete="username"
                required
                value={email}
                onChange={(e) => setEmail(e.target.value)}
              />
            </div>
            <div className="field">
              <label htmlFor="password">Password</label>
              <input
                id="password"
                type="password"
                autoComplete="current-password"
                required
                value={password}
                onChange={(e) => setPassword(e.target.value)}
              />
            </div>
            <button type="submit" className="primary" disabled={busy}>
              {busy ? 'Checking…' : 'Continue'}
            </button>
          </form>
        )}

        {stage.kind === 'mfa' && (
          <form onSubmit={submitCode}>
            <h1 ref={heading} tabIndex={-1}>
              Enter your code
            </h1>
            <p className="muted">Open your authenticator app and type the 6-digit code for Kavanii Back Office.</p>
            {codeField}
            <button type="submit" className="primary" disabled={busy}>
              {busy ? 'Checking…' : 'Sign in'}
            </button>
            <button type="button" className="link" onClick={startAgain}>
              Start again
            </button>
          </form>
        )}

        {stage.kind === 'enrol' && (
          <form onSubmit={submitCode}>
            <h1 ref={heading} tabIndex={-1}>
              Set up your authenticator app
            </h1>
            <p className="muted">
              Every Back Office sign-in needs a code from an authenticator app, such as Microsoft Authenticator or
              Google Authenticator. You only do this once.
            </p>
            {!stage.setup ? (
              <p aria-busy="true">Preparing your set-up code…</p>
            ) : (
              <>
                <ol className="steps">
                  <li>In your authenticator app, choose to add an account, then scan this QR code.</li>
                  <li>Then type the 6-digit code the app shows.</li>
                </ol>
                {stage.qr && (
                  <img
                    className="qr"
                    src={stage.qr}
                    width={220}
                    height={220}
                    alt="QR code for adding Kavanii Back Office to your authenticator app"
                  />
                )}
                <p className="muted">Can't scan it? Enter this key in the app instead:</p>
                <p className="secret">
                  <code>{stage.setup.secret.replace(/(.{4})/g, '$1 ').trim()}</code>
                </p>
                {codeField}
                <button type="submit" className="primary" disabled={busy}>
                  {busy ? 'Checking…' : 'Finish set-up and sign in'}
                </button>
              </>
            )}
            <button type="button" className="link" onClick={startAgain}>
              Start again
            </button>
          </form>
        )}
      </div>
    </main>
  );
}
