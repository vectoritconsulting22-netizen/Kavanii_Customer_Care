// Customer 360: one customer organisation with its contacts, subscription, trial, tickets, timeline and notes.
import { useEffect, useRef, useState, type FormEvent, type RefObject } from 'react';
import { api, P, can, errorMessage, formatDate, formatDay, formatMoney, formatTrialEnd, intervalLabel, type Me } from '../api';
import { StatusBadge } from './Billing';
import {
  timelineKindLabels,
  type CustomerDetail,
  type CustomerOptions,
  type ProfileInput,
  type TicketBrief,
  type TimelineItem,
} from './customersApi';
import { ContactsTab } from './customersContacts';
import { NotesTab } from './customersNotes';
import { ReferralsCard } from './customersReferrals';
import { PracticePasswordReset } from './practiceAccess';
import { statusLabel, statusTone } from './supportApi';
import { EmptyState, Skeleton, rowLink } from './coreUi';

export function useCustomerOptions() {
  const [options, setOptions] = useState<CustomerOptions | null>(null);
  useEffect(() => {
    api<CustomerOptions>('/api/customers/options')
      .then(setOptions)
      .catch(() => setOptions({ managers: [], specialties: [], contactRoles: [] }));
  }, []);
  return options;
}

type Tab = 'overview' | 'contacts' | 'subscription' | 'trial' | 'tickets' | 'timeline' | 'notes';

const tabs: { id: Tab; label: string }[] = [
  { id: 'overview', label: 'Overview' },
  { id: 'contacts', label: 'Contacts' },
  { id: 'subscription', label: 'Subscription' },
  { id: 'trial', label: 'Trial' },
  { id: 'tickets', label: 'Tickets' },
  { id: 'timeline', label: 'Timeline' },
  { id: 'notes', label: 'Notes' },
];

function isTab(value: string | undefined): value is Tab {
  return tabs.some((t) => t.id === value);
}

export function Customer360({ me, id, initialTab }: { me: Me; id: string; initialTab?: string }) {
  const [customer, setCustomer] = useState<CustomerDetail | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [tab, setTab] = useState<Tab>(isTab(initialTab) ? initialTab : 'overview');
  const [reload, setReload] = useState(0);
  const heading = useRef<HTMLHeadingElement>(null);
  const firstLoad = useRef(true);

  useEffect(() => {
    setError(null);
    api<CustomerDetail>(`/api/customers/${id}`)
      .then((c) => {
        setCustomer(c);
        if (firstLoad.current) {
          firstLoad.current = false;
          heading.current?.focus();
        }
      })
      .catch((e) => setError(errorMessage(e)));
  }, [id, reload]);

  useEffect(() => {
    firstLoad.current = true;
    setCustomer(null);
  }, [id]);

  const refresh = () => setReload((r) => r + 1);

  return (
    <>
      <a className="core-back" href="#/customers">
        Back to all customers
      </a>
      {error && (
        <p className="error" role="alert">
          {error}
        </p>
      )}
      {!customer && !error && (
        <div className="core-band">
          <Skeleton lines={3} label="Loading the customer…" />
        </div>
      )}
      {customer && (
        <>
          <HeaderBand customer={customer} headingRef={heading} onSaved={setCustomer} />
          <div role="tablist" aria-label="Customer" className="customers-tabs">
            {tabs.map((x) => (
              <button
                key={x.id}
                type="button"
                role="tab"
                id={`customer-tab-${x.id}`}
                aria-selected={tab === x.id}
                aria-controls={`customer-panel-${x.id}`}
                onClick={() => setTab(x.id)}
              >
                {x.label}
                {x.id === 'contacts' && customer.contacts.length > 0 && (
                  <span className="customers-count">{customer.contacts.length}</span>
                )}
                {x.id === 'tickets' && customer.support.openTickets > 0 && (
                  <span className="customers-count">{customer.support.openTickets}</span>
                )}
              </button>
            ))}
          </div>
          <div
            className="customers-panel"
            role="tabpanel"
            id={`customer-panel-${tab}`}
            aria-labelledby={`customer-tab-${tab}`}
          >
            {tab === 'overview' && (
              <div className="core-grid">
                <SubscriptionCard customer={customer} />
                <SupportCard customer={customer} />
                {can(me, P.referralsView) && <ReferralsCard accountId={customer.id} />}
                <div className="core-span">
                  <TimelineCard items={customer.timeline} limit={15} onMore={() => setTab('timeline')} />
                </div>
              </div>
            )}
            {tab === 'contacts' && <ContactsTab customerId={customer.id} onChanged={refresh} />}
            {tab === 'contacts' && can(me, P.customersEdit) && (
              <details className="card customers-reset">
                <summary>Reset practice master password</summary>
                <PracticePasswordReset accountId={customer.id} me={me} />
              </details>
            )}
            {tab === 'subscription' && <SubscriptionCard customer={customer} full />}
            {tab === 'trial' && <TrialCard customer={customer} />}
            {tab === 'tickets' && <TicketsCard customer={customer} />}
            {tab === 'timeline' && <TimelineCard items={customer.timeline} />}
            {tab === 'notes' && <NotesTab me={me} customerId={customer.id} onChanged={refresh} />}
          </div>
        </>
      )}
    </>
  );
}

