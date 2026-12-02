// Customer 360, Contacts tab: business contacts at the practice. Archived, never deleted.
import { CallButton } from './contactCentreCall';
import { useEffect, useState, type FormEvent } from 'react';
import { api, errorMessage, formatDate } from '../api';
import type { Contact, ContactInput, ContactRole } from './customersApi';
import { EmptyState, Skeleton, useInlineConfirm } from './coreUi';

const roleOptions: { value: ContactRole; label: string }[] = [
  { value: 'owner', label: 'Owner' },
  { value: 'practice-manager', label: 'Practice manager' },
  { value: 'billing', label: 'Billing contact' },
  { value: 'other', label: 'Other' },
];

export function initialsOf(name: string): string {
  return (
    name
      .trim()
      .split(/\s+/)
      .slice(0, 2)
      .map((w) => w[0])
      .join('')
      .toUpperCase() || '?'
  );
}

function blank(first: boolean): ContactInput {
  return { name: '', email: '', phone: '', role: 'owner', isPrimary: first, notes: '' };
}

function inputOf(c: Contact): ContactInput {
  return {
    name: c.name,
    email: c.email ?? '',
    phone: c.phone ?? '',
    role: c.role,
    isPrimary: c.isPrimary,
    notes: c.notes ?? '',
  };
}

export function ContactsTab({ customerId, onChanged }: { customerId: string; onChanged: () => void }) {
  const [contacts, setContacts] = useState<Contact[] | null>(null);
  const [showArchived, setShowArchived] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [message, setMessage] = useState<string | null>(null);
  const [editing, setEditing] = useState<string | 'new' | null>(null);
  const [reload, setReload] = useState(0);
  const [confirming, setConfirming] = useState<string | null>(null);
  const [ask, confirmUi] = useInlineConfirm();

  useEffect(() => {
    setError(null);
    api<{ items: Contact[] }>(`/api/customers/${customerId}/contacts${showArchived ? '?archived=true' : ''}`)
      .then((r) => setContacts(r.items))
      .catch((e) => setError(errorMessage(e)));
  }, [customerId, showArchived, reload]);

  function changed(text: string) {
    setEditing(null);
    setMessage(text);
    setReload((r) => r + 1);
    onChanged();
  }

  async function archive(c: Contact) {
    setConfirming(c.id);
    const ok = await ask(
      `Archive ${c.name}?\n\nThey'll no longer show as a contact${c.isPrimary ? ' or as the primary contact' : ''}. The record is kept.`,
      { confirmLabel: 'Archive', danger: true },
    );
    setConfirming(null);
    if (!ok) return;
    setError(null);
    try {
      await api<Contact>(`/api/customers/${customerId}/contacts/${c.id}/archive`, { method: 'POST' });
      changed(`${c.name} archived.`);
    } catch (e) {
      setError(errorMessage(e));
    }
  }

  const active = contacts?.filter((c) => !c.isArchived) ?? [];

  return (
    <section className="card" aria-labelledby="contacts-heading">
      <div className="core-card-head">
        <h2 id="contacts-heading">Contacts</h2>
        {editing !== 'new' && (
          <button
            type="button"
            className="primary"
            onClick={() => {
              setMessage(null);
              setEditing('new');
            }}
          >
            Add contact
          </button>
        )}
      </div>
      <p className="notice customers-privacy">
        Business contacts only: owners, practice managers and billing contacts. Never record patients or patient
        details here.
      </p>
      <div role="status">{message && <p className="notice ok customers-saved">{message}</p>}</div>
      {error && (
        <p className="error" role="alert">
          {error}
        </p>
      )}
      {editing === 'new' && (
        <ContactForm
          customerId={customerId}
          initial={blank(active.length === 0)}
          onCancel={() => setEditing(null)}
          onSaved={(c) => changed(`${c.name} added.`)}
        />
      )}
      {!contacts && !error && <Skeleton lines={4} label="Loading contacts…" />}
      {contacts && contacts.length === 0 && (
        <EmptyState icon="customers" title="No contacts yet">
          <p>Add the owner or practice manager so the team knows who to call.</p>
        </EmptyState>
      )}
      {contacts && contacts.length > 0 && (
        <ul className="customers-contacts">
          {contacts.map((c) =>
            editing === c.id ? (
              <li key={c.id}>
                <ContactForm
                  customerId={customerId}
                  contact={c}
                  initial={inputOf(c)}
                  onCancel={() => setEditing(null)}
                  onSaved={(saved) => changed(`${saved.name} saved.`)}
                />
              </li>
            ) : (
              <li key={c.id} className={c.isArchived ? 'archived' : undefined}>
                <div className="customers-contact-head">
                  <span className="customers-contact-avatar" aria-hidden="true">
                    {initialsOf(c.name)}
                  </span>
                  <strong>{c.name}</strong>
                  <span className="badge neutral">{c.roleLabel}</span>
                  {c.isPrimary && <span className="badge ok">Primary</span>}
                  {c.isArchived && <span className="badge bad">Archived</span>}
                </div>
                <dl className="facts">
                  <dt>Email</dt>
                  <dd>{c.email ? <a href={`mailto:${c.email}`}>{c.email}</a> : <span className="muted">None</span>}</dd>
                  <dt>Phone</dt>
                  <dd>
                    {c.phone ? (
                      <CallButton phone={c.phone} relatedType="customer" relatedId={customerId} />
                    ) : (
                      <span className="muted">None</span>
                    )}
                  </dd>
                  {c.notes && (
                    <>
                      <dt>Notes</dt>
                      <dd className="customers-pre">{c.notes}</dd>
                    </>
                  )}
                </dl>
                <p className="muted small">Last changed {formatDate(c.updatedUtc)}</p>
                {confirming === c.id && confirmUi}
                {!c.isArchived && confirming !== c.id && (
                  <div className="row">
                    <button
                      type="button"
                      className="secondary"
                      onClick={() => {
                        setMessage(null);
                        setEditing(c.id);
                      }}
                    >
                      Edit<span className="visually-hidden"> {c.name}</span>
                    </button>
                    <button type="button" className="danger" onClick={() => archive(c)}>
                      Archive<span className="visually-hidden"> {c.name}</span>
                    </button>
                  </div>
                )}
              </li>
            ),
          )}
        </ul>
      )}
      <label className="choice">
        <input type="checkbox" checked={showArchived} onChange={(e) => setShowArchived(e.target.checked)} />
        Show archived contacts
      </label>
    </section>
  );
}

