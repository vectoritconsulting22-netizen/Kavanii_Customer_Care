import { useEffect, useState } from 'react';
import { api, P, can, canSeeCustomers, errorMessage, formatDate, formatMoney, type KavaniiConnection, type Me } from '../api';
import type { AttentionItem, Dashboard, DashboardMoney, PlanRevenue } from './dashboardApi';
import { PageHeader, Skeleton } from './coreUi';
import { Icon, type IconName } from './shellIcons';
import { MarketingProgressCard, ScorecardSummaryCard } from './homeMarketing';
import './dashboard.css';

export function Home({ me }: { me: Me }) {
  const sees = canSeeCustomers(me);
  return (
    <>
      <PageHeader
        title={`Hello, ${me.name.split(' ')[0]}`}
        sub={
          sees
            ? 'Revenue, trials and support at a glance. Select any tile to open the list behind it.'
            : 'Your Back Office home. Use the menu to get to your work.'
        }
        actions={
          sees ? (
            <a className="core-button primary" href="#/customers">
              Find a customer
            </a>
          ) : undefined
        }
      />
      {sees ? (
        <ExecutiveDashboard />
      ) : (
        <p className="muted">The dashboard isn't part of your role. Use the menu to get to your work.</p>
      )}
      {can(me, P.marketingView) && <MarketingProgressCard />}
      {can(me, P.marketingView) && <ScorecardSummaryCard />}
      {can(me, P.connectionsView) && <KavaniiStatus />}
    </>
  );
}

const countFormat = new Intl.NumberFormat('en-AU');

function count(n: number): string {
  return countFormat.format(n);
}

function percent(value: number | null): string {
  return value === null ? 'No data' : `${value.toFixed(1)}%`;
}

/** Whole dollars for the big tiles: "$24,083". */
function dollars(cents: number): string {
  return new Intl.NumberFormat('en-AU', { style: 'currency', currency: 'AUD', maximumFractionDigits: 0 }).format(
    Math.round(cents / 100),
  );
}

function plural(n: number, one: string, many: string): string {
  return `${count(n)} ${n === 1 ? one : many}`;
}

interface Tile {
  label: string;
  value: string;
  sub?: string;
  href: string;
  title?: string;
  icon?: IconName;
  /** Colours the hint line: warn when something needs a look, ok when all is well. */
  tone?: 'ok' | 'warn' | 'bad';
}

function Tiles({ tiles, label, large }: { tiles: Tile[]; label: string; large?: boolean }) {
  return (
    <ul className={`stats dash-stats${large ? ' large' : ''}`} aria-label={label}>
      {tiles.map((t) => (
        <li key={t.label}>
          <a className="stat dash-tile" href={t.href} title={t.title}>
            <span className="dash-tile-top">
              <span className="stat-label">{t.label}</span>
              {t.icon && (
                <span className="dash-tile-icon" aria-hidden="true">
                  <Icon name={t.icon} size={16} />
                </span>
              )}
            </span>
            <span className="stat-value">{t.value}</span>
            {t.sub && <span className={`stat-sub dash-hint${t.tone ? ` ${t.tone}` : ''}`}>{t.sub}</span>}
            <span className="dash-tile-go" aria-hidden="true">
              <Icon name="chevron-right" size={16} />
            </span>
          </a>
        </li>
      ))}
    </ul>
  );
}

