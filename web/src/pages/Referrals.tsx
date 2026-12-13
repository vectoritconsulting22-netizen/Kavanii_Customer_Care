import { useCallback, useEffect, useMemo, useState, type FormEvent } from 'react';
import { can, errorMessage, formatDay, formatMoney, P, parseDollars, type Me } from '../api';
import { EmptyState, PageHeader, SearchBox, Skeleton, useDebounced } from './coreUi';
import {
  approveReferral,
  getReferralOverview,
  getReferrals,
  getReferralSettings,
  rejectReferral,
  reverseReward,
  runReferrals,
  saveReferralSettings,
  referralStatusLabels,
  referralStatusOrder,
  referralStatusTone,
  rewardStatusTone,
  type Funnel,
  type Referral,
  type ReferralList,
  type ReferralOverview,
  type ReferralSettingsView,
  type ReferralStatus,
} from './referralsApi';
import './referrals.css';

type Tab = 'overview' | 'all' | 'settings';

const tabs: { id: Tab; label: string; href: string }[] = [
  { id: 'overview', label: 'Overview', href: '#/referrals' },
  { id: 'all', label: 'All referrals', href: '#/referrals/all' },
  { id: 'settings', label: 'Settings', href: '#/referrals/settings' },
];

function tabOf(subPath: string): Tab {
  const first = subPath.split('?')[0].split('/')[0];
  return first === 'all' || first === 'settings' ? first : 'overview';
}

/** "A$100 each side" or "A$100 to the referrer, A$50 welcome". */
function offerText(referrerCents: number, referredCents: number): string {
  return referrerCents === referredCents
    ? `Give ${formatMoney(referredCents)}, get ${formatMoney(referrerCents)}`
    : `${formatMoney(referredCents)} welcome discount, ${formatMoney(referrerCents)} to the referrer`;
}

/** Growth → Referrals (#/referrals): the practice referral program. */
export function ReferralsPage({ me, subPath }: { me: Me; subPath: string }) {
  const tab = tabOf(subPath);
  const canEdit = can(me, P.referralsEdit);
  const [busy, setBusy] = useState(false);
  const [message, setMessage] = useState<{ text: string; ok: boolean } | null>(null);
  const [reload, setReload] = useState(0);

  async function checkNow() {
    setBusy(true);
    setMessage(null);
    try {
      const r = await runReferrals();
      setMessage({
        ok: true,
        text:
          r.checked === 0
            ? 'No open referrals to check.'
            : `${r.checked} open referral${r.checked === 1 ? '' : 's'} checked: ${r.moved} moved on, ${r.rewarded} rewarded, ${r.needsReview} need review, ${r.lapsed} lapsed.`,
      });
      setReload((n) => n + 1);
    } catch (e) {
      setMessage({ ok: false, text: errorMessage(e) });
    } finally {
      setBusy(false);
    }
  }

  return (
    <div className="rf-page">
      <PageHeader
        title="Referrals"
        sub="Practices that recommend Kavanii to other practices. Both sides get money off; the referrer once the new practice has paid and stayed."
        actions={
          canEdit && (
            <button type="button" className="secondary" disabled={busy} onClick={checkNow}>
              {busy ? 'Checking…' : 'Check now'}
            </button>
          )
        }
      />
      <nav className="rf-tabs" aria-label="Referrals">
        {tabs.map((t) => (
          <a key={t.id} href={t.href} aria-current={tab === t.id ? 'page' : undefined}>
            {t.label}
          </a>
        ))}
      </nav>
      {message && (
        <p className={message.ok ? 'rf-msg ok' : 'rf-msg bad'} role="status">
          {message.text}
        </p>
      )}
      {tab === 'overview' && <OverviewTab key={reload} />}
      {tab === 'all' && <AllTab key={reload} canEdit={canEdit} initialStatus={new URLSearchParams(subPath.split('?')[1] ?? '').get('status')} />}
      {tab === 'settings' && <SettingsTab />}
    </div>
  );
}

// ---------- Overview ----------

