import { Fragment, useEffect, useState, type FormEvent } from 'react';
import { api, canSeeCustomers, errorMessage, statusLabels, type BillingStatus, type Me } from '../api';
import { StatusBadge } from './Billing';
import { Customer360, useCustomerOptions } from './customers360';
import type { CustomerPage, CustomerRow } from './customersApi';
import { EmptyState, PageHeader, Pager, SearchBox, SkeletonRows, rowLink, useDebounced } from './coreUi';
import { initials } from './Support';
import './customers.css';

/** "#/customers" is the list; "#/customers/<accountId>" (optionally "/<tab>") is the Customer 360. */
export function CustomersPage({ me, subPath }: { me: Me; subPath: string }) {
  const [id, tab] = subPath.split('/');

  if (!canSeeCustomers(me)) {
    return (
      <>
        <PageHeader title="Customers" />
        <p className="notice">Your role doesn't include customer records.</p>
      </>
    );
  }

  return id ? <Customer360 me={me} id={id} initialTab={tab} /> : <CustomerList me={me} />;
}

const pageSize = 50;

type SortKey = 'name' | '-name' | 'org' | '-org' | 'newest' | 'oldest' | 'tickets';

const sortLabels: Record<SortKey, string> = {
  name: 'Name A to Z',
  '-name': 'Name Z to A',
  org: 'ORG number, lowest first',
  '-org': 'ORG number, highest first',
  newest: 'Newest first',
  oldest: 'Oldest first',
  tickets: 'Most open tickets',
};

const statusOrder: BillingStatus[] = [
  'active',
  'reactivated',
  'cancellation_scheduled',
  'pending_activation',
  'trial',
  'trial_extended',
  'past_due',
  'grace_period',
  'suspended',
  'trial_expired',
  'cancelled',
];

interface ListFilters {
  search: string;
  status: string;
  specialty: string;
  manager: string;
  sort: SortKey;
  /** Rows grouped by status, in the order of the status tiles, each group sorted as chosen. */
  groupByStatus: boolean;
  page: number;
}

const emptyFilters: ListFilters = { search: '', status: '', specialty: '', manager: '', sort: 'name', groupByStatus: false, page: 1 };
const filtersKey = 'kbo.customers.filters';

/** The filters are kept for this browser tab, so coming back from a Customer 360 lands where you were. */
function savedFilters(): ListFilters {
  try {
    const raw = sessionStorage.getItem(filtersKey);
    return raw ? { ...emptyFilters, ...(JSON.parse(raw) as Partial<ListFilters>) } : emptyFilters;
  } catch {
    return emptyFilters;
  }
}

