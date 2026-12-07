import { useEffect, useState, type FormEvent } from 'react';
import { api, can, errorMessage, formatDate, formatDay, formatMoney, P, type AccountDetail, type Me } from '../api';
import { canActOnBilling } from './Billing';
import { EmptyState, SkeletonRows } from './coreUi';

// ---------- Types (Billing/UsageCredits.cs, UsageStaffEndpoints.cs) ----------

export type CreditTotals = {
  used: number;
  purchased: number;
  autoTopUp: number;
  promotion: number;
  adjustment: number;
  refunded: number;
  closingBalance: number | null;
};

export type UsageTotals = {
  from: string;
  to: string;
  daysWithData: number;
  smsSent: number;
  phoneMinutes: number;
  videoMinutes: number;
  sms: CreditTotals;
  ai: CreditTotals;
  aiByFeature: { notes: number; dictation: number; receptionist: number; telehealthVideo: number; copilot: number; other: number };
  money: { purchases: number; subtotalCents: number; gstCents: number; totalCents: number; refundedCents: number };
};

export type UsagePull = { atUtc: string; ok: boolean; from: string; to: string; practices: number; rows: number; error: string | null };

export type CreditNotice = {
  id: number;
  creditType: 'sms' | 'ai';
  threshold: number;
  status: 'sent' | 'partly_sent' | 'failed' | 'covered' | 'gave_up';
  balance: number;
  cycleStartBalance: number;
  attempts: number;
  deliverySummary: string | null;
  lastError: string | null;
  createdUtc: string;
  sentUtc: string | null;
};

export type AccountUsage = {
  thisMonth: UsageTotals;
  lastMonth: UsageTotals;
  smsBalance: number | null;
  aiBalance: number | null;
  balanceDate: string | null;
  notices: CreditNotice[];
  lastPull: UsagePull | null;
};

export type UnitCostKey = { key: string; label: string; unit: string };

export type UnitCost = {
  id: number;
  key: string;
  label: string;
  unit: string;
  value: number;
  effectiveFrom: string;
  note: string | null;
  createdBy: string | null;
  createdUtc: string;
  inForce: boolean;
};

export type MarginRow = {
  practiceId: string;
  accountId: string | null;
  practiceName: string;
  planCode: string | null;
  planName: string;
  status: string | null;
  subscriptionRevenueCents: number;
  creditRevenueCents: number;
  revenueCents: number;
  smsCostCents: number;
  aiCostCents: number;
  phoneCostCents: number;
  videoCostCents: number;
  stripeFeeCents: number;
  costCents: number;
  marginCents: number;
  marginPercent: number | null;
  smsCreditsUsed: number;
  aiCreditsUsed: number;
  phoneMinutes: number;
  videoMinutes: number;
};

export type MarginReport = {
  month: string;
  from: string;
  to: string;
  totals: Omit<MarginRow, 'practiceId' | 'accountId' | 'practiceName' | 'planCode' | 'planName' | 'status'> & { practices: number };
  byPlan: { planCode: string | null; planName: string; practices: number; revenueCents: number; costCents: number; marginCents: number; marginPercent: number | null }[];
  practices: MarginRow[];
  missingCosts: string[];
  lastPull: UsagePull | null;
  generatedUtc: string;
};

const n = (value: number) => value.toLocaleString('en-AU', { maximumFractionDigits: 1 });
const percent = (value: number | null) => (value === null ? '–' : `${value.toLocaleString('en-AU', { maximumFractionDigits: 1 })}%`);

const noticeStatus: Record<CreditNotice['status'], { label: string; tone: string }> = {
  sent: { label: 'Sent', tone: 'ok' },
  partly_sent: { label: 'Partly sent, trying again', tone: 'warn' },
  failed: { label: 'Not sent yet, trying again', tone: 'warn' },
  covered: { label: 'Not needed (a higher one went)', tone: 'neutral' },
  gave_up: { label: 'Not sent', tone: 'bad' },
};

