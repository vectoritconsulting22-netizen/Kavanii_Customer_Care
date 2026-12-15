// Market research (Google Places) and the leads pipeline, shortlist and lead detail.
import { CallButton } from './contactCentreCall';
import { bandLabel, bandTone } from './webInsightsApi';
import { useState, type FormEvent } from 'react';
import { api, can, errorMessage, formatDate, formatDay, P, type Me } from '../api';
import { Markdown } from './knowledgeMarkdown';
import { LostReasonPrompt, PipelineCard } from './marketingPipeline';
import { LeadQualificationPanel, StageBadge } from './marketingQualification';
import {
  australianStates,
  convertLead,
  createLead,
  deleteLead,
  explainLead,
  getLead,
  getLeads,
  getOwners,
  getShortlist,
  leadSizes,
  leadSources,
  leadStatusLabels,
  leadStatuses,
  linkAccounts,
  placeToLead,
  searchPlaces,
  setDoNotCall,
  setLeadConsent,
  setLeadOwner,
  setLeadStatus,
  sizeLabels,
  specialties,
  storedPlaces,
  updateLead,
  type Connections,
  type LeadDetail,
  type LeadInput,
  type LeadStatus,
  type MarketPlace,
  canManageMarketing,
} from './marketingApi';
import {
  blank,
  ConfirmButton,
  ConnectedNote,
  EmptyState,
  ErrorText,
  Icon,
  InlineConfirm,
  NotConnected,
  ScoreBar,
  Skeleton,
  useDebounced,
  useLoad,
} from './marketingShared';

// ---------- Market research ----------

