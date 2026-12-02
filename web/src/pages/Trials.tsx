import { useCallback, useEffect, useRef, useState, type FormEvent } from 'react';
import {
  api,
  canSeeCustomers,
  canWorkTrials,
  errorMessage,
  formatDate,
  formatDay,
  formatMoney,
  gstOf,
  intervalLabel,
  type BillingInterval,
  type Me,
  type PlanList,
  type StaffPlan,
} from '../api';
import { StatusBadge } from './Billing';
import {
  assignRep,
  extendTrial,
  getBoard,
  getMyTasks,
  getReps,
  getTrial,
  historyLabels,
  recordProgress,
  subscribeLink,
  taskDone,
  type SalesTask,
  type TrialBoard,
  type TrialCard,
  type TrialDetail,
  type TrialRep,
} from './trialsApi';
import { EmptyState, FilterChips, PageHeader, SearchBox, Skeleton } from './coreUi';
import './trials.css';

const shortDay = new Intl.DateTimeFormat('en-AU', { day: 'numeric', month: 'short' });

function short(value: string | null): string {
  return value ? shortDay.format(new Date(value)) : 'not known';
}

export function TrialsPage({ me, subPath }: { me: Me; subPath: string }) {
  const selectedId = subPath.split('/')[0] || null;
  const [board, setBoard] = useState<TrialBoard | null>(null);
  const [tasks, setTasks] = useState<SalesTask[] | null>(null);
  const [error, setError] = useState<string | null>(null);

  const load = useCallback(() => {
    getBoard()
      .then((b) => {
        setBoard(b);
        setError(null);
      })
      .catch((e) => setError(errorMessage(e)));
    getMyTasks()
      .then(setTasks)
      .catch(() => setTasks([]));
  }, []);

  useEffect(load, [load]);

  const [search, setSearch] = useState('');
  const [show, setShow] = useState<'all' | 'likely' | 'mine' | 'norep'>('all');
  const needle = search.trim().toLowerCase();
  const keep = (c: TrialCard) =>
    (!needle ||
      c.practiceName.toLowerCase().includes(needle) ||
      (c.orgNumber ?? '').toLowerCase().includes(needle) ||
      (c.repName ?? '').toLowerCase().includes(needle)) &&
    (show === 'all' ||
      (show === 'likely' && c.likely) ||
      (show === 'mine' && c.salesRepId === me.id) ||
      (show === 'norep' && !c.salesRepId));
  const all = board ? board.lanes.flatMap((l) => l.items) : [];
  const filtering = needle !== '' || show !== 'all';
  const openTasks = tasks?.length ?? 0;

  function goToTasks() {
    const el = document.getElementById('tasks-heading');
    el?.scrollIntoView({ behavior: 'smooth', block: 'start' });
    el?.focus({ preventScroll: true });
  }

  return (
    <>
      <PageHeader
        title="Trials"
        sub="Practices try Kavanii without a card. Nobody is charged until they choose a plan in Stripe Checkout."
        actions={
          <button type="button" className="primary" onClick={goToTasks}>
            My tasks{tasks ? ` (${openTasks})` : ''}
          </button>
        }
      />
      {error && (
        <p className="error" role="alert">
          {error}
        </p>
      )}
      {!board && !error && (
        <div className="trials-lanes" aria-busy="true">
          {[0, 1, 2, 3].map((i) => (
            <div key={i} className="trials-lane">
              <Skeleton lines={4} label={i === 0 ? 'Loading trials…' : ''} />
            </div>
          ))}
        </div>
      )}
      {board && (
        <>
          {selectedId && <DetailPanel me={me} id={selectedId} onChanged={load} />}
          <div className="core-toolbar trials-toolbar" role="search" aria-label="Filter trials">
            <SearchBox
              id="trials-search"
              label="Filter trials by practice, ORG number or rep"
              placeholder="Filter by practice, ORG number or rep"
              value={search}
              onChange={setSearch}
            />
            <FilterChips
              label="Show"
              value={show}
              onChange={(v) => setShow(v as typeof show)}
              options={[
                { value: 'all', label: 'All', count: all.length },
                { value: 'likely', label: 'Likely to convert', count: all.filter((c) => c.likely).length },
                { value: 'mine', label: 'My trials', count: all.filter((c) => c.salesRepId === me.id).length },
                { value: 'norep', label: 'No rep', count: all.filter((c) => !c.salesRepId).length },
              ]}
            />
            {filtering && (
              <p className="core-toolbar-end" role="status">
                Showing {all.filter(keep).length} of {all.length}
              </p>
            )}
          </div>
          <div className="trials-lanes">
            {board.lanes.map((lane) => {
              const items = lane.items.filter(keep);
              return (
              <section key={lane.id} className={`trials-lane trials-lane-${lane.id}`} aria-labelledby={`lane-${lane.id}`}>
                <h2 id={`lane-${lane.id}`} className="trials-lane-title">
                  {lane.label} <span className="trials-count">{filtering ? `${items.length}/${lane.count}` : lane.count}</span>
                </h2>
                {items.length === 0 ? (
                  <p className="muted small trials-none">{filtering ? 'None match.' : 'None right now.'}</p>
                ) : (
                  <ul className="trials-cards">
                    {items.map((c) => (
                      <li key={c.accountId}>
                        <TrialCardLink card={c} selected={c.accountId === selectedId} />
                      </li>
                    ))}
                  </ul>
                )}
              </section>
              );
            })}
          </div>


          <section className="card" aria-labelledby="expired-heading">
            <h2 id="expired-heading">
              Recently expired <span className="trials-count">{board.recentlyExpired.count}</span>
            </h2>
            <p className="muted small">Trials that ended in the last 30 days without subscribing.</p>
            {board.recentlyExpired.items.filter(keep).length === 0 ? (
              <p className="muted small">{filtering ? 'None match.' : 'None.'}</p>
            ) : (
              <ul className="trials-cards trials-expired">
                {board.recentlyExpired.items.filter(keep).map((c) => (
                  <li key={c.accountId}>
                    <TrialCardLink card={c} selected={c.accountId === selectedId} />
                  </li>
                ))}
              </ul>
            )}
          </section>
        </>
      )}

      <MyTasks me={me} tasks={tasks} onChanged={load} />
    </>
  );
}