function ContactForm({
  customerId,
  contact,
  initial,
  onCancel,
  onSaved,
}: {
  customerId: string;
  contact?: Contact;
  initial: ContactInput;
  onCancel: () => void;
  onSaved: (c: Contact) => void;
}) {
  const [form, setForm] = useState<ContactInput>(initial);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const prefix = contact ? `contact-${contact.id}` : 'contact-new';

  function set<K extends keyof ContactInput>(key: K, value: ContactInput[K]) {
    setForm((f) => ({ ...f, [key]: value }));
  }

  async function submit(event: FormEvent) {
    event.preventDefault();
    setBusy(true);
    setError(null);
    try {
      const saved = contact
        ? await api<Contact>(`/api/customers/${customerId}/contacts/${contact.id}`, { method: 'PUT', body: form })
        : await api<Contact>(`/api/customers/${customerId}/contacts`, { method: 'POST', body: form });
      onSaved(saved);
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  return (
    <form className="customers-contact-form" onSubmit={submit} aria-label={contact ? `Edit ${contact.name}` : 'Add contact'}>
      <div className="grid-form">
        <div className="field">
          <label htmlFor={`${prefix}-name`}>Name</label>
          <input
            id={`${prefix}-name`}
            required
            maxLength={200}
            autoComplete="off"
            value={form.name}
            onChange={(e) => set('name', e.target.value)}
          />
        </div>
        <div className="field">
          <label htmlFor={`${prefix}-role`}>Role</label>
          <select id={`${prefix}-role`} value={form.role} onChange={(e) => set('role', e.target.value as ContactRole)}>
            {roleOptions.map((r) => (
              <option key={r.value} value={r.value}>
                {r.label}
              </option>
            ))}
          </select>
        </div>
        <div className="field">
          <label htmlFor={`${prefix}-email`}>Email</label>
          <input
            id={`${prefix}-email`}
            type="email"
            maxLength={254}
            autoComplete="off"
            value={form.email}
            onChange={(e) => set('email', e.target.value)}
          />
        </div>
        <div className="field">
          <label htmlFor={`${prefix}-phone`}>Phone</label>
          <input
            id={`${prefix}-phone`}
            type="tel"
            maxLength={40}
            autoComplete="off"
            placeholder="0412 345 678"
            value={form.phone}
            onChange={(e) => set('phone', e.target.value)}
          />
        </div>
      </div>
      <div className="field">
        <label htmlFor={`${prefix}-notes`}>Notes about this contact</label>
        <textarea
          id={`${prefix}-notes`}
          rows={2}
          maxLength={1000}
          value={form.notes}
          onChange={(e) => set('notes', e.target.value)}
        />
      </div>
      <label className="choice">
        <input type="checkbox" checked={form.isPrimary} onChange={(e) => set('isPrimary', e.target.checked)} />
        Primary contact (replaces the current one)
      </label>
      {error && (
        <p className="error" role="alert">
          {error}
        </p>
      )}
      <div className="row">
        <button type="submit" className="primary" disabled={busy}>
          {busy ? 'Saving…' : contact ? 'Save contact' : 'Add contact'}
        </button>
        <button type="button" className="secondary" onClick={onCancel} disabled={busy}>
          Cancel
        </button>
      </div>
    </form>
  );
}
