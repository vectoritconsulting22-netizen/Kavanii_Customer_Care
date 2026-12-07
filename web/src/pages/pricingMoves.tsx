import { useEffect, useState, type FormEvent } from 'react';
import { api, can, canEditPricing, errorMessage, formatDay, formatMoney, P, parseDollars, type Me } from '../api';
import type { PriceMove, PriceMoveCustomer, PriceMoveList, PricingPlanList } from './pricingApi';
import { Skeleton, useInlineConfirm } from './coreUi';

function periodWord(interval: 'month' | 'year') {
  return interval === 'year' ? 'annual' : 'monthly';
}

function signedMoney(cents: number) {
  return (cents > 0 ? '+' : cents < 0 ? '−' : '') + formatMoney(Math.abs(cents));
}

/** The earliest day a move can start, as yyyy-mm-dd. */
function earliest(noticeDays: number) {
  const d = new Date();
  d.setUTCHours(0, 0, 0, 0);
  d.setUTCDate(d.getUTCDate() + Math.max(1, noticeDays));
  return d.toISOString().slice(0, 10);
}

/**
 * Plan price changes booked for a date. New sign-ups get the new price on the day; paying customers move at their first
 * renewal on or after it. A rise needs a second person to approve.
 */
export function PriceMovesTab({ me }: { me: Me }) {
  const [data, setData] = useState<PriceMoveList | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [message, setMessage] = useState<string | null>(null);
  const [showing, setShowing] = useState<PriceMove | null>(null);
  const canEdit = canEditPricing(me);
  const canApprove = can(me, P.pricesEdit, P.moneyApprove);

  async function load() {
    setError(null);
    try {
      setData(await api<PriceMoveList>('/api/pricing/price-moves'));
    } catch (e) {
      setError(errorMessage(e));
    }
  }

  useEffect(() => {
    void load();
  }, []);

  async function done(text: string) {
    setMessage(text);
    await load();
  }

  return (
    <>
      <div role="status">{message && <p className="notice ok">{message}</p>}</div>
      {data && canEdit && <BookMove noticeDays={data.noticeDays} onBooked={done} />}
      <section className="card" aria-labelledby="moves-heading">
        <h2 id="moves-heading">Price changes</h2>
        <p className="muted small">
          New sign-ups get the new price from the start day. Customers already paying move at their first renewal on or
          after that day, with no part-period charge. A price rise needs a second person to approve it. Customers must
          be told by the "tell customers by" day. Prices exclude GST.
        </p>
        {error && (
          <p className="error" role="alert">
            {error}
          </p>
        )}
        {!data && !error && <Skeleton lines={4} label="Loading price changes…" />}
        {data && data.items.length === 0 && <p>No price changes booked.</p>}
        {data && data.items.length > 0 && (
          <table className="responsive core-table pricing-table">
            <thead>
              <tr>
                <th scope="col">Plan</th>
                <th scope="col">Change</th>
                <th scope="col">Starts</th>
                <th scope="col">Customers</th>
                <th scope="col">A month</th>
                <th scope="col">Status</th>
                <th scope="col">
                  <span className="visually-hidden">Actions</span>
                </th>
              </tr>
            </thead>
            <tbody>
              {data.items.map((m) => (
                <MoveRow
                  key={m.id}
                  move={m}
                  me={me}
                  canApprove={canApprove}
                  onShow={() => setShowing(m)}
                  onChanged={done}
                  onError={setError}
                />
              ))}
            </tbody>
          </table>
        )}
      </section>
      {showing && <MoveCustomers move={showing} onClose={() => setShowing(null)} />}
      {data && canEdit && <NoticeSetting noticeDays={data.noticeDays} onSaved={done} />}
    </>
  );
}

