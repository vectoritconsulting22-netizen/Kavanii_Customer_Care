// Admin → Settings → Brand & product: the approved facts about Kavanii that every marketing AI prompt uses and every
// draft is checked against (features available today, coming soon or not offered; approved claims; restricted words).
import { useMemo, useState, type FormEvent } from 'react';
import { errorMessage, type Me } from '../api';
import {
  canManageMarketing,
  checkBrandText,
  getBrand,
  getCatalogueFeatures,
  saveBrand,
  type BrandCheck,
  type BrandFeature,
  type BrandFeatureStatus,
  type BrandProfile,
  type BrandProfileFields,
} from './marketingApi';
import { ErrorText, Icon, Skeleton, useLoad } from './marketingShared';
import './marketingBrand.css';

const statusLabels: Record<BrandFeatureStatus, string> = {
  available: 'Available',
  'coming-soon': 'Coming soon',
  'not-available': 'Not offered',
};

const statusHelp: Record<BrandFeatureStatus, string> = {
  available: 'AI may promote it.',
  'coming-soon': 'AI must say “coming soon”; drafts that present it as available are stopped.',
  'not-available': 'AI never says Kavanii does it; drafts that claim it are stopped.',
};

const statuses: BrandFeatureStatus[] = ['available', 'coming-soon', 'not-available'];

function fieldsOf(p: BrandProfile): BrandProfileFields {
  return {
    productName: p.productName,
    summary: p.summary,
    websiteUrl: p.websiteUrl,
    idealCustomers: p.idealCustomers,
    specialties: p.specialties,
    regions: p.regions,
    voice: p.voice,
    approvedClaims: p.approvedClaims,
    restrictedTerms: p.restrictedTerms,
    pricingNote: p.pricingNote,
    features: p.features.map((f) => ({ ...f })),
  };
}

const lineCount = (s: string | null) => (s ?? '').split('\n').filter((l) => l.trim()).length;

export function BrandTab({ me }: { me: Me }) {
  const { data, setData, error } = useLoad(getBrand, []);
  if (error) return <ErrorText error={error} />;
  if (!data) return <Skeleton rows={8} label="Loading the brand profile…" />;
  return <BrandForm profile={data} canEdit={canManageMarketing(me)} onSaved={setData} />;
}

