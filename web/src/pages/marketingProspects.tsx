// Prospect review: pick a campaign, run research, review each practice (source, when it was found, contact details),
// approve or reject, find published contact details on the practice's own website, and push approved ones to Leads.
import { useState, type FormEvent } from 'react';
import { errorMessage, formatDate } from '../api';
import { FilterChips, SkeletonRows, useInlineConfirm } from './coreUi';
import { getCampaigns, specialties, type Connections } from './marketingApi';
import { blank, EmptyState, ErrorText, Icon, NotConnected, Skeleton, useLoad } from './marketingShared';
import {
  approveProspect,
  bulkProspects,
  findProspectContacts,
  getProspects,
  prospectStatusLabels,
  prospectStatuses,
  pushProspect,
  rejectProspect,
  researchProspects,
  updateProspect,
  type BulkAction,
  type ContactCheck,
  type Prospect,
  type ProspectStatus,
} from './prospectsApi';
import './marketingProspects.css';

const statusTone: Record<ProspectStatus, string> = {
  pending: 'warn',
  approved: 'ok',
  rejected: 'neutral',
  pushed: 'info',
};

const checkLabels: Record<ContactCheck, { label: string; tone: string }> = {
  found: { label: 'Found', tone: 'ok' },
  'nothing-found': { label: 'Nothing published', tone: 'neutral' },
  'no-website': { label: 'No website', tone: 'neutral' },
  blocked: { label: 'Not allowed', tone: 'warn' },
  failed: { label: "Couldn't read", tone: 'bad' },
};

export function ProspectsTab({ conn, manage }: { conn: Connections; manage: boolean }) {
  const campaigns = useLoad(() => getCampaigns().then((r) => r.items), []);
  const [campaignId, setCampaignId] = useState('');
  const chosen = campaignId || campaigns.data?.[0]?.id || '';

  return (
    <section aria-labelledby="pq-title">
      <div className="gx-section-head">
        <div>
          <h2 id="pq-title">Prospects</h2>
          <p>Research practices for a campaign, check each one, then push the approved ones to Leads.</p>
        </div>
      </div>
      <ErrorText error={campaigns.error} />
      {!campaigns.data && !campaigns.error && <Skeleton rows={2} label="Loading campaigns…" />}
      {campaigns.data && campaigns.data.length === 0 && (
        <EmptyState
          icon="send"
          title="No campaigns yet"
          text="Prospects always belong to a campaign. Create a campaign first, then come back to research practices for it."
          action={
            <a className="gx-empty-link" href="#/marketing/campaigns">
              Go to Campaigns
            </a>
          }
        />
      )}
      {campaigns.data && campaigns.data.length > 0 && (
        <>
          <div className="gx-toolbar">
            <span className="gx-field">
              <label htmlFor="pq-campaign">Campaign</label>
              <select id="pq-campaign" value={chosen} onChange={(e) => setCampaignId(e.target.value)}>
                {campaigns.data.map((c) => (
                  <option key={c.id} value={c.id}>
                    {c.name}
                  </option>
                ))}
              </select>
            </span>
          </div>
          {chosen && <CampaignProspects key={chosen} campaignId={chosen} conn={conn} manage={manage} />}
        </>
      )}
    </section>
  );
}

