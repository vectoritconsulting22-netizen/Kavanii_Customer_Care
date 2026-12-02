import { Fragment, useEffect, useRef, useState, type FormEvent } from 'react';
import { api, errorMessage, formatDate, type CreatedStaff, type Me, type Role, type StaffMember, roleLabels } from '../api';
import {
  EmptyState,
  FilterChips,
  PageHeader,
  SearchBox,
  SkeletonRows,
  SortHeader,
  useInlineConfirm,
  useSort,
} from './coreUi';
import { initialsOf } from './customersContacts';

type StatusKey = 'active' | 'setup' | 'blocked';

/** The status badge for a person, and which filter chip it belongs to. */
function staffStatus(p: StaffMember): { label: string; tone: 'ok' | 'warn' | 'bad'; key: StatusKey } {
  if (!p.isActive) return { label: 'Inactive', tone: 'bad', key: 'blocked' };
  if (p.lockedUntilUtc && new Date(p.lockedUntilUtc) > new Date()) return { label: 'Locked', tone: 'bad', key: 'blocked' };
  if (p.mustChangePassword && p.temporaryPasswordExpiresUtc && new Date(p.temporaryPasswordExpiresUtc) <= new Date())
    return { label: 'Temporary password expired', tone: 'bad', key: 'blocked' };
  if (p.mfaEnabled && !p.mustChangePassword) return { label: 'Active', tone: 'ok', key: 'active' };
  if (p.mfaEnabled) return { label: 'New password needed', tone: 'warn', key: 'setup' };
  return { label: 'MFA not set up', tone: 'warn', key: 'setup' };
}

