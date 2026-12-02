// Support desk admin tabs: Assignment rules, Team, SLA targets and Categories. Admins and Platform Owners change them;
// Support (and Billing) can look.
import { useCallback, useEffect, useState, type FormEvent } from 'react';
import { api, errorMessage, formatDay, roleLabels, ticketSourceLabels, type SupportHours, type TicketSource } from '../api';
import {
  assignmentActionLabels,
  assignmentMethodLabels,
  severities,
  severityLabels,
  type AssignmentAction,
  type AssignmentMethod,
  type AssignmentRule,
  type DeskCategory,
  type SlaPolicy,
  type TeamMember,
} from './supportApi';

function ErrorLine({ error }: { error: string | null }) {
  return error ? (
    <p className="error" role="alert">
      {error}
    </p>
  ) : null;
}

function ReadOnlyNote({ canEdit }: { canEdit: boolean }) {
  return canEdit ? null : <p className="muted small">Only Admins and Platform Owners can change these.</p>;
}

function useList<T>(path: string) {
  const [items, setItems] = useState<T[] | null>(null);
  const [error, setError] = useState<string | null>(null);
  const load = useCallback(() => {
    api<{ items: T[] }>(path)
      .then((r) => {
        setItems(r.items);
        setError(null);
      })
      .catch((e) => setError(errorMessage(e)));
  }, [path]);
  useEffect(load, [load]);
  return { items, setItems, error, setError, load };
}

/** "600" minutes to "10 h"; with a business day, whole days read as "1 business day". */
function describeMinutes(minutes: number, businessDay: number | null): string {
  if (businessDay && minutes >= businessDay && minutes % businessDay === 0) {
    const d = minutes / businessDay;
    return `${d} business day${d === 1 ? '' : 's'}`;
  }
  if (minutes < 60) return `${minutes} min`;
  const h = Math.floor(minutes / 60);
  return minutes % 60 ? `${h} h ${minutes % 60} min` : `${h} h`;
}

// ---------- Assignment rules ----------

const emptyRule = {
  name: '',
  severity: '',
  category: '',
  module: '',
  planCode: '',
  source: '',
  action: 'team' as AssignmentAction,
  team: '',
  skill: '',
  staffId: '',
  method: 'skill-workload' as AssignmentMethod,
  isActive: true,
};

