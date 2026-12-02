import { useEffect, useRef, useState, type FormEvent } from 'react';
import { api, errorMessage, minimumPasswordLength, type Me } from '../api';
import { SignInBrand } from './SignIn';

/**
 * Change your own password. Shown on its own after signing in with a temporary password (required), and from the
 * menu at any other time. Changing it signs you out everywhere else.
 */
export function ChangePasswordForm({
  required,
  onChanged,
  onCancel,
}: {
  required: boolean;
  onChanged: (me: Me) => void;
  onCancel?: () => void;
}) {
  const [current, setCurrent] = useState('');
  const [next, setNext] = useState('');
  const [confirm, setConfirm] = useState('');
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const [show, setShow] = useState(false);
  const heading = useRef<HTMLHeadingElement>(null);
  const longEnough = next.length >= minimumPasswordLength;
  const matches = confirm.length > 0 && confirm === next;
  useEffect(() => heading.current?.focus(), []);

  async function submit(event: FormEvent) {
    event.preventDefault();
    setError(null);
    if (next.length < minimumPasswordLength) {
      setError(`Choose a password of at least ${minimumPasswordLength} characters.`);
      return;
    }
    if (next !== confirm) {
      setError("The new passwords don't match. Type the same password twice.");
      return;
    }
    setBusy(true);
    try {
      const me = await api<Me>('/api/auth/change-password', {
        method: 'POST',
        body: { currentPassword: current, newPassword: next },
      });
      setCurrent('');
      setNext('');
      setConfirm('');
      onChanged(me);
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  return (
    <form
      onSubmit={submit}
      aria-describedby={error ? 'password-error' : undefined}
      className={`core-password${required ? ' required' : ''}`}
    >
      {required && <SignInBrand />}
      <h1 ref={heading} tabIndex={-1}>
        {required ? 'Choose your own password' : 'Change your password'}
      </h1>
      <p className="muted">
        {required
          ? 'You signed in with a temporary password. Choose a new one to carry on.'
          : 'Changing your password signs you out of the Back Office everywhere else.'}
      </p>
      {error && (
        <p id="password-error" className="error" role="alert">
          {error}
        </p>
      )}
      <div className="field">
        <label htmlFor="current-password">{required ? 'Temporary password' : 'Current password'}</label>
        <input
          id="current-password"
          type={show ? 'text' : 'password'}
          autoComplete="current-password"
          required
          value={current}
          onChange={(e) => setCurrent(e.target.value)}
        />
      </div>
      <div className="field">
        <label htmlFor="new-password">New password</label>
        <input
          id="new-password"
          type={show ? 'text' : 'password'}
          autoComplete="new-password"
          required
          minLength={minimumPasswordLength}
          maxLength={256}
          aria-describedby="new-password-help"
          value={next}
          onChange={(e) => setNext(e.target.value)}
        />
        <p id="new-password-help" className={`small core-pw-hint${next && longEnough ? ' ok' : ''}`}>
          {next && longEnough ? '✓ Long enough. ' : ''}At least {minimumPasswordLength} characters
          {next && !longEnough ? ` (${minimumPasswordLength - next.length} more)` : ''}. A short sentence you'll
          remember works well.
        </p>
      </div>
      <div className="field">
        <label htmlFor="confirm-password">Type the new password again</label>
        <input
          id="confirm-password"
          type={show ? 'text' : 'password'}
          autoComplete="new-password"
          required
          aria-describedby="confirm-password-hint"
          value={confirm}
          onChange={(e) => setConfirm(e.target.value)}
        />
        <p id="confirm-password-hint" className={`small core-pw-hint${matches ? ' ok' : ''}`} aria-live="polite">
          {confirm.length === 0 ? '' : matches ? '✓ The passwords match.' : "These don't match yet."}
        </p>
      </div>
      <label className="choice core-pw-show">
        <input type="checkbox" checked={show} onChange={(e) => setShow(e.target.checked)} />
        Show passwords
      </label>
      <div className="row">
        <button type="submit" className="primary" disabled={busy}>
          {busy ? 'Saving…' : 'Save new password'}
        </button>
        {onCancel && (
          <button type="button" className="secondary" onClick={onCancel}>
            {required ? 'Sign out' : 'Cancel'}
          </button>
        )}
      </div>
    </form>
  );
}