export function ResearchTab({ conn }: { conn: Connections }) {
  const [specialty, setSpecialty] = useState('physiotherapy');
  const [area, setArea] = useState('');
  const [lat, setLat] = useState('');
  const [lng, setLng] = useState('');
  const [radius, setRadius] = useState('10');
  const [results, setResults] = useState<MarketPlace[] | null>(null);
  const [next, setNext] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [heading, setHeading] = useState('Results');
  const [adding, setAdding] = useState<string | null>(null);

  async function search(pageToken?: string) {
    setBusy(true);
    setError(null);
    try {
      const r = await searchPlaces({
        specialty,
        area: area.trim() || undefined,
        latitude: lat ? Number(lat) : undefined,
        longitude: lng ? Number(lng) : undefined,
        radiusKm: lat && lng ? Number(radius) : undefined,
        pageToken,
      });
      setResults((old) => (pageToken && old ? [...old, ...r.items] : r.items));
      setNext(r.nextPageToken);
      setHeading('Results');
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  async function showSaved() {
    setBusy(true);
    setError(null);
    try {
      const r = await storedPlaces({ specialty: undefined });
      setResults(r.items);
      setNext(null);
      setHeading('Saved places');
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  async function addLead(p: MarketPlace) {
    setAdding(p.id);
    try {
      const lead = await placeToLead(p.id);
      window.location.hash = `#/marketing/leads/${lead.id}`;
    } catch (e) {
      setError(errorMessage(e));
      setAdding(null);
    }
  }

  function submit(e: FormEvent) {
    e.preventDefault();
    void search();
  }

  return (
    <section aria-labelledby="mkt-research">
      <div className="gx-section-head">
        <div>
          <h2 id="mkt-research">Find practices by specialty and area</h2>
          <p>Search Google Places, then add the promising practices as leads.</p>
        </div>
      </div>
      {conn.places.connected ? (
        <ConnectedNote status={conn.places} />
      ) : (
        <NotConnected
          status={conn.places}
          what="Connecting a Google Places API (New) key lets you search for practices by specialty and suburb."
          still="Saved places and leads you add by hand still work."
        />
      )}
      <form className="gx-toolbar mkt-search" onSubmit={submit} aria-label="Search Google Places">
        <span className="gx-field">
          <label htmlFor="mkt-specialty">Specialty</label>
          <select id="mkt-specialty" value={specialty} onChange={(e) => setSpecialty(e.target.value)}>
            {specialties.map((s) => (
              <option key={s}>{s}</option>
            ))}
          </select>
        </span>
        <span className="gx-search">
          <Icon name="search" size={16} />
          <label htmlFor="mkt-area" className="visually-hidden">
            Suburb or postcode
          </label>
          <input id="mkt-area" value={area} onChange={(e) => setArea(e.target.value)} placeholder="Suburb or postcode, e.g. Parramatta NSW 2150" />
        </span>
        <span className="gx-toolbar-end">
          <button type="submit" className="primary" disabled={busy || !conn.places.connected}>
            {busy && !next ? 'Searching…' : 'Search Google Places'}
          </button>
          <button type="button" className="secondary" onClick={showSaved} disabled={busy}>
            Show saved places
          </button>
        </span>
        <details className="mkt-radius">
          <summary>Search around a point instead</summary>
          <div className="row">
            <div className="field">
              <label htmlFor="mkt-lat">Latitude</label>
              <input id="mkt-lat" inputMode="decimal" value={lat} onChange={(e) => setLat(e.target.value)} placeholder="-33.81" />
            </div>
            <div className="field">
              <label htmlFor="mkt-lng">Longitude</label>
              <input id="mkt-lng" inputMode="decimal" value={lng} onChange={(e) => setLng(e.target.value)} placeholder="151.00" />
            </div>
            <div className="field">
              <label htmlFor="mkt-radius">Radius (km, up to 50)</label>
              <input id="mkt-radius" type="number" min={1} max={50} value={radius} onChange={(e) => setRadius(e.target.value)} />
            </div>
          </div>
        </details>
      </form>
      <p className="muted small">
        Google lets us keep a place's ID, but other details only for a short time: details older than 30 days are
        fetched again when you view them, or hidden until you search again.
      </p>
      <ErrorText error={error} />
      {busy && !results && <Skeleton rows={6} variant="cards" label="Searching…" />}
      {!busy && !results && (
        <EmptyState
          icon="search"
          title="Search for practices"
          text="Pick a specialty and a suburb or postcode, or open the places you've already saved."
        />
      )}
      {results && (
        <>
          <h3>
            {heading} <span className="badge neutral">{results.length}</span>
          </h3>
          {results.length === 0 ? (
            <EmptyState icon="mapPin" title="Nothing found" text="Try a nearby suburb, a postcode, or a wider radius." />
          ) : (
            <ul className="mkt-results">
              {results.map((p) => (
                <li key={p.id} className="card mkt-place">
                  <h4>{p.detailsExpired ? <span className="muted">Details expired (search again)</span> : p.name}</h4>
                  <p className="mkt-place-meta">{blank(p.specialtyGuess, 'specialty unknown')}</p>
                  <p className="mkt-place-meta">
                    <Icon name="mapPin" size={15} /> {blank([p.suburb, p.state, p.postcode].filter(Boolean).join(' '))}
                  </p>
                  {p.phone && (
                    <p className="mkt-place-meta">
                      <Icon name="phone" size={15} /> {p.phone}
                    </p>
                  )}
                  {p.website && (
                    <p className="mkt-place-meta">
                      <Icon name="globe" size={15} />
                      <a href={p.website} target="_blank" rel="noreferrer noopener">
                        Website
                      </a>
                    </p>
                  )}
                  <p className="mkt-place-meta">
                    {p.rating != null ? (
                      <>
                        <Icon name="star" size={15} className="mkt-stars" /> {p.rating.toFixed(1)}{' '}
                        <span>({p.reviewCount ?? 0} reviews)</span>
                      </>
                    ) : (
                      'No Google rating'
                    )}
                  </p>
                  <div className="mkt-place-foot">
                    {p.alreadyCustomer ? (
                      <span className="badge ok" title={`Matched by ${p.matchedBy}`}>
                        <Icon name="check" size={14} /> Already a customer{p.customerName ? `: ${p.customerName}` : ''}
                      </span>
                    ) : p.leadId ? (
                      <>
                        <span className="badge info">Lead</span>
                        <a href={`#/marketing/leads/${p.leadId}`}>View lead</a>
                      </>
                    ) : (
                      <button type="button" className="secondary" disabled={p.detailsExpired || adding !== null} onClick={() => addLead(p)}>
                        {adding === p.id ? 'Adding…' : 'Add as lead'}
                      </button>
                    )}
                  </div>
                </li>
              ))}
            </ul>
          )}
          {next && (
            <button type="button" className="secondary" disabled={busy} onClick={() => search(next)}>
              {busy ? 'Loading…' : 'More results'}
            </button>
          )}
        </>
      )}
    </section>
  );
}

// ---------- Leads ----------

export function LeadsTab({ me, conn, id }: { me: Me; conn: Connections; id?: string }) {
  if (id) return <LeadDetailView me={me} conn={conn} id={id} />;
  return <LeadsList me={me} />;
}

function leadTone(s: LeadStatus): string {
  switch (s) {
    case 'do-not-contact':
      return 'bad';
    case 'won':
      return 'ok';
    case 'demo-booked':
    case 'demo-completed':
    case 'proposal':
    case 'trial':
      return 'info';
    case 'trial-expired':
    case 'follow-up':
      return 'warn';
    default:
      return 'neutral';
  }
}

function ConsentChip({ kind, given }: { kind: 'email' | 'call'; given: boolean }) {
  const what = kind === 'email' ? 'Email' : 'Calls';
  return (
    <span className={`mkt-consent ${given ? 'yes' : 'no'}`} title={`${what}: ${given ? 'consent given' : 'no consent'}`}>
      <Icon name={kind === 'email' ? 'mail' : 'phone'} size={13} />
      <Icon name={given ? 'check' : 'x'} size={12} />
      <span className="visually-hidden">
        {what} {given ? 'consent given' : 'no consent'}
      </span>
    </span>
  );
}

function LeadsList({ me }: { me: Me }) {
  const [importing, setImporting] = useState(false);
  const [view, setView] = useState<'pipeline' | 'shortlist'>('pipeline');
  const [status, setStatus] = useState<LeadStatus | ''>('');
  const [q, setQ] = useState('');
  const [mine, setMine] = useState(false);
  const [state, setState] = useState('');
  const [perArea, setPerArea] = useState(5);
  const [adding, setAdding] = useState(false);
  const [message, setMessage] = useState<string | null>(null);
  const query = useDebounced(q, 300);
  const leads = useLoad(() => getLeads({ status, q: query, mine, state }), [status, query, mine, state]);
  const shortlist = useLoad(() => (view === 'shortlist' ? getShortlist(perArea, state) : Promise.resolve(null)), [view, perArea, state]);

  const items = view === 'pipeline' ? leads.data?.items : shortlist.data?.items;
  const counts = leads.data?.counts;
  const total = counts ? leadStatuses.reduce((n, s) => n + (counts[s] ?? 0), 0) : null;
  const filtered = status !== '' || q.trim() !== '' || mine || state !== '';
  const canDelete = can(me, P.leadsDelete);

  async function remove(id: string, name: string) {
    try {
      await deleteLead(id);
      setMessage(`Deleted ${name}.`);
      leads.reload();
      shortlist.reload();
    } catch (e) {
      setMessage(errorMessage(e));
    }
  }

  async function link() {
    try {
      const r = await linkAccounts();
      setMessage(`${r.linked} won lead${r.linked === 1 ? '' : 's'} linked to a new customer; ${r.trials} trial stage${r.trials === 1 ? '' : 's'} updated.`);
      leads.reload();
    } catch (e) {
      setMessage(errorMessage(e));
    }
  }

  return (
    <section aria-labelledby="mkt-leads">
      <div className="gx-section-head">
        <div>
          <h2 id="mkt-leads">Leads</h2>
          <p>Practices we could talk to, from first look to signed up.</p>
        </div>
        <div className="row">
          <button type="button" className="secondary" onClick={link}>
            Link won leads to new customers
          </button>
          {canManageMarketing(me) && (
            <button type="button" className="secondary" aria-expanded={importing} onClick={() => setImporting((v) => !v)}>
              {importing ? 'Close import' : 'Import from Zoho CRM'}
            </button>
          )}
          <button type="button" className="primary" aria-expanded={adding} onClick={() => setAdding((a) => !a)}>
            {adding ? 'Close' : 'New lead'}
          </button>
        </div>
      </div>
      {message && (
        <p className="notice" role="status">
          {message}
        </p>
      )}
      {importing && <ZohoLeadImport onSaved={() => leads.reload()} />}
      {adding && (
        <LeadForm
          onSaved={(lead) => {
            if (lead.result === 'merged') {
              setAdding(false);
              setMessage(`That practice was already a lead (same email or phone), so the new details were merged into "${lead.practiceName}". Open it from the list to check.`);
              leads.reload();
              return;
            }
            window.location.hash = `#/marketing/leads/${lead.id}`;
          }}
        />
      )}
      <div className="gx-pills mkt-pipeline" role="group" aria-label="Pipeline by status">
        <button type="button" className="gx-pill" aria-pressed={status === ''} onClick={() => setStatus('')}>
          All {total !== null && <span className="gx-pill-count">{total}</span>}
        </button>
        {leadStatuses.map((s) => (
          <button key={s} type="button" className={`gx-pill tone-${leadTone(s)}`} aria-pressed={status === s} onClick={() => setStatus(s)}>
            {leadStatusLabels[s]} <span className="gx-pill-count">{counts?.[s] ?? 0}</span>
          </button>
        ))}
      </div>
      <div className="gx-toolbar mkt-filters" role="search" aria-label="Filter leads">
        <span className="gx-field">
          <label htmlFor="mkt-view">View</label>
          <select id="mkt-view" value={view} onChange={(e) => setView(e.target.value as 'pipeline' | 'shortlist')}>
            <option value="pipeline">Pipeline</option>
            <option value="shortlist">Shortlist (top per area)</option>
          </select>
        </span>
        {view === 'shortlist' && (
          <span className="gx-field">
            <label htmlFor="mkt-per-area">Top</label>
            <input id="mkt-per-area" type="number" min={1} max={50} value={perArea} onChange={(e) => setPerArea(Number(e.target.value) || 5)} />
          </span>
        )}
        <span className="gx-field">
          <label htmlFor="mkt-state">State</label>
          <select id="mkt-state" value={state} onChange={(e) => setState(e.target.value)}>
            <option value="">All</option>
            {australianStates.map((s) => (
              <option key={s}>{s}</option>
            ))}
          </select>
        </span>
        {view === 'pipeline' && (
          <>
            <span className="gx-search">
              <Icon name="search" size={16} />
              <label htmlFor="mkt-q" className="visually-hidden">
                Search
              </label>
              <input id="mkt-q" type="search" value={q} onChange={(e) => setQ(e.target.value)} placeholder="Search practice, contact or suburb" />
            </span>
            <label className="gx-toggle">
              <input type="checkbox" checked={mine} onChange={(e) => setMine(e.target.checked)} /> Mine only
            </label>
          </>
        )}
      </div>
      <ErrorText error={view === 'pipeline' ? leads.error : shortlist.error} />
      {!items && <Skeleton rows={5} variant="table" label="Loading leads…" />}
      {items && items.length === 0 && (
        <EmptyState
          icon="users"
          title={filtered ? 'No leads match' : 'No leads here yet'}
          text={filtered ? 'Try another status, state or search.' : 'Add one by hand, or find practices in Market research.'}
          action={
            !filtered && (
              <a className="gx-empty-link" href="#/marketing/research">
                Go to Market research
              </a>
            )
          }
        />
      )}
      {items && items.length > 0 && (
        <table className="responsive card mkt-leads">
          <thead>
            <tr>
              <th scope="col">Score</th>
              <th scope="col">Practice</th>
              <th scope="col">Area</th>
              <th scope="col">Status</th>
              <th scope="col">Owner</th>
              <th scope="col">Consent</th>
              {canDelete && (
                <th scope="col">
                  <span className="visually-hidden">Delete</span>
                </th>
              )}
            </tr>
          </thead>
          <tbody>
            {items.map((l) => (
              <tr key={l.id}>
                <td data-label="Score">
                  <ScoreBar value={l.score} />
                  {bandLabel(l.band) && <span className={`badge ${bandTone(l.band)} small`}>{bandLabel(l.band)}</span>}
                </td>
                <td data-label="Practice">
                  <a className="mkt-practice" href={`#/marketing/leads/${l.id}`}>
                    {l.practiceName}
                  </a>
                  <div className="muted small">{[l.contactName, l.specialty].filter(Boolean).join(' · ') || l.source}</div>
                </td>
                <td data-label="Area">{blank([l.suburb, l.state].filter(Boolean).join(' '))}</td>
                <td data-label="Status">
                  <span className={`badge ${leadTone(l.status)}`}>{leadStatusLabels[l.status]}</span>{' '}
                  <StageBadge stage={l.stage} />
                  {l.linkedAccountId && <div className="muted small">Now a customer</div>}
                </td>
                <td data-label="Owner">{l.ownerName ?? <span className="muted">Unassigned</span>}</td>
                <td data-label="Consent">
                  <span className="mkt-consents">
                    <ConsentChip kind="email" given={l.emailConsent} />
                    <ConsentChip kind="call" given={l.callConsent} />
                    {l.doNotCall && <span className="badge bad">Do not call</span>}
                  </span>
                </td>
                {canDelete && (
                  <td className="actions">
                    {l.status !== 'do-not-contact' && (
                      <ConfirmButton
                        className="secondary small-button"
                        tone="bad"
                        label={
                          <>
                            <Icon name="trash" size={14} /> Delete
                          </>
                        }
                        question={`Delete ${l.practiceName} for good? Its history goes too. This can't be undone.`}
                        confirmLabel="Yes, delete"
                        onConfirm={() => void remove(l.id, l.practiceName)}
                      />
                    )}
                  </td>
                )}
              </tr>
            ))}
          </tbody>
        </table>
      )}
    </section>
  );
}

function toInput(l: LeadDetail): LeadInput {
  return {
    source: l.source,
    practiceName: l.practiceName,
    contactName: l.contactName ?? '',
    contactEmail: l.contactEmail ?? '',
    contactPhone: l.contactPhone ?? '',
    website: l.website ?? '',
    specialty: l.specialty ?? '',
    suburb: l.suburb ?? '',
    state: l.state ?? '',
    postcode: l.postcode ?? '',
    sizeEstimate: l.sizeEstimate ?? '',
    notes: l.notes ?? '',
    currentSoftware: l.currentSoftware ?? '',
  };
}

function LeadForm({ lead, onSaved }: { lead?: LeadDetail; onSaved: (l: LeadDetail) => void }) {
  const [form, setForm] = useState<LeadInput>(lead ? toInput(lead) : { practiceName: '', source: 'manual' });
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const set = (k: keyof LeadInput) => (e: { target: { value: string } }) => setForm({ ...form, [k]: e.target.value });

  async function submit(e: FormEvent) {
    e.preventDefault();
    setBusy(true);
    setError(null);
    try {
      onSaved(lead ? await updateLead(lead.id, form) : await createLead(form));
      // A new lead with the same email or phone as an existing one is merged into it (and opened).
    } catch (err) {
      setError(errorMessage(err));
    } finally {
      setBusy(false);
    }
  }

  const text = (k: keyof LeadInput, label: string, type = 'text', required = false) => (
    <div className="field">
      <label htmlFor={`lead-${k}`}>{label}</label>
      <input id={`lead-${k}`} type={type} required={required} value={(form[k] as string) ?? ''} onChange={set(k)} />
    </div>
  );

  return (
    <form className="card grid-form" onSubmit={submit}>
      <p className="muted">Businesses and business contacts only. Never patient details.</p>
      {text('practiceName', 'Practice name', 'text', true)}
      {text('contactName', 'Contact name')}
      {text('contactEmail', 'Business email', 'email')}
      {text('contactPhone', 'Business phone', 'tel')}
      {text('website', 'Website')}
      <div className="field">
        <label htmlFor="lead-specialty">Specialty</label>
        <select id="lead-specialty" value={form.specialty ?? ''} onChange={set('specialty')}>
          <option value="">Not known</option>
          {specialties.map((s) => (
            <option key={s}>{s}</option>
          ))}
        </select>
      </div>
      {text('suburb', 'Suburb')}
      <div className="field">
        <label htmlFor="lead-state">State</label>
        <select id="lead-state" value={form.state ?? ''} onChange={set('state')}>
          <option value="">Not known</option>
          {australianStates.map((s) => (
            <option key={s}>{s}</option>
          ))}
        </select>
      </div>
      {text('postcode', 'Postcode')}
      {text('currentSoftware', 'Software they use now')}
      <div className="field">
        <label htmlFor="lead-size">Size</label>
        <select id="lead-size" value={form.sizeEstimate ?? ''} onChange={set('sizeEstimate')}>
          <option value="">Not known</option>
          {leadSizes.map((s) => (
            <option key={s} value={s}>
              {sizeLabels[s]}
            </option>
          ))}
        </select>
      </div>
      <div className="field">
        <label htmlFor="lead-source">Source</label>
        <select id="lead-source" value={form.source ?? 'manual'} onChange={set('source')}>
          {leadSources.map((s) => (
            <option key={s}>{s}</option>
          ))}
        </select>
      </div>
      <div className="field">
        <label htmlFor="lead-notes">Notes</label>
        <textarea id="lead-notes" rows={3} maxLength={4000} value={form.notes ?? ''} onChange={set('notes')} />
      </div>
      <ErrorText error={error} />
      <div className="row">
        <button type="submit" className="primary" disabled={busy}>
          {lead ? 'Save lead' : 'Add lead'}
        </button>
      </div>
    </form>
  );
}

function LeadDetailView({ me, conn, id }: { me: Me; conn: Connections; id: string }) {
  const { data: lead, setData, error, reload } = useLoad(() => getLead(id), [id]);
  const owners = useLoad(() => getOwners().then((r) => r.items), []);
  const [editing, setEditing] = useState(false);
  const [actionError, setActionError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const [confirmDnc, setConfirmDnc] = useState(false);
  const [askLost, setAskLost] = useState<'lost' | 'not-interested' | null>(null);

  async function act(work: () => Promise<LeadDetail>) {
    setBusy(true);
    setActionError(null);
    try {
      setData(await work());
    } catch (e) {
      setActionError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  if (error) return <ErrorText error={error} />;
  if (!lead) return <Skeleton rows={4} variant="cards" label="Loading lead…" />;
  const area = [lead.suburb, lead.state, lead.postcode].filter(Boolean).join(' ');

  return (
    <section aria-labelledby="mkt-lead-title">
      <a className="gx-back" href="#/marketing/leads">
        <Icon name="back" size={16} /> All leads
      </a>
      <div className="mkt-band">
        <div>
          <h2 id="mkt-lead-title">{lead.practiceName}</h2>
          <div className="mkt-band-meta">
            <span className={`badge ${leadTone(lead.status)}`}>{leadStatusLabels[lead.status]}</span>
            <StageBadge stage={lead.stage} />
            <span className="mkt-band-score">
              <ScoreBar value={lead.score} /> <span>score</span>
            </span>
            {bandLabel(lead.band) && (
              <a className={`badge ${bandTone(lead.band)}`} href="#/marketing/scoring" title="How bands work">
                {bandLabel(lead.band)} lead
              </a>
            )}
            {lead.practitionerCount != null && (
              <span>
                {lead.practitionerCount === 1 ? 'Solo' : `${lead.practitionerCount} practitioners`}
                {lead.locationCount != null && lead.locationCount > 1 ? `, ${lead.locationCount} locations` : ''}
              </span>
            )}
            {area && (
              <span>
                <Icon name="mapPin" size={14} /> {area}
              </span>
            )}
            <span>Owner: {blank(lead.ownerName, 'Unassigned')}</span>
            {lead.doNotCall && <span className="badge bad">Do not call</span>}
          </div>
        </div>
        <div className="mkt-band-actions">
          <button type="button" className="secondary" aria-expanded={editing} onClick={() => setEditing((e) => !e)}>
            {editing ? 'Close' : 'Edit'}
          </button>
          {lead.status !== 'won' && lead.status !== 'do-not-contact' && (
            <ConfirmButton
              className="primary"
              disabled={busy}
              label="Convert (won)"
              question="Mark this lead won? It waits for the practice to sign up to Kavanii, and a sales task is made."
              confirmLabel="Yes, mark won"
              onConfirm={() => void act(() => convertLead(lead.id))}
            />
          )}
          {can(me, P.leadsDelete) && lead.status !== 'do-not-contact' && (
            <ConfirmButton
              className="secondary"
              tone="bad"
              disabled={busy}
              label={
                <>
                  <Icon name="trash" size={16} /> Delete lead
                </>
              }
              question="Delete this lead for good? Its history, briefings and alerts go too; website visits and chats stay. This can't be undone."
              confirmLabel="Yes, delete"
              onConfirm={() => {
                setBusy(true);
                setActionError(null);
                deleteLead(lead.id)
                  .then(() => {
                    window.location.hash = '#/marketing/leads';
                  })
                  .catch((e) => {
                    setActionError(errorMessage(e));
                    setBusy(false);
                  });
              }}
            />
          )}
        </div>
      </div>
      <ErrorText error={actionError} />
      {lead.status === 'won' && (
        <p className="notice ok">
          Won {formatDay(lead.wonUtc)}.{' '}
          {lead.linkedAccountId ? (
            <>
              Now the customer <a href={`#/customers/${lead.linkedAccountId}`}>{lead.linkedAccountName ?? 'record'}</a>.
            </>
          ) : (
            'Waiting for the practice to sign up to Kavanii; it will be linked when a matching customer appears.'
          )}
        </p>
      )}
      {editing && (
        <LeadForm
          lead={lead}
          onSaved={(l) => {
            setData(l);
            setEditing(false);
          }}
        />
      )}
      <div className="mkt-two">
        <div className="card">
          <h3>Practice</h3>
          <dl className="facts">
            <dt>Contact</dt>
            <dd>{blank(lead.contactName)}</dd>
            <dt>Email</dt>
            <dd className="break">{blank(lead.contactEmail)}</dd>
            <dt>Phone</dt>
            <dd>{blank(lead.contactPhone)}</dd>
            <dt>Website</dt>
            <dd className="break">
              {lead.website ? (
                <a href={lead.website.startsWith('http') ? lead.website : `https://${lead.website}`} target="_blank" rel="noreferrer noopener">
                  {lead.website}
                </a>
              ) : (
                '—'
              )}
            </dd>
            <dt>Specialty</dt>
            <dd>{blank(lead.specialty)}</dd>
            <dt>Area</dt>
            <dd>{blank(area)}</dd>
            <dt>Size</dt>
            <dd>{lead.sizeEstimate ? sizeLabels[lead.sizeEstimate] : '—'}</dd>
            <dt>Software</dt>
            <dd>{blank(lead.currentSoftware)}</dd>
            <dt>Google</dt>
            <dd>{lead.rating != null ? `${lead.rating.toFixed(1)} from ${lead.reviewCount ?? 0} reviews` : '—'}</dd>
            <dt>Source</dt>
            <dd>{lead.source}</dd>
            <dt>Last contacted</dt>
            <dd>{formatDate(lead.lastContactedUtc)}</dd>
          </dl>
          {lead.notes && <p className="mkt-pre">{lead.notes}</p>}
        </div>
        <div className="card">
          <h3>Status and owner</h3>
          <div className="field">
            <label htmlFor="lead-status-set">Status</label>
            <select
              id="lead-status-set"
              value={lead.status}
              disabled={busy || lead.status === 'won'}
              onChange={(e) => {
                const s = e.target.value as LeadStatus;
                setAskLost(null);
                if (s === 'do-not-contact') {
                  setConfirmDnc(true);
                  return;
                }
                if (s === 'lost' || s === 'not-interested') {
                  setConfirmDnc(false);
                  setAskLost(s);
                  return;
                }
                setConfirmDnc(false);
                void act(() => setLeadStatus(lead.id, s));
              }}
            >
              {leadStatuses
                .filter((s) => s !== 'won' || lead.status === 'won')
                .map((s) => (
                  <option key={s} value={s}>
                    {leadStatusLabels[s]}
                  </option>
                ))}
            </select>
            {confirmDnc && (
              <InlineConfirm
                tone="bad"
                question="Do not contact withdraws all consent and suppresses their email and phone. Continue?"
                confirmLabel="Yes, do not contact"
                onConfirm={() => {
                  setConfirmDnc(false);
                  void act(() => setLeadStatus(lead.id, 'do-not-contact'));
                }}
                onCancel={() => setConfirmDnc(false)}
              />
            )}
            {askLost && (
              <LostReasonPrompt
                status={askLost}
                busy={busy}
                onConfirm={(reason, note) => {
                  const s = askLost;
                  setAskLost(null);
                  void act(() => setLeadStatus(lead.id, s, reason, note));
                }}
                onCancel={() => setAskLost(null)}
              />
            )}
          </div>
          <div className="field">
            <label htmlFor="lead-owner-set">Owner</label>
            <select
              id="lead-owner-set"
              value={lead.ownerId ?? ''}
              disabled={busy}
              onChange={(e) => void act(() => setLeadOwner(lead.id, e.target.value || null))}
            >
              <option value="">Unassigned</option>
              {owners.data?.map((o) => (
                <option key={o.id} value={o.id}>
                  {o.name} ({o.role})
                </option>
              ))}
            </select>
          </div>
          <h3>Call</h3>
          {lead.callCheck.allowed && lead.callCheck.link ? (
            <div className="mkt-callcheck">
              <CallButton phone={lead.contactPhone} relatedType="lead" relatedId={lead.id} />
              <span className="badge ok">
                <Icon name="check" size={14} /> Can call
              </span>
              <span className="muted small">{lead.callCheck.reason}</span>
            </div>
          ) : (
            <div className="mkt-callcheck">
              <span className="badge bad">
                <Icon name="x" size={14} /> Can't call
              </span>
              <span>{lead.callCheck.reason}</span>
            </div>
          )}
          <label className="field checkbox">
            <input
              type="checkbox"
              checked={lead.doNotCall}
              disabled={busy}
              onChange={(e) => void act(() => setDoNotCall(lead.id, e.target.checked))}
            />
            Do not call (on the Do Not Call Register, or asked us not to)
          </label>
        </div>
      </div>
      <PipelineCard key={lead.updatedUtc} lead={lead} busy={busy} act={act} />
      <div className="mkt-two">
        <div className="card">
          <h3>
            Score {lead.score} / 100
          </h3>
          <ul className="mkt-reasons">
            {lead.reasons.map((r) => (
              <li key={r.label}>
                <span>{r.label}</span>
                <span className="mkt-points">+{r.points}</span>
              </li>
            ))}
            {lead.reasons.length === 0 && <li className="muted">No scoring signals yet. Add specialty, size and website.</li>}
          </ul>
          {lead.scoreExplanation && (
            <div className="kb-ai-card mkt-ai">
              <Markdown source={lead.scoreExplanation} />
              <span className="muted small">AI explanation: check it before relying on it.</span>
            </div>
          )}
          <button type="button" className="secondary" disabled={busy || !conn.ai.connected} onClick={() => void act(() => explainLead(lead.id))}>
            <Icon name="sparkles" size={16} /> Explain with AI
          </button>
          {!conn.ai.connected && <p className="muted small">{conn.ai.message}</p>}
        </div>
        <ConsentCard lead={lead} busy={busy} act={act} />
      </div>
      <LeadQualificationPanel lead={lead} onLeadChanged={reload} />
      <p className="muted small">
        Added {formatDate(lead.createdUtc)} · updated {formatDate(lead.updatedUtc)}{' '}
        <button type="button" className="link" onClick={reload}>
          Refresh
        </button>
      </p>
    </section>
  );
}

function ConsentCard({ lead, busy, act }: { lead: LeadDetail; busy: boolean; act: (w: () => Promise<LeadDetail>) => Promise<void> }) {
  const [channel, setChannel] = useState<'email' | 'sms' | 'call'>('email');
  const [source, setSource] = useState('');
  const rows: { id: 'email' | 'sms' | 'call'; label: string; c: LeadDetail['email'] }[] = [
    { id: 'email', label: 'Email', c: lead.email },
    { id: 'sms', label: 'SMS', c: lead.sms },
    { id: 'call', label: 'Calls', c: lead.call },
  ];
  return (
    <div className="card">
      <h3>Consent</h3>
      <p className="muted small">
        Under the Spam Act 2003 we only email or text a lead who has agreed, and we keep when and how they agreed.
      </p>
      <table className="responsive">
        <thead>
          <tr>
            <th scope="col">Channel</th>
            <th scope="col">Consent</th>
            <th scope="col">
              <span className="visually-hidden">Actions</span>
            </th>
          </tr>
        </thead>
        <tbody>
          {rows.map((r) => (
            <tr key={r.id}>
              <td data-label="Channel">
                <span className="mkt-channel">
                  <Icon name={r.id === 'email' ? 'mail' : r.id === 'sms' ? 'sms' : 'phone'} size={16} /> {r.label}
                </span>
              </td>
              <td data-label="Consent">
                {r.c.given ? (
                  <>
                    <span className="badge ok">Yes</span>{' '}
                    <span className="small">
                      {formatDay(r.c.givenUtc)} · {r.c.source}
                    </span>
                  </>
                ) : (
                  <span className="badge neutral">No</span>
                )}
              </td>
              <td className="actions">
                {r.c.given && (
                  <button type="button" className="secondary" disabled={busy} onClick={() => void act(() => setLeadConsent(lead.id, r.id, false))}>
                    Withdraw
                  </button>
                )}
              </td>
            </tr>
          ))}
        </tbody>
      </table>
      {lead.status !== 'do-not-contact' && (
        <form
          className="row mkt-consent-form"
          onSubmit={(e) => {
            e.preventDefault();
            void act(() => setLeadConsent(lead.id, channel, true, source)).then(() => setSource(''));
          }}
        >
          <div className="field inline">
            <label htmlFor="consent-channel">Record consent for</label>
            <select id="consent-channel" value={channel} onChange={(e) => setChannel(e.target.value as 'email' | 'sms' | 'call')}>
              <option value="email">Email</option>
              <option value="sms">SMS</option>
              <option value="call">Calls</option>
            </select>
          </div>
          <div className="field inline grow">
            <label htmlFor="consent-source">How they agreed</label>
            <input id="consent-source" required maxLength={200} value={source} onChange={(e) => setSource(e.target.value)} placeholder="Web form, 3 Mar" />
          </div>
          <button type="submit" className="primary" disabled={busy}>
            Record
          </button>
        </form>
      )}
    </div>
  );
}

interface ZohoLeadImportResult {
  preview: boolean;
  rows: number;
  added: number;
  merged: number;
  customers: number;
  skipped: number;
  problems: string[];
}

/** Zoho CRM is being retired: bring its leads in from a CSV export. Preview first; nothing is saved until Save. */
function ZohoLeadImport({ onSaved }: { onSaved: () => void }) {
  const [file, setFile] = useState<{ name: string; text: string } | null>(null);
  const [result, setResult] = useState<ZohoLeadImportResult | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  async function pick(list: FileList | null) {
    setResult(null);
    setError(null);
    const f = list?.[0];
    if (!f) return setFile(null);
    if (f.size > 20 * 1024 * 1024) return setError('That file is over 20 MB. Split it and import each part.');
    setFile({ name: f.name, text: await f.text() });
  }

  async function run(preview: boolean) {
    if (!file) return;
    setBusy(true);
    setError(null);
    try {
      const r = await api<ZohoLeadImportResult>('/api/marketing/leads/import-zoho', { method: 'POST', body: { csv: file.text, preview } });
      setResult(r);
      if (!preview) onSaved();
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  return (
    <div className="card core-card-pad" data-test="zoho-lead-import">
      <h3>Import leads from Zoho CRM</h3>
      <p className="muted small">
        In Zoho CRM, open Leads and export them as CSV. Leads already here (same email or phone) are updated, not doubled, and
        practices that are already customers are skipped. Email consent from Zoho isn’t copied: ask again before sending
        marketing email. Anyone who opted out in Zoho is marked Do not contact.
      </p>
      <label className="zm-file">
        <span>CSV file from Zoho CRM</span>
        <input type="file" accept=".csv,text/csv" onChange={(e) => pick(e.target.files)} />
      </label>
      <div className="row">
        <button type="button" className="secondary" disabled={!file || busy} onClick={() => run(true)}>
          {busy ? 'Checking…' : 'Preview'}
        </button>
        <button type="button" className="primary" disabled={!file || busy || !result?.preview} onClick={() => run(false)}
          title={result?.preview ? '' : 'Preview first'}>
          Save
        </button>
      </div>
      <div role="status">
        {result && (
          <p className={`notice small${result.preview ? '' : ' ok'}`}>
            {result.preview ? 'Preview: ' : 'Saved: '}
            {result.rows} rows, {result.added} new, {result.merged} {result.preview ? 'would update' : 'updated'} existing leads,{' '}
            {result.customers} already customers, {result.skipped} skipped.
          </p>
        )}
      </div>
      {error && <p className="error small" role="alert">{error}</p>}
      {result && result.problems.length > 0 && (
        <details>
          <summary>{result.problems.length} {result.problems.length === 1 ? 'thing' : 'things'} to check</summary>
          <ul className="small">
            {result.problems.map((p, i) => <li key={i}>{p}</li>)}
          </ul>
        </details>
      )}
    </div>
  );
}
