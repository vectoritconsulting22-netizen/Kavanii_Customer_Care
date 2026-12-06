import { useEffect, useRef, useState, type FormEvent } from 'react';
import {
  api,
  canSeeCustomers,
  errorMessage,
  formatDate,
  formatDay,
  formatMoney,
  gstOf,
  intervalLabel,
  isTrialStatus,
  parseDollars,
  type AccountDetail,
  type BillingInterval,
  type Invoice,
  type Me,
  type PlanList,
  type StaffPlan,
} from '../api';
import { canActOnBilling, StatusBadge } from './Billing';
import { GiveDiscountCard } from './pricingDiscount';
import { BillingDetailsAction, HistoryCard, TrialCreditsAction } from './billingLifecycle';
import { EmptyState, Skeleton, SkeletonRows, useInlineConfirm } from './coreUi';

export function AccountView({ me, id }: { me: Me; id: string }) {
  const [account, setAccount] = useState<AccountDetail | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [message, setMessage] = useState<string | null>(null);
  const heading = useRef<HTMLHeadingElement>(null);

  useEffect(() => {
    setAccount(null);
    setError(null);
    api<AccountDetail>(`/api/billing/accounts/${id}`)
      .then((a) => {
        setAccount(a);
        heading.current?.focus();
      })
      .catch((e) => setError(errorMessage(e)));
  }, [id]);

  function done(updated: AccountDetail, text: string) {
    setAccount(updated);
    setMessage(text);
  }

  return (
    <>
      <a className="core-back" href="#/billing">
        Back to all accounts
      </a>
      {error && (
        <p className="error" role="alert">
          {error}
        </p>
      )}
      {!account && !error && (
        <div className="core-band">
          <Skeleton lines={3} label="Loading the account…" />
        </div>
      )}
      {account && (
        <>
          <section className="core-band billing-band" aria-labelledby="account-heading">
            <div className="core-band-top">
              <div>
                <h2 id="account-heading" ref={heading} tabIndex={-1} className="core-band-h">
                  {account.practiceName} <StatusBadge status={account.status} />
                  {account.cancelAtPeriodEnd && <span className="badge warn">Cancels at period end</span>}
                </h2>
                <p className="core-band-meta">
                  {account.planName ? `${account.planName} · ${intervalLabel(account.interval)}` : 'No plan yet'}
                </p>
              </div>
              {canSeeCustomers(me) && (
                <a className="core-button" href={`#/customers/${account.id}`}>
                  Customer 360
                </a>
              )}
            </div>
            <dl className="core-facts">
              <div>
                <dt>MRR</dt>
                <dd>{formatMoney(account.mrrCents)}</dd>
              </div>
              <div>
                <dt>Places</dt>
                <dd>{account.places}</dd>
              </div>
              <div>
                <dt>Next payment</dt>
                <dd>
                  {account.nextPayment
                    ? `${formatMoney(account.nextPayment.amountIncGst)} on ${formatDay(account.nextPayment.dueAt)}`
                    : 'None due'}
                </dd>
              </div>
              <div>
                <dt>Pays by</dt>
                <dd>{account.paymentMethodLabel ?? 'Not set up yet'}</dd>
              </div>
            </dl>
            <div role="status">{message && <p className="notice ok billing-saved">{message}</p>}</div>
          </section>
          <div className="core-grid billing-grid">
            <SubscriptionCard account={account} />
            <div className="billing-side">
              <KavaniiCard account={account} />
              <InvoicesCard account={account} />
            </div>
            {canActOnBilling(me) && (
              <div className="core-span">
                <Actions account={account} onDone={done} />
              </div>
            )}
            <div className="core-span">
              <HistoryCard account={account} />
            </div>
            <div className="core-span">
              <GiveDiscountCard me={me} account={account} />
            </div>
          </div>
        </>
      )}
    </>
  );
}