function TrialCardLink({ card: c, selected }: { card: TrialCard; selected: boolean }) {
  const expired = c.status === 'trial_expired';
  return (
    <a
      href={`#/trials/${c.accountId}`}
      className={`trials-card${c.likely && !expired ? ' likely' : ''}${selected ? ' selected' : ''}`}
      aria-current={selected ? 'true' : undefined}
    >
      <span className="trials-card-name">{c.practiceName}</span>
      <span className="small muted">
        {expired ? `Ended ${short(c.endsUtc)}` : `Day ${c.day} of ${c.lengthDays}`}
        {c.orgNumber && ` · ${c.orgNumber}`}
      </span>
      {!expired && c.lengthDays > 0 && (
        <span className="trials-day-track" aria-hidden="true">
          <span style={{ width: `${Math.min(100, Math.max(4, (c.day / c.lengthDays) * 100))}%` }} />
        </span>
      )}
      <span className="small trials-rep">Rep: {c.repName ?? 'none'}</span>
      {c.hasSubscription && <span className="badge ok">Subscribed</span>}
      {c.likely && !expired && (
        <span className="trials-likely small">
          Likely {c.likelihood}%{c.taskMade ? ' · task made' : ''}
        </span>
      )}
    </a>
  );
}

// ---------- Detail ----------

type Panel = 'extend' | 'link' | 'rep' | 'progress' | null;

