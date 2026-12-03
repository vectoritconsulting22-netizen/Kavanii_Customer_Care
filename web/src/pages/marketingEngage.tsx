// Engage: the audience (consent per channel), nurture sequences, email and SMS sends to a tag, and Google reviews.
import { useEffect, useState, type FormEvent, type ReactNode } from 'react';
import { errorMessage, formatDate, formatDay } from '../api';
import {
  checkReviewText,
  checkSms,
  createSequence,
  createSubscriber,
  draftReviewReply,
  engageOverview,
  getMessages,
  getReviews,
  getSequences,
  getSubscriber,
  getSubscribers,
  importSubscribers,
  isGuid,
  previewReviewRequest,
  previewSend,
  refreshReviews,
  runEngage,
  send,
  sendReviewRequest,
  sequenceAction,
  setSubscriberConsent,
  updateSubscriber,
  type Channel,
  type EngageOverview,
  type GoogleReview,
  type ImportResult,
  type SendInput,
  type SendPreview,
  type Sequence,
  type SmsComposition,
  type SubscriberDetail,
  trialStates,
} from './marketingEngageApi';
import { getContent, getContentDetail, leadStatusLabels, leadStatuses, type ContentSummary } from './marketingApi';
import { blank, ConfirmButton, EmptyState, ErrorText, Icon, Skeleton, useDebounced, useLoad } from './marketingShared';
import './marketingEngage.css';

const subTabs = [
  { id: 'audience', label: 'Audience' },
  { id: 'sequences', label: 'Sequences' },
  { id: 'send', label: 'Send email' },
  { id: 'sms', label: 'SMS' },
  { id: 'reviews', label: 'Reviews' },
] as const;
type SubTab = (typeof subTabs)[number]['id'];

export function EngageTab({ manage, sub, id }: { manage: boolean; sub?: string; id?: string }) {
  const tab: SubTab = subTabs.some((t) => t.id === sub) ? (sub as SubTab) : 'audience';
  const overview = useLoad(engageOverview, []);
  return (
    <section aria-labelledby="eng-title">
      <div className="gx-section-head">
        <div>
          <h2 id="eng-title">Engage</h2>
          <p>
            Email, SMS and review requests to people who agreed to hear from us. Every message checks consent first.
          </p>
        </div>
      </div>
      <nav aria-label="Engage" className="eng-subtabs">
        {subTabs.map((t) => (
          <a key={t.id} href={`#/marketing/engage/${t.id}`} aria-current={tab === t.id ? 'page' : undefined}>
            {t.label}
          </a>
        ))}
      </nav>
      <ErrorText error={overview.error} />
      {overview.data && <ProviderNotes overview={overview.data} tab={tab} />}
      {tab === 'audience' && (
        <AudienceView manage={manage} id={id} overview={overview.data} onChange={overview.reload} />
      )}
      {tab === 'sequences' && <SequencesView manage={manage} overview={overview.data} />}
      {tab === 'send' && <SendView manage={manage} channel="email" overview={overview.data} />}
      {tab === 'sms' && <SendView manage={manage} channel="sms" overview={overview.data} />}
      {tab === 'reviews' && <ReviewsView manage={manage} overview={overview.data} />}
    </section>
  );
}

/** Says plainly when nothing is delivered (no provider) or what's missing for email. */
function ProviderNotes({ overview, tab }: { overview: EngageOverview; tab: SubTab }) {
  if (tab === 'audience') return null;
  const sms = tab === 'sms';
  if (sms)
    return (
      <p className={`notice${overview.sms.real ? ' ok' : ''}`} role="status">
        {overview.sms.message}
      </p>
    );
  if (!overview.email.ready)
    return (
      <div className="notice warn" role="status">
        <strong>Email isn't ready to go out.</strong> {overview.email.message}
      </div>
    );
  return (
    <p className={`notice${overview.email.real ? ' ok' : ''}`} role="status">
      {overview.email.message}
    </p>
  );
}

function TagPicker({
  id,
  value,
  onChange,
  overview,
  label = 'Tag',
}: {
  id: string;
  value: string;
  onChange: (v: string) => void;
  overview: EngageOverview | null;
  label?: string;
}) {
  return (
    <div className="field">
      <label htmlFor={id}>{label}</label>
      <input
        id={id}
        list={`${id}-list`}
        required
        value={value}
        onChange={(e) => onChange(e.target.value)}
        autoComplete="off"
      />
      <datalist id={`${id}-list`}>
        {overview?.tags.map((t) => (
          <option key={t.tag} value={t.tag}>
            {t.count} people
          </option>
        ))}
      </datalist>
    </div>
  );
}

function ConsentBadge({ given, unsubscribed, label }: { given: boolean; unsubscribed: boolean; label: string }) {
  if (unsubscribed) return <span className="badge bad">{label}: unsubscribed</span>;
  return <span className={`badge ${given ? 'ok' : 'neutral'}`}>{`${label}: ${given ? 'yes' : 'no'}`}</span>;
}

// ---------- Audience ----------

