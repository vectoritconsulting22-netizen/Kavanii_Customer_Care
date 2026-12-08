import { useEffect, useState, type FormEvent } from 'react';
import { api, P, can, errorMessage, formatDate, formatDay, formatMoney, intervalLabel, isTrialStatus, statusLabels, statusTone, type AccountPage, type AccountRow, type BillingStatus, type BillingSummary, type KavaniiSyncResult, type Me, type ZohoMoveResult, type ZohoReconciliation } from '../api';
import { AccountView } from './BillingAccount';
import { StripeCheckPanel, SubscriptionPolicyCard } from './billingLifecycle';
import { PlansView } from './BillingPlans';
import { ApprovalsView, DisputesView, ExportView, InvoicesView, OutstandingView, PaymentsView } from './billingMoney';
import { NoticesView } from './billingNotices';
import type { MoneyOverview } from './billingMoneyApi';
import { MarginView } from './billingUsage';
import { EmptyState, FilterChips, PageHeader, Pager, SearchBox, SkeletonRows, rowLink, useDebounced } from './coreUi';
import './pricing.css';
import './customers.css';

/** Billing and Admin can act; Support can look. The server enforces the same rule. */
export function canActOnBilling(me: Me): boolean {
  return can(me, P.billingEdit);
}

type BillingView = 'accounts' | 'account' | 'plans' | MoneyTab;
type MoneyTab = 'invoices' | 'payments' | 'outstanding' | 'approvals' | 'disputes' | 'export' | 'notices' | 'margin';

/** The billing tabs someone sees. The server checks the same permissions. */
function billingTabs(me: Me): { id: BillingView; href: string; label: string }[] {
  const tabs: ({ id: BillingView; href: string; label: string } | false)[] = [
    { id: 'accounts', href: '#/billing', label: 'Accounts' },
    { id: 'invoices', href: '#/billing/invoices', label: 'Invoices' },
    { id: 'payments', href: '#/billing/payments', label: 'Payments & refunds' },
    can(me, P.outstandingView) && { id: 'outstanding', href: '#/billing/outstanding', label: 'Unpaid' },
    { id: 'approvals', href: '#/billing/approvals', label: 'Approvals' },
    { id: 'disputes', href: '#/billing/disputes', label: 'Disputes' },
    can(me, P.exportView) && { id: 'export', href: '#/billing/export', label: 'Export' },
    can(me, P.noticesView) && { id: 'notices', href: '#/billing/notices', label: 'Notices' },
    can(me, P.revenueView) && { id: 'margin', href: '#/billing/margin', label: 'Costs and margin' },
    { id: 'plans', href: '#/billing/plans', label: 'Plans' },
  ];
  return tabs.filter((t): t is { id: BillingView; href: string; label: string } => t !== false);
}

const moneyTabs: MoneyTab[] = ['invoices', 'payments', 'outstanding', 'approvals', 'disputes', 'export', 'notices', 'margin'];

const subtitles: Record<BillingView, string> = {
  accounts: 'Every practice’s subscription, what it pays each month and what needs a look.',
  account: 'Every practice’s subscription, what it pays each month and what needs a look.',
  plans: 'Plans, add-ons, promotions and the rules every subscription follows.',
  invoices: 'Every invoice, from Stripe and from Zoho, in one place.',
  payments: 'Money in, money paid back and credit notes.',
  outstanding: 'Invoices still owed, how late they are, and reminders.',
  approvals: 'Refunds, credits, charges and discounts waiting for a second person.',
  disputes: 'Payments a practice’s bank is reversing.',
  export: 'CSV files for the accountant and Xero.',
  notices: 'What practices are told about their plan and payments, and whether it reached them.',
  margin: 'What each practice brings in, less what Kavanii pays to serve it. Costs are estimates from the unit costs below.',
};

