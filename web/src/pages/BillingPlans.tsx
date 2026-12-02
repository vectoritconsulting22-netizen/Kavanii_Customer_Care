import { useEffect, useRef, useState, type FormEvent, type KeyboardEvent } from 'react';
import {
  api,
  canEditPricing,
  errorMessage,
  formatMoney,
  gstOf,
  parseDollars,
  type Me,
  type PlanSyncResult,
} from '../api';
import { canActOnBilling } from './Billing';
import { AddOnsTab } from './pricingAddOns';
import type { PricingPlan, PricingPlanList } from './pricingApi';
import { PoliciesTab, VersionsTab } from './pricingPolicies';
import { PromotionsTab } from './pricingPromotions';
import { SkeletonRows, useInlineConfirm } from './coreUi';
import './pricing.css';

type Tab = 'plans' | 'addons' | 'promotions' | 'versions' | 'policies';

const tabs: { id: Tab; label: string }[] = [
  { id: 'plans', label: 'Plans' },
  { id: 'addons', label: 'Add-ons & credits' },
  { id: 'promotions', label: 'Promotions & codes' },
  { id: 'versions', label: 'Price versions' },
  { id: 'policies', label: 'Policies' },
];

const tabKey = 'kbo.pricing.tab';

function savedTab(): Tab {
  try {
    const value = window.sessionStorage.getItem(tabKey);
    return tabs.some((t) => t.id === value) ? (value as Tab) : 'plans';
  } catch {
    return 'plans';
  }
}

export function PlansView({ me }: { me: Me }) {
  const [tab, setTab] = useState<Tab>(savedTab);
  const buttons = useRef<(HTMLButtonElement | null)[]>([]);

  function choose(next: Tab, focus = false) {
    setTab(next);
    try {
      window.sessionStorage.setItem(tabKey, next);
    } catch {
      // Remembering the tab is only a convenience.
    }
    if (focus) buttons.current[tabs.findIndex((t) => t.id === next)]?.focus();
  }

  function onKey(event: KeyboardEvent<HTMLButtonElement>, index: number) {
    const step = event.key === 'ArrowRight' ? 1 : event.key === 'ArrowLeft' ? -1 : 0;
    if (step === 0) return;
    event.preventDefault();
    choose(tabs[(index + step + tabs.length) % tabs.length].id, true);
  }

  return (
    <>
      <div role="tablist" aria-label="Subscription configuration" className="pricing-tabs">
        {tabs.map((t, i) => (
          <button
            key={t.id}
            ref={(el) => {
              buttons.current[i] = el;
            }}
            type="button"
            role="tab"
            id={`pricing-tab-${t.id}`}
            aria-selected={tab === t.id}
            aria-controls={`pricing-panel-${t.id}`}
            tabIndex={tab === t.id ? 0 : -1}
            onClick={() => choose(t.id)}
            onKeyDown={(e) => onKey(e, i)}
          >
            {t.label}
          </button>
        ))}
      </div>
      <p className="muted small pricing-note">
        Changing a price makes a new version; existing customers keep theirs until moved. Only Platform Owners can edit.
      </p>
      <div role="tabpanel" id={`pricing-panel-${tab}`} aria-labelledby={`pricing-tab-${tab}`}>
        {tab === 'plans' && <PlansTab me={me} />}
        {tab === 'addons' && <AddOnsTab me={me} />}
        {tab === 'promotions' && <PromotionsTab me={me} />}
        {tab === 'versions' && <VersionsTab />}
        {tab === 'policies' && <PoliciesTab me={me} />}
      </div>
    </>
  );
}

