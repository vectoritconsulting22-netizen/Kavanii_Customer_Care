import { useEffect, useRef, useState, type FormEvent, type ReactNode, type RefObject } from 'react';
import {
  api,
  can,
  canSeeCustomers,
  errorMessage,
  formatDate,
  formatDay,
  formatTrialEnd,
  formatMoney,
  gstOf,
  intervalLabel,
  isTrialStatus,
  P,
  parseDollars,
  type AccountDetail,
  type BillingInterval,
  type Me,
  type PlanList,
  type StaffPlan,
} from '../api';
import { canActOnBilling, StatusBadge } from './Billing';
import { GiveDiscountCard } from './pricingDiscount';
import { AccountMoneyCard } from './billingMoney';
import { BillingDetailsAction, HistoryCard, TrialCreditsAction } from './billingLifecycle';
import { Skeleton, useInlineConfirm } from './coreUi';
import './billingAccounts.css';
import { UsageCard } from './billingUsage';

export function AccountView({ me, id }: { me: Me; id: string }) {
  const [account, setAccount] = useState<AccountDetail | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [message, setMessage] = useState<string | null>(null);
  const heading = useRef<HTMLHeadingElement>(null);

  useEffect(() => {
    setAccount(null);
    setError(null);
    setMessage(null);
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
    <div className="ba-acct">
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
          <AccountHeader me={me} account={account} heading={heading} message={message} onDismiss={() => setMessage(null)} />
          <div className="ba-acct-grid">
            <div className="ba-acct-main">
              <SubscriptionCard account={account} />
              <AccountMoneyCard me={me} accountId={account.id} practiceName={account.practiceName} />
              <HistoryCard account={account} />
              <UsageCard me={me} account={account} />
            </div>
            <aside className="ba-acct-side" aria-label="Sync, actions and billing history">
              <KavaniiCard me={me} account={account} onDone={done} />
              <Actions me={me} account={account} onDone={done} />
              <InvoicesCard account={account} />
            </aside>
          </div>
        </>
      )}
    </div>
  );
}

