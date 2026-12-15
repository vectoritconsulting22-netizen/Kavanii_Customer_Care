// Command centre: one list of what to do next (recommendations from SEO, content, sales, trials, growth pace,
// failed jobs, search opportunities and usage caps), the automation controls and jobs, and usage and cost.
import { useState, type FormEvent } from 'react';
import { P, can, errorMessage, formatDate, type Me } from '../api';
import { FilterChips } from './coreUi';
import {
  areaLabels,
  decideRecommendation,
  getAutomation,
  getCommand,
  getUsage,
  modeField,
  modeLabels,
  recommendationStatusLabels,
  refreshCommand,
  runJobNow,
  sourceLabels,
  updateAutomation,
  updateUsage,
  type AutomationMode,
  type AutomationView,
  type Recommendation,
  type RecommendationAction,
  type UsageSettings,
  type UsageView,
} from './marketingCommandApi';
import { WeeklyReportCard } from './marketingWeeklyReport';
import { ConfirmButton, EmptyState, ErrorText, Icon, Skeleton, useLoad } from './marketingShared';
import './marketingCommand.css';

const impactTone = { high: 'bad', medium: 'warn', low: 'neutral' } as const;
const impactLabel = { high: 'High impact', medium: 'Medium impact', low: 'Low impact' } as const;

/** May this person approve, reject or "do" recommendations in this area? (Sales and trials: anyone here.) */
function mayDecide(me: Me, area: string): boolean {
  if (area === 'sales' || area === 'trials') return true;
  if (area === 'seo') return can(me, P.marketingEdit, P.marketingSeoEdit);
  if (area === 'content') return can(me, P.marketingEdit, P.marketingContentEdit);
  return can(me, P.marketingEdit);
}

// ---------- Recommendations ----------

export function CommandTab({ me }: { me: Me }) {
  const [status, setStatus] = useState('active');
  const [area, setArea] = useState('');
  const list = useLoad(() => getCommand(status, area), [status, area]);
  const [refreshing, setRefreshing] = useState(false);
  const [message, setMessage] = useState<string | null>(null);
  const data = list.data;

  async function refresh() {
    setRefreshing(true);
    setMessage(null);
    try {
      const r = await refreshCommand();
      setMessage(
        r.added === 0 && r.resolved === 0
          ? 'Up to date: nothing new.'
          : `${r.added} new, ${r.resolved} no longer apply.`,
      );
      list.reload();
    } catch (e) {
      setMessage(errorMessage(e));
    } finally {
      setRefreshing(false);
    }
  }

  const total = data?.byArea.reduce((n, a) => n + a.count, 0) ?? 0;

  return (
    <section aria-labelledby="cc-title" className="cc">
      <div className="gx-section-head">
        <div>
          <h2 id="cc-title">What to do next</h2>
          <p>
            Every suggestion in one list, highest priority first, each with the reason and the evidence behind it.
            Approve, schedule, reject or mark it done here; most open their own screen to act.
          </p>
        </div>
        <button type="button" className="secondary" onClick={refresh} disabled={refreshing}>
          {refreshing ? 'Checking…' : 'Check for new'}
        </button>
      </div>
      {message && (
        <p className="notice" role="status">
          {message}
        </p>
      )}
      <div className="cc-filters">
        <FilterChips
          label="Status"
          value={status}
          onChange={setStatus}
          options={[
            { value: 'active', label: 'To do', count: status === 'active' ? data?.items.length : undefined },
            { value: 'open', label: 'Open' },
            { value: 'approved', label: 'Approved' },
            { value: 'scheduled', label: 'Scheduled' },
            { value: 'closed', label: 'Closed' },
          ]}
        />
        <FilterChips
          label="Area"
          value={area}
          onChange={setArea}
          options={[
            { value: '', label: 'All areas', count: data ? total : undefined },
            ...Object.entries(areaLabels).map(([value, label]) => ({
              value,
              label,
              count: data?.byArea.find((a) => a.area === value)?.count ?? 0,
            })),
          ]}
        />
      </div>
      <ErrorText error={list.error} />
      {!data && !list.error && <Skeleton rows={4} variant="cards" label="Loading recommendations…" />}
      {data && (
        <>
          <p className="small muted cc-meta">
            {data.high > 0 && (
              <>
                <strong>{data.high} high impact</strong> to do ·{' '}
              </>
            )}
            Last checked {formatDate(data.refreshedUtc)}. The list is checked again every 10 minutes when opened, and
            every night.
          </p>
          {data.items.length === 0 ? (
            <EmptyState
              icon="check"
              title={status === 'active' ? 'Nothing to do right now' : 'Nothing here'}
              text={
                status === 'active'
                  ? 'New suggestions appear as audits run, follow-ups fall due, trials need attention or jobs fail.'
                  : 'Try another status or area.'
              }
            />
          ) : (
            <ul className="cc-list">
              {data.items.map((r) => (
                <RecommendationCard key={r.id} r={r} me={me} onChanged={list.reload} />
              ))}
            </ul>
          )}
        </>
      )}
    </section>
  );
}