function AudienceView({
  manage,
  id,
  overview,
  onChange,
}: {
  manage: boolean;
  id?: string;
  overview: EngageOverview | null;
  onChange: () => void;
}) {
  const [q, setQ] = useState('');
  const [tag, setTag] = useState('');
  const [consent, setConsent] = useState('');
  const [panel, setPanel] = useState<'none' | 'add' | 'import'>('none');
  const search = useDebounced(q);
  const list = useLoad(() => getSubscribers({ q: search, tag, consent }), [search, tag, consent]);

  if (id) return <SubscriberView id={id} manage={manage} />;
  const reload = () => {
    list.reload();
    onChange();
  };

  return (
    <div className="eng-stack">
      {overview && (
        <ul className="eng-stats" aria-label="Audience">
          <Stat label="People" value={overview.subscribers} />
          <Stat label="Agreed to email" value={overview.emailConsent} />
          <Stat label="Agreed to SMS" value={overview.smsConsent} />
          <Stat label="Unsubscribed (never contacted again)" value={overview.unsubscribed} />
        </ul>
      )}
      <div className="gx-toolbar">
        <span className="gx-field gx-search">
          <label htmlFor="eng-q" className="visually-hidden">
            Search people
          </label>
          <input
            id="eng-q"
            type="search"
            placeholder="Search name, practice, email or mobile"
            value={q}
            onChange={(e) => setQ(e.target.value)}
          />
        </span>
        <span className="gx-field">
          <label htmlFor="eng-tag">Tag</label>
          <select id="eng-tag" value={tag} onChange={(e) => setTag(e.target.value)}>
            <option value="">Any tag</option>
            {overview?.tags.map((t) => (
              <option key={t.tag} value={t.tag}>
                {t.tag} ({t.count})
              </option>
            ))}
          </select>
        </span>
        <span className="gx-field">
          <label htmlFor="eng-consent">Consent</label>
          <select id="eng-consent" value={consent} onChange={(e) => setConsent(e.target.value)}>
            <option value="">Anyone</option>
            <option value="email">Agreed to email</option>
            <option value="sms">Agreed to SMS</option>
            <option value="none">No consent</option>
          </select>
        </span>
        {manage && (
          <span className="gx-toolbar-end row">
            <button
              type="button"
              className="secondary"
              aria-expanded={panel === 'import'}
              onClick={() => setPanel(panel === 'import' ? 'none' : 'import')}
            >
              Import CSV
            </button>
            <button
              type="button"
              className="primary"
              aria-expanded={panel === 'add'}
              onClick={() => setPanel(panel === 'add' ? 'none' : 'add')}
            >
              Add a person
            </button>
          </span>
        )}
      </div>
      {panel === 'add' && (
        <AddSubscriber
          onDone={(d) => {
            setPanel('none');
            reload();
            window.location.hash = `#/marketing/engage/audience/${d.subscriber.id}`;
          }}
        />
      )}
      {panel === 'import' && <ImportSubscribers onDone={reload} />}
      <ErrorText error={list.error} />
      {!list.data && !list.error && <Skeleton rows={5} variant="table" label="Loading people…" />}
      {list.data?.items.length === 0 && (
        <EmptyState
          icon="users"
          title={q || tag || consent ? 'Nobody matches' : 'Nobody on the list yet'}
          text={
            q || tag || consent
              ? 'Try a different search or filter.'
              : 'Add people who agreed to hear from Kavanii, or import a CSV from an event or sign-up form.'
          }
          action={
            manage &&
            !(q || tag || consent) && (
              <button type="button" className="primary" onClick={() => setPanel('import')}>
                Import a CSV
              </button>
            )
          }
        />
      )}
      {list.data && list.data.items.length > 0 && (
        <>
          <p className="muted small">
            {list.data.total === list.data.items.length
              ? `${list.data.total} people`
              : `Showing ${list.data.items.length} of ${list.data.total} people`}
          </p>
          <table className="responsive card">
            <thead>
              <tr>
                <th scope="col">Person</th>
                <th scope="col">Email</th>
                <th scope="col">Mobile</th>
                <th scope="col">Consent</th>
                <th scope="col">Tags</th>
              </tr>
            </thead>
            <tbody>
              {list.data.items.map((s) => (
                <tr key={s.id}>
                  <td data-label="Person">
                    <a href={`#/marketing/engage/audience/${s.id}`}>{s.name || s.email || s.mobile}</a>
                    {s.practiceName && <div className="muted small">{s.practiceName}</div>}
                  </td>
                  <td data-label="Email" className="break">
                    {blank(s.email)}
                  </td>
                  <td data-label="Mobile">{blank(s.mobile)}</td>
                  <td data-label="Consent">
                    <span className="eng-badges">
                      {s.email && (
                        <ConsentBadge label="Email" given={s.emailConsent.given} unsubscribed={s.emailUnsubscribed} />
                      )}
                      {s.mobile && (
                        <ConsentBadge label="SMS" given={s.smsConsent.given} unsubscribed={s.smsUnsubscribed} />
                      )}
                    </span>
                  </td>
                  <td data-label="Tags">
                    <Tags tags={s.tags} />
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </>
      )}
    </div>
  );
}

function Stat({ label, value, note }: { label: string; value: ReactNode; note?: ReactNode }) {
  return (
    <li className="eng-stat">
      <strong>{value}</strong>
      <span>{label}</span>
      {note && <span className="muted small">{note}</span>}
    </li>
  );
}

function Tags({ tags }: { tags: string[] }) {
  if (tags.length === 0) return <span className="muted">None</span>;
  return (
    <span className="eng-tags">
      {tags.map((t) => (
        <span key={t} className="eng-tag">
          {t}
        </span>
      ))}
    </span>
  );
}

function AddSubscriber({ onDone }: { onDone: (d: SubscriberDetail) => void }) {
  const [form, setForm] = useState({ name: '', practiceName: '', email: '', mobile: '', tags: '' });
  const [emailOk, setEmailOk] = useState(false);
  const [smsOk, setSmsOk] = useState(false);
  const [source, setSource] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const set = (k: keyof typeof form) => (e: { target: { value: string } }) => setForm({ ...form, [k]: e.target.value });

  async function submit(e: FormEvent) {
    e.preventDefault();
    setBusy(true);
    setError(null);
    try {
      onDone(
        await createSubscriber({
          ...form,
          emailConsent: emailOk ? { given: true, source } : undefined,
          smsConsent: smsOk ? { given: true, source } : undefined,
        }),
      );
    } catch (err) {
      setError(errorMessage(err));
      setBusy(false);
    }
  }

  return (
    <form className="card grid-form" onSubmit={submit} aria-label="Add a person">
      <div className="field">
        <label htmlFor="as-name">Name</label>
        <input id="as-name" maxLength={200} value={form.name} onChange={set('name')} />
      </div>
      <div className="field">
        <label htmlFor="as-practice">Practice</label>
        <input id="as-practice" maxLength={300} value={form.practiceName} onChange={set('practiceName')} />
      </div>
      <div className="field">
        <label htmlFor="as-email">Business email</label>
        <input id="as-email" type="email" maxLength={254} value={form.email} onChange={set('email')} />
      </div>
      <div className="field">
        <label htmlFor="as-mobile">Mobile (Australian)</label>
        <input
          id="as-mobile"
          inputMode="tel"
          placeholder="04xx xxx xxx"
          maxLength={40}
          value={form.mobile}
          onChange={set('mobile')}
        />
      </div>
      <div className="field">
        <label htmlFor="as-tags">Tags</label>
        <input id="as-tags" placeholder="expo-2026, physio" maxLength={500} value={form.tags} onChange={set('tags')} />
      </div>
      <fieldset className="eng-consent">
        <legend>What did they agree to?</legend>
        <label>
          <input type="checkbox" checked={emailOk} onChange={(e) => setEmailOk(e.target.checked)} /> Marketing emails
        </label>
        <label>
          <input type="checkbox" checked={smsOk} onChange={(e) => setSmsOk(e.target.checked)} /> Marketing SMS
        </label>
        {(emailOk || smsOk) && (
          <div className="field">
            <label htmlFor="as-source">How did they agree?</label>
            <input
              id="as-source"
              required
              maxLength={200}
              placeholder="For example: ticked the box on the website demo form"
              value={source}
              onChange={(e) => setSource(e.target.value)}
            />
          </div>
        )}
        <p className="muted small">
          Only record consent they actually gave. People who unsubscribed can't be added back by staff.
        </p>
      </fieldset>
      <ErrorText error={error} />
      <div className="row">
        <button type="submit" className="primary" disabled={busy}>
          {busy ? 'Adding…' : 'Add person'}
        </button>
      </div>
    </form>
  );
}

function ImportSubscribers({ onDone }: { onDone: () => void }) {
  const [csv, setCsv] = useState('');
  const [fileName, setFileName] = useState('');
  const [email, setEmail] = useState(true);
  const [sms, setSms] = useState(false);
  const [confirm, setConfirm] = useState(false);
  const [source, setSource] = useState('');
  const [tags, setTags] = useState('');
  const [preview, setPreview] = useState<ImportResult | null>(null);
  const [done, setDone] = useState<ImportResult | null>(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const channels = [email && 'email', sms && 'sms'].filter(Boolean).join(',');

  async function run(dryRun: boolean) {
    setBusy(true);
    setError(null);
    try {
      const r = await importSubscribers(csv, {
        channels,
        confirmConsent: confirm,
        consentSource: source,
        tags,
        dryRun,
      });
      if (dryRun) setPreview(r);
      else {
        setDone(r);
        setPreview(null);
        onDone();
      }
    } catch (err) {
      setError(errorMessage(err));
    } finally {
      setBusy(false);
    }
  }

  return (
    <form
      className="card grid-form"
      aria-label="Import people from a CSV"
      onSubmit={(e) => {
        e.preventDefault();
        void run(false);
      }}
    >
      <p className="muted small">
        A CSV with a header row: <code>email</code> and/or <code>mobile</code>, and optionally <code>name</code> (or
        first name and last name), <code>practice</code>, <code>tags</code> and <code>consent date</code>. Up to 2 MB.
      </p>
      <div className="field">
        <label htmlFor="im-file">CSV file</label>
        <input
          id="im-file"
          type="file"
          accept=".csv,text/csv"
          onChange={async (e) => {
            const file = e.target.files?.[0];
            setPreview(null);
            setDone(null);
            if (!file) return;
            setFileName(file.name);
            setCsv(await file.text());
          }}
        />
      </div>
      <fieldset className="eng-consent">
        <legend>They agreed to</legend>
        <label>
          <input type="checkbox" checked={email} onChange={(e) => setEmail(e.target.checked)} /> Marketing emails
        </label>
        <label>
          <input type="checkbox" checked={sms} onChange={(e) => setSms(e.target.checked)} /> Marketing SMS
        </label>
      </fieldset>
      <div className="field">
        <label htmlFor="im-source">How did they agree?</label>
        <input
          id="im-source"
          maxLength={150}
          placeholder="For example: signed up at our stand, Physio Expo 2026"
          value={source}
          onChange={(e) => setSource(e.target.value)}
        />
      </div>
      <div className="field">
        <label htmlFor="im-tags">Add tags to everyone</label>
        <input
          id="im-tags"
          maxLength={300}
          placeholder="expo-2026"
          value={tags}
          onChange={(e) => setTags(e.target.value)}
        />
      </div>
      <label className="eng-confirm">
        <input type="checkbox" checked={confirm} onChange={(e) => setConfirm(e.target.checked)} /> I confirm everyone in
        this file agreed to hear from Kavanii on the channels ticked, and I've said how above.
      </label>
      {preview && (
        <p className="notice" role="status">
          Check: {preview.added} new, {preview.updated} already on the list, {preview.skippedCount} skipped.
        </p>
      )}
      {done && (
        <p className="notice ok" role="status">
          Imported: {done.added} added, {done.updated} updated, {done.skippedCount} skipped.
        </p>
      )}
      {(preview ?? done)?.skipped.length ? (
        <details>
          <summary>Skipped rows</summary>
          <ul className="small">
            {(preview ?? done)!.skipped.map((s) => (
              <li key={s.line}>
                Line {s.line}: {s.reason}
              </li>
            ))}
          </ul>
        </details>
      ) : null}
      <ErrorText error={error} />
      <div className="row">
        <button type="button" className="secondary" disabled={busy || !csv || !channels} onClick={() => void run(true)}>
          Check the file{fileName ? ` (${fileName})` : ''}
        </button>
        <button type="submit" className="primary" disabled={busy || !csv || !channels || !confirm || !source.trim()}>
          {busy ? 'Importing…' : 'Import'}
        </button>
      </div>
    </form>
  );
}

function SubscriberView({ id, manage }: { id: string; manage: boolean }) {
  const { data, setData, error } = useLoad(() => getSubscriber(id), [id]);
  const [busy, setBusy] = useState(false);
  const [actionError, setActionError] = useState<string | null>(null);
  const [recording, setRecording] = useState<Channel | null>(null);
  const [source, setSource] = useState('');
  const [tags, setTags] = useState<string | null>(null);

  async function act(work: () => Promise<SubscriberDetail>) {
    setBusy(true);
    setActionError(null);
    try {
      setData(await work());
      setRecording(null);
      setTags(null);
    } catch (e) {
      setActionError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  if (error) return <ErrorText error={error} />;
  if (!data) return <Skeleton rows={4} label="Loading…" />;
  const s = data.subscriber;
  const channels: {
    channel: Channel;
    label: string;
    address: string | null;
    consent: typeof s.emailConsent;
    off: boolean;
  }[] = [
    { channel: 'email', label: 'Email', address: s.email, consent: s.emailConsent, off: s.emailUnsubscribed },
    { channel: 'sms', label: 'SMS', address: s.mobile, consent: s.smsConsent, off: s.smsUnsubscribed },
  ];

  return (
    <div className="eng-stack">
      <a className="gx-back" href="#/marketing/engage/audience">
        <Icon name="back" size={16} /> Everyone
      </a>
      <div className="gx-section-head">
        <div>
          <h3 className="eng-h3">{s.name || s.email || s.mobile}</h3>
          <p>
            {[s.practiceName, `added ${formatDay(s.createdUtc)} (${s.source})`].filter(Boolean).join(' · ')}
          </p>
        </div>
      </div>
      <ErrorText error={actionError} />
      <div className="eng-grid">
        {channels.map((c) => (
          <div key={c.channel} className="card eng-card">
            <h4>
              {c.label} <ConsentBadge label="Consent" given={c.consent.given} unsubscribed={c.off} />
            </h4>
            <p className="break">{blank(c.address, c.channel === 'sms' ? 'No mobile' : 'No email')}</p>
            {c.consent.given && (
              <p className="muted small">
                Agreed {formatDay(c.consent.givenUtc)}: {c.consent.source}
              </p>
            )}
            {c.off && <p className="muted small">They unsubscribed. Only they can sign up again.</p>}
            {manage && c.address && !c.off && c.consent.given && (
              <ConfirmButton
                disabled={busy}
                label="Withdraw consent"
                question={`Stop ${c.label.toLowerCase()} marketing to ${c.address} for good? It counts as unsubscribing.`}
                confirmLabel="Yes, stop"
                tone="bad"
                onConfirm={() => void act(() => setSubscriberConsent(id, c.channel, false))}
              />
            )}
            {manage && c.address && !c.off && !c.consent.given && recording !== c.channel && (
              <button type="button" className="secondary" onClick={() => setRecording(c.channel)}>
                Record consent
              </button>
            )}
            {recording === c.channel && (
              <form
                className="eng-inline-form"
                onSubmit={(e) => {
                  e.preventDefault();
                  void act(() => setSubscriberConsent(id, c.channel, true, source));
                }}
              >
                <label htmlFor={`rc-${c.channel}`}>How did they agree?</label>
                <input
                  id={`rc-${c.channel}`}
                  required
                  maxLength={200}
                  value={source}
                  onChange={(e) => setSource(e.target.value)}
                />
                <span className="row">
                  <button type="submit" className="primary" disabled={busy}>
                    Save
                  </button>
                  <button type="button" className="secondary" onClick={() => setRecording(null)}>
                    Cancel
                  </button>
                </span>
              </form>
            )}
          </div>
        ))}
        <div className="card eng-card">
          <h4>Tags</h4>
          {tags === null ? (
            <>
              <Tags tags={s.tags} />
              {manage && (
                <p>
                  <button type="button" className="secondary" onClick={() => setTags(s.tags.join(', '))}>
                    Change tags
                  </button>
                </p>
              )}
            </>
          ) : (
            <form
              className="eng-inline-form"
              onSubmit={(e) => {
                e.preventDefault();
                void act(() => updateSubscriber(id, { name: s.name ?? '', practiceName: s.practiceName ?? '', tags }));
              }}
            >
              <label htmlFor="sv-tags">Tags, separated by commas</label>
              <input id="sv-tags" value={tags} maxLength={500} onChange={(e) => setTags(e.target.value)} />
              <span className="row">
                <button type="submit" className="primary" disabled={busy}>
                  Save
                </button>
                <button type="button" className="secondary" onClick={() => setTags(null)}>
                  Cancel
                </button>
              </span>
            </form>
          )}
        </div>
        {data.lead && (
          <div className="card eng-card">
            <h4>Lead</h4>
            <p>
              <a href={`#/marketing/leads/${data.lead.id}`}>{data.lead.practiceName}</a> · score {data.lead.score}
            </p>
            {data.lead.nextAction && (
              <p className="notice small">
                Next: {data.lead.nextAction} (by {formatDay(data.lead.nextActionDueUtc)})
              </p>
            )}
          </div>
        )}
      </div>
      <h4 className="eng-h4">Messages</h4>
      {data.messages.length === 0 ? (
        <p className="muted">Nothing sent yet.</p>
      ) : (
        <table className="responsive card">
          <thead>
            <tr>
              <th scope="col">Sent</th>
              <th scope="col">What</th>
              <th scope="col">Outcome</th>
              <th scope="col">Engagement</th>
            </tr>
          </thead>
          <tbody>
            {data.messages.map((m) => (
              <tr key={m.id}>
                <td data-label="Sent" className="small">
                  {formatDate(m.createdUtc)}
                </td>
                <td data-label="What">
                  {m.channel === 'sms' ? 'SMS' : 'Email'}: {blank(m.title)}
                  <div className="muted small">{kindLabel(m.kind)}</div>
                </td>
                <td data-label="Outcome">
                  <StatusBadge status={m.status} />
                </td>
                <td data-label="Engagement" className="small">
                  {m.channel === 'email' ? `${m.firstOpenUtc ? 'Opened' : 'Not opened'} · ${m.clicks} clicks` : '—'}
                </td>
              </tr>
            ))}
          </tbody>
        </table>
      )}
      {data.sequences.length > 0 && (
        <>
          <h4 className="eng-h4">Sequences</h4>
          <ul className="eng-list">
            {data.sequences.map((q) => (
              <li key={q.sequenceId}>
                {q.name} · {q.status}
                {q.stopReason && ` (${q.stopReason})`}
                {q.status === 'active' && ` · step ${q.nextPosition} due ${formatDate(q.nextDueUtc)}`}
              </li>
            ))}
          </ul>
        </>
      )}
      <details>
        <summary>Consent history</summary>
        <ul className="eng-list small">
          {data.consentHistory.map((h, i) => (
            <li key={i}>
              {formatDate(h.recordedUtc)}: {h.channel === 'sms' ? 'SMS' : 'email'} {h.given ? 'given' : 'withdrawn'}{' '}
              ({h.source}), recorded by {h.recordedBy}
            </li>
          ))}
        </ul>
      </details>
    </div>
  );
}

function joins(s: Sequence) {
  const stage = s.enrolLeadStatus
    ? (leadStatusLabels[s.enrolLeadStatus as keyof typeof leadStatusLabels] ?? s.enrolLeadStatus)
    : null;
  return [
    s.enrolTag && `tag “${s.enrolTag}”`,
    stage && `leads at ${stage}`,
    s.enrolTrialState && `practices at ${(s.enrolTrialStateLabel ?? s.enrolTrialState).toLowerCase()}`,
  ]
    .filter(Boolean)
    .join(' and ');
}

function stepWhen(position: number, delayDays: number) {
  if (position > 1) return `+${delayDays} days`;
  return delayDays === 0 ? 'Straight away' : `Day ${delayDays}`;
}

function kindLabel(kind: string) {
  return kind === 'sequence' ? 'Sequence step' : kind === 'review-request' ? 'Review request' : 'One-off send';
}

function StatusBadge({ status }: { status: string }) {
  const tone = status === 'sent' ? 'ok' : status === 'simulated' ? 'info' : status === 'failed' ? 'bad' : 'neutral';
  const label = status === 'simulated' ? 'Simulated (not delivered)' : status.charAt(0).toUpperCase() + status.slice(1);
  return <span className={`badge ${tone}`}>{label}</span>;
}

// ---------- Content pickers ----------

function useApprovedContent(type: 'email' | 'sms') {
  return useLoad(async () => {
    const [approved, published] = await Promise.all([getContent('approved'), getContent('published')]);
    return [...approved.items, ...published.items].filter((c) => c.type === type);
  }, [type]);
}

function ContentPicker({
  id,
  items,
  value,
  onChange,
  label,
}: {
  id: string;
  items: ContentSummary[] | null;
  value: string;
  onChange: (v: string) => void;
  label: string;
}) {
  return (
    <div className="field">
      <label htmlFor={id}>{label}</label>
      <select id={id} required value={value} onChange={(e) => onChange(e.target.value)}>
        <option value="">
          {items === null ? 'Loading…' : items.length === 0 ? 'No approved content yet' : 'Choose…'}
        </option>
        {items?.map((c) => (
          <option key={c.id} value={c.id}>
            {c.title}
          </option>
        ))}
      </select>
    </div>
  );
}

function CampaignField({ value, onChange }: { value: string; onChange: (v: string) => void }) {
  const bad = value.trim() !== '' && !isGuid(value);
  return (
    <div className="field">
      <label htmlFor="eng-campaign">Campaign id (optional)</label>
      <input
        id="eng-campaign"
        value={value}
        aria-invalid={bad || undefined}
        aria-describedby="eng-campaign-help"
        onChange={(e) => onChange(e.target.value)}
      />
      <span id="eng-campaign-help" className="muted small">
        {bad
          ? "That isn't a campaign id."
          : 'Counts this towards a campaign’s results. It must be approved and not paused.'}
      </span>
    </div>
  );
}

// ---------- Sequences ----------

function SequencesView({ manage, overview }: { manage: boolean; overview: EngageOverview | null }) {
  const list = useLoad(() => getSequences().then((r) => r.items), []);
  const [adding, setAdding] = useState(false);
  const [busy, setBusy] = useState(false);
  const [note, setNote] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);

  async function act(work: () => Promise<unknown>, done?: (r: unknown) => void) {
    setBusy(true);
    setError(null);
    try {
      const r = await work();
      done?.(r);
      list.reload();
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  return (
    <div className="eng-stack">
      <div className="gx-section-head">
        <p>
          Approved emails sent a number of days apart. People join by tag or lead stage, get each step once, and leave
          when they unsubscribe, lose consent or become a customer. Sent every 15 minutes.
        </p>
        {manage && (
          <div className="row">
            <button
              type="button"
              className="secondary"
              disabled={busy}
              onClick={() =>
                void act(runEngage, (r) => {
                  const x = r as Awaited<ReturnType<typeof runEngage>>;
                  setNote(`Done: ${x.enrolled} joined, ${x.sent} sent, ${x.stopped} stopped, ${x.completed} finished.`);
                })
              }
            >
              Run now
            </button>
            <button type="button" className="primary" aria-expanded={adding} onClick={() => setAdding(!adding)}>
              New sequence
            </button>
          </div>
        )}
      </div>
      {note && (
        <p className="notice" role="status">
          {note}
        </p>
      )}
      <ErrorText error={error ?? list.error} />
      {adding && (
        <NewSequence
          overview={overview}
          onDone={() => {
            setAdding(false);
            list.reload();
          }}
        />
      )}
      {!list.data && !list.error && <Skeleton rows={3} variant="cards" label="Loading sequences…" />}
      {list.data?.length === 0 && !adding && (
        <EmptyState
          icon="clock"
          title="No sequences yet"
          text={
            'Write and approve a few emails under Content, then chain them here, for example a welcome series ' +
            'for new expo sign-ups.'
          }
          action={
            manage && (
              <button type="button" className="primary" onClick={() => setAdding(true)}>
                New sequence
              </button>
            )
          }
        />
      )}
      {list.data?.map((s) => (
        <SequenceCard key={s.id} s={s} manage={manage} busy={busy} act={act} />
      ))}
    </div>
  );
}

function SequenceCard({
  s,
  manage,
  busy,
  act,
}: {
  s: Sequence;
  manage: boolean;
  busy: boolean;
  act: (work: () => Promise<unknown>) => Promise<void>;
}) {
  const tone = s.status === 'active' ? 'ok' : s.status === 'paused' ? 'warn' : 'neutral';
  return (
    <article className="card eng-card" aria-labelledby={`seq-${s.id}`}>
      <div className="gx-section-head">
        <div>
          <h3 id={`seq-${s.id}`} className="eng-h3">
            {s.name} <span className={`badge ${tone}`}>{s.status.charAt(0).toUpperCase() + s.status.slice(1)}</span>
          </h3>
          <p className="small">
            Joins:{' '}
            {joins(s)}
            {s.campaignName && ` · campaign ${s.campaignName}`} · {s.enrolled.active} in progress,{' '}
            {s.enrolled.completed} finished, {s.enrolled.stopped} stopped
          </p>
        </div>
        {manage && (
          <div className="row">
            {s.status !== 'active' ? (
              <button
                type="button"
                className="primary"
                disabled={busy}
                onClick={() => void act(() => sequenceAction(s.id, 'activate'))}
              >
                {s.status === 'paused' ? 'Resume' : 'Start'}
              </button>
            ) : (
              <button
                type="button"
                className="secondary"
                disabled={busy}
                onClick={() => void act(() => sequenceAction(s.id, 'pause'))}
              >
                Pause
              </button>
            )}
          </div>
        )}
      </div>
      <ol className="eng-steps">
        {s.steps.map((st) => (
          <li key={st.id}>
            <span className="eng-step-when">{stepWhen(st.position, st.delayDays)}</span>
            <span>
              {blank(st.contentTitle, 'Missing content')}{' '}
              {!st.ready && <span className="badge warn">Needs approval</span>}
            </span>
            <span className="muted small">
              {st.sent} sent · {st.opened} opened · {st.clicked} clicked
            </span>
          </li>
        ))}
      </ol>
    </article>
  );
}

function NewSequence({ overview, onDone }: { overview: EngageOverview | null; onDone: () => void }) {
  const content = useApprovedContent('email');
  const [name, setName] = useState('');
  const [by, setBy] = useState<'tag' | 'stage' | 'trial'>('tag');
  const [tag, setTag] = useState('');
  const [stage, setStage] = useState('new');
  const [trialState, setTrialState] = useState<string>(trialStates[0].value);
  const [campaign, setCampaign] = useState('');
  const [steps, setSteps] = useState<{ contentDraftId: string; delayDays: number }[]>([
    { contentDraftId: '', delayDays: 0 },
  ]);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  async function submit(e: FormEvent) {
    e.preventDefault();
    setBusy(true);
    setError(null);
    try {
      await createSequence({
        name,
        enrolTag: by === 'tag' ? tag : undefined,
        enrolLeadStatus: by === 'stage' ? stage : undefined,
        enrolTrialState: by === 'trial' ? trialState : undefined,
        campaignId: campaign.trim() || undefined,
        steps,
      });
      onDone();
    } catch (err) {
      setError(errorMessage(err));
      setBusy(false);
    }
  }

  return (
    <form className="card grid-form" onSubmit={submit} aria-label="New sequence">
      <div className="field">
        <label htmlFor="ns-name">Name</label>
        <input id="ns-name" required maxLength={200} value={name} onChange={(e) => setName(e.target.value)} />
      </div>
      <fieldset className="eng-consent">
        <legend>Who joins</legend>
        <label>
          <input type="radio" name="ns-by" checked={by === 'tag'} onChange={() => setBy('tag')} /> People with a tag
        </label>
        <label>
          <input type="radio" name="ns-by" checked={by === 'stage'} onChange={() => setBy('stage')} /> Leads at a stage
          (with email consent)
        </label>
        <label>
          <input type="radio" name="ns-by" checked={by === 'trial'} onChange={() => setBy('trial')} /> Practices at a
          trial stage
        </label>
      </fieldset>
      {by === 'tag' ? (
        <TagPicker id="ns-tag" value={tag} onChange={setTag} overview={overview} />
      ) : by === 'trial' ? (
        <div className="field">
          <label htmlFor="ns-trial">Trial stage</label>
          <select id="ns-trial" value={trialState} onChange={(e) => setTrialState(e.target.value)}>
            {trialStates.map((s) => (
              <option key={s.value} value={s.value}>
                {s.label}
              </option>
            ))}
          </select>
          <span className="small muted">
            Their leads with email consent join. They leave when the practice subscribes or the stage no longer fits
            (for example the trial ends).
          </span>
        </div>
      ) : (
        <div className="field">
          <label htmlFor="ns-stage">Lead stage</label>
          <select id="ns-stage" value={stage} onChange={(e) => setStage(e.target.value)}>
            {leadStatuses
              .filter((s) => s !== 'won' && s !== 'do-not-contact')
              .map((s) => (
                <option key={s} value={s}>
                  {leadStatusLabels[s]}
                </option>
              ))}
          </select>
        </div>
      )}
      <CampaignField value={campaign} onChange={setCampaign} />
      <fieldset className="eng-steps-edit">
        <legend>Steps</legend>
        {content.data?.length === 0 && (
          <p className="muted small">
            No approved email content yet. <a href="#/marketing/content">Write some under Content</a> and have someone
            else approve it.
          </p>
        )}
        {steps.map((st, i) => (
          <div key={i} className="eng-step-row">
            <ContentPicker
              id={`ns-step-${i}`}
              label={`Step ${i + 1} email`}
              items={content.data}
              value={st.contentDraftId}
              onChange={(v) => setSteps(steps.map((x, j) => (j === i ? { ...x, contentDraftId: v } : x)))}
            />
            <div className="field eng-days">
              <label htmlFor={`ns-days-${i}`}>{i === 0 ? 'Days after joining' : 'Days after the last step'}</label>
              <input
                id={`ns-days-${i}`}
                type="number"
                min={0}
                max={365}
                value={st.delayDays}
                onChange={(e) =>
                  setSteps(steps.map((x, j) => (j === i ? { ...x, delayDays: Number(e.target.value) } : x)))
                }
              />
            </div>
            {steps.length > 1 && (
              <button type="button" className="secondary" onClick={() => setSteps(steps.filter((_, j) => j !== i))}>
                Remove<span className="visually-hidden"> step {i + 1}</span>
              </button>
            )}
          </div>
        ))}
        {steps.length < 20 && (
          <button
            type="button"
            className="secondary"
            onClick={() => setSteps([...steps, { contentDraftId: '', delayDays: 3 }])}
          >
            Add a step
          </button>
        )}
      </fieldset>
      <ErrorText error={error} />
      <div className="row">
        <button type="submit" className="primary" disabled={busy}>
          {busy ? 'Saving…' : 'Save as draft'}
        </button>
        <span className="muted small">
          Start it from the list when you're ready. Steps can't change once people join.
        </span>
      </div>
    </form>
  );
}

// ---------- Send (email or SMS) ----------

function SendView({
  manage,
  channel,
  overview,
}: {
  manage: boolean;
  channel: Channel;
  overview: EngageOverview | null;
}) {
  const content = useApprovedContent(channel);
  const history = useLoad(() => getMessages(channel), [channel]);
  const [input, setInput] = useState<SendInput>({ channel, contentDraftId: '', tag: '' });
  const [campaign, setCampaign] = useState('');
  const [preview, setPreview] = useState<SendPreview | null>(null);
  const [result, setResult] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const sms = channel === 'sms';

  useEffect(() => {
    setInput({ channel, contentDraftId: '', tag: '' });
    setPreview(null);
    setResult(null);
  }, [channel]);

  const full: SendInput = { ...input, campaignId: campaign.trim() || undefined };

  async function check(e: FormEvent) {
    e.preventDefault();
    setBusy(true);
    setError(null);
    setResult(null);
    try {
      setPreview(await previewSend(full));
    } catch (err) {
      setError(errorMessage(err));
      setPreview(null);
    } finally {
      setBusy(false);
    }
  }

  async function go() {
    setBusy(true);
    setError(null);
    try {
      const r = await send(full);
      setResult(r.message);
      setPreview(null);
      history.reload();
    } catch (err) {
      setError(errorMessage(err));
    } finally {
      setBusy(false);
    }
  }

  return (
    <div className="eng-stack">
      <p className="muted">
        {sms
          ? 'Approved SMS content to people with a tag who agreed to SMS. The sender name and “Reply STOP to opt ' +
            'out” are added for you; up to 2 SMS (306 characters).'
          : 'Approved email content to people with a tag who agreed to email. Every email carries the sender, ' +
            'postal address and a one-click unsubscribe. Nobody gets the same email twice.'}
      </p>
      {sms && <SmsChecker />}
      {manage && (
        <form className="card grid-form" onSubmit={check} aria-label={sms ? 'Send an SMS' : 'Send an email'}>
          <ContentPicker
            id={`send-${channel}-content`}
            label={sms ? 'Approved SMS' : 'Approved email'}
            items={content.data}
            value={input.contentDraftId}
            onChange={(v) => {
              setInput({ ...input, contentDraftId: v });
              setPreview(null);
            }}
          />
          <TagPicker
            id={`send-${channel}-tag`}
            label="Send to people tagged"
            value={input.tag}
            onChange={(v) => {
              setInput({ ...input, tag: v });
              setPreview(null);
            }}
            overview={overview}
          />
          <CampaignField value={campaign} onChange={setCampaign} />
          {content.data?.length === 0 && (
            <p className="muted small">
              Nothing approved yet.{' '}
              <a href="#/marketing/content">Write {sms ? 'an SMS' : 'an email'} under Content</a> and have someone else
              approve it.
            </p>
          )}
          <ErrorText error={error} />
          <div className="row">
            <button type="submit" className="secondary" disabled={busy || !input.contentDraftId || !input.tag}>
              Check who gets it
            </button>
          </div>
        </form>
      )}
      {preview && (
        <PreviewCard
          preview={preview}
          channel={channel}
          busy={busy}
          verb={sms ? 'Send SMS' : 'Send email'}
          onSend={go}
        />
      )}
      {result && (
        <p className="notice ok" role="status">
          {result}
        </p>
      )}
      <h3 className="eng-h3">Recent sends</h3>
      <Batches batches={history.data?.batches.filter((b) => b.kind === 'broadcast') ?? null} error={history.error} />
    </div>
  );
}

function PreviewCard({
  preview,
  channel,
  busy,
  verb,
  onSend,
}: {
  preview: SendPreview;
  channel: Channel;
  busy: boolean;
  verb: string;
  onSend: () => void;
}) {
  return (
    <div className="card eng-card" aria-live="polite">
      <h4>
        {preview.included} will get it, {preview.excluded} left out
      </h4>
      {preview.sms && <SmsPreview sms={preview.sms} />}
      {preview.blocked && <p className="notice warn">{preview.blocked}</p>}
      {preview.simulated && !preview.blocked && (
        <p className="notice small">
          No {channel === 'sms' ? 'SMS' : 'email'} provider is connected, so this will be checked and recorded but not
          delivered.
        </p>
      )}
      <div className="eng-grid">
        <div>
          <h5>Getting it</h5>
          {preview.recipients.length === 0 ? (
            <p className="muted small">Nobody.</p>
          ) : (
            <ul className="eng-list small">
              {preview.recipients.map((r) => (
                <li key={r.id}>
                  {r.name ?? r.address} <span className="muted">{r.address}</span>
                </li>
              ))}
            </ul>
          )}
        </div>
        <div>
          <h5>Left out, and why</h5>
          {preview.exclusions.length === 0 ? (
            <p className="muted small">Nobody.</p>
          ) : (
            <ul className="eng-list small">
              {preview.exclusions.map((r) => (
                <li key={r.id}>
                  {r.name ?? r.address ?? 'Unknown'}: <span className="muted">{r.reason}</span>
                </li>
              ))}
            </ul>
          )}
        </div>
      </div>
      {preview.included > 0 && !preview.blocked && (
        <ConfirmButton
          className="primary"
          disabled={busy}
          label={verb}
          question={`${verb} to ${preview.included === 1 ? '1 person' : `${preview.included} people`} now? It can't be undone.`}
          confirmLabel={`Yes, ${verb.toLowerCase()}`}
          onConfirm={onSend}
        />
      )}
    </div>
  );
}

function SmsPreview({ sms }: { sms: SmsComposition }) {
  return (
    <div className="eng-sms">
      <p className="eng-sms-bubble">{sms.text || 'Nothing to send yet.'}</p>
      <p className={`small ${sms.problem ? 'error' : 'muted'}`}>
        {sms.problem ??
          [
            `${sms.length} characters`,
            `${sms.segments} SMS`,
            sms.unicode && 'has special characters',
            sms.warning,
          ]
            .filter(Boolean)
            .join(' · ')}
      </p>
    </div>
  );
}

function SmsChecker() {
  const [text, setText] = useState('');
  const settled = useDebounced(text, 400);
  const [sms, setSms] = useState<SmsComposition | null>(null);
  useEffect(() => {
    if (!settled.trim()) {
      setSms(null);
      return;
    }
    checkSms({ text: settled })
      .then(setSms)
      .catch(() => setSms(null));
  }, [settled]);
  return (
    <details className="card eng-card">
      <summary>Check an SMS's length before writing it up</summary>
      <div className="field">
        <label htmlFor="sms-check">Message</label>
        <textarea id="sms-check" rows={3} maxLength={1000} value={text} onChange={(e) => setText(e.target.value)} />
      </div>
      {sms && <SmsPreview sms={sms} />}
    </details>
  );
}

function Batches({ batches, error }: { batches: EngageBatch[] | null; error: string | null }) {
  if (error) return <ErrorText error={error} />;
  if (!batches) return <Skeleton rows={3} variant="table" label="Loading sends…" />;
  if (batches.length === 0) return <p className="muted">Nothing sent yet.</p>;
  return (
    <table className="responsive card">
      <thead>
        <tr>
          <th scope="col">When</th>
          <th scope="col">What</th>
          <th scope="col">To</th>
          <th scope="col">Result</th>
        </tr>
      </thead>
      <tbody>
        {batches.map((b) => (
          <tr key={b.id}>
            <td data-label="When" className="small">
              {formatDate(b.createdUtc)}
              <div className="muted">{b.createdBy}</div>
            </td>
            <td data-label="What">
              {blank(b.title)}
              {b.campaignName && <div className="muted small">Campaign: {b.campaignName}</div>}
            </td>
            <td data-label="To">#{b.tag}</td>
            <td data-label="Result">
              {b.sent} {b.simulated ? 'simulated' : 'sent'}, {b.skipped} left out
            </td>
          </tr>
        ))}
      </tbody>
    </table>
  );
}

type EngageBatch = Awaited<ReturnType<typeof getMessages>>['batches'][number];

// ---------- Reviews ----------

function Stars({ value }: { value: number }) {
  const full = Math.round(value);
  return (
    <span className="eng-stars" aria-label={`${value} out of 5 stars`}>
      {'★'.repeat(full)}
      <span className="eng-stars-off">{'★'.repeat(5 - full)}</span>
    </span>
  );
}

function ReviewsView({ manage, overview }: { manage: boolean; overview: EngageOverview | null }) {
  const data = useLoad(getReviews, []);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  async function refresh() {
    setBusy(true);
    setError(null);
    try {
      await refreshReviews();
      data.reload();
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  if (data.error) return <ErrorText error={data.error} />;
  if (!data.data) return <Skeleton rows={4} variant="cards" label="Loading reviews…" />;
  const r = data.data;
  return (
    <div className="eng-stack">
      <div className="card eng-card eng-rating">
        <div>
          <p className="eng-rating-num">
            {r.rating?.toFixed(1) ?? '—'} {r.rating != null && <Stars value={r.rating} />}
          </p>
          <p className="muted">
            {r.reviewCount ?? 0} Google reviews
            {r.checkedUtc && ` · checked ${formatDate(r.checkedUtc)}`}
          </p>
          {r.isSample && <span className="badge warn">Sample</span>}
        </div>
        {manage && r.connected && (
          <button type="button" className="secondary" disabled={busy} onClick={refresh}>
            {busy ? 'Checking…' : 'Check now'}
          </button>
        )}
      </div>
      {r.sampleNote && (
        <p className="notice" role="status">
          {r.sampleNote}
          {r.missingSettings.length > 0 && (
            <>
              {' '}
              Settings: {r.missingSettings.map((s, i) => (
                <span key={s}>
                  {i > 0 && ', '}
                  <code>{s}</code>
                </span>
              ))}
              .
            </>
          )}
        </p>
      )}
      <ErrorText error={error} />
      <h3 className="eng-h3">Recent reviews</h3>
      {r.reviews.length === 0 ? (
        <p className="muted">No reviews yet.</p>
      ) : (
        r.reviews.map((rv, i) => <ReviewItem key={i} review={rv} sample={r.isSample} manage={manage} />)
      )}
      <h3 className="eng-h3">Ask for reviews</h3>
      <p className="muted">
        Everyone gets the same honest request. No incentives, and no asking only happy customers: Google doesn't allow
        it. Nobody is asked more than once in 90 days. {r.askedLast90Days} people asked in the last 90 days.
      </p>
      {manage &&
        (r.reviewLink ? (
          <ReviewRequestForm overview={overview} onSent={data.reload} />
        ) : (
          <p className="notice warn">
            Set <code>Marketing:GooglePlaceId</code> (or <code>Marketing:ReviewLink</code>) on the server so requests
            can carry the review link.
          </p>
        ))}
      {r.requests.length > 0 && (
        <ul className="eng-list small">
          {r.requests.map((q) => (
            <li key={q.id}>
              {formatDate(q.createdUtc)}: {q.channel === 'sms' ? 'SMS' : 'email'} to #{q.tag}, {q.sent}{' '}
              {q.simulated ? 'simulated' : 'sent'}, {q.skipped} left out ({q.createdBy})
            </li>
          ))}
        </ul>
      )}
    </div>
  );
}

function ReviewItem({ review, sample, manage }: { review: GoogleReview; sample: boolean; manage: boolean }) {
  const [draft, setDraft] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [copied, setCopied] = useState(false);

  async function makeDraft() {
    setBusy(true);
    setError(null);
    try {
      const r = await draftReviewReply({ author: review.author, rating: review.rating, text: review.text });
      setDraft(r.draft);
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  return (
    <article className="card eng-card eng-review">
      <p>
        <strong>{review.author}</strong> <Stars value={review.rating} />{' '}
        <span className="muted small">{review.when}</span>
      </p>
      <p>{review.text || <span className="muted">No text, just a rating.</span>}</p>
      {manage && !sample && draft === null && (
        <button type="button" className="secondary" disabled={busy} onClick={makeDraft}>
          <Icon name="sparkles" size={16} /> {busy ? 'Drafting…' : 'Draft a reply'}
        </button>
      )}
      <ErrorText error={error} />
      {draft !== null && (
        <div className="eng-inline-form">
          <label htmlFor={`reply-${review.author}-${review.publishedUtc}`}>
            AI draft: check and edit it, then post it on Google yourself
          </label>
          <textarea
            id={`reply-${review.author}-${review.publishedUtc}`}
            rows={4}
            value={draft}
            onChange={(e) => setDraft(e.target.value)}
          />
          <span className="row">
            <button
              type="button"
              className="secondary"
              onClick={async () => {
                try {
                  await navigator.clipboard.writeText(draft);
                  setCopied(true);
                } catch {
                  setCopied(false);
                }
              }}
            >
              <Icon name="copy" size={16} /> {copied ? 'Copied' : 'Copy'}
            </button>
            {review.link && (
              <a href={review.link} target="_blank" rel="noreferrer noopener">
                Open on Google
              </a>
            )}
          </span>
        </div>
      )}
    </article>
  );
}

function ReviewRequestForm({ overview, onSent }: { overview: EngageOverview | null; onSent: () => void }) {
  const [channel, setChannel] = useState<Channel>('email');
  const content = useApprovedContent(channel);
  const [input, setInput] = useState({ contentDraftId: '', tag: '' });
  const [problems, setProblems] = useState<string[]>([]);
  const [preview, setPreview] = useState<SendPreview | null>(null);
  const [result, setResult] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const full: SendInput = { channel, ...input };

  // Check the chosen request's wording as soon as it's picked.
  useEffect(() => {
    if (!input.contentDraftId) {
      setProblems([]);
      return;
    }
    getContentDetail(input.contentDraftId)
      .then((d) => checkReviewText(`${d.draft.title}
${d.draft.body}`))
      .then((r) => setProblems(r.problems))
      .catch(() => setProblems([]));
  }, [input.contentDraftId]);

  async function check(e: FormEvent) {
    e.preventDefault();
    setBusy(true);
    setError(null);
    setResult(null);
    try {
      setPreview(await previewReviewRequest(full));
    } catch (err) {
      setError(errorMessage(err));
      setPreview(null);
    } finally {
      setBusy(false);
    }
  }

  async function go() {
    setBusy(true);
    setError(null);
    try {
      const r = await sendReviewRequest(full);
      setResult(r.message);
      setPreview(null);
      onSent();
    } catch (err) {
      setError(errorMessage(err));
    } finally {
      setBusy(false);
    }
  }

  return (
    <>
      <form className="card grid-form" onSubmit={check} aria-label="Ask for reviews">
        <fieldset className="eng-consent">
          <legend>Send by</legend>
          <label>
            <input
              type="radio"
              name="rr-channel"
              checked={channel === 'email'}
              onChange={() => setChannel('email')}
            />{' '}
            Email
          </label>
          <label>
            <input type="radio" name="rr-channel" checked={channel === 'sms'} onChange={() => setChannel('sms')} /> SMS
          </label>
        </fieldset>
        <ContentPicker
          id="rr-content"
          label={channel === 'sms' ? 'Approved SMS request' : 'Approved email request'}
          items={content.data}
          value={input.contentDraftId}
          onChange={(v) => {
            setInput({ ...input, contentDraftId: v });
            setPreview(null);
          }}
        />
        <TagPicker
          id="rr-tag"
          label="Ask people tagged"
          value={input.tag}
          onChange={(v) => setInput({ ...input, tag: v })}
          overview={overview}
        />
        {problems.length > 0 && (
          <ul className="error small">
            {problems.map((p) => (
              <li key={p}>{p}</li>
            ))}
          </ul>
        )}
        <p className="muted small">The review link is added to the end of the message for you.</p>
        <ErrorText error={error} />
        <div className="row">
          <button type="submit" className="secondary" disabled={busy || !input.contentDraftId || !input.tag}>
            Check who gets it
          </button>
        </div>
      </form>
      {preview && <PreviewCard preview={preview} channel={channel} busy={busy} verb="Send request" onSend={go} />}
      {result && (
        <p className="notice ok" role="status">
          {result}
        </p>
      )}
    </>
  );
}
