// Strategy → Satisfaction (NPS from Kavanii's in-app rating), Partners (associations, consultants and accountants with
// their tracked results), Migrations (practices moving from another system, with the go-live checklist) and Conversion
// feedback (trials and paying practices reported back to GA4, Google Ads and Meta).
import { useState, type FormEvent } from 'react';
import { errorMessage, formatDate, formatMoney } from '../api';
import {
  createMigration,
  createPartner,
  deleteMigration,
  deletePartner,
  getConversions,
  getMigrations,
  getPartners,
  getSatisfaction,
  runConversions,
  updateMigration,
  updatePartner,
  type Migration,
  type MigrationsView,
  type Nps,
  type Partner,
  type PartnerRequest,
  type PartnersView,
} from './scorecardApi';
import { ConfirmButton, EmptyState, ErrorText, Skeleton, useLoad } from './marketingShared';
import { formatIsoDay } from './marketingScorecard';
import './scorecard.css';

const count = new Intl.NumberFormat('en-AU');
const monthFormat = new Intl.DateTimeFormat('en-AU', { month: 'short', year: 'numeric' });
const formatMonth = (m: string) => monthFormat.format(new Date(`${m}-01T00:00:00`));

function Notes({ notes }: { notes: string[] }) {
  if (notes.length === 0) return null;
  return (
    <ul className="sc-notes muted small">
      {notes.map((n, i) => (
        <li key={i}>{n}</li>
      ))}
    </ul>
  );
}

// ---------- Satisfaction ----------

const bandTone = { promoter: 'ok', passive: 'neutral', detractor: 'bad' } as const;

function NpsScore({ nps }: { nps: Nps }) {
  if (nps.responses === 0 || nps.score == null) return <span className="muted">No ratings</span>;
  return (
    <span>
      <strong>{nps.score > 0 ? `+${nps.score}` : nps.score}</strong>{' '}
      <span className="muted small">from {count.format(nps.responses)}</span>
    </span>
  );
}