function BrandForm({
  profile,
  canEdit,
  onSaved,
}: {
  profile: BrandProfile;
  canEdit: boolean;
  onSaved: (p: BrandProfile) => void;
}) {
  const [form, setForm] = useState<BrandProfileFields>(() => fieldsOf(profile));
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [message, setMessage] = useState<string | null>(null);
  const original = useMemo(() => JSON.stringify(fieldsOf(profile)), [profile]);
  const changed = JSON.stringify(form) !== original;
  const disabled = !canEdit || busy;

  const set = <K extends keyof BrandProfileFields>(key: K, value: BrandProfileFields[K]) => {
    setForm((f) => ({ ...f, [key]: value }));
    setMessage(null);
  };

  async function submit(e: FormEvent) {
    e.preventDefault();
    setBusy(true);
    setError(null);
    setMessage(null);
    try {
      const saved = await saveBrand(form);
      onSaved(saved);
      setForm(fieldsOf(saved));
      setMessage('Saved. New drafts and AI copy use it straight away.');
    } catch (err) {
      setError(errorMessage(err));
    } finally {
      setBusy(false);
    }
  }

  const counts = statuses.map((s) => form.features.filter((f) => f.status === s).length);

  return (
    <form className="brand" onSubmit={submit} aria-label="Brand and product profile">
      <p className="muted">
        The approved facts about Kavanii. Every AI draft (campaigns, content, SEO text, review replies, competitor
        briefs) is written from this, and every draft is checked against it before it can be approved.
      </p>
      {!profile.saved && (
        <p className="notice small brand-notice">
          <Icon name="sparkles" size={16} /> Not saved yet. These are suggestions from the Kavanii help catalogue: check
          them, mark anything that’s coming soon, and save.
        </p>
      )}
      {!canEdit && <p className="notice small">Only Marketing staff and Admins can change this. You can see it.</p>}

      <ol className="brand-summary" aria-label="Profile at a glance">
        <li>
          <strong>{counts[0]}</strong> available
        </li>
        <li>
          <strong>{counts[1]}</strong> coming soon
        </li>
        <li>
          <strong>{counts[2]}</strong> not offered
        </li>
        <li>
          <strong>{lineCount(form.approvedClaims)}</strong> approved claims
        </li>
        <li>
          <strong>{lineCount(form.restrictedTerms)}</strong> restricted words
        </li>
      </ol>

      <section className="card brand-card" aria-labelledby="brand-about">
        <h3 id="brand-about" className="st-card-title">
          About the product
        </h3>
        <div className="brand-grid">
          <Text
            label="Product name"
            value={form.productName}
            onChange={(v) => set('productName', v ?? '')}
            disabled={disabled}
            required
          />
          <Text
            label="Website"
            type="url"
            value={form.websiteUrl}
            onChange={(v) => set('websiteUrl', v)}
            disabled={disabled}
          />
          <Area
            label="What it is"
            help="One or two sentences. AI uses this as the product description."
            value={form.summary}
            onChange={(v) => set('summary', v)}
            disabled={disabled}
            max={1500}
            wide
          />
          <Area
            label="Who it’s for"
            help="The people who buy it: roles, practice sizes."
            value={form.idealCustomers}
            onChange={(v) => set('idealCustomers', v)}
            disabled={disabled}
            max={1000}
          />
          <Area
            label="Practice types"
            help="One per line."
            value={form.specialties}
            onChange={(v) => set('specialties', v)}
            disabled={disabled}
            max={2000}
          />
          <Area
            label="Where it’s sold"
            help="One per line."
            value={form.regions}
            onChange={(v) => set('regions', v)}
            disabled={disabled}
            max={500}
            rows={2}
          />
          <Area
            label="Voice"
            help="How the copy should sound."
            value={form.voice}
            onChange={(v) => set('voice', v)}
            disabled={disabled}
            max={500}
            rows={2}
          />
          <Area
            label="What may be said about price"
            help="Leave empty and AI won’t mention prices or discounts."
            value={form.pricingNote}
            onChange={(v) => set('pricingNote', v)}
            disabled={disabled}
            max={500}
            rows={2}
            wide
          />
        </div>
      </section>

      <Features features={form.features} onChange={(f) => set('features', f)} disabled={disabled} />

      <section className="card brand-card" aria-labelledby="brand-claims">
        <h3 id="brand-claims" className="st-card-title">
          Claims and words
        </h3>
        <div className="brand-grid">
          <Area
            label="Approved claims"
            help="Claims you’ve checked and can back up, one per line. AI may use these and no others."
            value={form.approvedClaims}
            onChange={(v) => set('approvedClaims', v)}
            disabled={disabled}
            max={4000}
            rows={5}
          />
          <Area
            label="Restricted words"
            help="Words or phrases that must never appear, one per line. A draft that uses one can’t be approved."
            value={form.restrictedTerms}
            onChange={(v) => set('restrictedTerms', v)}
            disabled={disabled}
            max={4000}
            rows={5}
          />
        </div>
        <p className="muted small">
          Superlatives such as best, leading, #1, guaranteed and 100% are always stopped, whatever is listed here.
        </p>
      </section>

      <TryDraft dirty={changed} />

      <details className="card brand-card brand-prompt">
        <summary>What the AI is told</summary>
        <p className="muted small">The saved profile, as it’s given to every marketing AI request.</p>
        <pre>{profile.prompt}</pre>
      </details>

      {canEdit && (
        <div className={`brand-savebar${changed ? ' dirty' : ''}`} role="region" aria-label="Save the profile">
          <span className="small" role="status">
            {error ? (
              <ErrorText error={error} />
            ) : message ? (
              message
            ) : changed ? (
              'You have unsaved changes.'
            ) : profile.saved ? (
              `Saved${profile.updatedBy ? ` by ${profile.updatedBy}` : ''}${profile.updatedUtc ? ` on ${new Date(profile.updatedUtc).toLocaleString('en-AU', { dateStyle: 'medium', timeStyle: 'short' })}` : ''}.`
            ) : (
              'Not saved yet.'
            )}
          </span>
          <span className="brand-savebar-actions">
            {changed && (
              <button type="button" className="secondary" disabled={busy} onClick={() => setForm(fieldsOf(profile))}>
                Discard changes
              </button>
            )}
            <button type="submit" className="primary" disabled={busy || (!changed && profile.saved)}>
              {busy ? 'Saving…' : profile.saved ? 'Save changes' : 'Save profile'}
            </button>
          </span>
        </div>
      )}
    </form>
  );
}

