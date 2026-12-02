import { useEffect, useRef, useState, type FormEvent } from 'react';
import { api, errorMessage, formatDate, type CreatedStaff, type Me, type Role, type StaffMember, roleLabels } from '../api';

const roles: { value: Role; help: string }[] = [
  { value: 'PlatformOwner', help: 'Everything an Admin can do, plus prices, plans and promotions' },
  { value: 'Admin', help: 'Everything except prices: staff, audit log, billing and support' },
  { value: 'Billing', help: 'Subscriptions, invoices and Stripe actions; read-only support' },
  { value: 'Support', help: 'Support desk and chats; read-only billing' },
  { value: 'Sales', help: 'Customers and trials; read-only billing' },
  { value: 'Technical', help: 'Technical workspace only (sanitised tickets, no customer records)' },
  { value: 'Marketing', help: 'Market research, leads, SEO, analytics and campaigns; read-only customers' },
];

export function StaffPage({ me }: { me: Me }) {
  const [staff, setStaff] = useState<StaffMember[] | null>(null);
  const [loadError, setLoadError] = useState<string | null>(null);
  const [message, setMessage] = useState<string | null>(null);
  const [editing, setEditing] = useState<StaffMember | null>(null);
  const [created, setCreated] = useState<(CreatedStaff & { reset?: boolean }) | null>(null);

  async function load() {
    setLoadError(null);
    try {
      setStaff(await api<StaffMember[]>('/api/staff'));
    } catch (e) {
      setLoadError(errorMessage(e));
    }
  }

  useEffect(() => {
    void load();
  }, []);

  async function newPassword(person: StaffMember) {
    const ok = window.confirm(
      `Give ${person.name} a new temporary password? Their current password stops working, they are signed out everywhere, and they must choose their own password after signing in.`,
    );
    if (!ok) return;
    try {
      const result = await api<CreatedStaff>(`/api/staff/${person.id}/reset-password`, { method: 'POST' });
      setCreated({ ...result, reset: true });
      setMessage(null);
      await load();
    } catch (e) {
      setMessage(errorMessage(e));
    }
  }

  async function resetMfa(person: StaffMember) {
    const ok = window.confirm(
      `Reset MFA for ${person.name}? They will be signed out everywhere and must set up their authenticator app again at next sign-in.`,
    );
    if (!ok) return;
    try {
      await api(`/api/staff/${person.id}/reset-mfa`, { method: 'POST' });
      setMessage(`MFA reset for ${person.name}. They will set it up again at next sign-in.`);
      await load();
    } catch (e) {
      setMessage(errorMessage(e));
    }
  }

  return (
    <>
      <h1>Staff</h1>
      <p className="muted">Kavanii staff who can sign in to the Back Office. Everyone must use MFA.</p>

      {message && (
        <p className="notice" role="status">
          {message}
        </p>
      )}

      {created ? (
        <TemporaryPassword created={created} onDone={() => setCreated(null)} />
      ) : (
        <AddStaff
          onCreated={async (result) => {
            setCreated(result);
            setMessage(null);
            await load();
          }}
        />
      )}

      {editing && (
        <EditStaff
          person={editing}
          isSelf={editing.id === me.id}
          onClose={() => setEditing(null)}
          onSaved={async (saved) => {
            setEditing(null);
            setMessage(`Saved changes for ${saved.name}.`);
            await load();
          }}
        />
      )}

      <section className="card" aria-labelledby="staff-list-heading">
        <h2 id="staff-list-heading">Everyone</h2>
        {loadError && (
          <p className="error" role="alert">
            {loadError}
          </p>
        )}
        {!staff && !loadError && <p>Loading staff…</p>}
        {staff && (
          <table className="responsive">
            <thead>
              <tr>
                <th scope="col">Name</th>
                <th scope="col">Role</th>
                <th scope="col">Status</th>
                <th scope="col">Last sign-in</th>
                <th scope="col">
                  <span className="visually-hidden">Actions</span>
                </th>
              </tr>
            </thead>
            <tbody>
              {staff.map((p) => (
                <tr key={p.id}>
                  <td data-label="Name">
                    <strong>{p.name}</strong>
                    <br />
                    <span className="muted break">{p.email}</span>
                  </td>
                  <td data-label="Role">{roleLabels[p.role]}</td>
                  <td data-label="Status">
                    {!p.isActive ? (
                      <span className="badge bad">Inactive</span>
                    ) : p.lockedUntilUtc && new Date(p.lockedUntilUtc) > new Date() ? (
                      <span className="badge bad">Locked</span>
                    ) : p.mustChangePassword &&
                      p.temporaryPasswordExpiresUtc &&
                      new Date(p.temporaryPasswordExpiresUtc) <= new Date() ? (
                      <span className="badge bad">Temporary password expired</span>
                    ) : p.mfaEnabled && !p.mustChangePassword ? (
                      <span className="badge ok">Active</span>
                    ) : p.mfaEnabled ? (
                      <span className="badge warn">New password needed</span>
                    ) : (
                      <span className="badge warn">MFA not set up</span>
                    )}
                  </td>
                  <td data-label="Last sign-in">{formatDate(p.lastSignInUtc)}</td>
                  <td data-label="Actions" className="actions">
                    <button type="button" className="secondary" onClick={() => setEditing(p)}>
                      Edit<span className="visually-hidden"> {p.name}</span>
                    </button>
                    <button type="button" className="secondary" onClick={() => newPassword(p)}>
                      New password<span className="visually-hidden"> for {p.name}</span>
                    </button>
                    <button type="button" className="secondary" onClick={() => resetMfa(p)}>
                      Reset MFA<span className="visually-hidden"> for {p.name}</span>
                    </button>
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        )}
      </section>
    </>
  );
}

function AddStaff({ onCreated }: { onCreated: (created: CreatedStaff) => void | Promise<void> }) {
  const [name, setName] = useState('');
  const [email, setEmail] = useState('');
  const [role, setRole] = useState<Role>('Support');
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  async function submit(event: FormEvent) {
    event.preventDefault();
    setBusy(true);
    setError(null);
    try {
      const result = await api<CreatedStaff>('/api/staff', { method: 'POST', body: { name, email, role } });
      setName('');
      setEmail('');
      setRole('Support');
      await onCreated(result);
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  return (
    <section className="card" aria-labelledby="add-heading">
      <h2 id="add-heading">Add a staff member</h2>
      <form onSubmit={submit} className="grid-form">
        <div className="field">
          <label htmlFor="new-name">Full name</label>
          <input id="new-name" required maxLength={200} value={name} onChange={(e) => setName(e.target.value)} />
        </div>
        <div className="field">
          <label htmlFor="new-email">Work email</label>
          <input
            id="new-email"
            type="email"
            required
            maxLength={256}
            value={email}
            onChange={(e) => setEmail(e.target.value)}
          />
        </div>
        <RoleField id="new-role" value={role} onChange={setRole} />
        {error && (
          <p className="error" role="alert">
            {error}
          </p>
        )}
        <div>
          <button type="submit" className="primary" disabled={busy}>
            {busy ? 'Adding…' : 'Add and create a temporary password'}
          </button>
        </div>
      </form>
    </section>
  );
}

function TemporaryPassword({
  created,
  onDone,
}: {
  created: CreatedStaff & { reset?: boolean };
  onDone: () => void;
}) {
  const [copied, setCopied] = useState<string | null>(null);
  const heading = useRef<HTMLHeadingElement>(null);
  useEffect(() => heading.current?.focus(), []);

  async function copy() {
    try {
      await navigator.clipboard.writeText(created.temporaryPassword);
      setCopied('Copied.');
    } catch {
      setCopied("Couldn't copy. Select the password and copy it yourself.");
    }
  }

  return (
    <section className="card highlight" aria-labelledby="temp-heading">
      <h2 id="temp-heading" ref={heading} tabIndex={-1}>
        {created.reset ? `New temporary password for ${created.staff.name}` : `${created.staff.name} has been added`}
      </h2>
      <p>
        Give them this temporary password in a safe way (not by email). <strong>It is shown only once</strong> and
        works for 72 hours. After signing in they choose their own password
        {created.staff.mfaEnabled ? '.' : ', and set up MFA the first time.'}
      </p>
      <p className="secret">
        <code>{created.temporaryPassword}</code>
      </p>
      <div className="row">
        <button type="button" className="secondary" onClick={copy}>
          Copy password
        </button>
        <button type="button" className="primary" onClick={onDone}>
          I've saved it, hide the password
        </button>
      </div>
      <p role="status" className="muted">
        {copied}
      </p>
    </section>
  );
}

function EditStaff({
  person,
  isSelf,
  onClose,
  onSaved,
}: {
  person: StaffMember;
  isSelf: boolean;
  onClose: () => void;
  onSaved: (saved: StaffMember) => void | Promise<void>;
}) {
  const [name, setName] = useState(person.name);
  const [role, setRole] = useState<Role>(person.role);
  const [isActive, setIsActive] = useState(person.isActive);
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const heading = useRef<HTMLHeadingElement>(null);
  useEffect(() => heading.current?.focus(), [person.id]);

  async function submit(event: FormEvent) {
    event.preventDefault();
    setBusy(true);
    setError(null);
    try {
      const saved = await api<StaffMember>(`/api/staff/${person.id}`, {
        method: 'PUT',
        body: { name, role, isActive },
      });
      await onSaved(saved);
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  return (
    <section className="card highlight" aria-labelledby="edit-heading">
      <h2 id="edit-heading" ref={heading} tabIndex={-1}>
        Edit {person.name}
      </h2>
      <p className="muted break">{person.email}</p>
      <form onSubmit={submit} className="grid-form">
        <div className="field">
          <label htmlFor="edit-name">Full name</label>
          <input id="edit-name" required maxLength={200} value={name} onChange={(e) => setName(e.target.value)} />
        </div>
        <RoleField id="edit-role" value={role} onChange={setRole} />
        <div className="field checkbox">
          <input id="edit-active" type="checkbox" checked={isActive} onChange={(e) => setIsActive(e.target.checked)} />
          <label htmlFor="edit-active">Can sign in (active)</label>
        </div>
        {(role !== person.role || isActive !== person.isActive) && (
          <p className="muted">
            {isSelf ? 'Saving will sign you out' : `Saving will sign ${person.name} out`} so the change takes effect
            now.
          </p>
        )}
        {error && (
          <p className="error" role="alert">
            {error}
          </p>
        )}
        <div className="row">
          <button type="submit" className="primary" disabled={busy}>
            {busy ? 'Saving…' : 'Save changes'}
          </button>
          <button type="button" className="secondary" onClick={onClose}>
            Cancel
          </button>
        </div>
      </form>
    </section>
  );
}

function RoleField({ id, value, onChange }: { id: string; value: Role; onChange: (role: Role) => void }) {
  return (
    <div className="field">
      <label htmlFor={id}>Role</label>
      <select id={id} value={value} onChange={(e) => onChange(e.target.value as Role)} aria-describedby={`${id}-help`}>
        {roles.map((r) => (
          <option key={r.value} value={r.value}>
            {roleLabels[r.value]}
          </option>
        ))}
      </select>
      <p id={`${id}-help`} className="muted small">
        {roles.find((r) => r.value === value)?.help}
      </p>
    </div>
  );
}
