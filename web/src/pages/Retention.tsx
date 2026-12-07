import { useCallback, useEffect, useState, type FormEvent } from 'react';
import { errorMessage, formatDate, formatMoney, type Me } from '../api';
import {
  approveOffer,
  getRetention,
  makeOffer,
  rejectOffer,
  runRetention,
  setOutcome,
  withdrawOffer,
  type OfferKind,
  type RetentionAccount,
  type RetentionList,
  type RetentionOffer,
} from './revenueApi';
import { PageHeader } from './coreUi';
import { EmptyState, Skeleton } from './marketingShared';
import './revenue.css';

type Band = 'at-risk' | 'high' | 'medium' | 'low' | 'all';

const bandLabels: Record<Band, string> = {
  'at-risk': 'At risk',
  high: 'High risk',
  medium: 'Some risk',
  low: 'Low risk',
  all: 'Everyone',
};

const toneOf = (band: RetentionAccount['band']) => (band === 'high' ? 'bad' : band === 'medium' ? 'warn' : 'ok');

const statusLabels: Record<RetentionOffer['status'], string> = {
  'pending-approval': 'Waiting for approval',
  applied: 'Done',
  rejected: 'Turned down',
  withdrawn: 'Withdrawn',
  failed: "Didn't work",
};

const outcomeLabels: Record<RetentionOffer['outcome'], string> = {
  open: 'No answer yet',
  accepted: 'Accepted',
  declined: 'Declined',
  stayed: 'Stayed',
  left: 'Left',
};

