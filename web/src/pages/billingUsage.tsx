import { useEffect, useMemo, useRef, useState, type FormEvent } from 'react';
import { api, can, errorMessage, formatDate, formatDay, formatMoney, P, type AccountDetail, type Me } from '../api';
import { canActOnBilling } from './Billing';
import { BmFilterBar, BmHead, BmHelp, BmNotice, BmTiles, includesText, useStoredState } from './billingMoneyUi';
import { EmptyState, SearchBox, SkeletonRows, SortHeader, useSort } from './coreUi';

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
  if (!pull) return <span className="muted small">Usage hasn't been read from Kavanii yet.</span>;
  return (
    <span className="small">
      {!pull.ok && <span className="badge warn">Usage may be out of date</span>}{' '}
      <span className="muted">
        {pull.ok ? 'Usage last read from Kavanii' : 'The last read from Kavanii failed'} {formatDate(pull.atUtc)}
        {!pull.ok && pull.error ? `: ${pull.error}` : '.'}
      </span>
    </span>
  );
}

// ---------- Account page: usage ----------

/** Usage for one practice: this month and last month. Phone and video minutes are shown on their own (D4). */
export function UsageCard({ me, account }: { me: Me; account: AccountDetail }) {
  const [usage, setUsage] = useState<AccountUsage | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const [showAll, setShowAll] = useStoredState('usage.all', false);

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
    <tr key={label}>
      <th scope="row">
        {label}
        {hint && <span className="bm-sub">{hint}</span>}
      </th>
      {months.map((t) => (
        <td key={t.from} className="num" data-label={monthName(t)}>
          {pick(t)}
        </td>
      ))}
    </tr>
  );
  const group = (label: string) => (
    <tr className="bm-group" key={`g-${label}`}>
      <th scope="rowgroup" colSpan={months.length + 1}>
        {label}
      </th>
    </tr>
  );
  const balance = (value: number | null) => (value === null ? <span className="bm-quiet">Not known</span> : n(value));

  return (
    <section className="card bm bm-account bm-usage" aria-labelledby="usage-heading">
      <BmHead
        id="usage-heading"
        title="Usage and credits"
        sub={usage?.balanceDate ? `Balances at the end of ${formatDay(usage.balanceDate)}.` : 'This month and last month, read from Kavanii each day.'}
        actions={
          usage &&
          canActOnBilling(me) && (
            <button type="button" className="secondary small" onClick={refresh} disabled={busy}>
              {busy ? 'Reading from Kavanii…' : 'Read again from Kavanii'}
            </button>
          )
        }
      />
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
          <div className="bm-balances" role="group" aria-label="Credits left">
            <div className="bm-tile tone-accent">
              <span className="bm-tile-label">SMS credits left</span>
              <span className="bm-tile-value">{balance(usage.smsBalance)}</span>
            </div>
            <div className="bm-tile tone-accent">
              <span className="bm-tile-label">AI credits left</span>
              <span className="bm-tile-value">{balance(usage.aiBalance)}</span>
            </div>
            <div className="bm-tile tone-neutral">
              <span className="bm-tile-label">Paid for credits this month</span>
              <span className="bm-tile-note">Including GST</span>
              <span className="bm-tile-value">{formatMoney(usage.thisMonth.money.totalCents)}</span>
            </div>
          </div>
          <div className="bm-card-head" style={{ margin: '1rem 0 0.5rem' }}>
            <h3 className="bm-section-title">{showAll ? 'Everything, by month' : 'Main figures, by month'}</h3>
            <button type="button" className="secondary small" aria-expanded={showAll} aria-controls="usage-table" onClick={() => setShowAll(!showAll)}>
              {showAll ? 'Show less' : 'Show all 18 figures'}
            </button>
          </div>
          <div className="bm-framed">
            <table className="responsive core-table" id="usage-table">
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
                {!showAll && (
                  <>
                    {row('Texts sent', (t) => n(t.smsSent))}
                    {row('SMS credits used', (t) => n(t.sms.used))}
                    {row('AI credits used', (t) => n(t.ai.used))}
                    {row('Phone and video minutes', (t) => `${n(t.phoneMinutes)} · ${n(t.videoMinutes)}`, 'Paid with AI credits')}
                    {row('Paid for credits', (t) => formatMoney(t.money.totalCents), 'Including GST')}
                  </>
                )}
                {showAll && (
                  <>
                    {group('Used')}
                    {row('Texts sent', (t) => n(t.smsSent))}
                    {row('SMS credits used', (t) => n(t.sms.used))}
                    {row('AI credits used', (t) => n(t.ai.used))}
                    {row('Phone minutes', (t) => n(t.phoneMinutes), 'Paid with AI credits')}
                    {row('Video minutes', (t) => n(t.videoMinutes), 'Paid with AI credits')}
                    {group('AI credits by feature')}
                    {row('AI notes and drafts', (t) => n(t.aiByFeature.notes))}
                    {row('AI dictation', (t) => n(t.aiByFeature.dictation))}
                    {row('AI receptionist', (t) => n(t.aiByFeature.receptionist))}
                    {row('Telehealth video', (t) => n(t.aiByFeature.telehealthVideo))}
                    {row('Kavanii IQ', (t) => n(t.aiByFeature.copilot))}
                    {row('Other AI', (t) => n(t.aiByFeature.other))}
                    {group('Credits in and out')}
                    {row('Credits bought', (t) => `${n(t.sms.purchased + t.sms.autoTopUp)} SMS · ${n(t.ai.purchased + t.ai.autoTopUp)} AI`)}
                    {row('Of which automatic top-ups', (t) => `${n(t.sms.autoTopUp)} SMS · ${n(t.ai.autoTopUp)} AI`)}
                    {row('Free credits given', (t) => `${n(t.sms.promotion)} SMS · ${n(t.ai.promotion)} AI`)}
                    {row('Adjustments', (t) => `${n(t.sms.adjustment)} SMS · ${n(t.ai.adjustment)} AI`)}
                    {row('Taken back by refunds', (t) => `${n(t.sms.refunded)} SMS · ${n(t.ai.refunded)} AI`)}
                    {group('Money')}
                    {row('Paid for credits', (t) => formatMoney(t.money.totalCents), 'Including GST')}
                    {row('Refunded', (t) => formatMoney(t.money.refundedCents), 'Including GST')}
                  </>
                )}
              </tbody>
            </table>
          </div>
          <div className="bm-foot">
            <PullNote pull={usage.lastPull} />
            {can(me, P.revenueView) && <a href="#/billing/margin">See costs and margin for every practice</a>}
          </div>

          <h3 className="bm-account-h">Credit notices sent</h3>
          {usage.notices.length === 0 ? (
            <p className="muted small">None yet. The practice is told when it has used 50%, 75% and 90% of its credits, and when it runs out.</p>
          ) : (
            <div className="bm-framed">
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
                      <td data-label="When" className="bm-nowrap">
                        {formatDate(x.sentUtc ?? x.createdUtc)}
                      </td>
                      <td data-label="Credits">{x.creditType === 'ai' ? 'AI' : 'SMS'}</td>
                      <td data-label="Used" className="num">
                        {x.threshold === 100 ? 'Ran out' : `${x.threshold}%`}
                      </td>
                      <td data-label="Status">
                        <span className={`badge ${noticeStatus[x.status].tone}`}>{noticeStatus[x.status].label}</span>
                      </td>
                      <td data-label="Delivery" className="muted small bm-wide">
                        {x.deliverySummary ?? x.lastError ?? '–'}
                      </td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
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

function shiftMonth(month: string, by: number): string {
  const [y, m] = month.split('-').map(Number);
  const d = new Date(y, m - 1 + by, 1);
  return `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}`;
}

function monthLabel(month: string): string {
  const [y, m] = month.split('-').map(Number);
  return new Date(y, m - 1, 1).toLocaleDateString('en-AU', { month: 'long', year: 'numeric' });
}

type PracticeSort = 'practiceName' | 'planName' | 'revenueCents' | 'smsCostCents' | 'aiCostCents' | 'phoneCostCents' | 'videoCostCents' | 'stripeFeeCents' | 'marginCents';

/** Revenue less estimated costs, per practice, plan and month. Needs revenue access (the server checks too). */
export function MarginView({ me }: { me: Me }) {
  const [month, setMonth] = useState(thisMonth());
  const [report, setReport] = useState<MarginReport | null>(null);
  const [keys, setKeys] = useState<UnitCostKey[]>([]);
  const [error, setError] = useState<string | null>(null);
  const [reload, setReload] = useState(0);
  const [asTable, setAsTable] = useStoredState('margin.table', false);
  const [search, setSearch] = useStoredState('margin.search', '');
  const { sort, toggle } = useSort<PracticeSort>('marginCents', 'asc');
  const [preset, setPreset] = useState<{ key: string; n: number } | null>(null);
  const canAddCost = can(me, P.billingEdit);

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

  useEffect(() => {
    api<{ keys: UnitCostKey[] }>('/api/billing/costs')
      .then((r) => setKeys(r.keys))
      .catch(() => setKeys([]));
  }, []);

  const practices = useMemo(() => {
    if (!report) return [];
    const list = report.practices.filter((r) => includesText([r.practiceName, r.planName, r.planCode], search));
    const dir = sort.dir === 'asc' ? 1 : -1;
    return [...list].sort((a, b) => {
      const x = a[sort.key];
      const y = b[sort.key];
      return (typeof x === 'string' ? x.localeCompare(String(y)) : (x as number) - (y as number)) * dir;
    });
  }, [report, search, sort]);

  if (!can(me, P.revenueView)) {
    return <p className="notice">You need access to revenue figures to see costs and margin.</p>;
  }

  const t = report?.totals;
  const latest = month >= thisMonth();
  const missing = (report?.missingCosts ?? []).map((text) => ({ text, key: keys.find((k) => `${k.label} (${k.unit})` === text)?.key ?? null }));

  return (
    <div className="bm">
      <section className="card" aria-labelledby="margin-heading">
        <BmHead
          id="margin-heading"
          title={`Costs and margin: ${monthLabel(month)}`}
          sub={report ? <PullNote pull={report.lastPull} /> : 'Revenue less what Kavanii pays to serve each practice. All amounts exclude GST.'}
          actions={
            <>
              <div className="bm-month">
                <button type="button" className="bm-icon-button" onClick={() => setMonth(shiftMonth(month, -1))} aria-label="Previous month">
                  ‹
                </button>
                <label htmlFor="margin-month" className="visually-hidden">
                  Month
                </label>
                <input id="margin-month" type="month" value={month} max={thisMonth()} onChange={(e) => e.target.value && setMonth(e.target.value)} />
                <button type="button" className="bm-icon-button" onClick={() => setMonth(shiftMonth(month, 1))} disabled={latest} aria-label="Next month">
                  ›
                </button>
              </div>
              <a className="button secondary" href={`/api/billing/margin.csv?month=${encodeURIComponent(month)}`} download>
                Download CSV
              </a>
            </>
          }
        />
      </section>
      {error && (
        <p className="error" role="alert">
          {error}
        </p>
      )}

      <BmTiles
        label="The month in numbers"
        columns={4}
        tiles={[
          { id: 'rev', label: 'Revenue', value: t ? formatMoney(t.revenueCents) : '…', note: t ? `${formatMoney(t.subscriptionRevenueCents)} from subscriptions` : undefined, tone: 'accent' },
          {
            id: 'cost',
            label: 'Estimated costs',
            value: t ? formatMoney(t.costCents) : '…',
            note: missing.length ? `${missing.length} unit cost${missing.length === 1 ? '' : 's'} not entered` : 'From the unit costs below',
            tone: missing.length ? 'warn' : 'neutral',
          },
          {
            id: 'margin',
            label: 'Margin',
            value: t ? formatMoney(t.marginCents) : '…',
            note: t ? `${percent(t.marginPercent)} of revenue` : undefined,
            tone: t && t.marginCents < 0 ? 'bad' : 'ok',
          },
          { id: 'practices', label: 'Practices', value: t ? t.practices : '…', note: 'Paying or using credits', tone: 'neutral' },
        ]}
      />

      {missing.length > 0 && (
        <section className="bm-missing" aria-labelledby="missing-heading">
          <h3 id="missing-heading">
            {missing.length} unit cost{missing.length === 1 ? '' : 's'} not entered yet
          </h3>
          <p>These count as free until you add them, so costs look lower and margin higher than they really are.</p>
          <ul className="bm-checklist">
            {missing.map((m) => (
              <li key={m.text}>
                <span className="bm-check-text">
                  <span className="bm-check-box" aria-hidden="true" />
                  <span>{m.text}</span>
                </span>
                {canAddCost && m.key && (
                  <button type="button" className="secondary small" onClick={() => setPreset({ key: m.key!, n: (preset?.n ?? 0) + 1 })}>
                    Set cost<span className="visually-hidden">: {m.text}</span>
                  </button>
                )}
              </li>
            ))}
          </ul>
        </section>
      )}

      {!report && !error && (
        <table className="responsive core-table" aria-label="Loading margin">
          <SkeletonRows columns={6} rows={5} />
        </table>
      )}

      {report && t && (
        <>
          <div className="bm-grid-2">
            <section className="card" aria-labelledby="margin-split-heading">
              <div className="bm-card-head">
                <h3 id="margin-split-heading">Where the money goes</h3>
                <div className="bm-seg" role="group" aria-label="Show as">
                  <button type="button" aria-pressed={!asTable} onClick={() => setAsTable(false)}>
                    Bars
                  </button>
                  <button type="button" aria-pressed={asTable} onClick={() => setAsTable(true)}>
                    Table
                  </button>
                </div>
              </div>
              <MoneyFlow totals={t} asTable={asTable} />
              <BmHelp summary="How revenue is counted">
                <p>
                  Subscription revenue is each paying account's monthly price (annual plans count a twelfth), using the plan and status it had at the end of
                  the month. All amounts exclude GST.
                </p>
              </BmHelp>
            </section>

            <section className="card" aria-labelledby="margin-plan-heading">
              <div className="bm-card-head">
                <h3 id="margin-plan-heading">By plan</h3>
              </div>
              {report.byPlan.length === 0 ? (
                <p className="muted small">No plans with revenue or usage this month.</p>
              ) : (
                <table className="responsive core-table">
                  <thead>
                    <tr>
                      <th scope="col">Plan</th>
                      <th scope="col" className="num">
                        Practices
                      </th>
                      <th scope="col" className="num">
                        Revenue
                      </th>
                      <th scope="col" className="num">
                        Costs
                      </th>
                      <th scope="col" className="num">
                        Margin
                      </th>
                    </tr>
                  </thead>
                  <tbody>
                    {report.byPlan.map((p) => (
                      <tr key={p.planCode ?? p.planName}>
                        <td data-label="Plan">{p.planName}</td>
                        <td className="num" data-label="Practices">
                          {p.practices}
                        </td>
                        <td className="num" data-label="Revenue">
                          {formatMoney(p.revenueCents)}
                        </td>
                        <td className="num" data-label="Costs">
                          {formatMoney(p.costCents)}
                        </td>
                        <td className="num" data-label="Margin">
                          <span className={p.marginCents < 0 ? 'bm-negative' : undefined}>{formatMoney(p.marginCents)}</span>
                          <span className="bm-sub">{percent(p.marginPercent)}</span>
                          <MarginMeter value={p.marginPercent} />
                        </td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              )}
            </section>
          </div>

          <section className="card bm-list" aria-labelledby="margin-practice-heading">
            <div className="bm-list-head">
              <BmHead id="margin-practice-heading" title="By practice" sub="Lowest margin first. Click a column heading to sort." />
            </div>
            <BmFilterBar active={search.trim() !== ''} onClear={() => setSearch('')} end={<span className="bm-count">{practices.length} shown</span>}>
              <SearchBox id="margin-search" value={search} onChange={setSearch} label="Search practices" placeholder="Practice or plan" />
            </BmFilterBar>
            {report.practices.length === 0 ? (
              <EmptyState icon="billing" title="Nothing for this month">
                <p>No paying practices or usage were found for this month. Try an earlier month.</p>
              </EmptyState>
            ) : practices.length === 0 ? (
              <EmptyState title="No practices match">
                <p>Try another search.</p>
              </EmptyState>
            ) : (
              <div className="bm-table-wrap">
                <table className="responsive core-table">
                  <thead>
                    <tr>
                      <SortHeader label="Practice" sortKey="practiceName" sort={sort} onSort={toggle} />
                      <SortHeader label="Plan" sortKey="planName" sort={sort} onSort={toggle} />
                      <SortHeader label="Revenue" sortKey="revenueCents" sort={sort} onSort={toggle} className="num" />
                      <SortHeader label="SMS" sortKey="smsCostCents" sort={sort} onSort={toggle} className="num" />
                      <SortHeader label="AI" sortKey="aiCostCents" sort={sort} onSort={toggle} className="num" />
                      <SortHeader label="Phone" sortKey="phoneCostCents" sort={sort} onSort={toggle} className="num" />
                      <SortHeader label="Video" sortKey="videoCostCents" sort={sort} onSort={toggle} className="num" />
                      <SortHeader label="Stripe" sortKey="stripeFeeCents" sort={sort} onSort={toggle} className="num" />
                      <SortHeader label="Margin" sortKey="marginCents" sort={sort} onSort={toggle} className="num" />
                    </tr>
                  </thead>
                  <tbody>
                    {practices.map((r) => (
                      <tr key={r.practiceId}>
                        <td data-label="Practice" className="bm-name">
                          {r.accountId ? <a href={`#/billing/accounts/${r.accountId}`}>{r.practiceName}</a> : r.practiceName}
                        </td>
                        <td data-label="Plan">{r.planName}</td>
                        <td className="num" data-label="Revenue">
                          {formatMoney(r.revenueCents)}
                        </td>
                        <td className="num" data-label="SMS">
                          {formatMoney(r.smsCostCents)}
                        </td>
                        <td className="num" data-label="AI">
                          {formatMoney(r.aiCostCents)}
                        </td>
                        <td className="num" data-label="Phone">
                          {formatMoney(r.phoneCostCents)}
                          <span className="bm-sub">{n(r.phoneMinutes)} min</span>
                        </td>
                        <td className="num" data-label="Video">
                          {formatMoney(r.videoCostCents)}
                          <span className="bm-sub">{n(r.videoMinutes)} min</span>
                        </td>
                        <td className="num" data-label="Stripe">
                          {formatMoney(r.stripeFeeCents)}
                        </td>
                        <td className="num" data-label="Margin">
                          <span className={r.marginCents < 0 ? 'bm-negative' : undefined}>{formatMoney(r.marginCents)}</span>
                          <span className="bm-sub">{percent(r.marginPercent)}</span>
                        </td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            )}
          </section>
        </>
      )}

      <UnitCostsCard me={me} preset={preset} onChange={() => setReload((x) => x + 1)} />
    </div>
  );
}

function MarginMeter({ value }: { value: number | null }) {
  if (value === null) return null;
  const width = Math.max(0, Math.min(100, Math.abs(value)));
  return (
    <span className={`bm-meter${value < 0 ? ' negative' : ''}`} aria-hidden="true">
      <span style={{ width: `${width}%` }} />
    </span>
  );
}

type FlowRow = { id: string; label: string; detail?: string; cents: number; kind: 'in' | 'out' | 'total' };

/**
 * Revenue in, costs out and what's left, as horizontal bars on one scale (the larger of revenue and costs). Every bar
 * carries its amount and share of revenue as text, so colour is never the only signal; the table view shows the same.
 */
function MoneyFlow({ totals: t, asTable }: { totals: MarginReport['totals']; asTable: boolean }) {
  const rows: FlowRow[] = [
    { id: 'subs', label: 'Subscriptions', cents: t.subscriptionRevenueCents, kind: 'in' },
    { id: 'credits', label: 'Credit purchases', detail: 'Less refunds', cents: t.creditRevenueCents, kind: 'in' },
    { id: 'sms', label: 'Burst SMS', detail: `${n(t.smsCreditsUsed)} credits`, cents: t.smsCostCents, kind: 'out' },
    { id: 'ai', label: 'AI', detail: `${n(t.aiCreditsUsed)} credits`, cents: t.aiCostCents, kind: 'out' },
    { id: 'phone', label: 'Phone', detail: `${n(t.phoneMinutes)} minutes`, cents: t.phoneCostCents, kind: 'out' },
    { id: 'video', label: 'Video', detail: `${n(t.videoMinutes)} minutes`, cents: t.videoCostCents, kind: 'out' },
    { id: 'stripe', label: 'Stripe fees', cents: t.stripeFeeCents, kind: 'out' },
  ];
  const scale = Math.max(t.revenueCents, t.costCents, Math.abs(t.marginCents), 1);
  const share = (cents: number) =>
    t.revenueCents > 0 ? `${((cents / t.revenueCents) * 100).toLocaleString('en-AU', { maximumFractionDigits: 1 })}% of revenue` : '';
  const sign = (r: FlowRow) => (r.kind === 'out' ? '−' : '');

  if (asTable)
    return (
      <table className="responsive core-table">
        <thead>
          <tr>
            <th scope="col">Item</th>
            <th scope="col" className="num">
              Amount
            </th>
            <th scope="col" className="num">
              Share of revenue
            </th>
          </tr>
        </thead>
        <tbody>
          {rows.map((r) => (
            <tr key={r.id}>
              <th scope="row">
                {r.label}
                {r.detail && <span className="bm-sub">{r.detail}</span>}
              </th>
              <td className="num" data-label="Amount">
                {sign(r)}
                {formatMoney(r.cents)}
              </td>
              <td className="num" data-label="Share of revenue">
                {share(r.cents) || '–'}
              </td>
            </tr>
          ))}
          <tr>
            <th scope="row">Margin</th>
            <td className="num" data-label="Amount">
              <strong className={t.marginCents < 0 ? 'bm-negative' : undefined}>{formatMoney(t.marginCents)}</strong>
            </td>
            <td className="num" data-label="Share of revenue">
              {percent(t.marginPercent)}
            </td>
          </tr>
        </tbody>
      </table>
    );

  const bar = (r: FlowRow) => (
    <li
      key={r.id}
      className={`bm-flow-row ${r.kind}${r.kind === 'total' && r.cents < 0 ? ' negative' : ''}`}
      tabIndex={0}
      title={`${r.label}: ${sign(r)}${formatMoney(r.cents)}${share(r.cents) ? `, ${share(r.cents)}` : ''}`}
    >
      <span className="bm-flow-label">
        {r.label}
        {r.detail && <span className="bm-sub">{r.detail}</span>}
      </span>
      <span className="bm-flow-track" aria-hidden="true">
        <span className="bm-flow-bar" style={{ width: `${(Math.abs(r.cents) / scale) * 100}%` }} />
      </span>
      <span className="bm-flow-value">
        {sign(r)}
        {formatMoney(r.cents)}
        {r.kind === 'out' && share(r.cents) && <span className="bm-sub">{share(r.cents)}</span>}
        {r.kind === 'total' && <span className="bm-sub">{percent(t.marginPercent)} of revenue</span>}
      </span>
    </li>
  );

  return (
    <>
      <ul className="bm-flow-legend" aria-label="Key">
        <li>
          <span className="bm-swatch in" aria-hidden="true" /> Money in
        </li>
        <li>
          <span className="bm-swatch out" aria-hidden="true" /> Costs (estimated)
        </li>
        <li>
          <span className="bm-swatch total" aria-hidden="true" /> Left as margin
        </li>
      </ul>
      <ul className="bm-flow" aria-label="Where the money goes">
        <li className="bm-flow-group">Money in · {formatMoney(t.revenueCents)}</li>
        {rows.filter((r) => r.kind === 'in').map(bar)}
        <li className="bm-flow-group">Costs · −{formatMoney(t.costCents)}</li>
        {rows.filter((r) => r.kind === 'out').map(bar)}
        {bar({ id: 'margin', label: 'Margin', cents: t.marginCents, kind: 'total' })}
      </ul>
    </>
  );
}

function today(): string {
  const now = new Date();
  return `${now.getFullYear()}-${String(now.getMonth() + 1).padStart(2, '0')}-${String(now.getDate()).padStart(2, '0')}`;
}

/** The unit costs, newest first per item. A cost is never changed: a new one starts on a later date. */
function UnitCostsCard({ me, preset, onChange }: { me: Me; preset: { key: string; n: number } | null; onChange: () => void }) {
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
  const [flash, setFlash] = useState(false);
  const [showAll, setShowAll] = useState(false);
  const form = useRef<HTMLFormElement>(null);
  const amount = useRef<HTMLInputElement>(null);

  useEffect(() => {
    api<{ keys: UnitCostKey[]; items: UnitCost[] }>('/api/billing/costs')
      .then((r) => {
        setKeys(r.keys);
        setItems(r.items);
        setKey((k) => k || r.keys[0]?.key || '');
      })
      .catch((e) => setError(errorMessage(e)));
  }, [reload]);

  // "Set cost" in the checklist: choose that cost, bring the form into view and put the cursor in Amount.
  useEffect(() => {
    if (!preset) return;
    setKey(preset.key);
    setSaved(null);
    form.current?.scrollIntoView({ behavior: 'smooth', block: 'center' });
    amount.current?.focus({ preventScroll: true });
    setFlash(false);
    requestAnimationFrame(() => setFlash(true));
  }, [preset]);

  const chosen = keys.find((k) => k.key === key);

  async function submit(event: FormEvent) {
    event.preventDefault();
    const amountValue = Number(value);
    if (!key || value.trim() === '' || !Number.isFinite(amountValue) || amountValue < 0) {
      setError('Enter a cost of 0 or more.');
      return;
    }
    setBusy(true);
    setError(null);
    setSaved(null);
    try {
      await api('/api/billing/costs', { method: 'POST', body: { key, value: amountValue, effectiveFrom: from, note: note.trim() || null } });
      setSaved(`Saved. ${chosen?.label ?? 'The cost'} is ${amountValue} ${chosen?.unit ?? ''} from ${formatDay(from)}.`);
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

  const inForce = items?.filter((c) => c.inForce) ?? [];
  const shown = showAll ? (items ?? []) : inForce;
  return (
    <section className="card" aria-labelledby="costs-heading">
      <BmHead
        id="costs-heading"
        title="Unit costs"
        sub="What Kavanii pays for each SMS, AI credit, phone minute and video minute, and Stripe's fees. Each day uses the cost in force that day."
        actions={
          items &&
          items.length > inForce.length && (
            <button type="button" className="secondary small" aria-pressed={showAll} onClick={() => setShowAll(!showAll)}>
              {showAll ? 'Show costs in use' : `Show history (${items.length})`}
            </button>
          )
        }
      />
      <BmHelp>
        <p>
          AI credit costs are the AI model's cost; phone and video minute costs are added on top. Costs can't be changed. To change one, add a new cost
          that starts after the current one.
        </p>
      </BmHelp>
      {items === null && !error && (
        <table className="responsive core-table" aria-label="Loading costs">
          <SkeletonRows columns={4} rows={3} />
        </table>
      )}
      {items && items.length === 0 && <p className="muted">No costs entered yet. Add the first one below.</p>}
      {items && shown.length > 0 && (
        <table className="responsive core-table" style={{ marginTop: '0.75rem' }}>
          <thead>
            <tr>
              <th scope="col">Cost</th>
              <th scope="col" className="num">
                Amount
              </th>
              <th scope="col">From</th>
              <th scope="col">Note</th>
            </tr>
          </thead>
          <tbody>
            {shown.map((c) => (
              <tr key={c.id}>
                <td data-label="Cost" className="bm-name">
                  {c.label} {c.inForce && <span className="badge ok">In use</span>}
                </td>
                <td className="num" data-label="Amount">
                  {c.value}
                  <span className="bm-sub">{c.unit}</span>
                </td>
                <td data-label="From" className="bm-nowrap">
                  {formatDay(c.effectiveFrom)}
                </td>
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
        <form
          ref={form}
          className={`bm-cost-form${flash ? ' flash' : ''}`}
          onSubmit={submit}
          aria-labelledby="add-cost-heading"
          onAnimationEnd={() => setFlash(false)}
        >
          <h4 id="add-cost-heading" className="bm-wide">
            Add a cost
          </h4>
          <div className="field bm-span2">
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
            <input ref={amount} id="cost-value" type="number" min={0} step="any" required value={value} onChange={(e) => setValue(e.target.value)} />
          </div>
          <div className="field">
            <label htmlFor="cost-from">Starts on</label>
            <input id="cost-from" type="date" required value={from} onChange={(e) => setFrom(e.target.value)} />
          </div>
          <div className="field">
            <label htmlFor="cost-note">Note (optional)</label>
            <input id="cost-note" maxLength={300} value={note} onChange={(e) => setNote(e.target.value)} />
          </div>
          <div className="bm-wide">
            <BmNotice error={error} message={saved} />
          </div>
          <div className="bm-wide">
            <button type="submit" className="primary" disabled={busy}>
              {busy ? 'Saving…' : 'Add cost'}
            </button>
          </div>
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