function RecommendationCard({ r, me, onChanged }: { r: Recommendation; me: Me; onChanged: () => void }) {
  const [mode, setMode] = useState<'schedule' | 'done' | 'reject' | null>(null);
  const [when, setWhen] = useState('');
  const [note, setNote] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const decide = mayDecide(me, r.area);
  const active = r.status === 'open' || r.status === 'approved' || r.status === 'scheduled';

  async function act(action: RecommendationAction, extra: { scheduledFor?: string; note?: string } = {}) {
    setBusy(true);
    setError(null);
    try {
      await decideRecommendation(r.id, action, extra);
      setMode(null);
      onChanged();
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  function submit(e: FormEvent) {
    e.preventDefault();
    if (mode === 'schedule') {
      if (!when) return;
      void act('schedule', { scheduledFor: new Date(when).toISOString() });
    } else if (mode) void act(mode, { note: note.trim() || undefined });
  }

  return (
    <li className={`card cc-item ${r.impact}`}>
      <div className="cc-item-head">
        <span className={`badge ${impactTone[r.impact]}`}>{impactLabel[r.impact]}</span>
        <span className="badge neutral">{areaLabels[r.area] ?? r.area}</span>
        <span className="small muted">{sourceLabels[r.source] ?? r.source}</span>
        {r.status !== 'open' && (
          <span className={`badge ${r.status === 'done' ? 'ok' : r.status === 'rejected' ? 'neutral' : 'info'}`}>
            {recommendationStatusLabels[r.status]}
            {r.status === 'scheduled' && r.scheduledForUtc && ` for ${formatDate(r.scheduledForUtc)}`}
          </span>
        )}
        {r.automationEligible && <span className="small muted">Can run automatically</span>}
      </div>
      <p className="cc-action">{r.action}</p>
      <p className="cc-reason">{r.reason}</p>
      {r.evidence && (
        <p className="cc-evidence small">
          <span className="cc-label">Evidence</span> {r.evidence}
        </p>
      )}
      <p className="small muted cc-facts">
        Cost to do: {r.cost}
        {r.requiresApproval && ' · needs approval'} · first raised {formatDate(r.createdUtc)}
        {r.decidedBy && ` · ${recommendationStatusLabels[r.status].toLowerCase()} by ${r.decidedBy}`}
      </p>
      {r.outcome && (
        <p className="small cc-outcome">
          <span className="cc-label">Outcome</span> {r.outcome}
        </p>
      )}
      <ErrorText error={error} />
      {mode ? (
        <form className="row cc-form" onSubmit={submit}>
          {mode === 'schedule' ? (
            <div className="field inline">
              <label htmlFor={`when-${r.id}`}>When</label>
              <input
                id={`when-${r.id}`}
                type="datetime-local"
                required
                value={when}
                onChange={(e) => setWhen(e.target.value)}
              />
            </div>
          ) : (
            <div className="field inline grow">
              <label htmlFor={`note-${r.id}`}>{mode === 'done' ? 'What came of it?' : 'Why not?'}</label>
              <input
                id={`note-${r.id}`}
                maxLength={1000}
                value={note}
                autoFocus
                placeholder="Optional"
                onChange={(e) => setNote(e.target.value)}
              />
            </div>
          )}
          <button type="submit" className="primary" disabled={busy}>
            {mode === 'schedule' ? 'Schedule' : mode === 'done' ? 'Mark done' : 'Reject'}
          </button>
          <button type="button" className="secondary" onClick={() => setMode(null)}>
            Cancel
          </button>
        </form>
      ) : (
        <div className="row cc-actions">
          {r.link && (
            <a className="button primary" href={r.link}>
              Open
            </a>
          )}
          {active && r.source === 'job-failure' && decide && (
            <button type="button" className="primary" disabled={busy} onClick={() => act('do')}>
              {busy ? 'Running…' : 'Run again now'}
            </button>
          )}
          {r.status === 'open' && decide && (
            <button type="button" className="secondary" disabled={busy} onClick={() => act('approve')}>
              Approve
            </button>
          )}
          {active && (
            <button type="button" className="secondary" disabled={busy} onClick={() => setMode('schedule')}>
              Schedule
            </button>
          )}
          {active && (
            <button type="button" className="secondary" disabled={busy} onClick={() => setMode('done')}>
              Mark done
            </button>
          )}
          {active && decide && (
            <button type="button" className="secondary" disabled={busy} onClick={() => setMode('reject')}>
              Reject
            </button>
          )}
          {r.status !== 'open' && (
            <button type="button" className="secondary" disabled={busy} onClick={() => act('reopen')}>
              Reopen
            </button>
          )}
        </div>
      )}
    </li>
  );
}

// ---------- Automation ----------

const stops = [
  {
    key: 'stopPublishing' as const,
    label: 'Website publishing',
    text: 'Nothing is published to the website, scheduled or by hand.',
  },
  {
    key: 'stopOutbound' as const,
    label: 'Outbound messages and calls',
    text: 'No marketing email or SMS is sent, and no AI outbound call starts.',
  },
  { key: 'stopAds' as const, label: 'Ads', text: 'Any ad automation is held.' },
];

export function AutomationTab() {
  const load = useLoad(() => getAutomation(), []);
  const data = load.data;
  if (load.error && !data) return <ErrorText error={load.error} />;
  if (!data) return <Skeleton rows={4} variant="cards" label="Loading automation…" />;
  return <AutomationScreen data={data} onSaved={(v) => load.setData(v)} onReload={load.reload} />;
}

function AutomationScreen({
  data,
  onSaved,
  onReload,
}: {
  data: AutomationView;
  onSaved: (v: AutomationView) => void;
  onReload: () => void;
}) {
  const s = data.settings;
  const manage = data.canManage;
  const anyStopped = s.stopPublishing || s.stopOutbound || s.stopAds;
  const [reason, setReason] = useState(s.stopReason ?? '');
  const [email, setEmail] = useState(s.alertEmail ?? '');
  const [busy, setBusy] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [open, setOpen] = useState<string | null>(null);

  async function save(what: string, change: Parameters<typeof updateAutomation>[0]) {
    setBusy(what);
    setError(null);
    try {
      onSaved(await updateAutomation(change));
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(null);
    }
  }

  async function runNow(job: string) {
    setBusy(job);
    setError(null);
    try {
      await runJobNow(job);
      onReload();
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(null);
    }
  }

  return (
    <section aria-labelledby="au-title" className="cc">
      <div className="gx-section-head">
        <div>
          <h2 id="au-title">Automation</h2>
          <p>How much runs on its own, an emergency stop, and the background jobs with their history.</p>
        </div>
      </div>
      <ErrorText error={error} />

      <div className={`card au-stop ${anyStopped ? 'stopped' : ''}`}>
        <h3>
          <Icon name="shield" size={18} /> Emergency stop
        </h3>
        {anyStopped ? (
          <p className="notice bad" role="status">
            <strong>Stopped</strong>
            {s.stoppedBy && ` by ${s.stoppedBy}`}
            {s.stoppedUtc && ` on ${formatDate(s.stoppedUtc)}`}
            {s.stopReason && `: “${s.stopReason}”`}
          </p>
        ) : (
          <p className="muted">Everything is running. Stop any of these at once if something goes wrong.</p>
        )}
        <ul className="au-stops">
          {stops.map((x) => {
            const on = s[x.key];
            return (
              <li key={x.key}>
                <span>
                  <strong>{x.label}</strong>
                  <span className="small muted"> {x.text}</span>
                  {x.key === 'stopAds' && <span className="small muted"> {data.adsNote}</span>}
                </span>
                <span className={`badge ${on ? 'bad' : 'ok'}`}>{on ? 'Stopped' : 'Running'}</span>
                {manage &&
                  (on ? (
                    <button
                      type="button"
                      className="secondary"
                      disabled={busy !== null}
                      onClick={() => save(x.key, { [x.key]: false })}
                    >
                      Resume
                    </button>
                  ) : (
                    <ConfirmButton
                      label="Stop"
                      className="danger"
                      tone="bad"
                      question={`Stop ${x.label.toLowerCase()} now?`}
                      confirmLabel="Stop now"
                      disabled={busy !== null}
                      onConfirm={() => save(x.key, { [x.key]: true, stopReason: reason.trim() || null })}
                    />
                  ))}
              </li>
            );
          })}
        </ul>
        {manage && (
          <div className="field">
            <label htmlFor="au-reason">Reason (shown to everyone while stopped)</label>
            <div className="row">
              <input
                id="au-reason"
                maxLength={300}
                value={reason}
                onChange={(e) => setReason(e.target.value)}
                placeholder="For example: checking a wrong price in the last email"
              />
              {anyStopped && (
                <button
                  type="button"
                  className="secondary"
                  disabled={busy !== null || reason.trim() === (s.stopReason ?? '')}
                  onClick={() => save('reason', { stopReason: reason.trim() })}
                >
                  Update reason
                </button>
              )}
            </div>
          </div>
        )}
      </div>

      <div className="card">
        <h3>How much runs on its own</h3>
        <ul className="au-modes">
          {data.activities.map((a) => (
            <li key={a.key}>
              <div>
                <label htmlFor={`mode-${a.key}`}>
                  <strong>{a.label}</strong>
                </label>
                <p className="small muted">{a.explain}</p>
              </div>
              <select
                id={`mode-${a.key}`}
                value={a.mode}
                disabled={!manage || busy !== null}
                onChange={(e) => save(a.key, { [modeField[a.key]]: e.target.value as AutomationMode })}
              >
                {(Object.keys(modeLabels) as AutomationMode[]).map((m) => (
                  <option key={m} value={m}>
                    {modeLabels[m]}
                  </option>
                ))}
              </select>
            </li>
          ))}
        </ul>
        {s.updatedBy && (
          <p className="small muted">
            Last changed by {s.updatedBy}, {formatDate(s.updatedUtc)}.
          </p>
        )}
      </div>

      <WeeklyReportCard />

      <div className="card">
        <h3>Background jobs</h3>
        <form
          className="row au-email"
          onSubmit={(e) => {
            e.preventDefault();
            void save('email', { alertEmail: email.trim() });
          }}
        >
          <div className="field inline grow">
            <label htmlFor="au-email">Email failures and usage alerts to</label>
            <input
              id="au-email"
              type="email"
              maxLength={254}
              value={email}
              disabled={!manage}
              placeholder="someone@kavanii.com.au"
              onChange={(e) => setEmail(e.target.value)}
            />
          </div>
          {manage && (
            <button
              type="submit"
              className="secondary"
              disabled={busy !== null || email.trim() === (s.alertEmail ?? '')}
            >
              Save
            </button>
          )}
        </form>
        <table className="responsive au-jobs">
          <thead>
            <tr>
              <th scope="col">Job</th>
              <th scope="col">Last run</th>
              <th scope="col">Last success</th>
              <th scope="col">Failures (30 days)</th>
              <th scope="col">
                <span className="visually-hidden">Actions</span>
              </th>
            </tr>
          </thead>
          <tbody>
            {data.jobs.map((j) => (
              <JobRows
                key={j.job}
                j={j}
                open={open === j.job}
                onToggle={() => setOpen(open === j.job ? null : j.job)}
                manage={manage}
                busy={busy === j.job}
                disabled={busy !== null}
                onRun={() => runNow(j.job)}
              />
            ))}
          </tbody>
        </table>
        <p className="small muted">
          Scheduled runs that fail are retried once; if they still fail, the alert address is emailed and the failure
          appears in What to do next.
        </p>
      </div>
    </section>
  );
}

function JobRows({
  j,
  open,
  onToggle,
  manage,
  busy,
  disabled,
  onRun,
}: {
  j: AutomationView['jobs'][number];
  open: boolean;
  onToggle: () => void;
  manage: boolean;
  busy: boolean;
  disabled: boolean;
  onRun: () => void;
}) {
  const last = j.lastRun;
  return (
    <>
      <tr>
        <th scope="row" data-label="Job">
          {j.label}
        </th>
        <td data-label="Last run">
          {last ? (
            <>
              <span className={`badge ${last.status === 'ok' ? 'ok' : last.status === 'failed' ? 'bad' : 'info'}`}>
                {last.status === 'ok' ? 'Succeeded' : last.status === 'failed' ? 'Failed' : 'Running'}
              </span>{' '}
              {formatDate(last.startedUtc)}
              {last.status === 'failed' && last.error && <span className="small au-error"> {last.error}</span>}
            </>
          ) : (
            <span className="muted">Not run in 30 days</span>
          )}
        </td>
        <td data-label="Last success">{j.lastSuccessUtc ? formatDate(j.lastSuccessUtc) : '—'}</td>
        <td data-label="Failures (30 days)">
          {j.failuresLast30Days > 0 ? (
            <span className="badge warn">{j.failuresLast30Days}</span>
          ) : (
            <span className="muted">0</span>
          )}
        </td>
        <td className="actions">
          {j.runs.length > 0 && (
            <button type="button" className="secondary" aria-expanded={open} onClick={onToggle}>
              {open ? 'Hide runs' : 'Runs'}
            </button>
          )}
          {manage && (
            <button type="button" className="secondary" disabled={disabled} onClick={onRun}>
              {busy ? 'Running…' : 'Run now'}
            </button>
          )}
        </td>
      </tr>
      {open && (
        <tr className="au-runs">
          <td colSpan={5}>
            <ul>
              {j.runs.map((r) => (
                <li key={r.id}>
                  <span className={`badge ${r.status === 'ok' ? 'ok' : r.status === 'failed' ? 'bad' : 'info'}`}>
                    {r.status === 'ok' ? 'OK' : r.status === 'failed' ? 'Failed' : 'Running'}
                  </span>{' '}
                  {formatDate(r.startedUtc)} · {r.trigger === 'staff' ? `by ${r.startedBy ?? 'staff'}` : 'scheduled'}
                  {r.attempt > 1 && ` · attempt ${r.attempt}`}
                  {r.alertSent && ' · alert emailed'}
                  {(r.summary || r.error) && <span className="small muted"> — {r.error ?? r.summary}</span>}
                </li>
              ))}
            </ul>
          </td>
        </tr>
      )}
    </>
  );
}

// ---------- Usage and cost ----------

const aud = new Intl.NumberFormat('en-AU', { style: 'currency', currency: 'AUD' });
const num = new Intl.NumberFormat('en-AU');

export function UsageTab() {
  const load = useLoad(() => getUsage(), []);
  const data = load.data;
  if (load.error && !data) return <ErrorText error={load.error} />;
  if (!data) return <Skeleton rows={4} variant="table" label="Loading usage…" />;
  return <UsageScreen data={data} onSaved={load.reload} />;
}

const priceFields: { key: keyof UsageSettings; label: string; hint: string }[] = [
  { key: 'aiInputPerMillion', label: 'AI input, per million tokens', hint: 'From your AI provider invoice.' },
  { key: 'aiOutputPerMillion', label: 'AI output, per million tokens', hint: 'Usually higher than input.' },
  { key: 'imagePrice', label: 'AI image, each', hint: '' },
  { key: 'smsPerSegment', label: 'SMS, per part', hint: 'From your SMS provider.' },
  { key: 'emailPerThousand', label: 'Email, per thousand', hint: '' },
];
const capFields: { key: keyof UsageSettings; label: string }[] = [
  { key: 'aiCap', label: 'AI text' },
  { key: 'imagesCap', label: 'AI images' },
  { key: 'smsCap', label: 'SMS (sends stop at the cap)' },
  { key: 'emailCap', label: 'Email (sends stop at the cap)' },
];

function UsageScreen({ data, onSaved }: { data: UsageView; onSaved: () => void }) {
  const [form, setForm] = useState<Record<string, string>>(() =>
    Object.fromEntries(Object.entries(data.settings).map(([k, v]) => [k, v == null ? '' : String(v)])),
  );
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [saved, setSaved] = useState(false);
  const month = new Date(data.monthStartUtc).toLocaleDateString('en-AU', { month: 'long', year: 'numeric' });

  async function save(e: FormEvent) {
    e.preventDefault();
    const n = (k: string) => (form[k]?.trim() ? Number(form[k]) : null);
    const settings: UsageSettings = {
      aiInputPerMillion: n('aiInputPerMillion'),
      aiOutputPerMillion: n('aiOutputPerMillion'),
      imagePrice: n('imagePrice'),
      smsPerSegment: n('smsPerSegment'),
      emailPerThousand: n('emailPerThousand'),
      aiCap: n('aiCap'),
      imagesCap: n('imagesCap'),
      smsCap: n('smsCap'),
      emailCap: n('emailCap'),
      alertPercent: n('alertPercent') ?? 80,
    };
    if (Object.values(settings).some((v) => v != null && Number.isNaN(v))) {
      setError('Prices and caps must be numbers.');
      return;
    }
    setBusy(true);
    setError(null);
    setSaved(false);
    try {
      await updateUsage(settings);
      setSaved(true);
      onSaved();
    } catch (err) {
      setError(errorMessage(err));
    } finally {
      setBusy(false);
    }
  }

  return (
    <section aria-labelledby="us-title" className="cc">
      <div className="gx-section-head">
        <div>
          <h2 id="us-title">Usage and cost, {month}</h2>
          <p>{data.note}</p>
        </div>
      </div>
      <div className="card">
        <table className="responsive us-table">
          <thead>
            <tr>
              <th scope="col">What</th>
              <th scope="col">Used this month</th>
              <th scope="col">Estimated cost</th>
              <th scope="col">Monthly cap</th>
            </tr>
          </thead>
          <tbody>
            {data.lines.map((l) => (
              <tr key={l.category}>
                <th scope="row" data-label="What">
                  {l.label}
                  <span className="small muted us-basis">{l.basis}</span>
                </th>
                <td data-label="Used this month">
                  {num.format(l.quantity)}
                  {l.quantity2 != null && ` / ${num.format(l.quantity2)}`} {l.units}
                </td>
                <td data-label="Estimated cost">
                  {l.cost != null ? aud.format(l.cost) : <span className="muted">No price set</span>}
                </td>
                <td data-label="Monthly cap">
                  {l.cap != null ? (
                    <span className="us-cap">
                      <span>
                        {aud.format(l.cap)}
                        {l.capPercent != null && (
                          <span className={l.capPercent >= 100 ? 'us-over' : ''}> · {l.capPercent}% used</span>
                        )}
                      </span>
                      {l.capPercent != null && (
                        <span
                          className={`us-track ${l.capPercent >= 100 ? 'over' : l.capPercent >= data.settings.alertPercent ? 'near' : ''}`}
                          aria-hidden="true"
                        >
                          <span style={{ width: `${Math.min(100, Math.max(2, l.capPercent))}%` }} />
                        </span>
                      )}
                    </span>
                  ) : (
                    <span className="muted">No cap</span>
                  )}
                </td>
              </tr>
            ))}
          </tbody>
          {data.total != null && (
            <tfoot>
              <tr>
                <th scope="row">Total (priced items)</th>
                <td />
                <td>
                  <strong>{aud.format(data.total)}</strong>
                </td>
                <td />
              </tr>
            </tfoot>
          )}
        </table>
        {data.unpriced.length > 0 && (
          <p className="small muted">
            No estimate yet for {data.unpriced.join(', ')}: add a unit price below. Without a price nothing is guessed.
          </p>
        )}
        {data.aiTokenBudget != null && (
          <p className="small muted">
            AI also has a hard monthly limit of {num.format(data.aiTokenBudget)} tokens per purpose (set by an
            administrator).
          </p>
        )}
      </div>

      <form className="card us-form" onSubmit={save}>
        <h3>Prices and caps (AUD, excluding GST)</h3>
        <fieldset disabled={!data.canManage || busy}>
          <legend className="small muted">Unit prices</legend>
          <div className="us-grid">
            {priceFields.map((f) => (
              <div className="field" key={f.key}>
                <label htmlFor={`us-${f.key}`}>{f.label}</label>
                <input
                  id={`us-${f.key}`}
                  inputMode="decimal"
                  value={form[f.key] ?? ''}
                  placeholder="Not set"
                  onChange={(e) => setForm({ ...form, [f.key]: e.target.value })}
                />
                {f.hint && <span className="small muted">{f.hint}</span>}
              </div>
            ))}
          </div>
        </fieldset>
        <fieldset disabled={!data.canManage || busy}>
          <legend className="small muted">Monthly caps</legend>
          <div className="us-grid">
            {capFields.map((f) => (
              <div className="field" key={f.key}>
                <label htmlFor={`us-${f.key}`}>{f.label}</label>
                <input
                  id={`us-${f.key}`}
                  inputMode="decimal"
                  value={form[f.key] ?? ''}
                  placeholder="No cap"
                  onChange={(e) => setForm({ ...form, [f.key]: e.target.value })}
                />
              </div>
            ))}
            <div className="field">
              <label htmlFor="us-alertPercent">Alert at (% of a cap)</label>
              <input
                id="us-alertPercent"
                inputMode="numeric"
                value={form.alertPercent ?? ''}
                onChange={(e) => setForm({ ...form, alertPercent: e.target.value })}
              />
            </div>
          </div>
        </fieldset>
        <ErrorText error={error} />
        {saved && (
          <p className="notice ok" role="status">
            Saved.
          </p>
        )}
        {data.canManage ? (
          <button type="submit" className="primary" disabled={busy}>
            Save prices and caps
          </button>
        ) : (
          <p className="small muted">Only Marketing managers can change prices and caps.</p>
        )}
        {data.settings.updatedBy && (
          <p className="small muted">
            Last changed by {data.settings.updatedBy}, {formatDate(data.settings.updatedUtc)}.
          </p>
        )}
      </form>
    </section>
  );
}
