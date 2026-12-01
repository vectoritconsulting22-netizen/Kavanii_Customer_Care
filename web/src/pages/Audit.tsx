import { useEffect, useState } from 'react';
import { api, errorMessage, formatDate, type AuditPage as Page } from '../api';

const pageSize = 50;

export function AuditPage() {
  const [page, setPage] = useState(1);
  const [actorType, setActorType] = useState('');
  const [data, setData] = useState<Page | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [loading, setLoading] = useState(true);

  useEffect(() => {
    let cancelled = false;
    setLoading(true);
    setError(null);
    const query = new URLSearchParams({ page: String(page), pageSize: String(pageSize) });
    if (actorType) query.set('actorType', actorType);
    api<Page>(`/api/audit?${query}`)
      .then((result) => !cancelled && setData(result))
      .catch((e) => !cancelled && setError(errorMessage(e)))
      .finally(() => !cancelled && setLoading(false));
    return () => {
      cancelled = true;
    };
  }, [page, actorType]);

  const pages = data ? Math.max(1, Math.ceil(data.total / data.pageSize)) : 1;

  return (
    <>
      <h1>Audit log</h1>
      <p className="muted">
        Every sign-in, MFA change, staff change and service call, newest first. Passwords, codes and secrets are never
        recorded.
      </p>

      <section className="card" aria-labelledby="audit-heading" aria-busy={loading}>
        <h2 id="audit-heading" className="visually-hidden">
          Audit events
        </h2>
        <div className="toolbar">
          <div className="field inline">
            <label htmlFor="actor-filter">Show</label>
            <select
              id="actor-filter"
              value={actorType}
              onChange={(e) => {
                setActorType(e.target.value);
                setPage(1);
              }}
            >
              <option value="">Everything</option>
              <option value="staff">Staff actions</option>
              <option value="service">Service API calls</option>
              <option value="system">System actions</option>
            </select>
          </div>
          {data && (
            <p className="muted" role="status">
              {data.total === 0 ? 'No events.' : `${data.total} events · page ${data.page} of ${pages}`}
            </p>
          )}
        </div>

        {error && (
          <p className="error" role="alert">
            {error}
          </p>
        )}
        {loading && !data && <p>Loading the audit log…</p>}

        {data && data.items.length > 0 && (
          <table className="responsive">
            <thead>
              <tr>
                <th scope="col">When</th>
                <th scope="col">Who</th>
                <th scope="col">What</th>
                <th scope="col">Result</th>
                <th scope="col">IP</th>
              </tr>
            </thead>
            <tbody>
              {data.items.map((e) => (
                <tr key={e.id}>
                  <td data-label="When">{formatDate(e.occurredUtc)}</td>
                  <td data-label="Who">
                    {e.actorName ?? e.actorId ?? 'Unknown'}
                    <br />
                    <span className="muted small">{e.actorType}</span>
                  </td>
                  <td data-label="What">
                    <code>{e.action}</code>
                    {e.target && <span className="break"> · {e.target}</span>}
                    {e.detail && (
                      <>
                        <br />
                        <span className="muted small">{e.detail}</span>
                      </>
                    )}
                  </td>
                  <td data-label="Result">{e.status}</td>
                  <td data-label="IP" className="break">
                    {e.ip ?? '—'}
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        )}

        <div className="row pager">
          <button type="button" className="secondary" disabled={page <= 1 || loading} onClick={() => setPage(page - 1)}>
            Newer
          </button>
          <button
            type="button"
            className="secondary"
            disabled={page >= pages || loading}
            onClick={() => setPage(page + 1)}
          >
            Older
          </button>
        </div>
      </section>
    </>
  );
}
