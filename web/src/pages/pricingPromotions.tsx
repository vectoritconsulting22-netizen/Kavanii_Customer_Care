import { useEffect, useRef, useState, type FormEvent } from 'react';
import { api, canEditPricing, errorMessage, formatDay, formatMoney, parseDollars, type Me } from '../api';
import { canActOnBilling } from './Billing';
import { EmptyState, Skeleton, useInlineConfirm } from './coreUi';
import {
  audienceLabels,
  promotionKindLabels,
  promotionStatusLabels,
  promotionTargetLabels,
  type AddOnList,
  type Promotion,
  type PromotionAction,
  type PromotionAudience,
  type PromotionDuration,
  type PromotionKind,
  type PromotionRequest,
  type PromotionStatus,
  type PromotionTarget,
  type PricingPlanList,
} from './pricingApi';

const statusTone: Record<PromotionStatus, string> = {
  draft: 'neutral',
  'pending-approval': 'warn',
  live: 'ok',
  ended: 'neutral',
};

export function describeDiscount(p: Pick<Promotion, 'kind' | 'value'>): string {
  switch (p.kind) {
    case 'percent':
      return `${p.value}% off`;
    case 'amount':
      return `${formatMoney(p.value)} off`;
    case 'free-months':
      return `${p.value} free month${p.value === 1 ? '' : 's'}`;
    default:
      return `${p.value} free credits`;
  }
}

function describeTarget(p: Promotion): string {
  if (p.appliesTo === 'plans') return p.appliesToCodes.join(', ');
  if (p.appliesTo === 'add-on') return `Add-on ${p.appliesToCodes.join(', ')}`;
  return promotionTargetLabels[p.appliesTo];
}

function describeDuration(p: Promotion): string {
  if (p.duration === 'repeating') return `${p.durationMonths} month${p.durationMonths === 1 ? '' : 's'}`;
  return p.duration === 'once' ? 'First invoice' : 'Forever';
}

