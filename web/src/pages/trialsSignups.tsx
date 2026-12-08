// "New sign-ups": free trials started on the public website (contract 11) and where each one is up to.
import { useCallback, useEffect, useState } from 'react';
import { api, canWorkTrials, errorMessage, formatDate, type Me } from '../api';
import { FilterChips } from './coreUi';

export type SignupStatus = 'queued' | 'created' | 'activated' | 'email_registered' | 'failed';

export interface WebsiteSignup {
  id: string;
  createdUtc: string;
  practiceName: string;
  name: string;
  email: string;
  planCode: string | null;
  planName: string | null;
  status: SignupStatus;
  statusLabel: string;
  attempts: number;
  lastError: string | null;
  createdInKavaniiUtc: string | null;
  firstReminderUtc: string | null;
  secondReminderUtc: string | null;
  activatedUtc: string | null;
  accountId: string;
  accountStatus: string | null;
  leadId: string | null;
  utmSource: string | null;
  utmCampaign: string | null;
}

export function getSignups(): Promise<{ items: WebsiteSignup[] }> {
  return api<{ items: WebsiteSignup[] }>('/api/trials/signups');
}

export function retrySignup(id: string): Promise<{ status: SignupStatus; statusLabel: string; lastError: string | null }> {
  return api(`/api/trials/signups/${id}/retry`, { method: 'POST' });
}

type Show = 'all' | 'waiting' | 'confirmed' | 'problems';

const tone: Record<SignupStatus, string> = {
  queued: 'warn',
  created: 'neutral',
  activated: 'ok',
  email_registered: 'bad',
  failed: 'bad',
};

function reminders(s: WebsiteSignup): string {
  if (s.status === 'activated') return 'Not needed';
  if (s.secondReminderUtc) return `Day 2 and day 5 sent (${formatDate(s.secondReminderUtc)})`;
  if (s.firstReminderUtc) return `Day 2 sent (${formatDate(s.firstReminderUtc)})`;
  return s.status === 'created' ? 'Day 2 and day 5, if not confirmed' : 'None';
}

export function NewSignups({ me }: { me: Me }) {
  const [items, setItems] = useState<WebsiteSignup[] | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [open, setOpen] = useState(true);
  const [show, setShow] = useState<Show>('all');
  const [busy, setBusy] = useState<string | null>(null);
  const [notice, setNotice] = useState<string | null>(null);

  const load = useCallback(() => {
    getSignups()
      .then((r) => {
        setItems(r.items);
        setError(null);
      })
      .catch((e) => setError(errorMessage(e)));
  }, []);
  useEffect(load, [load]);

  const all = items ?? [];
  const isProblem = (s: WebsiteSignup) => s.status === 'failed' || s.status === 'email_registered' || (s.status === 'queued' && s.attempts > 1);
  const shown = all.filter(
    (s) =>
      show === 'all' ||
      (show === 'waiting' && (s.status === 'queued' || s.status === 'created')) ||
      (show === 'confirmed' && s.status === 'activated') ||
      (show === 'problems' && isProblem(s)),
  );

  async function retry(s: WebsiteSignup) {
    setBusy(s.id);
    setNotice(null);
    try {
      const r = await retrySignup(s.id);
      setNotice(
        r.status === 'created'
          ? `${s.practiceName} is set up in Kavanii and the owner has been emailed.`
          : `${s.practiceName} still couldn't be set up: ${r.lastError ?? r.statusLabel}`,
      );
      load();
    } catch (e) {
      setNotice(errorMessage(e));
    } finally {
      setBusy(null);
    }
  }

  return (
    <section className="card tr-expired tr-signups" aria-labelledby="signups-heading">
      <button
        type="button"
        className="tr-expired-toggle"
        aria-expanded={open}
        aria-controls="signups-list"
        onClick={() => setOpen(!open)}
      >
        <span>
          <span id="signups-heading" className="tr-expired-title">
            New sign-ups
          </span>
          <span className="trials-count">{all.length}</span>
          <span className="muted small"> Free trials started on the website, newest first.</span>
        </span>
        <span className="tr-chevron" aria-hidden="true">
          ›
        </span>
      </button>
      {open && (
        <div id="signups-list">
          {error && (
            <p className="error" role="alert">
              {error}
            </p>
          )}
          {notice && (
            <p className="muted small" role="status">
              {notice}
            </p>
          )}
          {items && (
            <FilterChips
              label="Show"
              value={show}
              onChange={(v) => setShow(v as Show)}
              options={[
                { value: 'all', label: 'All', count: all.length },
                { value: 'waiting', label: 'Waiting for confirmation', count: all.filter((s) => s.status === 'queued' || s.status === 'created').length },
                { value: 'confirmed', label: 'Confirmed', count: all.filter((s) => s.status === 'activated').length },
                { value: 'problems', label: 'Problems', count: all.filter(isProblem).length },
              ]}
            />
          )}
          {!items && !error && <p className="muted small">Loading sign-ups…</p>}
          {items && shown.length === 0 && (
            <p className="muted small">{all.length === 0 ? 'No one has started a trial on the website yet.' : 'None match.'}</p>
          )}
          {shown.length > 0 && (
            <div className="table-wrap">
              <table className="responsive core-table">
                <caption className="visually-hidden">New sign-ups from the website</caption>
                <thead>
                  <tr>
                    <th scope="col">Started</th>
                    <th scope="col">Practice</th>
                    <th scope="col">Owner</th>
                    <th scope="col">Plan chosen</th>
                    <th scope="col">Where it's up to</th>
                    <th scope="col">Reminders</th>
                    <th scope="col">Came from</th>
                    <th scope="col">
                      <span className="visually-hidden">Actions</span>
                    </th>
                  </tr>
                </thead>
                <tbody>
                  {shown.map((s) => (
                    <tr key={s.id}>
                      <td>{formatDate(s.createdUtc)}</td>
                      <td>
                        <a href={`#/customers/${s.accountId}`}>{s.practiceName}</a>
                      </td>
                      <td>
                        {s.name}
                        <br />
                        <span className="muted small">{s.email}</span>
                      </td>
                      <td>{s.planName ?? s.planCode ?? 'Not chosen'}</td>
                      <td>
                        <span className={`badge ${tone[s.status]}`}>{s.statusLabel}</span>
                        {s.lastError && <div className="muted small">{s.lastError}</div>}
                        {s.status === 'queued' && s.attempts > 0 && (
                          <div className="muted small">
                            Tried {s.attempts} time{s.attempts === 1 ? '' : 's'}; trying again automatically.
                          </div>
                        )}
                      </td>
                      <td className="small">{reminders(s)}</td>
                      <td className="small">
                        {s.utmSource || s.utmCampaign ? [s.utmSource, s.utmCampaign].filter(Boolean).join(' / ') : 'Direct'}
                      </td>
                      <td>
                        {canWorkTrials(me) && (s.status === 'failed' || s.status === 'queued') && (
                          <button type="button" disabled={busy === s.id} onClick={() => retry(s)}>
                            {busy === s.id ? 'Trying…' : 'Try again now'}
                          </button>
                        )}
                      </td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          )}
        </div>
      )}
    </section>
  );
}