function CampaignProspects({ campaignId, conn, manage }: { campaignId: string; conn: Connections; manage: boolean }) {
  const [status, setStatus] = useState<ProspectStatus | ''>('pending');
  const list = useLoad(() => getProspects(campaignId, status || undefined), [campaignId, status]);
  const [selected, setSelected] = useState<Set<string>>(new Set());
  const [busyIds, setBusyIds] = useState<Set<string>>(new Set());
  const [bulkBusy, setBulkBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [message, setMessage] = useState<string | null>(null);
  const [ask, confirmUi] = useInlineConfirm();

  const items = list.data?.items;
  const counts = list.data?.counts;
  const total = counts ? prospectStatuses.reduce((n, s) => n + (counts[s] ?? 0), 0) : null;

  function replace(p: Prospect) {
    list.setData((old) => (old ? { ...old, items: old.items.map((x) => (x.id === p.id ? p : x)) } : old));
  }

  async function rowAct(id: string, work: () => Promise<Prospect | void>, done?: (p: Prospect | void) => string) {
    setBusyIds((s) => new Set(s).add(id));
    setError(null);
    setMessage(null);
    try {
      const p = await work();
      if (p) replace(p);
      if (done) setMessage(done(p));
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusyIds((s) => {
        const n = new Set(s);
        n.delete(id);
        return n;
      });
    }
  }

  async function bulk(action: BulkAction, ids?: string[]) {
    if (
      action === 'reject' &&
      !(await ask(
        `Reject ${ids?.length ?? 0} prospect${ids?.length === 1 ? '' : 's'}?\n\nRejected prospects stay in the list but can't become leads.`,
        { confirmLabel: 'Yes, reject', danger: true },
      ))
    )
      return;
    setBulkBusy(true);
    setError(null);
    setMessage(null);
    try {
      const r = await bulkProspects({ campaignId, ids, action });
      const firstError = r.results.find((x) => !x.ok)?.error;
      setMessage(
        `${r.done} done${r.failed ? `, ${r.failed} not done${firstError ? ` (for example: ${firstError})` : ''}` : ''}.`,
      );
      setSelected(new Set());
      list.reload();
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBulkBusy(false);
    }
  }

  const allSelected = !!items && items.length > 0 && items.every((p) => selected.has(p.id));
  const selectedIds = [...selected];

  return (
    <>
      {manage && (
        <ResearchForm
          campaignId={campaignId}
          conn={conn}
          onDone={(text) => {
            setMessage(text);
            list.reload();
          }}
        />
      )}
      <ErrorText error={error ?? list.error} />
      {message && (
        <p className="notice" role="status">
          {message}
        </p>
      )}
      <FilterChips
        label="Filter by status"
        value={status}
        onChange={(v) => {
          setStatus(v as ProspectStatus | '');
          setSelected(new Set());
        }}
        options={[
          { value: '', label: 'All', count: total },
          ...prospectStatuses.map((s) => ({ value: s, label: prospectStatusLabels[s], count: counts?.[s] ?? null })),
        ]}
      />
      {manage && (
        <div className="pq-bulk" role="group" aria-label="Bulk actions">
          <span className="muted small">{selected.size} selected</span>
          <button
            type="button"
            className="secondary small"
            disabled={bulkBusy || selected.size === 0}
            onClick={() => void bulk('approve', selectedIds)}
          >
            Approve
          </button>
          <button
            type="button"
            className="secondary small"
            disabled={bulkBusy || selected.size === 0}
            onClick={() => void bulk('reject', selectedIds)}
          >
            Reject
          </button>
          <button
            type="button"
            className="secondary small"
            disabled={bulkBusy || selected.size === 0}
            onClick={() => void bulk('push', selectedIds)}
          >
            Push to leads
          </button>
          <button
            type="button"
            className="secondary small"
            disabled={bulkBusy}
            onClick={() => void bulk('find-contacts')}
          >
            <Icon name="search" size={14} /> Find contacts for approved
          </button>
          {bulkBusy && <span className="muted small">Working…</span>}
        </div>
      )}
      {confirmUi}
      {items && items.length === 0 ? (
        <EmptyState
          icon="search"
          title={
            status
              ? `No prospects ${prospectStatusLabels[status as ProspectStatus].toLowerCase()}`
              : 'No prospects for this campaign yet'
          }
          text={status ? 'Try another status.' : 'Run research above to find practices for this campaign.'}
        />
      ) : (
        <table className="responsive card pq-table">
          <thead>
            <tr>
              {manage && (
                <th scope="col" className="pq-check">
                  <input
                    type="checkbox"
                    aria-label="Select all"
                    checked={allSelected}
                    onChange={(e) =>
                      setSelected(e.target.checked && items ? new Set(items.map((p) => p.id)) : new Set())
                    }
                  />
                </th>
              )}
              <th scope="col">Practice</th>
              <th scope="col">Source</th>
              <th scope="col">Contact</th>
              <th scope="col">Website check</th>
              <th scope="col">Status</th>
              {manage && <th scope="col">Actions</th>}
            </tr>
          </thead>
          {!items ? (
            <SkeletonRows columns={manage ? 7 : 5} rows={5} />
          ) : (
            <tbody>
              {items.map((p) => (
                <ProspectRow
                  key={p.id}
                  p={p}
                  manage={manage}
                  busy={busyIds.has(p.id) || bulkBusy}
                  selected={selected.has(p.id)}
                  onSelect={(on) =>
                    setSelected((s) => {
                      const n = new Set(s);
                      if (on) n.add(p.id);
                      else n.delete(p.id);
                      return n;
                    })
                  }
                  onSave={(email, phone) =>
                    rowAct(
                      p.id,
                      () => updateProspect(p.id, { email, phone }),
                      () => 'Saved.',
                    )
                  }
                  onApprove={() =>
                    rowAct(
                      p.id,
                      () => approveProspect(p.id),
                      (x) => (x && x.contactCheckNote ? `Approved. Website check: ${x.contactCheckNote}` : 'Approved.'),
                    )
                  }
                  onReject={async () => {
                    if (await ask(`Reject ${p.name}?`, { confirmLabel: 'Yes, reject', danger: true }))
                      await rowAct(
                        p.id,
                        () => rejectProspect(p.id),
                        () => 'Rejected.',
                      );
                  }}
                  onFind={() =>
                    rowAct(
                      p.id,
                      () => findProspectContacts(p.id),
                      (x) => (x ? (x.contactCheckNote ?? 'Checked.') : 'Checked.'),
                    )
                  }
                  onPush={() =>
                    rowAct(p.id, async () => {
                      const r = await pushProspect(p.id);
                      setMessage(
                        r.result === 'merged'
                          ? `${p.name} matched an existing lead (same email or phone), so the details were merged into it.`
                          : `${p.name} is now a lead.`,
                      );
                      return r.prospect;
                    })
                  }
                />
              ))}
            </tbody>
          )}
        </table>
      )}
    </>
  );
}

function ResearchForm({
  campaignId,
  conn,
  onDone,
}: {
  campaignId: string;
  conn: Connections;
  onDone: (message: string) => void;
}) {
  const [specialty, setSpecialty] = useState('physiotherapy');
  const [area, setArea] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  async function run(sample: boolean) {
    setBusy(true);
    setError(null);
    try {
      const r = await researchProspects(
        sample ? { campaignId, sample: true } : { campaignId, specialty, area: area.trim() },
      );
      onDone(
        sample
          ? `${r.added} sample rows added. They're labelled "sample" and can't become leads.`
          : `${r.added} new prospect${r.added === 1 ? '' : 's'} to review` +
              (r.updated ? `, ${r.updated} already here refreshed` : '') +
              (r.skippedCustomers
                ? `, ${r.skippedCustomers} existing customer${r.skippedCustomers === 1 ? '' : 's'} left out`
                : '') +
              (r.dropped ? `, ${r.dropped} without a source dropped` : '') +
              '.',
      );
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  function submit(e: FormEvent) {
    e.preventDefault();
    void run(false);
  }

  return (
    <div className="card pq-research">
      <h3 className="pq-card-title">Run research</h3>
      {!conn.places.connected && (
        <NotConnected
          status={conn.places}
          what="Connecting Google Places lets you research practices by specialty and suburb."
          still="You can add sample rows to try the review screen out."
        />
      )}
      <form className="gx-toolbar" onSubmit={submit} aria-label="Research practices">
        <span className="gx-field">
          <label htmlFor="pq-specialty">Specialty</label>
          <select id="pq-specialty" value={specialty} onChange={(e) => setSpecialty(e.target.value)}>
            {specialties.map((s) => (
              <option key={s}>{s}</option>
            ))}
          </select>
        </span>
        <span className="gx-field">
          <label htmlFor="pq-area">Suburb or postcode</label>
          <input
            id="pq-area"
            required
            value={area}
            onChange={(e) => setArea(e.target.value)}
            placeholder="e.g. Parramatta NSW 2150"
          />
        </span>
        <span className="gx-toolbar-end">
          <button type="submit" className="primary" disabled={busy || !conn.places.connected}>
            {busy ? 'Researching…' : 'Run research'}
          </button>
          <button type="button" className="secondary" disabled={busy} onClick={() => void run(true)}>
            Add sample rows
          </button>
        </span>
      </form>
      <p className="muted small">
        Each prospect keeps its source and when it was found. Existing customers are left out. Research stops if the
        campaign is paused or not approved.
      </p>
      <ErrorText error={error} />
    </div>
  );
}

function ProspectRow({
  p,
  manage,
  busy,
  selected,
  onSelect,
  onSave,
  onApprove,
  onReject,
  onFind,
  onPush,
}: {
  p: Prospect;
  manage: boolean;
  busy: boolean;
  selected: boolean;
  onSelect: (on: boolean) => void;
  onSave: (email: string, phone: string) => Promise<void>;
  onApprove: () => void;
  onReject: () => void;
  onFind: () => void;
  onPush: () => void;
}) {
  const [editing, setEditing] = useState(false);
  const [email, setEmail] = useState(p.email ?? '');
  const [phone, setPhone] = useState(p.phone ?? '');
  const area = [p.suburb, p.state, p.postcode].filter(Boolean).join(' ');
  const open = p.status === 'pending' || p.status === 'approved';
  const fromSite = (field: string) =>
    p.filledFromWebsite.includes(field) ? (
      <span className="pq-from-site" title="Found on their website">
        {' '}
        (from website)
      </span>
    ) : null;

  return (
    <tr className={selected ? 'pq-selected' : undefined}>
      {manage && (
        <td className="pq-check" data-label="Select">
          <input
            type="checkbox"
            aria-label={`Select ${p.name}`}
            checked={selected}
            onChange={(e) => onSelect(e.target.checked)}
          />
        </td>
      )}
      <td data-label="Practice">
        <span className="pq-name">{p.name}</span> {p.isSample && <span className="badge warn">sample</span>}
        <div className="muted small">{[p.specialty, area].filter(Boolean).join(' · ') || '—'}</div>
        {p.website && (
          <a className="small break" href={p.website} target="_blank" rel="noreferrer noopener">
            {p.website.replace(/^https?:\/\//, '').replace(/\/$/, '')}
          </a>
        )}
      </td>
      <td data-label="Source">
        {p.isSample ? (
          <span className="muted small">Sample data</span>
        ) : (
          <a className="small" href={p.sourceUrl} target="_blank" rel="noreferrer noopener">
            {p.sourceName === 'google-places' ? 'Google Maps' : 'Source'}
          </a>
        )}
        <div className="muted small">Found {formatDate(p.retrievedUtc)}</div>
      </td>
      <td data-label="Contact">
        {editing ? (
          <form
            className="pq-edit"
            onSubmit={(e) => {
              e.preventDefault();
              void onSave(email.trim(), phone.trim()).then(() => setEditing(false));
            }}
          >
            <label htmlFor={`pq-email-${p.id}`} className="visually-hidden">
              Email for {p.name}
            </label>
            <input
              id={`pq-email-${p.id}`}
              type="email"
              placeholder="Business email"
              value={email}
              onChange={(e) => setEmail(e.target.value)}
            />
            <label htmlFor={`pq-phone-${p.id}`} className="visually-hidden">
              Phone for {p.name}
            </label>
            <input
              id={`pq-phone-${p.id}`}
              type="tel"
              placeholder="Business phone"
              value={phone}
              onChange={(e) => setPhone(e.target.value)}
            />
            <span className="row">
              <button type="submit" className="primary small" disabled={busy}>
                Save
              </button>
              <button
                type="button"
                className="secondary small"
                onClick={() => {
                  setEmail(p.email ?? '');
                  setPhone(p.phone ?? '');
                  setEditing(false);
                }}
              >
                Cancel
              </button>
            </span>
          </form>
        ) : (
          <>
            <div className="small break">
              <Icon name="mail" size={13} /> {blank(p.email, 'No email')}
              {fromSite('email')}
            </div>
            <div className="small">
              <Icon name="phone" size={13} /> {blank(p.phone, 'No phone')}
              {fromSite('phone')}
            </div>
            {manage && open && (
              <button type="button" className="link small" onClick={() => setEditing(true)}>
                Edit
              </button>
            )}
          </>
        )}
      </td>
      <td data-label="Website check">
        {p.contactCheck ? (
          <>
            <span className={`badge ${checkLabels[p.contactCheck].tone}`}>{checkLabels[p.contactCheck].label}</span>
            <div className="muted small">{p.contactCheckNote}</div>
            {(p.pagesRead.length > 0 || p.foundEmails.length > 0 || p.foundPhones.length > 0) && (
              <details className="pq-found">
                <summary className="small">What we read</summary>
                {p.foundEmails.length > 0 && <p className="small break">Emails: {p.foundEmails.join(', ')}</p>}
                {p.foundPhones.length > 0 && <p className="small">Phones: {p.foundPhones.join(', ')}</p>}
                <ul className="small">
                  {p.pagesRead.map((u) => (
                    <li key={u} className="break">
                      {u}
                    </li>
                  ))}
                </ul>
                {p.contactCheckedUtc && <p className="muted small">Checked {formatDate(p.contactCheckedUtc)}</p>}
              </details>
            )}
          </>
        ) : (
          <span className="muted small">{p.website ? 'Not checked yet' : 'No website'}</span>
        )}
      </td>
      <td data-label="Status">
        <span className={`badge ${statusTone[p.status]}`}>{prospectStatusLabels[p.status]}</span>
        {p.rejectReason && <div className="muted small">{p.rejectReason}</div>}
        {p.reviewedBy && <div className="muted small">by {p.reviewedBy}</div>}
      </td>
      {manage && (
        <td data-label="Actions">
          <span className="pq-actions">
            {p.status === 'pending' && (
              <button type="button" className="primary small" disabled={busy} onClick={onApprove}>
                Approve
              </button>
            )}
            {open && (
              <button type="button" className="secondary small" disabled={busy} onClick={onReject}>
                Reject
              </button>
            )}
            {open && p.website && !p.isSample && (
              <button type="button" className="secondary small" disabled={busy} onClick={onFind}>
                Find contacts
              </button>
            )}
            {p.status === 'approved' && (
              <button
                type="button"
                className="primary small"
                disabled={busy || !p.canPush}
                title={p.pushBlockedReason ?? undefined}
                onClick={onPush}
              >
                Push to lead
              </button>
            )}
            {p.status === 'approved' && !p.canPush && p.pushBlockedReason && (
              <span className="muted small">{p.pushBlockedReason}</span>
            )}
            {p.leadId && <a href={`#/marketing/leads/${p.leadId}`}>View lead</a>}
          </span>
        </td>
      )}
    </tr>
  );
}
