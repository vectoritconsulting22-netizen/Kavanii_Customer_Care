import { useEffect, useState, type FormEvent } from 'react';
import { api, canSeeCustomers, errorMessage, statusLabels, type BillingStatus, type Me } from '../api';
import { StatusBadge } from './Billing';
import { Customer360, useCustomerOptions } from './customers360';
import type { CustomerPage, CustomerRow } from './customersApi';
import './customers.css';

/** "#/customers" is the list; "#/customers/<accountId>" (optionally "/<tab>") is the Customer 360. */
export function CustomersPage({ me, subPath }: { me: Me; subPath: string }) {
  const [id, tab] = subPath.split('/');

  if (!canSeeCustomers(me)) {
    return (
      <>
        <h1>Customers</h1>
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

  const pages = data ? Math.max(1, Math.ceil(data.total / data.pageSize)) : 1;
  const filtered = query || status || specialty || manager;

  return (
    <>
      <h1>Customers</h1>
      <p className="muted">
        Every Kavanii practice, with its contacts, subscription, trial and support history in one place.
      </p>
      <section className="card" aria-labelledby="customers-heading" aria-busy={loading}>
        <h2 id="customers-heading">Customers</h2>
        <form className="toolbar filters" onSubmit={submitSearch} role="search">
          <div className="field inline grow">
            <label htmlFor="customer-search" className="visually-hidden">
              Search by name, ORG number, contact email or phone
            </label>
            <input
              id="customer-search"
              type="search"
              placeholder="Name, ORG number, email or phone"
              value={search}
              onChange={(e) => setSearch(e.target.value)}
            />
            <button type="submit" className="secondary">
              Search
            </button>
          </div>
          <div className="field inline">
            <label htmlFor="customer-status">Status</label>
            <select id="customer-status" value={status} onChange={(e) => filter(setStatus)(e.target.value)}>
              <option value="">All</option>
              {(Object.keys(statusLabels) as BillingStatus[]).map((s) => (
                <option key={s} value={s}>
                  {statusLabels[s]}
                </option>
              ))}
            </select>
          </div>
          <div className="field inline">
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
          <div className="field inline">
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
        </form>

        {error && (
          <p className="error" role="alert">
            {error}
          </p>
        )}
        {loading && !data && <p>Loading customers…</p>}
        {data && data.items.length === 0 && (
          <p>{filtered ? 'No customers match.' : 'No customers yet. Practices appear after the Kavanii sync.'}</p>
        )}
        {data && data.items.length > 0 && (
          <>
            <p className="muted small" role="status">
              {data.total} {data.total === 1 ? 'customer' : 'customers'}.
            </p>
            <table className="responsive">
              <thead>
                <tr>
                  <th scope="col">Org</th>
                  <th scope="col">Name</th>
                  <th scope="col">Specialty</th>
                  <th scope="col">Plan</th>
                  <th scope="col">Status</th>
                  <th scope="col">Account manager</th>
                  <th scope="col">Open tickets</th>
                </tr>
              </thead>
              <tbody>
                {data.items.map((c) => (
                  <CustomerRowView key={c.id} customer={c} />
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

function CustomerRowView({ customer: c }: { customer: CustomerRow }) {
  return (
    <tr>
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
      <td data-label="Open tickets">
        {c.openTickets > 0 ? <span className="badge warn">{c.openTickets}</span> : <span className="muted">0</span>}
      </td>
    </tr>
  );
}
