// Market research (Google Places) and the leads pipeline, shortlist and lead detail.
import { CallButton } from './contactCentreCall';
import { useState, type FormEvent } from 'react';
import { errorMessage, formatDate, formatDay, type Me } from '../api';
import { Markdown } from './knowledgeMarkdown';
import {
  australianStates,
  convertLead,
  createLead,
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
} from './marketingApi';
import { blank, ConnectedNote, ErrorText, NotConnected, Score, useLoad } from './marketingShared';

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
    try {
      const lead = await placeToLead(p.id);
      window.location.hash = `#/marketing/leads/${lead.id}`;
    } catch (e) {
      setError(errorMessage(e));
    }
  }

  function submit(e: FormEvent) {
    e.preventDefault();
    void search();
  }

  return (
    <section aria-labelledby="mkt-research">
      <h2 id="mkt-research">Find practices by specialty and area</h2>
      {conn.places.connected ? (
        <ConnectedNote status={conn.places} />
      ) : (
        <NotConnected status={conn.places} what="Searching Google Places needs a Places API (New) key. Leads you add by hand still work." />
      )}
      <form className="card grid-form" onSubmit={submit}>
        <div className="field">
          <label htmlFor="mkt-specialty">Specialty</label>
          <select id="mkt-specialty" value={specialty} onChange={(e) => setSpecialty(e.target.value)}>
            {specialties.map((s) => (
              <option key={s}>{s}</option>
            ))}
          </select>
        </div>
        <div className="field">
          <label htmlFor="mkt-area">Suburb or postcode</label>
          <input id="mkt-area" value={area} onChange={(e) => setArea(e.target.value)} placeholder="Parramatta NSW 2150" />
        </div>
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
        <div className="row">
          <button type="submit" className="primary" disabled={busy || !conn.places.connected}>
            Search Google Places
          </button>
          <button type="button" className="secondary" onClick={showSaved} disabled={busy}>
            Show saved places
          </button>
        </div>
      </form>
      <p className="muted small">
        Google lets us keep a place's ID, but other details only for a short time: details older than 30 days are
        fetched again when you view them, or hidden until you search again.
      </p>
      <ErrorText error={error} />
      {results && (
        <div className="card">
          <h3>
            {heading} ({results.length})
          </h3>
          {results.length === 0 ? (
            <p className="muted">Nothing found.</p>
          ) : (
            <table className="responsive">
              <thead>
                <tr>
                  <th scope="col">Practice</th>
                  <th scope="col">Area</th>
                  <th scope="col">Phone and website</th>
                  <th scope="col">Reviews</th>
                  <th scope="col">Action</th>
                </tr>
              </thead>
              <tbody>
                {results.map((p) => (
                  <tr key={p.id}>
                    <td>
                      {p.detailsExpired ? (
                        <span className="muted">Details expired (search again)</span>
                      ) : (
                        <strong>{p.name}</strong>
                      )}
                      <div className="muted small">{blank(p.specialtyGuess, 'specialty unknown')}</div>
                    </td>
                    <td>
                      {blank([p.suburb, p.state, p.postcode].filter(Boolean).join(' '))}
                    </td>
                    <td className="break">
                      {blank(p.phone)}
                      {p.website && (
                        <div>
                          <a href={p.website} target="_blank" rel="noreferrer noopener">
                            Website
                          </a>
                        </div>
                      )}
                    </td>
                    <td>{p.rating != null ? `${p.rating.toFixed(1)} (${p.reviewCount ?? 0})` : '—'}</td>
                    <td className="actions">
                      {p.alreadyCustomer ? (
                        <span className="badge ok" title={`Matched by ${p.matchedBy}`}>
                          Already a customer{p.customerName ? `: ${p.customerName}` : ''}
                        </span>
                      ) : p.leadId ? (
                        <a href={`#/marketing/leads/${p.leadId}`}>View lead</a>
                      ) : (
                        <button type="button" className="secondary" disabled={p.detailsExpired} onClick={() => addLead(p)}>
                          Add as lead
                        </button>
                      )}
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          )}
          {next && (
            <button type="button" className="secondary" disabled={busy} onClick={() => search(next)}>
              More results
            </button>
          )}
        </div>
      )}
    </section>
  );
}

// ---------- Leads ----------

export function LeadsTab({ me, conn, id }: { me: Me; conn: Connections; id?: string }) {
  if (id) return <LeadDetailView me={me} conn={conn} id={id} />;
  return <LeadsList />;
}

function LeadsList() {
  const [view, setView] = useState<'pipeline' | 'shortlist'>('pipeline');
  const [status, setStatus] = useState<LeadStatus | ''>('');
  const [q, setQ] = useState('');
  const [mine, setMine] = useState(false);
  const [state, setState] = useState('');
  const [perArea, setPerArea] = useState(5);
  const [adding, setAdding] = useState(false);
  const [message, setMessage] = useState<string | null>(null);
  const leads = useLoad(() => getLeads({ status, q, mine, state }), [status, q, mine, state]);
  const shortlist = useLoad(() => (view === 'shortlist' ? getShortlist(perArea, state) : Promise.resolve(null)), [view, perArea, state]);

  const items = view === 'pipeline' ? leads.data?.items : shortlist.data?.items;

  async function link() {
    try {
      const r = await linkAccounts();
      setMessage(`${r.linked} won lead${r.linked === 1 ? '' : 's'} linked to a new customer.`);
      leads.reload();
    } catch (e) {
      setMessage(errorMessage(e));
    }
  }

  return (
    <section aria-labelledby="mkt-leads">
      <div className="toolbar">
        <h2 id="mkt-leads">Leads</h2>
        <div className="row">
          <button type="button" className="primary" onClick={() => setAdding((a) => !a)}>
            {adding ? 'Close' : 'New lead'}
          </button>
          <button type="button" className="secondary" onClick={link}>
            Link won leads to new customers
          </button>
        </div>
      </div>
      {message && <p className="notice">{message}</p>}
      {adding && (
        <LeadForm
          onSaved={(lead) => {
            window.location.hash = `#/marketing/leads/${lead.id}`;
          }}
        />
      )}
      <div className="mkt-pipeline" role="group" aria-label="Pipeline by status">
        <button type="button" className={status === '' ? 'primary' : 'secondary'} onClick={() => setStatus('')}>
          All
        </button>
        {leadStatuses.map((s) => (
          <button key={s} type="button" className={status === s ? 'primary' : 'secondary'} onClick={() => setStatus(s)}>
            {leadStatusLabels[s]} <span className="mkt-count">{leads.data?.counts[s] ?? 0}</span>
          </button>
        ))}
      </div>
      <div className="row filters mkt-filters">
        <div className="field inline">
          <label htmlFor="mkt-view">View</label>
          <select id="mkt-view" value={view} onChange={(e) => setView(e.target.value as 'pipeline' | 'shortlist')}>
            <option value="pipeline">Pipeline</option>
            <option value="shortlist">Shortlist (top per area)</option>
          </select>
        </div>
        {view === 'shortlist' && (
          <div className="field inline">
            <label htmlFor="mkt-per-area">Top</label>
            <input id="mkt-per-area" type="number" min={1} max={50} value={perArea} onChange={(e) => setPerArea(Number(e.target.value) || 5)} />
          </div>
        )}
        <div className="field inline">
          <label htmlFor="mkt-state">State</label>
          <select id="mkt-state" value={state} onChange={(e) => setState(e.target.value)}>
            <option value="">All</option>
            {australianStates.map((s) => (
              <option key={s}>{s}</option>
            ))}
          </select>
        </div>
        {view === 'pipeline' && (
          <>
            <div className="field inline grow">
              <label htmlFor="mkt-q">Search</label>
              <input id="mkt-q" value={q} onChange={(e) => setQ(e.target.value)} placeholder="Practice, contact or suburb" />
            </div>
            <label className="field checkbox">
              <input type="checkbox" checked={mine} onChange={(e) => setMine(e.target.checked)} /> Mine only
            </label>
          </>
        )}
      </div>
      <ErrorText error={view === 'pipeline' ? leads.error : shortlist.error} />
      {!items && <p>Loading leads…</p>}
      {items && items.length === 0 && <p className="muted">No leads here yet.</p>}
      {items && items.length > 0 && (
        <table className="responsive card">
          <thead>
            <tr>
              <th scope="col">Score</th>
              <th scope="col">Practice</th>
              <th scope="col">Area</th>
              <th scope="col">Status</th>
              <th scope="col">Owner</th>
              <th scope="col">Consent</th>
            </tr>
          </thead>
          <tbody>
            {items.map((l) => (
              <tr key={l.id}>
                <td>
                  <Score value={l.score} />
                </td>
                <td>
                  <a href={`#/marketing/leads/${l.id}`}>{l.practiceName}</a>
                  <div className="muted small">
                    {[l.contactName, l.specialty].filter(Boolean).join(' · ') || l.source}
                  </div>
                </td>
                <td>{blank([l.suburb, l.state].filter(Boolean).join(' '))}</td>
                <td>
                  <span className={`badge ${l.status === 'do-not-contact' ? 'bad' : l.status === 'won' ? 'ok' : 'neutral'}`}>
                    {leadStatusLabels[l.status]}
                  </span>
                  {l.linkedAccountId && <div className="muted small">Now a customer</div>}
                </td>
                <td>{blank(l.ownerName, 'Unassigned')}</td>
                <td className="small">
                  {l.emailConsent ? 'Email ✓' : 'Email ✗'} · {l.callConsent ? 'Calls ✓' : 'Calls ✗'}
                  {l.doNotCall && <div className="badge bad">Do not call</div>}
                </td>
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

function LeadDetailView({ conn, id }: { me: Me; conn: Connections; id: string }) {
  const { data: lead, setData, error, reload } = useLoad(() => getLead(id), [id]);
  const owners = useLoad(() => getOwners().then((r) => r.items), []);
  const [editing, setEditing] = useState(false);
  const [actionError, setActionError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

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
  if (!lead) return <p>Loading lead…</p>;

  return (
    <section aria-labelledby="mkt-lead-title">
      <p>
        <a href="#/marketing/leads">← All leads</a>
      </p>
      <div className="toolbar">
        <h2 id="mkt-lead-title">
          {lead.practiceName} <Score value={lead.score} />
        </h2>
        <div className="row">
          <button type="button" className="secondary" onClick={() => setEditing((e) => !e)}>
            {editing ? 'Close' : 'Edit'}
          </button>
          {lead.status !== 'won' && lead.status !== 'do-not-contact' && (
            <button
              type="button"
              className="primary"
              disabled={busy}
              onClick={() => {
                if (window.confirm('Mark this lead won? It waits for the practice to sign up to Kavanii, and a sales task is made.'))
                  void act(() => convertLead(lead.id));
              }}
            >
              Convert (won)
            </button>
          )}
        </div>
      </div>
      <ErrorText error={actionError} />
      {lead.status === 'won' && (
        <p className="notice">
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
            <dd>{blank([lead.suburb, lead.state, lead.postcode].filter(Boolean).join(' '))}</dd>
            <dt>Size</dt>
            <dd>{lead.sizeEstimate ? sizeLabels[lead.sizeEstimate] : '—'}</dd>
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
                if (s === 'do-not-contact' && !window.confirm('Do not contact withdraws all consent and suppresses their email and phone. Continue?')) return;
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
            <p>
              <CallButton phone={lead.contactPhone} relatedType="lead" relatedId={lead.id} />{' '}
              <span className="muted small">{lead.callCheck.reason}</span>
            </p>
          ) : (
            <p>
              <span className="badge bad">Can't call</span> {lead.callCheck.reason}
            </p>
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
      <div className="mkt-two">
        <div className="card">
          <h3>Score {lead.score} / 100</h3>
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
            Explain with AI
          </button>
          {!conn.ai.connected && <p className="muted small">{conn.ai.message}</p>}
        </div>
        <ConsentCard lead={lead} busy={busy} act={act} />
      </div>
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
            <th scope="col" />
          </tr>
        </thead>
        <tbody>
          {rows.map((r) => (
            <tr key={r.id}>
              <td>{r.label}</td>
              <td>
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