function CustomerList({ me }: { me: Me }) {
  const options = useCustomerOptions();
  const [data, setData] = useState<CustomerPage | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [loading, setLoading] = useState(true);
  const [f, setF] = useState<ListFilters>(savedFilters);
  const [search, setSearch] = useState(f.search);
  const typed = useDebounced(search.trim(), 300);

  const update = (change: Partial<ListFilters>) => setF((old) => ({ ...old, page: 1, ...change }));

  // Search as you type: the box settles for a moment, then the list follows.
  useEffect(() => {
    if (typed !== f.search) update({ search: typed });
  }, [typed]);

  useEffect(() => {
    try {
      sessionStorage.setItem(filtersKey, JSON.stringify(f));
    } catch {
      // Private mode: nothing to remember.
    }
    let cancelled = false;
    setLoading(true);
    setError(null);
    const params = new URLSearchParams({ page: String(f.page), pageSize: String(pageSize), sort: f.sort });
    if (f.search) params.set('search', f.search);
    if (f.status) params.set('status', f.status);
    if (f.specialty) params.set('specialty', f.specialty);
    if (f.manager) params.set('manager', f.manager);
    if (f.groupByStatus) params.set('group', 'status');
    api<CustomerPage>(`/api/customers?${params}`)
      .then((result) => !cancelled && setData(result))
      .catch((e) => !cancelled && setError(errorMessage(e)))
      .finally(() => !cancelled && setLoading(false));
    return () => {
      cancelled = true;
    };
  }, [f]);

  function submitSearch(event: FormEvent) {
    event.preventDefault();
    update({ search: search.trim() });
  }

  function clearFilters() {
    setSearch('');
    setF({ ...emptyFilters, sort: f.sort, groupByStatus: f.groupByStatus });
  }

  const pages = data ? Math.max(1, Math.ceil(data.total / data.pageSize)) : 1;
  const filtered = !!(f.search || f.status || f.specialty || f.manager);
  const mine = f.manager === 'me';
  const counts = data?.statusCounts ?? null;
  const all = counts ? Object.values(counts).reduce((a, b) => a + b, 0) : null;
  const managerName =
    f.manager === 'me' ? 'Me' : f.manager === 'none' ? 'No one yet' : options?.managers.find((m) => m.id === f.manager)?.name;

  const active: { label: string; clear: () => void }[] = [];
  if (f.search) active.push({ label: `“${f.search}”`, clear: () => (setSearch(''), update({ search: '' })) });
  if (f.status) active.push({ label: statusLabels[f.status as BillingStatus], clear: () => update({ status: '' }) });
  if (f.specialty) active.push({ label: f.specialty, clear: () => update({ specialty: '' }) });
  if (f.manager) active.push({ label: `Manager: ${managerName ?? '…'}`, clear: () => update({ manager: '' }) });

  function sortBy(asc: SortKey, desc: SortKey) {
    update({ sort: f.sort === asc ? desc : asc });
  }

  return (
    <>
      <PageHeader
        title="Customers"
        sub="Every Kavanii practice, with its contacts, subscription, trial and support history in one place."
        actions={
          <button type="button" className={mine ? 'secondary' : 'primary'} aria-pressed={mine} onClick={() => update({ manager: mine ? '' : 'me' })}>
            {mine ? 'Show everyone’s customers' : 'My customers'}
          </button>
        }
      />

      <div className="cl-status" role="group" aria-label="Filter by status">
        <button type="button" className="cl-status-tile all" aria-pressed={!f.status} onClick={() => update({ status: '' })}>
          <span className="cl-status-label">All customers</span>
          <span className="cl-status-value">{all ?? '–'}</span>
          {counts && all ? (
            <span className="cl-mix" aria-hidden="true">
              {statusOrder.map((s) =>
                counts[s] ? <span key={s} className={`tone-${s}`} style={{ flexGrow: counts[s] }} /> : null,
              )}
            </span>
          ) : (
            <span className="cl-mix" aria-hidden="true" />
          )}
        </button>
        {statusOrder.map((s) => (
          <button
            key={s}
            type="button"
            className={`cl-status-tile tone-${s}`}
            aria-pressed={f.status === s}
            onClick={() => update({ status: f.status === s ? '' : s })}
          >
            <span className="cl-status-label">
              <span className="cl-dot" aria-hidden="true" />
              {statusLabels[s]}
            </span>
            <span className="cl-status-value">{counts ? counts[s] ?? 0 : '–'}</span>
            <span className="cl-status-note">
              {counts && all ? `${Math.round(((counts[s] ?? 0) / all) * 100)}% of ${filtered && !f.status ? 'these' : 'all'}` : ' '}
            </span>
          </button>
        ))}
      </div>

      <section className="card core-table-card" aria-labelledby="customers-heading" aria-busy={loading}>
        <h2 id="customers-heading" className="visually-hidden">
          Customers
        </h2>
        <form className="core-toolbar cl-toolbar" onSubmit={submitSearch} role="search">
          <SearchBox
            id="customer-search"
            label="Search by name, ORG number, contact email or phone"
            placeholder="Search name, ORG number, email or phone"
            value={search}
            onChange={setSearch}
            busy={loading && !!data}
          />
          <div className="core-select">
            <label htmlFor="customer-specialty">Specialty</label>
            <select id="customer-specialty" value={f.specialty} onChange={(e) => update({ specialty: e.target.value })}>
              <option value="">All</option>
              {options?.specialties.map((s) => (
                <option key={s} value={s}>
                  {s}
                </option>
              ))}
            </select>
          </div>
          <div className="core-select">
            <label htmlFor="customer-manager">Manager</label>
            <select id="customer-manager" value={f.manager} onChange={(e) => update({ manager: e.target.value })}>
              <option value="">Anyone</option>
              <option value="me">Me ({me.name})</option>
              <option value="none">No one yet</option>
              {options?.managers
                .filter((m) => m.id !== me.id)
                .map((m) => (
                  <option key={m.id} value={m.id}>
                    {m.name}
                  </option>
                ))}
            </select>
          </div>
          <div className="core-select">
            <label htmlFor="customer-sort">Sort</label>
            <select id="customer-sort" value={f.sort} onChange={(e) => update({ sort: e.target.value as SortKey })}>
              {(Object.keys(sortLabels) as SortKey[]).map((k) => (
                <option key={k} value={k}>
                  {sortLabels[k]}
                </option>
              ))}
            </select>
          </div>
          <label className="cl-group-toggle">
            <input type="checkbox" checked={f.groupByStatus} onChange={(e) => update({ groupByStatus: e.target.checked })} />
            Group by status
          </label>
        </form>
        <div className="cl-active">
          {data && (
            <p className="cl-count" role="status">
              <strong>{data.total.toLocaleString('en-AU')}</strong> {data.total === 1 ? 'customer' : 'customers'}
              {filtered ? ' match' : ''}
            </p>
          )}
          {active.map((a) => (
            <button key={a.label} type="button" className="cl-pill" onClick={a.clear} aria-label={`Remove filter ${a.label}`}>
              {a.label}
              <span aria-hidden="true">×</span>
            </button>
          ))}
          {active.length > 1 && (
            <button type="button" className="link-button cl-clear" onClick={clearFilters}>
              Clear all
            </button>
          )}
        </div>

        {error && (
          <p className="error" role="alert">
            {error}
          </p>
        )}
        {data && data.items.length === 0 && (
          <EmptyState icon="customers" title={filtered ? 'No customers match' : 'No customers yet'}>
            {filtered ? (
              <>
                <p>Try a shorter search, or clear the filters to see everyone.</p>
                <button type="button" className="secondary" onClick={clearFilters}>
                  Clear filters
                </button>
              </>
            ) : (
              <p>Practices appear here after the Kavanii sync. Billing can run it from Subscriptions &amp; billing.</p>
            )}
          </EmptyState>
        )}
        {(!data || data.items.length > 0) && (
          <table className={`responsive core-table cl-table${loading && data ? ' cl-refreshing' : ''}`}>
            <thead>
              <tr>
                <SortHeader label="Practice" active={f.sort === 'name' || f.sort === '-name'} desc={f.sort === '-name'} onClick={() => sortBy('name', '-name')} />
                <SortHeader label="ORG" active={f.sort === 'org' || f.sort === '-org'} desc={f.sort === '-org'} onClick={() => sortBy('org', '-org')} />
                <th scope="col">Plan</th>
                <th scope="col">Status</th>
                <th scope="col">Account manager</th>
                <SortHeader label="Open tickets" num active={f.sort === 'tickets'} desc onClick={() => update({ sort: f.sort === 'tickets' ? 'name' : 'tickets' })} />
                <th scope="col" className="cl-go-col">
                  <span className="visually-hidden">Open</span>
                </th>
              </tr>
            </thead>
            {!data ? (
              <SkeletonRows columns={7} />
            ) : (
              <tbody>
                {data.items.map((c, i) => (
                  <Fragment key={c.id}>
                    {f.groupByStatus && (i === 0 || data.items[i - 1].status !== c.status) && (
                      <tr className={`cl-group tone-${c.status}`}>
                        <th scope="rowgroup" colSpan={7}>
                          <span className="cl-dot" aria-hidden="true" />
                          {statusLabels[c.status as BillingStatus] ?? c.status}
                          <span className="cl-group-count">
                            {counts?.[c.status] ?? ''} {counts?.[c.status] === 1 ? 'customer' : 'customers'}
                          </span>
                        </th>
                      </tr>
                    )}
                    <CustomerRowView customer={c} me={me} onManager={(id) => update({ manager: id })} />
                  </Fragment>
                ))}
              </tbody>
            )}
          </table>
        )}
        {!data && loading && <p className="visually-hidden" role="status">Loading customers…</p>}
        {data && pages > 1 && (
          <Pager page={f.page} pages={pages} total={data.total} noun="customers" onPage={(page) => setF({ ...f, page })} disabled={loading} />
        )}
      </section>
    </>
  );
}