function Text({
  label,
  value,
  onChange,
  disabled,
  type = 'text',
  required,
}: {
  label: string;
  value: string | null;
  onChange: (v: string | null) => void;
  disabled: boolean;
  type?: string;
  required?: boolean;
}) {
  const id = `brand-${label.toLowerCase().replace(/[^a-z]+/g, '-')}`;
  return (
    <div className="field">
      <label htmlFor={id}>{label}</label>
      <input
        id={id}
        type={type}
        value={value ?? ''}
        required={required}
        disabled={disabled}
        onChange={(e) => onChange(e.target.value || null)}
      />
    </div>
  );
}

function Area({
  label,
  help,
  value,
  onChange,
  disabled,
  max,
  rows = 3,
  wide,
}: {
  label: string;
  help: string;
  value: string | null;
  onChange: (v: string | null) => void;
  disabled: boolean;
  max: number;
  rows?: number;
  wide?: boolean;
}) {
  const id = `brand-${label.toLowerCase().replace(/[^a-z]+/g, '-')}`;
  const length = (value ?? '').length;
  return (
    <div className={`field${wide ? ' brand-wide' : ''}`}>
      <label htmlFor={id}>{label}</label>
      <textarea
        id={id}
        rows={rows}
        value={value ?? ''}
        maxLength={max}
        disabled={disabled}
        aria-describedby={`${id}-help`}
        onChange={(e) => onChange(e.target.value || null)}
      />
      <span id={`${id}-help`} className="muted small brand-help">
        <span>{help}</span>
        {length > max * 0.8 && (
          <span>
            {length}/{max}
          </span>
        )}
      </span>
    </div>
  );
}