export function BillingPage({ me, subPath }: { me: Me; subPath: string }) {
  const [section, id] = subPath.split('/');
  const tabs = billingTabs(me);
  const view: BillingView =
    section === 'plans'
      ? 'plans'
      : section === 'accounts' && id
        ? 'account'
        : moneyTabs.includes(section as MoneyTab) && tabs.some((t) => t.id === section)
          ? (section as MoneyTab)
          : 'accounts';
  const [overview, setOverview] = useState<MoneyOverview | null>(null);

  useEffect(() => {
    api<MoneyOverview>('/api/billing/money-overview')
      .then(setOverview)
      .catch(() => setOverview(null));
  }, [section]);

  function count(tab: BillingView): number {
    if (!overview) return 0;
    if (tab === 'approvals') return overview.waitingForMe + overview.failed;
    if (tab === 'disputes') return overview.openDisputes;
    if (tab === 'outstanding') return overview.overdueInvoices;
    return 0;
  }

  return (
    <>
      <PageHeader
        title="Billing"
        sub={subtitles[view]}
        actions={
          view === 'accounts' ? (
            <a className="core-button" href="#/billing/plans">
              Plans and pricing
            </a>
          ) : undefined
        }
      />
      <nav aria-label="Billing" className="tabs">
        {tabs.map((t) => (
          <a key={t.id} href={t.href} aria-current={view === t.id || (view === 'account' && t.id === 'accounts') ? 'page' : undefined}>
            {t.label}
            {count(t.id) > 0 && <span className="core-chip-count">{count(t.id)}</span>}
          </a>
        ))}
      </nav>
      {!canActOnBilling(me) && (
        <p className="notice billing-readonly">You can look at billing. Only Billing staff and Admins can make changes.</p>
      )}
      {view === 'accounts' && <AccountsView me={me} />}
      {view === 'account' && <AccountView me={me} id={id} />}
      {view === 'plans' && <PlansView me={me} />}
      {view === 'invoices' && <InvoicesView />}
      {view === 'payments' && <PaymentsView />}
      {view === 'outstanding' && <OutstandingView me={me} />}
      {view === 'approvals' && <ApprovalsView me={me} />}
      {view === 'disputes' && <DisputesView />}
      {view === 'export' && <ExportView />}
      {view === 'notices' && <NoticesView me={me} />}
      {view === 'margin' && <MarginView me={me} />}
    </>
  );
}

export function StatusBadge({ status }: { status: BillingStatus }) {
  return <span className={`badge ${statusTone[status]}`}>{statusLabels[status]}</span>;
}

const pageSize = 50;

type SortKey = 'name' | '-name' | 'registered' | '-registered' | 'mrr' | 'next';

const sortLabels: Record<SortKey, string> = {
  name: 'Name A to Z',
  '-name': 'Name Z to A',
  registered: 'Registered, newest first',
  '-registered': 'Registered, oldest first',
  mrr: 'Highest MRR',
  next: 'Next date soonest',
};

const dayMs = 86_400_000;