export function RulesView({ canEdit }: { canEdit: boolean }) {
  const { items, setItems, error, setError, load } = useList<AssignmentRule>('/api/support/assignment-rules');
  const [editing, setEditing] = useState<AssignmentRule | 'new' | null>(null);
  const [busy, setBusy] = useState(false);

  async function move(index: number, by: -1 | 1) {
    if (!items) return;
    const ids = items.map((r) => r.id);
    const [moved] = ids.splice(index, 1);
    ids.splice(index + by, 0, moved);
    setBusy(true);
    try {
      setItems((await api<{ items: AssignmentRule[] }>('/api/support/assignment-rules/order', { method: 'POST', body: { ids } })).items);
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  async function toggle(rule: AssignmentRule) {
    setBusy(true);
    try {
      setItems(
        (
          await api<{ items: AssignmentRule[] }>(`/api/support/assignment-rules/${rule.id}`, {
            method: 'PUT',
            body: { ...rule, isActive: !rule.isActive },
          })
        ).items,
      );
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  return (
    <section className="card" aria-labelledby="rules-heading">
      <div className="toolbar">
        <h2 id="rules-heading">Assignment rules</h2>
        {canEdit && !editing && (
          <button type="button" className="primary" onClick={() => setEditing('new')}>
            New rule
          </button>
        )}
      </div>
      <p className="muted small">
        New tickets (from Kavanii, chat and email) run through these rules from the top. The first rule whose conditions all
        match and that finds someone available assigns the ticket. People on leave, not active or at their limit are skipped.
        If no rule finds anyone, the ticket waits in the Unassigned queue. Every decision shows in the ticket&apos;s History.
      </p>
      <ReadOnlyNote canEdit={canEdit} />
      <ErrorLine error={error} />
      {editing && (
        <RuleForm
          key={editing === 'new' ? 'new' : editing.id}
          rule={editing === 'new' ? null : editing}
          onDone={() => {
            setEditing(null);
            load();
          }}
        />
      )}
      {!items && <p>Loading…</p>}
      {items && items.length === 0 && <p>No rules yet, so every new ticket waits in the Unassigned queue.</p>}
      {items && items.length > 0 && (
        <table className="responsive dk-table">
          <thead>
            <tr>
              <th scope="col">#</th>
              <th scope="col">Rule</th>
              <th scope="col">When</th>
              <th scope="col">Assign to</th>
              <th scope="col">Method</th>
              <th scope="col">In use</th>
              {canEdit && <th scope="col">Actions</th>}
            </tr>
          </thead>
          <tbody>
            {items.map((r, i) => (
              <tr key={r.id} className={r.isActive ? undefined : 'muted'}>
                <td data-label="#">{i + 1}</td>
                <td data-label="Rule">
                  <strong>{r.name}</strong>
                </td>
                <td data-label="When" className="break">
                  {[
                    r.severity && r.severity.toUpperCase(),
                    r.category && `category ${r.category}`,
                    r.module && `module ${r.module}`,
                    r.planCode && `plan ${r.planCode}`,
                    r.source && ticketSourceLabels[r.source as TicketSource],
                  ]
                    .filter(Boolean)
                    .join(', ') || 'Any ticket'}
                </td>
                <td data-label="Assign to">
                  {r.action === 'person'
                    ? (r.staffName ?? 'Someone no longer here')
                    : r.action === 'previous-owner'
                      ? 'Previous owner'
                      : [r.team && `Team ${r.team}`, r.skill && `skill ${r.skill}`].filter(Boolean).join(', ') || 'Any agent'}
                </td>
                <td data-label="Method">{r.action === 'person' ? '-' : assignmentMethodLabels[r.method]}</td>
                <td data-label="In use">{r.isActive ? 'Yes' : 'Turned off'}</td>
                {canEdit && (
                  <td data-label="Actions" className="actions">
                    <button type="button" className="link" disabled={busy || i === 0} onClick={() => move(i, -1)} aria-label={`Move ${r.name} up`}>
                      ↑
                    </button>
                    <button
                      type="button"
                      className="link"
                      disabled={busy || i === items.length - 1}
                      onClick={() => move(i, 1)}
                      aria-label={`Move ${r.name} down`}
                    >
                      ↓
                    </button>
                    <button type="button" className="link" onClick={() => setEditing(r)}>
                      Edit
                    </button>
                    <button type="button" className="link" disabled={busy} onClick={() => toggle(r)}>
                      {r.isActive ? 'Turn off' : 'Turn on'}
                    </button>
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

function RuleForm({ rule, onDone }: { rule: AssignmentRule | null; onDone: () => void }) {
  const [form, setForm] = useState(
    rule
      ? {
          name: rule.name,
          severity: rule.severity ?? '',
          category: rule.category ?? '',
          module: rule.module ?? '',
          planCode: rule.planCode ?? '',
          source: rule.source ?? '',
          action: rule.action,
          team: rule.team ?? '',
          skill: rule.skill ?? '',
          staffId: rule.staffId ?? '',
          method: rule.method,
          isActive: rule.isActive,
        }
      : emptyRule,
  );
  const [team, setTeam] = useState<TeamMember[]>([]);
  const [categories, setCategories] = useState<DeskCategory[]>([]);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    api<{ items: TeamMember[] }>('/api/support/team')
      .then((r) => setTeam(r.items))
      .catch(() => setTeam([]));
    api<{ items: DeskCategory[] }>('/api/support/categories')
      .then((r) => setCategories(r.items))
      .catch(() => setCategories([]));
  }, []);

  const set = (patch: Partial<typeof form>) => setForm((f) => ({ ...f, ...patch }));

  async function save(event: FormEvent) {
    event.preventDefault();
    setBusy(true);
    setError(null);
    try {
      await api(rule ? `/api/support/assignment-rules/${rule.id}` : '/api/support/assignment-rules', {
        method: rule ? 'PUT' : 'POST',
        body: { ...form, staffId: form.staffId || null },
      });
      onDone();
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  const teams = [...new Set(team.map((t) => t.team).filter(Boolean))] as string[];

  return (
    <form onSubmit={save} className="card highlight admin-form" aria-label={rule ? `Edit rule ${rule.name}` : 'New rule'}>
      <div className="field">
        <label htmlFor="rule-name">Name</label>
        <input id="rule-name" required maxLength={100} value={form.name} onChange={(e) => set({ name: e.target.value })} />
      </div>
      <fieldset>
        <legend>When the ticket has (leave blank for any)</legend>
        <div className="admin-grid">
          <div className="field">
            <label htmlFor="rule-sev">Severity</label>
            <select id="rule-sev" value={form.severity} onChange={(e) => set({ severity: e.target.value })}>
              <option value="">Any</option>
              {severities.map((s) => (
                <option key={s} value={s}>
                  {severityLabels[s]}
                </option>
              ))}
            </select>
          </div>
          <div className="field">
            <label htmlFor="rule-cat">Category</label>
            <select id="rule-cat" value={form.category} onChange={(e) => set({ category: e.target.value })}>
              <option value="">Any</option>
              {categories.map((c) => (
                <option key={c.key} value={c.key}>
                  {c.name}
                </option>
              ))}
            </select>
          </div>
          <div className="field">
            <label htmlFor="rule-module">Module</label>
            <input id="rule-module" maxLength={60} placeholder="For example Calendar" value={form.module} onChange={(e) => set({ module: e.target.value })} />
          </div>
          <div className="field">
            <label htmlFor="rule-plan">Plan</label>
            <input id="rule-plan" maxLength={40} placeholder="For example KAV102" value={form.planCode} onChange={(e) => set({ planCode: e.target.value })} />
          </div>
          <div className="field">
            <label htmlFor="rule-source">Source</label>
            <select id="rule-source" value={form.source} onChange={(e) => set({ source: e.target.value })}>
              <option value="">Any</option>
              {(Object.keys(ticketSourceLabels) as TicketSource[]).map((s) => (
                <option key={s} value={s}>
                  {ticketSourceLabels[s]}
                </option>
              ))}
            </select>
          </div>
        </div>
      </fieldset>
      <fieldset>
        <legend>Assign to</legend>
        <div className="admin-grid">
          <div className="field">
            <label htmlFor="rule-action">Who</label>
            <select id="rule-action" value={form.action} onChange={(e) => set({ action: e.target.value as AssignmentAction })}>
              {(Object.keys(assignmentActionLabels) as AssignmentAction[]).map((a) => (
                <option key={a} value={a}>
                  {assignmentActionLabels[a]}
                </option>
              ))}
            </select>
          </div>
          {form.action === 'person' ? (
            <div className="field">
              <label htmlFor="rule-person">Person</label>
              <select id="rule-person" required value={form.staffId} onChange={(e) => set({ staffId: e.target.value })}>
                <option value="">Choose…</option>
                {team.map((t) => (
                  <option key={t.staffId} value={t.staffId}>
                    {t.name}
                  </option>
                ))}
              </select>
            </div>
          ) : (
            <>
              <div className="field">
                <label htmlFor="rule-team">Team</label>
                <input id="rule-team" list="rule-teams" maxLength={60} placeholder="Any team" value={form.team} onChange={(e) => set({ team: e.target.value })} />
                <datalist id="rule-teams">
                  {teams.map((t) => (
                    <option key={t} value={t} />
                  ))}
                </datalist>
              </div>
              <div className="field">
                <label htmlFor="rule-skill">Skill</label>
                <input id="rule-skill" maxLength={40} placeholder="Any skill" value={form.skill} onChange={(e) => set({ skill: e.target.value })} />
              </div>
              <div className="field">
                <label htmlFor="rule-method">Method</label>
                <select id="rule-method" value={form.method} onChange={(e) => set({ method: e.target.value as AssignmentMethod })}>
                  {(Object.keys(assignmentMethodLabels) as AssignmentMethod[]).map((m) => (
                    <option key={m} value={m}>
                      {assignmentMethodLabels[m]}
                    </option>
                  ))}
                </select>
              </div>
            </>
          )}
        </div>
      </fieldset>
      <div className="field checkbox">
        <input id="rule-active" type="checkbox" checked={form.isActive} onChange={(e) => set({ isActive: e.target.checked })} />
        <label htmlFor="rule-active">In use</label>
      </div>
      <ErrorLine error={error} />
      <div className="row">
        <button type="submit" className="primary" disabled={busy}>
          {busy ? 'Saving…' : 'Save rule'}
        </button>
        <button type="button" className="secondary" onClick={onDone}>
          Cancel
        </button>
      </div>
    </form>
  );
}

// ---------- Team ----------

function toLocalDate(utc: string | null): string {
  if (!utc) return '';
  const d = new Date(utc);
  return `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}-${String(d.getDate()).padStart(2, '0')}`;
}

export function TeamView({ canEdit }: { canEdit: boolean }) {
  const { items, error, load } = useList<TeamMember>('/api/support/team');
  const [editing, setEditing] = useState<TeamMember | null>(null);

  return (
    <section className="card" aria-labelledby="team-heading">
      <h2 id="team-heading">Team</h2>
      <p className="muted small">
        Skills and teams decide who the assignment rules can choose. Someone on leave gets no new tickets, and their active
        tickets move to someone else straight away. The most open tickets is a limit for automatic assignment only.
      </p>
      <ReadOnlyNote canEdit={canEdit} />
      <ErrorLine error={error} />
      {editing && (
        <MemberForm
          key={editing.staffId}
          member={editing}
          onDone={() => {
            setEditing(null);
            load();
          }}
        />
      )}
      {!items && <p>Loading…</p>}
      {items && items.length === 0 && <p>No active Support or Admin staff.</p>}
      {items && items.length > 0 && (
        <table className="responsive dk-table">
          <thead>
            <tr>
              <th scope="col">Name</th>
              <th scope="col">Team</th>
              <th scope="col">Skills</th>
              <th scope="col">Open tickets</th>
              <th scope="col">Leave</th>
              {canEdit && <th scope="col">Actions</th>}
            </tr>
          </thead>
          <tbody>
            {items.map((m) => (
              <tr key={m.staffId}>
                <td data-label="Name">
                  <strong>{m.name}</strong> <span className="muted small">{roleLabels[m.role] ?? m.role}</span>
                </td>
                <td data-label="Team">
                  {m.team ?? <span className="muted">None</span>}
                  {m.isTeamLead && <span className="badge neutral"> Team lead</span>}
                </td>
                <td data-label="Skills" className="break">
                  {m.skills.length ? m.skills.join(', ') : <span className="muted">None</span>}
                </td>
                <td data-label="Open tickets">
                  {m.openTickets}
                  {m.maxOpenTickets !== null && <span className="muted"> of {m.maxOpenTickets}</span>}
                </td>
                <td data-label="Leave">
                  {m.onLeave ? (
                    <span className="badge warn">On leave until {formatDay(m.onLeaveUntilUtc)}</span>
                  ) : (
                    <span className="muted">Working</span>
                  )}
                </td>
                {canEdit && (
                  <td data-label="Actions" className="actions">
                    <button type="button" className="secondary" onClick={() => setEditing(m)}>
                      Edit
                    </button>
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

function MemberForm({ member, onDone }: { member: TeamMember; onDone: () => void }) {
  const [skills, setSkills] = useState(member.skills.join(', '));
  const [team, setTeam] = useState(member.team ?? '');
  const [lead, setLead] = useState(member.isTeamLead);
  const [max, setMax] = useState(member.maxOpenTickets?.toString() ?? '');
  const [leave, setLeave] = useState(member.onLeave ? toLocalDate(member.onLeaveUntilUtc) : '');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  async function save(event: FormEvent) {
    event.preventDefault();
    setBusy(true);
    setError(null);
    try {
      await api(`/api/support/team/${member.staffId}`, {
        method: 'PUT',
        body: {
          skills: skills.split(',').map((s) => s.trim()).filter(Boolean),
          team,
          isTeamLead: lead,
          maxOpenTickets: max ? parseInt(max, 10) : null,
          // Leave runs to the end of the chosen day, local time.
          onLeaveUntilUtc: leave ? new Date(`${leave}T23:59:59`).toISOString() : null,
        },
      });
      onDone();
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  return (
    <form onSubmit={save} className="card highlight admin-form" aria-label={`Edit ${member.name}`}>
      <h3>{member.name}</h3>
      <div className="admin-grid">
        <div className="field">
          <label htmlFor="m-team">Team</label>
          <input id="m-team" maxLength={60} value={team} onChange={(e) => setTeam(e.target.value)} />
        </div>
        <div className="field">
          <label htmlFor="m-skills">Skills (comma separated)</label>
          <input id="m-skills" placeholder="messaging, billing" value={skills} onChange={(e) => setSkills(e.target.value)} />
        </div>
        <div className="field">
          <label htmlFor="m-max">Most open tickets</label>
          <input id="m-max" type="number" min={1} max={500} placeholder="No limit" value={max} onChange={(e) => setMax(e.target.value)} />
        </div>
        <div className="field">
          <label htmlFor="m-leave">On leave until</label>
          <input id="m-leave" type="date" value={leave} onChange={(e) => setLeave(e.target.value)} />
        </div>
      </div>
      <div className="field checkbox">
        <input id="m-lead" type="checkbox" checked={lead} onChange={(e) => setLead(e.target.checked)} />
        <label htmlFor="m-lead">Team lead (escalations go to them)</label>
      </div>
      {leave && <p className="muted small">Saving moves their active tickets to someone else now.</p>}
      <ErrorLine error={error} />
      <div className="row">
        <button type="submit" className="primary" disabled={busy}>
          {busy ? 'Saving…' : 'Save'}
        </button>
        <button type="button" className="secondary" onClick={onDone}>
          Cancel
        </button>
      </div>
    </form>
  );
}

// ---------- SLA targets ----------

export function SlaView({ canEdit }: { canEdit: boolean }) {
  const [items, setItems] = useState<SlaPolicy[] | null>(null);
  const [hours, setHours] = useState<SupportHours | null>(null);
  const [day, setDay] = useState<number | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [editing, setEditing] = useState<SlaPolicy | 'new' | null>(null);
  const [confirming, setConfirming] = useState<string | null>(null);

  const load = useCallback(() => {
    api<{ items: SlaPolicy[]; businessHours: SupportHours; businessDayMinutes: number }>('/api/support/sla-policies')
      .then((r) => {
        setItems(r.items);
        setHours(r.businessHours);
        setDay(r.businessDayMinutes);
      })
      .catch((e) => setError(errorMessage(e)));
  }, []);
  useEffect(load, [load]);

  async function remove(p: SlaPolicy) {
    setConfirming(null);
    try {
      await api(`/api/support/sla-policies/${p.id}`, { method: 'DELETE' });
      load();
    } catch (e) {
      setError(errorMessage(e));
    }
  }

  return (
    <section className="card" aria-labelledby="sla-heading">
      <div className="toolbar">
        <h2 id="sla-heading">SLA targets</h2>
        {canEdit && !editing && (
          <button type="button" className="secondary" onClick={() => setEditing('new')}>
            Add targets for a plan
          </button>
        )}
      </div>
      <p className="muted small">
        Time to the first public reply and to resolution, by severity. Business hours: {hours?.text ?? '…'}
        {day ? ` (one business day is ${describeMinutes(day, null)})` : ''}. The clock stops while a ticket is Pending customer
        or Pending third party. Changes apply to new tickets and when a ticket&apos;s severity changes.
      </p>
      <ReadOnlyNote canEdit={canEdit} />
      <ErrorLine error={error} />
      {editing && (
        <SlaForm
          key={editing === 'new' ? 'new' : editing.id}
          policy={editing === 'new' ? null : editing}
          onDone={() => {
            setEditing(null);
            load();
          }}
        />
      )}
      {!items && <p>Loading…</p>}
      {items && (
        <table className="responsive dk-table">
          <thead>
            <tr>
              <th scope="col">Severity</th>
              <th scope="col">Plan</th>
              <th scope="col">Respond within</th>
              <th scope="col">Resolve within</th>
              <th scope="col">Clock</th>
              {canEdit && <th scope="col">Actions</th>}
            </tr>
          </thead>
          <tbody>
            {items.map((p) => (
              <tr key={p.id}>
                <td data-label="Severity">
                  <strong>{severityLabels[p.severity]}</strong>
                </td>
                <td data-label="Plan">{p.planCode ?? <span className="muted">Every plan</span>}</td>
                <td data-label="Respond within">{describeMinutes(p.respondMinutes, p.businessHoursOnly ? day : null)}</td>
                <td data-label="Resolve within">{describeMinutes(p.resolveMinutes, p.businessHoursOnly ? day : null)}</td>
                <td data-label="Clock">{p.businessHoursOnly ? 'Business hours' : '24x7'}</td>
                {canEdit && (
                  <td data-label="Actions" className="actions">
                    <button type="button" className="secondary" onClick={() => setEditing(p)}>
                      Edit
                    </button>
                    {p.planCode && confirming !== p.id && (
                      <button type="button" className="link" onClick={() => setConfirming(p.id)}>
                        Remove
                      </button>
                    )}
                    {p.planCode && confirming === p.id && (
                      <span className="dk-confirm" role="group" aria-label="Confirm removal">
                        <span>
                          Remove the {p.severity.toUpperCase()} targets for plan {p.planCode}?
                        </span>
                        <button type="button" className="danger small-button" onClick={() => remove(p)}>
                          Remove
                        </button>
                        <button type="button" className="secondary small-button" onClick={() => setConfirming(null)}>
                          Keep
                        </button>
                      </span>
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

function SlaForm({ policy, onDone }: { policy: SlaPolicy | null; onDone: () => void }) {
  const [severity, setSeverity] = useState<string>(policy?.severity ?? 's2');
  const [plan, setPlan] = useState(policy?.planCode ?? '');
  const [respond, setRespond] = useState(String(policy?.respondMinutes ?? 60));
  const [resolve, setResolve] = useState(String(policy?.resolveMinutes ?? 600));
  const [business, setBusiness] = useState(policy?.businessHoursOnly ?? true);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  async function save(event: FormEvent) {
    event.preventDefault();
    setBusy(true);
    setError(null);
    try {
      await api(policy ? `/api/support/sla-policies/${policy.id}` : '/api/support/sla-policies', {
        method: policy ? 'PUT' : 'POST',
        body: {
          severity,
          planCode: plan,
          respondMinutes: parseInt(respond, 10),
          resolveMinutes: parseInt(resolve, 10),
          businessHoursOnly: business,
        },
      });
      onDone();
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  return (
    <form onSubmit={save} className="card highlight admin-form" aria-label="SLA targets">
      <div className="admin-grid">
        <div className="field">
          <label htmlFor="sla-sev">Severity</label>
          <select id="sla-sev" value={severity} disabled={!!policy} onChange={(e) => setSeverity(e.target.value)}>
            {severities.map((s) => (
              <option key={s} value={s}>
                {severityLabels[s]}
              </option>
            ))}
          </select>
        </div>
        {!policy && (
          <div className="field">
            <label htmlFor="sla-plan">Plan code</label>
            <input id="sla-plan" required maxLength={40} placeholder="KAV102" value={plan} onChange={(e) => setPlan(e.target.value)} />
          </div>
        )}
        <div className="field">
          <label htmlFor="sla-respond">Respond within (minutes)</label>
          <input id="sla-respond" type="number" min={1} required value={respond} onChange={(e) => setRespond(e.target.value)} />
        </div>
        <div className="field">
          <label htmlFor="sla-resolve">Resolve within (minutes)</label>
          <input id="sla-resolve" type="number" min={1} required value={resolve} onChange={(e) => setResolve(e.target.value)} />
        </div>
      </div>
      <div className="field checkbox">
        <input id="sla-business" type="checkbox" checked={business} onChange={(e) => setBusiness(e.target.checked)} />
        <label htmlFor="sla-business">Count business hours only (untick for 24x7)</label>
      </div>
      <ErrorLine error={error} />
      <div className="row">
        <button type="submit" className="primary" disabled={busy}>
          {busy ? 'Saving…' : 'Save targets'}
        </button>
        <button type="button" className="secondary" onClick={onDone}>
          Cancel
        </button>
      </div>
    </form>
  );
}

// ---------- Categories ----------

export function CategoriesView({ canEdit }: { canEdit: boolean }) {
  const { items, error, load } = useList<DeskCategory>('/api/support/categories?all=true');
  const [editing, setEditing] = useState<DeskCategory | 'new' | null>(null);

  return (
    <section className="card" aria-labelledby="cat-heading">
      <div className="toolbar">
        <h2 id="cat-heading">Categories</h2>
        {canEdit && !editing && (
          <button type="button" className="primary" onClick={() => setEditing('new')}>
            New category
          </button>
        )}
      </div>
      <p className="muted small">
        The desk&apos;s own categories (separate from the category the customer picks in Kavanii). The keywords drive the
        suggested category on each ticket, and assignment rules can use the category.
      </p>
      <ReadOnlyNote canEdit={canEdit} />
      <ErrorLine error={error} />
      {editing && (
        <CategoryForm
          key={editing === 'new' ? 'new' : editing.id}
          category={editing === 'new' ? null : editing}
          onDone={() => {
            setEditing(null);
            load();
          }}
        />
      )}
      {!items && <p>Loading…</p>}
      {items && (
        <table className="responsive dk-table">
          <thead>
            <tr>
              <th scope="col">Name</th>
              <th scope="col">Keywords</th>
              <th scope="col">In use</th>
              {canEdit && <th scope="col">Actions</th>}
            </tr>
          </thead>
          <tbody>
            {items.map((c) => (
              <tr key={c.id}>
                <td data-label="Name">
                  <strong>{c.name}</strong>
                </td>
                <td data-label="Keywords" className="break">
                  {c.keywords ? c.keywords.split(',').join(', ') : <span className="muted">None</span>}
                </td>
                <td data-label="In use">{c.isActive ? 'Yes' : 'Turned off'}</td>
                {canEdit && (
                  <td data-label="Actions" className="actions">
                    <button type="button" className="secondary" onClick={() => setEditing(c)}>
                      Edit
                    </button>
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

function CategoryForm({ category, onDone }: { category: DeskCategory | null; onDone: () => void }) {
  const [name, setName] = useState(category?.name ?? '');
  const [keywords, setKeywords] = useState(category?.keywords?.split(',').join(', ') ?? '');
  const [order, setOrder] = useState(String(category?.order ?? ''));
  const [active, setActive] = useState(category?.isActive ?? true);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  async function save(event: FormEvent) {
    event.preventDefault();
    setBusy(true);
    setError(null);
    try {
      await api(category ? `/api/support/categories/${category.id}` : '/api/support/categories', {
        method: category ? 'PUT' : 'POST',
        body: { name, keywords, order: order ? parseInt(order, 10) : null, isActive: active },
      });
      onDone();
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  return (
    <form onSubmit={save} className="card highlight admin-form" aria-label={category ? `Edit ${category.name}` : 'New category'}>
      <div className="admin-grid">
        <div className="field">
          <label htmlFor="cat-name">Name</label>
          <input id="cat-name" required maxLength={60} value={name} onChange={(e) => setName(e.target.value)} />
        </div>
        <div className="field">
          <label htmlFor="cat-order">Order</label>
          <input id="cat-order" type="number" value={order} onChange={(e) => setOrder(e.target.value)} />
        </div>
      </div>
      <div className="field">
        <label htmlFor="cat-keywords">Keywords (comma separated)</label>
        <textarea id="cat-keywords" rows={3} value={keywords} onChange={(e) => setKeywords(e.target.value)} />
      </div>
      <div className="field checkbox">
        <input id="cat-active" type="checkbox" checked={active} onChange={(e) => setActive(e.target.checked)} />
        <label htmlFor="cat-active">In use</label>
      </div>
      <ErrorLine error={error} />
      <div className="row">
        <button type="submit" className="primary" disabled={busy}>
          {busy ? 'Saving…' : 'Save category'}
        </button>
        <button type="button" className="secondary" onClick={onDone}>
          Cancel
        </button>
      </div>
    </form>
  );
}