function PullNote({ pull }: { pull: UsagePull | null }) {
  if (!pull) return <p className="muted small">Usage hasn't been read from Kavanii yet.</p>;
  return (
    <p className="muted small">
      {pull.ok ? 'Usage last read from Kavanii' : 'The last read from Kavanii failed'} {formatDate(pull.atUtc)}
      {!pull.ok && pull.error ? `: ${pull.error}` : '.'}
    </p>
  );
}

// ---------- Account page: usage ----------

/** Usage for one practice: this month and last month. Phone and video minutes are shown on their own (D4). */
export function UsageCard({ me, account }: { me: Me; account: AccountDetail }) {
  const [usage, setUsage] = useState<AccountUsage | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  useEffect(() => {
    setUsage(null);
    setError(null);
    api<AccountUsage>(`/api/billing/accounts/${account.id}/usage`)
      .then(setUsage)
      .catch((e) => setError(errorMessage(e)));
  }, [account.id]);

  async function refresh() {
    setBusy(true);
    setError(null);
    try {
      setUsage(await api<AccountUsage>(`/api/billing/accounts/${account.id}/usage/refresh`, { method: 'POST' }));
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  const months = usage ? [usage.thisMonth, usage.lastMonth] : [];
  const monthName = (t: UsageTotals) => new Date(`${t.from}T00:00:00`).toLocaleDateString('en-AU', { month: 'long', year: 'numeric' });
  const row = (label: string, pick: (t: UsageTotals) => string, hint?: string) => (
    <tr>
      <th scope="row">
        {label}
        {hint && <span className="muted small"> · {hint}</span>}
      </th>
      {months.map((t) => (
        <td key={t.from} className="num" data-label={monthName(t)}>
          {pick(t)}
        </td>
      ))}
    </tr>
  );

  return (
    <section className="card" aria-labelledby="usage-heading">
      <h3 id="usage-heading">Usage and credits</h3>
      {error && (
        <p className="error" role="alert">
          {error}
        </p>
      )}
      {!usage && !error && (
        <table className="responsive core-table" aria-label="Loading usage">
          <SkeletonRows columns={3} rows={4} />
        </table>
      )}
      {usage && (
        <>
          <dl className="core-facts">
            <div>
              <dt>SMS credits left</dt>
              <dd>{usage.smsBalance === null ? 'Not known' : n(usage.smsBalance)}</dd>
            </div>
            <div>
              <dt>AI credits left</dt>
              <dd>{usage.aiBalance === null ? 'Not known' : n(usage.aiBalance)}</dd>
            </div>
          </dl>
          {usage.balanceDate && <p className="muted small">Balances at the end of {formatDay(usage.balanceDate)}.</p>}
          <table className="responsive core-table">
            <thead>
              <tr>
                <th scope="col">What</th>
                {months.map((t) => (
                  <th scope="col" className="num" key={t.from}>
                    {monthName(t)}
                  </th>
                ))}
              </tr>
            </thead>
            <tbody>
              {row('Texts sent', (t) => n(t.smsSent))}
              {row('SMS credits used', (t) => n(t.sms.used))}
              {row('AI credits used', (t) => n(t.ai.used))}
              {row('AI notes and drafts', (t) => n(t.aiByFeature.notes), 'AI credits')}
              {row('AI dictation', (t) => n(t.aiByFeature.dictation), 'AI credits')}
              {row('AI receptionist', (t) => n(t.aiByFeature.receptionist), 'AI credits')}
              {row('Telehealth video', (t) => n(t.aiByFeature.telehealthVideo), 'AI credits')}
              {row('Kavanii IQ', (t) => n(t.aiByFeature.copilot), 'AI credits')}
              {row('Other AI', (t) => n(t.aiByFeature.other), 'AI credits')}
              {row('Phone minutes', (t) => n(t.phoneMinutes), 'paid with AI credits')}
              {row('Video minutes', (t) => n(t.videoMinutes), 'paid with AI credits')}
              {row('Credits bought', (t) => `${n(t.sms.purchased + t.sms.autoTopUp)} SMS · ${n(t.ai.purchased + t.ai.autoTopUp)} AI`)}
              {row('Of which automatic top-ups', (t) => `${n(t.sms.autoTopUp)} SMS · ${n(t.ai.autoTopUp)} AI`)}
              {row('Paid for credits', (t) => formatMoney(t.money.totalCents), 'including GST')}
              {row('Free credits given', (t) => `${n(t.sms.promotion)} SMS · ${n(t.ai.promotion)} AI`)}
              {row('Adjustments', (t) => `${n(t.sms.adjustment)} SMS · ${n(t.ai.adjustment)} AI`)}
              {row('Taken back by refunds', (t) => `${n(t.sms.refunded)} SMS · ${n(t.ai.refunded)} AI`)}
              {row('Refunded', (t) => formatMoney(t.money.refundedCents), 'including GST')}
            </tbody>
          </table>
          <PullNote pull={usage.lastPull} />
          {canActOnBilling(me) && (
            <button type="button" className="button secondary" onClick={refresh} disabled={busy}>
              {busy ? 'Reading from Kavanii…' : 'Read again from Kavanii'}
            </button>
          )}

          <h4>Credit notices sent</h4>
          {usage.notices.length === 0 ? (
            <p className="muted small">None yet. The practice is told when it has used 50%, 75% and 90% of its credits, and when it runs out.</p>
          ) : (
            <table className="responsive core-table">
              <thead>
                <tr>
                  <th scope="col">When</th>
                  <th scope="col">Credits</th>
                  <th scope="col" className="num">
                    Used
                  </th>
                  <th scope="col">Status</th>
                  <th scope="col">Delivery</th>
                </tr>
              </thead>
              <tbody>
                {usage.notices.map((x) => (
                  <tr key={x.id}>
                    <td data-label="When">{formatDate(x.sentUtc ?? x.createdUtc)}</td>
                    <td data-label="Credits">{x.creditType === 'ai' ? 'AI' : 'SMS'}</td>
                    <td data-label="Used" className="num">
                      {x.threshold === 100 ? 'Ran out' : `${x.threshold}%`}
                    </td>
                    <td data-label="Status">
                      <span className={`badge ${noticeStatus[x.status].tone}`}>{noticeStatus[x.status].label}</span>
                    </td>
                    <td data-label="Delivery" className="muted small">
                      {x.deliverySummary ?? x.lastError ?? '–'}
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          )}
          {!can(me, P.revenueView) ? null : (
            <p className="muted small">
              <a href="#/billing/margin">See costs and margin for every practice</a>
            </p>
          )}
        </>
      )}
    </section>
  );
}

// ---------- Costs and margin ----------

function thisMonth(): string {
  const now = new Date();
  return `${now.getFullYear()}-${String(now.getMonth() + 1).padStart(2, '0')}`;
}

/** Revenue less estimated costs, per practice, plan and month. Needs revenue access (the server checks too). */
export function MarginView({ me }: { me: Me }) {
  const [month, setMonth] = useState(thisMonth());
  const [report, setReport] = useState<MarginReport | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [reload, setReload] = useState(0);

  useEffect(() => {
    let cancelled = false;
    setReport(null);
    setError(null);
    api<MarginReport>(`/api/billing/margin?month=${encodeURIComponent(month)}`)
      .then((r) => !cancelled && setReport(r))
      .catch((e) => !cancelled && setError(errorMessage(e)));
    return () => {
      cancelled = true;
    };
  }, [month, reload]);

  if (!can(me, P.revenueView)) {
    return <p className="notice">You need access to revenue figures to see costs and margin.</p>;
  }

  const t = report?.totals;
  return (
    <>
      <div className="core-band">
        <div className="field">
          <label htmlFor="margin-month">Month</label>
          <input id="margin-month" type="month" value={month} max={thisMonth()} onChange={(e) => e.target.value && setMonth(e.target.value)} />
        </div>
        <a className="button secondary" href={`/api/billing/margin.csv?month=${encodeURIComponent(month)}`} download>
          Download CSV
        </a>
        {error && (
          <p className="error" role="alert">
            {error}
          </p>
        )}
        {t && (
          <dl className="core-facts">
            <div>
              <dt>Revenue</dt>
              <dd>{formatMoney(t.revenueCents)}</dd>
            </div>
            <div>
              <dt>Estimated costs</dt>
              <dd>{formatMoney(t.costCents)}</dd>
            </div>
            <div>
              <dt>Margin</dt>
              <dd>
                {formatMoney(t.marginCents)} ({percent(t.marginPercent)})
              </dd>
            </div>
            <div>
              <dt>Practices</dt>
              <dd>{t.practices}</dd>
            </div>
          </dl>
        )}
        {report && <PullNote pull={report.lastPull} />}
        {report && report.missingCosts.length > 0 && (
          <p className="notice">
            No cost entered yet for: {report.missingCosts.join(', ')}. These count as free until you add them.
          </p>
        )}
      </div>

      {!report && !error && (
        <table className="responsive core-table" aria-label="Loading margin">
          <SkeletonRows columns={6} rows={5} />
        </table>
      )}

      {report && t && (
        <div className="core-grid">
          <section className="card core-span" aria-labelledby="margin-split-heading">
            <h3 id="margin-split-heading">Where the money goes</h3>
            <table className="responsive core-table">
              <tbody>
                <tr><th scope="row">Subscriptions</th><td className="num" data-label="Amount">{formatMoney(t.subscriptionRevenueCents)}</td></tr>
                <tr><th scope="row">Credit purchases (less refunds)</th><td className="num" data-label="Amount">{formatMoney(t.creditRevenueCents)}</td></tr>
                <tr><th scope="row">Burst SMS ({n(t.smsCreditsUsed)} credits)</th><td className="num" data-label="Amount">−{formatMoney(t.smsCostCents)}</td></tr>
                <tr><th scope="row">AI ({n(t.aiCreditsUsed)} credits)</th><td className="num" data-label="Amount">−{formatMoney(t.aiCostCents)}</td></tr>
                <tr><th scope="row">Phone ({n(t.phoneMinutes)} minutes)</th><td className="num" data-label="Amount">−{formatMoney(t.phoneCostCents)}</td></tr>
                <tr><th scope="row">Video ({n(t.videoMinutes)} minutes)</th><td className="num" data-label="Amount">−{formatMoney(t.videoCostCents)}</td></tr>
                <tr><th scope="row">Stripe fees</th><td className="num" data-label="Amount">−{formatMoney(t.stripeFeeCents)}</td></tr>
              </tbody>
            </table>
            <p className="muted small">
              Subscription revenue is each paying account's monthly price (annual plans count a twelfth), using the plan and status it had at the end of
              the month. All amounts exclude GST.
            </p>
          </section>

          <section className="card core-span" aria-labelledby="margin-plan-heading">
            <h3 id="margin-plan-heading">By plan</h3>
            <table className="responsive core-table">
              <thead>
                <tr>
                  <th scope="col">Plan</th>
                  <th scope="col" className="num">Practices</th>
                  <th scope="col" className="num">Revenue</th>
                  <th scope="col" className="num">Costs</th>
                  <th scope="col" className="num">Margin</th>
                </tr>
              </thead>
              <tbody>
                {report.byPlan.map((p) => (
                  <tr key={p.planCode ?? p.planName}>
                    <td data-label="Plan">{p.planName}</td>
                    <td className="num" data-label="Practices">{p.practices}</td>
                    <td className="num" data-label="Revenue">{formatMoney(p.revenueCents)}</td>
                    <td className="num" data-label="Costs">{formatMoney(p.costCents)}</td>
                    <td className="num" data-label="Margin">
                      {formatMoney(p.marginCents)} ({percent(p.marginPercent)})
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </section>

          <section className="card core-span" aria-labelledby="margin-practice-heading">
            <h3 id="margin-practice-heading">By practice</h3>
            {report.practices.length === 0 ? (
              <EmptyState icon="billing" title="Nothing for this month">
                <p>No paying practices or usage were found for this month.</p>
              </EmptyState>
            ) : (
              <table className="responsive core-table">
                <thead>
                  <tr>
                    <th scope="col">Practice</th>
                    <th scope="col">Plan</th>
                    <th scope="col" className="num">Revenue</th>
                    <th scope="col" className="num">SMS</th>
                    <th scope="col" className="num">AI</th>
                    <th scope="col" className="num">Phone</th>
                    <th scope="col" className="num">Video</th>
                    <th scope="col" className="num">Stripe</th>
                    <th scope="col" className="num">Margin</th>
                  </tr>
                </thead>
                <tbody>
                  {report.practices.map((r) => (
                    <tr key={r.practiceId}>
                      <td data-label="Practice">{r.accountId ? <a href={`#/billing/accounts/${r.accountId}`}>{r.practiceName}</a> : r.practiceName}</td>
                      <td data-label="Plan">{r.planName}</td>
                      <td className="num" data-label="Revenue">{formatMoney(r.revenueCents)}</td>
                      <td className="num" data-label="SMS">{formatMoney(r.smsCostCents)}</td>
                      <td className="num" data-label="AI">{formatMoney(r.aiCostCents)}</td>
                      <td className="num" data-label="Phone">
                        {formatMoney(r.phoneCostCents)} <span className="muted small">({n(r.phoneMinutes)} min)</span>
                      </td>
                      <td className="num" data-label="Video">
                        {formatMoney(r.videoCostCents)} <span className="muted small">({n(r.videoMinutes)} min)</span>
                      </td>
                      <td className="num" data-label="Stripe">{formatMoney(r.stripeFeeCents)}</td>
                      <td className={`num${r.marginCents < 0 ? ' error' : ''}`} data-label="Margin">
                        {formatMoney(r.marginCents)} ({percent(r.marginPercent)})
                      </td>
                    </tr>
                  ))}
                </tbody>
              </table>
            )}
          </section>

          <div className="core-span">
            <UnitCostsCard me={me} onChange={() => setReload((x) => x + 1)} />
          </div>
        </div>
      )}
    </>
  );
}

function today(): string {
  const now = new Date();
  return `${now.getFullYear()}-${String(now.getMonth() + 1).padStart(2, '0')}-${String(now.getDate()).padStart(2, '0')}`;
}

/** The unit costs, newest first per item. A cost is never changed: a new one starts on a later date. */
function UnitCostsCard({ me, onChange }: { me: Me; onChange: () => void }) {
  const [keys, setKeys] = useState<UnitCostKey[]>([]);
  const [items, setItems] = useState<UnitCost[] | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [key, setKey] = useState('');
  const [value, setValue] = useState('');
  const [from, setFrom] = useState(today());
  const [note, setNote] = useState('');
  const [busy, setBusy] = useState(false);
  const [saved, setSaved] = useState<string | null>(null);
  const [reload, setReload] = useState(0);

  useEffect(() => {
    api<{ keys: UnitCostKey[]; items: UnitCost[] }>('/api/billing/costs')
      .then((r) => {
        setKeys(r.keys);
        setItems(r.items);
        setKey((k) => k || r.keys[0]?.key || '');
      })
      .catch((e) => setError(errorMessage(e)));
  }, [reload]);

  const chosen = keys.find((k) => k.key === key);

  async function submit(event: FormEvent) {
    event.preventDefault();
    const amount = Number(value);
    if (!key || value.trim() === '' || !Number.isFinite(amount) || amount < 0) {
      setError('Enter a cost of 0 or more.');
      return;
    }
    setBusy(true);
    setError(null);
    setSaved(null);
    try {
      await api('/api/billing/costs', { method: 'POST', body: { key, value: amount, effectiveFrom: from, note: note.trim() || null } });
      setSaved(`Saved. ${chosen?.label ?? 'The cost'} is ${amount} ${chosen?.unit ?? ''} from ${formatDay(from)}.`);
      setValue('');
      setNote('');
      setReload((x) => x + 1);
      onChange();
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  return (
    <section className="card" aria-labelledby="costs-heading">
      <h3 id="costs-heading">Unit costs</h3>
      <p className="muted small">
        What Kavanii pays for each SMS, AI credit, phone minute and video minute, and Stripe's fees. AI credit costs are the AI model's cost; phone
        and video minute costs are added on top. Each day uses the cost in force that day.
      </p>
      {items === null && !error && (
        <table className="responsive core-table" aria-label="Loading costs">
          <SkeletonRows columns={4} rows={3} />
        </table>
      )}
      {items && items.length === 0 && <p>No costs entered yet.</p>}
      {items && items.length > 0 && (
        <table className="responsive core-table">
          <thead>
            <tr>
              <th scope="col">Cost</th>
              <th scope="col" className="num">Amount</th>
              <th scope="col">From</th>
              <th scope="col">Note</th>
            </tr>
          </thead>
          <tbody>
            {items.map((c) => (
              <tr key={c.id}>
                <td data-label="Cost">
                  {c.label} {c.inForce && <span className="badge ok">In use</span>}
                </td>
                <td className="num" data-label="Amount">
                  {c.value} <span className="muted small">{c.unit}</span>
                </td>
                <td data-label="From">{formatDay(c.effectiveFrom)}</td>
                <td data-label="Note" className="muted small">
                  {c.note ?? '–'}
                  {c.createdBy ? ` · added by ${c.createdBy}` : ''}
                </td>
              </tr>
            ))}
          </tbody>
        </table>
      )}
      {can(me, P.billingEdit) && (
        <form className="action" onSubmit={submit} aria-labelledby="add-cost-heading">
          <h4 id="add-cost-heading">Add a cost</h4>
          <p className="muted small">Costs can't be changed. To change one, add a new cost that starts after the current one.</p>
          <div className="field">
            <label htmlFor="cost-key">Cost for</label>
            <select id="cost-key" value={key} onChange={(e) => setKey(e.target.value)}>
              {keys.map((k) => (
                <option key={k.key} value={k.key}>
                  {k.label} ({k.unit})
                </option>
              ))}
            </select>
          </div>
          <div className="field">
            <label htmlFor="cost-value">Amount{chosen ? ` (${chosen.unit})` : ''}</label>
            <input id="cost-value" type="number" min={0} step="any" required value={value} onChange={(e) => setValue(e.target.value)} />
          </div>
          <div className="field">
            <label htmlFor="cost-from">Starts on</label>
            <input id="cost-from" type="date" required value={from} onChange={(e) => setFrom(e.target.value)} />
          </div>
          <div className="field">
            <label htmlFor="cost-note">Note (optional)</label>
            <input id="cost-note" maxLength={300} value={note} onChange={(e) => setNote(e.target.value)} />
          </div>
          {error && (
            <p className="error" role="alert">
              {error}
            </p>
          )}
          <div role="status">{saved && <p className="notice ok">{saved}</p>}</div>
          <button type="submit" disabled={busy}>
            {busy ? 'Saving…' : 'Add cost'}
          </button>
        </form>
      )}
      {!can(me, P.billingEdit) && error && (
        <p className="error" role="alert">
          {error}
        </p>
      )}
    </section>
  );
}