function AccountsView({ me }: { me: Me }) {
  const [summary, setSummary] = useState<BillingSummary | null>(null);
  const [data, setData] = useState<AccountPage | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [loading, setLoading] = useState(true);
  const [search, setSearch] = useState('');
  const [query, setQuery] = useState('');
  const [status, setStatus] = useState('');
  const [sort, setSort] = useState<SortKey>('name');
  const [page, setPage] = useState(1);
  const [reload, setReload] = useState(0);
  const typed = useDebounced(search.trim(), 300);

  // Search as you type, once the box settles.
  useEffect(() => {
    if (typed === query) return;
    setPage(1);
    setQuery(typed);
  }, [typed]);

  useEffect(() => {
    api<BillingSummary>('/api/billing/summary')
      .then(setSummary)
      .catch((e) => setError(errorMessage(e)));
  }, [reload]);

  useEffect(() => {
    let cancelled = false;
    setLoading(true);
    setError(null);
    const params = new URLSearchParams({ page: String(page), pageSize: String(pageSize), sort });
    if (query) params.set('search', query);
    if (status) params.set('status', status);
    api<AccountPage>(`/api/billing/accounts?${params}`)
      .then((result) => !cancelled && setData(result))
      .catch((e) => !cancelled && setError(errorMessage(e)))
      .finally(() => !cancelled && setLoading(false));
    return () => {
      cancelled = true;
    };
  }, [page, query, status, sort, reload]);

  function submitSearch(event: FormEvent) {
    event.preventDefault();
    setPage(1);
    setQuery(search.trim());
  }

  const pages = data ? Math.max(1, Math.ceil(data.total / data.pageSize)) : 1;

  function pickStatus(value: string) {
    setPage(1);
    setStatus(value);
  }

  function show(nextStatus: string, nextSort: SortKey) {
    setPage(1);
    setStatus(nextStatus);
    setSort(nextSort);
    document.getElementById('accounts-heading')?.scrollIntoView({ behavior: 'smooth', block: 'start' });
  }

  function clearFilters() {
    setSearch('');
    setQuery('');
    pickStatus('');
  }

  const counts: Partial<Record<BillingStatus, number>> = summary
    ? summary.byStatus ?? {
        active: summary.active,
        trial: summary.trial,
        past_due: summary.pastDue,
        trial_expired: summary.trialExpired,
      }
    : {};
  const maxMrr = data ? Math.max(1, ...data.items.map((a) => a.mrrCents)) : 1;
  const filtered = !!(query || status);

  return (
    <>
      {summary && <RevenuePanel summary={summary} />}
      {summary && <StatusTiles summary={summary} status={status} onPick={pickStatus} />}
      {summary && <ComingUp summary={summary} onShow={show} />}
      {summary && <Connections summary={summary} canAct={canActOnBilling(me)} onSynced={() => setReload((r) => r + 1)} />}
      {summary && <StripeCheckPanel canAct={canActOnBilling(me)} />}
      {summary && <SubscriptionPolicyCard canEdit={can(me, P.staffEdit)} />}
      {summary && can(me, P.staffEdit) && <ZohoMovePanel kavaniiConnected={summary.kavaniiConnected} onDone={() => setReload((r) => r + 1)} />}

      <section className="card core-table-card" aria-labelledby="accounts-heading" aria-busy={loading}>
        <div className="core-card-pad bl-table-head">
          <h2 id="accounts-heading" className="billing-table-title">
            Accounts
          </h2>
          <p className="muted small">MRR is the monthly amount excluding GST (annual plans divided by 12).</p>
        </div>
        <form className="core-toolbar bl-toolbar" onSubmit={submitSearch} role="search">
          <SearchBox
            id="account-search"
            label="Search by practice name, owner name or email, practice id or Stripe customer id"
            placeholder="Search practice, owner or email"
            value={search}
            onChange={setSearch}
            busy={loading && !!data}
          />
          <div className="core-select">
            <label htmlFor="account-sort">Sort</label>
            <select
              id="account-sort"
              value={sort}
              onChange={(e) => {
                setPage(1);
                setSort(e.target.value as SortKey);
              }}
            >
              {(Object.keys(sortLabels) as SortKey[]).map((k) => (
                <option key={k} value={k}>
                  {sortLabels[k]}
                </option>
              ))}
            </select>
          </div>
          <FilterChips
            label="Status"
            value={status}
            onChange={pickStatus}
            options={[
              { value: '', label: 'All', count: summary?.total ?? null },
              ...(Object.keys(statusLabels) as BillingStatus[]).map((s) => ({
                value: s,
                label: statusLabels[s],
                count: counts[s] ?? (status === s && data ? data.total : null),
              })),
            ]}
          />
        </form>
        {data && (
          <div className="bl-active">
            <p className="bl-count" role="status">
              <strong>{data.total.toLocaleString('en-AU')}</strong> {data.total === 1 ? 'account' : 'accounts'}
              {filtered ? ' match' : ''}
              {data.items.length > 0 && (
                <span className="muted">
                  {' '}
                  · {formatMoney(data.items.reduce((sum, a) => sum + a.mrrCents, 0))} MRR on this page
                </span>
              )}
            </p>
            {query && (
              <button type="button" className="cl-pill bl-pill" onClick={() => (setSearch(''), setQuery(''))}>
                “{query}” <span aria-hidden="true">×</span>
                <span className="visually-hidden">Remove search</span>
              </button>
            )}
            {status && (
              <button type="button" className="cl-pill bl-pill" onClick={() => pickStatus('')}>
                {statusLabels[status as BillingStatus]} <span aria-hidden="true">×</span>
                <span className="visually-hidden">Remove status filter</span>
              </button>
            )}
          </div>
        )}

        {error && (
          <p className="error" role="alert">
            {error}
          </p>
        )}
        {data && data.items.length === 0 && (
          <EmptyState icon="billing" title={filtered ? 'No accounts match' : 'No practices yet'}>
            {filtered ? (
              <>
                <p>Try another search, or show every status.</p>
                <button type="button" className="secondary" onClick={clearFilters}>
                  Clear filters
                </button>
              </>
            ) : (
              <p>They appear after the Kavanii sync. Use Sync now above to check straight away.</p>
            )}
          </EmptyState>
        )}
        {(!data || data.items.length > 0) && (
          <table className={`responsive core-table bl-table${loading && data ? ' bl-refreshing' : ''}`}>
            <thead>
              <tr>
                <th scope="col" aria-sort={sort === 'name' ? 'ascending' : sort === '-name' ? 'descending' : 'none'}>
                  <button
                    type="button"
                    className={`bl-sort${sort === 'name' || sort === '-name' ? ' on' : ''}`}
                    onClick={() => (setPage(1), setSort(sort === 'name' ? '-name' : 'name'))}
                  >
                    Practice <span aria-hidden="true">{sort === '-name' ? '↓' : sort === 'name' ? '↑' : '↕'}</span>
                  </button>
                </th>
                <th
                  scope="col"
                  aria-sort={sort === 'registered' ? 'descending' : sort === '-registered' ? 'ascending' : 'none'}
                >
                  <button
                    type="button"
                    className={`bl-sort${sort === 'registered' || sort === '-registered' ? ' on' : ''}`}
                    onClick={() => (setPage(1), setSort(sort === 'registered' ? '-registered' : 'registered'))}
                  >
                    Registered{' '}
                    <span aria-hidden="true">{sort === 'registered' ? '↓' : sort === '-registered' ? '↑' : '↕'}</span>
                  </button>
                </th>
                <th scope="col">Status</th>
                <th scope="col" className="num">
                  Practitioners
                </th>
                <th scope="col" className="num" aria-sort={sort === 'mrr' ? 'descending' : 'none'}>
                  <button type="button" className={`bl-sort${sort === 'mrr' ? ' on' : ''}`} onClick={() => (setPage(1), setSort(sort === 'mrr' ? 'name' : 'mrr'))}>
                    MRR <span aria-hidden="true">{sort === 'mrr' ? '↓' : '↕'}</span>
                  </button>
                </th>
                <th scope="col" aria-sort={sort === 'next' ? 'ascending' : 'none'}>
                  <button type="button" className={`bl-sort${sort === 'next' ? ' on' : ''}`} onClick={() => (setPage(1), setSort(sort === 'next' ? 'name' : 'next'))}>
                    What’s next <span aria-hidden="true">{sort === 'next' ? '↑' : '↕'}</span>
                  </button>
                </th>
                <th scope="col" className="cl-go-col">
                  <span className="visually-hidden">Open</span>
                </th>
              </tr>
            </thead>
            {!data ? (
              <SkeletonRows columns={7} />
            ) : (
              <tbody>
                {data.items.map((a) => (
                  <AccountRowView key={a.id} account={a} maxMrr={maxMrr} />
                ))}
              </tbody>
            )}
          </table>
        )}
        {!data && loading && (
          <p className="visually-hidden" role="status">
            Loading accounts…
          </p>
        )}
        {data && pages > 1 && (
          <Pager page={page} pages={pages} total={data.total} noun="accounts" onPage={setPage} disabled={loading} />
        )}
      </section>
    </>
  );
}