export function SatisfactionTab() {
  const [days, setDays] = useState(90);
  const { data, error } = useLoad(() => getSatisfaction(days), [days]);
  if (error && !data) return <ErrorText error={error} />;
  if (!data) return <Skeleton rows={5} variant="cards" label="Loading satisfaction…" />;
  const n = data.nps;
  const share = (x: number) => (n.responses ? Math.round((x / n.responses) * 100) : 0);

  return (
    <div className="sc">
      <section className="card sc-hero" aria-labelledby="nps-title">
        <div>
          <h2 id="nps-title">Net Promoter Score</h2>
          <p className="muted small">
            From Kavanii’s in-app rating (“How likely are you to recommend Kavanii?”, 0–10). Promoters 9–10, passives 7–8,
            detractors 0–6. Promoters get a referral ask and detractors a call in the Command centre.
          </p>
          <div className="field inline">
            <label htmlFor="nps-days">Period</label>
            <select id="nps-days" value={days} onChange={(e) => setDays(Number(e.target.value))}>
              <option value={30}>Last 30 days</option>
              <option value={90}>Last 90 days</option>
              <option value={365}>Last 12 months</option>
            </select>
          </div>
        </div>
        <p className="sc-big">
          <NpsScore nps={n} />
        </p>
      </section>

      {n.responses > 0 && (
        <section className="card" aria-labelledby="nps-split">
          <h3 id="nps-split">Ratings</h3>
          <div className="sc-split" role="img" aria-label={`${n.promoters} promoters, ${n.passives} passives, ${n.detractors} detractors`}>
            <span className="ok" style={{ flexGrow: n.promoters }} />
            <span className="neutral" style={{ flexGrow: n.passives }} />
            <span className="bad" style={{ flexGrow: n.detractors }} />
          </div>
          <ul className="sc-legend small">
            <li>
              <span className="badge ok">Promoters</span> {n.promoters} ({share(n.promoters)}%)
            </li>
            <li>
              <span className="badge neutral">Passives</span> {n.passives} ({share(n.passives)}%)
            </li>
            <li>
              <span className="badge bad">Detractors</span> {n.detractors} ({share(n.detractors)}%)
            </li>
          </ul>
          {data.months.length > 0 && (
            <table className="responsive">
              <thead>
                <tr>
                  <th scope="col">Month</th>
                  <th scope="col">NPS</th>
                </tr>
              </thead>
              <tbody>
                {data.months.map((m) => (
                  <tr key={m.month}>
                    <th scope="row" data-label="Month">
                      {formatMonth(m.month)}
                    </th>
                    <td data-label="NPS">
                      <NpsScore nps={m.nps} />
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          )}
        </section>
      )}

      <section className="card" aria-labelledby="nps-recent">
        <h3 id="nps-recent">Recent ratings</h3>
        {data.recent.length === 0 ? (
          <EmptyState
            icon="heart"
            title="No ratings yet"
            text="Ratings arrive when Kavanii sends them (contract 13.1). Nothing to do here until then."
          />
        ) : (
          <table className="responsive">
            <thead>
              <tr>
                <th scope="col">Practice</th>
                <th scope="col">Score</th>
                <th scope="col">Comment</th>
                <th scope="col">Rated</th>
              </tr>
            </thead>
            <tbody>
              {data.recent.map((r) => (
                <tr key={r.id}>
                  <th scope="row" data-label="Practice">
                    <a href={`#/customers/${r.accountId}`}>{r.practiceName}</a>
                    {r.role && <span className="muted small sc-block">{r.role.replace('-', ' ')}</span>}
                  </th>
                  <td data-label="Score">
                    <span className={`badge ${bandTone[r.band]}`}>{r.score}/10</span>
                  </td>
                  <td data-label="Comment">{r.comment ?? <span className="muted">—</span>}</td>
                  <td data-label="Rated">{formatDate(r.ratedUtc)}</td>
                </tr>
              ))}
            </tbody>
          </table>
        )}
      </section>
      <Notes notes={data.notes} />
    </div>
  );
}

// ---------- Partners ----------

const partnerKinds: { key: Partner['kind']; label: string }[] = [
  { key: 'association', label: 'Association' },
  { key: 'consultant', label: 'Practice consultant' },
  { key: 'accountant', label: 'Accountant' },
  { key: 'other', label: 'Other' },
];
const partnerStatuses: { key: Partner['status']; label: string; tone: string }[] = [
  { key: 'prospect', label: 'Prospect', tone: 'neutral' },
  { key: 'active', label: 'Active', tone: 'ok' },
  { key: 'paused', label: 'Paused', tone: 'warn' },
  { key: 'ended', label: 'Ended', tone: 'neutral' },
];

export function PartnersTab() {
  const { data, error, reload } = useLoad(() => getPartners(), []);
  const [adding, setAdding] = useState(false);
  const [editing, setEditing] = useState<string | null>(null);
  if (error && !data) return <ErrorText error={error} />;
  if (!data) return <Skeleton rows={5} variant="table" label="Loading partners…" />;
  const t = data.totals;

  return (
    <div className="sc">
      <section className="card sc-hero" aria-labelledby="pt-title">
        <div>
          <h2 id="pt-title">Partners</h2>
          <p className="muted small">
            Associations, practice consultants and accountants who refer practices. Each has a tracking code (used as
            utm_source on their links) and can have promotion codes, so leads, trials and paying practices are counted from{' '}
            {formatIsoDay(data.from)} to {formatIsoDay(data.to)}.
          </p>
        </div>
        <dl className="sc-facts">
          <div>
            <dt>Leads</dt>
            <dd>{count.format(t.leads)}</dd>
          </div>
          <div>
            <dt>Trials</dt>
            <dd>{count.format(t.trials)}</dd>
          </div>
          <div>
            <dt>New paying</dt>
            <dd>{count.format(t.newPaying)}</dd>
          </div>
          <div>
            <dt>MRR now</dt>
            <dd>{formatMoney(t.mrrCents)}</dd>
          </div>
          <div>
            <dt>Payouts owed</dt>
            <dd>{formatMoney(t.payoutCents)}</dd>
          </div>
        </dl>
      </section>

      {data.canEdit && !adding && (
        <p>
          <button type="button" className="primary" onClick={() => setAdding(true)}>
            Add a partner
          </button>
        </p>
      )}
      {adding && (
        <section className="card" aria-label="New partner">
          <PartnerForm
            view={data}
            onCancel={() => setAdding(false)}
            onSave={async (body) => {
              await createPartner(body);
              setAdding(false);
              reload();
            }}
          />
        </section>
      )}

      {data.partners.length === 0 ? (
        <EmptyState icon="users" title="No partners yet" text="Add a partner to give them a tracking code and see what they bring in." />
      ) : (
        <ul className="sc-cards">
          {data.partners.map((p) =>
            editing === p.id ? (
              <li key={p.id} className="card">
                <PartnerForm
                  view={data}
                  partner={p}
                  onCancel={() => setEditing(null)}
                  onSave={async (body) => {
                    await updatePartner(p.id, body);
                    setEditing(null);
                    reload();
                  }}
                />
              </li>
            ) : (
              <PartnerCard
                key={p.id}
                p={p}
                canEdit={data.canEdit}
                onEdit={() => setEditing(p.id)}
                onDelete={async () => {
                  await deletePartner(p.id);
                  reload();
                }}
              />
            ),
          )}
        </ul>
      )}
      <Notes notes={data.notes} />
    </div>
  );
}

function PartnerCard({
  p,
  canEdit,
  onEdit,
  onDelete,
}: {
  p: Partner;
  canEdit: boolean;
  onEdit: () => void;
  onDelete: () => Promise<void>;
}) {
  const status = partnerStatuses.find((s) => s.key === p.status)!;
  const [error, setError] = useState<string | null>(null);
  const [copied, setCopied] = useState(false);
  return (
    <li className="card sc-partner">
      <div className="sc-head">
        <div>
          <h3>{p.name}</h3>
          <p className="muted small">
            {partnerKinds.find((k) => k.key === p.kind)?.label} · code <code>{p.code}</code>
            {p.contactName && ` · ${p.contactName}`}
            {p.contactEmail && (
              <>
                {' '}
                (<a href={`mailto:${p.contactEmail}`}>{p.contactEmail}</a>)
              </>
            )}
          </p>
        </div>
        <span className={`badge ${status.tone}`}>{status.label}</span>
      </div>
      <dl className="sc-facts">
        <div>
          <dt>Leads</dt>
          <dd>{count.format(p.result.leads)}</dd>
        </div>
        <div>
          <dt>Trials</dt>
          <dd>{count.format(p.result.trials)}</dd>
        </div>
        <div>
          <dt>Code used</dt>
          <dd>{count.format(p.result.redemptions)}</dd>
        </div>
        <div>
          <dt>New paying</dt>
          <dd>{count.format(p.result.newPaying)}</dd>
        </div>
        <div>
          <dt>Paying now</dt>
          <dd>
            {count.format(p.result.payingNow)} <span className="muted small">{formatMoney(p.result.mrrCents)} MRR</span>
          </dd>
        </div>
        <div>
          <dt>Payouts owed</dt>
          <dd>{formatMoney(p.result.payoutCents)}</dd>
        </div>
      </dl>
      {(p.terms || p.agreementStart || p.payoutPerCustomer != null) && (
        <p className="small">
          {p.payoutPerCustomer != null && `${formatMoney(p.payoutPerCustomer * 100)} per paying practice. `}
          {p.agreementStart && `Agreement from ${formatIsoDay(p.agreementStart)}${p.agreementEnd ? ` to ${formatIsoDay(p.agreementEnd)}` : ''}. `}
          {p.terms}
        </p>
      )}
      {p.promotions.length > 0 && (
        <p className="small">
          Promotion codes:{' '}
          {p.promotions.map((x, i) => (
            <span key={x.id}>
              {i > 0 && ', '}
              <code>{x.code}</code> <span className="muted">({x.status})</span>
            </span>
          ))}
        </p>
      )}
      <p className="small sc-link">
        <span className="muted">Tracked link:</span> <code className="break">{p.trackedLinkExample}</code>{' '}
        <button
          type="button"
          className="secondary"
          onClick={() => {
            void navigator.clipboard?.writeText(p.trackedLinkExample).then(() => setCopied(true));
          }}
        >
          {copied ? 'Copied' : 'Copy'}
        </button>
      </p>
      {p.notes && <p className="small muted">{p.notes}</p>}
      {canEdit && (
        <div className="row">
          <button type="button" className="secondary" onClick={onEdit}>
            Edit
          </button>
          <ConfirmButton
            label="Delete"
            question={`Delete ${p.name}? Their links stop being counted as partner traffic.`}
            confirmLabel="Delete"
            tone="bad"
            onConfirm={() => onDelete().catch((e) => setError(errorMessage(e)))}
          />
        </div>
      )}
      <ErrorText error={error} />
    </li>
  );
}

function PartnerForm({
  view,
  partner,
  onCancel,
  onSave,
}: {
  view: PartnersView;
  partner?: Partner;
  onCancel: () => void;
  onSave: (body: PartnerRequest) => Promise<void>;
}) {
  const [f, setF] = useState({
    name: partner?.name ?? '',
    kind: partner?.kind ?? ('association' as Partner['kind']),
    status: partner?.status ?? ('prospect' as Partner['status']),
    code: partner?.code ?? '',
    contactName: partner?.contactName ?? '',
    contactEmail: partner?.contactEmail ?? '',
    terms: partner?.terms ?? '',
    payout: partner?.payoutPerCustomer == null ? '' : String(partner.payoutPerCustomer),
    agreementStart: partner?.agreementStart?.slice(0, 10) ?? '',
    agreementEnd: partner?.agreementEnd?.slice(0, 10) ?? '',
    notes: partner?.notes ?? '',
    promotionIds: partner?.promotions.map((x) => x.id) ?? [],
  });
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const id = partner?.id ?? 'new';
  const promos = view.availablePromotions.filter((x) => x.partnerId == null || x.partnerId === partner?.id);

  async function submit(e: FormEvent) {
    e.preventDefault();
    if (!f.name.trim()) {
      setError("Enter the partner's name.");
      return;
    }
    setBusy(true);
    setError(null);
    try {
      await onSave({
        name: f.name.trim(),
        kind: f.kind,
        status: f.status,
        code: f.code.trim() || undefined,
        contactName: f.contactName.trim(),
        contactEmail: f.contactEmail.trim(),
        terms: f.terms.trim(),
        payoutPerCustomer: f.payout.trim() === '' ? 0 : Number(f.payout),
        agreementStart: f.agreementStart || null,
        agreementEnd: f.agreementEnd || null,
        notes: f.notes.trim(),
        promotionIds: f.promotionIds,
      });
    } catch (err) {
      setError(errorMessage(err));
      setBusy(false);
    }
  }

  const input = (key: keyof typeof f, label: string, props: Record<string, unknown> = {}) => (
    <div className="field">
      <label htmlFor={`pt-${key}-${id}`}>{label}</label>
      <input
        id={`pt-${key}-${id}`}
        value={f[key] as string}
        onChange={(e) => setF({ ...f, [key]: e.target.value })}
        {...props}
      />
    </div>
  );

  return (
    <form className="grid-form" onSubmit={submit}>
      {input('name', 'Name', { maxLength: 200 })}
      <div className="field">
        <label htmlFor={`pt-kind-${id}`}>Kind</label>
        <select id={`pt-kind-${id}`} value={f.kind} onChange={(e) => setF({ ...f, kind: e.target.value as Partner['kind'] })}>
          {partnerKinds.map((k) => (
            <option key={k.key} value={k.key}>
              {k.label}
            </option>
          ))}
        </select>
      </div>
      <div className="field">
        <label htmlFor={`pt-status-${id}`}>Status</label>
        <select id={`pt-status-${id}`} value={f.status} onChange={(e) => setF({ ...f, status: e.target.value as Partner['status'] })}>
          {partnerStatuses.map((s) => (
            <option key={s.key} value={s.key}>
              {s.label}
            </option>
          ))}
        </select>
      </div>
      {input('code', 'Tracking code (blank: made from the name)', { maxLength: 40, pattern: '[a-z0-9-]{2,40}' })}
      {input('contactName', 'Contact name', { maxLength: 200 })}
      {input('contactEmail', 'Contact email', { type: 'email', maxLength: 254 })}
      {input('payout', 'Payout per paying practice ($, blank for none)', { type: 'number', min: 0, step: 'any' })}
      {input('agreementStart', 'Agreement starts', { type: 'date' })}
      {input('agreementEnd', 'Agreement ends', { type: 'date' })}
      {input('terms', 'Terms', { maxLength: 1000 })}
      {input('notes', 'Notes', { maxLength: 2000 })}
      {promos.length > 0 && (
        <fieldset className="field">
          <legend>Promotion codes for this partner</legend>
          {promos.map((x) => (
            <label key={x.id} className="field checkbox">
              <input
                type="checkbox"
                checked={f.promotionIds.includes(x.id)}
                onChange={(e) =>
                  setF({
                    ...f,
                    promotionIds: e.target.checked ? [...f.promotionIds, x.id] : f.promotionIds.filter((p) => p !== x.id),
                  })
                }
              />
              <code>{x.code}</code> <span className="muted small">{x.status}</span>
            </label>
          ))}
        </fieldset>
      )}
      <ErrorText error={error} />
      <div className="row">
        <button type="submit" className="primary" disabled={busy}>
          {busy ? 'Saving…' : partner ? 'Save' : 'Add partner'}
        </button>
        <button type="button" className="secondary" onClick={onCancel} disabled={busy}>
          Cancel
        </button>
      </div>
    </form>
  );
}

// ---------- Migrations ----------

export function MigrationsTab({ canDelete }: { canDelete: boolean }) {
  const [stage, setStage] = useState('');
  const { data, error, reload } = useLoad(() => getMigrations({ stage: stage || undefined }), [stage]);
  const [adding, setAdding] = useState(false);
  if (error && !data) return <ErrorText error={error} />;
  if (!data) return <Skeleton rows={5} variant="table" label="Loading migrations…" />;

  return (
    <div className="sc">
      <section className="card sc-hero" aria-labelledby="mg-title">
        <div>
          <h2 id="mg-title">Practice migrations</h2>
          <p className="muted small">
            Practices moving to Kavanii from another system. The strategy promises live within two weeks, so each one has a
            contact, a target go-live date and a checklist.
          </p>
        </div>
        <dl className="sc-facts">
          {data.stages.map((s) => (
            <div key={s.key}>
              <dt>{s.label}</dt>
              <dd>{count.format(data.counts[s.key] ?? 0)}</dd>
            </div>
          ))}
          <div>
            <dt>Average days to live</dt>
            <dd>{data.averageDaysToLive == null ? '—' : Math.round(data.averageDaysToLive)}</dd>
          </div>
          <div>
            <dt>Live within two weeks</dt>
            <dd>{data.withinTwoWeeks == null ? '—' : `${Math.round(data.withinTwoWeeks)}%`}</dd>
          </div>
        </dl>
      </section>

      <div className="row sc-toolbar">
        <div className="field inline">
          <label htmlFor="mg-stage">Stage</label>
          <select id="mg-stage" value={stage} onChange={(e) => setStage(e.target.value)}>
            <option value="">All</option>
            {data.stages.map((s) => (
              <option key={s.key} value={s.key}>
                {s.label}
              </option>
            ))}
          </select>
        </div>
        {!adding && (
          <button type="button" className="primary" onClick={() => setAdding(true)}>
            Start a migration
          </button>
        )}
      </div>

      {adding && (
        <section className="card" aria-label="New migration">
          <MigrationForm
            view={data}
            onCancel={() => setAdding(false)}
            onSave={async (body) => {
              await createMigration(body);
              setAdding(false);
              reload();
            }}
          />
        </section>
      )}

      {data.items.length === 0 ? (
        <EmptyState
          icon="transfer"
          title="No migrations"
          text="Start one here, or from a lead that’s moving from another system."
        />
      ) : (
        <ul className="sc-cards">
          {data.items.map((m) => (
            <MigrationCard key={m.id} m={m} view={data} canDelete={canDelete} onChange={reload} />
          ))}
        </ul>
      )}
    </div>
  );
}

function MigrationCard({
  m,
  view,
  canDelete,
  onChange,
}: {
  m: Migration;
  view: MigrationsView;
  canDelete: boolean;
  onChange: () => void;
}) {
  const [editing, setEditing] = useState(false);
  const [error, setError] = useState<string | null>(null);

  async function save(body: Parameters<typeof updateMigration>[1]) {
    setError(null);
    try {
      await updateMigration(m.id, body);
      onChange();
    } catch (e) {
      setError(errorMessage(e));
    }
  }

  if (editing)
    return (
      <li className="card">
        <MigrationForm
          view={view}
          migration={m}
          onCancel={() => setEditing(false)}
          onSave={async (body) => {
            await updateMigration(m.id, body);
            setEditing(false);
            onChange();
          }}
        />
      </li>
    );

  const done = m.checklist.filter((c) => c.done).map((c) => c.key);
  return (
    <li className="card sc-migration">
      <div className="sc-head">
        <div>
          <h3>
            {m.accountId ? <a href={`#/customers/${m.accountId}`}>{m.practiceName}</a> : m.leadId ? <a href={`#/marketing/leads/${m.leadId}`}>{m.practiceName}</a> : m.practiceName}
          </h3>
          <p className="muted small">
            From {m.fromSystemLabel}
            {m.practitioners != null && ` · ${m.practitioners} practitioner${m.practitioners === 1 ? '' : 's'}`}
            {m.contactName && ` · contact ${m.contactName}`}
            {m.targetGoLive && ` · go-live ${formatIsoDay(m.targetGoLive)}`}
            {m.daysToLive != null && ` · live in ${m.daysToLive} days`}
          </p>
        </div>
        <span className="row">
          {m.late && <span className="badge bad">Late</span>}
          <label className="visually-hidden" htmlFor={`mg-stage-${m.id}`}>
            Stage of {m.practiceName}
          </label>
          <select id={`mg-stage-${m.id}`} value={m.stage} onChange={(e) => void save({ stage: e.target.value })}>
            {view.stages.map((s) => (
              <option key={s.key} value={s.key}>
                {s.label}
              </option>
            ))}
          </select>
        </span>
      </div>
      <div className="sc-progress" role="progressbar" aria-valuemin={0} aria-valuemax={100} aria-valuenow={m.percentDone} aria-label="Checklist done">
        <span style={{ width: `${m.percentDone}%` }} />
      </div>
      <fieldset className="sc-checklist">
        <legend className="small">
          Checklist: {m.percentDone}% done
        </legend>
        {m.checklist.map((c) => (
          <label key={c.key} className="field checkbox">
            <input
              type="checkbox"
              checked={c.done}
              onChange={(e) => void save({ done: e.target.checked ? [...done, c.key] : done.filter((k) => k !== c.key) })}
            />
            {c.label}
          </label>
        ))}
      </fieldset>
      {m.migrationCentreUrl && (
        <p className="small">
          <a href={m.migrationCentreUrl} target="_blank" rel="noreferrer">
            Open in the Migration Centre
          </a>
        </p>
      )}
      {m.notes && <p className="small">{m.notes}</p>}
      <div className="row">
        <button type="button" className="secondary" onClick={() => setEditing(true)}>
          Edit
        </button>
        {canDelete && (
          <ConfirmButton
            label="Delete"
            question={`Delete the migration for ${m.practiceName}?`}
            confirmLabel="Delete"
            tone="bad"
            onConfirm={() => deleteMigration(m.id).then(onChange, (e) => setError(errorMessage(e)))}
          />
        )}
        <span className="muted small">Updated {formatDate(m.updatedUtc)}</span>
      </div>
      <ErrorText error={error} />
    </li>
  );
}

function MigrationForm({
  view,
  migration,
  onCancel,
  onSave,
}: {
  view: MigrationsView;
  migration?: Migration;
  onCancel: () => void;
  onSave: (body: Parameters<typeof createMigration>[0]) => Promise<void>;
}) {
  const [f, setF] = useState({
    practiceName: migration?.practiceName ?? '',
    fromSystem: migration?.fromSystem ?? view.systems[0]?.key ?? '',
    practitioners: migration?.practitioners == null ? '' : String(migration.practitioners),
    targetGoLive: migration?.targetGoLive?.slice(0, 10) ?? '',
    migrationCentreUrl: migration?.migrationCentreUrl ?? '',
    notes: migration?.notes ?? '',
  });
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const id = migration?.id ?? 'new';
  const linked = migration && (migration.leadId || migration.accountId);

  async function submit(e: FormEvent) {
    e.preventDefault();
    setBusy(true);
    setError(null);
    try {
      await onSave({
        practiceName: linked ? undefined : f.practiceName.trim(),
        fromSystem: f.fromSystem,
        practitioners: f.practitioners.trim() === '' ? undefined : Number(f.practitioners),
        targetGoLive: f.targetGoLive || undefined,
        migrationCentreUrl: f.migrationCentreUrl.trim() || undefined,
        notes: f.notes.trim(),
      });
    } catch (err) {
      setError(errorMessage(err));
      setBusy(false);
    }
  }

  return (
    <form className="grid-form" onSubmit={submit}>
      {!linked && (
        <div className="field">
          <label htmlFor={`mg-name-${id}`}>Practice name</label>
          <input id={`mg-name-${id}`} value={f.practiceName} maxLength={200} onChange={(e) => setF({ ...f, practiceName: e.target.value })} />
        </div>
      )}
      <div className="field">
        <label htmlFor={`mg-from-${id}`}>Moving from</label>
        <select id={`mg-from-${id}`} value={f.fromSystem} onChange={(e) => setF({ ...f, fromSystem: e.target.value })}>
          {view.systems.map((s) => (
            <option key={s.key} value={s.key}>
              {s.label}
            </option>
          ))}
        </select>
      </div>
      <div className="field">
        <label htmlFor={`mg-prac-${id}`}>Practitioners</label>
        <input
          id={`mg-prac-${id}`}
          type="number"
          min={1}
          max={1000}
          value={f.practitioners}
          onChange={(e) => setF({ ...f, practitioners: e.target.value })}
        />
      </div>
      <div className="field">
        <label htmlFor={`mg-live-${id}`}>Target go-live</label>
        <input id={`mg-live-${id}`} type="date" value={f.targetGoLive} onChange={(e) => setF({ ...f, targetGoLive: e.target.value })} />
      </div>
      <div className="field">
        <label htmlFor={`mg-url-${id}`}>Migration Centre link</label>
        <input
          id={`mg-url-${id}`}
          type="url"
          placeholder="https://"
          value={f.migrationCentreUrl}
          onChange={(e) => setF({ ...f, migrationCentreUrl: e.target.value })}
        />
      </div>
      <div className="field">
        <label htmlFor={`mg-notes-${id}`}>Notes</label>
        <textarea id={`mg-notes-${id}`} rows={2} maxLength={2000} value={f.notes} onChange={(e) => setF({ ...f, notes: e.target.value })} />
      </div>
      <ErrorText error={error} />
      <div className="row">
        <button type="submit" className="primary" disabled={busy}>
          {busy ? 'Saving…' : migration ? 'Save' : 'Start migration'}
        </button>
        <button type="button" className="secondary" onClick={onCancel} disabled={busy}>
          Cancel
        </button>
      </div>
    </form>
  );
}

// ---------- Conversion feedback ----------

const conversionTone: Record<string, string> = { sent: 'ok', simulated: 'info', skipped: 'neutral', failed: 'bad', queued: 'warn' };

export function ConversionsTab({ manage }: { manage: boolean }) {
  const { data, error, reload } = useLoad(getConversions, []);
  const [note, setNote] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  if (error && !data) return <ErrorText error={error} />;
  if (!data) return <Skeleton rows={5} variant="table" label="Loading conversion feedback…" />;

  async function run() {
    setBusy(true);
    try {
      const r = await runConversions();
      setNote(
        `Found ${r.queued} new event${r.queued === 1 ? '' : 's'}: ${r.sent} sent, ${r.simulated} simulated (platform not set up), ` +
          `${r.skipped} skipped, ${r.failed} failed.`,
      );
      reload();
    } catch (e) {
      setNote(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  return (
    <div className="sc">
      <section className="card sc-hero" aria-labelledby="cv-title">
        <div>
          <h2 id="cv-title">Conversion feedback to ad platforms</h2>
          <p className="muted small">
            Tells GA4, Google Ads and Meta which ad visits became trials and paying practices, so their bidding aims at
            customers rather than clicks. Runs with the daily upkeep. Set the platforms up under Settings → Conversion
            feedback.
          </p>
        </div>
        {manage && (
          <button type="button" className="secondary" onClick={run} disabled={busy}>
            {busy ? 'Running…' : 'Run now'}
          </button>
        )}
      </section>
      {note && (
        <p className="notice" role="status">
          {note}
        </p>
      )}

      <ul className="sc-cards sc-platforms">
        {data.platforms.map((p) => (
          <li key={p.key} className="card">
            <div className="sc-head">
              <h3>{p.label}</h3>
              <span className={`badge ${p.ready ? 'ok' : 'neutral'}`}>{p.ready ? 'Set up' : 'Not set up: simulated'}</span>
            </div>
            <p className="small">
              {Object.keys(p.counts).length === 0
                ? 'No events yet.'
                : Object.entries(p.counts).map(([k, v], i) => (
                    <span key={k}>
                      {i > 0 && ' · '}
                      {count.format(v)} {k}
                    </span>
                  ))}
            </p>
          </li>
        ))}
      </ul>

      <section className="card" aria-labelledby="cv-recent">
        <h3 id="cv-recent">Recent events</h3>
        {data.recent.length === 0 ? (
          <p className="muted">No trials or paying practices to report yet.</p>
        ) : (
          <table className="responsive">
            <thead>
              <tr>
                <th scope="col">Practice</th>
                <th scope="col">Event</th>
                <th scope="col">Platform</th>
                <th scope="col">Status</th>
                <th scope="col">When</th>
              </tr>
            </thead>
            <tbody>
              {data.recent.map((r) => (
                <tr key={r.id}>
                  <th scope="row" data-label="Practice">
                    <a href={`#/customers/${r.accountId}`}>{r.practiceName}</a>
                  </th>
                  <td data-label="Event">
                    {r.event === 'paid' ? 'Paying practice' : 'Trial'}
                    {r.valueDollars != null && <span className="muted small"> ${count.format(r.valueDollars)}</span>}
                    {!r.hasClick && <span className="muted small sc-block">No ad click on record</span>}
                  </td>
                  <td data-label="Platform">{r.platformLabel}</td>
                  <td data-label="Status">
                    <span className={`badge ${conversionTone[r.status] ?? 'neutral'}`}>{r.status}</span>
                    {r.message && <span className="muted small sc-block">{r.message}</span>}
                  </td>
                  <td data-label="When">{formatDate(r.sentUtc ?? r.occurredUtc)}</td>
                </tr>
              ))}
            </tbody>
          </table>
        )}
      </section>
      <Notes notes={data.notes} />
    </div>
  );
}
