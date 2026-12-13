import { Fragment, useEffect, useMemo, useRef, useState, type FormEvent } from 'react';
import {
  api,
  can,
  errorMessage,
  formatDate,
  P,
  type Me,
  type PermissionArea,
  type PermissionCatalogue,
  type PermissionFeature,
  type RoleHistoryItem,
  type RoleMember,
  type StaffRoleDef,
  type StaffRolesResponse,
} from '../api';
import { EmptyState, useInlineConfirm } from './coreUi';
import { hiddenFor, menuFor } from './Shell';
import { Icon, type IconName } from './shellIcons';
import './staffRoles.css';

type Action = PermissionFeature['actions'][number];

const actionLabels: Record<Action, string> = { view: 'View', create: 'Create', edit: 'Edit', delete: 'Delete' };

const areaIcons: Record<string, IconName> = {
  customers: 'customers',
  trials: 'trials',
  billing: 'billing',
  support: 'support',
  calls: 'calls',
  technical: 'technical',
  knowledge: 'knowledge',
  marketing: 'marketing',
  gift: 'gift',
  admin: 'admin',
};

const key = (feature: string, action: Action) => `${feature}:${action}`;

/** Loads the catalogue and roles; `reload` after a change. */
export function useStaffRoles(enabled = true) {
  const [data, setData] = useState<StaffRolesResponse | null>(null);
  const [error, setError] = useState<string | null>(null);
  async function reload() {
    if (!enabled) return;
    setError(null);
    try {
      setData(await api<StaffRolesResponse>('/api/staff/roles'));
    } catch (e) {
      setError(errorMessage(e));
    }
  }
  useEffect(() => {
    void reload();
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [enabled]);
  return { data, error, reload };
}

/** "56 permissions in 6 of 9 areas". */
export function roleScope(r: StaffRoleDef): string {
  return `${plural(r.permissions.length, 'permission')} in ${r.areasUsed} of ${r.areasTotal} areas`;
}

// ---------- Permission maths (mirrors the API: Perms.Closure) ----------

/** The set plus everything it needs: create/edit/delete need view, and the catalogue's "needs". */
function closure(catalogue: PermissionCatalogue, keys: Iterable<string>): Set<string> {
  const views = new Set(
    catalogue.areas.flatMap((a) => a.features.filter((f) => f.actions.includes('view')).map((f) => key(f.key, 'view'))),
  );
  const out = new Set<string>();
  const queue = [...keys];
  while (queue.length) {
    const k = queue.pop()!;
    if (out.has(k)) continue;
    out.add(k);
    const [feature, action] = k.split(':');
    if (action !== 'view' && views.has(`${feature}:view`)) queue.push(`${feature}:view`);
    for (const n of catalogue.needs[k] ?? []) queue.push(n);
  }
  return out;
}

/** Turning one off also turns off everything that needs it. */
function withoutDependents(catalogue: PermissionCatalogue, keys: Set<string>, removed: string): Set<string> {
  const out = new Set(keys);
  out.delete(removed);
  let changed = true;
  while (changed) {
    changed = false;
    for (const k of [...out]) {
      if (![...closure(catalogue, [k])].every((x) => out.has(x))) {
        out.delete(k);
        changed = true;
      }
    }
  }
  return out;
}

function statusLine(feature: PermissionFeature, held: Action[]): { text: string; tone: 'ok' | 'none' } {
  if (held.length === 0) return { text: "No access. They won't see this.", tone: 'none' };
  if (held.length === feature.actions.length && feature.actions.length > 1)
    return { text: 'Full access: can do everything here.', tone: 'ok' };
  if (feature.actions.length === 1) return { text: 'Allowed.', tone: 'ok' };
  const words = held.map((a) => actionLabels[a].toLowerCase());
  const list = words.length === 1 ? words[0] : `${words.slice(0, -1).join(', ')} and ${words[words.length - 1]}`;
  return { text: `Can ${list}.`, tone: 'ok' };
}

function initial(name: string) {
  return name.trim().charAt(0).toUpperCase() || '?';
}

function plural(n: number, one: string, many = `${one}s`) {
  return `${n} ${n === 1 ? one : many}`;
}

// ---------- The tab ----------

type SubTab = 'permissions' | 'members' | 'preview' | 'history';

export function RolesPanel({
  me,
  data,
  error,
  reload,
  onPeopleChanged,
}: {
  me: Me;
  data: StaffRolesResponse | null;
  error: string | null;
  reload: () => Promise<void>;
  onPeopleChanged: () => void;
}) {
  const [selectedId, setSelectedId] = useState<string | null>(null);
  const [roleSearch, setRoleSearch] = useState('');
  const [dialog, setDialog] = useState<'new' | 'compare' | null>(null);
  const [message, setMessage] = useState<string | null>(null);

  if (error)
    return (
      <p className="error" role="alert">
        {error}
      </p>
    );
  if (!data)
    return (
      <p className="muted" role="status">
        Loading roles…
      </p>
    );

  const selected = data.roles.find((r) => r.id === selectedId) ?? data.roles[0] ?? null;
  const needle = roleSearch.trim().toLowerCase();
  const shownRoles = data.roles.filter((r) => !needle || r.name.toLowerCase().includes(needle));

  return (
    <div className="rp">
      <div className="rp-intro">
        <p>
          A role decides what someone can see and do. Pick a role to check or change it. Changes apply to everyone who
          has the role.
        </p>
        <div className="rp-intro-actions">
          <button
            type="button"
            className="secondary"
            aria-expanded={dialog === 'compare'}
            onClick={() => setDialog(dialog === 'compare' ? null : 'compare')}
          >
            <Icon name="compare" size={16} /> Compare roles
          </button>
          {can(me, P.rolesCreate) && (
            <button
              type="button"
              className="primary"
              aria-expanded={dialog === 'new'}
              onClick={() => setDialog(dialog === 'new' ? null : 'new')}
            >
              <Icon name="plus" size={16} /> New role
            </button>
          )}
        </div>
      </div>

      {message && (
        <p className="notice ok" role="status">
          {message}
        </p>
      )}

      {dialog === 'new' && (
        <NewRole
          data={data}
          onCancel={() => setDialog(null)}
          onCreated={async (role) => {
            setDialog(null);
            setMessage(`Created ${role.name}. Switch on what it should be allowed to do.`);
            await reload();
            setSelectedId(role.id);
          }}
        />
      )}
      {dialog === 'compare' && <CompareRoles data={data} onClose={() => setDialog(null)} />}

      <div className="rp-layout">
        <aside className="card rp-list" aria-label="Roles">
          <label className="rp-search">
            <Icon name="search" size={16} />
            <span className="visually-hidden">Search roles</span>
            <input
              type="search"
              placeholder="Search roles"
              value={roleSearch}
              onChange={(e) => setRoleSearch(e.target.value)}
            />
          </label>
          <ul>
            {shownRoles.map((r) => (
              <li key={r.id}>
                <button
                  type="button"
                  className="rp-role"
                  aria-current={selected?.id === r.id ? 'true' : undefined}
                  onClick={() => setSelectedId(r.id)}
                >
                  <span className="rp-avatar" aria-hidden="true">
                    {initial(r.name)}
                  </span>
                  <span className="rp-role-text">
                    <span className="rp-role-name">
                      <span className="rp-role-label">{r.name}</span>
                      <span className={`rp-badge${r.isBuiltIn ? '' : ' custom'}`}>
                        {r.isBuiltIn ? 'Standard' : 'Custom'}
                      </span>
                    </span>
                    <span className="rp-role-meta">
                      <Icon name="people" size={13} /> {plural(r.members, 'person', 'people')} · {r.accessLevel}
                    </span>
                    <span className="rp-bar" aria-hidden="true">
                      <span style={{ width: `${Math.round((r.permissions.length / data.catalogue.total) * 100)}%` }} />
                    </span>
                  </span>
                </button>
              </li>
            ))}
            {shownRoles.length === 0 && <li className="muted rp-none">No roles match.</li>}
          </ul>
        </aside>

        {selected && (
          <RoleDetail
            key={selected.id}
            me={me}
            data={data}
            role={selected}
            reload={reload}
            onPeopleChanged={onPeopleChanged}
            onDeleted={async (name) => {
              setMessage(`Removed ${name}.`);
              setSelectedId(null);
              await reload();
            }}
          />
        )}
      </div>
    </div>
  );
}

function RoleDetail({
  me,
  data,
  role,
  reload,
  onPeopleChanged,
  onDeleted,
}: {
  me: Me;
  data: StaffRolesResponse;
  role: StaffRoleDef;
  reload: () => Promise<void>;
  onPeopleChanged: () => void;
  onDeleted: (name: string) => Promise<void>;
}) {
  const [tab, setTab] = useState<SubTab>('permissions');
  const [members, setMembers] = useState<RoleMember[] | null>(null);
  const [draft, setDraft] = useState<Set<string>>(() => new Set(role.permissions));
  const [editingText, setEditingText] = useState(false);
  const [notice, setNotice] = useState<string | null>(null);
  const [problem, setProblem] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const [ask, confirmUi] = useInlineConfirm();
  const editable = can(me, P.rolesEdit);

  useEffect(() => {
    setDraft(new Set(role.permissions));
  }, [role.permissions]);

  useEffect(() => {
    api<{ role: StaffRoleDef; members: RoleMember[] }>(`/api/staff/roles/${role.id}`)
      .then((d) => setMembers(d.members))
      .catch(() => setMembers([]));
  }, [role.id, role.members]);

  const saved = useMemo(() => new Set(role.permissions), [role.permissions]);
  const changed = useMemo(
    () => new Set([...draft].filter((k) => !saved.has(k)).concat([...saved].filter((k) => !draft.has(k)))),
    [draft, saved],
  );

  async function save() {
    if (role.members > 0) {
      const ok = await ask(
        `This changes what ${plural(role.members, 'person', 'people')} can do, straight away. Save the changes to ${role.name}?`,
        { confirmLabel: 'Save changes' },
      );
      if (!ok) return;
    }
    setBusy(true);
    setProblem(null);
    try {
      const r = await api<{ role: StaffRoleDef; alsoTurnedOn: string[] }>(`/api/staff/roles/${role.id}/permissions`, {
        method: 'PUT',
        body: { permissions: [...draft] },
      });
      setNotice(
        r.alsoTurnedOn.length
          ? `Saved. Also turned on ${plural(r.alsoTurnedOn.length, 'permission')} those need.`
          : 'Saved.',
      );
      await reload();
      if (role.members > 0) onPeopleChanged();
    } catch (e) {
      setProblem(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  async function resetToStandard() {
    const ok = await ask(`Reset ${role.name} to its standard permissions? Changes made to it are undone.`, {
      confirmLabel: 'Reset to standard',
      danger: true,
    });
    if (!ok) return;
    try {
      await api(`/api/staff/roles/${role.id}/reset`, { method: 'POST' });
      setNotice(`${role.name} is back to standard.`);
      await reload();
    } catch (e) {
      setProblem(errorMessage(e));
    }
  }

  async function remove() {
    const ok = await ask(`Remove the role "${role.name}"? Nobody has it, so no one loses access.`, {
      confirmLabel: 'Remove role',
      danger: true,
    });
    if (!ok) return;
    try {
      await api(`/api/staff/roles/${role.id}`, { method: 'DELETE' });
      await onDeleted(role.name);
    } catch (e) {
      setProblem(errorMessage(e));
    }
  }

  return (
    <section className="card rp-detail" aria-labelledby="rp-role-heading">
      <header className="rp-head">
        <span className="rp-avatar large" aria-hidden="true">
          {initial(role.name)}
        </span>
        <div className="rp-head-text">
          {editingText ? (
            <RoleText
              role={role}
              onDone={async (changedText) => {
                setEditingText(false);
                if (changedText) await reload();
              }}
            />
          ) : (
            <>
              <h2 id="rp-role-heading">
                {role.name}
                <span className={`rp-badge${role.isBuiltIn ? '' : ' custom'}`}>
                  {role.isBuiltIn ? 'Standard' : 'Custom'}
                </span>
                {role.modified && <span className="rp-badge changed">Changed from standard</span>}
              </h2>
              {role.description && <p className="rp-desc">{role.description}</p>}
            </>
          )}
          <p className="rp-meta">
            <span>
              <Icon name="people" size={15} /> {plural(role.members, 'person', 'people')}{' '}
              {role.members === 1 ? 'has' : 'have'} this role
            </span>
            <span>
              <Icon name="shield" size={15} /> {roleScope(role)}
            </span>
            <span>
              <Icon name="history" size={15} /> Changed {formatDate(role.updatedUtc)}
            </span>
          </p>
        </div>
        {editable && !editingText && (
          <div className="rp-head-actions">
            <button type="button" className="secondary small-button" onClick={() => setEditingText(true)}>
              <Icon name="pencil" size={15} /> Rename
            </button>
            {role.isBuiltIn && role.modified && (
              <button type="button" className="secondary small-button" onClick={resetToStandard}>
                <Icon name="reset" size={15} /> Reset to standard
              </button>
            )}
            {!role.isBuiltIn && can(me, P.rolesDelete) && (
              <button
                type="button"
                className="secondary small-button danger"
                disabled={role.members > 0}
                title={role.members > 0 ? 'Give these people another role first' : undefined}
                onClick={remove}
              >
                <Icon name="trash" size={15} /> Remove
              </button>
            )}
          </div>
        )}
      </header>
      {confirmUi && <div className="rp-confirm">{confirmUi}</div>}
      {notice && (
        <p className="notice ok rp-notice" role="status">
          {notice}
        </p>
      )}
      {problem && (
        <p className="error rp-notice" role="alert">
          {problem}
        </p>
      )}

      <nav className="rp-tabs" aria-label={`${role.name} sections`}>
        {(
          [
            ['permissions', 'Permissions', 'shield'],
            ['members', 'Who has it', 'people'],
            ['preview', 'Preview', 'eye'],
            ['history', 'History', 'history'],
          ] as [SubTab, string, IconName][]
        ).map(([id, label, icon]) => (
          <button key={id} type="button" aria-current={tab === id ? 'page' : undefined} onClick={() => setTab(id)}>
            <Icon name={icon} size={15} /> {label}
            {id === 'members' && <span className="rp-count">{role.members}</span>}
          </button>
        ))}
      </nav>

      {tab === 'permissions' && (
        <PermissionsEditor
          me={me}
          catalogue={data.catalogue}
          role={role}
          draft={draft}
          saved={saved}
          changed={changed}
          editable={editable}
          onChange={setDraft}
        />
      )}
      {tab === 'members' && <Members members={members} />}
      {tab === 'preview' && <Preview role={role} permissions={[...draft]} changed={changed.size > 0} />}
      {tab === 'history' && <History roleId={role.id} updated={role.updatedUtc} />}

      {changed.size > 0 && (
        <div className="rp-savebar" role="region" aria-label="Unsaved changes">
          <span>
            <strong>{plural(changed.size, 'change')}</strong> not saved yet
            {role.members > 0 && <span className="muted"> · affects {plural(role.members, 'person', 'people')}</span>}
          </span>
          <span className="rp-savebar-actions">
            <button
              type="button"
              className="secondary"
              onClick={() => setDraft(new Set(role.permissions))}
              disabled={busy}
            >
              Discard
            </button>
            <button type="button" className="primary" onClick={save} disabled={busy}>
              {busy ? 'Saving…' : 'Save changes'}
            </button>
          </span>
        </div>
      )}
    </section>
  );
}

function RoleText({ role, onDone }: { role: StaffRoleDef; onDone: (changed: boolean) => void | Promise<void> }) {
  const [name, setName] = useState(role.name);
  const [description, setDescription] = useState(role.description);
  const [error, setError] = useState<string | null>(null);
  const field = useRef<HTMLInputElement>(null);
  useEffect(() => field.current?.focus(), []);

  async function submit(e: FormEvent) {
    e.preventDefault();
    try {
      await api(`/api/staff/roles/${role.id}`, { method: 'PUT', body: { name, description } });
      await onDone(true);
    } catch (err) {
      setError(errorMessage(err));
    }
  }

  return (
    <form className="rp-rename" onSubmit={submit}>
      <label className="visually-hidden" htmlFor="rp-name">
        Role name
      </label>
      <input id="rp-name" ref={field} required maxLength={60} value={name} onChange={(e) => setName(e.target.value)} />
      <label className="visually-hidden" htmlFor="rp-description">
        What this role is for
      </label>
      <input
        id="rp-description"
        maxLength={500}
        placeholder="What this role is for"
        value={description}
        onChange={(e) => setDescription(e.target.value)}
      />
      <button type="submit" className="primary small-button">
        Save
      </button>
      <button type="button" className="secondary small-button" onClick={() => onDone(false)}>
        Cancel
      </button>
      {error && (
        <p className="error" role="alert">
          {error}
        </p>
      )}
    </form>
  );
}

// ---------- Permissions tab ----------

function PermissionsEditor({
  me,
  catalogue,
  role,
  draft,
  saved,
  changed,
  editable,
  onChange,
}: {
  me: Me;
  catalogue: PermissionCatalogue;
  role: StaffRoleDef;
  draft: Set<string>;
  saved: Set<string>;
  changed: Set<string>;
  editable: boolean;
  onChange: (next: Set<string>) => void;
}) {
  const [search, setSearch] = useState('');
  const [filter, setFilter] = useState<'all' | 'allowed' | 'changed'>('all');
  const [open, setOpen] = useState<Set<string>>(() => new Set(catalogue.areas.slice(0, 1).map((a) => a.key)));
  const areaRefs = useRef<Record<string, HTMLElement | null>>({});
  const needle = search.trim().toLowerCase();
  const locked = new Set(role.locked);

  function featureMatches(area: PermissionArea, f: PermissionFeature) {
    if (needle && !`${area.name} ${f.name} ${f.description}`.toLowerCase().includes(needle)) return false;
    if (filter === 'allowed') return f.actions.some((a) => draft.has(key(f.key, a)));
    if (filter === 'changed') return f.actions.some((a) => changed.has(key(f.key, a)));
    return true;
  }

  function toggle(k: string) {
    if (draft.has(k)) onChange(withoutDependents(catalogue, draft, k));
    else onChange(closure(catalogue, [...draft, k]));
  }

  const filtering = needle !== '' || filter !== 'all';

  return (
    <div className="rp-perms">
      <div className="rp-toolbar">
        <label className="rp-search wide">
          <Icon name="search" size={16} />
          <span className="visually-hidden">Search permissions</span>
          <input
            type="search"
            placeholder="Search permissions, e.g. invoices, tickets, AI"
            value={search}
            onChange={(e) => setSearch(e.target.value)}
          />
        </label>
        <div className="rp-segment" role="group" aria-label="Show">
          {(['all', 'allowed', 'changed'] as const).map((f) => (
            <button key={f} type="button" aria-pressed={filter === f} onClick={() => setFilter(f)}>
              {f === 'all' ? 'All' : f === 'allowed' ? 'Allowed' : `Changed${changed.size ? ` (${changed.size})` : ''}`}
            </button>
          ))}
        </div>
      </div>

      <div className="rp-areachips">
        {catalogue.areas.map((a) => {
          const total = a.features.reduce((n, f) => n + f.actions.length, 0);
          const held = a.features.reduce((n, f) => n + f.actions.filter((x) => draft.has(key(f.key, x))).length, 0);
          return (
            <button
              key={a.key}
              type="button"
              className={`rp-areachip${held > 0 ? ' on' : ''}`}
              onClick={() => {
                setOpen((o) => new Set(o).add(a.key));
                requestAnimationFrame(() =>
                  areaRefs.current[a.key]?.scrollIntoView({ behavior: 'smooth', block: 'start' }),
                );
              }}
            >
              <Icon name={areaIcons[a.icon] ?? 'shield'} size={14} /> {a.name}{' '}
              <span className="rp-areachip-count">
                {held}/{total}
              </span>
            </button>
          );
        })}
      </div>

      <div className="rp-hint">
        <span>
          {editable
            ? 'Switch on what this role should be allowed to do. Turning something on also turns on what it needs.'
            : "You can look at this role's permissions. Changing them needs Roles and permissions (edit)."}
        </span>
        <span className="rp-hint-links">
          <button type="button" className="link" onClick={() => setOpen(new Set(catalogue.areas.map((a) => a.key)))}>
            Expand all
          </button>
          <button type="button" className="link" onClick={() => setOpen(new Set())}>
            Collapse all
          </button>
        </span>
      </div>

      {catalogue.areas.map((area) => {
        const features = area.features.filter((f) => featureMatches(area, f));
        if (filtering && features.length === 0) return null;
        const total = area.features.reduce((n, f) => n + f.actions.length, 0);
        const held = area.features.reduce((n, f) => n + f.actions.filter((x) => draft.has(key(f.key, x))).length, 0);
        const isOpen = filtering || open.has(area.key);
        const bodyId = `rp-area-${area.key}`;
        return (
          <section
            key={area.key}
            className="rp-area"
            ref={(el) => {
              areaRefs.current[area.key] = el;
            }}
          >
            <button
              type="button"
              className="rp-area-head"
              aria-expanded={isOpen}
              aria-controls={bodyId}
              onClick={() =>
                setOpen((o) => {
                  const n = new Set(o);
                  if (n.has(area.key)) n.delete(area.key);
                  else n.add(area.key);
                  return n;
                })
              }
            >
              <span className="rp-area-icon" aria-hidden="true">
                <Icon name={areaIcons[area.icon] ?? 'shield'} size={18} />
              </span>
              <span className="rp-area-text">
                <span className="rp-area-name">{area.name}</span>
                <span className="rp-area-desc">{area.description}</span>
              </span>
              <span className="rp-area-count">
                {held} of {total}
                <span className="rp-bar small" aria-hidden="true">
                  <span style={{ width: `${total ? Math.round((held / total) * 100) : 0}%` }} />
                </span>
              </span>
              <span className={`rp-chevron${isOpen ? ' open' : ''}`} aria-hidden="true">
                <Icon name="chevron-down" size={16} />
              </span>
            </button>
            {isOpen && (
              <ul id={bodyId} className="rp-features">
                {features.map((f) => {
                  const heldActions = f.actions.filter((a) => draft.has(key(f.key, a)));
                  const st = statusLine(f, heldActions);
                  return (
                    <li key={f.key} className="rp-feature">
                      <div className="rp-feature-text">
                        <span className="rp-feature-name">{f.name}</span>
                        <span className="rp-feature-desc">{f.description}</span>
                        <span className={`rp-status ${st.tone}`}>
                          <span className="rp-status-dot" aria-hidden="true">
                            {st.tone === 'ok' ? <Icon name="check" size={10} /> : '–'}
                          </span>
                          {st.text}
                        </span>
                      </div>
                      <div className="rp-pills" role="group" aria-label={`${f.name} permissions`}>
                        {(['view', 'create', 'edit', 'delete'] as Action[])
                          .filter((a) => f.actions.includes(a))
                          .map((a) => {
                            const k = key(f.key, a);
                            const on = draft.has(k);
                            const isLocked = locked.has(k) && on;
                            const notMine = !on && !can(me, k);
                            const disabled = !editable || isLocked || notMine;
                            return (
                              <button
                                key={a}
                                type="button"
                                className={`rp-pill${on ? ' on' : ''}`}
                                aria-pressed={on}
                                disabled={disabled}
                                title={
                                  isLocked
                                    ? `${role.name} always keeps this, so nobody is locked out.`
                                    : notMine && editable
                                      ? 'You can only give permissions you have yourself.'
                                      : undefined
                                }
                                onClick={() => toggle(k)}
                              >
                                <span className="rp-pill-box" aria-hidden="true">
                                  {on ? <Icon name={isLocked ? 'lock' : 'check'} size={11} /> : null}
                                </span>
                                {actionLabels[a]}
                                {changed.has(k) && (
                                  <span
                                    className="rp-pill-dot"
                                    title={saved.has(k) ? 'Turned off, not saved' : 'Turned on, not saved'}
                                  >
                                    <span className="visually-hidden"> (not saved)</span>
                                  </span>
                                )}
                              </button>
                            );
                          })}
                      </div>
                    </li>
                  );
                })}
              </ul>
            )}
          </section>
        );
      })}
      {filtering && catalogue.areas.every((a) => a.features.every((f) => !featureMatches(a, f))) && (
        <EmptyState title="No permissions match">
          <button
            type="button"
            className="secondary"
            onClick={() => {
              setSearch('');
              setFilter('all');
            }}
          >
            Show everything
          </button>
        </EmptyState>
      )}
    </div>
  );
}

// ---------- Other tabs ----------

function Members({ members }: { members: RoleMember[] | null }) {
  if (!members)
    return (
      <p className="muted rp-pad" role="status">
        Loading…
      </p>
    );
  if (members.length === 0)
    return (
      <EmptyState icon="staff" title="Nobody has this role yet">
        <p>Give it to someone on the Staff tab: Edit, then choose this role.</p>
      </EmptyState>
    );
  return (
    <table className="responsive rp-members">
      <thead>
        <tr>
          <th scope="col">Name</th>
          <th scope="col">Status</th>
          <th scope="col">Last sign-in</th>
        </tr>
      </thead>
      <tbody>
        {members.map((m) => (
          <tr key={m.id}>
            <td data-label="Name">
              <strong>{m.name}</strong>
              <br />
              <span className="muted small">{m.email}</span>
            </td>
            <td data-label="Status">
              <span className={`badge ${m.isActive ? 'ok' : 'bad'}`}>{m.isActive ? 'Active' : 'Inactive'}</span>
            </td>
            <td data-label="Last sign-in">
              {m.lastSignInUtc ? formatDate(m.lastSignInUtc) : <span className="muted">Never</span>}
            </td>
          </tr>
        ))}
      </tbody>
    </table>
  );
}

function Preview({ role, permissions, changed }: { role: StaffRoleDef; permissions: string[]; changed: boolean }) {
  const menu = menuFor(permissions);
  const hidden = hiddenFor(permissions);
  return (
    <div className="rp-preview rp-pad">
      <p className="muted">
        What someone with {role.name} sees in the menu{changed ? ', including your unsaved changes' : ''}.
      </p>
      <div className="rp-preview-grid">
        <div className="rp-phone" aria-label="Menu preview">
          {menu.map((g) => (
            <Fragment key={g.group}>
              <p className="rp-phone-group">{g.group}</p>
              {g.items.map((i) => (
                <p key={i.label} className="rp-phone-item">
                  {i.icon && <Icon name={i.icon} size={15} />} {i.label}
                </p>
              ))}
            </Fragment>
          ))}
        </div>
        <div>
          <h3>They won't see</h3>
          {hidden.length === 0 ? (
            <p className="muted">Nothing is hidden: every page is in their menu.</p>
          ) : (
            <ul className="rp-hidden">
              {hidden.map((h) => (
                <li key={h}>{h}</li>
              ))}
            </ul>
          )}
          <p className="muted small">
            Inside each page, buttons they can't use are hidden or read-only, and the server refuses them too.
          </p>
        </div>
      </div>
    </div>
  );
}

function History({ roleId, updated }: { roleId: string; updated: string }) {
  const [items, setItems] = useState<RoleHistoryItem[] | null>(null);
  useEffect(() => {
    api<{ items: RoleHistoryItem[] }>(`/api/staff/roles/${roleId}/history`)
      .then((r) => setItems(r.items))
      .catch(() => setItems([]));
  }, [roleId, updated]);
  if (!items)
    return (
      <p className="muted rp-pad" role="status">
        Loading…
      </p>
    );
  if (items.length === 0)
    return (
      <EmptyState icon="audit" title="No changes yet">
        <p>Every change to this role's name or permissions will be listed here.</p>
      </EmptyState>
    );
  return (
    <ol className="rp-history rp-pad">
      {items.map((h, i) => (
        <li key={i}>
          <span className="rp-history-when">{formatDate(h.occurredUtc)}</span>
          <span>
            <strong>{h.actorName ?? 'System'}</strong> {h.detail}
          </span>
        </li>
      ))}
    </ol>
  );
}

// ---------- New role and compare ----------

function NewRole({
  data,
  onCancel,
  onCreated,
}: {
  data: StaffRolesResponse;
  onCancel: () => void;
  onCreated: (role: StaffRoleDef) => void | Promise<void>;
}) {
  const [name, setName] = useState('');
  const [description, setDescription] = useState('');
  const [from, setFrom] = useState('');
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const field = useRef<HTMLInputElement>(null);
  useEffect(() => field.current?.focus(), []);

  async function submit(e: FormEvent) {
    e.preventDefault();
    setBusy(true);
    setError(null);
    try {
      const role = await api<StaffRoleDef>('/api/staff/roles', {
        method: 'POST',
        body: { name, description, copyFromId: from || null },
      });
      await onCreated(role);
    } catch (err) {
      setError(errorMessage(err));
    } finally {
      setBusy(false);
    }
  }

  return (
    <section className="card highlight rp-dialog" aria-labelledby="rp-new-heading">
      <h2 id="rp-new-heading">New role</h2>
      <form onSubmit={submit} className="rp-new-form">
        <div className="field">
          <label htmlFor="rp-new-name">Role name</label>
          <input
            id="rp-new-name"
            ref={field}
            required
            maxLength={60}
            placeholder="For example: Support lead"
            value={name}
            onChange={(e) => setName(e.target.value)}
          />
        </div>
        <div className="field">
          <label htmlFor="rp-new-desc">What this role is for</label>
          <input
            id="rp-new-desc"
            maxLength={500}
            placeholder="One line staff will recognise"
            value={description}
            onChange={(e) => setDescription(e.target.value)}
          />
        </div>
        <div className="field">
          <label htmlFor="rp-new-from">Start from</label>
          <select id="rp-new-from" value={from} onChange={(e) => setFrom(e.target.value)}>
            <option value="">Nothing switched on</option>
            {data.roles.map((r) => (
              <option key={r.id} value={r.id}>
                A copy of {r.name}
              </option>
            ))}
          </select>
        </div>
        {error && (
          <p className="error" role="alert">
            {error}
          </p>
        )}
        <div className="row">
          <button type="submit" className="primary" disabled={busy}>
            {busy ? 'Creating…' : 'Create role'}
          </button>
          <button type="button" className="secondary" onClick={onCancel}>
            Cancel
          </button>
        </div>
      </form>
    </section>
  );
}

function CompareRoles({ data, onClose }: { data: StaffRolesResponse; onClose: () => void }) {
  const [ids, setIds] = useState<string[]>(() => data.roles.slice(0, 3).map((r) => r.id));
  const [onlyDiff, setOnlyDiff] = useState(true);
  const picked = ids.map((id) => data.roles.find((r) => r.id === id)).filter((r): r is StaffRoleDef => !!r);

  return (
    <section className="card rp-dialog rp-compare" aria-labelledby="rp-compare-heading">
      <div className="rp-compare-head">
        <h2 id="rp-compare-heading">Compare roles</h2>
        <button type="button" className="secondary small-button" onClick={onClose}>
          <Icon name="close" size={15} /> Close
        </button>
      </div>
      <div className="rp-compare-pick">
        {[0, 1, 2].map((i) => (
          <div className="field" key={i}>
            <label htmlFor={`rp-cmp-${i}`}>Role {i + 1}</label>
            <select
              id={`rp-cmp-${i}`}
              value={ids[i] ?? ''}
              onChange={(e) =>
                setIds((now) => {
                  const next = [...now];
                  next[i] = e.target.value;
                  return next.filter(Boolean);
                })
              }
            >
              <option value="">{i < 2 ? 'Choose a role' : 'None'}</option>
              {data.roles.map((r) => (
                <option key={r.id} value={r.id}>
                  {r.name}
                </option>
              ))}
            </select>
          </div>
        ))}
        <label className="rp-check">
          <input type="checkbox" checked={onlyDiff} onChange={(e) => setOnlyDiff(e.target.checked)} /> Only show
          differences
        </label>
      </div>
      <div className="rp-compare-scroll">
        <table className="rp-compare-table">
          <thead>
            <tr>
              <th scope="col">Permission</th>
              {picked.map((r) => (
                <th scope="col" key={r.id}>
                  {r.name}
                  <span className="muted small"> · {r.permissions.length}</span>
                </th>
              ))}
            </tr>
          </thead>
          <tbody>
            {data.catalogue.areas.map((a) => {
              const rows = a.features.filter((f) => {
                if (!onlyDiff) return true;
                const sigs = picked.map((r) => f.actions.filter((x) => r.permissions.includes(key(f.key, x))).join());
                return new Set(sigs).size > 1;
              });
              if (rows.length === 0) return null;
              return (
                <Fragment key={a.key}>
                  <tr className="rp-compare-area">
                    <th colSpan={picked.length + 1} scope="colgroup">
                      {a.name}
                    </th>
                  </tr>
                  {rows.map((f) => (
                    <tr key={f.key}>
                      <th scope="row">{f.name}</th>
                      {picked.map((r) => {
                        const held = f.actions.filter((x) => r.permissions.includes(key(f.key, x)));
                        return (
                          <td key={r.id}>
                            {held.length === 0 ? (
                              <span className="muted">No access</span>
                            ) : (
                              <span className="rp-compare-held">
                                {held.map((x) => (
                                  <span key={x} className="rp-mini">
                                    <Icon name="check" size={11} /> {actionLabels[x]}
                                  </span>
                                ))}
                              </span>
                            )}
                          </td>
                        );
                      })}
                    </tr>
                  ))}
                </Fragment>
              );
            })}
          </tbody>
        </table>
      </div>
    </section>
  );
}