/** Retention (#/retention): paying customers who might leave, why, what to do, and offers to keep them. */
export function RetentionPage(_props: { me: Me }) {
  const [band, setBand] = useState<Band>('at-risk');
  const [data, setData] = useState<RetentionList | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const [message, setMessage] = useState<string | null>(null);

  const load = useCallback(() => {
    getRetention(band)
      .then((d) => {
        setData(d);
        setError(null);
      })
      .catch((e) => setError(errorMessage(e)));
  }, [band]);

  useEffect(load, [load]);

  async function checkNow() {
    setBusy(true);
    try {
      const r = await runRetention();
      setMessage(
        `${r.scored} paying customers checked: ${r.highRisk} high risk, ${r.someRisk} some risk.${r.usageNote ? ' ' + r.usageNote : ''}`,
      );
      load();
    } catch (e) {
      setMessage(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  return (
    <>
      <PageHeader
        title="Retention"
        sub="Paying customers who might leave, the warning signs, and what to do about it."
        actions={
          data?.canEdit && (
            <button type="button" className="secondary" disabled={busy} onClick={checkNow}>
              {busy ? 'Checking…' : 'Check now'}
            </button>
          )
        }
      />
      {message && (
        <p className="muted" role="status">
          {message}
        </p>
      )}
      {error && (
        <p className="error" role="alert">
          {error}
        </p>
      )}
      {!data && !error && <Skeleton rows={4} variant="cards" label="Loading retention…" />}
      {data && (
        <>
          <div className="rv-tiles">
            <div className="card rv-tile">
              <span className="rv-tile-label">High risk</span>
              <strong className="rv-tile-value">{data.high}</strong>
            </div>
            <div className="card rv-tile">
              <span className="rv-tile-label">Some risk</span>
              <strong className="rv-tile-value">{data.medium}</strong>
            </div>
            <div className="card rv-tile">
              <span className="rv-tile-label">MRR at risk</span>
              <strong className="rv-tile-value">{formatMoney(data.mrrAtRiskCents)}</strong>
            </div>
            <div className="card rv-tile">
              <span className="rv-tile-label">Last checked</span>
              <strong className="rv-tile-value rv-tile-text">{formatDate(data.computedUtc)}</strong>
            </div>
          </div>
          <details className="card rv-methods">
            <summary>How the risk score works</summary>
            <p>
              Each warning sign adds points, up to 100: a scheduled cancellation (and the reason given), payment trouble
              now or in the past, a move to a smaller plan, a drop in texts sent or active staff, lots of support tickets,
              nobody using Kavanii lately, or a legacy price about to end. 60 and over is high risk, 30 to 59 some risk.
            </p>
            <p>
              Offers worth more than {formatMoney(data.approvalThresholdCents)} (including GST), or discounts over 20%, need a
              Platform Owner to approve. Nobody can approve an offer they asked for. An AI credit is valued at{' '}
              {data.creditValueCents}c including GST, the same as in Billing’s money settings.
            </p>
            <ul className="rv-notes">
              {data.notes.map((n) => (
                <li key={n}>{n}</li>
              ))}
            </ul>
          </details>
          {data.pendingApprovals.length > 0 && <Approvals offers={data.pendingApprovals} onChanged={load} />}
          <div className="gx-pills rv-pills" role="group" aria-label="Show">
            {(Object.keys(bandLabels) as Band[]).map((b) => (
              <button key={b} type="button" className="gx-pill" aria-pressed={band === b} onClick={() => setBand(b)}>
                {bandLabels[b]}
              </button>
            ))}
          </div>
          {data.accounts.length === 0 && (
            <EmptyState
              icon="heart"
              title={band === 'at-risk' ? 'No paying customers look at risk' : 'Nobody here right now'}
              text="Scores are worked out every night, or when you press Check now."
            />
          )}
          <ol className="rv-risk-list">
            {data.accounts.map((a) => (
              <RiskCard key={a.accountId} account={a} canEdit={data.canEdit} onChanged={load} />
            ))}
          </ol>
        </>
      )}
    </>
  );
}

function Approvals({ offers, onChanged }: { offers: RetentionOffer[]; onChanged: () => void }) {
  return (
    <section className="card rv-table-card" aria-labelledby="rv-approvals-h">
      <h2 id="rv-approvals-h" className="rv-h2">
        Offers waiting for approval
      </h2>
      <ul className="rv-offers">
        {offers.map((o) => (
          <OfferRow key={o.id} offer={o} showPractice onChanged={onChanged} canEdit />
        ))}
      </ul>
    </section>
  );
}

function RiskCard({ account: a, canEdit, onChanged }: { account: RetentionAccount; canEdit: boolean; onChanged: () => void }) {
  const [open, setOpen] = useState(false);
  const tone = toneOf(a.band);
  return (
    <li className={`card rv-risk ${tone}`}>
      <div className="rv-risk-head">
        <div>
          <a href={`#/billing/accounts/${a.accountId}`}>
            <strong>{a.practiceName}</strong>
          </a>
          <span className="muted small">
            {' '}
            {a.orgNumber} · {a.statusLabel} · {a.planCode ?? 'No plan'} · {formatMoney(a.mrrCents)} a month
          </span>
        </div>
        <div className="rv-risk-score">
          <span className={`badge ${tone}`}>{a.bandLabel}</span>
          <span aria-label={`Risk score ${a.score} out of 100`}>{a.score}</span>
          {a.change !== null && a.change !== 0 && (
            <span className="muted small">{a.change > 0 ? `▲ +${a.change}` : `▼ ${a.change}`}</span>
          )}
        </div>
      </div>
      <div className="rv-risk-body">
        <div>
          <h3>Why</h3>
          <ul>
            {a.reasons.length === 0 && <li>No warning signs.</li>}
            {a.reasons.map((r) => (
              <li key={r.code + r.label}>
                {r.label} <span className="muted small">(+{r.points})</span>
              </li>
            ))}
          </ul>
        </div>
        <div>
          <h3>What to do</h3>
          <ul>
            {a.actions.map((x) => (
              <li key={x}>{x}</li>
            ))}
          </ul>
        </div>
      </div>
      {a.latestOffer && (
        <p className="small">
          Latest offer: {a.latestOffer.description} · {statusLabels[a.latestOffer.status]} ·{' '}
          {outcomeLabels[a.latestOffer.outcome]}
        </p>
      )}
      {canEdit && (
        <button type="button" className="link" onClick={() => setOpen((v) => !v)} aria-expanded={open}>
          {open ? 'Close' : 'Make an offer'}
        </button>
      )}
      {open && <OfferForm account={a} onDone={() => { setOpen(false); onChanged(); }} />}
    </li>
  );
}

function OfferForm({ account, onDone }: { account: RetentionAccount; onDone: () => void }) {
  const [kind, setKind] = useState<OfferKind>(account.suggestedOffer ?? 'percent-off');
  const [percent, setPercent] = useState('10');
  const [months, setMonths] = useState('3');
  const [days, setDays] = useState('7');
  const [credits, setCredits] = useState('500');
  const [reason, setReason] = useState('');
  const [busy, setBusy] = useState(false);
  const [message, setMessage] = useState<string | null>(null);
  const graceAllowed = account.status === 'grace_period';

  async function submit(e: FormEvent) {
    e.preventDefault();
    setBusy(true);
    try {
      const r = await makeOffer(account.accountId, {
        kind,
        reason,
        percentOff: kind === 'percent-off' ? Number(percent) : undefined,
        months: kind === 'percent-off' ? Number(months) : undefined,
        graceDays: kind === 'extended-grace' ? Number(days) : undefined,
        credits: kind === 'free-credits' ? Number(credits) : undefined,
      });
      setMessage(r.message);
      setTimeout(onDone, 1500);
    } catch (err) {
      setMessage(errorMessage(err));
    } finally {
      setBusy(false);
    }
  }

  return (
    <form className="rv-offer-form" onSubmit={submit}>
      <label>
        Offer
        <select value={kind} onChange={(e) => setKind(e.target.value as OfferKind)}>
          <option value="percent-off">Discount for some months</option>
          <option value="extended-grace" disabled={!graceAllowed}>
            More time to pay{graceAllowed ? '' : ' (only in the last days to pay)'}
          </option>
          <option value="free-credits">Free AI credits</option>
        </select>
      </label>
      {kind === 'percent-off' && (
        <>
          <label>
            % off
            <input type="number" min={1} max={100} step={0.01} value={percent} onChange={(e) => setPercent(e.target.value)} />
          </label>
          <label>
            Months
            <input type="number" min={1} max={12} value={months} onChange={(e) => setMonths(e.target.value)} />
          </label>
          <p className="muted small">
            Worth about {formatMoney(Math.round((account.mrrCents * Number(percent || 0) * Number(months || 0)) / 100))}{' '}
            before GST.
          </p>
        </>
      )}
      {kind === 'extended-grace' && (
        <label>
          Extra days
          <input type="number" min={1} max={14} value={days} onChange={(e) => setDays(e.target.value)} />
        </label>
      )}
      {kind === 'free-credits' && (
        <label>
          Credits
          <input type="number" min={1} max={10000} value={credits} onChange={(e) => setCredits(e.target.value)} />
        </label>
      )}
      <label className="rv-wide">
        Why
        <input value={reason} maxLength={500} onChange={(e) => setReason(e.target.value)} required />
      </label>
      <button type="submit" className="primary" disabled={busy || reason.trim().length === 0}>
        Make offer
      </button>
      {message && (
        <p className="muted rv-wide" role="status">
          {message}
        </p>
      )}
    </form>
  );
}

function OfferRow({
  offer: o,
  showPractice,
  canEdit,
  onChanged,
}: {
  offer: RetentionOffer;
  showPractice?: boolean;
  canEdit: boolean;
  onChanged: () => void;
}) {
  const [note, setNote] = useState('');
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  async function act(action: () => Promise<unknown>) {
    setBusy(true);
    setError(null);
    try {
      await action();
      onChanged();
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  return (
    <li className="rv-offer">
      <div>
        <strong>{showPractice ? `${o.practiceName}: ` : ''}{o.description}</strong>
        <span className="muted small">
          {' '}
          Asked for by {o.requestedByName} on {formatDate(o.createdUtc)}. {o.approvalReason}
        </span>
        <div className="small">Why: {o.reason}</div>
      </div>
      {o.canDecide && (
        <div className="rv-offer-actions">
          <input placeholder="Note (needed to turn it down)" value={note} onChange={(e) => setNote(e.target.value)} />
          <button type="button" className="primary" disabled={busy} onClick={() => act(() => approveOffer(o.id, note))}>
            Approve
          </button>
          <button
            type="button"
            className="secondary danger"
            disabled={busy || note.trim().length === 0}
            onClick={() => act(() => rejectOffer(o.id, note))}
          >
            Turn down
          </button>
        </div>
      )}
      {!o.canDecide && o.status === 'pending-approval' && (
        <p className="muted small">Someone else must approve this.</p>
      )}
      {o.canWithdraw && canEdit && (
        <button type="button" className="link" disabled={busy} onClick={() => act(() => withdrawOffer(o.id))}>
          Withdraw
        </button>
      )}
      {o.status === 'applied' && canEdit && (
        <label className="small">
          What happened
          <select value={o.outcome} onChange={(e) => act(() => setOutcome(o.id, e.target.value as RetentionOffer['outcome']))}>
            {(Object.keys(outcomeLabels) as RetentionOffer['outcome'][]).map((k) => (
              <option key={k} value={k}>
                {outcomeLabels[k]}
              </option>
            ))}
          </select>
        </label>
      )}
      {error && <p className="error small">{error}</p>}
    </li>
  );
}