function SubscriptionCard({ account: a }: { account: AccountDetail }) {
  const legacy =
    a.legacyPriceUntilUtc &&
    `${a.legacyAmountOffCents != null ? `${formatMoney(a.legacyAmountOffCents)} off each invoice (ex GST)` : `${a.legacyPercentOff}% off`} until ${formatDay(a.legacyPriceUntilUtc)}`;
  return (
    <section className="card" aria-labelledby="sub-heading">
      <h3 id="sub-heading">Subscription</h3>
      <dl className="facts">
        <dt>Plan</dt>
        <dd>{a.planName ? `${a.planName} (${a.planCode})` : 'No plan yet'}</dd>
        <dt>Billing</dt>
        <dd>{intervalLabel(a.interval)}</dd>
        <dt>Places</dt>
        <dd>{a.places}</dd>
        <dt>MRR</dt>
        <dd>{formatMoney(a.mrrCents)} ex GST</dd>
        <dt>Status</dt>
        <dd>
          {a.statusLabel ?? a.status}
          {a.statusChangedUtc && <span className="muted small"> since {formatDay(a.statusChangedUtc)}</span>}
        </dd>
        {a.status === 'grace_period' && (
          <>
            <dt>Last day to pay</dt>
            <dd>{formatDay(a.graceEndsUtc ?? null, 'Not set')}. Suspended after that if still unpaid.</dd>
          </>
        )}
        <dt>Trial ends</dt>
        <dd>{formatDay(a.trialEndsUtc)}</dd>
        <dt>Current period ends</dt>
        <dd>
          {formatDay(a.currentPeriodEndUtc)}
          {a.cancelAtPeriodEnd && <span className="badge warn"> Cancels then</span>}
        </dd>
        <dt>Next payment</dt>
        <dd>
          {a.nextPayment
            ? `${formatMoney(a.nextPayment.amountIncGst)} on ${formatDay(a.nextPayment.dueAt)} (${formatMoney(a.nextPayment.amountExGst)} + ${formatMoney(a.nextPayment.gst)} GST)`
            : 'None due'}
        </dd>
        <dt>Pays by</dt>
        <dd>{a.paymentMethodLabel ?? 'Not set up yet'}</dd>
        <dt>Legacy price</dt>
        <dd>{legacy || 'None'}</dd>
        {a.zohoSubscriptionId && (
          <>
            <dt>Moved from Zoho</dt>
            <dd>
              Subscription <code>{a.zohoSubscriptionId}</code>
              {a.zohoAmountCents != null && <> · Zoho charged {formatMoney(a.zohoAmountCents)} inc GST</>}
              {!a.hasLiveSubscription && <> · not on Stripe yet</>}
            </dd>
            {(a.zohoOwedCents ?? 0) > 0 && (
              <>
                <dt>Owed to Zoho</dt>
                <dd>{formatMoney(a.zohoOwedCents ?? 0)} inc GST, unpaid when Zoho was exported. Collect it before or at cut-over.</dd>
              </>
            )}
            {(a.zohoUnusedCreditCents ?? 0) > 0 && (
              <>
                <dt>Unused Zoho credit</dt>
                <dd>{formatMoney(a.zohoUnusedCreditCents ?? 0)} inc GST. Apply it to their first Stripe invoice or refund it.</dd>
              </>
            )}
          </>
        )}
        <dt>ABN</dt>
        <dd>{a.abn ? a.abn.replace(/^(\d{2})(\d{3})(\d{3})(\d{3})$/, '$1 $2 $3 $4') : 'Not recorded'}</dd>
        <dt>Billing address</dt>
        <dd className="pre-line">{a.billingAddress ?? 'Not recorded'}</dd>
        {a.billingEmail && (
          <>
            <dt>Billing email</dt>
            <dd>{a.billingEmail}</dd>
          </>
        )}
        <dt>Stripe customer</dt>
        <dd>
          <code>{a.stripeCustomerId ?? 'None yet'}</code>
        </dd>
        <dt>Stripe subscription</dt>
        <dd>
          <code>{a.stripeSubscriptionId ?? 'None yet'}</code>
        </dd>
        <dt>Kavanii practice id</dt>
        <dd>
          <code>{a.practiceId}</code>
        </dd>
      </dl>
    </section>
  );
}