function Features({
  features,
  onChange,
  disabled,
}: {
  features: BrandFeature[];
  onChange: (f: BrandFeature[]) => void;
  disabled: boolean;
}) {
  const [filter, setFilter] = useState<BrandFeatureStatus | 'all'>('all');
  const [query, setQuery] = useState('');
  const [open, setOpen] = useState<number | null>(null);
  const [newName, setNewName] = useState('');
  const [catalogueNote, setCatalogueNote] = useState<string | null>(null);

  const update = (index: number, patch: Partial<BrandFeature>) =>
    onChange(features.map((f, i) => (i === index ? { ...f, ...patch } : f)));
  const remove = (index: number) => {
    onChange(features.filter((_, i) => i !== index));
    setOpen(null);
  };
  const duplicate = features.some((f) => f.name.trim().toLowerCase() === newName.trim().toLowerCase());

  function add(e?: FormEvent) {
    e?.preventDefault();
    const name = newName.trim();
    if (!name || duplicate) return;
    onChange([...features, { name, status: 'coming-soon', note: null, keywords: null }]);
    setNewName('');
    setFilter('all');
    setQuery('');
    setOpen(features.length);
  }

  async function addFromCatalogue() {
    setCatalogueNote(null);
    try {
      const { features: suggested } = await getCatalogueFeatures();
      const have = new Set(features.map((f) => f.name.toLowerCase()));
      const missing = suggested.filter((f) => !have.has(f.name.toLowerCase()));
      if (missing.length) onChange([...features, ...missing]);
      setCatalogueNote(
        missing.length
          ? `Added ${missing.length} from the help catalogue. Save to keep them.`
          : 'Everything in the help catalogue is already listed.',
      );
    } catch (err) {
      setCatalogueNote(errorMessage(err));
    }
  }

  const q = query.trim().toLowerCase();
  const shown = features
    .map((f, i) => ({ f, i }))
    .filter(
      ({ f }) =>
        (filter === 'all' || f.status === filter) && (!q || `${f.name} ${f.note ?? ''}`.toLowerCase().includes(q)),
    );

  return (
    <section className="card brand-card" aria-labelledby="brand-features">
      <div className="brand-card-head">
        <div>
          <h3 id="brand-features" className="st-card-title">
            Features
          </h3>
          <p className="muted small">
            What Kavanii does today, what’s coming and what it doesn’t do. Mark anything not yet released as coming
            soon.
          </p>
        </div>
        {!disabled && (
          <button type="button" className="secondary" onClick={addFromCatalogue}>
            Add missing from help catalogue
          </button>
        )}
      </div>
      {catalogueNote && (
        <p className="muted small" role="status">
          {catalogueNote}
        </p>
      )}
      <div className="brand-toolbar">
        <div className="brand-filter" role="group" aria-label="Show">
          {(['all', ...statuses] as const).map((s) => (
            <button key={s} type="button" aria-pressed={filter === s} onClick={() => setFilter(s)}>
              {s === 'all' ? 'All' : statusLabels[s]}{' '}
              <span className="brand-count">
                {s === 'all' ? features.length : features.filter((f) => f.status === s).length}
              </span>
            </button>
          ))}
        </div>
        <label className="brand-search">
          <Icon name="search" size={16} />
          <span className="visually-hidden">Search features</span>
          <input type="search" placeholder="Search features" value={query} onChange={(e) => setQuery(e.target.value)} />
        </label>
      </div>

      {shown.length === 0 ? (
        <p className="muted brand-empty">{features.length ? 'No features match.' : 'No features listed yet.'}</p>
      ) : (
        <ul className="brand-features">
          {shown.map(({ f, i }) => (
            <li key={i} className={`brand-feature ${f.status}${open === i ? ' open' : ''}`}>
              <div className="brand-feature-row">
                <button
                  type="button"
                  className="brand-feature-name"
                  aria-expanded={open === i}
                  onClick={() => setOpen(open === i ? null : i)}
                >
                  <Icon name="edit" size={14} />
                  <span>
                    <strong>{f.name}</strong>
                    {f.note && <span className="muted small brand-note">{f.note}</span>}
                  </span>
                </button>
                <div className="brand-status" role="radiogroup" aria-label={`${f.name}: status`}>
                  {statuses.map((s) => (
                    <button
                      key={s}
                      type="button"
                      role="radio"
                      aria-checked={f.status === s}
                      className={s}
                      disabled={disabled}
                      title={statusHelp[s]}
                      onClick={() => update(i, { status: s })}
                    >
                      {statusLabels[s]}
                    </button>
                  ))}
                </div>
              </div>
              {open === i && (
                <div className="brand-feature-edit">
                  <div className="field">
                    <label htmlFor={`bf-name-${i}`}>Name</label>
                    <input
                      id={`bf-name-${i}`}
                      value={f.name}
                      maxLength={100}
                      disabled={disabled}
                      onChange={(e) => update(i, { name: e.target.value })}
                    />
                  </div>
                  <div className="field">
                    <label htmlFor={`bf-note-${i}`}>Note for the AI</label>
                    <input
                      id={`bf-note-${i}`}
                      value={f.note ?? ''}
                      maxLength={300}
                      disabled={disabled}
                      onChange={(e) => update(i, { note: e.target.value || null })}
                    />
                  </div>
                  <div className="field brand-wide">
                    <label htmlFor={`bf-kw-${i}`}>Words that mean this feature</label>
                    <input
                      id={`bf-kw-${i}`}
                      value={f.keywords ?? ''}
                      maxLength={300}
                      disabled={disabled}
                      placeholder={f.name}
                      aria-describedby={`bf-kw-${i}-help`}
                      onChange={(e) => update(i, { keywords: e.target.value || null })}
                    />
                    <span id={`bf-kw-${i}-help`} className="muted small">
                      Comma-separated phrases the checks look for in drafts. A word can be the start of a word:
                      “prescri” finds prescribe and prescription. Empty means the name.
                    </span>
                  </div>
                  <p className="muted small brand-wide">{statusHelp[f.status]}</p>
                  {!disabled && (
                    <button type="button" className="secondary brand-remove" onClick={() => remove(i)}>
                      <Icon name="x" size={14} /> Remove feature
                    </button>
                  )}
                </div>
              )}
            </li>
          ))}
        </ul>
      )}

      {!disabled && (
        <div className="brand-add">
          <label htmlFor="brand-new-feature" className="visually-hidden">
            New feature name
          </label>
          <input
            id="brand-new-feature"
            placeholder="Add a feature, e.g. Patient app"
            value={newName}
            maxLength={100}
            onChange={(e) => setNewName(e.target.value)}
            onKeyDown={(e) => {
              if (e.key === 'Enter') add(e);
            }}
          />
          <button type="button" className="secondary" disabled={!newName.trim() || duplicate} onClick={() => add()}>
            Add
          </button>
          {duplicate && newName.trim() && <span className="muted small">Already listed.</span>}
        </div>
      )}
    </section>
  );
}

