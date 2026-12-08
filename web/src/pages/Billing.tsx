import { useEffect, useState } from 'react';
import { api, P, can, statusLabels, statusTone, type BillingStatus, type Me } from '../api';
import { AccountView } from './BillingAccount';
import { AccountsView } from './billingAccountsList';
import { PlansView } from './BillingPlans';
import { ApprovalsView, DisputesView, ExportView, InvoicesView, OutstandingView, PaymentsView } from './billingMoney';
import { NoticesView } from './billingNotices';
import type { MoneyOverview } from './billingMoneyApi';
import { MarginView } from './billingUsage';
import { PageHeader } from './coreUi';
import './pricing.css';
import './customers.css';
import './billingAccounts.css';

/** Billing and Admin can act; Support can look. The server enforces the same rule. */
export function canActOnBilling(me: Me): boolean {
  return can(me, P.billingEdit);
}

type BillingView = 'accounts' | 'account' | 'plans' | MoneyTab;
type MoneyTab = 'invoices' | 'payments' | 'outstanding' | 'approvals' | 'disputes' | 'export' | 'notices' | 'margin';

/** The billing tabs someone sees. The server checks the same permissions. */
function billingTabs(me: Me): { id: BillingView; href: string; label: string }[] {
  const tabs: ({ id: BillingView; href: string; label: string } | false)[] = [
    { id: 'accounts', href: '#/billing', label: 'Accounts' },
    { id: 'invoices', href: '#/billing/invoices', label: 'Invoices' },
    { id: 'payments', href: '#/billing/payments', label: 'Payments & refunds' },
    can(me, P.outstandingView) && { id: 'outstanding', href: '#/billing/outstanding', label: 'Unpaid' },
    { id: 'approvals', href: '#/billing/approvals', label: 'Approvals' },
    { id: 'disputes', href: '#/billing/disputes', label: 'Disputes' },
    can(me, P.exportView) && { id: 'export', href: '#/billing/export', label: 'Export' },
    can(me, P.noticesView) && { id: 'notices', href: '#/billing/notices', label: 'Notices' },
    can(me, P.revenueView) && { id: 'margin', href: '#/billing/margin', label: 'Costs and margin' },
    { id: 'plans', href: '#/billing/plans', label: 'Plans' },
  ];
  return tabs.filter((t): t is { id: BillingView; href: string; label: string } => t !== false);
}

const moneyTabs: MoneyTab[] = ['invoices', 'payments', 'outstanding', 'approvals', 'disputes', 'export', 'notices', 'margin'];

const subtitles: Record<BillingView, string> = {
  accounts: 'Every practice’s subscription, what it pays each month and what needs a look.',
  account: 'One practice’s subscription, what it pays, and what you can do for it.',
  plans: 'Plans, add-ons, promotions and the rules every subscription follows.',
  invoices: 'Every invoice, from Stripe and from Zoho, in one place.',
  payments: 'Money in, money paid back and credit notes.',
  outstanding: 'Invoices still owed, how late they are, and reminders.',
  approvals: 'Refunds, credits, charges and discounts waiting for a second person.',
  disputes: 'Payments a practice’s bank is reversing.',
  export: 'CSV files for the accountant and Xero.',
  notices: 'What practices are told about their plan and payments, and whether it reached them.',
  margin: 'What each practice brings in, less what Kavanii pays to serve it. Costs are estimates from the unit costs below.',
};

export function BillingPage({ me, subPath }: { me: Me; subPath: string }) {
  const [section, id] = subPath.split('/');
  const tabs = billingTabs(me);
  const view: BillingView =
    section === 'plans'
      ? 'plans'
      : section === 'accounts' && id
        ? 'account'
        : moneyTabs.includes(section as MoneyTab) && tabs.some((t) => t.id === section)
          ? (section as MoneyTab)
          : 'accounts';
  const [overview, setOverview] = useState<MoneyOverview | null>(null);

  useEffect(() => {
    api<MoneyOverview>('/api/billing/money-overview')
      .then(setOverview)
      .catch(() => setOverview(null));
  }, [section]);

  function count(tab: BillingView): number {
    if (!overview) return 0;
    if (tab === 'approvals') return overview.waitingForMe + overview.failed;
    if (tab === 'disputes') return overview.openDisputes;
    if (tab === 'outstanding') return overview.overdueInvoices;
    return 0;
  }

  return (
    <>
      <PageHeader
        title="Billing"
        sub={subtitles[view]}
        actions={
          view === 'accounts' ? (
            <a className="core-button" href="#/billing/plans">
              Plans and pricing
            </a>
          ) : undefined
        }
      />
      <nav aria-label="Billing" className="tabs ba-tabs">
        {tabs.map((t) => (
          <a key={t.id} href={t.href} aria-current={view === t.id || (view === 'account' && t.id === 'accounts') ? 'page' : undefined}>
            {t.label}
            {count(t.id) > 0 && <span className="core-chip-count">{count(t.id)}</span>}
          </a>
        ))}
      </nav>
      {!canActOnBilling(me) && (
        <p className="notice billing-readonly">You can look at billing. Only Billing staff and Admins can make changes.</p>
      )}
      {view === 'accounts' && <AccountsView me={me} />}
      {view === 'account' && <AccountView me={me} id={id} />}
      {view === 'plans' && <PlansView me={me} />}
      {view === 'invoices' && <InvoicesView />}
      {view === 'payments' && <PaymentsView />}
      {view === 'outstanding' && <OutstandingView me={me} />}
      {view === 'approvals' && <ApprovalsView me={me} />}
      {view === 'disputes' && <DisputesView />}
      {view === 'export' && <ExportView />}
      {view === 'notices' && <NoticesView me={me} />}
      {view === 'margin' && <MarginView me={me} />}
    </>
  );
}

export function StatusBadge({ status }: { status: BillingStatus }) {
  return <span className={`badge ${statusTone[status]}`}>{statusLabels[status]}</span>;
}