function KavaniiCard({ account: a }: { account: AccountDetail }) {
  const push = a.kavaniiPush;
  let text: string;
  let tone: 'ok' | 'warn' | 'bad' | 'neutral';
  switch (push.state) {
    case 'sent':
      text = `Kavanii updated at ${formatDate(push.sentUtc)}.`;
      tone = 'ok';
      break;
    case 'pending':
      text = 'A change is waiting to be sent to Kavanii.';
      tone = 'neutral';
      break;
    case 'failing':
      text = `Couldn't update Kavanii (${push.attempts} ${push.attempts === 1 ? 'try' : 'tries'}): ${push.lastError} Next try ${formatDate(push.nextAttemptUtc)}.`;
      tone = 'bad';
      break;
    default:
      text = 'Nothing has been sent to Kavanii yet.';
      tone = 'neutral';
  }
  return (
    <section className="card" aria-labelledby="kavanii-push-heading">
      <h3 id="kavanii-push-heading">Kavanii</h3>
      <p>
        <span className={`badge ${tone}`}>{push.state === 'sent' ? 'Up to date' : push.state === 'failing' ? 'Retrying' : push.state === 'pending' ? 'Waiting' : 'Not sent'}</span>
      </p>
      <p>{text}</p>
      {push.state === 'failing' && push.sentUtc && (
        <p className="muted small">Last successful update: {formatDate(push.sentUtc)}.</p>
      )}
      <p className="muted small">Last seen in Kavanii's practice list: {formatDate(a.lastKavaniiSyncUtc)}.</p>
    </section>
  );
}

function InvoicesCard({ account }: { account: AccountDetail }) {
  const [invoices, setInvoices] = useState<Invoice[] | null>(null);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    if (!account.hasStripeCustomer && !account.zohoSubscriptionId) return;
    setInvoices(null);
    setError(null);
    api<{ items: Invoice[] }>(`/api/billing/accounts/${account.id}/invoices`)
      .then((r) => setInvoices(r.items))
      .catch((e) => setError(errorMessage(e)));
  }, [account.id, account.hasStripeCustomer, account.zohoSubscriptionId]);

  return (
    <section className="card" aria-labelledby="invoices-heading">
      <h3 id="invoices-heading">Invoices</h3>
      {!account.hasStripeCustomer && !account.zohoSubscriptionId && <p>No invoices yet. The practice hasn't started paying through Stripe.</p>}
      {error && (
        <p className="error" role="alert">
          {error}
        </p>
      )}
      {(account.hasStripeCustomer || !!account.zohoSubscriptionId) && !invoices && !error && (
        <table className="responsive core-table billing-invoices" aria-label="Loading invoices">
          <SkeletonRows columns={4} rows={3} />
        </table>
      )}
      {invoices && invoices.length === 0 && (
        <EmptyState icon="billing" title="No invoices yet">
          <p>Stripe invoices show here once the practice is billed.</p>
        </EmptyState>
      )}
      {invoices && invoices.length > 0 && (
        <table className="responsive core-table billing-invoices">
          <thead>
            <tr>
              <th scope="col">Invoice</th>
              <th scope="col">Date</th>
              <th scope="col" className="num">
                Total (inc GST)
              </th>
              <th scope="col">Status</th>
            </tr>
          </thead>
          <tbody>
            {invoices.map((i) => (
              <tr key={i.id}>
                <td data-label="Invoice">
                  {i.pdfUrl ? (
                    <a href={i.pdfUrl} target="_blank" rel="noreferrer noopener">
                      {i.number ?? i.id}
                      <span className="visually-hidden"> (opens Stripe in a new tab)</span>
                    </a>
                  ) : (
                    (i.number ?? i.id)
                  )}
                  {i.source === 'zoho' && <span className="muted small"> · from Zoho</span>}
                </td>
                <td data-label="Date">{formatDay(i.date)}</td>
                <td data-label="Total (inc GST)" className="num">
                  {formatMoney(i.totalIncGst)}
                </td>
                <td data-label="Status">
                  <span className={`badge ${i.status === 'paid' ? 'ok' : i.status === 'open' ? 'warn' : 'neutral'}`}>
                    {i.status === 'uncollectible' ? 'Uncollectible' : i.status[0].toUpperCase() + i.status.slice(1)}
                  </span>
                </td>
              </tr>
            ))}
          </tbody>
        </table>
      )}
    </section>
  );
}