function PlansTab({ me }: { me: Me }) {
  const [data, setData] = useState<PricingPlanList | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [editing, setEditing] = useState<PricingPlan | null>(null);
  const [message, setMessage] = useState<string | null>(null);
  const canEdit = canEditPricing(me);
  const canSync = canActOnBilling(me);

  async function load() {
    setError(null);
    try {
      setData(await api<PricingPlanList>('/api/pricing/plans'));
    } catch (e) {
      setError(errorMessage(e));
    }
  }

  useEffect(() => {
    void load();
  }, []);

  const needsSync = data?.plans.some((p) => p.needsSync) ?? false;

  return (
    <>
      <div role="status">{message && <p className="notice ok">{message}</p>}</div>

      {editing && (
        <EditPlan
          plan={editing}
          onClose={() => setEditing(null)}
          onSaved={async (saved, newVersion) => {
            setEditing(null);
            setMessage(
              `Saved ${saved.name}${newVersion ? ` as version ${saved.version}` : ''}.` +
                (saved.needsSync ? ' Use Sync plans to Stripe so new checkouts use the change.' : ''),
            );
            await load();
          }}
        />
      )}

      <section className="card" aria-labelledby="plans-heading">
        <h2 id="plans-heading">Plans</h2>
        <p className="muted small">
          Prices exclude GST; the amount including 10% GST is shown under each. Annual is usually 10 times monthly (2
          months free). Stripe keeps existing customers on the price they signed up at until their plan is changed.
        </p>
        {error && (
          <p className="error" role="alert">
            {error}
          </p>
        )}
        {!data && !error && (
          <p className="visually-hidden" role="status">
            Loading plans…
          </p>
        )}
        {(data || !error) && (
          <table className="responsive core-table pricing-table">
            <thead>
              <tr>
                <th scope="col">Plan</th>
                <th scope="col" className="num">
                  Month
                </th>
                <th scope="col" className="num">
                  Year
                </th>
                <th scope="col" className="num">
                  Practitioners
                </th>
                <th scope="col">Extra each</th>
                <th scope="col">Version</th>
                <th scope="col">Status</th>
                {canEdit && (
                  <th scope="col">
                    <span className="visually-hidden">Actions</span>
                  </th>
                )}
              </tr>
            </thead>
            {!data ? (
              <SkeletonRows columns={canEdit ? 8 : 7} rows={5} />
            ) : (
            <tbody>
              {data.plans.map((p) => (
                <tr key={p.code}>
                  <td data-label="Plan">
                    <strong>{p.name}</strong>
                    <br />
                    <span className="muted small">{p.code}</span>
                  </td>
                  <td data-label="Month" className="num">
                    <Price cents={p.monthlyExGstCents} />
                  </td>
                  <td data-label="Year" className="num">
                    <Price cents={p.annualExGstCents} />
                  </td>
                  <td data-label="Practitioners" className="num">
                    {p.includedPractitioners}
                    <br />
                    <span className="muted small">
                      {p.includedLocations} location{p.includedLocations === 1 ? '' : 's'}
                    </span>
                  </td>
                  <td data-label="Extra each">
                    {p.extraPractitionerCents > 0 ? (
                      <>
                        {formatMoney(p.extraPractitionerCents)} <span className="muted small">a practitioner</span>
                      </>
                    ) : (
                      <span className="muted">None</span>
                    )}
                    {p.extraLocationCents > 0 && (
                      <>
                        <br />
                        <span className="muted small">{formatMoney(p.extraLocationCents)} a location</span>
                      </>
                    )}
                  </td>
                  <td data-label="Version">v{p.version}</td>
                  <td data-label="Status">
                    {p.active ? <span className="badge ok">Active</span> : <span className="badge neutral">Hidden</span>}{' '}
                    {p.needsSync ? (
                      <span className="badge warn">Needs syncing</span>
                    ) : (
                      <span className="badge ok">In Stripe</span>
                    )}
                  </td>
                  {canEdit && (
                    <td data-label="Actions" className="actions">
                      <button type="button" className="secondary" onClick={() => setEditing(p)}>
                        Edit<span className="visually-hidden"> {p.name}</span>
                      </button>
                    </td>
                  )}
                </tr>
              ))}
            </tbody>
            )}
          </table>
        )}
      </section>

      {data && canSync && <SyncPlans stripeConnected={data.stripeConnected} needsSync={needsSync} onSynced={load} />}
      {data && !canSync && needsSync && (
        <p className="muted">Some plans need syncing to Stripe. Billing staff or an Admin can do this.</p>
      )}
    </>
  );
}

export function Price({ cents }: { cents: number }) {
  return (
    <>
      {formatMoney(cents)} <span className="muted small">ex GST</span>
      <br />
      <span className="muted small">{formatMoney(cents + gstOf(cents))} inc GST</span>
    </>
  );
}

