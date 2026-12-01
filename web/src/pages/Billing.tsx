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

/** Billing and Admin can act; Support can look. The server enforces the same rule. */
export function canActOnBilling(me: Me): boolean {
  return me.role === 'Admin' || me.role === 'PlatformOwner' || me.role === 'Billing';
}

export function BillingPage({ me, subPath }: { me: Me; subPath: string }) {
  const [section, id] = subPath.split('/');
  const view = section === 'plans' ? 'plans' : section === 'accounts' && id ? 'account' : 'accounts';

  return (
    <>
      <h1>Billing</h1>
      <nav aria-label="Billing" className="tabs">
        <a href="#/billing" aria-current={view !== 'plans' ? 'page' : undefined}>
          Accounts
        </a>
        <a href="#/billing/plans" aria-current={view === 'plans' ? 'page' : undefined}>
          Plans
        </a>
      </nav>
      {!canActOnBilling(me) && (
        <p className="notice">You can look at billing. Only Billing staff and Admins can make changes.</p>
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

  return (
    <>
      {summary && <SummaryCards summary={summary} />}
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

      <section className="card" aria-labelledby="accounts-heading" aria-busy={loading}>
        <h2 id="accounts-heading">Accounts</h2>
        <form className="toolbar filters" onSubmit={submitSearch} role="search">
          <div className="field inline grow">
            <label htmlFor="account-search" className="visually-hidden">
              Search by practice name, practice id or Stripe customer id
            </label>
            <input
              id="account-search"
              type="search"
              placeholder="Practice name or id"
              value={search}
              onChange={(e) => setSearch(e.target.value)}
            />
            <button type="submit" className="secondary">
              Search
            </button>
          </div>
          <div className="field inline">
            <label htmlFor="status-filter">Status</label>
            <select
              id="status-filter"
              value={status}
              onChange={(e) => {
                setPage(1);
                setStatus(e.target.value);
              }}
            >
              <option value="">All</option>
              {(Object.keys(statusLabels) as BillingStatus[]).map((s) => (
                <option key={s} value={s}>
                  {statusLabels[s]}
                </option>
              ))}
            </select>
          </div>
        </form>

        {error && (
          <p className="error" role="alert">
            {error}
          </p>
        )}
        {loading && !data && <p>Loading accounts…</p>}
        {data && data.items.length === 0 && (
          <p>{query || status ? 'No accounts match.' : 'No practices yet. They appear after the Kavanii sync.'}</p>
        )}
        {data && data.items.length > 0 && (
          <>
            <p className="muted small" role="status">
              {data.total} {data.total === 1 ? 'account' : 'accounts'}. MRR is the monthly amount excluding GST (annual
              plans divided by 12).
            </p>
            <table className="responsive">
              <thead>
                <tr>
                  <th scope="col">Practice</th>
                  <th scope="col">Status</th>
                  <th scope="col">Plan</th>
                  <th scope="col">Places</th>
                  <th scope="col">MRR</th>
                  <th scope="col">Trial ends or next period</th>
                </tr>
              </thead>
              <tbody>
                {data.items.map((a) => (
                  <AccountRowView key={a.id} account={a} />
                ))}
              </tbody>
            </table>
          </>
        )}
        {data && pages > 1 && (
          <div className="row pager">
            <button type="button" className="secondary" disabled={page <= 1} onClick={() => setPage((p) => p - 1)}>
              Previous
            </button>
            <span>
              Page {page} of {pages}
            </span>
            <button type="button" className="secondary" disabled={page >= pages} onClick={() => setPage((p) => p + 1)}>
              Next
            </button>
          </div>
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
    <tr>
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
      <td data-label="Places">{a.places}</td>
      <td data-label="MRR">{formatMoney(a.mrrCents)}</td>
      <td data-label="Trial ends or next period">{nextDate || <span className="muted">None</span>}</td>
    </tr>
  );
}

function SummaryCards({ summary }: { summary: BillingSummary }) {
  const cards = [
    { label: 'MRR (ex GST)', value: formatMoney(summary.mrrCents) },
    { label: 'Active', value: summary.active },
    { label: 'On trial', value: summary.trial },
    { label: 'Past due', value: summary.pastDue },
    { label: 'Cancelled this month', value: summary.cancelledThisMonth },
  ];
  return (
    <ul className="stats" aria-label="Billing summary">
      {cards.map((c) => (
        <li key={c.label} className="stat">
          <span className="stat-label">{c.label}</span>
          <span className="stat-value">{c.value}</span>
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
    <section className="card" aria-labelledby="sync-heading">
      <h2 id="sync-heading">Practices from Kavanii</h2>
      <p>
        {summary.kavaniiConnected
          ? `New practices are picked up from Kavanii every 15 minutes. Last checked: ${formatDate(summary.lastKavaniiSyncUtc)}.`
          : "The Kavanii connection isn't set up on this server, so new practices aren't being picked up."}
      </p>
      {canAct && summary.kavaniiConnected && (
        <button type="button" className="secondary" onClick={syncNow} disabled={busy}>
          {busy ? 'Checking Kavanii…' : 'Sync now'}
        </button>
      )}
      <div role="status">{message && <p className="notice">{message}</p>}</div>
      {error && (
        <p className="error" role="alert">
          {error}
        </p>
      )}
    </section>
  );
}