function DetailPanel({ me, id, onChanged }: { me: Me; id: string; onChanged: () => void }) {
  const [detail, setDetail] = useState<TrialDetail | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [message, setMessage] = useState<string | null>(null);
  const [panel, setPanel] = useState<Panel>(null);
  const heading = useRef<HTMLHeadingElement>(null);

  useEffect(() => {
    setDetail(null);
    setError(null);
    setMessage(null);
    setPanel(null);
    getTrial(id)
      .then((d) => {
        setDetail(d);
        heading.current?.focus();
      })
      .catch((e) => setError(errorMessage(e)));
  }, [id]);

  function done(updated: TrialDetail, text: string) {
    setDetail(updated);
    setMessage(text);
    setPanel(null);
    onChanged();
  }

  if (error)
    return (
      <p className="error" role="alert">
        {error}
      </p>
    );
  if (!detail)
    return (
      <div className="card">
        <Skeleton lines={4} label="Loading the trial…" />
      </div>
    );

  const t = detail.trial;
  const expired = t.status === 'trial_expired';
  const canAct = canWorkTrials(me);
  const isTrial = t.status === 'trial' || expired;

  return (
    <section className="card trials-detail" aria-labelledby="trial-heading">
      <div className="trials-detail-head">
        <h2 id="trial-heading" ref={heading} tabIndex={-1} className="core-band-h">
          <span className="visually-hidden">Trial: </span>
          {t.practiceName} <StatusBadge status={t.status} />
        </h2>
        <div className="row">
          {canSeeCustomers(me) && (
            <a href={`#/customers/${t.accountId}`} className="core-button">
              Customer 360
            </a>
          )}
          <a href="#/trials" className="core-button" aria-label="Close the trial">
            Close
          </a>
        </div>
      </div>
      <dl className="core-facts">
        {t.orgNumber && (
          <div>
            <dt>Org</dt>
            <dd>{t.orgNumber}</dd>
          </div>
        )}
        <div>
          <dt>Started</dt>
          <dd>{short(t.startedUtc)}</dd>
        </div>
        <div>
          <dt>{expired ? 'Ended' : 'Ends'}</dt>
          <dd>{short(t.endsUtc)}</dd>
        </div>
        <div>
          <dt>Rep</dt>
          <dd>{t.repName ?? 'none'}</dd>
        </div>
        <div>
          <dt>Onboarding</dt>
          <dd>{t.onboardingPercent == null ? 'not reported' : `${t.onboardingPercent}%`}</dd>
        </div>
        <div>
          <dt>Last active</dt>
          <dd>{t.lastActiveUtc ? formatDate(t.lastActiveUtc) : 'not reported'}</dd>
        </div>
      </dl>
      <div role="status">{message && <p className="notice ok trials-saved">{message}</p>}</div>

      <div className={`trials-score${t.likely ? ' likely' : ''}`}>
        <p className="trials-score-head">
          <span className="trials-meter" aria-hidden="true">
            <span style={{ width: `${Math.min(100, t.likelihood)}%` }} />
          </span>
          <strong>Likely to convert: {t.likelihood}%</strong>
          {t.taskMade && <span className="muted small"> · task made</span>}
        </p>
        <ul className="small">
          {t.reasons.map((r) => (
            <li key={r.label}>
              {r.label}: <strong>+{r.points}</strong>
            </li>
          ))}
        </ul>
        <p className="muted small">A simple rule-based score, not a prediction. It updates as progress is recorded.</p>
      </div>

      {canAct && (
        <>
          <div className="row trials-actions">
            {isTrial && !detail.hasLiveSubscription && (
              <button type="button" className="secondary" aria-expanded={panel === 'extend'} onClick={() => setPanel(panel === 'extend' ? null : 'extend')}>
                {expired ? 'Reactivate' : 'Extend trial'}
              </button>
            )}
            {!detail.hasLiveSubscription && (
              <button type="button" className="secondary" aria-expanded={panel === 'link'} onClick={() => setPanel(panel === 'link' ? null : 'link')}>
                Send subscribe link
              </button>
            )}
            <button type="button" className="secondary" aria-expanded={panel === 'rep'} onClick={() => setPanel(panel === 'rep' ? null : 'rep')}>
              Assign rep
            </button>
            <button type="button" className="secondary" aria-expanded={panel === 'progress'} onClick={() => setPanel(panel === 'progress' ? null : 'progress')}>
              Record progress
            </button>
          </div>
          {detail.hasLiveSubscription && (
            <p className="muted small">This practice has subscribed in Stripe, so its trial and plan are set there.</p>
          )}
          {panel === 'extend' && <ExtendForm detail={detail} onDone={done} />}
          {panel === 'link' && <LinkForm detail={detail} />}
          {panel === 'rep' && <RepForm detail={detail} onDone={done} />}
          {panel === 'progress' && <ProgressForm detail={detail} onDone={done} />}
        </>
      )}

      <div className="trials-detail-grid">
        <div>
          <h3>Extensions</h3>
          {detail.extensions.length === 0 ? (
            <p className="muted small">None.</p>
          ) : (
            <ul className="trials-history">
              {detail.extensions.map((x) => (
                <li key={x.id}>
                  <strong>+{x.days} days</strong> to {formatDay(x.newEndUtc)} by {x.staffName}, {formatDate(x.createdUtc)}
                  <br />
                  <span className="small">{x.reason}</span>
                </li>
              ))}
            </ul>
          )}
          <h3>Tasks</h3>
          {detail.tasks.length === 0 ? (
            <p className="muted small">None.</p>
          ) : (
            <ul className="trials-history">
              {detail.tasks.map((task) => (
                <li key={task.id}>
                  {task.title} <span className="muted small">({task.doneUtc ? `done ${formatDay(task.doneUtc)}` : `for ${task.assigneeName ?? 'anyone in Sales'}`})</span>
                </li>
              ))}
            </ul>
          )}
        </div>
        <div>
          <h3>History</h3>
          {detail.history.length === 0 ? (
            <p className="muted small">Nothing yet.</p>
          ) : (
            <ul className="trials-history">
              {detail.history.map((h) => (
                <li key={h.id}>
                  <strong>{historyLabels[h.action] ?? h.action}</strong>
                  {h.status !== 'success' && <span className="badge bad"> Failed</span>}{' '}
                  <span className="muted small">
                    {h.actorName ?? h.actorType}, {formatDate(h.occurredUtc)}
                  </span>
                  {h.detail && (
                    <>
                      <br />
                      <span className="small">{h.detail}</span>
                    </>
                  )}
                </li>
              ))}
            </ul>
          )}
        </div>
      </div>
    </section>
  );
}