function MoveRow({
  move: m,
  me,
  canApprove,
  onShow,
  onChanged,
  onError,
}: {
  move: PriceMove;
  me: Me;
  canApprove: boolean;
  onShow: () => void;
  onChanged: (message: string) => void | Promise<void>;
  onError: (message: string | null) => void;
}) {
  const [busy, setBusy] = useState(false);
  const [rejecting, setRejecting] = useState(false);
  const [reason, setReason] = useState('');
  const [ask, confirmUi] = useInlineConfirm();
  const label = `${m.planName} ${periodWord(m.interval)}`;

  async function act(path: string, body: unknown, text: string) {
    setBusy(true);
    onError(null);
    try {
      await api(`/api/pricing/price-moves/${m.id}/${path}`, { method: 'POST', body });
      await onChanged(text);
    } catch (e) {
      onError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  async function approve() {
    const ok = await ask(
      `Approve the ${label} price rise from ${formatMoney(m.fromCents)} to ${formatMoney(m.toCents)} on ${formatDay(m.effectiveUtc)}?\n\n${m.affectedCustomers} paying customers will move at their next renewal on or after that day. They must be told by ${formatDay(m.notifyByUtc)}.`,
      { confirmLabel: 'Approve' },
    );
    if (ok) await act('approve', null, `Approved the ${label} price change.`);
  }

  async function cancel() {
    const ok = await ask(`Cancel the ${label} price change? Nothing will change for anyone.`, {
      confirmLabel: 'Cancel price change',
      danger: true,
    });
    if (ok) await act('cancel', {}, `Cancelled the ${label} price change.`);
  }

  return (
    <tr>
      <td data-label="Plan">
        <strong>{m.planName}</strong>
        <br />
        <span className="muted small">
          {m.planCode} · {periodWord(m.interval)}
        </span>
      </td>
      <td data-label="Change">
        {formatMoney(m.fromCents)} to {formatMoney(m.toCents)}
        <br />
        <span className={m.isRise ? 'badge warn' : 'badge ok'}>{m.isRise ? 'Rise' : 'Drop'}</span>
        {m.note && (
          <>
            <br />
            <span className="muted small">{m.note}</span>
          </>
        )}
      </td>
      <td data-label="Starts">
        {formatDay(m.effectiveUtc)}
        <br />
        <span className="muted small">Tell customers by {formatDay(m.notifyByUtc)}</span>
      </td>
      <td data-label="Customers">
        {m.affectedCustomers} paying
        {m.moved > 0 && <span className="muted small"> · {m.moved} moved</span>}
        {m.failed > 0 && <span className="badge warn"> {m.failed} not moved yet</span>}
        {(m.notOnStripe > 0 || m.trialsOnPlan > 0) && (
          <>
            <br />
            <span className="muted small">
              {m.notOnStripe > 0 && `${m.notOnStripe} not on Stripe (move by hand). `}
              {m.trialsOnPlan > 0 && `${m.trialsOnPlan} on trial.`}
            </span>
          </>
        )}
        <br />
        <button type="button" className="link" onClick={onShow}>
          Who to tell<span className="visually-hidden"> about the {label} change</span>
        </button>
      </td>
      <td data-label="A month">{signedMoney(m.monthlyRevenueEffectCents)}</td>
      <td data-label="Status">
        {m.statusLabel}
        <br />
        <span className="muted small">
          Booked by {m.createdBy}
          {m.approvedBy && m.status !== 'rejected' && `, approved by ${m.approvedBy}`}
          {m.status === 'rejected' && `, turned down by ${m.approvedBy}: ${m.rejectedReason}`}
          {m.cancelledBy && `, cancelled by ${m.cancelledBy}`}
        </span>
        {m.lastError && (
          <p className="error small" role="alert">
            {m.lastError}
          </p>
        )}
      </td>
      <td data-label="Actions" className="actions">
        {m.status === 'pending-approval' && canApprove && !m.canApprove && m.createdBy === me.name && (
          <p className="muted small">Someone else must approve this.</p>
        )}
        {m.canApprove && (
          <>
            <button type="button" className="primary" disabled={busy} onClick={approve}>
              Approve
            </button>{' '}
            <button type="button" className="secondary" disabled={busy} onClick={() => setRejecting((v) => !v)}>
              Turn down
            </button>
          </>
        )}
        {m.canCancel && (
          <button type="button" className="secondary" disabled={busy} onClick={cancel}>
            Cancel
          </button>
        )}
        {rejecting && (
          <form
            onSubmit={(e) => {
              e.preventDefault();
              if (!reason.trim()) return;
              void act('reject', { reason: reason.trim() }, `Turned down the ${label} price change.`);
            }}
          >
            <label htmlFor={`reject-${m.id}`}>Why?</label>
            <input id={`reject-${m.id}`} required maxLength={500} value={reason} onChange={(e) => setReason(e.target.value)} />
            <button type="submit" className="secondary" disabled={busy}>
              Turn down
            </button>
          </form>
        )}
        {confirmUi}
      </td>
    </tr>
  );
}

function BookMove({ noticeDays, onBooked }: { noticeDays: number; onBooked: (message: string) => void | Promise<void> }) {
  const [plans, setPlans] = useState<PricingPlanList | null>(null);
  const [planCode, setPlanCode] = useState('');
  const [interval, setBilling] = useState<'month' | 'year'>('month');
  const [price, setPrice] = useState('');
  const [date, setDate] = useState(earliest(noticeDays));
  const [note, setNote] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [ask, confirmUi] = useInlineConfirm();

  useEffect(() => {
    api<PricingPlanList>('/api/pricing/plans')
      .then((list) => {
        setPlans(list);
        setPlanCode((code) => code || list.plans[0]?.code || '');
      })
      .catch((e) => setError(errorMessage(e)));
  }, []);

  const plan = plans?.plans.find((p) => p.code === planCode);
  const current = plan ? (interval === 'year' ? plan.annualExGstCents : plan.monthlyExGstCents) : null;
  const cents = parseDollars(price);

  async function submit(event: FormEvent) {
    event.preventDefault();
    if (!plan || current == null) return;
    if (cents == null) {
      setError('Enter the new price in dollars, for example 90 or 90.00.');
      return;
    }
    const rise = cents > current;
    const ok = await ask(
      `Change ${plan.name} ${periodWord(interval)} from ${formatMoney(current)} to ${formatMoney(cents)} (ex GST) on ${date}?` +
        (rise ? '\n\nThis is a rise, so someone else must approve it.' : ''),
      { confirmLabel: 'Book price change' },
    );
    if (!ok) return;
    setBusy(true);
    setError(null);
    try {
      await api('/api/pricing/price-moves', {
        method: 'POST',
        body: { planCode, interval, newPriceExGstCents: cents, effectiveDate: date, note: note.trim() || null },
      });
      setPrice('');
      setNote('');
      await onBooked(
        rise
          ? `Booked. ${plan.name} waits for a second person to approve the rise.`
          : `Booked. ${plan.name} changes on ${date}.`,
      );
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  return (
    <section className="card" aria-labelledby="book-move-heading">
      <h2 id="book-move-heading">Book a price change</h2>
      <form onSubmit={submit} className="grid-form">
        <div className="field">
          <label htmlFor="move-plan">Plan</label>
          <select id="move-plan" value={planCode} onChange={(e) => setPlanCode(e.target.value)}>
            {plans?.plans.map((p) => (
              <option key={p.code} value={p.code}>
                {p.name} ({p.code})
              </option>
            ))}
          </select>
        </div>
        <div className="field">
          <label htmlFor="move-interval">Billing</label>
          <select id="move-interval" value={interval} onChange={(e) => setBilling(e.target.value as 'month' | 'year')}>
            <option value="month">Monthly</option>
            <option value="year">Annual</option>
          </select>
        </div>
        <div className="field">
          <label htmlFor="move-price">New price, $ ex GST</label>
          <input
            id="move-price"
            inputMode="decimal"
            required
            value={price}
            onChange={(e) => setPrice(e.target.value)}
            aria-describedby="move-price-help"
          />
          <p id="move-price-help" className="muted small">
            {current == null ? '' : `Now ${formatMoney(current)}.`}
          </p>
        </div>
        <div className="field">
          <label htmlFor="move-date">Starts on</label>
          <input
            id="move-date"
            type="date"
            required
            min={earliest(noticeDays)}
            value={date}
            onChange={(e) => setDate(e.target.value)}
            aria-describedby="move-date-help"
          />
          <p id="move-date-help" className="muted small">
            At least {noticeDays} days ahead, so customers can be told.
          </p>
        </div>
        <div className="field pricing-wide">
          <label htmlFor="move-note">Note (optional)</label>
          <input id="move-note" maxLength={500} value={note} onChange={(e) => setNote(e.target.value)} />
        </div>
        {error && (
          <p className="error" role="alert">
            {error}
          </p>
        )}
        <div className="row">
          <button type="submit" className="primary" disabled={busy || !plan}>
            {busy ? 'Booking…' : 'Book price change'}
          </button>
        </div>
        {confirmUi && <div className="pricing-wide">{confirmUi}</div>}
      </form>
    </section>
  );
}

function MoveCustomers({ move, onClose }: { move: PriceMove; onClose: () => void }) {
  const [rows, setRows] = useState<PriceMoveCustomer[] | null>(null);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    setRows(null);
    api<PriceMoveCustomer[]>(`/api/pricing/price-moves/${move.id}/customers`)
      .then(setRows)
      .catch((e) => setError(errorMessage(e)));
  }, [move.id]);

  return (
    <section className="card" aria-labelledby="move-customers-heading">
      <h2 id="move-customers-heading">
        Who to tell: {move.planName} {periodWord(move.interval)}
      </h2>
      <p className="muted small">
        Tell these customers by {formatDay(move.notifyByUtc)}. Kavanii sends each one a price change notice as soon as the change is
        scheduled. See Billing, Notices for the full log.
      </p>
      {error && (
        <p className="error" role="alert">
          {error}
        </p>
      )}
      {!rows && !error && <Skeleton lines={3} label="Loading customers…" />}
      {rows && rows.length === 0 && <p>No paying customers are on this plan and billing period.</p>}
      {rows && rows.length > 0 && (
        <table className="responsive core-table">
          <thead>
            <tr>
              <th scope="col">Customer</th>
              <th scope="col">Renews</th>
              <th scope="col">New price from</th>
              <th scope="col">Told</th>
              <th scope="col">Status</th>
            </tr>
          </thead>
          <tbody>
            {rows.map((r) => (
              <tr key={r.accountId}>
                <td data-label="Customer">
                  {r.practiceName}
                  <br />
                  <span className="muted small">
                    {r.orgNumber}
                    {r.billingEmail && ` · ${r.billingEmail}`}
                  </span>
                </td>
                <td data-label="Renews">{formatDay(r.renewsUtc)}</td>
                <td data-label="New price from">{formatDay(r.newPriceFromUtc)}</td>
                <td data-label="Told">
                  {r.toldUtc ? (
                    formatDay(r.toldUtc)
                  ) : (
                    <span className={`badge ${r.notice === 'failed' ? 'bad' : 'neutral'}`}>{r.noticeLabel ?? 'Not yet'}</span>
                  )}
                </td>
                <td data-label="Status">
                  {r.status}
                  {!r.onStripe && <span className="muted small"> · not on Stripe</span>}
                  {r.moved && <span className="badge ok"> Moved</span>}
                  {r.error && <span className="badge warn"> Not moved yet</span>}
                </td>
              </tr>
            ))}
          </tbody>
        </table>
      )}
      <button type="button" className="secondary" onClick={onClose}>
        Close
      </button>
    </section>
  );
}

function NoticeSetting({ noticeDays, onSaved }: { noticeDays: number; onSaved: (message: string) => void | Promise<void> }) {
  const [days, setDays] = useState(String(noticeDays));
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  async function submit(event: FormEvent) {
    event.preventDefault();
    const value = /^\d+$/.test(days.trim()) ? parseInt(days.trim(), 10) : null;
    if (value == null) {
      setError('Enter a whole number of days.');
      return;
    }
    setBusy(true);
    setError(null);
    try {
      await api('/api/pricing/price-moves/settings', { method: 'PUT', body: { noticeDays: value } });
      await onSaved(`Price changes now need ${value} days' notice.`);
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  return (
    <section className="card" aria-labelledby="notice-heading">
      <h2 id="notice-heading">Notice</h2>
      <form onSubmit={submit} className="grid-form">
        <div className="field">
          <label htmlFor="notice-days">Days ahead a price change must be booked</label>
          <input id="notice-days" inputMode="numeric" value={days} onChange={(e) => setDays(e.target.value)} />
        </div>
        {error && (
          <p className="error" role="alert">
            {error}
          </p>
        )}
        <div className="row">
          <button type="submit" className="secondary" disabled={busy}>
            {busy ? 'Saving…' : 'Save'}
          </button>
        </div>
      </form>
    </section>
  );
}