export function PromotionsTab({ me }: { me: Me }) {
  const [rows, setRows] = useState<Promotion[] | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [message, setMessage] = useState<string | null>(null);
  const [editing, setEditing] = useState<Promotion | 'new' | null>(null);
  const [busyId, setBusyId] = useState<string | null>(null);
  const canAct = canActOnBilling(me);
  const isOwner = canEditPricing(me);
  const [ask, confirmUi] = useInlineConfirm();
  const [confirmingId, setConfirmingId] = useState<string | null>(null);

  async function load() {
    setError(null);
    try {
      setRows(await api<Promotion[]>('/api/pricing/promotions'));
    } catch (e) {
      setError(errorMessage(e));
    }
  }

  useEffect(() => {
    void load();
  }, []);

  async function act(p: Promotion, action: 'submit' | 'approve' | 'end') {
    const prompts = {
      submit: `Send ${p.code} to a Platform Owner for approval?`,
      approve: `Make ${p.code} live?\n\nThis creates the coupon and code in Stripe. Practices can use it straight away.`,
      end: `End ${p.code}?\n\nThe code stops working for new customers. Customers already on it keep their discount.`,
    };
    setConfirmingId(p.id);
    const ok = await ask(prompts[action], {
      confirmLabel: action === 'submit' ? 'Send for approval' : action === 'approve' ? 'Make it live' : `End ${p.code}`,
      danger: action === 'end',
    });
    setConfirmingId(null);
    if (!ok) return;
    setBusyId(p.id);
    setError(null);
    setMessage(null);
    try {
      const saved = await api<Promotion>(`/api/pricing/promotions/${p.id}/${action}`, { method: 'POST' });
      setMessage(
        action === 'submit'
          ? `${saved.code} sent for approval.`
          : action === 'approve'
            ? `${saved.code} is live.`
            : `${saved.code} has ended.`,
      );
      await load();
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusyId(null);
    }
  }

  const canEditRow = (p: Promotion) =>
    p.status === 'live' ? isOwner : p.status !== 'ended' && canAct;

  return (
    <>
      <div role="status">{message && <p className="notice ok">{message}</p>}</div>

      {editing && (
        <PromotionForm
          me={me}
          promotion={editing === 'new' ? null : editing}
          onClose={() => setEditing(null)}
          onSaved={async (saved) => {
            setEditing(null);
            setMessage(
              saved.status === 'live'
                ? `${saved.code} is live.`
                : saved.status === 'pending-approval'
                  ? `${saved.code} sent for approval.`
                  : `${saved.code} saved as a draft.`,
            );
            await load();
          }}
        />
      )}

      <section className="card" aria-labelledby="promotions-heading">
        <div className="pricing-heading-row">
          <h2 id="promotions-heading">Promotions & codes</h2>
          {canAct && !editing && (
            <button type="button" className="primary" onClick={() => setEditing('new')}>
              New promotion
            </button>
          )}
        </div>
        <p className="muted small">
          Discounts apply before GST. Billing staff can draft promotions and send them for approval; a Platform Owner
          makes them live. Changing a live code makes a new code; customers on the old one keep it.
        </p>
        {error && (
          <p className="error" role="alert">
            {error}
          </p>
        )}
        {!rows && !error && <Skeleton lines={4} label="Loading promotions…" />}
        {rows && rows.length === 0 && (
          <EmptyState icon="marketing" title="No promotions yet">
            <p>{canAct ? 'Use New promotion to draft a code such as SPRING25.' : 'Billing staff draft promotion codes here.'}</p>
          </EmptyState>
        )}
        {confirmUi && confirmingId && <div className="pricing-confirm">{confirmUi}</div>}
        {rows && rows.length > 0 && (
          <table className="responsive core-table pricing-table">
            <thead>
              <tr>
                <th scope="col">Code</th>
                <th scope="col">Discount</th>
                <th scope="col">Applies to</th>
                <th scope="col">Duration</th>
                <th scope="col">Limits</th>
                <th scope="col">Valid to</th>
                <th scope="col">Status</th>
                {canAct && (
                  <th scope="col">
                    <span className="visually-hidden">Actions</span>
                  </th>
                )}
              </tr>
            </thead>
            <tbody>
              {rows.map((p) => (
                <tr key={p.id}>
                  <td data-label="Code">
                    <strong className="pricing-code">{p.code}</strong>
                    <br />
                    <span className="muted small">{audienceLabels[p.audience] ?? p.audience}</span>
                  </td>
                  <td data-label="Discount">{describeDiscount(p)}</td>
                  <td data-label="Applies to">{describeTarget(p)}</td>
                  <td data-label="Duration">{describeDuration(p)}</td>
                  <td data-label="Limits">
                    {p.maxRedemptions ? `${p.redemptions} of ${p.maxRedemptions} used` : `${p.redemptions} used`}
                    {p.onePerCustomer && (
                      <>
                        <br />
                        <span className="muted small">One per customer</span>
                      </>
                    )}
                  </td>
                  <td data-label="Valid to">{formatDay(p.endsUtc, 'No end date')}</td>
                  <td data-label="Status">
                    <span className={`badge ${statusTone[p.status]}`}>{promotionStatusLabels[p.status]}</span>
                    {p.approvedBy && <span className="muted small"> by {p.approvedBy}</span>}
                  </td>
                  {canAct && (
                    <td data-label="Actions" className="actions">
                      <div className="pricing-actions">
                        {canEditRow(p) && (
                          <button type="button" className="secondary" onClick={() => setEditing(p)}>
                            {p.status === 'live' ? 'Change' : 'Edit'}
                            <span className="visually-hidden"> {p.code}</span>
                          </button>
                        )}
                        {p.status === 'draft' && (
                          <button type="button" className="secondary" disabled={busyId === p.id} onClick={() => act(p, 'submit')}>
                            Send for approval<span className="visually-hidden"> {p.code}</span>
                          </button>
                        )}
                        {isOwner && (p.status === 'draft' || p.status === 'pending-approval') && (
                          <button type="button" className="primary" disabled={busyId === p.id} onClick={() => act(p, 'approve')}>
                            Approve and make live<span className="visually-hidden"> {p.code}</span>
                          </button>
                        )}
                        {isOwner && p.status !== 'ended' && (
                          <button type="button" className="secondary" disabled={busyId === p.id} onClick={() => act(p, 'end')}>
                            End<span className="visually-hidden"> {p.code}</span>
                          </button>
                        )}
                      </div>
                    </td>
                  )}
                </tr>
              ))}
            </tbody>
          </table>
        )}
      </section>
    </>
  );
}

