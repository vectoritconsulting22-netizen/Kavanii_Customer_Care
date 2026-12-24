import { useEffect, useRef, useState, type FormEvent, type ReactNode } from 'react';
import {
  api,
  P,
  can,
  errorMessage,
  formatDate,
  formatDay,
  formatTrialEnd,
  formatMoney,
  intervalLabel,
  isTrialStatus,
  statusLabels,
  type AccountPage,
  type AccountRow,
  type BillingStatus,
  type BillingSummary,
  type KavaniiSyncResult,
  type Me,
  type SubscriptionPolicy,
  type ZohoMoveResult,
  type ZohoReconciliation,
} from '../api';
import { canActOnBilling, StatusBadge } from './Billing';
import { StripeCheckPanel, SubscriptionPolicyCard } from './billingLifecycle';
import { EmptyState, FilterChips, Pager, SearchBox, SkeletonRows, rowLink, useDebounced } from './coreUi';
import './billingAccounts.css';

// The Accounts tab: a compact money summary, status tiles that filter, one filter bar, the list, and the setup and
// health panels (connections, Stripe check, subscription rules, the Zoho move) folded away below it.

const pageSize = 50;

export type SortKey = 'name' | '-name' | 'registered' | '-registered' | 'mrr' | 'next';

const sortLabels: Record<SortKey, string> = {
  name: 'Name A to Z',
  '-name': 'Name Z to A',
  registered: 'Registered, newest first',
  '-registered': 'Registered, oldest first',
  mrr: 'Highest MRR',
  next: 'Next date soonest',
};

const dayMs = 86_400_000;

interface ListFilters {
  search: string;
  status: string;
  sort: SortKey;
  page: number;
}

const emptyFilters: ListFilters = { search: '', status: '', sort: 'name', page: 1 };
const filtersKey = 'kbo.billing.accounts.filters';

/** Filters are kept for this browser tab, so coming back from an account lands where you were. */
function savedFilters(): ListFilters {
  try {
    const raw = sessionStorage.getItem(filtersKey);
    return raw ? { ...emptyFilters, ...(JSON.parse(raw) as Partial<ListFilters>) } : emptyFilters;
  } catch {
    return emptyFilters;
  }
}

type SetupPanel = 'connections' | 'stripe-check' | 'rules' | 'zoho';