function initialsOf(name: string): string {
  return (
    name
      .replace(/\(.*?\)/g, '')
      .split(/\s+/)
      .filter(Boolean)
      .slice(0, 2)
      .map((w) => w[0]!.toUpperCase())
      .join('') || '?'
  );
}

function ago(days: number): string {
  if (days >= 730) return `${Math.floor(days / 365)} years`;
  if (days >= 365) return 'a year';
  if (days >= 60) return `${Math.round(days / 30)} months`;
  return days === 1 ? '1 day' : `${days} days`;
}

/** "Renews 19 Dec · in 16 days", with a tone for how soon it is. */
function nextStep(a: AccountRow): { text: string; when: string | null; tone: string } | null {
  const trial = isTrialStatus(a.status) || a.status === 'trial_expired';
  const date = trial ? a.trialEndsUtc : a.currentPeriodEndUtc;
  if (!date) return null;
  const days = Math.ceil((Date.parse(date) - Date.now()) / dayMs);
  const label = trial ? (days < 0 ? 'Trial ended' : 'Trial ends') : a.cancelAtPeriodEnd ? (days < 0 ? 'Ended' : 'Ends') : 'Renews';
  const when = days < 0 ? `${ago(-days)} ago` : days === 0 ? 'today' : days === 1 ? 'tomorrow' : `in ${ago(days)}`;
  const tone =
    days < 0 ? 'neutral' : a.cancelAtPeriodEnd ? 'bad' : trial ? (days <= 7 ? 'warn' : 'info') : days <= 7 ? 'info' : 'neutral';
  return { text: `${label} ${formatDay(date)}`, when, tone };
}

function AccountRowView({ account: a, maxMrr }: { account: AccountRow; maxMrr: number }) {
  const next = nextStep(a);
  return (
    <tr {...rowLink(`#/billing/accounts/${a.id}`)} className={`core-row-link bl-row bl-tone-${a.status}`}>
      <td data-label="Practice">
        <div className="bl-name">
          <span className="bl-avatar" aria-hidden="true">
            {initialsOf(a.practiceName)}
          </span>
          <span className="bl-name-text">
            <a href={`#/billing/accounts/${a.id}`}>
              <strong>{a.practiceName}</strong>
            </a>
            <span className="muted small">
              {a.planName ?? 'No plan yet'}
              {a.planCode && ` · ${intervalLabel(a.interval)}`}
            </span>
          </span>
        </div>
      </td>
      <td data-label="Registered">
        <span className="bl-registered">
          {a.ownerName || a.ownerEmail ? (
            <span className="bl-registered-who">{a.ownerName || a.ownerEmail}</span>
          ) : (
            <span className="muted">Owner not known yet</span>
          )}
          {a.ownerEmail && a.ownerName && a.ownerName !== a.ownerEmail && (
            <span className="muted small bl-registered-email">{a.ownerEmail}</span>
          )}
          <span className="muted small">{a.registeredUtc ? `Registered ${formatDay(a.registeredUtc)}` : 'Date not synced yet'}</span>
        </span>
      </td>
      <td data-label="Status">
        <StatusBadge status={a.status} />
      </td>
      <td data-label="Practitioners" className="num">
        {a.places}
      </td>
      <td data-label="MRR" className="num">
        <span className="bl-mrr">
          {a.mrrCents > 0 ? <strong>{formatMoney(a.mrrCents)}</strong> : <span className="muted">{formatMoney(0)}</span>}
          {a.mrrCents > 0 && (
            <span className="bl-mrr-bar" aria-hidden="true">
              <span style={{ width: `${(a.mrrCents / maxMrr) * 100}%` }} />
            </span>
          )}
        </span>
      </td>
      <td data-label="What’s next">
        {next ? (
          <span className="bl-next">
            <span>{next.text}</span>
            <span className={`badge ${next.tone}`}>{next.when}</span>
          </span>
        ) : (
          <span className="muted">Nothing scheduled</span>
        )}
      </td>
      <td className="cl-go" aria-hidden="true">
        ›
      </td>
    </tr>
  );
}

