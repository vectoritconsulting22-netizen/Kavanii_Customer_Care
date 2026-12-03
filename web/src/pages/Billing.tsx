import { useEffect, useState, type FormEvent } from 'react';
import { api, P, can, errorMessage, formatDate, formatDay, formatMoney, intervalLabel, statusLabels, statusTone, type AccountPage, type AccountRow, type BillingStatus, type BillingSummary, type KavaniiSyncResult, type Me } from '../api';
import { AccountView } from './BillingAccount';
import { PlansView } from './BillingPlans';
import { EmptyState, FilterChips, PageHeader, Pager, SearchBox, SkeletonRows, rowLink, useDebounced } from './coreUi';
import './pricing.css';
import './customers.css';

/** Billing and Admin can act; Support can look. The server enforces the same rule. */
export function canActOnBilling(me: Me): boolean {
  return can(me, P.billingEdit);
}

export function BillingPage({ me, subPath }: { me: Me; subPath: string }) {
  const [section, id] = subPath.split('/');
  const view = section === 'plans' ? 'plans' : section === 'accounts' && id ? 'account' : 'accounts';

  return (
    <>
      <PageHeader
        title="Billing"
        sub={
          view === 'plans'
            ? 'Plans, add-ons, promotions and the rules every subscription follows.'
            : 'Every practice’s subscription, what it pays each month and what needs a look.'
        }
        actions={
          view === 'accounts' ? (
            <a className="core-button" href="#/billing/plans">
              Plans and pricing
            </a>
          ) : undefined
        }
      />
      <nav aria-label="Billing" className="tabs">
        <a href="#/billing" aria-current={view !== 'plans' ? 'page' : undefined}>
          Accounts
        </a>
        <a href="#/billing/plans" aria-current={view === 'plans' ? 'page' : undefined}>
          Plans
        </a>
      </nav>
      {!canActOnBilling(me) && (
        <p className="notice billing-readonly">You can look at billing. Only Billing staff and Admins can make changes.</p>
      )}
      {view === 'accounts' && <AccountsView me={me} />}
      {view === 'account' && <AccountView me={me} id={id} />}
      {view === 'plans' && <PlansView me={me} />}
    </>
  );
}

export function StatusBadge({ status }: { status: BillingStatus }) {
  return <span className={`badge ${statusTone[status]}`}>{statusLabels[status]}</span>;
}

const pageSize = 50;

type SortKey = 'name' | '-name' | 'mrr' | 'next';

const sortLabels: Record<SortKey, string> = {
  name: 'Name A to Z',
  '-name': 'Name Z to A',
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
    ? {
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
            label="Search by practice name, practice id or Stripe customer id"
            placeholder="Search practice name, id or Stripe customer"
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
                <th scope="col">Status</th>
                <th scope="col" className="num">
                  Places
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
              <SkeletonRows columns={6} />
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
  const trial = a.status === 'trial' || a.status === 'trial_expired';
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
      <td data-label="Status">
        <StatusBadge status={a.status} />
      </td>
      <td data-label="Places" className="num">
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
  const tiles: { filter: BillingStatus; label: string; value: number; note: string }[] = [
    { filter: 'active', label: 'Active', value: s.active, note: 'Paying now' },
    { filter: 'trial', label: 'On trial', value: s.trial, note: 'Not charged yet' },
    {
      filter: 'past_due',
      label: 'Past due',
      value: s.pastDue,
      note: s.pastDue ? 'Payment failed: chase these' : 'Nothing overdue',
    },
    { filter: 'trial_expired', label: 'Trial ended', value: s.trialExpired ?? 0, note: 'Didn’t subscribe' },
    { filter: 'cancelled', label: 'Cancelled', value: s.cancelledThisMonth, note: 'This month' },
  ];
  return (
    <div className="bl-tiles" role="group" aria-label="Filter accounts by status">
      {tiles.map((t) => (
        <button
          key={t.filter}
          type="button"
          className={`bl-tile bl-tone-${t.filter}${t.filter === 'past_due' && t.value > 0 ? ' alarm' : ''}`}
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