function legacyText(a: AccountDetail): string | null {
  if (!a.legacyPriceUntilUtc) return null;
  return `${a.legacyAmountOffCents != null ? `${formatMoney(a.legacyAmountOffCents)} off each invoice (ex GST)` : `${a.legacyPercentOff}% off`} until ${formatDay(a.legacyPriceUntilUtc)}`;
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

/** Practice name, status, plan and the few facts staff look for first. */
function AccountHeader({
  me,
  account: a,
  heading,
  message,
  onDismiss,
}: {
  me: Me;
  account: AccountDetail;
  heading: RefObject<HTMLHeadingElement | null>;
  message: string | null;
  onDismiss: () => void;
}) {
  const trial = isTrialStatus(a.status) || a.status === 'trial_expired';
  return (
    <section className={`card ba-acct-head ba-tone-${a.status}`} aria-labelledby="account-heading">
      <div className="ba-acct-top">
        <span className="ba-avatar ba-avatar-lg" aria-hidden="true">
          {initialsOf(a.practiceName)}
        </span>
        <div className="ba-acct-title">
          <div className="ba-acct-name">
            <h2 id="account-heading" ref={heading} tabIndex={-1}>
              {a.practiceName}
            </h2>
            <StatusBadge status={a.status} />
            {a.cancelAtPeriodEnd && <span className="badge warn">Cancels at period end</span>}
            {a.noticesHeld && <span className="badge warn">Notices held back</span>}
          </div>
          <p className="muted">
            {a.planName ? `${a.planName} · ${intervalLabel(a.interval)}` : 'No plan yet'}
            {a.zohoSubscriptionId && ' · Moved from Zoho'}
          </p>
        </div>
        {canSeeCustomers(me) && (
          <a className="core-button ba-acct-360" href={`#/customers/${a.id}`}>
            Customer 360
          </a>
        )}
      </div>
      <dl className="ba-keyfacts">
        <div>
          <dt>MRR</dt>
          <dd>{formatMoney(a.mrrCents)}</dd>
        </div>
        <div>
          <dt>Practitioners</dt>
          <dd>{a.places}</dd>
        </div>
        {trial && (
          <div>
            <dt>Trial ends</dt>
            <dd>{formatTrialEnd(a.trialEndsUtc)}</dd>
          </div>
        )}
        <div>
          <dt>Next payment</dt>
          <dd>
            {a.nextPayment ? `${formatMoney(a.nextPayment.amountIncGst)} on ${formatDay(a.nextPayment.dueAt)}` : 'None due'}
          </dd>
        </div>
        <div>
          <dt>Pays by</dt>
          <dd>{a.paymentMethodLabel ?? 'Not set up yet'}</dd>
        </div>
        {a.legacyPriceUntilUtc && (
          <div>
            <dt>Legacy price</dt>
            <dd>until {formatDay(a.legacyPriceUntilUtc)}</dd>
          </div>
        )}
      </dl>
      <div role="status">
        {message && (
          <p className="notice ok ba-saved">
            <span>{message}</span>
            <button type="button" className="ba-dismiss" onClick={onDismiss} aria-label="Dismiss message">
              ×
            </button>
          </p>
        )}
      </div>
    </section>
  );
}

function Fact({ label, children }: { label: string; children: ReactNode }) {
  return (
    <div className="ba-fact">
      <dt>{label}</dt>
      <dd>{children}</dd>
    </div>
  );
}

function SubscriptionCard({ account: a }: { account: AccountDetail }) {
  const legacy = legacyText(a);
  return (
    <section className="card ba-sub" aria-labelledby="sub-heading">
      <h3 id="sub-heading">Subscription</h3>
      <div className="ba-fact-groups">
        <div className="ba-fact-group">
          <h4>Plan and price</h4>
          <dl>
            <Fact label="Plan">{a.planName ? `${a.planName} (${a.planCode})` : 'No plan yet'}</Fact>
            <Fact label="Billing">{intervalLabel(a.interval)}</Fact>
            <Fact label="Practitioner count">{a.places}</Fact>
            <Fact label="Practitioners set up in Kavanii">
              {a.kavaniiPractitioners == null ? (
                'Not read yet'
              ) : (
                <>
                  {a.kavaniiPractitioners}
                  {!a.stripeSubscriptionId && a.onTrial && a.planCode && (
                    <span className="muted small"> (the trial's plan covers this many)</span>
                  )}
                </>
              )}
            </Fact>
            <Fact label="MRR">{formatMoney(a.mrrCents)} ex GST</Fact>
            <Fact label="Legacy price">{legacy || 'None'}</Fact>
          </dl>
        </div>
        <div className="ba-fact-group">
          <h4>Status and dates</h4>
          <dl>
            <Fact label="Status">
              {a.statusLabel ?? a.status}
              {a.statusChangedUtc && <span className="muted small"> since {formatDay(a.statusChangedUtc)}</span>}
            </Fact>
            {a.status === 'grace_period' && (
              <Fact label="Last day to pay">{formatDay(a.graceEndsUtc ?? null, 'Not set')}. Suspended after that if still unpaid.</Fact>
            )}
            <Fact label="Trial ends">{formatTrialEnd(a.trialEndsUtc)}</Fact>
            <Fact label="Current period ends">
              {formatDay(a.currentPeriodEndUtc)}
              {a.cancelAtPeriodEnd && <span className="badge warn"> Cancels then</span>}
            </Fact>
            <Fact label="Next payment">
              {a.nextPayment
                ? `${formatMoney(a.nextPayment.amountIncGst)} on ${formatDay(a.nextPayment.dueAt)} (${formatMoney(a.nextPayment.amountExGst)} + ${formatMoney(a.nextPayment.gst)} GST)`
                : 'None due'}
            </Fact>
            <Fact label="Pays by">{a.paymentMethodLabel ?? 'Not set up yet'}</Fact>
          </dl>
        </div>
        {a.zohoSubscriptionId && (
          <div className="ba-fact-group">
            <h4>Moved from Zoho</h4>
            <dl>
              <Fact label="Zoho subscription">
                <code>{a.zohoSubscriptionId}</code>
                {a.zohoAmountCents != null && <> · Zoho charged {formatMoney(a.zohoAmountCents)} inc GST</>}
                {!a.hasLiveSubscription && <> · not on Stripe yet</>}
              </Fact>
              {(a.zohoOwedCents ?? 0) > 0 && (
                <Fact label="Owed to Zoho">
                  {formatMoney(a.zohoOwedCents ?? 0)} inc GST, unpaid when Zoho was exported. Collect it before or at cut-over.
                </Fact>
              )}
              {(a.zohoUnusedCreditCents ?? 0) > 0 && (
                <Fact label="Unused Zoho credit">
                  {formatMoney(a.zohoUnusedCreditCents ?? 0)} inc GST. Apply it to their first Stripe invoice or refund it.
                </Fact>
              )}
            </dl>
          </div>
        )}
        <div className="ba-fact-group">
          <h4>Billing details</h4>
          <dl>
            <Fact label="ABN">{a.abn ? a.abn.replace(/^(\d{2})(\d{3})(\d{3})(\d{3})$/, '$1 $2 $3 $4') : 'Not recorded'}</Fact>
            <Fact label="Billing address">
              <span className="pre-line">{a.billingAddress ?? 'Not recorded'}</span>
            </Fact>
            {a.billingEmail && <Fact label="Billing email">{a.billingEmail}</Fact>}
          </dl>
        </div>
        <div className="ba-fact-group">
          <h4>References</h4>
          <dl>
            <Fact label="Stripe customer">
              <code>{a.stripeCustomerId ?? 'None yet'}</code>
            </Fact>
            <Fact label="Stripe subscription">
              <code>{a.stripeSubscriptionId ?? 'None yet'}</code>
            </Fact>
            <Fact label="Kavanii practice id">
              <code className="ba-id">{a.practiceId}</code>
            </Fact>
          </dl>
        </div>
      </div>
    </section>
  );
}

function KavaniiCard({ me, account: a, onDone }: { me: Me; account: AccountDetail; onDone: DoneHandler }) {
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const push = a.kavaniiPush;

  async function refresh() {
    setError(null);
    setBusy(true);
    try {
      const updated = await api<AccountDetail>(`/api/billing/accounts/${a.id}/refresh-from-kavanii`, { method: 'POST' });
      const n = updated.kavaniiPractitioners ?? 0;
      const practitioners = `${n} practitioner${n === 1 ? '' : 's'} in Kavanii`;
      const plan =
        updated.planCode === a.planCode && updated.places === a.places
          ? `plan unchanged${updated.planName ? ` (${updated.planName})` : ''}`
          : `plan now ${updated.planName ?? updated.planCode}, ${updated.places} practitioners. Kavanii will be told within a minute`;
      onDone(updated, `Refreshed from Kavanii: ${practitioners}, ${plan}.`);
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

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
    <section className="card ba-side-card" aria-labelledby="kavanii-push-heading">
      <div className="ba-side-head">
        <h3 id="kavanii-push-heading">Kavanii sync</h3>
        <span className={`badge ${tone}`}>
          {push.state === 'sent' ? 'Up to date' : push.state === 'failing' ? 'Retrying' : push.state === 'pending' ? 'Waiting' : 'Not sent'}
        </span>
      </div>
      <p className="small">{text}</p>
      {push.state === 'failing' && push.sentUtc && <p className="muted small">Last successful update: {formatDate(push.sentUtc)}.</p>}
      <p className="muted small">Last seen in Kavanii's practice list: {formatDate(a.lastKavaniiSyncUtc)}.</p>
      {canActOnBilling(me) && (
        <>
          <button type="button" className="secondary ba-full" onClick={refresh} disabled={busy} aria-busy={busy}>
            {busy ? 'Refreshing…' : 'Refresh from Kavanii'}
          </button>
          <p className="muted small">
            Reads the practitioners set up in Kavanii.{' '}
            {a.stripeSubscriptionId
              ? 'This practice pays through Stripe, so its plan is changed in Stripe, not here.'
              : 'Until the practice subscribes, its plan is the one that covers that many practitioners.'}
          </p>
        </>
      )}
      {error && (
        <p className="error small" role="alert">
          {error}
        </p>
      )}
    </section>
  );
}

interface HistoryItem {
  id: string;
  date: string;
  kind: string;
  kindLabel: string;
  number: string | null;
  description: string | null;
  amountCents: number;
  status: string;
  link: string | null;
  source: string;
}

const historyShown = 8;

/** One billing history (decision D8): invoices, credit purchases, refunds, credit notes and Zoho history. */
function InvoicesCard({ account }: { account: AccountDetail }) {
  const [items, setItems] = useState<HistoryItem[] | null>(null);
  const [warning, setWarning] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [all, setAll] = useState(false);

  useEffect(() => {
    setItems(null);
    setError(null);
    api<{ items: HistoryItem[]; warning: string | null }>(`/api/billing/accounts/${account.id}/billing-history`)
      .then((r) => {
        setItems(r.items);
        setWarning(r.warning);
      })
      .catch((e) => setError(errorMessage(e)));
  }, [account.id]);

  const shown = items ? (all ? items : items.slice(0, historyShown)) : [];

  return (
    <section className="card ba-side-card" aria-labelledby="invoices-heading">
      <div className="ba-side-head">
        <h3 id="invoices-heading">Billing history</h3>
        {items && items.length > 0 && <span className="muted small">{items.length}</span>}
      </div>
      {error && (
        <p className="error small" role="alert">
          {error}
        </p>
      )}
      {warning && <p className="notice small">{warning}</p>}
      {!items && !error && <Skeleton lines={3} label="Loading billing history…" />}
      {items && items.length === 0 && (
        <p className="muted small ba-empty-line">Nothing billed yet. Invoices, refunds and credit notes show here once the practice is billed.</p>
      )}
      {items && items.length > 0 && (
        <>
          <ul className="ba-bill-list" aria-label="Billing history, amounts include GST">
            {shown.map((i) => (
              <li key={i.id}>
                <div className="ba-bill-what">
                  <span>
                    {i.kindLabel}{' '}
                    {i.link ? (
                      <a href={i.link} target="_blank" rel="noreferrer noopener">
                        {i.number ?? ''}
                        <span className="visually-hidden"> (opens Stripe in a new tab)</span>
                      </a>
                    ) : (
                      i.number
                    )}
                  </span>
                  <span className="muted small">
                    {formatDay(i.date)}
                    {i.description && <> · {i.description}</>}
                  </span>
                </div>
                <div className="ba-bill-amount">
                  <strong>{i.amountCents < 0 ? `−${formatMoney(-i.amountCents)}` : formatMoney(i.amountCents)}</strong>
                  <span className={`badge ${i.status === 'paid' || i.status === 'succeeded' ? 'ok' : i.status === 'open' ? 'warn' : 'neutral'}`}>
                    {i.status ? i.status[0].toUpperCase() + i.status.slice(1).replace(/_/g, ' ') : ''}
                  </span>
                </div>
              </li>
            ))}
          </ul>
          <p className="muted small ba-bill-foot">
            Amounts include GST.
            {items.length > historyShown && (
              <>
                {' '}
                <button type="button" className="link" onClick={() => setAll(!all)}>
                  {all ? 'Show fewer' : `Show all ${items.length}`}
                </button>
              </>
            )}
          </p>
        </>
      )}
    </section>
  );
}

/** Holds billing notices back for a test or QA practice (they're never sent while held). */
function NoticesHeldAction({ me, account, onDone }: { me: Me; account: AccountDetail; onDone: DoneHandler }) {
  const [reason, setReason] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const canEdit = can(me, P.noticesEdit);

  async function save(held: boolean) {
    setError(null);
    if (held && !reason.trim()) {
      setError('Say why, for example "QA test practice".');
      return;
    }
    setBusy(true);
    try {
      await api(`/api/billing/accounts/${account.id}/notices-held`, { method: 'PUT', body: { held, reason: reason.trim() || null } });
      const updated = await api<AccountDetail>(`/api/billing/accounts/${account.id}`);
      onDone(updated, held ? 'Notices are held back for this practice.' : 'Notices are on again for this practice.');
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  return (
    <div className="action" role="group" aria-labelledby="notices-held-heading">
      {account.noticesHeld ? (
        <p className="small">
          <span className="badge warn">Held back</span> This practice gets no billing notices
          {account.noticesHeldReason ? `: ${account.noticesHeldReason}` : ''}.
        </p>
      ) : (
        <p className="small">This practice gets billing notices as normal.</p>
      )}
      <p className="muted small">
        <a href={`#/billing/notices`}>See what was sent</a>
      </p>
      {canEdit && !account.noticesHeld && (
        <>
          <div className="field">
            <label htmlFor="notices-held-reason">Why hold them back</label>
            <input
              id="notices-held-reason"
              value={reason}
              onChange={(e) => setReason(e.target.value)}
              maxLength={200}
              placeholder="QA test practice"
            />
          </div>
          <button type="button" className="secondary" disabled={busy} onClick={() => save(true)}>
            {busy ? 'Saving…' : 'Hold notices back'}
          </button>
        </>
      )}
      {canEdit && account.noticesHeld && (
        <button type="button" className="secondary" disabled={busy} onClick={() => save(false)}>
          {busy ? 'Saving…' : 'Turn notices back on'}
        </button>
      )}
      {error && (
        <p className="error small" role="alert">
          {error}
        </p>
      )}
    </div>
  );
}

// ---------- Actions ----------

type DoneHandler = (updated: AccountDetail, message: string) => void;

type ActionKey = 'extend' | 'credits' | 'legacy' | 'discount' | 'cancel' | 'checkout' | 'details' | 'notices';

/** One row of the action panel: a button that opens its form inline. The form stays mounted, so results stay put. */
function ActionItem({
  id,
  title,
  hint,
  open,
  onToggle,
  children,
}: {
  id: ActionKey;
  title: string;
  hint: ReactNode;
  open: boolean;
  onToggle: () => void;
  children: ReactNode;
}) {
  const headingId = id === 'notices' ? 'notices-held-heading' : `${id}-heading`;
  return (
    <li className={`ba-action${open ? ' open' : ''}`}>
      <h5 className="ba-action-h">
        <button
          type="button"
          className="ba-action-toggle"
          aria-expanded={open}
          aria-controls={`ba-action-${id}`}
          onClick={onToggle}
        >
          <span className="ba-action-text">
            <span id={headingId} className="ba-action-title">
              {title}
            </span>
            <span className="ba-action-hint">{hint}</span>
          </span>
          <span className="ba-chevron" aria-hidden="true" />
        </button>
      </h5>
      <div id={`ba-action-${id}`} className="ba-action-body" hidden={!open}>
        {children}
      </div>
    </li>
  );
}

function Actions({ me, account: a, onDone }: { me: Me; account: AccountDetail; onDone: DoneHandler }) {
  const [open, setOpen] = useState<ActionKey | null>(null);
  const canAct = canActOnBilling(me);
  const canNotices = can(me, P.noticesView);
  if (!canAct && !canNotices) return null;

  const toggle = (key: ActionKey) => () => setOpen((o) => (o === key ? null : key));
  const item = (key: ActionKey, title: string, hint: ReactNode, body: ReactNode) => (
    <ActionItem key={key} id={key} title={title} hint={hint} open={open === key} onToggle={toggle(key)}>
      {body}
    </ActionItem>
  );

  const trialOpen = (isTrialStatus(a.status) || a.status === 'trial_expired') && !a.hasLiveSubscription;
  const periodEnd = formatDay(a.currentPeriodEndUtc, 'the end of the current period');
  const legacy = legacyText(a);

  const groups: { label: string; items: ReactNode[] }[] = [];
  if (canAct) {
    groups.push(
      {
        label: 'Trial',
        items: [
          item(
            'extend',
            'Extend trial',
            a.hasLiveSubscription ? 'Set in Stripe' : trialOpen ? `Ends ${formatTrialEnd(a.trialEndsUtc)}` : 'Only for trials',
            <ExtendTrial account={a} onDone={onDone} />,
          ),
          item('credits', 'Add trial credits', 'More AI credits to try AI features', <TrialCreditsAction account={a} />),
        ],
      },
      {
        label: 'Money',
        items: [
          item('legacy', 'Apply a legacy price', legacy ?? 'None now', <LegacyPrice account={a} onDone={onDone} />),
          item('discount', 'Give a discount', 'Percent off for some months', <GiveDiscountCard me={me} account={a} />),
        ],
      },
      {
        label: 'Subscription',
        items: [
          item(
            'cancel',
            a.cancelAtPeriodEnd ? 'Resume' : 'Cancel at period end',
            !a.hasLiveSubscription ? 'No Stripe subscription' : a.cancelAtPeriodEnd ? `Ends ${periodEnd}` : `Renews ${periodEnd}`,
            <CancelOrResume account={a} onDone={onDone} />,
          ),
          item(
            'checkout',
            'Copy a checkout link',
            a.hasLiveSubscription ? 'Already subscribed' : 'A Stripe page to start their plan',
            <CheckoutLink account={a} />,
          ),
        ],
      },
    );
  }
  const details: ReactNode[] = [];
  if (canAct)
    details.push(
      item(
        'details',
        'Billing details',
        a.abn || a.billingAddress || a.billingEmail ? 'ABN, address and email' : 'Not recorded',
        <BillingDetailsAction account={a} onDone={onDone} />,
      ),
    );
  if (canNotices)
    details.push(
      item('notices', 'Billing notices', a.noticesHeld ? 'Held back' : 'Sent as normal', <NoticesHeldAction me={me} account={a} onDone={onDone} />),
    );
  groups.push({ label: 'Details', items: details });

  return (
    <section className="card ba-side-card ba-actions" aria-labelledby="actions-heading">
      <div className="ba-side-head">
        <h3 id="actions-heading">Actions</h3>
      </div>
      <p className="muted small">Each action asks you to confirm first and is written to the audit log.</p>
      {canAct && !a.stripeConnected && (
        <p className="notice small">Billing isn't connected to Stripe on this server, so only Extend trial works here.</p>
      )}
      {groups.map((g) => (
        <div key={g.label} className="ba-action-group">
          <h4 className="ba-eyebrow">{g.label}</h4>
          <ul className="ba-action-list">{g.items}</ul>
        </div>
      ))}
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
      `Extend ${a.practiceName}'s trial to ${shown}?\n\nThis changes Kavanii only: the practice keeps full access to the end of that day (Sydney time). Nothing is charged and nothing changes in Stripe.`,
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
