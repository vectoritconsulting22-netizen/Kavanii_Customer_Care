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
import { pricingModelLabels, type PricingModel, type PricingPlan, type PricingPlanList } from './pricingApi';
import { FeaturesTab } from './pricingFeatures';
import { PriceMovesTab } from './pricingMoves';
import { PoliciesTab, VersionsTab } from './pricingPolicies';
import { PromotionsTab } from './pricingPromotions';
import { BmDrawer, BmHelp, BmTiles } from './billingMoneyUi';
import { Skeleton, useInlineConfirm } from './coreUi';
import './pricing.css';

type Tab = 'plans' | 'features' | 'moves' | 'addons' | 'promotions' | 'versions' | 'policies';

const tabs: { id: Tab; label: string }[] = [
  { id: 'plans', label: 'Plans' },
  { id: 'features', label: 'Features' },
  { id: 'moves', label: 'Price changes' },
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
    <div className="bm bm-plans">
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
      <div role="tabpanel" id={`pricing-panel-${tab}`} aria-labelledby={`pricing-tab-${tab}`}>
        {tab === 'plans' && <PlansTab me={me} />}
        {tab === 'features' && <FeaturesTab me={me} />}
        {tab === 'moves' && <PriceMovesTab me={me} />}
        {tab === 'addons' && <AddOnsTab me={me} />}
        {tab === 'promotions' && <PromotionsTab me={me} />}
        {tab === 'versions' && <VersionsTab />}
        {tab === 'policies' && <PoliciesTab me={me} />}
      </div>
    </div>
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
  const plans = data?.plans ?? [];
  const active = plans.filter((p) => p.active);
  const cheapest = active.length ? Math.min(...active.map((p) => p.monthlyExGstCents)) : null;
  const dearest = active.length ? Math.max(...active.map((p) => p.monthlyExGstCents)) : null;

  return (
    <>
      <BmTiles
        label="Plans at a glance"
        columns={3}
        tiles={[
          { id: 'active', label: 'Plans offered', value: data ? active.length : '…', note: data ? `${plans.length - active.length} hidden` : undefined, tone: 'accent' },
          {
            id: 'range',
            label: 'Monthly prices',
            value: cheapest == null ? <span className="bm-quiet">No plans yet</span> : cheapest === dearest ? formatMoney(cheapest) : `${formatMoney(cheapest)} to ${formatMoney(dearest!)}`,
            note: 'Ex GST',
            tone: 'neutral',
          },
          {
            id: 'sync',
            label: 'Stripe',
            value: data ? (needsSync ? `${plans.filter((p) => p.needsSync).length} to sync` : 'Up to date') : '…',
            note: data && !data.stripeConnected ? 'Not connected on this server' : 'New checkouts use what Stripe has',
            tone: needsSync ? 'warn' : 'ok',
          },
        ]}
      />

      <div role="status">{message && <p className="notice ok bm-msg">{message}</p>}</div>

      <section className="card" aria-labelledby="plans-heading">
        <div className="bm-head">
          <div className="bm-head-text">
            <h2 id="plans-heading">Plans</h2>
            <p className="bm-head-sub">
              Prices exclude GST; the amount with 10% GST is shown under each. {canEdit ? 'Choose Edit on a plan to change it.' : 'Only Platform Owners can edit plans.'}
            </p>
          </div>
        </div>
        <BmHelp>
          <p>
            Annual is usually 10 times monthly (2 months free). Changing a price makes a new version: Stripe keeps existing customers on the price they
            signed up at until their plan is changed.
          </p>
        </BmHelp>
        {error && (
          <p className="error" role="alert">
            {error}
          </p>
        )}
        {!data && !error && <Skeleton lines={4} label="Loading plans…" />}
        {data && plans.length === 0 && <p className="muted">No plans yet.</p>}
        {data && plans.length > 0 && (
          <ul className="bm-plan-cards" aria-label="Plans" style={{ listStyle: 'none', margin: '1rem 0 0', padding: 0 }}>
            {plans.map((p) => (
              <li key={p.code} className={`bm-plan${p.active ? '' : ' is-hidden'}`}>
                <div className="bm-plan-top">
                  <div>
                    <h3>{p.name}</h3>
                    <span className="bm-plan-code">
                      {p.code} · v{p.version}
                    </span>
                  </div>
                  {p.active ? <span className="badge ok">Active</span> : <span className="badge neutral">Hidden</span>}
                </div>
                <div>
                  <div className="bm-plan-price">
                    <strong>{formatMoney(p.monthlyExGstCents)}</strong>
                    <span>a month ex GST</span>
                  </div>
                  <span className="bm-sub">{formatMoney(p.monthlyExGstCents + gstOf(p.monthlyExGstCents))} inc GST</span>
                </div>
                <ul className="bm-plan-lines">
                  <li>
                    <span>Year</span>
                    <span>
                      {formatMoney(p.annualExGstCents)} <span className="muted">({formatMoney(p.annualExGstCents + gstOf(p.annualExGstCents))} inc GST)</span>
                    </span>
                  </li>
                  <li>
                    <span>{p.unitLabel ? `${p.unitLabel[0].toUpperCase()}${p.unitLabel.slice(1)}s included` : 'Practitioners included'}</span>
                    <span>{p.includedPractitioners}</span>
                  </li>
                  <li>
                    <span>Extra each</span>
                    <span>{p.extraPractitionerCents > 0 ? `${formatMoney(p.extraPractitionerCents)} a month` : 'Not offered'}</span>
                  </li>
                  <li>
                    <span>Priced</span>
                    <span>{pricingModelLabels[p.pricingModel] ?? p.pricingModel}</span>
                  </li>
                </ul>
                <div className="bm-plan-foot">
                  {p.needsSync ? <span className="badge warn">Needs syncing</span> : <span className="badge ok">In Stripe</span>}
                  {canEdit && (
                    <button type="button" className="secondary small" onClick={() => setEditing(p)} aria-haspopup="dialog">
                      Edit<span className="visually-hidden"> {p.name}</span>
                    </button>
                  )}
                </div>
              </li>
            ))}
          </ul>
        )}
      </section>

      {data && canSync && <SyncPlans stripeConnected={data.stripeConnected} needsSync={needsSync} onSynced={load} />}
      {data && !canSync && needsSync && <p className="muted">Some plans need syncing to Stripe. Billing staff or an Admin can do this.</p>}

      {editing && (
        <BmDrawer title={`Edit ${editing.name}`} sub={`${editing.code}, now version ${editing.version}`} onClose={() => setEditing(null)} wide>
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
        </BmDrawer>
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
    <section className={`bm-sync${needsSync && stripeConnected ? ' needs' : ''}`} aria-labelledby="sync-plans-heading">
      <div className="bm-sync-text">
        <h2 id="sync-plans-heading" className="bm-section-title">
          Stripe
        </h2>
        {!stripeConnected ? (
          <p className="muted small">Billing isn't connected to Stripe on this server, so plans can't be synced yet.</p>
        ) : (
          <p className="small">{needsSync ? 'Some plans have changes Stripe doesn’t have yet.' : 'Stripe has the current plans.'}</p>
        )}
      </div>
      <button type="button" className="primary" onClick={sync} disabled={busy || !stripeConnected}>
        {busy ? 'Syncing…' : 'Sync plans to Stripe'}
      </button>
      {confirmUi && <div className="bm-sync-result">{confirmUi}</div>}
      {error && (
        <p className="error" role="alert">
          {error}
        </p>
      )}
      <div role="status" className="bm-sync-result">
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
  const [active, setActive] = useState(plan.active);
  const [pricingModel, setPricingModel] = useState<PricingModel>(plan.pricingModel ?? 'per_practitioner');
  const [unitLabel, setUnitLabel] = useState(plan.unitLabel ?? 'practitioner');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const heading = useRef<HTMLHeadingElement>(null);
  useEffect(() => heading.current?.focus(), [plan.code]);
  const [ask, confirmUi] = useInlineConfirm();

  const monthlyCents = parseDollars(monthly);
  const annualCents = parseDollars(annual);
  const extraPractitionerCents = parseDollars(extraPractitioner);
  const includedPractitioners = wholeNumber(practitioners);

  async function submit(event: FormEvent) {
    event.preventDefault();
    if (monthlyCents == null || annualCents == null || extraPractitionerCents == null) {
      setError('Enter prices in dollars, for example 85 or 85.00.');
      return;
    }
    if (includedPractitioners == null) {
      setError('Enter a whole number of practitioners.');
      return;
    }
    const versionChanged =
      monthlyCents !== plan.monthlyExGstCents ||
      annualCents !== plan.annualExGstCents ||
      includedPractitioners !== plan.includedPractitioners ||
      extraPractitionerCents !== plan.extraPractitionerCents;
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
          active,
          pricingModel,
          unitLabel,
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
    <section aria-labelledby="edit-plan-heading">
      <h3 id="edit-plan-heading" ref={heading} tabIndex={-1} className="visually-hidden">
        Edit {plan.name} ({plan.code}), now v{plan.version}
      </h3>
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
          <label htmlFor="plan-model">How it's priced</label>
          <select
            id="plan-model"
            value={pricingModel}
            onChange={(e) => setPricingModel(e.target.value as PricingModel)}
          >
            <option value="per_practitioner">{pricingModelLabels.per_practitioner}</option>
            <option value="per_resident" disabled>
              {pricingModelLabels.per_resident}
            </option>
          </select>
        </div>
        <div className="field">
          <label htmlFor="plan-unit">One unit is called</label>
          <input
            id="plan-unit"
            required
            maxLength={30}
            value={unitLabel}
            onChange={(e) => setUnitLabel(e.target.value)}
          />
        </div>
        <div className="field checkbox">
          <input id="plan-active" type="checkbox" checked={active} onChange={(e) => setActive(e.target.checked)} />
          <label htmlFor="plan-active">Offered to practices (active)</label>
        </div>
        {error && (
          <p className="error pricing-wide" role="alert">
            {error}
          </p>
        )}
        <div className="row pricing-wide">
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
