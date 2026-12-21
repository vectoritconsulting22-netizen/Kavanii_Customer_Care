// "Website sign-ups": free trials started on the public website (contract 11) and where each one is up to.
import { useCallback, useEffect, useState } from 'react';
import { api, canWorkTrials, errorMessage, formatDate, type Me } from '../api';
import { EmptyState, FilterChips, Skeleton } from './coreUi';
import { useTabState } from './trialsParts';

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
  /** The owner's mobile in +61 form, verified by SMS code on the website (contract 11.3). Null for older sign-ups. */
  mobile?: string | null;
}

/** +61412345678 as 0412 345 678. */
const showMobile = (m: string) => {
  const d = m.startsWith('+61') ? '0' + m.slice(3) : m;
  return d.length === 10 ? `${d.slice(0, 4)} ${d.slice(4, 7)} ${d.slice(7)}` : m;
};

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

export const isSignupProblem = (s: WebsiteSignup) =>
  s.status === 'failed' || s.status === 'email_registered' || (s.status === 'queued' && s.attempts > 1);

export function NewSignups({ me, onCounts }: { me: Me; onCounts?: (total: number, problems: number) => void }) {
  const [items, setItems] = useState<WebsiteSignup[] | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [show, setShow] = useTabState<Show>('kbo.trials.signups.show', 'all');
  const [busy, setBusy] = useState<string | null>(null);
  const [notice, setNotice] = useState<{ text: string; ok: boolean } | null>(null);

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
  const problems = all.filter(isSignupProblem).length;
  useEffect(() => {
    if (items) onCounts?.(items.length, items.filter(isSignupProblem).length);
  }, [items, onCounts]);

  const shown = all.filter(
    (s) =>
      show === 'all' ||
      (show === 'waiting' && (s.status === 'queued' || s.status === 'created')) ||
      (show === 'confirmed' && s.status === 'activated') ||
      (show === 'problems' && isSignupProblem(s)),
  );

  async function retry(s: WebsiteSignup) {
    setBusy(s.id);
    setNotice(null);
    try {
      const r = await retrySignup(s.id);
      setNotice(
        r.status === 'created'
          ? { text: `${s.practiceName} is set up in Kavanii and the owner has been emailed.`, ok: true }
          : { text: `${s.practiceName} still couldn't be set up: ${r.lastError ?? r.statusLabel}`, ok: false },
      );
      load();
    } catch (e) {
      setNotice({ text: errorMessage(e), ok: false });
    } finally {
      setBusy(null);
    }
  }

  const canRetry = (s: WebsiteSignup) => canWorkTrials(me) && (s.status === 'failed' || s.status === 'queued');
  const retryButton = (s: WebsiteSignup) => (
    <button type="button" className="secondary" disabled={busy === s.id} onClick={() => retry(s)}>
      {busy === s.id ? 'Trying…' : 'Try again now'}
      <span className="visually-hidden">: {s.practiceName}</span>
    </button>
  );

  return (
    <section className="card core-table-card tr-panel-card tr-signups" aria-labelledby="signups-heading">
      <div className="tr-panel-head tr-pad">
        <div>
          <h2 id="signups-heading">Website sign-ups</h2>
          <p className="muted small">Free trials started on the website, newest first, and where each one is up to.</p>
        </div>
        {items && (
          <FilterChips
            label="Show sign-ups"
            value={show}
            onChange={(v) => setShow(v as Show)}
            options={[
              { value: 'all', label: 'All', count: all.length },
              { value: 'waiting', label: 'Waiting to confirm', count: all.filter((s) => s.status === 'queued' || s.status === 'created').length },
              { value: 'confirmed', label: 'Confirmed', count: all.filter((s) => s.status === 'activated').length },
              { value: 'problems', label: 'Problems', count: problems },
            ]}
          />
        )}
      </div>
      {error && (
        <p className="error" role="alert">
          {error}
        </p>
      )}
      <div role="status">{notice && <p className={`notice ${notice.ok ? 'ok' : 'warn'} tr-inline-notice tr-pad-x`}>{notice.text}</p>}</div>
      {!items && !error && (
        <div className="tr-pad">
          <Skeleton lines={3} label="Loading sign-ups…" />
        </div>
      )}
      {items && shown.length === 0 && (
        <EmptyState icon="trials" title={all.length === 0 ? 'No website sign-ups yet' : 'No sign-ups match'}>
          {all.length === 0 ? (
            <p>When a practice starts a free trial on the website it shows here, with where its set-up is up to.</p>
          ) : (
            <p>
              <button type="button" className="link-button" onClick={() => setShow('all')}>
                Show all sign-ups
              </button>
            </p>
          )}
        </EmptyState>
      )}
      {shown.length > 0 && (
        <table className="responsive core-table tr-signup-table">
          <caption className="visually-hidden">Sign-ups from the website</caption>
          <thead>
            <tr>
              <th scope="col">Practice</th>
              <th scope="col" className="tr-col-wide">Owner</th>
              <th scope="col" className="tr-col-wide">Plan and source</th>
              <th scope="col">Where it's up to</th>
              <th scope="col" className="tr-col-wide">
                <span className="visually-hidden">Actions</span>
              </th>
            </tr>
          </thead>
          <tbody>
            {shown.map((s) => (
              <tr key={s.id}>
                <td data-label="Practice">
                  <a href={`#/customers/${s.accountId}`}>
                    <strong>{s.practiceName}</strong>
                  </a>
                  <span className="core-sub">Started {formatDate(s.createdUtc)}</span>
                  <span className="core-sub tr-narrow-only">
                    {s.name}, <span className="tr-email">{s.email}</span>
                    {s.mobile && <>, {showMobile(s.mobile)}</>}
                  </span>
                  <span className="core-sub tr-narrow-only">{s.planName ?? s.planCode ?? 'No plan chosen'}</span>
                </td>
                <td data-label="Owner" className="tr-col-wide">
                  {s.name}
                  <span className="core-sub tr-email">{s.email}</span>
                  {s.mobile && (
                    <span className="core-sub" title="Verified by SMS code at sign-up">
                      {showMobile(s.mobile)} (verified)
                    </span>
                  )}
                </td>
                <td data-label="Plan and source" className="tr-col-wide">
                  {s.planName ?? s.planCode ?? 'Not chosen'}
                  <span className="core-sub">
                    From {s.utmSource || s.utmCampaign ? [s.utmSource, s.utmCampaign].filter(Boolean).join(' / ') : 'direct'}
                  </span>
                </td>
                <td data-label="Where it's up to">
                  <span className={`badge ${tone[s.status]}`}>{s.statusLabel}</span>
                  {s.lastError && <span className="core-sub tr-bad-text">{s.lastError}</span>}
                  {s.status === 'queued' && s.attempts > 0 && (
                    <span className="core-sub">
                      Tried {s.attempts} time{s.attempts === 1 ? '' : 's'}; trying again automatically.
                    </span>
                  )}
                  <span className="core-sub">Reminders: {reminders(s)}</span>
                  {canRetry(s) && <span className="tr-narrow-only tr-retry-narrow">{retryButton(s)}</span>}
                </td>
                <td className="tr-actions-cell tr-col-wide">{canRetry(s) && retryButton(s)}</td>
              </tr>
            ))}
          </tbody>
        </table>
      )}
    </section>
  );
}
