import { useEffect, useState, type FormEvent } from 'react';
import {
  api,
  errorMessage,
  formatDate,
  formatDay,
  formatMoney,
  intervalLabel,
  statusLabels,
  statusTone,
  type AccountPage,
  type AccountRow,
  type BillingStatus,
  type BillingSummary,
  type KavaniiSyncResult,
  type Me,
} from '../api';
import { AccountView } from './BillingAccount';
import { PlansView } from './BillingPlans';
import { EmptyState, FilterChips, PageHeader, Pager, SearchBox, SkeletonRows, rowLink, useDebounced } from './coreUi';
import './pricing.css';

/** Billing and Admin can act; Support can look. The server enforces the same rule. */
export function canActOnBilling(me: Me): boolean {
  return me.role === 'Admin' || me.role === 'PlatformOwner' || me.role === 'Billing';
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

function AccountsView({ me }: { me: Me }) {
  const [summary, setSummary] = useState<BillingSummary | null>(null);
  const [data, setData] = useState<AccountPage | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [loading, setLoading] = useState(true);
  const [search, setSearch] = useState('');
  const [query, setQuery] = useState('');
  const [status, setStatus] = useState('');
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
    const params = new URLSearchParams({ page: String(page), pageSize: String(pageSize) });
    if (query) params.set('search', query);
    if (status) params.set('status', status);
    api<AccountPage>(`/api/billing/accounts?${params}`)
      .then((result) => !cancelled && setData(result))
      .catch((e) => !cancelled && setError(errorMessage(e)))
      .finally(() => !cancelled && setLoading(false));
    return () => {
      cancelled = true;
    };
  }, [page, query, status, reload]);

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

  const counts: Partial<Record<BillingStatus, number>> = summary
    ? { active: summary.active, trial: summary.trial, past_due: summary.pastDue }
    : {};

  return (
    <>
      {summary && <SummaryCards summary={summary} status={status} onPick={pickStatus} />}
      {summary && !summary.stripeConnected && (
        <p className="notice" role="status">
          Billing isn't connected to Stripe on this server. You can look at accounts, but anything that needs Stripe
          (checkout links, legacy prices, cancelling, invoices) won't work until it is.
        </p>
      )}
      {summary && (
        <KavaniiSyncCard
          summary={summary}
          canAct={canActOnBilling(me)}
          onSynced={() => setReload((r) => r + 1)}
        />
      )}

      <section className="card core-table-card" aria-labelledby="accounts-heading" aria-busy={loading}>
        <div className="core-card-pad">
          <h2 id="accounts-heading" className="billing-table-title">
            Accounts
          </h2>
        </div>
        <form className="core-toolbar" onSubmit={submitSearch} role="search">
          <SearchBox
            id="account-search"
            label="Search by practice name, practice id or Stripe customer id"
            placeholder="Search practice name or id"
            value={search}
            onChange={setSearch}
            busy={loading && !!data}
          />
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

        {error && (
          <p className="error" role="alert">
            {error}
          </p>
        )}
        {data && data.items.length === 0 && (
          <EmptyState icon="billing" title={query || status ? 'No accounts match' : 'No practices yet'}>
            {query || status ? (
              <>
                <p>Try another search, or show every status.</p>
                <button
                  type="button"
                  className="secondary"
                  onClick={() => {
                    setSearch('');
                    setQuery('');
                    pickStatus('');
                  }}
                >
                  Clear filters
                </button>
              </>
            ) : (
              <p>They appear after the Kavanii sync. Use Sync now above to check straight away.</p>
            )}
          </EmptyState>
        )}
        {data && data.items.length > 0 && (
          <p className="muted small core-card-pad billing-count" role="status">
            {data.total} {data.total === 1 ? 'account' : 'accounts'}. MRR is the monthly amount excluding GST (annual
            plans divided by 12).
          </p>
        )}
        {(!data || data.items.length > 0) && (
          <table className="responsive core-table">
            <thead>
              <tr>
                <th scope="col">Practice</th>
                <th scope="col">Status</th>
                <th scope="col">Plan</th>
                <th scope="col" className="num">
                  Places
                </th>
                <th scope="col" className="num">
                  MRR
                </th>
                <th scope="col">Trial ends or next period</th>
              </tr>
            </thead>
            {!data ? (
              <SkeletonRows columns={6} />
            ) : (
              <tbody>
                {data.items.map((a) => (
                  <AccountRowView key={a.id} account={a} />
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

function AccountRowView({ account: a }: { account: AccountRow }) {
  const nextDate =
    a.status === 'trial' || a.status === 'trial_expired'
      ? a.trialEndsUtc && `Trial ends ${formatDay(a.trialEndsUtc)}`
      : a.currentPeriodEndUtc && `${a.cancelAtPeriodEnd ? 'Ends' : 'Renews'} ${formatDay(a.currentPeriodEndUtc)}`;
  return (
    <tr {...rowLink(`#/billing/accounts/${a.id}`)}>
      <td data-label="Practice">
        <a href={`#/billing/accounts/${a.id}`}>
          <strong>{a.practiceName}</strong>
        </a>
      </td>
      <td data-label="Status">
        <StatusBadge status={a.status} />
      </td>
      <td data-label="Plan">
        {a.planName ?? 'No plan yet'}
        {a.planCode && <span className="muted small"> · {intervalLabel(a.interval)}</span>}
      </td>
      <td data-label="Places" className="num">
        {a.places}
      </td>
      <td data-label="MRR" className="num">
        {a.mrrCents > 0 ? formatMoney(a.mrrCents) : <span className="muted">{formatMoney(a.mrrCents)}</span>}
      </td>
      <td data-label="Trial ends or next period">{nextDate || <span className="muted">None</span>}</td>
    </tr>
  );
}

function SummaryCards({
  summary,
  status,
  onPick,
}: {
  summary: BillingSummary;
  status: string;
  onPick: (status: string) => void;
}) {
  const cards: { label: string; value: string | number; filter: string | null; hint: string; tone?: string }[] = [
    { label: 'MRR (ex GST)', value: formatMoney(summary.mrrCents), filter: '', hint: 'All accounts' },
    { label: 'Active', value: summary.active, filter: 'active', hint: 'Paying now' },
    { label: 'On trial', value: summary.trial, filter: 'trial', hint: 'Not charged yet' },
    {
      label: 'Past due',
      value: summary.pastDue,
      filter: 'past_due',
      hint: summary.pastDue ? 'Payment failed, chase these' : 'None past due',
      tone: summary.pastDue ? 'bad' : 'ok',
    },
    { label: 'Cancelled this month', value: summary.cancelledThisMonth, filter: 'cancelled', hint: 'Show cancelled' },
  ];
  return (
    <ul className="stats billing-stats" aria-label="Billing summary">
      {cards.map((c) => (
        <li key={c.label}>
          <button
            type="button"
            className="stat billing-stat"
            aria-pressed={c.filter === status}
            onClick={() => onPick(c.filter ?? '')}
          >
            <span className="stat-label">{c.label}</span>
            <span className="stat-value">{c.value}</span>
            <span className={`stat-sub dash-hint${c.tone ? ` ${c.tone}` : ''}`}>{c.hint}</span>
          </button>
        </li>
      ))}
    </ul>
  );
}

function KavaniiSyncCard({
  summary,
  canAct,
  onSynced,
}: {
  summary: BillingSummary;
  canAct: boolean;
  onSynced: () => void;
}) {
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
    <section className="card billing-sync" aria-labelledby="sync-heading">
      <div className="billing-sync-text">
      <h2 id="sync-heading">Practices from Kavanii</h2>
      <p className="muted small">
        {summary.kavaniiConnected
          ? `New practices are picked up from Kavanii every 15 minutes. Last checked: ${formatDate(summary.lastKavaniiSyncUtc)}.`
          : "The Kavanii connection isn't set up on this server, so new practices aren't being picked up."}
      </p>
      </div>
      {canAct && summary.kavaniiConnected && (
        <button type="button" className="secondary" onClick={syncNow} disabled={busy}>
          {busy ? 'Checking Kavanii…' : 'Sync now'}
        </button>
      )}
      <div role="status" className="billing-sync-status">
        {message && <p className="notice ok">{message}</p>}
      </div>
      {error && (
        <p className="error billing-sync-status" role="alert">
          {error}
        </p>
      )}
    </section>
  );
}