export function AccountsView({ me }: { me: Me }) {
  const [summary, setSummary] = useState<BillingSummary | null>(null);
  const [data, setData] = useState<AccountPage | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [loading, setLoading] = useState(true);
  const [f, setF] = useState<ListFilters>(savedFilters);
  const [search, setSearch] = useState(f.search);
  const [reload, setReload] = useState(0);
  const [open, setOpen] = useState<Partial<Record<SetupPanel, boolean>>>({});
  const [mismatches, setMismatches] = useState<number | null>(null);
  const [policy, setPolicy] = useState<SubscriptionPolicy | null>(null);
  const typed = useDebounced(search.trim(), 300);
  const canAct = canActOnBilling(me);

  const update = (change: Partial<ListFilters>) => setF((old) => ({ ...old, page: 1, ...change }));

  // Search as you type, once the box settles.
  useEffect(() => {
    if (typed !== f.search) update({ search: typed });
  }, [typed]);

  useEffect(() => {
    api<BillingSummary>('/api/billing/summary')
      .then(setSummary)
      .catch((e) => setError(errorMessage(e)));
  }, [reload]);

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
    api<AccountPage>(`/api/billing/accounts?${params}`)
      .then((result) => !cancelled && setData(result))
      .catch((e) => !cancelled && setError(errorMessage(e)))
      .finally(() => !cancelled && setLoading(false));
    return () => {
      cancelled = true;
    };
  }, [f, reload]);

  function submitSearch(event: FormEvent) {
    event.preventDefault();
    update({ search: search.trim() });
  }

  const pages = data ? Math.max(1, Math.ceil(data.total / data.pageSize)) : 1;

  function pickStatus(value: string) {
    update({ status: value });
  }

  function show(nextStatus: string, nextSort: SortKey) {
    update({ status: nextStatus, sort: nextSort });
    document.getElementById('accounts-heading')?.scrollIntoView({ behavior: 'smooth', block: 'start' });
  }

  function clearFilters() {
    setSearch('');
    update({ search: '', status: '' });
  }

  function openPanel(panel: SetupPanel) {
    setOpen((o) => ({ ...o, [panel]: true }));
    window.setTimeout(() => document.getElementById(`ba-setup-${panel}`)?.scrollIntoView({ behavior: 'smooth', block: 'start' }), 50);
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
  const filtered = !!(f.search || f.status);
  const openDiffs = mismatches ?? summary?.openMismatches ?? null;

  // Status chips: every status that has accounts, plus the one chosen.
  const chipStatuses = (Object.keys(statusLabels) as BillingStatus[]).filter(
    (s) => f.status === s || (counts[s] ?? 0) > 0,
  );

  return (
    <div className="ba">
      {summary ? (
        <>
          <RevenueSummary summary={summary} />
          <StatusTiles summary={summary} status={f.status} onPick={pickStatus} />
          <HealthStrip
            summary={summary}
            mismatches={openDiffs}
            policy={policy}
            canAct={canAct}
            onOpen={openPanel}
            onSynced={() => setReload((r) => r + 1)}
          />
        </>
      ) : (
        !error && <div className="card ba-summary ba-summary-loading" aria-hidden="true" />
      )}

      <section className="card core-table-card ba-list" aria-labelledby="accounts-heading" aria-busy={loading}>
        <div className="ba-list-head">
          <h2 id="accounts-heading">Accounts</h2>
          <p className="muted small">MRR is the monthly amount excluding GST (annual plans divided by 12).</p>
        </div>
        <form className="ba-filters" onSubmit={submitSearch} role="search">
          <div className="ba-filters-row">
            <SearchBox
              id="account-search"
              label="Search by practice name, owner name or email, practice id or Stripe customer id"
              placeholder="Practice, owner or email"
              value={search}
              onChange={setSearch}
              busy={loading && !!data}
            />
            <div className="core-select ba-sort">
              <label htmlFor="account-sort">Sort</label>
              <select id="account-sort" value={f.sort} onChange={(e) => update({ sort: e.target.value as SortKey })}>
                {(Object.keys(sortLabels) as SortKey[]).map((k) => (
                  <option key={k} value={k}>
                    {sortLabels[k]}
                  </option>
                ))}
              </select>
            </div>
            {filtered && (
              <button type="button" className="secondary ba-clear" onClick={clearFilters}>
                Clear filters
              </button>
            )}
          </div>
          <FilterChips
            label="Status"
            value={f.status}
            onChange={pickStatus}
            options={[
              { value: '', label: 'All', count: summary?.total ?? null },
              ...chipStatuses.map((s) => ({
                value: s,
                label: statusLabels[s],
                count: counts[s] ?? (f.status === s && data ? data.total : null),
              })),
            ]}
          />
          {summary && <ComingUp summary={summary} onShow={show} />}
        </form>
        {data && (
          <div className="ba-count-row">
            <p className="ba-count" role="status">
              <strong>{data.total.toLocaleString('en-AU')}</strong> {data.total === 1 ? 'account' : 'accounts'}
              {filtered ? ' match' : ''}
              {data.items.length > 0 && (
                <span className="muted">
                  {' '}
                  · {formatMoney(data.items.reduce((sum, a) => sum + a.mrrCents, 0))} MRR on this page
                </span>
              )}
            </p>
            {f.search && (
              <button type="button" className="cl-pill ba-pill" onClick={() => (setSearch(''), update({ search: '' }))}>
                “{f.search}” <span aria-hidden="true">×</span>
                <span className="visually-hidden">Remove search</span>
              </button>
            )}
            {f.status && (
              <button type="button" className="cl-pill ba-pill" onClick={() => pickStatus('')}>
                {statusLabels[f.status as BillingStatus] ?? f.status} <span aria-hidden="true">×</span>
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
              <p>They appear after the Kavanii sync. Use Sync now under Connections and checks to check straight away.</p>
            )}
          </EmptyState>
        )}
        {(!data || data.items.length > 0) && (
          <div className="ba-table-wrap">
            <table className={`responsive core-table ba-table${loading && data ? ' ba-refreshing' : ''}`}>
              <thead>
                <tr>
                  <th scope="col" className="ba-col-practice" aria-sort={f.sort === 'name' ? 'ascending' : f.sort === '-name' ? 'descending' : 'none'}>
                    <button
                      type="button"
                      className={`ba-sort-btn${f.sort === 'name' || f.sort === '-name' ? ' on' : ''}`}
                      onClick={() => update({ sort: f.sort === 'name' ? '-name' : 'name' })}
                    >
                      Practice <span aria-hidden="true">{f.sort === '-name' ? '↓' : f.sort === 'name' ? '↑' : '↕'}</span>
                    </button>
                  </th>
                  <th
                    scope="col"
                    className="ba-col-registered"
                    aria-sort={f.sort === 'registered' ? 'descending' : f.sort === '-registered' ? 'ascending' : 'none'}
                  >
                    <button
                      type="button"
                      className={`ba-sort-btn${f.sort === 'registered' || f.sort === '-registered' ? ' on' : ''}`}
                      onClick={() => update({ sort: f.sort === 'registered' ? '-registered' : 'registered' })}
                    >
                      Registered{' '}
                      <span aria-hidden="true">{f.sort === 'registered' ? '↓' : f.sort === '-registered' ? '↑' : '↕'}</span>
                    </button>
                  </th>
                  <th scope="col" className="ba-col-status">Status</th>
                  <th scope="col" className="num ba-col-places">
                    Practitioners
                  </th>
                  <th scope="col" className="num ba-col-mrr" aria-sort={f.sort === 'mrr' ? 'descending' : 'none'}>
                    <button
                      type="button"
                      className={`ba-sort-btn${f.sort === 'mrr' ? ' on' : ''}`}
                      onClick={() => update({ sort: f.sort === 'mrr' ? 'name' : 'mrr' })}
                    >
                      MRR <span aria-hidden="true">{f.sort === 'mrr' ? '↓' : '↕'}</span>
                    </button>
                  </th>
                  <th scope="col" className="ba-col-next" aria-sort={f.sort === 'next' ? 'ascending' : 'none'}>
                    <button
                      type="button"
                      className={`ba-sort-btn${f.sort === 'next' ? ' on' : ''}`}
                      onClick={() => update({ sort: f.sort === 'next' ? 'name' : 'next' })}
                    >
                      What’s next <span aria-hidden="true">{f.sort === 'next' ? '↑' : '↕'}</span>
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
          </div>
        )}
        {!data && loading && (
          <p className="visually-hidden" role="status">
            Loading accounts…
          </p>
        )}
        {data && pages > 1 && (
          <Pager page={f.page} pages={pages} total={data.total} noun="accounts" onPage={(page) => setF((o) => ({ ...o, page }))} disabled={loading} />
        )}
      </section>

      {summary && (
        <section className="ba-setup" aria-labelledby="ba-setup-heading">
          <div className="ba-setup-head">
            <h2 id="ba-setup-heading">Connections and checks</h2>
            <p className="muted small">Set-up and health for billing as a whole. Open a section to look closer.</p>
          </div>
          <SetupSection
            id="connections"
            title="Stripe and Kavanii connections"
            status={
              <>
                <Dot on={summary.stripeConnected} /> Stripe {summary.stripeConnected ? 'connected' : 'not connected'}
                <span className="ba-sep" aria-hidden="true">·</span>
                <Dot on={summary.kavaniiConnected} /> Kavanii {summary.kavaniiConnected ? 'connected' : 'not connected'}
              </>
            }
            open={!!open.connections}
            onToggle={(v) => setOpen((o) => ({ ...o, connections: v }))}
          >
            <Connections summary={summary} canAct={canAct} onSynced={() => setReload((r) => r + 1)} />
          </SetupSection>
          <SetupSection
            id="stripe-check"
            title="Stripe check"
            status={
              openDiffs == null ? (
                <span className="muted">Checking…</span>
              ) : openDiffs > 0 ? (
                <span className="badge warn">
                  {openDiffs} {openDiffs === 1 ? 'difference' : 'differences'} to review
                </span>
              ) : (
                <span className="badge ok">No differences</span>
              )
            }
            open={!!open['stripe-check']}
            onToggle={(v) => setOpen((o) => ({ ...o, 'stripe-check': v }))}
          >
            <StripeCheckPanel canAct={canAct} onLoaded={(d) => setMismatches(d.open.length)} />
          </SetupSection>
          <SetupSection
            id="rules"
            title="Subscription rules"
            status={
              policy ? (
                <span className="muted">
                  {policy.trialDays}-day trial · {policy.graceDays} days’ grace · {policy.trialAiCredits.toLocaleString('en-AU')} trial AI
                  credits
                </span>
              ) : (
                <span className="muted">Loading…</span>
              )
            }
            open={!!open.rules}
            onToggle={(v) => setOpen((o) => ({ ...o, rules: v }))}
          >
            <SubscriptionPolicyCard canEdit={can(me, P.staffEdit)} onLoaded={setPolicy} />
          </SetupSection>
          {can(me, P.staffEdit) && (
            <SetupSection
              id="zoho"
              title="Move practices from Zoho"
              status={<span className="muted">Admin only · six import steps, then the money check</span>}
              open={!!open.zoho}
              onToggle={(v) => setOpen((o) => ({ ...o, zoho: v }))}
            >
              <ZohoMovePanel kavaniiConnected={summary.kavaniiConnected} onDone={() => setReload((r) => r + 1)} />
            </SetupSection>
          )}
        </section>
      )}
    </div>
  );
}

