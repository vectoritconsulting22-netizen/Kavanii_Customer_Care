// A trial's detail, in a panel that slides over the board: header, actions, set-up checklist, score, tasks, rep and
// activity. Opened by #/trials/<accountId>, or #/trials/<accountId>/<action> to open straight on one action.
import { useEffect, useRef, useState, type FormEvent } from 'react';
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
import { Skeleton } from './coreUi';
import { Icon } from './shellIcons';
import { initials } from './Support';
import {
  assignRep,
  extendTrial,
  getReps,
  getTrial,
  historyLabels,
  recordProgress,
  subscribeLink,
  syncTrialActivity,
  taskDone,
  type SalesTask,
  type TrialDetail,
  type TrialRep,
} from './trialsApi';
import { EndsBadge, LikelyPill, SetupBar, short } from './trialsParts';

export type Panel = 'extend' | 'link' | 'rep' | 'progress';
export const panels: Panel[] = ['extend', 'link', 'rep', 'progress'];

/** The trial, in a panel that slides over the board. Esc, the close button or the backdrop closes it. */
export function TrialDrawer({ me, id, initial, onChanged }: { me: Me; id: string; initial: Panel | null; onChanged: () => void }) {
  useEffect(() => {
    function onKey(e: KeyboardEvent) {
      if (e.key === 'Escape' && !e.defaultPrevented) window.location.hash = '#/trials';
    }
    window.addEventListener('keydown', onKey);
    document.body.classList.add('tr-drawer-open');
    return () => {
      window.removeEventListener('keydown', onKey);
      document.body.classList.remove('tr-drawer-open');
    };
  }, []);
  return (
    <div className="tr-drawer-wrap">
      <a href="#/trials" className="tr-backdrop" aria-label="Close the trial" tabIndex={-1} />
      <div className="tr-drawer" role="dialog" aria-modal="true" aria-labelledby="trial-heading">
        <DetailPanel me={me} id={id} initial={initial} onChanged={onChanged} />
      </div>
    </div>
  );
}

function CloseLink() {
  return (
    <a href="#/trials" className="tr-icon-button" aria-label="Close the trial" title="Close (Esc)">
      <Icon name="close" size={18} />
    </a>
  );
}

