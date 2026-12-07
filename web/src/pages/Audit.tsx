import { useEffect, useState } from 'react';
import { api, errorMessage, formatDate, type AuditPage as Page } from '../api';
import { EmptyState, FilterChips, PageHeader, Pager, SearchBox, SkeletonRows } from './coreUi';

function resultTone(status: string): string {
  const s = status.toLowerCase();
  if (s === 'success' || s === 'ok' || s === 'succeeded') return 'ok';
  if (s.includes('fail') || s.includes('denied') || s.includes('error') || s.includes('locked')) return 'bad';
  if (s.includes('warn') || s.includes('pending')) return 'warn';
  return 'neutral';
}

const pageSize = 50;

export function AuditPage() {
  const [page, setPage] = useState(1);
  const [actorType, setActorType] = useState('');
  const [reload, setReload] = useState(0);
  const [data, setData] = useState<Page | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [loading, setLoading] = useState(true);
  const [find, setFind] = useState('');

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
  }, [page, actorType, reload]);

  const pages = data ? Math.max(1, Math.ceil(data.total / data.pageSize)) : 1;
  const needle = find.trim().toLowerCase();
  const rows = (data?.items ?? []).filter(
    (e) =>
      !needle ||
      [e.actorName, e.actorId, e.action, e.target, e.detail, e.status, e.ip]
        .filter(Boolean)
        .some((v) => String(v).toLowerCase().includes(needle)),
  );

  return (
    <>
      <PageHeader
        title="Audit log"
        sub="Every sign-in, MFA change, staff change and service call, newest first. Passwords, codes and secrets are never recorded."
        actions={
          <button
            type="button"
            className="primary"
            disabled={loading}
            onClick={() => {
              setPage(1);
              setReload((r) => r + 1);
            }}
          >
            {loading && data ? 'Loading…' : 'Show the latest'}
          </button>
        }
      />

      <ChainCheck />

      <section className="card core-table-card" aria-labelledby="audit-heading" aria-busy={loading}>
        <h2 id="audit-heading" className="visually-hidden">
          Audit events
        </h2>
        <div className="core-toolbar">
          <SearchBox
            id="audit-find"
            label="Find on this page by person, action, target or IP"
            placeholder="Find on this page"
            value={find}
            onChange={setFind}
          />
          <FilterChips
            label="Show"
            value={actorType}
            onChange={(v) => {
              setActorType(v);
              setPage(1);
            }}
            options={[
              { value: '', label: 'Everything' },
              { value: 'staff', label: 'Staff actions' },
              { value: 'service', label: 'Service API calls' },
              { value: 'system', label: 'System actions' },
            ]}
          />
          {data && (
            <p className="core-toolbar-end" role="status">
              {data.total === 0
                ? 'No events.'
                : needle
                  ? `${rows.length} of ${data.items.length} on this page`
                  : `${data.total} events · page ${data.page} of ${pages}`}
            </p>
          )}
        </div>

        {error && (
          <p className="error" role="alert">
            {error}
          </p>
        )}
        {loading && !data && (
          <p className="visually-hidden" role="status">
            Loading the audit log…
          </p>
        )}

        {data && rows.length === 0 && (
          <EmptyState icon="audit" title={needle ? 'Nothing on this page matches' : 'No events'}>
            {needle ? (
              <p>The search looks at the events on this page only. Try Older, or clear the search.</p>
            ) : (
              <p>Events appear here as staff sign in and make changes.</p>
            )}
          </EmptyState>
        )}

        {(!data || rows.length > 0) && (
          <table className="responsive core-table">
            <thead>
              <tr>
                <th scope="col">When</th>
                <th scope="col">Who</th>
                <th scope="col">What</th>
                <th scope="col">Result</th>
                <th scope="col">IP</th>
              </tr>
            </thead>
            {!data ? (
              <SkeletonRows columns={5} rows={8} />
            ) : (
            <tbody>
              {rows.map((e) => (
                <tr key={e.id}>
                  <td data-label="When" className="audit-when">
                    {formatDate(e.occurredUtc)}
                  </td>
                  <td data-label="Who">
                    {e.actorName ?? e.actorId ?? 'Unknown'}
                    <br />
                    <span className="muted small">{e.actorType}</span>
                  </td>
                  <td data-label="What">
                    <code className="audit-action">{e.action}</code>
                    {e.target && <span className="break"> · {e.target}</span>}
                    {e.detail && (
                      <>
                        <br />
                        <span className="muted small">{e.detail}</span>
                      </>
                    )}
                  </td>
                  <td data-label="Result">
                    <span className={`badge ${resultTone(e.status)}`}>{e.status}</span>
                  </td>
                  <td data-label="IP" className="break audit-ip">
                    {e.ip ?? '—'}
                  </td>
                </tr>
              ))}
            </tbody>
            )}
          </table>
        )}

        <Pager page={page} pages={pages} onPage={setPage} disabled={loading} prevLabel="Newer" nextLabel="Older" />
      </section>
    </>
  );
}

interface ChainState {
  started: boolean;
  startedUtc: string | null;
  startEventId: number | null;
  backfilledRows: number;
  lastVerifiedUtc: string | null;
  lastResult: string | null;
  intact: boolean;
  firstBrokenEventId: number | null;
  firstBrokenReason: string | null;
  sealedRows: number;
  unsealedRows: number;
}

interface ChainReport {
  intact: boolean;
  checkedRows: number;
  firstBrokenEventId: number | null;
  firstBrokenReason: string | null;
}

/** The tamper check: each audit row holds the hash of the row before it, so a changed or removed row shows up here. */
function ChainCheck() {
  const [state, setState] = useState<ChainState | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  async function load() {
    try {
      setState(await api<ChainState>('/api/audit/chain'));
    } catch (e) {
      setError(errorMessage(e));
    }
  }

  useEffect(() => {
    void load();
  }, []);

  async function check() {
    setBusy(true);
    setError(null);
    try {
      await api<ChainReport>('/api/audit/chain/verify', { method: 'POST' });
      await load();
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  return (
    <section className="card" aria-labelledby="chain-heading">
      <h2 id="chain-heading">Tamper check</h2>
      {state && !state.lastResult && <p>Not checked yet. It runs once a day, or press Check now.</p>}
      {state && state.lastResult === 'intact' && (
        <p>
          <span className="badge ok">Chain intact</span> No audit row has been changed or removed. Last checked{' '}
          {formatDate(state.lastVerifiedUtc)}.
        </p>
      )}
      {state && state.lastResult === 'broken' && (
        <p role="alert">
          <span className="badge bad">Broken</span>{' '}
          {state.firstBrokenEventId != null ? `The first broken row is number ${state.firstBrokenEventId}. ` : ''}
          {state.firstBrokenReason} Admins were emailed. Last checked {formatDate(state.lastVerifiedUtc)}.
        </p>
      )}
      {state && state.started && (
        <p className="muted small">
          Started {formatDate(state.startedUtc)} from row {state.startEventId} ({state.backfilledRows} earlier rows sealed as they
          were). {state.sealedRows} rows in the chain{state.unsealedRows > 0 ? `, ${state.unsealedRows} waiting to be added` : ''}.
        </p>
      )}
      {error && (
        <p className="error" role="alert">
          {error}
        </p>
      )}
      <button type="button" className="secondary" disabled={busy} onClick={check}>
        {busy ? 'Checking…' : 'Check now'}
      </button>
    </section>
  );
}
