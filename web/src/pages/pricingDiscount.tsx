import { useEffect, useState, type FormEvent } from 'react';
import { api, canEditPricing, errorMessage, formatDay, type AccountDetail, type Me } from '../api';
import { canActOnBilling } from './Billing';
import { billingDiscountLimit, type CustomerDiscount, type DiscountResult } from './pricingApi';
import { useInlineConfirm } from './coreUi';
import './pricing.css';

/**
 * "Give a discount" on a billing account (shown inside the account page's action panel, which gives the heading): a percentage off for a number of months, with a reason. Billing staff can
 * give up to 20%; more needs a Platform Owner. Goes on the live subscription, or on the next Checkout.
 */
export function GiveDiscountCard({ me, account }: { me: Me; account: AccountDetail }) {
  const [history, setHistory] = useState<CustomerDiscount[] | null>(null);
  const [percent, setPercent] = useState('');
  const [months, setMonths] = useState('3');
  const [reason, setReason] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [message, setMessage] = useState<string | null>(null);
  const isOwner = canEditPricing(me);
  const canGive = canActOnBilling(me);
  const [ask, confirmUi] = useInlineConfirm();

  async function load() {
    try {
      setHistory(await api<CustomerDiscount[]>(`/api/pricing/accounts/${account.id}/discounts`));
    } catch {
      setHistory([]);
    }
  }

  useEffect(() => {
    void load();
  }, [account.id]);

  const percentValue = Number(percent.trim());
  const overLimit = Number.isFinite(percentValue) && percentValue > billingDiscountLimit && !isOwner;

  async function submit(event: FormEvent) {
    event.preventDefault();
    const monthsValue = parseInt(months.trim(), 10);
    if (percent.trim() === '' || !Number.isFinite(percentValue) || percentValue <= 0 || percentValue > 100) {
      setError('Enter a percentage off, more than 0 and at most 100.');
      return;
    }
    if (Number.isNaN(monthsValue) || monthsValue < 1 || monthsValue > 36) {
      setError('Choose how many months, from 1 to 36.');
      return;
    }
    if (reason.trim() === '') {
      setError('Enter the reason for the discount.');
      return;
    }
    const where = account.hasLiveSubscription
      ? 'It goes on their Stripe subscription straight away.'
      : 'It will apply when they subscribe.';
    if (
      !(await ask(
        `Give ${account.practiceName} ${percentValue}% off for ${monthsValue} month${monthsValue === 1 ? '' : 's'} (before GST)?\n\n${where}`,
        { confirmLabel: 'Give discount' },
      ))
    )
      return;
    setBusy(true);
    setError(null);
    setMessage(null);
    try {
      const result = await api<DiscountResult>(`/api/pricing/accounts/${account.id}/discount`, {
        method: 'POST',
        body: { percentOff: percentValue, months: monthsValue, reason: reason.trim() },
      });
      setMessage(result.message);
      setPercent('');
      setReason('');
      await load();
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  if (!canGive) return null;

  return (
    <div className="action ba-discount" role="group" aria-labelledby="discount-heading">
      <p className="muted small">
        A one-off percentage off for this practice, before GST.{' '}
        {isOwner
          ? 'As a Platform Owner you can give any amount.'
          : `You can give up to ${billingDiscountLimit}%. More needs a Platform Owner.`}{' '}
        A discount worth more than the approval limit waits for a second person to approve.
      </p>
      <form onSubmit={submit} className="grid-form ba-discount-form">
        <div className="field">
          <label htmlFor="discount-percent">Percent off</label>
          <input
            id="discount-percent"
            inputMode="decimal"
            required
            value={percent}
            onChange={(e) => setPercent(e.target.value)}
            aria-describedby="discount-percent-help"
          />
          <p id="discount-percent-help" className={overLimit ? 'error small' : 'muted small'}>
            {overLimit ? `Over ${billingDiscountLimit}% needs a Platform Owner.` : 'For example 10.'}
          </p>
        </div>
        <div className="field">
          <label htmlFor="discount-months">Months</label>
          <input
            id="discount-months"
            inputMode="numeric"
            required
            value={months}
            onChange={(e) => setMonths(e.target.value)}
          />
        </div>
        <div className="field pricing-wide">
          <label htmlFor="discount-reason">Reason</label>
          <textarea
            id="discount-reason"
            required
            maxLength={500}
            rows={2}
            value={reason}
            onChange={(e) => setReason(e.target.value)}
          />
        </div>
        {error && (
          <p className="error" role="alert">
            {error}
          </p>
        )}
        <div role="status">{message && <p className="notice ok">{message}</p>}</div>
        <div className="row">
          <button type="submit" className="secondary" disabled={busy || overLimit}>
            {busy ? 'Giving…' : 'Give discount'}
          </button>
        </div>
        {confirmUi && <div className="pricing-wide">{confirmUi}</div>}
      </form>
      {history && history.length > 0 && (
        <>
          <p className="ba-subhead">Discounts given</p>
          <ul className="pricing-history">
            {history.map((d) => (
              <li key={d.id}>
                <strong>
                  {d.percentOff}% off for {d.months} month{d.months === 1 ? '' : 's'}
                </strong>{' '}
                <span className="muted small">
                  {formatDay(d.createdUtc)} by {d.createdBy}
                  {d.appliedToSubscription ? '' : ', waiting for checkout'}
                </span>
                <br />
                <span className="small">{d.reason}</span>
              </li>
            ))}
          </ul>
        </>
      )}
    </div>
  );
}