function DetailPanel({ me, id, initial, onChanged }: { me: Me; id: string; initial: Panel | null; onChanged: () => void }) {
  const [detail, setDetail] = useState<TrialDetail | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [message, setMessage] = useState<string | null>(null);
  const [panel, setPanel] = useState<Panel | null>(null);
  const heading = useRef<HTMLHeadingElement>(null);

  useEffect(() => {
    let cancelled = false;
    setDetail(null);
    setError(null);
    setMessage(null);
    setPanel(null);
    getTrial(id)
      .then((d) => {
        if (cancelled) return;
        setDetail(d);
        setPanel(initial);
        if (!initial) heading.current?.focus();
      })
      .catch((e) => !cancelled && setError(errorMessage(e)));
    return () => {
      cancelled = true;
    };
  }, [id, initial]);

  function done(updated: TrialDetail, text: string) {
    setDetail(updated);
    setMessage(text);
    setPanel(null);
    onChanged();
  }

  function reload(text: string) {
    getTrial(id)
      .then((d) => {
        setDetail(d);
        setMessage(text);
      })
      .catch((e) => setError(errorMessage(e)));
    onChanged();
  }

  if (error)
    return (
      <div className="tr-d-pad">
        <div className="tr-d-top">
          <span />
          <CloseLink />
        </div>
        <p className="error" role="alert">
          {error}
        </p>
      </div>
    );
  if (!detail)
    return (
      <div className="tr-d-pad">
        <div className="tr-d-top">
          <span className="muted small">Trial</span>
          <CloseLink />
        </div>
        <Skeleton lines={6} label="Loading the trial…" />
      </div>
    );

  const t = detail.trial;
  const expired = t.status === 'trial_expired';
  const canAct = canWorkTrials(me);
  const isTrial = t.status === 'trial' || expired;
  const canExtend = isTrial && !detail.hasLiveSubscription;
  const canLink = !detail.hasLiveSubscription;
  const allowed = (p: Panel) => (p === 'extend' ? canExtend : p === 'link' ? canLink : true);
  const open = panel && canAct && allowed(panel) ? panel : null;
  const toggle = (p: Panel) => setPanel(open === p ? null : p);
  const dayPct = Math.min(100, Math.max(3, (t.day / Math.max(1, t.lengthDays)) * 100));

  const actions: { id: Panel; label: string; show: boolean }[] = [
    { id: 'extend', label: expired ? 'Reactivate' : 'Extend trial', show: canExtend },
    { id: 'link', label: 'Send subscribe link', show: canLink },
    { id: 'rep', label: t.salesRepId ? 'Change rep' : 'Assign rep', show: true },
    { id: 'progress', label: 'Record progress', show: true },
  ];

  return (
    <section className="tr-detail" aria-labelledby="trial-heading">
      <header className="tr-d-head">
        <div className="tr-d-top">
          <span className="tr-d-eyebrow">
            Trial{t.orgNumber ? ` · ${t.orgNumber}` : ''}
          </span>
          <span className="tr-d-headlinks">
            {canSeeCustomers(me) && (
              <a href={`#/customers/${t.accountId}`} className="core-button tr-d-360">
                Customer 360
              </a>
            )}
            <CloseLink />
          </span>
        </div>
        <h2 id="trial-heading" ref={heading} tabIndex={-1}>
          <span className="visually-hidden">Trial: </span>
          {t.practiceName}
        </h2>
        <div className="tr-d-badges">
          <StatusBadge status={t.status} />
          <EndsBadge c={t} />
          <LikelyPill c={t} />
          {t.taskMade && <span className="badge neutral">Task made</span>}
        </div>
      </header>

      <div className="tr-d-body">
        <dl className="tr-d-facts">
          <div>
            <dt>Started</dt>
            <dd>{short(t.startedUtc)}</dd>
          </div>
          <div>
            <dt>{expired ? 'Ended' : 'Ends'}</dt>
            <dd>{short(t.endsUtc)}</dd>
          </div>
          {!expired && (
            <div className="tr-d-fact-wide">
              <dt>Trial</dt>
              <dd>
                Day {t.day} of {t.lengthDays}
                <span className="tr-bar tr-bar-day" aria-hidden="true">
                  <span style={{ width: `${dayPct}%` }} />
                </span>
              </dd>
            </div>
          )}
          <div>
            <dt>Last active</dt>
            <dd>{t.lastActiveUtc ? formatDate(t.lastActiveUtc) : 'not reported'}</dd>
          </div>
          <div>
            <dt>Plan</dt>
            <dd>{detail.planCode ? `${detail.planCode}, ${intervalLabel(detail.interval).toLowerCase()}` : 'not chosen'}</dd>
          </div>
        </dl>

        <div role="status" className="tr-d-status">
          {message && <p className="notice ok tr-d-saved">{message}</p>}
        </div>

        {canAct && (
          <div className="tr-d-actions">
            <div className="tr-d-actionbar" role="group" aria-label="Actions">
              {actions
                .filter((a) => a.show)
                .map((a) => (
                  <button
                    key={a.id}
                    type="button"
                    className="secondary"
                    aria-expanded={open === a.id}
                    aria-controls={`trial-form-${a.id}`}
                    onClick={() => toggle(a.id)}
                  >
                    {a.label}
                  </button>
                ))}
            </div>
            {detail.hasLiveSubscription && (
              <p className="muted small tr-d-note">This practice has subscribed in Stripe, so its trial and plan are set there.</p>
            )}
            {open === 'extend' && <ExtendForm detail={detail} onDone={done} onCancel={() => setPanel(null)} />}
            {open === 'link' && <LinkForm detail={detail} onCancel={() => setPanel(null)} />}
            {open === 'rep' && <RepForm detail={detail} onDone={done} onCancel={() => setPanel(null)} />}
            {open === 'progress' && <ProgressForm detail={detail} onDone={done} onCancel={() => setPanel(null)} />}
          </div>
        )}

        <Onboarding detail={detail} canAct={canAct} onDone={done} />

        <section className={`tr-d-sec tr-d-score${t.likely ? ' likely' : ''}`} aria-labelledby="score-heading">
          <div className="tr-d-sec-head">
            <h3 id="score-heading">Likely to convert</h3>
            <strong className="tr-d-score-num">{t.likelihood}%</strong>
          </div>
          <span
            className="tr-bar tr-bar-score"
            role="progressbar"
            aria-label="Likely to convert"
            aria-valuemin={0}
            aria-valuemax={100}
            aria-valuenow={Math.min(100, t.likelihood)}
          >
            <span style={{ width: `${Math.max(3, Math.min(100, t.likelihood))}%` }} />
          </span>
          {t.reasons.length > 0 && (
            <ul className="tr-d-reasons">
              {t.reasons.map((r) => (
                <li key={r.label}>
                  <span>{r.label}</span>
                  <strong>+{r.points}</strong>
                </li>
              ))}
            </ul>
          )}
          <p className="muted small">A simple rule-based score, not a prediction. It updates as progress is recorded.</p>
        </section>

        <section className="tr-d-sec" aria-labelledby="owner-heading">
          <div className="tr-d-sec-head">
            <h3 id="owner-heading">Owner and contacts</h3>
            {canAct && (
              <button type="button" className="link-button" onClick={() => toggle('rep')}>
                {t.salesRepId ? 'Change rep' : 'Assign rep'}
              </button>
            )}
          </div>
          <div className="tr-d-owner">
            {t.salesRepId ? (
              <>
                <span className="dk-avatar support" aria-hidden="true">
                  {initials(t.repName)}
                </span>
                <span>
                  <strong>{t.salesRepId === me.id ? `${t.repName} (you)` : t.repName}</strong>
                  <span className="muted small tr-block">Sales rep</span>
                </span>
              </>
            ) : (
              <span className="muted">No sales rep yet. Assign one so the practice has a person to call.</span>
            )}
          </div>
          {canSeeCustomers(me) && (
            <p className="small tr-d-note">
              The practice's people and contact details are on{' '}
              <a href={`#/customers/${t.accountId}`}>Customer 360</a>.
            </p>
          )}
        </section>

        <TaskList me={me} tasks={detail.tasks} onDone={reload} />

        <section className="tr-d-sec" aria-labelledby="activity-heading">
          <div className="tr-d-sec-head">
            <h3 id="activity-heading">Activity</h3>
          </div>
          {detail.history.length === 0 ? (
            <p className="muted small">Nothing yet.</p>
          ) : (
            <ol className="tr-timeline">
              {detail.history.map((h) => (
                <li key={h.id} className={h.status !== 'success' ? 'failed' : ''}>
                  <span className="tr-timeline-what">
                    <strong>{historyLabels[h.action] ?? h.action}</strong>
                    {h.status !== 'success' && <span className="badge bad">Failed</span>}
                  </span>
                  <span className="muted small tr-block">
                    {h.actorName ?? h.actorType}, {formatDate(h.occurredUtc)}
                  </span>
                  {h.detail && <span className="small tr-block">{h.detail}</span>}
                </li>
              ))}
            </ol>
          )}
          <h4 className="tr-d-sub">Extensions</h4>
          {detail.extensions.length === 0 ? (
            <p className="muted small">None.</p>
          ) : (
            <ul className="tr-d-list">
              {detail.extensions.map((x) => (
                <li key={x.id}>
                  <strong>+{x.days} days</strong> to {formatDay(x.newEndUtc)}
                  <span className="muted small tr-block">
                    {x.staffName}, {formatDate(x.createdUtc)}
                  </span>
                  <span className="small tr-block">{x.reason}</span>
                </li>
              ))}
            </ul>
          )}
        </section>
      </div>
    </section>
  );
}