function ExecutiveDashboard() {
  const [data, setData] = useState<Dashboard | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [loading, setLoading] = useState(true);

  async function load() {
    setLoading(true);
    setError(null);
    try {
      setData(await api<Dashboard>('/api/dashboard'));
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setLoading(false);
    }
  }

  useEffect(() => {
    void load();
  }, []);

  if (loading && !data)
    return (
      <div aria-busy="true">
        <p className="visually-hidden" role="status">
          Loading the dashboard…
        </p>
        <ul className="stats dash-stats" aria-hidden="true">
          {[0, 1, 2, 3].map((i) => (
            <li key={i} className="stat dash-tile-skel">
              <Skeleton lines={3} label="" />
            </li>
          ))}
        </ul>
      </div>
    );
  if (error && !data)
    return (
      <div className="card">
        <p className="error" role="alert">
          {error}
        </p>
        <button type="button" className="secondary" onClick={load}>
          Try again
        </button>
      </div>
    );
  if (!data) return null;

  const { customers, support, money } = data;
  const trialsTile: Tile = {
    label: 'Active trials',
    value: count(customers.activeTrials),
    sub: `${count(customers.trialsEndingIn7Days)} end within 7 days`,
    href: '#/trials',
    icon: 'trials',
    tone: customers.trialsEndingIn7Days > 0 ? 'warn' : undefined,
  };
  const ticketsTile: Tile = {
    label: 'Open tickets',
    value: count(support.openTickets),
    sub: `${count(support.waitingOnUs)} waiting on us`,
    href: '#/support',
    icon: 'support',
    tone: support.waitingOnUs > 0 ? 'warn' : 'ok',
  };

  return (
    <div aria-busy={loading}>
      {money ? (
        <>
          <Tiles
            label="Revenue and activity"
            large
            tiles={[
              {
                label: 'MRR',
                value: dollars(money.mrrCents),
                sub: `${plural(money.payingAccounts, 'paying account', 'paying accounts')}, ex GST`,
                href: '#/billing',
                icon: 'billing',
              },
              { label: 'ARR', value: dollars(money.arrCents), sub: 'MRR × 12', href: '#/billing', icon: 'insights' },
              trialsTile,
              ticketsTile,
            ]}
          />
          <Tiles label="Health" tiles={moneyHealthTiles(money)} />
        </>
      ) : (
        <Tiles
          label="Customers and support"
          large
          tiles={[
            trialsTile,
            {
              label: 'Trials ending this week',
              value: count(customers.trialsEndingIn7Days),
              sub: 'Worth a call before they end',
              href: '#/trials',
              icon: 'trials',
            },
            ticketsTile,
            {
              label: 'Waiting on us',
              value: count(support.waitingOnUs),
              sub: 'Customer spoke last, over 4 hours ago',
              href: '#/support',
              icon: 'chats',
              tone: support.waitingOnUs > 0 ? 'warn' : 'ok',
            },
          ]}
        />
      )}

      <div className={`dash-lower${data.revenueByPlan ? '' : ' single'}`}>
        {data.revenueByPlan && (
          <section className="card" aria-labelledby="by-plan-heading">
            <div className="core-card-head">
              <h2 id="by-plan-heading">MRR by plan</h2>
              <a className="dash-more" href="#/billing/plans">
                Plans
              </a>
            </div>
            <PlanBars plans={data.revenueByPlan} />
          </section>
        )}
        <section className="card" aria-labelledby="attention-heading">
          <div className="core-card-head">
            <h2 id="attention-heading">Needs attention</h2>
            {data.attention.length > 0 && (
              <span className="badge warn">{count(data.attention.reduce((n, a) => n + a.count, 0))}</span>
            )}
          </div>
          {data.attention.length === 0 ? (
            <p className="dash-clear">
              <span className="badge ok">All clear</span> Nothing needs attention right now.
            </p>
          ) : (
            <ul className="attention">
              {data.attention.map((a) => (
                <li key={a.key}>
                  <a href={a.link}>
                    <span className="attention-icon" aria-hidden="true">
                      <Icon name={attentionIcon(a)} size={18} />
                    </span>
                    <span className="attention-text">{a.text}</span>
                    <span className="attention-count" aria-hidden="true">
                      {count(a.count)}
                    </span>
                    <span className="attention-go" aria-hidden="true">
                      <Icon name="chevron-right" size={16} />
                    </span>
                  </a>
                </li>
              ))}
            </ul>
          )}
        </section>
      </div>

      {money && (
        <details className="small muted dash-how">
          <summary>How these are worked out</summary>
          <ul>
            <li>MRR counts active and past-due accounts, ex GST. Annual plans count as a twelfth a month.</li>
            <li>{money.churn.note}</li>
            <li>{money.trialConversion.note}</li>
            <li>{money.gst.note}</li>
          </ul>
        </details>
      )}
      <p className="small muted dash-updated">
        Updated {formatDate(data.generatedUtc)}.{' '}
        <button type="button" className="link" onClick={load} disabled={loading}>
          {loading ? 'Refreshing…' : 'Refresh'}
        </button>
      </p>
    </div>
  );
}

function attentionIcon(a: AttentionItem): IconName {
  if (a.key.includes('payment')) return 'billing';
  if (a.key.includes('trial')) return 'trials';
  if (a.key.includes('waiting') || a.link.includes('support')) return 'support';
  if (a.key.includes('kavanii')) return 'technical';
  return 'help';
}