function OverviewTab() {
  const [data, setData] = useState<ReferralOverview | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [period, setPeriod] = useState<'allTime' | 'thisMonth'>('allTime');

  useEffect(() => {
    getReferralOverview()
      .then(setData)
      .catch((e) => setError(errorMessage(e)));
  }, []);

  if (error)
    return (
      <p className="error" role="alert">
        {error}
      </p>
    );
  if (!data)
    return (
      <div className="rf-tiles">
        {Array.from({ length: 4 }, (_, i) => (
          <div key={i} className="card rf-tile">
            <Skeleton lines={2} label={i === 0 ? 'Loading referrals…' : ''} />
          </div>
        ))}
      </div>
    );

  const s = data.settings;
  const funnel = data[period];
  return (
    <>
      <p className="rf-program">
        <span className={s.enabled ? 'badge ok' : 'badge neutral'}>{s.enabled ? 'Program on' : 'Program off'}</span>
        <span>
          {offerText(s.referrerRewardCents, s.referredRewardCents)}. The referrer's reward comes {s.daysToWait} days after the new
          practice's first payment, up to {s.yearlyCap} a year.
        </span>
      </p>
      <div className="rf-tiles">
        <div className="card rf-tile">
          <span className="rf-tile-label">Practices referred</span>
          <strong className="rf-tile-value">{data.allTime.referred}</strong>
          <span className="rf-tile-note">{data.thisMonth.referred} this month</span>
        </div>
        <div className="card rf-tile">
          <span className="rf-tile-label">Monthly revenue from referred practices</span>
          <strong className="rf-tile-value">{formatMoney(data.referredMrrCents)}</strong>
          <span className="rf-tile-note">
            {data.payingReferred} paying now, ex GST
          </span>
        </div>
        <div className="card rf-tile">
          <span className="rf-tile-label">Rewards given</span>
          <strong className="rf-tile-value">{formatMoney(data.rewardCostCents)}</strong>
          <span className="rf-tile-note">
            {formatMoney(data.welcomeCostCents)} welcome, {formatMoney(data.referrerCostCents)} to referrers, ex GST
          </span>
        </div>
        <a className={`card rf-tile link${data.needsReview > 0 ? ' warn' : ''}`} href="#/referrals/all?status=needs_review">
          <span className="rf-tile-label">Needs review</span>
          <strong className="rf-tile-value">{data.needsReview}</strong>
          <span className="rf-tile-note">{data.needsReview > 0 ? 'Checks raised. Open the list to decide.' : 'Nothing waiting'}</span>
        </a>
      </div>

      <div className="rf-grid">
        <section className="card" aria-labelledby="rf-funnel-h">
          <div className="rf-card-head">
            <h2 id="rf-funnel-h">Funnel</h2>
            <div className="core-chips" role="group" aria-label="Period">
              <button type="button" className="core-chip" aria-pressed={period === 'allTime'} onClick={() => setPeriod('allTime')}>
                All time
              </button>
              <button type="button" className="core-chip" aria-pressed={period === 'thisMonth'} onClick={() => setPeriod('thisMonth')}>
                This month
              </button>
            </div>
          </div>
          <FunnelBars funnel={funnel} />
        </section>

        <section className="card" aria-labelledby="rf-top-h">
          <h2 id="rf-top-h">Top referrers</h2>
          {data.topReferrers.length === 0 ? (
            <p className="muted">
              No referrals yet. Paying practices find their link in Kavanii under Settings, Subscription, or staff can copy it from the
              practice's Customer page.
            </p>
          ) : (
            <table className="responsive rf-table">
              <thead>
                <tr>
                  <th scope="col">Practice</th>
                  <th scope="col">Referred</th>
                  <th scope="col">Paying</th>
                  <th scope="col">Their MRR</th>
                  <th scope="col">Earned</th>
                </tr>
              </thead>
              <tbody>
                {data.topReferrers.map((t) => (
                  <tr key={t.accountId}>
                    <td data-label="Practice">
                      <a href={`#/customers/${t.accountId}`}>{t.practiceName}</a>
                    </td>
                    <td data-label="Referred">{t.referred}</td>
                    <td data-label="Paying">{t.paying}</td>
                    <td data-label="Their MRR">{formatMoney(t.mrrCents)}</td>
                    <td data-label="Earned">{formatMoney(t.earnedCents)}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          )}
        </section>
      </div>
    </>
  );
}

function FunnelBars({ funnel }: { funnel: Funnel }) {
  const steps: { label: string; value: number; note: string }[] = [
    { label: 'Referred', value: funnel.referred, note: 'Joined with a code' },
    { label: 'Trial', value: funnel.trial, note: 'Started a trial' },
    { label: 'Paying', value: funnel.paying, note: 'Paid a first invoice' },
    { label: 'Rewarded', value: funnel.rewarded, note: 'Referrer rewarded' },
  ];
  const top = Math.max(1, funnel.referred);
  return (
    <ol className="rf-funnel">
      {steps.map((st, i) => {
        const pct = Math.round((st.value / top) * 100);
        return (
          <li key={st.label}>
            <span className="rf-funnel-label">
              {st.label}
              <span className="muted small"> {st.note}</span>
            </span>
            <span className="rf-funnel-track" aria-hidden="true">
              <span className="rf-funnel-bar" style={{ width: `${funnel.referred === 0 ? 0 : Math.max(pct, st.value > 0 ? 3 : 0)}%` }} />
            </span>
            <span className="rf-funnel-value">
              {st.value}
              {i > 0 && funnel.referred > 0 && <span className="muted small"> {pct}%</span>}
            </span>
          </li>
        );
      })}
    </ol>
  );
}

// ---------- All referrals ----------

function AllTab({ canEdit, initialStatus }: { canEdit: boolean; initialStatus: string | null }) {
  const [status, setStatus] = useState<ReferralStatus | ''>(
    initialStatus && initialStatus in referralStatusLabels ? (initialStatus as ReferralStatus) : '',
  );
  const [q, setQ] = useState('');
  const [month, setMonth] = useState('');
  const search = useDebounced(q);
  const [data, setData] = useState<ReferralList | null>(null);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);
  const [message, setMessage] = useState<{ text: string; ok: boolean } | null>(null);

  const load = useCallback(() => {
    setLoading(true);
    getReferrals({ status, q: search, month })
      .then((d) => {
        setData(d);
        setError(null);
      })
      .catch((e) => setError(errorMessage(e)))
      .finally(() => setLoading(false));
  }, [status, search, month]);

  useEffect(load, [load]);

  const months = useMemo(() => {
    const list: { value: string; label: string }[] = [];
    const now = new Date();
    for (let i = 0; i < 12; i++) {
      const d = new Date(now.getFullYear(), now.getMonth() - i, 1);
      list.push({
        value: `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}`,
        label: d.toLocaleDateString('en-AU', { month: 'long', year: 'numeric' }),
      });
    }
    return list;
  }, []);

  function changed(text: string, ok = true) {
    setMessage({ text, ok });
    load();
  }

  return (
    <section className="card rf-list-card" aria-labelledby="rf-all-h">
      <div className="rf-card-head">
        <h2 id="rf-all-h">All referrals</h2>
        <span className="muted small" aria-live="polite">
          {loading ? 'Loading…' : data ? `${data.items.length} shown` : ''}
        </span>
      </div>
      <div className="rf-filterbar">
        <div className="core-chips" role="group" aria-label="Status">
          <button type="button" className="core-chip" aria-pressed={status === ''} onClick={() => setStatus('')}>
            Everyone
            <span className="core-chip-count">{data?.total ?? 0}</span>
          </button>
          {referralStatusOrder.map((s) => (
            <button key={s} type="button" className="core-chip" aria-pressed={status === s} onClick={() => setStatus(s)}>
              {referralStatusLabels[s]}
              <span className="core-chip-count">{data?.counts[s] ?? 0}</span>
            </button>
          ))}
        </div>
        <div className="rf-filterbar-row">
          <SearchBox id="rf-search" label="Filter referrals" placeholder="Practice or code" value={q} onChange={setQ} />
          <label className="rf-select">
            <span>Month joined</span>
            <select value={month} onChange={(e) => setMonth(e.target.value)}>
              <option value="">Any month</option>
              {months.map((m) => (
                <option key={m.value} value={m.value}>
                  {m.label}
                </option>
              ))}
            </select>
          </label>
        </div>
      </div>
      {message && (
        <p className={message.ok ? 'rf-msg ok' : 'rf-msg bad'} role="status">
          {message.text}
        </p>
      )}
      {error && (
        <p className="error" role="alert">
          {error}
        </p>
      )}
      {data && data.items.length === 0 && (
        <EmptyState icon="gift" title={q || status || month ? 'No referrals match' : 'No referrals yet'}>
          <p>
            {q || status || month
              ? 'Try another filter.'
              : 'A practice joins with a referral link from the website or Kavanii. To link one by hand, open the practice that was referred in Customers and use its Referrals card.'}
          </p>
        </EmptyState>
      )}
      {data && data.items.length > 0 && (
        <ul className={`rf-list${loading ? ' rf-stale' : ''}`}>
          {data.items.map((r) => (
            <ReferralRow key={r.id} referral={r} canEdit={canEdit && data.canEdit} onChanged={changed} />
          ))}
        </ul>
      )}
    </section>
  );
}

function ReferralRow({ referral: r, canEdit, onChanged }: { referral: Referral; canEdit: boolean; onChanged: (text: string, ok?: boolean) => void }) {
  const [open, setOpen] = useState(false);
  const [reason, setReason] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const isOpen = ['signed_up', 'trial', 'waiting', 'needs_review'].includes(r.status);
  const canApprove = isOpen && (r.status === 'needs_review' || (r.flags.length > 0 && !r.reviewApproved));
  const reversible = r.rewards.filter((x) => x.status === 'pending' || x.status === 'ready' || x.status === 'applied');

  async function act(work: () => Promise<{ message: string }>) {
    setBusy(true);
    setError(null);
    try {
      const res = await work();
      setReason('');
      setOpen(false);
      onChanged(res.message);
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  const needReason = () => {
    if (reason.trim()) return true;
    setError('Give a reason. It is kept with the referral and in the audit log.');
    return false;
  };

  return (
    <li className={`rf-row${r.status === 'needs_review' ? ' rf-attn' : ''}`}>
      <div className="rf-row-main">
        <div className="rf-who">
          <a href={`#/customers/${r.referredAccountId}`} className="rf-name">
            {r.referredName}
          </a>
          <span className="muted small">
            referred by <a href={`#/customers/${r.referrerAccountId}`}>{r.referrerName}</a> · <code>{r.code}</code> · {r.sourceLabel}
          </span>
        </div>
        <div className="rf-state">
          <span className={`badge ${referralStatusTone[r.status]}`}>{r.statusLabel}</span>
          {r.status === 'waiting' && r.daysToReward != null && (
            <span className="muted small">{r.daysToReward === 0 ? 'Reward due today' : `Reward in ${r.daysToReward} day${r.daysToReward === 1 ? '' : 's'}`}</span>
          )}
          {r.statusReason && <span className="muted small">{r.statusReason}</span>}
        </div>
        <dl className="rf-dates">
          <div>
            <dt>Joined</dt>
            <dd>{formatDay(r.createdUtc)}</dd>
          </div>
          <div>
            <dt>First paid</dt>
            <dd>{formatDay(r.firstPaidUtc, 'Not yet')}</dd>
          </div>
        </dl>
        <div className="rf-rewards">
          {r.rewards.length === 0 && <span className="muted small">No rewards yet</span>}
          {r.rewards.map((x) => (
            <span key={x.id} className="rf-reward">
              <span className="small">
                {x.sideLabel} {formatMoney(x.amountCents)}
              </span>
              <span className={`badge ${rewardStatusTone[x.status]}`}>{x.statusLabel}</span>
            </span>
          ))}
        </div>
        {canEdit && (isOpen || reversible.length > 0) && (
          <button type="button" className="secondary rf-act" aria-expanded={open} onClick={() => setOpen((o) => !o)}>
            {r.status === 'needs_review' ? 'Review' : 'Actions'}
          </button>
        )}
      </div>
      {r.flags.length > 0 && (
        <ul className="rf-flags" aria-label="Checks raised">
          {r.flags.map((f) => (
            <li key={f.key} className={r.reviewApproved ? 'cleared' : undefined}>
              {f.label}
              {r.reviewApproved && ' (approved)'}
            </li>
          ))}
        </ul>
      )}
      {r.reviewedByName && (
        <p className="muted small rf-review">
          {r.status === 'rejected' ? 'Rejected' : 'Reviewed'} by {r.reviewedByName}
          {r.reviewedUtc ? ` on ${formatDay(r.reviewedUtc)}` : ''}
          {r.reviewNote ? `: ${r.reviewNote}` : ''}
        </p>
      )}
      {open && (
        <div className="rf-panel">
          <label className="field">
            <span>Reason or note</span>
            <textarea rows={2} maxLength={500} value={reason} onChange={(e) => setReason(e.target.value)} />
          </label>
          {error && (
            <p className="error" role="alert">
              {error}
            </p>
          )}
          <div className="row">
            {canApprove && (
              <button type="button" className="primary" disabled={busy} onClick={() => act(() => approveReferral(r.id, reason.trim() || undefined))}>
                Approve, let it go ahead
              </button>
            )}
            {isOpen && (
              <button type="button" className="danger" disabled={busy} onClick={() => needReason() && act(() => rejectReferral(r.id, reason.trim()))}>
                Reject
              </button>
            )}
            {reversible.map((x) => (
              <button key={x.id} type="button" className="secondary" disabled={busy} onClick={() => needReason() && act(() => reverseReward(x.id, reason.trim()))}>
                Reverse {x.sideLabel.toLowerCase()}
              </button>
            ))}
            <button type="button" className="secondary" onClick={() => setOpen(false)}>
              Cancel
            </button>
          </div>
          <p className="muted small">
            Approving clears the checks: the referrer's reward follows once the new practice has qualified. Rejecting stops the
            referrer's reward. A reward over the approval limit also needs a second person under Subscriptions &amp; billing, Money.
          </p>
        </div>
      )}
    </li>
  );
}

// ---------- Settings ----------

function SettingsTab() {
  const [data, setData] = useState<ReferralSettingsView | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [form, setForm] = useState({ enabled: true, referrer: '', referred: '', days: '', cap: '', link: '' });
  const [busy, setBusy] = useState(false);
  const [message, setMessage] = useState<{ text: string; ok: boolean } | null>(null);

  const fill = (d: ReferralSettingsView) => {
    setData(d);
    setForm({
      enabled: d.enabled,
      referrer: (d.referrerRewardCents / 100).toFixed(2),
      referred: (d.referredRewardCents / 100).toFixed(2),
      days: String(d.daysToWait),
      cap: String(d.yearlyCap),
      link: d.linkBase,
    });
  };

  useEffect(() => {
    getReferralSettings()
      .then(fill)
      .catch((e) => setError(errorMessage(e)));
  }, []);

  async function save(event: FormEvent) {
    event.preventDefault();
    setMessage(null);
    const referrer = parseDollars(form.referrer);
    const referred = parseDollars(form.referred);
    const days = Number.parseInt(form.days, 10);
    const cap = Number.parseInt(form.cap, 10);
    if (referrer == null || referred == null) return setMessage({ ok: false, text: 'Enter each reward as a dollar amount, for example 100.' });
    if (!Number.isFinite(days) || !Number.isFinite(cap)) return setMessage({ ok: false, text: 'Enter whole numbers for the days and the cap.' });
    setBusy(true);
    try {
      const res = await saveReferralSettings({
        enabled: form.enabled,
        referrerRewardCents: referrer,
        referredRewardCents: referred,
        daysToWait: days,
        yearlyCap: cap,
        linkBase: form.link.trim(),
      });
      setMessage({ ok: true, text: res.message });
      fill(await getReferralSettings());
    } catch (e) {
      setMessage({ ok: false, text: errorMessage(e) });
    } finally {
      setBusy(false);
    }
  }

  if (error)
    return (
      <p className="error" role="alert">
        {error}
      </p>
    );
  if (!data) return <Skeleton lines={5} label="Loading settings…" />;
  const ro = !data.canEdit;
  return (
    <form className="card rf-settings" onSubmit={save} aria-labelledby="rf-settings-h">
      <h2 id="rf-settings-h">Program settings</h2>
      {ro && <p className="muted">Only the Platform owner can change these.</p>}
      <label className="field checkbox">
        <input type="checkbox" checked={form.enabled} disabled={ro} onChange={(e) => setForm({ ...form, enabled: e.target.checked })} />
        <span>Program on: practices can join with a referral code</span>
      </label>
      <div className="rf-settings-grid">
        <label className="field">
          <span>Welcome discount for the new practice ($, before GST)</span>
          <input inputMode="decimal" value={form.referred} disabled={ro} onChange={(e) => setForm({ ...form, referred: e.target.value })} />
        </label>
        <label className="field">
          <span>Reward for the referrer ($, before GST)</span>
          <input inputMode="decimal" value={form.referrer} disabled={ro} onChange={(e) => setForm({ ...form, referrer: e.target.value })} />
        </label>
        <label className="field">
          <span>Days after the first payment before the referrer's reward</span>
          <input inputMode="numeric" value={form.days} disabled={ro} onChange={(e) => setForm({ ...form, days: e.target.value })} />
        </label>
        <label className="field">
          <span>Most rewarded referrals per practice in a year</span>
          <input inputMode="numeric" value={form.cap} disabled={ro} onChange={(e) => setForm({ ...form, cap: e.target.value })} />
        </label>
      </div>
      <label className="field">
        <span>Referral link (the code is added to the end)</span>
        <input value={form.link} disabled={ro} onChange={(e) => setForm({ ...form, link: e.target.value })} />
      </label>
      <p className="muted small">
        Each reward is a one-off discount on one invoice, taken off before GST. A reward worth more than{' '}
        {formatMoney(data.approvalThresholdCents)} including GST waits for a second person to approve it, like refunds and credits.
        Rewards already made keep their amounts.
      </p>
      {message && (
        <p className={message.ok ? 'rf-msg ok' : 'rf-msg bad'} role="status">
          {message.text}
        </p>
      )}
      {!ro && (
        <div className="row">
          <button type="submit" className="primary" disabled={busy}>
            {busy ? 'Saving…' : 'Save settings'}
          </button>
        </div>
      )}
    </form>
  );
}