/** MRR, ARR, average and where the revenue comes from. */
function RevenuePanel({ summary: s }: { summary: BillingSummary }) {
  const paying = s.active + s.pastDue;
  const plans = s.mrrByPlan ?? [];
  const top = Math.max(1, ...plans.map((p) => p.mrrCents));
  return (
    <section className="card bl-revenue" aria-labelledby="revenue-heading">
      <div className="bl-revenue-main">
        <h2 id="revenue-heading" className="bl-eyebrow">
          Monthly recurring revenue
        </h2>
        <p className="bl-mrr-big">
          {formatMoney(s.mrrCents)} <span>ex GST</span>
        </p>
        <dl className="bl-kpis">
          <div>
            <dt>Yearly run rate</dt>
            <dd>{formatMoney(s.mrrCents * 12)}</dd>
          </div>
          <div>
            <dt>Paying accounts</dt>
            <dd>{paying}</dd>
          </div>
          <div>
            <dt>Average per account</dt>
            <dd>{paying ? formatMoney(Math.round(s.mrrCents / paying)) : '—'}</dd>
          </div>
          <div>
            <dt>Renew in 30 days</dt>
            <dd>{s.renewingIn30Days ?? 0}</dd>
          </div>
        </dl>
      </div>
      <div className="bl-revenue-plans">
        <h3 className="bl-eyebrow">Revenue by plan</h3>
        {plans.length === 0 ? (
          <p className="muted small">No paying accounts yet. Revenue shows here once practices subscribe.</p>
        ) : (
          <ul className="bl-plan-bars">
            {plans.map((p) => (
              <li key={p.planCode ?? 'none'}>
                <span className="bl-plan-name">
                  {p.name}
                  <span className="muted small">
                    {' '}
                    · {p.accounts} {p.accounts === 1 ? 'account' : 'accounts'}
                  </span>
                </span>
                <span className="bl-plan-value">{formatMoney(p.mrrCents)}</span>
                <span className="bl-plan-bar" aria-hidden="true">
                  <span style={{ width: `${(p.mrrCents / top) * 100}%` }} />
                </span>
              </li>
            ))}
          </ul>
        )}
      </div>
    </section>
  );
}

function StatusTiles({
  summary: s,
  status,
  onPick,
}: {
  summary: BillingSummary;
  status: string;
  onPick: (status: string) => void;
}) {
  const by = s.byStatus ?? {};
  const overdue = (by.past_due ?? s.pastDue) + (by.grace_period ?? 0);
  const tiles: { filter: BillingStatus; label: string; value: number; note: string }[] = [
    { filter: 'active', label: 'Paying', value: by.active ?? s.active, note: 'Paying now' },
    { filter: 'trial', label: 'On trial', value: by.trial ?? s.trial, note: 'Not charged yet' },
    {
      filter: 'past_due',
      label: 'Payment overdue',
      value: by.past_due ?? s.pastDue,
      note: overdue ? 'Payment failed: chase these' : 'Nothing overdue',
    },
    { filter: 'grace_period', label: 'Last days to pay', value: by.grace_period ?? s.gracePeriod ?? 0, note: 'Suspended if not paid' },
    { filter: 'suspended', label: 'Suspended', value: by.suspended ?? s.suspended ?? 0, note: 'Unpaid after grace' },
    { filter: 'trial_expired', label: 'Trial ended', value: by.trial_expired ?? s.trialExpired ?? 0, note: 'Didn’t subscribe' },
    { filter: 'cancelled', label: 'Cancelled', value: s.cancelledThisMonth, note: 'This month' },
  ];
  return (
    <div className="bl-tiles" role="group" aria-label="Filter accounts by status">
      {tiles.map((t) => (
        <button
          key={t.filter}
          type="button"
          className={`bl-tile bl-tone-${t.filter}${(t.filter === 'past_due' || t.filter === 'grace_period') && t.value > 0 ? ' alarm' : ''}`}
          aria-pressed={status === t.filter}
          onClick={() => onPick(status === t.filter ? '' : t.filter)}
        >
          <span className="bl-tile-label">
            <span className="bl-dot" aria-hidden="true" />
            {t.label}
          </span>
          <span className="bl-tile-value">{t.value}</span>
          <span className="bl-tile-note">{t.note}</span>
        </button>
      ))}
    </div>
  );
}