function moneyHealthTiles(money: DashboardMoney): Tile[] {
  const { failedPayments, churn, trialConversion, gst } = money;
  return [
    {
      label: 'Failed payments',
      value: count(failedPayments.count),
      sub: failedPayments.count ? `${formatMoney(failedPayments.mrrCents)} MRR at risk` : 'None past due',
      href: '#/billing',
      icon: 'billing',
      tone: failedPayments.count ? 'bad' : 'ok',
    },
    {
      label: 'Churn, 30 days',
      value: percent(churn.ratePercent),
      sub: `${count(churn.cancelled)} of ${count(churn.activeAtStart)} cancelled (approx.)`,
      href: '#/billing',
      title: churn.note,
      icon: 'customers',
    },
    {
      label: 'Trial conversion, 90 days',
      value: percent(trialConversion.ratePercent),
      sub: `${count(trialConversion.converted)} of ${count(trialConversion.leftTrial)} converted (approx.)`,
      href: '#/trials',
      title: trialConversion.note,
      icon: 'trials',
    },
    {
      label: 'GST this quarter',
      value: dollars(gst.estimatedCents),
      sub: `Estimated, ${gst.quarter}`,
      href: '#/billing',
      title: gst.note,
      icon: 'audit',
    },
  ];
}

function PlanBars({ plans }: { plans: PlanRevenue[] }) {
  const total = plans.reduce((sum, p) => sum + p.mrrCents, 0);
  if (plans.length === 0 || total === 0)
    return <p className="muted">No paying accounts yet. MRR by plan shows here once customers are on a paid plan.</p>;
  const max = Math.max(...plans.map((p) => p.mrrCents));
  return (
    <ul className="bars">
      {plans.map((p) => (
        <li key={p.code} className="bar-row">
          <span className="bar-name">
            {p.name}
            <span className="stat-sub"> · {plural(p.accounts, 'account', 'accounts')}</span>
          </span>
          <span className="bar-value">
            {dollars(p.mrrCents)}
            <span className="bar-share"> {Math.round((p.mrrCents / total) * 100)}%</span>
          </span>
          <span className="bar-track" aria-hidden="true">
            <span className="bar-fill" style={{ width: `${max ? Math.max((p.mrrCents / max) * 100, p.mrrCents ? 2 : 0) : 0}%` }} />
          </span>
        </li>
      ))}
      <li className="bar-total">
        <span>Total</span>
        <span className="bar-value">{dollars(total)}</span>
      </li>
    </ul>
  );
}

function KavaniiStatus() {
  const [status, setStatus] = useState<KavaniiConnection | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [checking, setChecking] = useState(true);

  async function check() {
    setChecking(true);
    setError(null);
    try {
      setStatus(await api<KavaniiConnection>('/api/connections/kavanii'));
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setChecking(false);
    }
  }

  useEffect(() => {
    void check();
  }, []);

  let summary: { text: string; tone: 'ok' | 'warn' | 'bad' } | null = null;
  if (status) {
    if (!status.configured) summary = { text: 'Not set up', tone: 'warn' };
    else if (status.reachable) summary = { text: 'Connected', tone: 'ok' };
    else summary = { text: "Can't reach Kavanii", tone: 'bad' };
  }

  return (
    <section className="card dash-kavanii" aria-labelledby="kavanii-heading" aria-busy={checking}>
      <div className="core-card-head">
        <h2 id="kavanii-heading">Connection to Kavanii</h2>
        <button type="button" className="secondary" onClick={check} disabled={checking}>
          {checking ? 'Checking…' : 'Check again'}
        </button>
      </div>
      {checking && <Skeleton lines={2} label="Checking the connection…" />}
      {error && (
        <p className="error" role="alert">
          {error}
        </p>
      )}
      {!checking && status && summary && (
        <>
          <p role="status">
            <span className={`badge ${summary.tone}`}>{summary.text}</span>
          </p>
          {status.error && <p>{status.error}</p>}
          {status.configured && (
            <dl className="facts">
              <dt>Client id</dt>
              <dd>{status.clientId ?? 'Unknown'}</dd>
              <dt>Scopes</dt>
              <dd>{status.scopes.length ? status.scopes.join(', ') : 'None reported'}</dd>
            </dl>
          )}
        </>
      )}
    </section>
  );
}