// ---------- Header band ----------

function HeaderBand({
  customer: c,
  headingRef,
  onSaved,
}: {
  customer: CustomerDetail;
  headingRef: RefObject<HTMLHeadingElement | null>;
  onSaved: (c: CustomerDetail) => void;
}) {
  const [editing, setEditing] = useState(false);
  const [message, setMessage] = useState<string | null>(null);
  const bits = [
    c.orgNumberText,
    c.specialty,
    c.locations != null ? `${c.locations} ${c.locations === 1 ? 'location' : 'locations'}` : null,
  ].filter(Boolean);

  return (
    <section className="core-band customers-band" aria-labelledby="customer-heading">
      <div className="core-band-top">
        <div className="core-band-title">
          <span className="core-avatar" aria-hidden="true">
            {initials(c.name)}
          </span>
          <div>
            <h1 id="customer-heading" ref={headingRef} tabIndex={-1}>
              {c.name}
            </h1>
            {bits.length > 0 && <p className="core-band-meta">{bits.join(' · ')}</p>}
          </div>
        </div>
        {!editing && (
          <button
            type="button"
            className="secondary"
            onClick={() => {
              setMessage(null);
              setEditing(true);
            }}
          >
            Edit profile
          </button>
        )}
      </div>
      <dl className="core-facts">
        <div>
          <dt>Plan</dt>
          <dd>{c.planName ? `${c.planName} · ${intervalLabel(c.interval)}` : 'No plan yet'}</dd>
        </div>
        <div>
          <dt>Status</dt>
          <dd>
            <StatusBadge status={c.status} />
          </dd>
        </div>
        <div>
          <dt>Owner</dt>
          <dd>{c.owner?.name ?? <span className="muted">Not recorded</span>}</dd>
        </div>
        <div>
          <dt>Account manager</dt>
          <dd>{c.accountManager?.name ?? <span className="muted">No one yet</span>}</dd>
        </div>
        <div>
          <dt>Customer since</dt>
          <dd>{formatDay(c.customerSinceUtc)}</dd>
        </div>
      </dl>
      <div role="status">{message && <p className="notice ok customers-saved">{message}</p>}</div>
      {editing && (
        <ProfileForm
          customer={c}
          onCancel={() => setEditing(false)}
          onSaved={(updated) => {
            onSaved(updated);
            setEditing(false);
            setMessage('Profile saved.');
          }}
        />
      )}
    </section>
  );
}

function initials(name: string): string {
  const words = name.replace(/\(.*?\)/g, '').trim().split(/\s+/).filter(Boolean);
  return ((words[0]?.[0] ?? '') + (words[1]?.[0] ?? '')).toUpperCase() || '?';
}