const sample = 'Kavanii writes prescriptions in seconds and is the best practice software in Australia.';

function TryDraft({ dirty }: { dirty: boolean }) {
  const [text, setText] = useState('');
  const [checks, setChecks] = useState<BrandCheck[] | null>(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  async function run() {
    setBusy(true);
    setError(null);
    try {
      setChecks((await checkBrandText(text)).checks);
    } catch (err) {
      setError(errorMessage(err));
    } finally {
      setBusy(false);
    }
  }

  return (
    <section className="card brand-card" aria-labelledby="brand-try">
      <h3 id="brand-try" className="st-card-title">
        Try a draft
      </h3>
      <p className="muted small">
        Paste copy to see what the checks would stop.{' '}
        {!text && (
          <button type="button" className="link-button" onClick={() => setText(sample)}>
            Use an example
          </button>
        )}
        {dirty && ' Checks use the saved profile, so save your changes first.'}
      </p>
      <div className="field">
        <label htmlFor="brand-try-text" className="visually-hidden">
          Draft text
        </label>
        <textarea
          id="brand-try-text"
          rows={3}
          value={text}
          onChange={(e) => {
            setText(e.target.value);
            setChecks(null);
          }}
        />
      </div>
      <div className="brand-try-actions">
        <button type="button" className="secondary" disabled={busy || !text.trim()} onClick={run}>
          {busy ? 'Checking…' : 'Check it'}
        </button>
      </div>
      <ErrorText error={error} />
      {checks &&
        (checks.length === 0 ? (
          <p className="brand-result ok" role="status">
            <Icon name="check" size={16} /> Nothing to fix.
          </p>
        ) : (
          <ul className="brand-results" role="status">
            {checks.map((c, i) => (
              <li key={i} className={c.level}>
                <Icon name="alert" size={16} />
                <span>{c.message}</span>
              </li>
            ))}
          </ul>
        ))}
    </section>
  );
}