type DoneHandler = (updated: TrialDetail, message: string) => void;

function FormError({ error }: { error: string | null }) {
  return error ? (
    <p className="error" role="alert">
      {error}
    </p>
  ) : null;
}

function ExtendForm({ detail, onDone }: { detail: TrialDetail; onDone: DoneHandler }) {
  const t = detail.trial;
  const expired = t.status === 'trial_expired';
  const [days, setDays] = useState(expired ? 14 : 7);
  const [reason, setReason] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  async function submit(event: FormEvent) {
    event.preventDefault();
    if (!reason.trim()) {
      setError('Give a reason for the extension.');
      return;
    }
    setBusy(true);
    setError(null);
    try {
      const updated = await extendTrial(t.accountId, days, reason.trim());
      onDone(
        updated,
        `${expired ? 'Trial reactivated' : 'Trial extended'} to ${formatDay(updated.trial.endsUtc)}. Kavanii will be told within a minute.`,
      );
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  return (
    <form className="action trials-form" onSubmit={submit} aria-labelledby="extend-heading">
      <h3 id="extend-heading">{expired ? 'Reactivate trial' : 'Extend trial'}</h3>
      <p className="muted small">
        {expired
          ? 'Puts the practice back on a trial from today. Nothing is charged.'
          : 'Gives the practice longer to try Kavanii. Nothing is charged.'}
      </p>
      <div className="grid-form">
        <div className="field">
          <label htmlFor="extend-days">Days (1 to 30)</label>
          <input id="extend-days" type="number" min={1} max={30} required value={days} onChange={(e) => setDays(Number(e.target.value))} />
        </div>
        <div className="field">
          <label htmlFor="extend-reason">Reason (required)</label>
          <textarea id="extend-reason" required maxLength={500} rows={2} value={reason} onChange={(e) => setReason(e.target.value)} />
        </div>
      </div>
      <FormError error={error} />
      <button type="submit" className="primary" disabled={busy || days < 1 || days > 30}>
        {busy ? 'Saving…' : expired ? 'Reactivate' : 'Extend trial'}
      </button>
    </form>
  );
}

function LinkForm({ detail }: { detail: TrialDetail }) {
  const t = detail.trial;
  const [plans, setPlans] = useState<StaffPlan[]>([]);
  const [planCode, setPlanCode] = useState(detail.planCode ?? 'KAV101');
  const [interval, setBillingInterval] = useState<BillingInterval>(detail.interval);
  const [url, setUrl] = useState<string | null>(null);
  const [copied, setCopied] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    api<PlanList>('/api/billing/plans')
      .then((r) => setPlans(r.plans.filter((p) => p.active)))
      .catch(() => setPlans([]));
  }, []);

  const plan = plans.find((p) => p.code === planCode);
  const price = plan ? (interval === 'year' ? plan.annualExGstCents : plan.monthlyExGstCents) : 0;

  async function submit(event: FormEvent) {
    event.preventDefault();
    if (!plan) return;
    setBusy(true);
    setError(null);
    setUrl(null);
    setCopied(null);
    try {
      setUrl((await subscribeLink(t.accountId, planCode, interval)).url);
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  async function copy() {
    if (!url) return;
    try {
      await navigator.clipboard.writeText(url);
      setCopied('Copied. Send it to the practice.');
    } catch {
      setCopied("Couldn't copy. Select the link and copy it yourself.");
    }
  }

  return (
    <form className="action trials-form" onSubmit={submit} aria-labelledby="link-heading">
      <h3 id="link-heading">Send subscribe link</h3>
      <p className="small">
        A Stripe Checkout page where the practice chooses to subscribe and adds their card or direct debit. No card is
        charged until they subscribe, and if their trial still has days left, the first charge is when it ends.
      </p>
      {!detail.stripeConnected && <p className="notice">Billing isn't connected to Stripe on this server.</p>}
      <div className="grid-form">
        <div className="field">
          <label htmlFor="link-plan">Plan</label>
          <select id="link-plan" value={planCode} onChange={(e) => setPlanCode(e.target.value)}>
            {plans.map((p) => (
              <option key={p.code} value={p.code}>
                {p.name}
              </option>
            ))}
          </select>
        </div>
        <fieldset className="field">
          <legend>Billing</legend>
          <div className="row">
            {(['month', 'year'] as BillingInterval[]).map((i) => (
              <label key={i} className="choice">
                <input type="radio" name="link-interval" checked={interval === i} onChange={() => setBillingInterval(i)} />
                {intervalLabel(i)}
              </label>
            ))}
          </div>
        </fieldset>
      </div>
      {plan && (
        <p className="small">
          {formatMoney(price)} ex GST, {formatMoney(price + gstOf(price))} inc GST, each {interval === 'year' ? 'year' : 'month'}.
        </p>
      )}
      <FormError error={error} />
      <button type="submit" className="primary" disabled={busy || !plan || !detail.stripeConnected}>
        {busy ? 'Making the link…' : 'Make the link'}
      </button>
      {url && (
        <div className="link-result">
          <p className="secret break">
            <code>{url}</code>
          </p>
          <div className="row">
            <button type="button" className="secondary" onClick={copy}>
              Copy link
            </button>
            <a href={url} target="_blank" rel="noreferrer noopener">
              Open Stripe Checkout<span className="visually-hidden"> (opens in a new tab)</span>
            </a>
          </div>
          <p className="muted small" role="status">
            {copied ?? 'Stripe links stop working after 24 hours.'}
          </p>
        </div>
      )}
    </form>
  );
}

function RepForm({ detail, onDone }: { detail: TrialDetail; onDone: DoneHandler }) {
  const t = detail.trial;
  const [reps, setReps] = useState<TrialRep[] | null>(null);
  const [staffId, setStaffId] = useState(t.salesRepId ?? '');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    getReps()
      .then(setReps)
      .catch((e) => setError(errorMessage(e)));
  }, []);

  async function submit(event: FormEvent) {
    event.preventDefault();
    setBusy(true);
    setError(null);
    try {
      const updated = await assignRep(t.accountId, staffId || null);
      onDone(updated, updated.trial.repName ? `${updated.trial.repName} is now the rep.` : 'No rep now.');
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  return (
    <form className="action trials-form" onSubmit={submit} aria-labelledby="rep-heading">
      <h3 id="rep-heading">Assign rep</h3>
      <div className="field">
        <label htmlFor="rep-select">Sales rep</label>
        <select id="rep-select" value={staffId} onChange={(e) => setStaffId(e.target.value)} disabled={!reps}>
          <option value="">No rep</option>
          {reps?.map((r) => (
            <option key={r.id} value={r.id}>
              {r.name} ({r.role === 'PlatformOwner' ? 'Platform Owner' : r.role})
            </option>
          ))}
        </select>
      </div>
      <FormError error={error} />
      <button type="submit" className="primary" disabled={busy || !reps}>
        {busy ? 'Saving…' : 'Save'}
      </button>
    </form>
  );
}

function ProgressForm({ detail, onDone }: { detail: TrialDetail; onDone: DoneHandler }) {
  const t = detail.trial;
  const [percent, setPercent] = useState(t.onboardingPercent == null ? '' : String(t.onboardingPercent));
  const [lastActive, setLastActive] = useState(t.lastActiveUtc ? t.lastActiveUtc.slice(0, 10) : '');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  async function submit(event: FormEvent) {
    event.preventDefault();
    const pct = percent.trim() === '' ? null : Number(percent);
    if (pct != null && (!Number.isInteger(pct) || pct < 0 || pct > 100)) {
      setError('Onboarding progress must be a whole number from 0 to 100.');
      return;
    }
    const seen = lastActive ? new Date(`${lastActive}T12:00:00`).toISOString() : null;
    if (pct == null && !seen) {
      setError('Enter the onboarding progress or when the practice was last active.');
      return;
    }
    setBusy(true);
    setError(null);
    try {
      onDone(await recordProgress(t.accountId, pct, seen), 'Progress recorded.');
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  return (
    <form className="action trials-form" onSubmit={submit} aria-labelledby="progress-heading">
      <h3 id="progress-heading">Record progress</h3>
      <p className="muted small">Until Kavanii reports these itself, record what the practice tells you.</p>
      <div className="grid-form">
        <div className="field">
          <label htmlFor="progress-percent">Onboarding done (%)</label>
          <input id="progress-percent" type="number" min={0} max={100} value={percent} onChange={(e) => setPercent(e.target.value)} />
        </div>
        <div className="field">
          <label htmlFor="progress-active">Last active</label>
          <input
            id="progress-active"
            type="date"
            max={new Date().toISOString().slice(0, 10)}
            value={lastActive}
            onChange={(e) => setLastActive(e.target.value)}
          />
        </div>
      </div>
      <FormError error={error} />
      <button type="submit" className="primary" disabled={busy}>
        {busy ? 'Saving…' : 'Save'}
      </button>
    </form>
  );
}

// ---------- My tasks ----------

function MyTasks({ me, tasks, onChanged }: { me: Me; tasks: SalesTask[] | null; onChanged: () => void }) {
  const [busyId, setBusyId] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);

  async function markDone(task: SalesTask) {
    setBusyId(task.id);
    setError(null);
    try {
      await taskDone(task.id);
      onChanged();
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusyId(null);
    }
  }

  return (
    <section className="card" aria-labelledby="tasks-heading">
      <h2 id="tasks-heading" tabIndex={-1}>
        My tasks
      </h2>
      <FormError error={error} />
      {!tasks && <Skeleton lines={2} label="Loading your tasks…" />}
      {tasks && tasks.length === 0 && (
        <EmptyState icon="trials" title="No open tasks for you">
          <p>Tasks are made when a trial looks likely to convert. They show here when assigned to you.</p>
        </EmptyState>
      )}
      {tasks && tasks.length > 0 && (
        <ul className="trials-tasks">
          {tasks.map((task) => (
            <li key={task.id}>
              <div>
                <a href={`#/trials/${task.accountId}`}>{task.title}</a>
                <br />
                <span className="muted small">
                  {task.dueUtc ? `Due ${formatDay(task.dueUtc)}` : 'No due date'} · made by {task.createdBy === 'system' ? 'the system' : task.createdBy}
                </span>
              </div>
              {canWorkTrials(me) && (
                <button type="button" className="secondary" disabled={busyId === task.id} onClick={() => markDone(task)}>
                  {busyId === task.id ? 'Saving…' : 'Done'}
                  <span className="visually-hidden">: {task.title}</span>
                </button>
              )}
            </li>
          ))}
        </ul>
      )}
    </section>
  );
}