function SortHeader({
  label,
  active,
  desc,
  num,
  onClick,
}: {
  label: string;
  active: boolean;
  desc?: boolean;
  num?: boolean;
  onClick: () => void;
}) {
  return (
    <th scope="col" className={num ? 'num' : undefined} aria-sort={active ? (desc ? 'descending' : 'ascending') : 'none'}>
      <button type="button" className={`cl-sort${active ? ' on' : ''}`} onClick={onClick}>
        {label}
        <span className="cl-sort-arrow" aria-hidden="true">
          {active ? (desc ? '↓' : '↑') : '↕'}
        </span>
      </button>
    </th>
  );
}

function CustomerRowView({ customer: c, me, onManager }: { customer: CustomerRow; me: Me; onManager: (id: string) => void }) {
  return (
    <tr {...rowLink(`#/customers/${c.id}`)} className={`core-row-link cl-row tone-${c.status}`}>
      <td data-label="Practice">
        <div className="cl-name">
          <span className={`cl-avatar tone-${c.status}`} aria-hidden="true">
            {initials(c.name)}
          </span>
          <span className="cl-name-text">
            <a href={`#/customers/${c.id}`}>
              <strong>{c.name}</strong>
            </a>
            <span className="muted small">{c.specialty ?? 'Specialty not set'}</span>
          </span>
        </div>
      </td>
      <td data-label="ORG" className="customers-org">
        {c.orgNumberText}
      </td>
      <td data-label="Plan">{c.planName ?? <span className="muted">No plan yet</span>}</td>
      <td data-label="Status">
        <StatusBadge status={c.status} />
      </td>
      <td data-label="Account manager">
        {c.accountManagerId ? (
          <button type="button" className="cl-manager" title="Show only this manager’s customers" onClick={() => onManager(c.accountManagerId === me.id ? 'me' : c.accountManagerId!)}>
            <span className="dk-avatar sm support" aria-hidden="true">
              {initials(c.accountManagerName)}
            </span>
            {c.accountManagerId === me.id ? 'You' : c.accountManagerName}
          </button>
        ) : (
          <span className="cl-unassigned">Unassigned</span>
        )}
      </td>
      <td data-label="Open tickets" className="num">
        {c.openTickets > 0 ? (
          <a className="badge warn" href={`#/customers/${c.id}/tickets`} title="See their tickets">
            {c.openTickets} open
          </a>
        ) : (
          <span className="muted">None</span>
        )}
      </td>
      <td className="cl-go" aria-hidden="true">
        ›
      </td>
    </tr>
  );
}