// ---------- Actions ----------

type DoneHandler = (updated: AccountDetail, message: string) => void;

function Actions({ account, onDone }: { account: AccountDetail; onDone: DoneHandler }) {
  return (
    <section className="card" aria-labelledby="actions-heading">
      <h3 id="actions-heading">Actions</h3>
      <p className="muted small">Each action asks you to confirm first and is written to the audit log.</p>
      <div className="billing-actions">
      {!account.stripeConnected && (
        <p className="notice">
          Billing isn't connected to Stripe on this server, so only Extend trial works here.
        </p>
      )}
      <ExtendTrial account={account} onDone={onDone} />
      <TrialCreditsAction account={account} />
      <BillingDetailsAction account={account} onDone={onDone} />
      <CheckoutLink account={account} />
      <LegacyPrice account={account} onDone={onDone} />
      <CancelOrResume account={account} onDone={onDone} />
      </div>
    </section>
  );
}

function ActionError({ error }: { error: string | null }) {
  return error ? (
    <p className="error" role="alert">
      {error}
    </p>
  ) : null;
}

function tomorrow(): string {
  const d = new Date();
  d.setDate(d.getDate() + 1);
  return d.toISOString().slice(0, 10);
}

function ExtendTrial({ account: a, onDone }: { account: AccountDetail; onDone: DoneHandler }) {
  const [date, setDate] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const allowed = (isTrialStatus(a.status) || a.status === 'trial_expired') && !a.hasLiveSubscription;
  const [ask, confirmUi] = useInlineConfirm();

  async function submit(event: FormEvent) {
    event.preventDefault();
    if (!date) return;
    const shown = formatDay(`${date}T00:00:00Z`);
    const ok = await ask(
      `Extend ${a.practiceName}'s trial to ${shown}?\n\nThis changes Kavanii only: the practice keeps full access until that day. Nothing is charged and nothing changes in Stripe.`,
    );
    if (!ok) return;
    setBusy(true);
    setError(null);
    try {
      const updated = await api<AccountDetail>(`/api/billing/accounts/${a.id}/extend-trial`, {
        method: 'POST',
        body: { trialEndsUtc: `${date}T00:00:00Z` },
      });
      setDate('');
      onDone(updated, `Trial extended to ${shown}. Kavanii will be told within a minute.`);
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  return (
    <form className="action" onSubmit={submit} aria-labelledby="extend-heading">
      <h4 id="extend-heading">Extend trial</h4>
      {allowed ? (
        <>
          <p className="muted small">Gives the practice longer to try Kavanii. Changes Kavanii only, not Stripe.</p>
          <div className="field">
            <label htmlFor="trial-date">New trial end</label>
            <input
              id="trial-date"
              type="date"
              required
              min={tomorrow()}
              value={date}
              onChange={(e) => setDate(e.target.value)}
            />
          </div>
          <ActionError error={error} />
          <button type="submit" className="secondary" disabled={busy || !date}>
            {busy ? 'Extending…' : 'Extend trial'}
          </button>
          {confirmUi}
        </>
      ) : (
        <p className="muted small">
          {a.hasLiveSubscription
            ? 'This practice pays through Stripe, so its trial is set there.'
            : 'Only a practice on a trial, or whose trial has ended, can have its trial extended.'}
        </p>
      )}
    </form>
  );
}

function usePlans() {
  const [plans, setPlans] = useState<StaffPlan[]>([]);
  useEffect(() => {
    api<PlanList>('/api/billing/plans')
      .then((r) => setPlans(r.plans.filter((p) => p.active)))
      .catch(() => setPlans([]));
  }, []);
  return plans;
}

function CheckoutLink({ account: a }: { account: AccountDetail }) {
  const plans = usePlans();
  const [planCode, setPlanCode] = useState(a.planCode ?? 'KAV101');
  const [interval, setBillingInterval] = useState<BillingInterval>(a.interval);
  const [url, setUrl] = useState<string | null>(null);
  const [copied, setCopied] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const plan = plans.find((p) => p.code === planCode);
  const price = plan ? (interval === 'year' ? plan.annualExGstCents : plan.monthlyExGstCents) : 0;
  const [ask, confirmUi] = useInlineConfirm();

  async function submit(event: FormEvent) {
    event.preventDefault();
    if (!plan) return;
    const ok = await ask(
      `Make a Stripe checkout link for ${a.practiceName}: ${plan.name}, ${intervalLabel(interval).toLowerCase()}, ${formatMoney(price)} + ${formatMoney(gstOf(price))} GST?\n\nNothing is charged until the practice opens the link and pays. Stripe links stop working after 24 hours.`,
    );
    if (!ok) return;
    setBusy(true);
    setError(null);
    setUrl(null);
    setCopied(null);
    try {
      const result = await api<{ url: string }>(`/api/billing/accounts/${a.id}/checkout-link`, {
        method: 'POST',
        body: { planCode, interval },
      });
      setUrl(result.url);
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  async function copy() {
    if (!url) return;
    try {
      await navigator.clipboard.writeText(url);
      setCopied('Copied. Send it to the practice.');
    } catch {
      setCopied("Couldn't copy. Select the link and copy it yourself.");
    }
  }

  return (
    <form className="action" onSubmit={submit} aria-labelledby="checkout-heading">
      <h4 id="checkout-heading">Copy a checkout link</h4>
      {a.hasLiveSubscription ? (
        <p className="muted small">
          This practice already has a Stripe subscription. They change plan in Kavanii's Settings, Subscription.
        </p>
      ) : (
        <>
          <p className="muted small">A Stripe page where the practice pays by card or direct debit to start their plan.</p>
          <div className="grid-form">
            <div className="field">
              <label htmlFor="checkout-plan">Plan</label>
              <select id="checkout-plan" value={planCode} onChange={(e) => setPlanCode(e.target.value)}>
                {plans.map((p) => (
                  <option key={p.code} value={p.code}>
                    {p.name}
                  </option>
                ))}
              </select>
            </div>
            <fieldset className="field">
              <legend>Billing</legend>
              <div className="row">
                {(['month', 'year'] as BillingInterval[]).map((i) => (
                  <label key={i} className="choice">
                    <input type="radio" name="checkout-interval" checked={interval === i} onChange={() => setBillingInterval(i)} />
                    {intervalLabel(i)}
                  </label>
                ))}
              </div>
            </fieldset>
          </div>
          {plan && (
            <p className="small">
              {formatMoney(price)} ex GST, {formatMoney(price + gstOf(price))} inc GST, each{' '}
              {interval === 'year' ? 'year' : 'month'}.
            </p>
          )}
          <ActionError error={error} />
          <button type="submit" className="secondary" disabled={busy || !plan || !a.stripeConnected}>
            {busy ? 'Making the link…' : 'Make a checkout link'}
          </button>
          {confirmUi}
          {url && (
            <div className="link-result">
              <p className="secret">
                <code>{url}</code>
              </p>
              <button type="button" className="secondary" onClick={copy}>
                Copy link
              </button>
              <p role="status" className="muted small">
                {copied}
              </p>
            </div>
          )}
        </>
      )}
    </form>
  );
}

function LegacyPrice({ account: a, onDone }: { account: AccountDetail; onDone: DoneHandler }) {
  const [kind, setKind] = useState<'amount' | 'percent'>('amount');
  const [ask, confirmUi] = useInlineConfirm();
  const [value, setValue] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  async function submit(event: FormEvent) {
    event.preventDefault();
    setError(null);
    let body: { amountOffCents?: number; percentOff?: number };
    let described: string;
    if (kind === 'amount') {
      const cents = parseDollars(value);
      if (!cents || cents < 1) {
        setError('Enter the dollar amount off, for example 15 or 15.50.');
        return;
      }
      body = { amountOffCents: cents };
      described = `${formatMoney(cents)} off each invoice (ex GST)`;
    } else {
      const percent = Number(value);
      if (!Number.isFinite(percent) || percent <= 0 || percent > 100) {
        setError('Enter a percentage between 0 and 100.');
        return;
      }
      body = { percentOff: percent };
      described = `${percent}% off each invoice`;
    }
    const until = new Date();
    until.setFullYear(until.getFullYear() + 1);
    const ok = await ask(
      `Give ${a.practiceName} ${described} for 12 months, until ${formatDay(until.toISOString())}?\n\n` +
        (a.hasLiveSubscription
          ? 'Stripe applies it to their subscription from the next invoice.'
          : 'Stripe applies it when they subscribe.') +
        (a.hasLegacyCoupon ? '\n\nThis replaces the legacy price they have now.' : ''),
    );
    if (!ok) return;
    setBusy(true);
    try {
      const updated = await api<AccountDetail>(`/api/billing/accounts/${a.id}/legacy-price`, { method: 'POST', body });
      setValue('');
      onDone(updated, `Legacy price applied: ${described} until ${formatDay(updated.legacyPriceUntilUtc)}.`);
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  return (
    <form className="action" onSubmit={submit} aria-labelledby="legacy-heading">
      <h4 id="legacy-heading">Apply a legacy price</h4>
      <p className="muted small">
        Keeps an existing Zoho customer on their old price for 12 months after moving to Stripe.
      </p>
      <fieldset className="field">
        <legend>Discount</legend>
        <div className="row">
          <label className="choice">
            <input type="radio" name="legacy-kind" checked={kind === 'amount'} onChange={() => setKind('amount')} />
            Dollars off (ex GST)
          </label>
          <label className="choice">
            <input type="radio" name="legacy-kind" checked={kind === 'percent'} onChange={() => setKind('percent')} />
            Percent off
          </label>
        </div>
      </fieldset>
      <div className="field">
        <label htmlFor="legacy-value">{kind === 'amount' ? 'Amount off each invoice, $' : 'Percent off'}</label>
        <input
          id="legacy-value"
          inputMode="decimal"
          required
          value={value}
          onChange={(e) => setValue(e.target.value)}
        />
      </div>
      <ActionError error={error} />
      <button type="submit" className="secondary" disabled={busy || !a.stripeConnected}>
        {busy ? 'Applying…' : 'Apply legacy price'}
      </button>
      {confirmUi}
    </form>
  );
}

function CancelOrResume({ account: a, onDone }: { account: AccountDetail; onDone: DoneHandler }) {
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const cancelling = a.cancelAtPeriodEnd;
  const periodEnd = formatDay(a.currentPeriodEndUtc, 'the end of the current period');
  const [ask, confirmUi] = useInlineConfirm();

  async function go() {
    const ok = await ask(
      cancelling
        ? `Resume ${a.practiceName}'s subscription?\n\nIt will renew on ${periodEnd} and keep charging as normal.`
        : `Cancel ${a.practiceName}'s subscription at the end of the period (${periodEnd})?\n\nThey keep access until then and won't be charged again. There's no refund. You can resume it before that date.`,
      cancelling ? { confirmLabel: 'Resume subscription' } : { confirmLabel: 'Cancel at period end', danger: true },
    );
    if (!ok) return;
    setBusy(true);
    setError(null);
    try {
      const updated = await api<AccountDetail>(
        `/api/billing/accounts/${a.id}/${cancelling ? 'resume' : 'cancel-at-period-end'}`,
        { method: 'POST' },
      );
      onDone(
        updated,
        cancelling ? 'Subscription resumed. It renews as normal.' : `Subscription set to end on ${periodEnd}.`,
      );
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  return (
    <div className="action" role="group" aria-labelledby="cancel-heading">
      <h4 id="cancel-heading">{cancelling ? 'Resume' : 'Cancel at period end'}</h4>
      {a.hasLiveSubscription ? (
        <>
          <p className="muted small">
            {cancelling
              ? `The subscription ends on ${periodEnd}. Resuming keeps it going.`
              : 'Stops the subscription renewing. Access continues until the period ends.'}
          </p>
          <ActionError error={error} />
          <button
            type="button"
            className={cancelling ? 'secondary' : 'danger'}
            onClick={go}
            disabled={busy || !a.stripeConnected}
          >
            {busy ? 'Saving…' : cancelling ? 'Resume subscription' : 'Cancel at period end'}
          </button>
          {confirmUi}
        </>
      ) : (
        <p className="muted small">There's no Stripe subscription to cancel.</p>
      )}
    </div>
  );
}