function Dot({ on }: { on: boolean }) {
  return <span className={`ba-dot ${on ? 'on' : 'off'}`} aria-hidden="true" />;
}

/** One folded section of "Connections and checks". The body stays mounted so its data loads for the summary line. */
function SetupSection({
  id,
  title,
  status,
  open,
  onToggle,
  children,
}: {
  id: SetupPanel;
  title: string;
  status: ReactNode;
  open: boolean;
  onToggle: (open: boolean) => void;
  children: ReactNode;
}) {
  const ref = useRef<HTMLDetailsElement>(null);
  return (
    <details
      ref={ref}
      id={`ba-setup-${id}`}
      className="card ba-setup-item"
      open={open}
      onToggle={() => {
        const now = !!ref.current?.open;
        if (now !== open) onToggle(now);
      }}
    >
      <summary>
        <span className="ba-setup-title">{title}</span>
        <span className="ba-setup-status">{status}</span>
        <span className="ba-chevron" aria-hidden="true" />
      </summary>
      <div className="ba-setup-body">{children}</div>
    </details>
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
function nextStep(a: AccountRow): { text: string; day: string; when: string | null; tone: string } | null {
  const trial = isTrialStatus(a.status) || a.status === 'trial_expired';
  const date = trial ? a.trialEndsUtc : a.currentPeriodEndUtc;
  if (!date) return null;
  const days = Math.ceil((Date.parse(date) - Date.now()) / dayMs);
  const label = trial ? (days < 0 ? 'Trial ended' : 'Trial ends') : a.cancelAtPeriodEnd ? (days < 0 ? 'Ended' : 'Ends') : 'Renews';
  const when = days < 0 ? `${ago(-days)} ago` : days === 0 ? 'today' : days === 1 ? 'tomorrow' : `in ${ago(days)}`;
  const tone =
    days < 0 ? 'neutral' : a.cancelAtPeriodEnd ? 'bad' : trial ? (days <= 7 ? 'warn' : 'info') : days <= 7 ? 'info' : 'neutral';
  return { text: label, day: trial ? formatTrialEnd(date) : formatDay(date), when, tone };
}

function AccountRowView({ account: a, maxMrr }: { account: AccountRow; maxMrr: number }) {
  const next = nextStep(a);
  return (
    <tr {...rowLink(`#/billing/accounts/${a.id}`)} className={`core-row-link ba-row ba-tone-${a.status}`}>
      <td data-label="Practice">
        <div className="ba-name">
          <span className="ba-avatar" aria-hidden="true">
            {initialsOf(a.practiceName)}
          </span>
          <span className="ba-name-text">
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
        <span className="ba-registered">
          {a.ownerName || a.ownerEmail ? (
            <span className="ba-registered-who">{a.ownerName || a.ownerEmail}</span>
          ) : (
            <span className="muted">Owner not known yet</span>
          )}
          {a.ownerEmail && a.ownerName && a.ownerName !== a.ownerEmail && (
            <span className="muted small ba-registered-email">{a.ownerEmail}</span>
          )}
          <span className="muted small ba-nowrap">{a.registeredUtc ? `Registered ${formatDay(a.registeredUtc)}` : 'Date not synced yet'}</span>
        </span>
      </td>
      <td data-label="Status">
        <StatusBadge status={a.status} />
      </td>
      <td data-label="Practitioners" className="num">
        {a.places}
      </td>
      <td data-label="MRR" className="num">
        <span className="ba-mrr">
          {a.mrrCents > 0 ? <strong>{formatMoney(a.mrrCents)}</strong> : <span className="muted">{formatMoney(0)}</span>}
          {a.mrrCents > 0 && (
            <span className="ba-mrr-bar" aria-hidden="true">
              <span style={{ width: `${(a.mrrCents / maxMrr) * 100}%` }} />
            </span>
          )}
        </span>
      </td>
      <td data-label="What’s next">
        {next ? (
          <span className="ba-next">
            <span>
              {next.text} <span className="ba-nowrap">{next.day}</span>
            </span>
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

/** MRR, the yearly run rate, paying accounts and revenue by plan, in one short band. */
function RevenueSummary({ summary: s }: { summary: BillingSummary }) {
  const paying = s.active + s.pastDue;
  const plans = s.mrrByPlan ?? [];
  const total = plans.reduce((sum, p) => sum + p.mrrCents, 0) || 1;
  return (
    <section className="card ba-summary" aria-labelledby="revenue-heading">
      <div className="ba-summary-mrr">
        <h2 id="revenue-heading" className="ba-eyebrow">
          Monthly recurring revenue
        </h2>
        <p className="ba-mrr-big">
          {formatMoney(s.mrrCents)} <span>ex GST</span>
        </p>
      </div>
      <dl className="ba-kpis">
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
          <dd>{paying ? formatMoney(Math.round(s.mrrCents / paying)) : <span className="ba-none">none yet</span>}</dd>
        </div>
        <div>
          <dt>Renew in 30 days</dt>
          <dd>{s.renewingIn30Days ?? 0}</dd>
        </div>
      </dl>
      <div className="ba-plans">
        <h3 className="ba-eyebrow">Revenue by plan</h3>
        {plans.length === 0 ? (
          <p className="muted small">No paying accounts yet. Revenue shows here once practices subscribe.</p>
        ) : (
          <>
            <span className="ba-plan-stack" aria-hidden="true">
              {plans.map((p, i) => (
                <span key={p.planCode ?? 'none'} className={`ba-plan-seg s${i % 5}`} style={{ width: `${(p.mrrCents / total) * 100}%` }} />
              ))}
            </span>
            <ul className="ba-plan-list">
              {plans.map((p, i) => (
                <li key={p.planCode ?? 'none'}>
                  <span className={`ba-plan-key s${i % 5}`} aria-hidden="true" />
                  <span className="ba-plan-name">
                    {p.name}
                    <span className="muted">
                      {' '}
                      · {p.accounts} {p.accounts === 1 ? 'account' : 'accounts'}
                    </span>
                  </span>
                  <span className="ba-plan-value">{formatMoney(p.mrrCents)}</span>
                </li>
              ))}
            </ul>
          </>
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
    <div className="ba-tiles" role="group" aria-label="Filter accounts by status">
      {tiles.map((t) => (
        <button
          key={t.filter}
          type="button"
          className={`ba-tile ba-tone-${t.filter}${(t.filter === 'past_due' || t.filter === 'grace_period') && t.value > 0 ? ' alarm' : ''}`}
          aria-pressed={status === t.filter}
          onClick={() => onPick(status === t.filter ? '' : t.filter)}
        >
          <span className="ba-tile-label">
            <span className="ba-tile-dot" aria-hidden="true" />
            {t.label}
          </span>
          <span className="ba-tile-value">{t.value}</span>
          <span className="ba-tile-note">{t.note}</span>
        </button>
      ))}
    </div>
  );
}

/** One line under the tiles: is Stripe and Kavanii connected, and does the Stripe check need a look. */
function HealthStrip({
  summary: s,
  mismatches,
  policy,
  canAct,
  onOpen,
  onSynced,
}: {
  summary: BillingSummary;
  mismatches: number | null;
  policy: SubscriptionPolicy | null;
  canAct: boolean;
  onOpen: (panel: SetupPanel) => void;
  onSynced: () => void;
}) {
  const [busy, setBusy] = useState(false);
  const [message, setMessage] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);
  const sync = useKavaniiSync(onSynced, setBusy, setMessage, setError);
  return (
    <div className="ba-health" aria-label="Connections and checks">
      <button type="button" className={`ba-health-item${s.stripeConnected ? '' : ' warn'}`} onClick={() => onOpen('connections')}>
        <Dot on={s.stripeConnected} /> Stripe {s.stripeConnected ? 'connected' : 'not connected'}
      </button>
      <span className="ba-health-group">
        <button type="button" className={`ba-health-item${s.kavaniiConnected ? '' : ' warn'}`} onClick={() => onOpen('connections')}>
          <Dot on={s.kavaniiConnected} />
          {s.kavaniiConnected ? `Kavanii synced ${formatDate(s.lastKavaniiSyncUtc)}` : 'Kavanii not connected'}
        </button>
        {canAct && s.kavaniiConnected && (
          <button type="button" className="ba-health-action" onClick={sync} disabled={busy} aria-busy={busy}>
            {busy ? 'Checking…' : 'Sync now'}
          </button>
        )}
      </span>
      <button
        type="button"
        className={`ba-health-item${mismatches ? ' warn' : ''}`}
        onClick={() => onOpen('stripe-check')}
      >
        <Dot on={!mismatches} />
        {mismatches == null
          ? 'Stripe check'
          : mismatches > 0
            ? `Stripe check: ${mismatches} ${mismatches === 1 ? 'difference' : 'differences'}`
            : 'Stripe check: no differences'}
      </button>
      <button type="button" className="ba-health-item" onClick={() => onOpen('rules')}>
        Rules{policy ? `: ${policy.trialDays}-day trial, ${policy.graceDays} days’ grace` : ''}
      </button>
      <div className="ba-health-msg" role="status">
        {message && <span className="ba-health-ok">{message}</span>}
      </div>
      {error && (
        <p className="error small ba-health-msg" role="alert">
          {error}
        </p>
      )}
    </div>
  );
}

function useKavaniiSync(
  onSynced: () => void,
  setBusy: (b: boolean) => void,
  setMessage: (m: string | null) => void,
  setError: (e: string | null) => void,
) {
  return async function syncNow() {
    setBusy(true);
    setMessage(null);
    setError(null);
    try {
      const result = await api<KavaniiSyncResult>('/api/billing/sync-kavanii', { method: 'POST' });
      const removed = result.removed ?? 0;
      const restored = result.restored ?? 0;
      setMessage(`Checked ${result.seen} practices in Kavanii: ${result.created} new, ${result.renamed} renamed` +
        (removed > 0 ? `, ${removed} removed (deleted in Kavanii)` : '') +
        (restored > 0 ? `, ${restored} back again` : '') + '.');
      onSynced();
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  };
}

function ComingUp({ summary: s, onShow }: { summary: BillingSummary; onShow: (status: string, sort: SortKey) => void }) {
  const items = [
    s.pastDue > 0 && (
      <button key="due" type="button" className="ba-up bad" onClick={() => onShow('past_due', 'next')}>
        <strong>{s.pastDue}</strong> past due: payment failed
      </button>
    ),
    (s.renewingIn30Days ?? 0) > 0 && (
      <button key="renew" type="button" className="ba-up" onClick={() => onShow('active', 'next')}>
        <strong>{s.renewingIn30Days}</strong> renew in the next 30 days
      </button>
    ),
    (s.cancellingAtPeriodEnd ?? 0) > 0 && (
      <button key="cancel" type="button" className="ba-up warn" onClick={() => onShow('active', 'next')}>
        <strong>{s.cancellingAtPeriodEnd}</strong> set to cancel at the end of their period
      </button>
    ),
    (s.trialsEndingIn7Days ?? 0) > 0 && (
      <a key="trials" className="ba-up info" href="#/trials">
        <strong>{s.trialsEndingIn7Days}</strong> trials end in 7 days
      </a>
    ),
  ].filter(Boolean);
  if (items.length === 0) return null;
  return (
    <div className="ba-coming" role="group" aria-label="Coming up">
      <span className="ba-eyebrow">Coming up</span>
      {items}
    </div>
  );
}

/** Stripe and the Kavanii practice sync, side by side. */
function Connections({ summary, canAct, onSynced }: { summary: BillingSummary; canAct: boolean; onSynced: () => void }) {
  const [busy, setBusy] = useState(false);
  const [message, setMessage] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);
  const syncNow = useKavaniiSync(onSynced, setBusy, setMessage, setError);

  return (
    <div className="ba-connections">
      <section className={`ba-conn${summary.stripeConnected ? ' on' : ' off'}`} aria-labelledby="stripe-heading">
        <Dot on={summary.stripeConnected} />
        <div className="ba-conn-text">
          <h3 id="stripe-heading">Stripe {summary.stripeConnected ? 'connected' : 'not connected'}</h3>
          <p className="muted small">
            {summary.stripeConnected
              ? 'Checkout links, invoices, legacy prices and cancelling all work.'
              : 'You can look at accounts, but checkout links, legacy prices, cancelling and invoices need Stripe.'}
          </p>
        </div>
      </section>
      <section className={`ba-conn${summary.kavaniiConnected ? ' on' : ' off'}`} aria-labelledby="sync-heading">
        <Dot on={summary.kavaniiConnected} />
        <div className="ba-conn-text">
          <h3 id="sync-heading">Practices from Kavanii</h3>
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
    <div className="zm" data-test="zoho-move">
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
    </div>
  );
}