function ComingUp({ summary: s, onShow }: { summary: BillingSummary; onShow: (status: string, sort: SortKey) => void }) {
  const items = [
    s.pastDue > 0 && (
      <button key="due" type="button" className="bl-up bad" onClick={() => onShow('past_due', 'next')}>
        <strong>{s.pastDue}</strong> past due: payment failed
      </button>
    ),
    (s.renewingIn30Days ?? 0) > 0 && (
      <button key="renew" type="button" className="bl-up" onClick={() => onShow('active', 'next')}>
        <strong>{s.renewingIn30Days}</strong> renew in the next 30 days
      </button>
    ),
    (s.cancellingAtPeriodEnd ?? 0) > 0 && (
      <button key="cancel" type="button" className="bl-up warn" onClick={() => onShow('active', 'next')}>
        <strong>{s.cancellingAtPeriodEnd}</strong> set to cancel at the end of their period
      </button>
    ),
    (s.trialsEndingIn7Days ?? 0) > 0 && (
      <a key="trials" className="bl-up info" href="#/trials">
        <strong>{s.trialsEndingIn7Days}</strong> trials end in 7 days
      </a>
    ),
  ].filter(Boolean);
  if (items.length === 0) return null;
  return (
    <div className="bl-coming" aria-label="Coming up">
      <span className="bl-eyebrow">Coming up</span>
      {items}
    </div>
  );
}