type SortKey = 'name' | 'role' | 'signin';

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
  const [adding, setAdding] = useState(false);
  const [search, setSearch] = useState('');
  const [roleFilter, setRoleFilter] = useState('');
  const [statusFilter, setStatusFilter] = useState('');
  const { sort, toggle } = useSort<SortKey>('name');
  const [ask, confirmUi] = useInlineConfirm();
  const [confirmingId, setConfirmingId] = useState<string | null>(null);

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
    setConfirmingId(person.id);
    const ok = await ask(
      `Give ${person.name} a new temporary password?\n\nTheir current password stops working, they are signed out everywhere, and they must choose their own password after signing in.`,
      { confirmLabel: 'Make a new password', danger: true },
    );
    setConfirmingId(null);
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
    setConfirmingId(person.id);
    const ok = await ask(
      `Reset MFA for ${person.name}?\n\nThey will be signed out everywhere and must set up their authenticator app again at next sign-in.`,
      { confirmLabel: 'Reset MFA', danger: true },
    );
    setConfirmingId(null);
    if (!ok) return;
    try {
      await api(`/api/staff/${person.id}/reset-mfa`, { method: 'POST' });
      setMessage(`MFA reset for ${person.name}. They will set it up again at next sign-in.`);
      await load();
    } catch (e) {
      setMessage(errorMessage(e));
    }
  }

  const needle = search.trim().toLowerCase();
  const shown = (staff ?? [])
    .filter(
      (p) =>
        (!needle || p.name.toLowerCase().includes(needle) || p.email.toLowerCase().includes(needle)) &&
        (!roleFilter || p.role === roleFilter) &&
        (!statusFilter || staffStatus(p).key === statusFilter),
    )
    .sort((a, b) => {
      const dir = sort.dir === 'asc' ? 1 : -1;
      if (sort.key === 'role') return dir * roleLabels[a.role].localeCompare(roleLabels[b.role]) || a.name.localeCompare(b.name);
      if (sort.key === 'signin')
        return dir * ((a.lastSignInUtc ? Date.parse(a.lastSignInUtc) : 0) - (b.lastSignInUtc ? Date.parse(b.lastSignInUtc) : 0));
      return dir * a.name.localeCompare(b.name);
    });
  const countOf = (key: StatusKey) => (staff ?? []).filter((p) => staffStatus(p).key === key).length;
  const filtering = needle !== '' || roleFilter !== '' || statusFilter !== '';

  return (
    <>
      <PageHeader
        title="Staff"
        sub="Kavanii staff who can sign in to the Back Office. Everyone must use MFA."
        actions={
          !created && (
            <button type="button" className="primary" aria-expanded={adding} onClick={() => setAdding((a) => !a)}>
              {adding ? 'Close the form' : 'Add a staff member'}
            </button>
          )
        }
      />

      {message && (
        <p className="notice ok staff-message" role="status">
          {message}
        </p>
      )}

      {created ? (
        <TemporaryPassword created={created} onDone={() => setCreated(null)} />
      ) : (
        adding && (
          <AddStaff
            onCancel={() => setAdding(false)}
            onCreated={async (result) => {
              setCreated(result);
              setAdding(false);
              setMessage(null);
              await load();
            }}
          />
        )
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

      <section className="card core-table-card" aria-labelledby="staff-list-heading">
        <div className="core-card-pad">
          <h2 id="staff-list-heading" className="staff-title">
            Everyone
          </h2>
        </div>
        <div className="core-toolbar" role="search" aria-label="Filter staff">
          <SearchBox
            id="staff-search"
            label="Filter staff by name or email"
            placeholder="Filter by name or email"
            value={search}
            onChange={setSearch}
          />
          <div className="core-select">
            <label htmlFor="staff-role-filter">Role</label>
            <select id="staff-role-filter" value={roleFilter} onChange={(e) => setRoleFilter(e.target.value)}>
              <option value="">All roles</option>
              {roles.map((r) => (
                <option key={r.value} value={r.value}>
                  {roleLabels[r.value]}
                </option>
              ))}
            </select>
          </div>
          <FilterChips
            label="Status"
            value={statusFilter}
            onChange={setStatusFilter}
            options={[
              { value: '', label: 'All', count: staff?.length ?? null },
              { value: 'active', label: 'Active', count: staff ? countOf('active') : null },
              { value: 'setup', label: 'Needs set-up', count: staff ? countOf('setup') : null },
              { value: 'blocked', label: 'Inactive or locked', count: staff ? countOf('blocked') : null },
            ]}
          />
          {staff && filtering && (
            <p className="core-toolbar-end" role="status">
              Showing {shown.length} of {staff.length}
            </p>
          )}
        </div>
        {loadError && (
          <p className="error" role="alert">
            {loadError}
          </p>
        )}
        {!staff && !loadError && (
          <p className="visually-hidden" role="status">
            Loading staff…
          </p>
        )}
        {staff && shown.length === 0 && (
          <EmptyState icon="staff" title={filtering ? 'Nobody matches' : 'No staff yet'}>
            {filtering ? (
              <button
                type="button"
                className="secondary"
                onClick={() => {
                  setSearch('');
                  setRoleFilter('');
                  setStatusFilter('');
                }}
              >
                Clear filters
              </button>
            ) : (
              <p>Use Add a staff member to give someone access.</p>
            )}
          </EmptyState>
        )}
        {(!staff || shown.length > 0) && (
          <table className="responsive core-table staff-table">
            <thead>
              <tr>
                <SortHeader label="Name" sortKey="name" sort={sort} onSort={toggle} />
                <SortHeader label="Role" sortKey="role" sort={sort} onSort={toggle} />
                <th scope="col">Status</th>
                <SortHeader label="Last sign-in" sortKey="signin" sort={sort} onSort={toggle} />
                <th scope="col">
                  <span className="visually-hidden">Actions</span>
                </th>
              </tr>
            </thead>
            {!staff ? (
              <SkeletonRows columns={5} rows={5} />
            ) : (
              <tbody>
                {shown.map((p) => {
                  const st = staffStatus(p);
                  return (
                    <Fragment key={p.id}>
                      <tr className={editing?.id === p.id ? 'staff-editing' : undefined}>
                        <td data-label="Name">
                          <div className="staff-person">
                            <span className="staff-avatar" aria-hidden="true">
                              {initialsOf(p.name)}
                            </span>
                            <div>
                              <strong>{p.name}</strong>
                              {p.id === me.id && <span className="badge info staff-you">You</span>}
                              <br />
                              <span className="muted break small">{p.email}</span>
                            </div>
                          </div>
                        </td>
                        <td data-label="Role">{roleLabels[p.role]}</td>
                        <td data-label="Status">
                          <span className={`badge ${st.tone}`}>{st.label}</span>
                        </td>
                        <td data-label="Last sign-in">
                          {p.lastSignInUtc ? formatDate(p.lastSignInUtc) : <span className="muted">Never</span>}
                        </td>
                        <td data-label="Actions" className="actions staff-actions">
                          <button
                            type="button"
                            className="secondary"
                            onClick={() => {
                              setEditing(p);
                              setAdding(false);
                            }}
                          >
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
                      {confirmingId === p.id && confirmUi && (
                        <tr className="staff-confirm-row">
                          <td colSpan={5}>{confirmUi}</td>
                        </tr>
                      )}
                    </Fragment>
                  );
                })}
              </tbody>
            )}
          </table>
        )}
      </section>
    </>
  );
}

function AddStaff({
  onCreated,
  onCancel,
}: {
  onCreated: (created: CreatedStaff) => void | Promise<void>;
  onCancel: () => void;
}) {
  const nameField = useRef<HTMLInputElement>(null);
  useEffect(() => nameField.current?.focus(), []);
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
    <section className="card highlight" aria-labelledby="add-heading">
      <h2 id="add-heading">Add a staff member</h2>
      <p className="muted small">They get a temporary password to sign in with, then choose their own and set up MFA.</p>
      <form onSubmit={submit} className="grid-form">
        <div className="field">
          <label htmlFor="new-name">Full name</label>
          <input
            id="new-name"
            ref={nameField}
            required
            maxLength={200}
            value={name}
            onChange={(e) => setName(e.target.value)}
          />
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
        <div className="row">
          <button type="submit" className="primary" disabled={busy}>
            {busy ? 'Adding…' : 'Add and create a temporary password'}
          </button>
          <button type="button" className="secondary" onClick={onCancel}>
            Cancel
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