function ProfileForm({
  customer: c,
  onCancel,
  onSaved,
}: {
  customer: CustomerDetail;
  onCancel: () => void;
  onSaved: (c: CustomerDetail) => void;
}) {
  const options = useCustomerOptions();
  const [specialty, setSpecialty] = useState(c.specialty ?? '');
  const [locations, setLocations] = useState(c.locations != null ? String(c.locations) : '');
  const [managerId, setManagerId] = useState(c.accountManager?.id ?? '');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  async function submit(event: FormEvent) {
    event.preventDefault();
    setError(null);
    const count = locations.trim() === '' ? null : Number(locations);
    if (count != null && (!Number.isInteger(count) || count < 0 || count > 1000)) {
      setError('Locations must be a whole number from 0 to 1,000.');
      return;
    }
    const body: ProfileInput = {
      specialty: specialty.trim() || null,
      locations: count,
      accountManagerId: managerId || null,
    };
    setBusy(true);
    try {
      onSaved(await api<CustomerDetail>(`/api/customers/${c.id}/profile`, { method: 'POST', body }));
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  const managers = options?.managers ?? [];
  const managerMissing = c.accountManager && !managers.some((m) => m.id === c.accountManager?.id);

  return (
    <form className="customers-profile" onSubmit={submit} aria-label="Edit profile">
      <div className="grid-form">
        <div className="field">
          <label htmlFor="profile-specialty">Specialty</label>
          <input
            id="profile-specialty"
            list="profile-specialties"
            maxLength={100}
            value={specialty}
            onChange={(e) => setSpecialty(e.target.value)}
          />
          <datalist id="profile-specialties">
            {options?.specialties.map((s) => <option key={s} value={s} />)}
          </datalist>
        </div>
        <div className="field">
          <label htmlFor="profile-locations">Locations</label>
          <input
            id="profile-locations"
            inputMode="numeric"
            value={locations}
            onChange={(e) => setLocations(e.target.value)}
          />
        </div>
        <div className="field">
          <label htmlFor="profile-manager">Account manager</label>
          <select id="profile-manager" value={managerId} onChange={(e) => setManagerId(e.target.value)}>
            <option value="">No one</option>
            {managerMissing && c.accountManager && (
              <option value={c.accountManager.id}>{c.accountManager.name} (no longer eligible)</option>
            )}
            {managers.map((m) => (
              <option key={m.id} value={m.id}>
                {m.name}
              </option>
            ))}
          </select>
        </div>
      </div>
      {error && (
        <p className="error" role="alert">
          {error}
        </p>
      )}
      <div className="row">
        <button type="submit" className="primary" disabled={busy}>
          {busy ? 'Saving…' : 'Save profile'}
        </button>
        <button type="button" className="secondary" onClick={onCancel} disabled={busy}>
          Cancel
        </button>
      </div>
    </form>
  );
}

// ---------- Cards ----------

function SubscriptionCard({ customer: c, full = false }: { customer: CustomerDetail; full?: boolean }) {
  const s = c.subscription;
  return (
    <section className="card" aria-labelledby="customer-sub-heading">
      <div className="core-card-head">
        <h2 id="customer-sub-heading">Subscription</h2>
        <a className="customers-card-link" href={s.billingLink}>
          Billing page
        </a>
      </div>
      <dl className="facts">
        <dt>Status</dt>
        <dd>
          <StatusBadge status={s.status} />
          {s.cancelAtPeriodEnd && <span className="badge warn"> Cancels at period end</span>}
        </dd>
        <dt>Plan</dt>
        <dd>{s.planName ? `${s.planName} (${s.planCode})` : 'No plan yet'}</dd>
        <dt>Billing</dt>
        <dd>{intervalLabel(s.interval)}</dd>
        <dt>Practitioner count</dt>
        <dd>{s.places}</dd>
        {s.planCode && (
          <>
            <dt>Price</dt>
            <dd>
              {formatMoney(s.priceExGstCents)} ex GST each {s.interval === 'year' ? 'year' : 'month'}
            </dd>
          </>
        )}
        <dt>{s.cancelAtPeriodEnd ? 'Ends' : 'Renews'}</dt>
        <dd>{formatDay(s.currentPeriodEndUtc)}</dd>
        {full && (
          <>
            <dt>Pays by</dt>
            <dd>{s.paymentMethodLabel ?? 'Not set up yet'}</dd>
            <dt>Stripe subscription</dt>
            <dd>{s.hasStripeSubscription ? 'Yes' : 'Not yet'}</dd>
            <dt>Kavanii practice id</dt>
            <dd>
              <code>{c.practiceId}</code>
            </dd>
          </>
        )}
      </dl>
      {full && (
        <p className="muted small">
          <a href={s.billingLink}>Open the billing page</a> for invoices, checkout links, legacy prices and cancelling.
        </p>
      )}
    </section>
  );
}

function SupportCard({ customer: c }: { customer: CustomerDetail }) {
  const s = c.support;
  return (
    <section className="card" aria-labelledby="customer-support-heading">
      <div className="core-card-head">
        <h2 id="customer-support-heading">Support</h2>
        <a className="customers-card-link" href={s.link}>
          Support desk
        </a>
      </div>
      <dl className="facts">
        <dt>Open tickets</dt>
        <dd>{s.openTickets > 0 ? <span className="badge warn">{s.openTickets}</span> : '0'}</dd>
        <dt>All tickets</dt>
        <dd>{s.totalTickets}</dd>
        <dt>Last ticket</dt>
        <dd>
          {s.lastTicket ? (
            <>
              <a href={s.lastTicket.link}>
                {s.lastTicket.number}: {s.lastTicket.subject}
              </a>{' '}
              <span className="muted small">
                {statusLabel(s.lastTicket.status)}, {formatDate(s.lastTicket.createdUtc)}
              </span>
            </>
          ) : (
            'None yet'
          )}
        </dd>
      </dl>
    </section>
  );
}

function TrialCard({ customer: c }: { customer: CustomerDetail }) {
  const t = c.trial;
  return (
    <section className="card" aria-labelledby="customer-trial-heading">
      <h2 id="customer-trial-heading">Trial</h2>
      <dl className="facts">
        <dt>Status</dt>
        <dd>
          <StatusBadge status={t.status} />
          {t.onTrial && t.daysLeft != null && (
            <span className="muted small">
              {' '}
              {t.daysLeft === 0 ? 'Ends today' : `${t.daysLeft} ${t.daysLeft === 1 ? 'day' : 'days'} left`}
            </span>
          )}
        </dd>
        <dt>Started</dt>
        <dd>{formatDay(t.trialStartedUtc, 'Not recorded')}</dd>
        <dt>Ends</dt>
        <dd>{formatTrialEnd(t.trialEndsUtc)}</dd>
        <dt>Sales rep</dt>
        <dd>{t.salesRep?.name ?? <span className="muted">No one yet</span>}</dd>
        <dt>Onboarding</dt>
        <dd>
          {t.onboardingPercent != null ? (
            <span className="customers-meter">
              <progress max={100} value={t.onboardingPercent} aria-label="Onboarding progress" />{' '}
              {t.onboardingPercent}%
            </span>
          ) : (
            <span className="muted">Not reported</span>
          )}
        </dd>
        <dt>Last active in Kavanii</dt>
        <dd>{t.lastActiveUtc ? formatDate(t.lastActiveUtc) : <span className="muted">Not reported</span>}</dd>
      </dl>
    </section>
  );
}

function TicketsCard({ customer: c }: { customer: CustomerDetail }) {
  const s = c.support;
  return (
    <section className="card" aria-labelledby="customer-tickets-heading">
      <h2 id="customer-tickets-heading">Tickets</h2>
      <p className="muted small">
        {s.openTickets} open of {s.totalTickets}.{' '}
        {s.totalTickets > s.recent.length && `Showing the latest ${s.recent.length}. `}
        <a href={s.link}>Open the support desk</a>
      </p>
      {s.recent.length === 0 ? (
        <EmptyState icon="ticket" title="No tickets yet">
          <p>Tickets this practice raises show here.</p>
        </EmptyState>
      ) : (
        <table className="responsive core-table customers-tickets">
          <thead>
            <tr>
              <th scope="col">Ticket</th>
              <th scope="col">Subject</th>
              <th scope="col">Status</th>
              <th scope="col">Raised</th>
              <th scope="col">Last activity</th>
            </tr>
          </thead>
          <tbody>
            {s.recent.map((t: TicketBrief) => (
              <tr key={t.id} {...rowLink(t.link)}>
                <td data-label="Ticket">
                  <a href={t.link}>{t.number}</a>
                </td>
                <td data-label="Subject">{t.subject}</td>
                <td data-label="Status">
                  <span className={`badge ${statusTone(t.status)}`}>{statusLabel(t.status)}</span>
                </td>
                <td data-label="Raised">{formatDate(t.createdUtc)}</td>
                <td data-label="Last activity">{formatDate(t.updatedUtc)}</td>
              </tr>
            ))}
          </tbody>
        </table>
      )}
    </section>
  );
}

function TimelineCard({ items, limit, onMore }: { items: TimelineItem[]; limit?: number; onMore?: () => void }) {
  const shown = limit ? items.slice(0, limit) : items;
  return (
    <section className="card" aria-labelledby="customer-timeline-heading">
      <h2 id="customer-timeline-heading">Timeline</h2>
      {shown.length === 0 ? (
        <EmptyState icon="audit" title="Nothing has happened here yet">
          <p>Billing changes, tickets and notes appear here as they happen.</p>
        </EmptyState>
      ) : (
        <ol className="customers-timeline">
          {shown.map((t, i) => (
            <li key={`${t.whenUtc}-${i}`} className={`customers-tl-${t.kind}`}>
              <span className="customers-tl-kind">{timelineKindLabels[t.kind]}</span>
              <div className="customers-tl-body">
                <p className="customers-tl-title">
                  {t.link ? <a href={t.link}>{t.title}</a> : t.title}
                </p>
                {t.detail && <p className="customers-tl-detail">{t.detail}</p>}
                <p className="muted small">
                  {formatDate(t.whenUtc)}
                  {t.by && ` · ${t.by}`}
                </p>
              </div>
            </li>
          ))}
        </ol>
      )}
      {limit && onMore && items.length > limit && (
        <button type="button" className="secondary" onClick={onMore}>
          See the whole timeline
        </button>
      )}
    </section>
  );
}
