import { useCallback, useEffect, useMemo, useState, type FormEvent, type MouseEvent } from 'react';
import { errorMessage, formatDate, formatMoney, type Me } from '../api';
import {
  approveOffer,
  getRetention,
  getRetentionAccount,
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
import { EmptyState, PageHeader, SearchBox, Skeleton, useInlineConfirm } from './coreUi';
import { Icon } from './shellIcons';
import './retention.css';

type Band = 'at-risk' | 'high' | 'medium' | 'low' | 'all';
type Sort = 'score' | 'mrr' | 'change' | 'name';

const bandLabels: Record<Band, string> = {
  'at-risk': 'At risk',
  high: 'High risk',
  medium: 'Some risk',
  low: 'Low risk',
  all: 'Everyone',
};

const sortLabels: Record<Sort, string> = {
  score: 'Highest risk first',
  mrr: 'Most MRR first',
  change: 'Biggest rise in risk',
  name: 'Practice name A to Z',
};

const toneOf = (band: RetentionAccount['band']) => (band === 'high' ? 'bad' : band === 'medium' ? 'warn' : 'ok');

const statusLabels: Record<RetentionOffer['status'], string> = {
  'pending-approval': 'Waiting for approval',
  applied: 'Done',
  rejected: 'Turned down',
  withdrawn: 'Withdrawn',
  failed: "Didn't work",
};

const statusTone: Record<RetentionOffer['status'], string> = {
  'pending-approval': 'warn',
  applied: 'ok',
  rejected: 'neutral',
  withdrawn: 'neutral',
  failed: 'bad',
};

const outcomeLabels: Record<RetentionOffer['outcome'], string> = {
  open: 'No answer yet',
  accepted: 'Accepted',
  declined: 'Declined',
  stayed: 'Stayed',
  left: 'Left',
};

interface Filters {
  band: Band;
  q: string;
  sort: Sort;
}

const filtersKey = 'kbo.retention.filters';
const defaultFilters: Filters = { band: 'at-risk', q: '', sort: 'score' };

function loadFilters(): Filters {
  try {
    const raw = sessionStorage.getItem(filtersKey);
    if (!raw) return defaultFilters;
    const f = JSON.parse(raw) as Partial<Filters>;
    return {
      band: f.band && f.band in bandLabels ? f.band : defaultFilters.band,
      q: typeof f.q === 'string' ? f.q : '',
      sort: f.sort && f.sort in sortLabels ? f.sort : defaultFilters.sort,
    };
  } catch {
    return defaultFilters;
  }
}

/** Retention (#/retention): paying customers who might leave, why, what to do, and offers to keep them. */
export function RetentionPage(_props: { me: Me }) {
  const [filters, setFilters] = useState<Filters>(loadFilters);
  const { band, q, sort } = filters;
  const [data, setData] = useState<RetentionList | null>(null);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const [message, setMessage] = useState<{ text: string; ok: boolean } | null>(null);
  const [open, setOpen] = useState<Set<string>>(() => new Set());

  const change = useCallback((patch: Partial<Filters>) => {
    setFilters((old) => {
      const next = { ...old, ...patch };
      try {
        sessionStorage.setItem(filtersKey, JSON.stringify(next));
      } catch {
        // Storage can be refused; filters then last for this visit only.
      }
      return next;
    });
  }, []);

  const load = useCallback(() => {
    setLoading(true);
    getRetention(band)
      .then((d) => {
        setData(d);
        setError(null);
      })
      .catch((e) => setError(errorMessage(e)))
      .finally(() => setLoading(false));
  }, [band]);

  useEffect(load, [load]);

  async function checkNow() {
    setBusy(true);
    setMessage(null);
    try {
      const r = await runRetention();
      setMessage({
        text: `${r.scored} paying customers checked: ${r.highRisk} high risk, ${r.someRisk} some risk.${r.usageNote ? ' ' + r.usageNote : ''}`,
        ok: true,
      });
      load();
    } catch (e) {
      setMessage({ text: errorMessage(e), ok: false });
    } finally {
      setBusy(false);
    }
  }

  const rows = useMemo(() => {
    if (!data) return [];
    const needle = q.trim().toLowerCase();
    const list = needle
      ? data.accounts.filter(
          (a) =>
            a.practiceName.toLowerCase().includes(needle) ||
            a.orgNumber.toLowerCase().includes(needle) ||
            (a.planCode ?? '').toLowerCase().includes(needle),
        )
      : [...data.accounts];
    list.sort((a, b) => {
      switch (sort) {
        case 'mrr':
          return b.mrrCents - a.mrrCents || b.score - a.score;
        case 'change':
          return (b.change ?? 0) - (a.change ?? 0) || b.score - a.score;
        case 'name':
          return a.practiceName.localeCompare(b.practiceName);
        default:
          return b.score - a.score || b.mrrCents - a.mrrCents;
      }
    });
    return list;
  }, [data, q, sort]);

  function toggle(id: string) {
    setOpen((old) => {
      const next = new Set(old);
      if (next.has(id)) next.delete(id);
      else next.add(id);
      return next;
    });
  }

  const counts: Record<Band, number> | null = data && {
    'at-risk': data.high + data.medium,
    high: data.high,
    medium: data.medium,
    low: data.low,
    all: data.high + data.medium + data.low,
  };
  const filtered = band !== defaultFilters.band || q.trim() !== '' || sort !== defaultFilters.sort;

  return (
    <div className="rt-page">
      <PageHeader
        title="Retention"
        sub="Paying customers who might leave, the warning signs, and what to do."
        actions={
          data?.canEdit && (
            <button type="button" className="primary" disabled={busy} onClick={checkNow}>
              {busy ? 'Checking…' : 'Check now'}
            </button>
          )
        }
      />
      {message && (
        <p className={message.ok ? 'rt-msg ok' : 'rt-msg bad'} role="status">
          {message.text}
        </p>
      )}
      {error && (
        <p className="error" role="alert">
          {error}
        </p>
      )}
      {!data && !error && (
        <div className="rt-tiles">
          {Array.from({ length: 4 }, (_, i) => (
            <div key={i} className="card rt-tile">
              <Skeleton lines={2} label={i === 0 ? 'Loading retention…' : ''} />
            </div>
          ))}
        </div>
      )}
      {data && counts && (
        <>
          <div className="rt-tiles" role="group" aria-label="Summary. Choose a tile to filter the list.">
            <button type="button" className="card rt-tile bad" aria-pressed={band === 'high'} onClick={() => change({ band: 'high' })}>
              <span className="rt-tile-label">High risk</span>
              <strong className="rt-tile-value">{data.high}</strong>
              <span className="rt-tile-note">Score 60 or more</span>
            </button>
            <button type="button" className="card rt-tile warn" aria-pressed={band === 'medium'} onClick={() => change({ band: 'medium' })}>
              <span className="rt-tile-label">Some risk</span>
              <strong className="rt-tile-value">{data.medium}</strong>
              <span className="rt-tile-note">Score 30 to 59</span>
            </button>
            <button type="button" className="card rt-tile" aria-pressed={band === 'at-risk'} onClick={() => change({ band: 'at-risk' })}>
              <span className="rt-tile-label">MRR at risk</span>
              <strong className="rt-tile-value">{formatMoney(data.mrrAtRiskCents)}</strong>
              <span className="rt-tile-note">
                From {counts['at-risk']} customer{counts['at-risk'] === 1 ? '' : 's'} at high or some risk
              </span>
            </button>
            <div className="card rt-tile static">
              <span className="rt-tile-label">Last checked</span>
              <strong className="rt-tile-value text">{data.computedUtc ? formatDate(data.computedUtc) : 'Not yet'}</strong>
              <span className="rt-tile-note">
                {counts.all} paying customers scored. Runs every night{data.usageConnected ? "." : ". Usage is not connected."}
              </span>
            </div>
          </div>

          {data.pendingApprovals.length > 0 && <Approvals offers={data.pendingApprovals} onChanged={load} />}

          <section className="card rt-list-card" aria-labelledby="rt-list-h">
            <div className="rt-list-head">
              <h2 id="rt-list-h" className="rt-h2">
                {bandLabels[band] === 'Everyone' ? 'Every scored customer' : `Customers: ${bandLabels[band].toLowerCase()}`}
              </h2>
              <span className="rt-quiet small" aria-live="polite">
                {loading ? 'Loading…' : `${rows.length} shown`}
              </span>
            </div>
            <div className="rt-filterbar">
              <div className="core-chips" role="group" aria-label="Risk">
                {(Object.keys(bandLabels) as Band[]).map((b) => (
                  <button key={b} type="button" className="core-chip" aria-pressed={band === b} onClick={() => change({ band: b })}>
                    {bandLabels[b]}
                    <span className="core-chip-count">{counts[b]}</span>
                  </button>
                ))}
              </div>
              <div className="rt-filterbar-row">
                <SearchBox id="rt-search" label="Filter customers" placeholder="Practice, ORG or plan" value={q} onChange={(v) => change({ q: v })} />
                <label className="rt-sort">
                  <span>Sort</span>
                  <select value={sort} onChange={(e) => change({ sort: e.target.value as Sort })}>
                    {(Object.keys(sortLabels) as Sort[]).map((s) => (
                      <option key={s} value={s}>
                        {sortLabels[s]}
                      </option>
                    ))}
                  </select>
                </label>
                {filtered && (
                  <button type="button" className="rt-text-button" onClick={() => change(defaultFilters)}>
                    Clear filters
                  </button>
                )}
              </div>
            </div>

            {rows.length === 0 ? (
              <EmptyState
                icon="shield"
                title={
                  q.trim()
                    ? 'No customers match that search'
                    : band === 'at-risk' || band === 'high' || band === 'medium'
                      ? `No paying customers at ${band === 'medium' ? 'some' : band === 'high' ? 'high' : 'high or some'} risk`
                      : 'Nobody here right now'
                }
              >
                <p>
                  {q.trim()
                    ? 'Try another name or clear the search.'
                    : `${counts.all} paying customer${counts.all === 1 ? ' was' : 's were'} checked${
                        data.computedUtc ? ` on ${formatDate(data.computedUtc)}` : ''
                      }. Scores are worked out every night, or when you press Check now.`}
                </p>
                {!q.trim() && band !== 'all' && counts.all > 0 && (
                  <button type="button" className="secondary" onClick={() => change({ band: 'all' })}>
                    Show everyone
                  </button>
                )}
                {q.trim() && (
                  <button type="button" className="secondary" onClick={() => change({ q: '' })}>
                    Clear the search
                  </button>
                )}
              </EmptyState>
            ) : (
              <div className={loading ? 'rt-stale' : undefined}>
                <div className="rt-cols" aria-hidden="true">
                  <span>Customer</span>
                  <span>MRR</span>
                  <span>Risk score</span>
                  <span>Main reason</span>
                  <span>Latest offer</span>
                  <span />
                </div>
                <ul className="rt-list">
                  {rows.map((a) => (
                    <RiskRow
                      key={a.accountId}
                      account={a}
                      canEdit={data.canEdit}
                      open={open.has(a.accountId)}
                      onToggle={() => toggle(a.accountId)}
                      onChanged={load}
                    />
                  ))}
                </ul>
              </div>
            )}
          </section>

          <HowItWorks data={data} />
        </>
      )}
    </div>
  );
}

// ---------- Approvals ----------

function Approvals({ offers, onChanged }: { offers: RetentionOffer[]; onChanged: () => void }) {
  return (
    <section className="card rt-approvals" aria-labelledby="rt-approvals-h">
      <div className="rt-list-head">
        <h2 id="rt-approvals-h" className="rt-h2">
          Offers waiting for approval <span className="badge warn">{offers.length}</span>
        </h2>
        <span className="rt-quiet small">Large offers need a second person before they are applied.</span>
      </div>
      <ul className="rt-offers">
        {offers.map((o) => (
          <OfferRow key={o.id} offer={o} showPractice onChanged={onChanged} canEdit />
        ))}
      </ul>
    </section>
  );
}

// ---------- One customer ----------

function ScoreMeter({ account: a }: { account: RetentionAccount }) {
  const tone = toneOf(a.band);
  return (
    <div className="rt-score">
      <span className="rt-score-top">
        <strong aria-label={`Risk score ${a.score} out of 100`}>{a.score}</strong>
        <span className={`badge ${tone}`}>{a.bandLabel}</span>
      </span>
      <span className={`rt-meter ${tone}`} aria-hidden="true">
        <span style={{ width: `${Math.max(2, Math.min(100, a.score))}%` }} />
      </span>
      {a.change !== null && a.change !== 0 && (
        <span className={`rt-change ${a.change > 0 ? 'up' : 'down'}`}>
          <span aria-hidden="true">{a.change > 0 ? '▲' : '▼'}</span> {a.change > 0 ? `up ${a.change}` : `down ${-a.change}`} since
          last check
        </span>
      )}
    </div>
  );
}

function RiskRow({
  account: a,
  canEdit,
  open,
  onToggle,
  onChanged,
}: {
  account: RetentionAccount;
  canEdit: boolean;
  open: boolean;
  onToggle: () => void;
  onChanged: () => void;
}) {
  const tone = toneOf(a.band);
  const detailId = `rt-detail-${a.accountId}`;
  const top = [...a.reasons].sort((x, y) => y.points - x.points)[0];

  function rowClick(e: MouseEvent<HTMLDivElement>) {
    const target = e.target as HTMLElement;
    if (target.closest('a, button, input, select, textarea, label')) return;
    if (window.getSelection()?.toString()) return;
    onToggle();
  }

  return (
    <li className={`rt-row ${tone}${open ? ' open' : ''}`}>
      <div className="rt-row-main" onClick={rowClick}>
        <div className="rt-cell-name">
          <a href={`#/billing/accounts/${a.accountId}`}>{a.practiceName}</a>
          <span className="rt-sub">
            {a.orgNumber} · {a.statusLabel} · {a.planCode ?? 'No plan'}
          </span>
        </div>
        <div className="rt-cell-mrr">
          <span className="rt-label-sm">MRR</span>
          {formatMoney(a.mrrCents)}
          <span className="rt-sub">a month</span>
        </div>
        <ScoreMeter account={a} />
        <div className="rt-cell-reason">
          <span className="rt-label-sm">Main reason</span>
          {top ? (
            <>
              {top.label}
              {a.reasons.length > 1 && <span className="rt-sub">and {a.reasons.length - 1} more</span>}
            </>
          ) : (
            <span className="rt-quiet">No warning signs</span>
          )}
        </div>
        <div className="rt-cell-offer">
          <span className="rt-label-sm">Latest offer</span>
          {a.latestOffer ? (
            <>
              <span className={`badge ${statusTone[a.latestOffer.status]}`}>{statusLabels[a.latestOffer.status]}</span>
              <span className="rt-sub">{a.latestOffer.kindLabel}</span>
            </>
          ) : (
            <span className="rt-quiet">None</span>
          )}
        </div>
        <button
          type="button"
          className="rt-expand"
          aria-expanded={open}
          aria-controls={detailId}
          aria-label={`${open ? 'Hide' : 'Show'} details for ${a.practiceName}`}
          onClick={onToggle}
        >
          <Icon name="chevron-down" size={18} />
        </button>
      </div>
      {open && <RiskDetail id={detailId} account={a} canEdit={canEdit} onChanged={onChanged} />}
    </li>
  );
}

function RiskDetail({
  id,
  account: a,
  canEdit,
  onChanged,
}: {
  id: string;
  account: RetentionAccount;
  canEdit: boolean;
  onChanged: () => void;
}) {
  const [offers, setOffers] = useState<RetentionOffer[] | null>(null);
  const [offersError, setOffersError] = useState<string | null>(null);
  const [making, setMaking] = useState(false);

  const loadOffers = useCallback(() => {
    getRetentionAccount(a.accountId)
      .then((r) => {
        setOffers(r.offers);
        setOffersError(null);
      })
      .catch((e) => setOffersError(errorMessage(e)));
  }, [a.accountId]);

  useEffect(loadOffers, [loadOffers]);

  const changed = () => {
    loadOffers();
    onChanged();
  };

  const sms =
    a.smsLast30Days !== null
      ? `${a.smsLast30Days} texts in the last 30 days${a.previousSmsLast30Days !== null ? ` (${a.previousSmsLast30Days} the 30 days before)` : ''}`
      : null;

  return (
    <div className="rt-detail" id={id}>
      <div className="rt-detail-grid">
        <div>
          <h3>Why</h3>
          {a.reasons.length === 0 ? (
            <p className="rt-quiet">No warning signs.</p>
          ) : (
            <ul className="rt-reasons">
              {a.reasons.map((r) => (
                <li key={r.code + r.label}>
                  <span>{r.label}</span>
                  <span className="rt-points">+{r.points}</span>
                </li>
              ))}
            </ul>
          )}
          {a.cancellationReasonLabel && (
            <p className="small">
              Reason given for cancelling: <strong>{a.cancellationReasonLabel}</strong>
            </p>
          )}
        </div>
        <div>
          <h3>What to do</h3>
          <ul className="rt-actions">
            {a.actions.map((x) => (
              <li key={x}>{x}</li>
            ))}
          </ul>
        </div>
        <div>
          <h3>Facts</h3>
          <dl className="rt-facts">
            <div>
              <dt>Status</dt>
              <dd>{a.statusLabel}</dd>
            </div>
            <div>
              <dt>Plan</dt>
              <dd>{a.planCode ?? 'No plan'}</dd>
            </div>
            {sms && (
              <div>
                <dt>Texts</dt>
                <dd>{sms}</dd>
              </div>
            )}
            <div>
              <dt>Usage read</dt>
              <dd>{a.usageUtc ? formatDate(a.usageUtc) : 'Not yet'}</dd>
            </div>
            <div>
              <dt>Scored</dt>
              <dd>{formatDate(a.computedUtc)}</dd>
            </div>
          </dl>
        </div>
      </div>

      <div className="rt-offer-block">
        <div className="rt-list-head">
          <h3>Retention offers{a.openOffers > 0 && <span className="badge warn">{a.openOffers} open</span>}</h3>
          {canEdit && !making && (
            <button type="button" className="secondary rt-small-button" onClick={() => setMaking(true)}>
              Make an offer
            </button>
          )}
        </div>
        {making && (
          <OfferForm
            account={a}
            onCancel={() => setMaking(false)}
            onDone={() => {
              setMaking(false);
              changed();
            }}
          />
        )}
        {offersError && <p className="error small">{offersError}</p>}
        {!offers && !offersError && <Skeleton lines={1} label="Loading offers…" />}
        {offers && offers.length === 0 && !making && <p className="rt-quiet small">No offers made to this customer yet.</p>}
        {offers && offers.length > 0 && (
          <ul className="rt-offers">
            {offers.map((o) => (
              <OfferRow key={o.id} offer={o} canEdit={canEdit} onChanged={changed} />
            ))}
          </ul>
        )}
      </div>
    </div>
  );
}

function OfferForm({ account, onDone, onCancel }: { account: RetentionAccount; onDone: () => void; onCancel: () => void }) {
  const [kind, setKind] = useState<OfferKind>(account.suggestedOffer ?? 'percent-off');
  const [percent, setPercent] = useState('10');
  const [months, setMonths] = useState('3');
  const [days, setDays] = useState('7');
  const [credits, setCredits] = useState('500');
  const [reason, setReason] = useState('');
  const [busy, setBusy] = useState(false);
  const [message, setMessage] = useState<{ text: string; ok: boolean } | null>(null);
  const graceAllowed = account.status === 'grace_period';
  const fid = (n: string) => `rt-offer-${account.accountId}-${n}`;

  async function submit(e: FormEvent) {
    e.preventDefault();
    setBusy(true);
    setMessage(null);
    try {
      const r = await makeOffer(account.accountId, {
        kind,
        reason,
        percentOff: kind === 'percent-off' ? Number(percent) : undefined,
        months: kind === 'percent-off' ? Number(months) : undefined,
        graceDays: kind === 'extended-grace' ? Number(days) : undefined,
        credits: kind === 'free-credits' ? Number(credits) : undefined,
      });
      setMessage({ text: r.message, ok: true });
      setTimeout(onDone, 1500);
    } catch (err) {
      setMessage({ text: errorMessage(err), ok: false });
    } finally {
      setBusy(false);
    }
  }

  return (
    <form className="rt-offer-form" onSubmit={submit}>
      <label htmlFor={fid('kind')}>
        <span>Offer</span>
        <select id={fid('kind')} value={kind} onChange={(e) => setKind(e.target.value as OfferKind)}>
          <option value="percent-off">Discount for some months</option>
          <option value="extended-grace" disabled={!graceAllowed}>
            More time to pay{graceAllowed ? '' : ' (only in the last days to pay)'}
          </option>
          <option value="free-credits">Free AI credits</option>
        </select>
      </label>
      {kind === 'percent-off' && (
        <>
          <label htmlFor={fid('pct')} className="rt-narrow">
            <span>% off</span>
            <input id={fid('pct')} type="number" min={1} max={100} step={0.01} value={percent} onChange={(e) => setPercent(e.target.value)} />
          </label>
          <label htmlFor={fid('months')} className="rt-narrow">
            <span>Months</span>
            <input id={fid('months')} type="number" min={1} max={12} value={months} onChange={(e) => setMonths(e.target.value)} />
          </label>
          <p className="rt-quiet small rt-worth">
            Worth about {formatMoney(Math.round((account.mrrCents * Number(percent || 0) * Number(months || 0)) / 100))} before GST.
          </p>
        </>
      )}
      {kind === 'extended-grace' && (
        <label htmlFor={fid('days')} className="rt-narrow">
          <span>Extra days</span>
          <input id={fid('days')} type="number" min={1} max={14} value={days} onChange={(e) => setDays(e.target.value)} />
        </label>
      )}
      {kind === 'free-credits' && (
        <label htmlFor={fid('credits')} className="rt-narrow">
          <span>Credits</span>
          <input id={fid('credits')} type="number" min={1} max={10000} value={credits} onChange={(e) => setCredits(e.target.value)} />
        </label>
      )}
      <label htmlFor={fid('why')} className="rt-wide">
        <span>Why</span>
        <input id={fid('why')} value={reason} maxLength={500} onChange={(e) => setReason(e.target.value)} required placeholder="What the customer told us" />
      </label>
      <div className="rt-form-actions">
        <button type="submit" className="primary" disabled={busy || reason.trim().length === 0}>
          {busy ? 'Making offer…' : 'Make offer'}
        </button>
        <button type="button" className="secondary" onClick={onCancel} disabled={busy}>
          Cancel
        </button>
        {message && (
          <span className={message.ok ? 'rt-msg-inline ok' : 'rt-msg-inline bad'} role="status">
            {message.text}
          </span>
        )}
      </div>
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
  const [busy, setBusy] = useState<string | null>(null);
  const [ask, confirmUi] = useInlineConfirm();

  async function act(name: string, action: () => Promise<unknown>) {
    setBusy(name);
    setError(null);
    try {
      await action();
      onChanged();
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(null);
    }
  }

  async function withdraw() {
    if (await ask('Withdraw this offer?', { confirmLabel: 'Withdraw it', danger: true })) act('withdraw', () => withdrawOffer(o.id));
  }

  return (
    <li className="rt-offer">
      <div className="rt-offer-text">
        <p className="rt-offer-title">
          {showPractice && (
            <>
              <a href={`#/billing/accounts/${o.accountId}`}>{o.practiceName}</a>:{' '}
            </>
          )}
          <strong>{o.description}</strong> <span className={`badge ${statusTone[o.status]}`}>{statusLabels[o.status]}</span>
          {o.status === 'applied' && <span className="badge neutral">{outcomeLabels[o.outcome]}</span>}
        </p>
        <p className="rt-sub">
          Asked for by {o.requestedByName} on {formatDate(o.createdUtc)}. {o.approvalReason}
          {o.decidedByName && (
            <>
              {' '}
              Decided by {o.decidedByName}
              {o.decidedUtc ? ` on ${formatDate(o.decidedUtc)}` : ''}.
            </>
          )}
        </p>
        <p className="small rt-offer-why">Why: {o.reason}</p>
        {o.decisionNote && <p className="small rt-quiet">Note: {o.decisionNote}</p>}
        {o.result && <p className="small rt-quiet">{o.result}</p>}
      </div>
      {o.canDecide && (
        <div className="rt-offer-actions">
          <label className="visually-hidden" htmlFor={`rt-note-${o.id}`}>
            Note for {o.practiceName}
          </label>
          <input id={`rt-note-${o.id}`} placeholder="Note (needed to turn it down)" value={note} onChange={(e) => setNote(e.target.value)} />
          <button type="button" className="primary" disabled={busy !== null} onClick={() => act('approve', () => approveOffer(o.id, note))}>
            {busy === 'approve' ? 'Approving…' : 'Approve'}
          </button>
          <button
            type="button"
            className="secondary danger"
            disabled={busy !== null || note.trim().length === 0}
            onClick={() => act('reject', () => rejectOffer(o.id, note))}
          >
            {busy === 'reject' ? 'Turning down…' : 'Turn down'}
          </button>
        </div>
      )}
      {!o.canDecide && o.status === 'pending-approval' && <p className="rt-quiet small">Someone else must approve this.</p>}
      {(o.canWithdraw && canEdit) || (o.status === 'applied' && canEdit) ? (
        <div className="rt-offer-actions">
          {o.status === 'applied' && canEdit && (
            <label className="rt-outcome">
              <span>What happened</span>
              <select
                value={o.outcome}
                disabled={busy !== null}
                onChange={(e) => act('outcome', () => setOutcome(o.id, e.target.value as RetentionOffer['outcome']))}
              >
                {(Object.keys(outcomeLabels) as RetentionOffer['outcome'][]).map((k) => (
                  <option key={k} value={k}>
                    {outcomeLabels[k]}
                  </option>
                ))}
              </select>
            </label>
          )}
          {o.canWithdraw && canEdit && (
            <button type="button" className="secondary rt-small-button" disabled={busy !== null} onClick={withdraw}>
              {busy === 'withdraw' ? 'Withdrawing…' : 'Withdraw'}
            </button>
          )}
        </div>
      ) : null}
      {confirmUi}
      {error && <p className="error small">{error}</p>}
    </li>
  );
}

// ---------- How it works ----------

function HowItWorks({ data }: { data: RetentionList }) {
  return (
    <details className="card rt-how">
      <summary>How the risk score works</summary>
      <div className="rt-how-grid">
        <div>
          <h3>Warning signs</h3>
          <p className="small">Each sign adds points, up to 100:</p>
          <ul>
            <li>a scheduled cancellation (and the reason given)</li>
            <li>payment trouble now or in the past</li>
            <li>a move to a smaller plan</li>
            <li>a drop in texts sent or active staff</li>
            <li>lots of support tickets</li>
            <li>nobody using Kavanii lately</li>
            <li>a legacy price about to end</li>
          </ul>
        </div>
        <div>
          <h3>Risk levels</h3>
          <ul className="rt-levels">
            <li>
              <span className="badge bad">High risk</span> 60 and over
            </li>
            <li>
              <span className="badge warn">Some risk</span> 30 to 59
            </li>
            <li>
              <span className="badge ok">Low risk</span> under 30
            </li>
          </ul>
        </div>
        <div>
          <h3>Offers and approval</h3>
          <p className="small">
            Offers worth more than {formatMoney(data.approvalThresholdCents)} (including GST), or discounts over 20%, need a
            Platform Owner to approve. Nobody can approve an offer they asked for. An AI credit is valued at{' '}
            {data.creditValueCents}c including GST, the same as in Billing’s money settings.
          </p>
        </div>
      </div>
      {data.notes.length > 0 && (
        <ul className="rt-notes">
          {data.notes.map((n) => (
            <li key={n}>{n}</li>
          ))}
        </ul>
      )}
    </details>
  );
}