function dateInput(value: string | null): string {
  return value ? value.slice(0, 10) : '';
}

function dateToUtc(value: string): string | null {
  return value ? `${value}T00:00:00Z` : null;
}

function PromotionForm({
  me,
  promotion,
  onClose,
  onSaved,
}: {
  me: Me;
  promotion: Promotion | null;
  onClose: () => void;
  onSaved: (saved: Promotion) => void | Promise<void>;
}) {
  const isOwner = canEditPricing(me);
  const live = promotion?.status === 'live';
  const [code, setCode] = useState(promotion?.code ?? '');
  const [kind, setKind] = useState<PromotionKind>(promotion?.kind ?? 'percent');
  const [value, setValue] = useState(
    promotion ? (promotion.kind === 'amount' ? (promotion.value / 100).toFixed(2) : String(promotion.value)) : '',
  );
  const [appliesTo, setAppliesTo] = useState<PromotionTarget>(promotion?.appliesTo ?? 'all');
  const [planCodes, setPlanCodes] = useState<string[]>(promotion?.appliesTo === 'plans' ? promotion.appliesToCodes : []);
  const [addOnCode, setAddOnCode] = useState(promotion?.appliesTo === 'add-on' ? (promotion.appliesToCodes[0] ?? '') : '');
  const [audience, setAudience] = useState<PromotionAudience>(promotion?.audience ?? 'new');
  const [duration, setDuration] = useState<PromotionDuration>(promotion?.duration ?? 'once');
  const [months, setMonths] = useState(promotion?.durationMonths ? String(promotion.durationMonths) : '3');
  const [starts, setStarts] = useState(dateInput(promotion?.startsUtc ?? null));
  const [ends, setEnds] = useState(dateInput(promotion?.endsUtc ?? null));
  const [maxRedemptions, setMaxRedemptions] = useState(promotion?.maxRedemptions ? String(promotion.maxRedemptions) : '');
  const [onePerCustomer, setOnePerCustomer] = useState(promotion?.onePerCustomer ?? true);
  const [plans, setPlans] = useState<{ code: string; name: string }[]>([]);
  const [addOns, setAddOns] = useState<{ code: string; name: string }[]>([]);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const heading = useRef<HTMLHeadingElement>(null);
  useEffect(() => heading.current?.focus(), [promotion?.id]);
  const [ask, confirmUi] = useInlineConfirm();

  useEffect(() => {
    api<PricingPlanList>('/api/pricing/plans')
      .then((d) => setPlans(d.plans.map((p) => ({ code: p.code, name: p.name }))))
      .catch(() => setPlans([]));
    api<AddOnList>('/api/pricing/addons')
      .then((d) => setAddOns(d.addOns.filter((a) => a.active).map((a) => ({ code: a.code, name: a.name }))))
      .catch(() => setAddOns([]));
  }, []);

  const fixedDuration = kind === 'free-months' || kind === 'free-credits';

  function readValue(): number | null {
    if (kind === 'amount') return parseDollars(value);
    const n = Number(value.trim());
    return value.trim() !== '' && Number.isFinite(n) ? n : null;
  }

  async function save(event: FormEvent | null, action: PromotionAction) {
    event?.preventDefault();
    const amount = readValue();
    if (amount == null) {
      setError(kind === 'amount' ? 'Enter the amount off in dollars, for example 20.' : 'Enter the discount value as a number.');
      return;
    }
    const max = maxRedemptions.trim() === '' ? null : parseInt(maxRedemptions.trim(), 10);
    if (max != null && (Number.isNaN(max) || max < 1)) {
      setError('The redemption limit must be at least 1, or left empty.');
      return;
    }
    const body: PromotionRequest = {
      code,
      kind,
      value: amount,
      appliesTo: kind === 'free-credits' ? 'add-on' : appliesTo,
      planCodes,
      addOnCode: addOnCode || null,
      audience,
      duration: fixedDuration ? (kind === 'free-months' ? 'repeating' : 'once') : duration,
      durationMonths: !fixedDuration && duration === 'repeating' ? parseInt(months, 10) || null : null,
      startsUtc: dateToUtc(starts),
      endsUtc: dateToUtc(ends),
      maxRedemptions: max,
      onePerCustomer,
      action,
    };
    const confirmText =
      action === 'live'
        ? live
          ? `Replace ${promotion!.code} with a new code?\n\nThe new code goes live in Stripe now and ${promotion!.code} stops working for new customers. Customers already on it keep it.`
          : `Make ${code.toUpperCase()} live?\n\nThis creates the coupon and code in Stripe. Practices can use it straight away.`
        : null;
    if (confirmText && !(await ask(confirmText, { confirmLabel: live ? 'Save as a new code' : 'Make it live' }))) return;
    setBusy(true);
    setError(null);
    try {
      const saved = promotion
        ? await api<Promotion>(`/api/pricing/promotions/${promotion.id}`, { method: 'PUT', body })
        : await api<Promotion>('/api/pricing/promotions', { method: 'POST', body });
      await onSaved(saved);
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  const valueLabel =
    kind === 'percent'
      ? 'Percent off'
      : kind === 'amount'
        ? 'Dollars off each invoice, ex GST'
        : kind === 'free-months'
          ? 'Number of free months'
          : 'Number of free credits';

  return (
    <section className="card highlight" aria-labelledby="promotion-form-heading">
      <h2 id="promotion-form-heading" ref={heading} tabIndex={-1}>
        {promotion ? (live ? `Change ${promotion.code}` : `Edit ${promotion.code}`) : 'New promotion'}
      </h2>
      {live && (
        <p className="notice">
          {promotion!.code} is live, so it can't be edited. Saving makes a new code (leave the code as it is to get{' '}
          {promotion!.code}V2) and ends the old one. Customers already on {promotion!.code} keep it.
        </p>
      )}
      <form onSubmit={(e) => save(e, live ? 'live' : 'draft')} className="grid-form">
        <div className="field">
          <label htmlFor="promo-code">Code</label>
          <input
            id="promo-code"
            required
            maxLength={30}
            value={code}
            onChange={(e) => setCode(e.target.value.toUpperCase())}
            aria-describedby="promo-code-help"
          />
          <p id="promo-code-help" className="muted small">
            What practices type, for example SPRING25. Letters, numbers, dashes.
          </p>
        </div>
        <div className="field">
          <label htmlFor="promo-kind">Discount type</label>
          <select id="promo-kind" value={kind} onChange={(e) => setKind(e.target.value as PromotionKind)}>
            {(Object.keys(promotionKindLabels) as PromotionKind[]).map((k) => (
              <option key={k} value={k}>
                {promotionKindLabels[k]}
              </option>
            ))}
          </select>
        </div>
        <div className="field">
          <label htmlFor="promo-value">{valueLabel}</label>
          <input id="promo-value" inputMode="decimal" required value={value} onChange={(e) => setValue(e.target.value)} />
        </div>
        {kind !== 'free-credits' && (
          <div className="field">
            <label htmlFor="promo-applies">Applies to</label>
            <select id="promo-applies" value={appliesTo} onChange={(e) => setAppliesTo(e.target.value as PromotionTarget)}>
              {(Object.keys(promotionTargetLabels) as PromotionTarget[]).map((t) => (
                <option key={t} value={t}>
                  {promotionTargetLabels[t]}
                </option>
              ))}
            </select>
          </div>
        )}
        {kind !== 'free-credits' && appliesTo === 'plans' && (
          <fieldset className="field pricing-fieldset">
            <legend>Plans</legend>
            {plans.map((p) => (
              <div key={p.code} className="field checkbox">
                <input
                  id={`promo-plan-${p.code}`}
                  type="checkbox"
                  checked={planCodes.includes(p.code)}
                  onChange={(e) =>
                    setPlanCodes(e.target.checked ? [...planCodes, p.code] : planCodes.filter((c) => c !== p.code))
                  }
                />
                <label htmlFor={`promo-plan-${p.code}`}>
                  {p.name} ({p.code})
                </label>
              </div>
            ))}
          </fieldset>
        )}
        {(kind === 'free-credits' || appliesTo === 'add-on') && (
          <div className="field">
            <label htmlFor="promo-addon">Add-on</label>
            <select id="promo-addon" required value={addOnCode} onChange={(e) => setAddOnCode(e.target.value)}>
              <option value="">Choose an add-on</option>
              {addOns.map((a) => (
                <option key={a.code} value={a.code}>
                  {a.name} ({a.code})
                </option>
              ))}
            </select>
          </div>
        )}
        <div className="field">
          <label htmlFor="promo-audience">Audience</label>
          <select id="promo-audience" value={audience} onChange={(e) => setAudience(e.target.value as PromotionAudience)}>
            {(Object.keys(audienceLabels) as PromotionAudience[]).map((a) => (
              <option key={a} value={a}>
                {audienceLabels[a]}
              </option>
            ))}
          </select>
        </div>
        {!fixedDuration && (
          <div className="field">
            <label htmlFor="promo-duration">Duration</label>
            <select id="promo-duration" value={duration} onChange={(e) => setDuration(e.target.value as PromotionDuration)}>
              <option value="once">First invoice only</option>
              <option value="repeating">A number of months</option>
              <option value="forever">Forever</option>
            </select>
          </div>
        )}
        {!fixedDuration && duration === 'repeating' && (
          <div className="field">
            <label htmlFor="promo-months">Months</label>
            <input id="promo-months" inputMode="numeric" required value={months} onChange={(e) => setMonths(e.target.value)} />
          </div>
        )}
        <div className="field">
          <label htmlFor="promo-starts">Starts (optional)</label>
          <input id="promo-starts" type="date" value={starts} onChange={(e) => setStarts(e.target.value)} />
        </div>
        <div className="field">
          <label htmlFor="promo-ends">Valid to (optional)</label>
          <input id="promo-ends" type="date" value={ends} onChange={(e) => setEnds(e.target.value)} />
        </div>
        <div className="field">
          <label htmlFor="promo-max">Most uses in total (optional)</label>
          <input id="promo-max" inputMode="numeric" value={maxRedemptions} onChange={(e) => setMaxRedemptions(e.target.value)} />
        </div>
        <div className="field checkbox">
          <input
            id="promo-one"
            type="checkbox"
            checked={onePerCustomer}
            onChange={(e) => setOnePerCustomer(e.target.checked)}
          />
          <label htmlFor="promo-one">One use per customer</label>
        </div>
        <p className="muted small">Discounts apply before GST.</p>
        {error && (
          <p className="error" role="alert">
            {error}
          </p>
        )}
        <div className="row">
          {!live && (
            <>
              <button type="submit" className="secondary" disabled={busy}>
                Save as draft
              </button>
              <button type="button" className="secondary" disabled={busy} onClick={() => save(null, 'submit')}>
                Send for approval
              </button>
            </>
          )}
          {isOwner && (
            <button type="button" className="primary" disabled={busy} onClick={() => save(null, 'live')}>
              {live ? 'Save as a new code' : 'Make live'}
            </button>
          )}
          <button type="button" className="secondary" onClick={onClose}>
            Cancel
          </button>
        </div>
        {confirmUi && <div className="pricing-wide">{confirmUi}</div>}
      </form>
    </section>
  );
}