function SyncPlans({
  stripeConnected,
  needsSync,
  onSynced,
}: {
  stripeConnected: boolean;
  needsSync: boolean;
  onSynced: () => void | Promise<void>;
}) {
  const [busy, setBusy] = useState(false);
  const [result, setResult] = useState<PlanSyncResult | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [ask, confirmUi] = useInlineConfirm();

  async function sync() {
    const ok = await ask(
      'Sync plans to Stripe?\n\nStripe gets a product for each plan and a monthly and annual price. A changed price becomes a new Stripe price and the old one is archived. Practices already paying stay on their current price until their plan is changed.',
    );
    if (!ok) return;
    setBusy(true);
    setError(null);
    setResult(null);
    try {
      setResult(await api<PlanSyncResult>('/api/billing/plans/sync', { method: 'POST' }));
      await onSynced();
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  return (
    <section className="card" aria-labelledby="sync-plans-heading">
      <h2 id="sync-plans-heading">Stripe</h2>
      {!stripeConnected ? (
        <p>Billing isn't connected to Stripe on this server, so plans can't be synced yet.</p>
      ) : (
        <p>{needsSync ? 'Some plans have changes Stripe doesn’t have yet.' : 'Stripe has the current plans.'}</p>
      )}
      <button type="button" className="primary" onClick={sync} disabled={busy || !stripeConnected}>
        {busy ? 'Syncing…' : 'Sync plans to Stripe'}
      </button>
      {confirmUi}
      {error && (
        <p className="error" role="alert">
          {error}
        </p>
      )}
      <div role="status">
        {result && (
          <div className="notice ok">
            <p>Synced to Stripe. {result.taxRate}</p>
            <ul>
              {result.plans.map((p) => (
                <li key={p.code}>
                  {p.name}: {p.result}
                </li>
              ))}
            </ul>
          </div>
        )}
      </div>
    </section>
  );
}

function wholeNumber(text: string): number | null {
  return /^\d+$/.test(text.trim()) ? parseInt(text.trim(), 10) : null;
}

function EditPlan({
  plan,
  onClose,
  onSaved,
}: {
  plan: PricingPlan;
  onClose: () => void;
  onSaved: (saved: PricingPlan, newVersion: boolean) => void | Promise<void>;
}) {
  const [name, setName] = useState(plan.name);
  const [monthly, setMonthly] = useState((plan.monthlyExGstCents / 100).toFixed(2));
  const [annual, setAnnual] = useState((plan.annualExGstCents / 100).toFixed(2));
  const [practitioners, setPractitioners] = useState(String(plan.includedPractitioners));
  const [extraPractitioner, setExtraPractitioner] = useState((plan.extraPractitionerCents / 100).toFixed(2));
  const [locations, setLocations] = useState(String(plan.includedLocations));
  const [extraLocation, setExtraLocation] = useState((plan.extraLocationCents / 100).toFixed(2));
  const [active, setActive] = useState(plan.active);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const heading = useRef<HTMLHeadingElement>(null);
  useEffect(() => heading.current?.focus(), [plan.code]);
  const [ask, confirmUi] = useInlineConfirm();

  const monthlyCents = parseDollars(monthly);
  const annualCents = parseDollars(annual);
  const extraPractitionerCents = parseDollars(extraPractitioner);
  const extraLocationCents = parseDollars(extraLocation);
  const includedPractitioners = wholeNumber(practitioners);
  const includedLocations = wholeNumber(locations);

  async function submit(event: FormEvent) {
    event.preventDefault();
    if (monthlyCents == null || annualCents == null || extraPractitionerCents == null || extraLocationCents == null) {
      setError('Enter prices in dollars, for example 85 or 85.00.');
      return;
    }
    if (includedPractitioners == null || includedLocations == null) {
      setError('Enter whole numbers for practitioners and locations.');
      return;
    }
    const versionChanged =
      monthlyCents !== plan.monthlyExGstCents ||
      annualCents !== plan.annualExGstCents ||
      includedPractitioners !== plan.includedPractitioners ||
      extraPractitionerCents !== plan.extraPractitionerCents ||
      includedLocations !== plan.includedLocations ||
      extraLocationCents !== plan.extraLocationCents;
    if (
      versionChanged &&
      !(await ask(
        `Make version ${plan.version + 1} of ${plan.name}: ${formatMoney(monthlyCents)} a month and ${formatMoney(annualCents)} a year (ex GST)?\n\nNew checkouts use it after you sync plans to Stripe. Existing customers keep their current price until they're moved.`,
        { confirmLabel: `Make version ${plan.version + 1}` },
      ))
    )
      return;
    setBusy(true);
    setError(null);
    try {
      const saved = await api<PricingPlan>(`/api/pricing/plans/${plan.code}`, {
        method: 'PUT',
        body: {
          name,
          monthlyExGstCents: monthlyCents,
          annualExGstCents: annualCents,
          includedPractitioners,
          extraPractitionerCents,
          includedLocations,
          extraLocationCents,
          active,
        },
      });
      await onSaved(saved, versionChanged);
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  return (
    <section className="card highlight" aria-labelledby="edit-plan-heading">
      <h2 id="edit-plan-heading" ref={heading} tabIndex={-1}>
        Edit {plan.name} ({plan.code}), now v{plan.version}
      </h2>
      <form onSubmit={submit} className="grid-form">
        <div className="field">
          <label htmlFor="plan-name">Name</label>
          <input id="plan-name" required maxLength={100} value={name} onChange={(e) => setName(e.target.value)} />
        </div>
        <div className="field">
          <label htmlFor="plan-monthly">Monthly price, $ ex GST</label>
          <input
            id="plan-monthly"
            inputMode="decimal"
            required
            value={monthly}
            onChange={(e) => setMonthly(e.target.value)}
            aria-describedby="plan-monthly-inc"
          />
          <p id="plan-monthly-inc" className="muted small">
            {monthlyCents == null ? 'Not a valid amount' : `${formatMoney(monthlyCents + gstOf(monthlyCents))} inc GST`}
          </p>
        </div>
        <div className="field">
          <label htmlFor="plan-annual">Annual price, $ ex GST</label>
          <input
            id="plan-annual"
            inputMode="decimal"
            required
            value={annual}
            onChange={(e) => setAnnual(e.target.value)}
            aria-describedby="plan-annual-inc"
          />
          <p id="plan-annual-inc" className="muted small">
            {annualCents == null ? 'Not a valid amount' : `${formatMoney(annualCents + gstOf(annualCents))} inc GST`}
            {monthlyCents != null && annualCents != null && annualCents !== monthlyCents * 10 && (
              <> · 10 × monthly would be {formatMoney(monthlyCents * 10)}</>
            )}
          </p>
        </div>
        <div className="field">
          <label htmlFor="plan-practitioners">Practitioners included</label>
          <input
            id="plan-practitioners"
            inputMode="numeric"
            required
            value={practitioners}
            onChange={(e) => setPractitioners(e.target.value)}
          />
        </div>
        <div className="field">
          <label htmlFor="plan-extra-practitioner">Extra practitioner, $ a month ex GST</label>
          <input
            id="plan-extra-practitioner"
            inputMode="decimal"
            required
            value={extraPractitioner}
            onChange={(e) => setExtraPractitioner(e.target.value)}
            aria-describedby="plan-extra-practitioner-help"
          />
          <p id="plan-extra-practitioner-help" className="muted small">
            0 means extra practitioners aren't offered.
          </p>
        </div>
        <div className="field">
          <label htmlFor="plan-locations">Locations included</label>
          <input
            id="plan-locations"
            inputMode="numeric"
            required
            value={locations}
            onChange={(e) => setLocations(e.target.value)}
          />
        </div>
        <div className="field">
          <label htmlFor="plan-extra-location">Extra location, $ a month ex GST</label>
          <input
            id="plan-extra-location"
            inputMode="decimal"
            required
            value={extraLocation}
            onChange={(e) => setExtraLocation(e.target.value)}
          />
        </div>
        <div className="field checkbox">
          <input id="plan-active" type="checkbox" checked={active} onChange={(e) => setActive(e.target.checked)} />
          <label htmlFor="plan-active">Offered to practices (active)</label>
        </div>
        {error && (
          <p className="error" role="alert">
            {error}
          </p>
        )}
        <div className="row">
          <button type="submit" className="primary" disabled={busy}>
            {busy ? 'Saving…' : 'Save plan'}
          </button>
          <button type="button" className="secondary" onClick={onClose}>
            Cancel
          </button>
        </div>
        {confirmUi && <div className="pricing-wide">{confirmUi}</div>}
      </form>
      <p className="muted small">
        A price change makes a new version. Customers already paying stay on their current price until they're moved.
      </p>
    </section>
  );
}