function TaskList({ me, tasks, onDone }: { me: Me; tasks: SalesTask[]; onDone: (message: string) => void }) {
  const [busyId, setBusyId] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);
  const openTasks = tasks.filter((task) => !task.doneUtc);

  async function markDone(task: SalesTask) {
    setBusyId(task.id);
    setError(null);
    try {
      await taskDone(task.id);
      onDone('Task marked done.');
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusyId(null);
    }
  }

  return (
    <section className="tr-d-sec" aria-labelledby="dtasks-heading">
      <div className="tr-d-sec-head">
        <h3 id="dtasks-heading">Tasks</h3>
        {tasks.length > 0 && (
          <span className="muted small">
            {openTasks.length} open of {tasks.length}
          </span>
        )}
      </div>
      <FormError error={error} />
      {tasks.length === 0 ? (
        <p className="muted small">None. A task is made when the trial looks likely to convert.</p>
      ) : (
        <ul className="tr-d-list">
          {tasks.map((task) => (
            <li key={task.id} className={`tr-d-task${task.doneUtc ? ' done' : ''}`}>
              <span className="tr-d-task-text">
                <span aria-hidden="true" className="tr-d-task-mark">
                  {task.doneUtc ? '✓' : '○'}
                </span>
                <span>
                  {task.title}
                  <span className="muted small tr-block">
                    {task.doneUtc
                      ? `Done ${formatDay(task.doneUtc)}`
                      : `${task.dueUtc ? `Due ${formatDay(task.dueUtc)}` : 'No due date'}, for ${task.assigneeName ?? 'anyone in Sales'}`}
                  </span>
                </span>
              </span>
              {!task.doneUtc && canWorkTrials(me) && (
                <button type="button" className="secondary small-button" disabled={busyId === task.id} onClick={() => markDone(task)}>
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

type DoneHandler = (updated: TrialDetail, message: string) => void;

/** The set-up steps Kavanii reports, with progress, and a button to read them again now. */
function Onboarding({ detail, canAct, onDone }: { detail: TrialDetail; canAct: boolean; onDone: DoneHandler }) {
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  async function sync() {
    setBusy(true);
    setError(null);
    try {
      onDone(await syncTrialActivity(detail.trial.accountId), 'Progress read from Kavanii.');
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  const steps = detail.onboarding;
  const doneCount = steps?.filter((s) => s.done).length ?? 0;
  return (
    <section className="tr-d-sec" aria-labelledby="setup-heading">
      <div className="tr-d-sec-head">
        <h3 id="setup-heading">Set-up in Kavanii</h3>
        {canAct && (
          <button type="button" className="secondary small-button" disabled={busy} onClick={sync}>
            {busy ? 'Reading…' : 'Sync from Kavanii'}
          </button>
        )}
      </div>
      <SetupBar percent={detail.trial.onboardingPercent} />
      {steps ? (
        <>
          <p className="small tr-d-steps-count">
            {doneCount} of {steps.length} steps done
          </p>
          <ul className="tr-steps">
            {steps.map((s) => (
              <li key={s.key} className={s.done ? 'done' : ''}>
                <span className="tr-step-mark" aria-hidden="true">
                  {s.done ? '✓' : ''}
                </span>
                <span>{s.label}</span>
                <span className="visually-hidden">{s.done ? ' (done)' : ' (not yet)'}</span>
              </li>
            ))}
          </ul>
          <p className="muted small">Synced from Kavanii {formatDate(detail.activitySyncedUtc)}. Updated every hour while the trial runs.</p>
        </>
      ) : (
        <p className="muted small">Not read from Kavanii yet. The hourly sync fills this in; until then progress can be recorded by hand.</p>
      )}
      <FormError error={error} />
    </section>
  );
}

function FormError({ error }: { error: string | null }) {
  return error ? (
    <p className="error" role="alert">
      {error}
    </p>
  ) : null;
}

function FormButtons({ busy, busyLabel, label, disabled, onCancel }: { busy: boolean; busyLabel: string; label: string; disabled?: boolean; onCancel: () => void }) {
  return (
    <div className="tr-form-buttons">
      <button type="submit" className="primary" disabled={busy || disabled}>
        {busy ? busyLabel : label}
      </button>
      <button type="button" className="secondary" onClick={onCancel}>
        Cancel
      </button>
    </div>
  );
}

function ExtendForm({ detail, onDone, onCancel }: { detail: TrialDetail; onDone: DoneHandler; onCancel: () => void }) {
  const t = detail.trial;
  const expired = t.status === 'trial_expired';
  const [days, setDays] = useState(expired ? 14 : 7);
  const [reason, setReason] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const first = useRef<HTMLInputElement>(null);
  useEffect(() => first.current?.focus(), []);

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
    <form id="trial-form-extend" className="tr-form" onSubmit={submit} aria-labelledby="extend-heading">
      <h3 id="extend-heading">{expired ? 'Reactivate trial' : 'Extend trial'}</h3>
      <p className="muted small">
        {expired
          ? 'Puts the practice back on a trial from today. Nothing is charged.'
          : 'Gives the practice longer to try Kavanii. Nothing is charged.'}
      </p>
      <div className="tr-form-grid">
        <div className="field">
          <label htmlFor="extend-days">Days (1 to 30)</label>
          <div className="tr-days">
            <input
              ref={first}
              id="extend-days"
              type="number"
              min={1}
              max={30}
              required
              value={days}
              onChange={(e) => setDays(Number(e.target.value))}
            />
            {[7, 14].map((d) => (
              <button key={d} type="button" className="core-chip" aria-pressed={days === d} onClick={() => setDays(d)}>
                {d} days
              </button>
            ))}
          </div>
        </div>
        <div className="field tr-form-wide">
          <label htmlFor="extend-reason">Reason (required)</label>
          <textarea id="extend-reason" required maxLength={500} rows={2} value={reason} onChange={(e) => setReason(e.target.value)} />
        </div>
      </div>
      <FormError error={error} />
      <FormButtons
        busy={busy}
        busyLabel="Saving…"
        label={expired ? 'Reactivate' : `Extend by ${days || 0} days`}
        disabled={days < 1 || days > 30}
        onCancel={onCancel}
      />
    </form>
  );
}

function LinkForm({ detail, onCancel }: { detail: TrialDetail; onCancel: () => void }) {
  const t = detail.trial;
  const [plans, setPlans] = useState<StaffPlan[] | null>(null);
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

  const plan = plans?.find((p) => p.code === planCode);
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
    <form id="trial-form-link" className="tr-form" onSubmit={submit} aria-labelledby="link-heading">
      <h3 id="link-heading">Send subscribe link</h3>
      <p className="small muted">
        A Stripe Checkout page where the practice chooses to subscribe and adds their card or direct debit. No card is
        charged until they subscribe, and if their trial still has days left, the first charge is when it ends.
      </p>
      {!detail.stripeConnected && <p className="notice">Billing isn't connected to Stripe on this server.</p>}
      <div className="tr-form-grid">
        <div className="field">
          <label htmlFor="link-plan">Plan</label>
          <select id="link-plan" value={planCode} onChange={(e) => setPlanCode(e.target.value)} disabled={!plans}>
            {!plans && <option>Loading plans…</option>}
            {plans?.map((p) => (
              <option key={p.code} value={p.code}>
                {p.name}
              </option>
            ))}
          </select>
        </div>
        <fieldset className="field">
          <legend>Billing</legend>
          <div className="tr-seg">
            {(['month', 'year'] as BillingInterval[]).map((i) => (
              <label key={i} className={`tr-seg-option${interval === i ? ' on' : ''}`}>
                <input type="radio" name="link-interval" checked={interval === i} onChange={() => setBillingInterval(i)} />
                {intervalLabel(i)}
              </label>
            ))}
          </div>
        </fieldset>
      </div>
      {plan && (
        <p className="tr-price">
          <strong>{formatMoney(price)}</strong> ex GST <span className="muted">({formatMoney(price + gstOf(price))} inc GST)</span> each{' '}
          {interval === 'year' ? 'year' : 'month'}
        </p>
      )}
      {plans && plans.length === 0 && <p className="muted small">No active plans could be loaded.</p>}
      <FormError error={error} />
      <FormButtons busy={busy} busyLabel="Making the link…" label="Make the link" disabled={!plan || !detail.stripeConnected} onCancel={onCancel} />
      {url && (
        <div className="link-result tr-link-result">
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

function RepForm({ detail, onDone, onCancel }: { detail: TrialDetail; onDone: DoneHandler; onCancel: () => void }) {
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
    <form id="trial-form-rep" className="tr-form" onSubmit={submit} aria-labelledby="rep-heading">
      <h3 id="rep-heading">{t.salesRepId ? 'Change rep' : 'Assign rep'}</h3>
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
      <FormButtons busy={busy} busyLabel="Saving…" label="Save" disabled={!reps} onCancel={onCancel} />
    </form>
  );
}

function ProgressForm({ detail, onDone, onCancel }: { detail: TrialDetail; onDone: DoneHandler; onCancel: () => void }) {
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
    <form id="trial-form-progress" className="tr-form" onSubmit={submit} aria-labelledby="progress-heading">
      <h3 id="progress-heading">Record progress</h3>
      <p className="muted small">Until Kavanii reports these itself, record what the practice tells you.</p>
      <div className="tr-form-grid">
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
      <FormButtons busy={busy} busyLabel="Saving…" label="Save" onCancel={onCancel} />
    </form>
  );
}
