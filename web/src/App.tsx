import { useCallback, useEffect, useState } from 'react';
import {
  api,
  ApiError,
  errorMessage,
  setPasswordChangeRequiredHandler,
  setSessionEndedHandler,
  type Me,
} from './api';
import { SignIn } from './pages/SignIn';
import { Shell } from './pages/Shell';
import { ChangePasswordForm } from './pages/ChangePassword';

export function App() {
  // undefined = still checking, null = signed out
  const [me, setMe] = useState<Me | null | undefined>(undefined);
  const [notice, setNotice] = useState<string | null>(null);

  useEffect(() => {
    api<Me>('/api/auth/me', { quiet401: true })
      .then(setMe)
      .catch((e) => {
        setMe(null);
        if (!(e instanceof ApiError) || e.status !== 401) setNotice(e.message);
      });
  }, []);

  const sessionEnded = useCallback(() => {
    setMe(null);
    setNotice('Your session has ended. Please sign in again.');
  }, []);

  useEffect(() => {
    setSessionEndedHandler(me ? sessionEnded : null);
    return () => setSessionEndedHandler(null);
  }, [me, sessionEnded]);

  // The API says a new password is needed first (for example an Admin issued a temporary one meanwhile).
  useEffect(() => {
    setPasswordChangeRequiredHandler(() => setMe((m) => (m ? { ...m, mustChangePassword: true } : m)));
    return () => setPasswordChangeRequiredHandler(null);
  }, []);

  const [signOutError, setSignOutError] = useState<string | null>(null);
  async function signOut() {
    setSignOutError(null);
    try {
      await api('/api/auth/sign-out', { method: 'POST', quiet401: true });
      setNotice('You have signed out.');
      setMe(null);
    } catch (e) {
      setSignOutError(errorMessage(e));
    }
  }

  if (me === undefined) {
    return (
      <main className="centre" aria-busy="true">
        <p>Loading the Back Office…</p>
      </main>
    );
  }

  if (me === null) {
    return (
      <SignIn
        notice={notice}
        onSignedIn={(user) => {
          setNotice(null);
          setMe(user);
        }}
      />
    );
  }

  if (me.mustChangePassword) {
    return (
      <main className="sign-in">
        <div className="card sign-in-card">
          <p className="brand">Kavanii Back Office</p>
          <ChangePasswordForm required onChanged={setMe} onCancel={signOut} />
          {signOutError && (
            <p className="error" role="alert">
              {signOutError}
            </p>
          )}
        </div>
      </main>
    );
  }

  return (
    <Shell
      me={me}
      onMeChanged={setMe}
      onSignedOut={() => {
        setNotice('You have signed out.');
        setMe(null);
      }}
    />
  );
}
