import { useEffect, useState, type FormEvent } from 'react';
import { api, canSeeCustomers, errorMessage, statusLabels, type BillingStatus, type Me } from '../api';
import { StatusBadge } from './Billing';
import { Customer360, useCustomerOptions } from './customers360';
import type { CustomerPage, CustomerRow } from './customersApi';
import { EmptyState, FilterChips, PageHeader, Pager, SearchBox, SkeletonRows, rowLink, useDebounced } from './coreUi';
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

function CustomerList({ me }: { me: Me }) {
  const options = useCustomerOptions();
  const [data, setData] = useState<CustomerPage | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [loading, setLoading] = useState(true);
  const [search, setSearch] = useState('');
  const [query, setQuery] = useState('');
  const [status, setStatus] = useState('');
  const [specialty, setSpecialty] = useState('');
  const [manager, setManager] = useState('');
  const [page, setPage] = useState(1);
  const typed = useDebounced(search.trim(), 300);

  // Search as you type: the box settles for a moment, then the list follows.
  useEffect(() => {
    if (typed === query) return;
    setPage(1);
    setQuery(typed);
  }, [typed]);

  useEffect(() => {
    let cancelled = false;
    setLoading(true);
    setError(null);
    const params = new URLSearchParams({ page: String(page), pageSize: String(pageSize) });
    if (query) params.set('search', query);
    if (status) params.set('status', status);
    if (specialty) params.set('specialty', specialty);
    if (manager) params.set('manager', manager);
    api<CustomerPage>(`/api/customers?${params}`)
      .then((result) => !cancelled && setData(result))
      .catch((e) => !cancelled && setError(errorMessage(e)))
      .finally(() => !cancelled && setLoading(false));
    return () => {
      cancelled = true;
    };
  }, [page, query, status, specialty, manager]);

  function submitSearch(event: FormEvent) {
    event.preventDefault();
    setPage(1);
    setQuery(search.trim());
  }

  function filter(set: (value: string) => void) {
    return (value: string) => {
      setPage(1);
      set(value);
    };
  }

  function clearFilters() {
    setSearch('');
    setQuery('');
    setStatus('');
    setSpecialty('');
    setManager('');
    setPage(1);
  }

  const pages = data ? Math.max(1, Math.ceil(data.total / data.pageSize)) : 1;
  const filtered = query || status || specialty || manager;
  const mine = manager === 'me';

  return (
    <>
      <PageHeader
        title="Customers"
        sub="Every Kavanii practice, with its contacts, subscription, trial and support history in one place."
        actions={
          <button type="button" className={mine ? 'secondary' : 'primary'} aria-pressed={mine} onClick={() => filter(setManager)(mine ? '' : 'me')}>
            {mine ? 'Show everyone’s customers' : 'My customers'}
          </button>
        }
      />
      <section className="card core-table-card" aria-labelledby="customers-heading" aria-busy={loading}>
        <h2 id="customers-heading" className="visually-hidden">
          Customers
        </h2>
        <form className="core-toolbar" onSubmit={submitSearch} role="search">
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
            <select id="customer-specialty" value={specialty} onChange={(e) => filter(setSpecialty)(e.target.value)}>
              <option value="">All</option>
              {options?.specialties.map((s) => (
                <option key={s} value={s}>
                  {s}
                </option>
              ))}
            </select>
          </div>
          <div className="core-select">
            <label htmlFor="customer-manager">Account manager</label>
            <select id="customer-manager" value={manager} onChange={(e) => filter(setManager)(e.target.value)}>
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
          <FilterChips
            label="Status"
            value={status}
            onChange={filter(setStatus)}
            options={[
              { value: '', label: 'All', count: !status && data ? data.total : null },
              ...(Object.keys(statusLabels) as BillingStatus[]).map((s) => ({
                value: s,
                label: statusLabels[s],
                count: status === s && data ? data.total : null,
              })),
            ]}
          />
          {data && (
            <p className="core-toolbar-end" role="status">
              {data.total} {data.total === 1 ? 'customer' : 'customers'}
              {filtered ? ' match' : ''}
            </p>
          )}
        </form>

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
          <table className="responsive core-table">
            <thead>
              <tr>
                <th scope="col">Org</th>
                <th scope="col">Name</th>
                <th scope="col">Specialty</th>
                <th scope="col">Plan</th>
                <th scope="col">Status</th>
                <th scope="col">Account manager</th>
                <th scope="col" className="num">
                  Open tickets
                </th>
              </tr>
            </thead>
            {!data ? (
              <SkeletonRows columns={7} />
            ) : (
              <tbody>
                {data.items.map((c) => (
                  <CustomerRowView key={c.id} customer={c} />
                ))}
              </tbody>
            )}
          </table>
        )}
        {!data && loading && <p className="visually-hidden" role="status">Loading customers…</p>}
        {data && pages > 1 && (
          <Pager page={page} pages={pages} total={data.total} noun="customers" onPage={setPage} disabled={loading} />
        )}
      </section>
    </>
  );
}

function CustomerRowView({ customer: c }: { customer: CustomerRow }) {
  return (
    <tr {...rowLink(`#/customers/${c.id}`)}>
      <td data-label="Org" className="customers-org">
        {c.orgNumberText}
      </td>
      <td data-label="Name">
        <a href={`#/customers/${c.id}`}>
          <strong>{c.name}</strong>
        </a>
      </td>
      <td data-label="Specialty">{c.specialty ?? <span className="muted">Not set</span>}</td>
      <td data-label="Plan">{c.planName ?? <span className="muted">No plan yet</span>}</td>
      <td data-label="Status">
        <StatusBadge status={c.status} />
      </td>
      <td data-label="Account manager">{c.accountManagerName ?? <span className="muted">No one yet</span>}</td>
      <td data-label="Open tickets" className="num">
        {c.openTickets > 0 ? <span className="badge warn">{c.openTickets}</span> : <span className="muted">0</span>}
      </td>
    </tr>
  );
}