/** Stripe and the Kavanii practice sync, side by side. */
function Connections({ summary, canAct, onSynced }: { summary: BillingSummary; canAct: boolean; onSynced: () => void }) {
  const [busy, setBusy] = useState(false);
  const [message, setMessage] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);

  async function syncNow() {
    setBusy(true);
    setMessage(null);
    setError(null);
    try {
      const result = await api<KavaniiSyncResult>('/api/billing/sync-kavanii', { method: 'POST' });
      setMessage(
        `Checked ${result.seen} practices in Kavanii: ${result.created} new, ${result.renamed} renamed. Nothing was removed.`,
      );
      onSynced();
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  return (
    <div className="bl-connections">
      <section className={`card bl-conn${summary.stripeConnected ? ' on' : ' off'}`} aria-labelledby="stripe-heading">
        <span className="bl-conn-dot" aria-hidden="true" />
        <div>
          <h2 id="stripe-heading">Stripe {summary.stripeConnected ? 'connected' : 'not connected'}</h2>
          <p className="muted small">
            {summary.stripeConnected
              ? 'Checkout links, invoices, legacy prices and cancelling all work.'
              : 'You can look at accounts, but checkout links, legacy prices, cancelling and invoices need Stripe.'}
          </p>
        </div>
      </section>
      <section className={`card bl-conn${summary.kavaniiConnected ? ' on' : ' off'}`} aria-labelledby="sync-heading">
        <span className="bl-conn-dot" aria-hidden="true" />
        <div className="bl-conn-text">
          <h2 id="sync-heading">Practices from Kavanii</h2>
          <p className="muted small">
            {summary.kavaniiConnected
              ? `Picked up every 15 minutes. Last checked ${formatDate(summary.lastKavaniiSyncUtc)}.`
              : "The Kavanii connection isn't set up on this server, so new practices aren't picked up."}
          </p>
          <div role="status">{message && <p className="notice ok small">{message}</p>}</div>
          {error && (
            <p className="error small" role="alert">
              {error}
            </p>
          )}
        </div>
        {canAct && summary.kavaniiConnected && (
          <button type="button" className="secondary" onClick={syncNow} disabled={busy}>
            {busy ? 'Checking…' : 'Sync now'}
          </button>
        )}
      </section>
    </div>
  );
}

type MoveStep = 'refresh' | 'subscriptions' | 'invoices' | 'customers' | 'credit-notes' | 'payments';

const moveSteps: { key: MoveStep; title: string; help: string; path: string; file: boolean }[] = [
  {
    key: 'refresh',
    title: '1. Refresh from Kavanii',
    help: 'Copies each practice’s status, plan, practitioner count, trial end and old Zoho subscription number from Kavanii. Practices already paying through Stripe are left alone.',
    path: '/api/billing/zoho-move/refresh-from-kavanii',
    file: false,
  },
  {
    key: 'subscriptions',
    title: '2. Zoho subscriptions',
    help: 'In Zoho Billing, open Subscriptions and export them as CSV. This adds when each practice has paid up to (Stripe’s first charge waits for that date), monthly or yearly, and the Stripe customer, so saved cards are reused.',
    path: '/api/billing/zoho-move/subscriptions',
    file: true,
  },
  {
    key: 'invoices',
    title: '3. Zoho invoices',
    help: 'In Zoho Billing, open Invoices and export them as CSV, with the Subscription ID or Customer ID column and the Balance column. Past invoices are kept as history and shown to the owner as “From Zoho”. Nothing is charged. Import a fresh export again just before cut-over: balances are updated.',
    path: '/api/billing/zoho-move/invoices',
    file: true,
  },
  {
    key: 'customers',
    title: '4. Zoho customers',
    help: 'In Zoho Billing, open Customers and export them as CSV. This adds each practice’s ABN, billing address and billing contact. Anything staff have already typed in is kept.',
    path: '/api/billing/zoho-move/customers',
    file: true,
  },
  {
    key: 'credit-notes',
    title: '5. Zoho credit notes',
    help: 'In Zoho Billing, open Credit Notes and export them as CSV, with the Customer ID and Balance columns. Kept as history for finance; owners don’t see them.',
    path: '/api/billing/zoho-move/credit-notes',
    file: true,
  },
  {
    key: 'payments',
    title: '6. Zoho payments',
    help: 'In Zoho Billing, open Payments Received and export them as CSV, with the Customer ID column. Kept as history for the money check below.',
    path: '/api/billing/zoho-move/payments',
    file: true,
  },
];

/** The money check: each practice's Zoho invoices, payments, credit and balance must agree before the cut-over date is set. */
function ZohoReconciliationPanel({ refresh }: { refresh: number }) {
  const [report, setReport] = useState<ZohoReconciliation | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [showAll, setShowAll] = useState(false);

  useEffect(() => {
    let live = true;
    setError(null);
    api<ZohoReconciliation>('/api/billing/zoho-move/reconciliation')
      .then((r) => live && setReport(r))
      .catch((e) => live && setError(errorMessage(e)));
    return () => {
      live = false;
    };
  }, [refresh]);

  if (error) return <p className="error small" role="alert">{error}</p>;
  if (!report) return <p className="muted small">Checking the Zoho figures…</p>;
  if (report.practices === 0) return <p className="muted small">No practices have Zoho details yet. Run the steps above first.</p>;
  const rows = showAll ? report.rows : report.rows.filter((r) => r.issues.length > 0);
  return (
    <div className="zm-recon" data-test="zoho-reconciliation">
      <h3>7. Check the money</h3>
      <p className={`notice small${report.ready ? ' ok' : ''}`} role="status">
        {report.ready
          ? `All ${report.practices} practices agree with Zoho. Finance can now sign off and set the cut-over date.`
          : `${report.blocking} of ${report.practices} practices need fixing before cut-over${report.mismatches ? ` (${report.mismatches} with amounts that don’t agree)` : ''}.`}
      </p>
      <dl className="zm-totals">
        <div><dt>Invoiced</dt><dd>{formatMoney(report.invoicedCents)}</dd></div>
        <div><dt>Paid</dt><dd>{formatMoney(report.paidCents)}</dd></div>
        <div><dt>Credited</dt><dd>{formatMoney(report.creditedCents)}</dd></div>
        <div><dt>Unused credit</dt><dd>{formatMoney(report.unusedCreditCents)}</dd></div>
        <div><dt>Still owed</dt><dd>{formatMoney(report.owedCents)}</dd></div>
      </dl>
      <div className="zm-actions">
        <a className="button secondary" href="/api/billing/zoho-move/reconciliation.csv" download>
          Download for finance (CSV)
        </a>
        <label className="small">
          <input type="checkbox" checked={showAll} onChange={(e) => setShowAll(e.target.checked)} /> Show every practice
        </label>
      </div>
      {rows.length === 0 ? (
        <p className="muted small">Nothing to check.</p>
      ) : (
        <div className="table-wrap">
          <table className="zm-table">
            <caption className="sr-only">Zoho figures by practice</caption>
            <thead>
              <tr>
                <th scope="col">Practice</th>
                <th scope="col">Paid to</th>
                <th scope="col" className="num">Invoiced</th>
                <th scope="col" className="num">Paid</th>
                <th scope="col" className="num">Credit used</th>
                <th scope="col" className="num">Owed</th>
                <th scope="col" className="num">Difference</th>
                <th scope="col">To check</th>
              </tr>
            </thead>
            <tbody>
              {rows.map((r) => (
                <tr key={r.accountId}>
                  <th scope="row"><a href={`#/billing/accounts/${r.accountId}`}>{r.practiceName}</a></th>
                  <td>{r.paidToUtc ? formatDay(r.paidToUtc) : '—'}</td>
                  <td className="num">{formatMoney(r.invoicedCents)}</td>
                  <td className="num">{formatMoney(r.paidCents)}</td>
                  <td className="num">{formatMoney(r.creditedCents - r.unusedCreditCents)}</td>
                  <td className="num">{formatMoney(r.owedCents)}</td>
                  <td className={`num${r.differenceCents ? ' error' : ''}`}>{formatMoney(r.differenceCents)}</td>
                  <td>{r.issues.length ? r.issues.join(', ') : 'Ready'}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
    </div>
  );
}

/** Moving practices off Zoho Billing: six import steps, each previewed before anything is saved, then the money check. Admin only. */
function ZohoMovePanel({ kavaniiConnected, onDone }: { kavaniiConnected: boolean; onDone: () => void }) {
  const [saved, setSaved] = useState(0);
  const [files, setFiles] = useState<Record<string, { name: string; text: string } | undefined>>({});
  const [results, setResults] = useState<Record<string, ZohoMoveResult | undefined>>({});
  const [errors, setErrors] = useState<Record<string, string | undefined>>({});
  const [busy, setBusy] = useState<MoveStep | null>(null);

  async function pick(step: MoveStep, list: FileList | null) {
    const file = list?.[0];
    setResults((r) => ({ ...r, [step]: undefined }));
    setErrors((e) => ({ ...e, [step]: undefined }));
    if (!file) return setFiles((f) => ({ ...f, [step]: undefined }));
    if (file.size > 20 * 1024 * 1024) {
      setErrors((e) => ({ ...e, [step]: 'That file is over 20 MB. Split it and import each part.' }));
      return;
    }
    setFiles((f) => ({ ...f, [step]: { name: file.name, text: '' } }));
    const text = await file.text();
    setFiles((f) => ({ ...f, [step]: { name: file.name, text } }));
  }

  async function run(step: (typeof moveSteps)[number], preview: boolean) {
    setBusy(step.key);
    setErrors((e) => ({ ...e, [step.key]: undefined }));
    try {
      const result = await api<ZohoMoveResult>(step.path, {
        method: 'POST',
        body: { preview, csv: step.file ? files[step.key]?.text ?? '' : undefined },
      });
      setResults((r) => ({ ...r, [step.key]: result }));
      if (!preview) {
        setSaved((n) => n + 1);
        onDone();
      }
    } catch (e) {
      setErrors((x) => ({ ...x, [step.key]: errorMessage(e) }));
    } finally {
      setBusy(null);
    }
  }

  return (
    <section className="card core-card-pad zm" aria-labelledby="zoho-move-heading" data-test="zoho-move">
      <h2 id="zoho-move-heading">Move practices from Zoho</h2>
      <p className="muted small">
        Do these in order. Each one shows what it would change first; nothing is saved until you choose Save. Running a step again
        is safe: it only fills in what’s new.
      </p>
      <ol className="zm-steps">
        {moveSteps.map((step) => {
          const result = results[step.key];
          const file = files[step.key];
          const needsFile = step.file && !file?.text;
          const disabled = busy !== null || needsFile || (step.key === 'refresh' && !kavaniiConnected);
          return (
            <li key={step.key} className="zm-step">
              <h3>{step.title}</h3>
              <p className="muted small">{step.help}</p>
              {step.key === 'refresh' && !kavaniiConnected && (
                <p className="notice small">The Kavanii connection isn’t set up on this server, so this step can’t run.</p>
              )}
              {step.file && (
                <label className="zm-file">
                  <span>CSV file from Zoho</span>
                  <input type="file" accept=".csv,text/csv" onChange={(e) => pick(step.key, e.target.files)} />
                  {file && <span className="muted small">{file.text ? file.name : `Reading ${file.name}…`}</span>}
                </label>
              )}
              <div className="zm-actions">
                <button type="button" className="secondary" disabled={disabled} onClick={() => run(step, true)}>
                  {busy === step.key ? 'Checking…' : 'Preview'}
                </button>
                <button type="button" disabled={disabled || !result?.preview} onClick={() => run(step, false)}
                  title={result?.preview ? '' : 'Preview first'}>
                  {busy === step.key ? 'Saving…' : 'Save'}
                </button>
              </div>
              <div role="status">
                {result && (
                  <p className={`notice small${result.preview ? '' : ' ok'}`}>
                    {result.preview ? 'Preview: ' : 'Saved: '}
                    {result.rows} {step.file ? 'rows' : 'practices'}, {result.matched} matched,{' '}
                    {result.updated} {result.preview ? 'would change' : 'changed'}, {result.skipped} skipped.
                  </p>
                )}
              </div>
              {errors[step.key] && (
                <p className="error small" role="alert">
                  {errors[step.key]}
                </p>
              )}
              {result && result.problems.length > 0 && (
                <details className="zm-problems">
                  <summary>
                    {result.problems.length} {result.problems.length === 1 ? 'thing' : 'things'} to check
                  </summary>
                  <ul>
                    {result.problems.map((p, i) => (
                      <li key={i}>{p}</li>
                    ))}
                  </ul>
                </details>
              )}
            </li>
          );
        })}
      </ol>
      <ZohoReconciliationPanel refresh={saved} />
    </section>
  );
}
