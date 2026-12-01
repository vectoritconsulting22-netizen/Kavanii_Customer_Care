import { useEffect, useState } from 'react';
import {
  api,
  canSeeCustomers,
  errorMessage,
  formatDate,
  formatMoney,
  isAdminLike,
  type KavaniiConnection,
  type Me,
} from '../api';
import type { Dashboard, DashboardMoney, PlanRevenue } from './dashboardApi';
import './dashboard.css';

export function Home({ me }: { me: Me }) {
  return (
    <>
      <h1>Hello, {me.name.split(' ')[0]}</h1>
      {canSeeCustomers(me) ? (
        <ExecutiveDashboard />
      ) : (
        <p className="muted">The dashboard isn't part of your role. Use the menu to get to your work.</p>
      )}
      {isAdminLike(me) && <KavaniiStatus />}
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
}

function Tiles({ tiles, label, large }: { tiles: Tile[]; label: string; large?: boolean }) {
  return (
    <ul className={`stats dash-stats${large ? ' large' : ''}`} aria-label={label}>
      {tiles.map((t) => (
        <li key={t.label}>
          <a className="stat" href={t.href} title={t.title}>
            <span className="stat-label">{t.label}</span>
            <span className="stat-value">{t.value}</span>
            {t.sub && <span className="stat-sub">{t.sub}</span>}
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

  if (loading && !data) return <p aria-busy="true">Loading the dashboard…</p>;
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
  };
  const ticketsTile: Tile = {
    label: 'Open tickets',
    value: count(support.openTickets),
    sub: `${count(support.waitingOnUs)} waiting on us`,
    href: '#/support',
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
              },
              { label: 'ARR', value: dollars(money.arrCents), sub: 'MRR × 12', href: '#/billing' },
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
              href: '#/trials',
            },
            ticketsTile,
            {
              label: 'Waiting on us',
              value: count(support.waitingOnUs),
              sub: 'Customer spoke last, over 4 hours ago',
              href: '#/support',
            },
          ]}
        />
      )}

      <div className={`dash-lower${data.revenueByPlan ? '' : ' single'}`}>
        {data.revenueByPlan && (
          <section className="card" aria-labelledby="by-plan-heading">
            <h2 id="by-plan-heading">MRR by plan</h2>
            <PlanBars plans={data.revenueByPlan} />
          </section>
        )}
        <section className="card" aria-labelledby="attention-heading">
          <h2 id="attention-heading">Needs attention</h2>
          {data.attention.length === 0 ? (
            <p className="muted">Nothing needs attention right now.</p>
          ) : (
            <ul className="attention">
              {data.attention.map((a) => (
                <li key={a.key}>
                  <a href={a.link}>
                    <span>{a.text}</span>
                    <span className="badge warn" aria-hidden="true">
                      {count(a.count)}
                    </span>
                  </a>
                </li>
              ))}
            </ul>
          )}
        </section>
      </div>

      {money && (
        <details className="small muted">
          <summary>How these are worked out</summary>
          <ul>
            <li>MRR counts active and past-due accounts, ex GST. Annual plans count as a twelfth a month.</li>
            <li>{money.churn.note}</li>
            <li>{money.trialConversion.note}</li>
            <li>{money.gst.note}</li>
          </ul>
        </details>
      )}
      <p className="small muted">
        Updated {formatDate(data.generatedUtc)}.{' '}
        <button type="button" className="link" onClick={load} disabled={loading}>
          Refresh
        </button>
      </p>
    </div>
  );
}

function moneyHealthTiles(money: DashboardMoney): Tile[] {
  const { failedPayments, churn, trialConversion, gst } = money;
  return [
    {
      label: 'Failed payments',
      value: count(failedPayments.count),
      sub: failedPayments.count ? `${formatMoney(failedPayments.mrrCents)} MRR at risk` : 'None past due',
      href: '#/billing',
    },
    {
      label: 'Churn, 30 days',
      value: percent(churn.ratePercent),
      sub: `${count(churn.cancelled)} of ${count(churn.activeAtStart)} cancelled (approx.)`,
      href: '#/billing',
      title: churn.note,
    },
    {
      label: 'Trial conversion, 90 days',
      value: percent(trialConversion.ratePercent),
      sub: `${count(trialConversion.converted)} of ${count(trialConversion.leftTrial)} converted (approx.)`,
      href: '#/trials',
      title: trialConversion.note,
    },
    {
      label: 'GST this quarter',
      value: dollars(gst.estimatedCents),
      sub: `Estimated, ${gst.quarter}`,
      href: '#/billing',
      title: gst.note,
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
          <span className="bar-track" aria-hidden="true">
            <span className="bar-fill" style={{ width: `${max ? (p.mrrCents / max) * 100 : 0}%` }} />
          </span>
          <span className="bar-value">{dollars(p.mrrCents)}</span>
        </li>
      ))}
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
    <section className="card" aria-labelledby="kavanii-heading" aria-busy={checking}>
      <h2 id="kavanii-heading">Connection to Kavanii</h2>
      {checking && <p>Checking the connection…</p>}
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
      <button type="button" className="secondary" onClick={check} disabled={checking}>
        Check again
      </button>
    </section>
  );
}
