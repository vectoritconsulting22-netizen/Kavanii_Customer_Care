// Campaign briefs (with the approval gate), the Campaign Studio wizard, the content board and one item's page.
import { useEffect, useMemo, useState, type FormEvent, type ReactNode } from 'react';
import { errorMessage, formatDate, formatDay, isAdminLike, type Me } from '../api';
import { FilterChips, useInlineConfirm } from './coreUi';
import { RepurposePanel } from './marketingCalendar';
import { getOwners, type Connections } from './marketingApi';
import { MediaPicker } from './marketingMedia';
import { RankingCheckCard } from './marketingRanking';
import { EmptyState, ErrorText, Icon, Skeleton, useDebounced, useLoad } from './marketingShared';
import {
  checkDraft,
  contentModeLabels,
  contentModes,
  createPackage,
  createProgram,
  draftProgramWithAi,
  getDefaultImage,
  getProgram,
  getPrograms,
  getStudioItem,
  getStudioItemSchema,
  getStudioItems,
  getStudioSettings,
  itemStatusLabels,
  itemTone,
  modeLabels,
  packageAction,
  programAction,
  publishStudioItem,
  programStatusLabels,
  programTone,
  queueStudioItem,
  scheduleStudioItem,
  setProgramImage,
  setStudioItemImage,
  studioChannelLabels,
  studioChannels,
  studioItemAction,
  updateProgram,
  updateStudioItem,
  updateStudioSettings,
  type CheckResult,
  type ItemFields,
  type MediaImage,
  type PackageInput,
  type Program,
  type ProgramDetail,
  type ProgramInput,
  type StudioChannel,
  type StudioCheck,
  type StudioItemDetail,
  type StudioItemSummary,
  type ContentMode,
} from './marketingStudioApi';
import { ManualPostCard } from './marketingManualPost';
import { LivePreview } from './marketingStudioPreview';
import './studio.css';

const money = new Intl.NumberFormat('en-AU', { style: 'currency', currency: 'AUD', maximumFractionDigits: 0 });

function Fact({ label, children }: { label: string; children: ReactNode }) {
  return (
    <div className="st-fact">
      <dt>{label}</dt>
      <dd>{children || <span className="muted">Not set</span>}</dd>
    </div>
  );
}

function ChannelTags({ channels }: { channels: StudioChannel[] }) {
  if (channels.length === 0) return <span className="muted small">No channels yet</span>;
  return (
    <span className="st-badges">
      {channels.map((c) => (
        <span key={c} className="badge neutral">
          {studioChannelLabels[c]}
        </span>
      ))}
    </span>
  );
}

export function ChecksList({ checks, empty = 'All checks pass.' }: { checks: StudioCheck[]; empty?: string }) {
  if (checks.length === 0)
    return (
      <p className="st-checks-ok">
        <Icon name="check" size={16} /> {empty}
      </p>
    );
  const sorted = [...checks].sort((a, b) => (a.level === b.level ? 0 : a.level === 'error' ? -1 : 1));
  return (
    <ul className="st-checks">
      {sorted.map((c, i) => (
        <li key={`${c.id}-${i}`} className={c.level}>
          <span className={`badge ${c.level === 'error' ? 'bad' : 'warn'}`}>
            {c.level === 'error' ? 'Must fix' : 'Warning'}
          </span>
          <span>{c.message}</span>
        </li>
      ))}
    </ul>
  );
}

function CheckBadges({ errors, warnings }: { errors: number; warnings: number }) {
  if (errors === 0 && warnings === 0) return <span className="badge ok">Checks pass</span>;
  return (
    <>
      {errors > 0 && <span className="badge bad">{errors} to fix</span>}
      {warnings > 0 && (
        <span className="badge warn">
          {warnings} {warnings === 1 ? 'warning' : 'warnings'}
        </span>
      )}
    </>
  );
}

// ================= Campaigns =================

export function ProgramsTab({
  me,
  conn,
  manage,
  rest,
}: {
  me: Me;
  conn: Connections;
  manage: boolean;
  rest: string[];
}) {
  const [id, sub] = rest;
  if (id && sub === 'studio') return <StudioWizard programId={id} conn={conn} />;
  if (id) return <ProgramView id={id} me={me} manage={manage} />;
  return <ProgramList manage={manage} />;
}

function ProgramList({ manage }: { manage: boolean }) {
  const [status, setStatus] = useState('');
  const list = useLoad(() => getPrograms(status || undefined).then((r) => r.items), [status]);
  const [adding, setAdding] = useState(false);
  const [aiDraft, setAiDraft] = useState(false);
  const [rules, setRules] = useState(false);
  const opened = (d: ProgramDetail) => {
    window.location.hash = `#/marketing/programs/${d.campaign.id}`;
  };

  return (
    <section aria-labelledby="mkt-programs">
      <div className="gx-section-head">
        <div>
          <h2 id="mkt-programs">Campaigns</h2>
          <p>
            Let AI create the campaign from a goal, or write the brief yourself. Either way it’s approved by a person
            before any content is made, and pausing stops all new work.
          </p>
        </div>
        <div className="row">
          <button type="button" className="secondary" aria-expanded={rules} onClick={() => setRules(!rules)}>
            Content rules
          </button>
          {manage && (
            <button
              type="button"
              className="secondary"
              aria-expanded={adding}
              onClick={() => {
                setAdding(!adding);
                setAiDraft(false);
              }}
            >
              {adding ? 'Close' : 'Write it yourself'}
            </button>
          )}
          {manage && (
            <button
              type="button"
              className="primary"
              aria-expanded={aiDraft}
              onClick={() => {
                setAiDraft(!aiDraft);
                setAdding(false);
              }}
            >
              {aiDraft ? 'Close' : 'Create with AI'}
            </button>
          )}
        </div>
      </div>
      {rules && <GovernanceCard manage={manage} />}
      {aiDraft && <AiCampaignForm onSaved={opened} onCancel={() => setAiDraft(false)} />}
      {adding && <ProgramForm onSaved={opened} onCancel={() => setAdding(false)} />}
      <div className="gx-toolbar">
        <FilterChips
          label="Show campaigns"
          value={status}
          onChange={setStatus}
          options={[
            { value: '', label: 'Active' },
            { value: 'draft', label: 'Draft' },
            { value: 'submitted', label: 'Waiting for approval' },
            { value: 'approved', label: 'Approved' },
            { value: 'paused', label: 'Paused' },
            { value: 'rejected', label: 'Rejected' },
            { value: 'archived', label: 'Archived' },
          ]}
        />
      </div>
      <ErrorText error={list.error} />
      {!list.data && !list.error && <Skeleton rows={4} variant="table" label="Loading campaigns…" />}
      {list.data?.length === 0 && (
        <EmptyState
          icon="send"
          title={status ? 'No campaigns with this status' : 'No campaigns yet'}
          text={
            manage
              ? 'Start with a brief: what it’s for, who it’s for and which channels to use.'
              : 'Marketing hasn’t started any campaigns yet.'
          }
          action={
            manage && !status ? (
              <button type="button" className="primary" onClick={() => setAiDraft(true)}>
                Create with AI
              </button>
            ) : undefined
          }
        />
      )}
      {list.data && list.data.length > 0 && (
        <table className="responsive card">
          <thead>
            <tr>
              <th scope="col">Campaign</th>
              <th scope="col">Channels</th>
              <th scope="col">Status</th>
              <th scope="col">Content</th>
              <th scope="col">Dates</th>
            </tr>
          </thead>
          <tbody>
            {list.data.map((p) => {
              const total = Object.values(p.itemCounts).reduce((a, b) => a + b, 0);
              return (
                <tr key={p.id}>
                  <td data-label="Campaign">
                    <a href={`#/marketing/programs/${p.id}`}>{p.name}</a>
                    {p.aiDrafted && <span className="badge info st-ai-badge">AI-created</span>}
                    {p.objective && <div className="muted small">{p.objective.slice(0, 100)}</div>}
                    {p.contentMode && <div className="muted small">{contentModeLabels[p.contentMode]}</div>}
                  </td>
                  <td data-label="Channels">
                    <ChannelTags channels={p.channels} />
                  </td>
                  <td data-label="Status">
                    <span className={`badge ${programTone[p.displayStatus]}`}>
                      {programStatusLabels[p.displayStatus]}
                    </span>
                  </td>
                  <td data-label="Content">
                    {total === 0 ? (
                      <span className="muted small">None yet</span>
                    ) : (
                      `${total} ${total === 1 ? 'piece' : 'pieces'}`
                    )}
                  </td>
                  <td data-label="Dates" className="small">
                    {p.startDate ? `${formatDay(p.startDate)} to ${formatDay(p.endDate, 'open')}` : '—'}
                  </td>
                </tr>
              );
            })}
          </tbody>
        </table>
      )}
    </section>
  );
}

function toInput(p?: Program): ProgramInput {
  return {
    name: p?.name ?? '',
    objective: p?.objective ?? '',
    offer: p?.offer ?? '',
    audience: p?.audience ?? '',
    budget: p?.budget ?? null,
    startDate: p?.startDate ?? '',
    endDate: p?.endDate ?? '',
    targetConversion: p?.targetConversion ?? '',
    callToAction: p?.callToAction ?? '',
    landingUrl: p?.landingUrl ?? '',
    ownerId: p?.ownerId ?? null,
    channels: p?.channels ?? [],
    contentMode: p?.contentMode ?? 'ai-full',
    plan: p?.plan ?? '',
    imagePrompt: p?.imagePrompt ?? '',
  };
}

/** The three ways content gets made, as radio cards. Shared by the brief and the AI form. */
function ContentModePicker({
  name,
  value,
  onChange,
}: {
  name: string;
  value: ContentMode | null | undefined;
  onChange: (m: ContentMode) => void;
}) {
  return (
    <fieldset className="span2 st-mode-set">
      <legend>How is the content made?</legend>
      <div className="st-mode-grid">
        {contentModes.map((m) => (
          <label key={m.id} className={`st-mode ${value === m.id ? 'selected' : ''}`}>
            <input type="radio" name={name} value={m.id} checked={value === m.id} onChange={() => onChange(m.id)} />
            <span>
              <strong>{m.title}</strong>
              <span className="muted small">{m.text}</span>
            </span>
          </label>
        ))}
      </div>
    </fieldset>
  );
}

/** "Create with AI": a goal in, a full draft brief and plan out (still needs approval). */
function AiCampaignForm({ onSaved, onCancel }: { onSaved: (d: ProgramDetail) => void; onCancel: () => void }) {
  const [goal, setGoal] = useState('');
  const [mode, setMode] = useState<ContentMode>('ai-full');
  const [channels, setChannels] = useState<StudioChannel[]>([]);
  const [budget, setBudget] = useState<number | null>(null);
  const [startDate, setStartDate] = useState('');
  const [endDate, setEndDate] = useState('');
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const toggle = (c: StudioChannel) =>
    setChannels(channels.includes(c) ? channels.filter((x) => x !== c) : [...channels, c]);

  async function submit(e: FormEvent) {
    e.preventDefault();
    setError(null);
    setBusy(true);
    try {
      onSaved(
        await draftProgramWithAi({
          goal,
          contentMode: mode,
          channels: channels.length ? channels : undefined,
          budget,
          startDate: startDate || null,
          endDate: endDate || null,
        }),
      );
    } catch (err) {
      setError(errorMessage(err));
    } finally {
      setBusy(false);
    }
  }

  return (
    <form className="card st-brief-form" onSubmit={submit} aria-busy={busy}>
      <h3 className="st-card-title">Create a campaign with AI</h3>
      <p className="muted small">
        Say what you want to achieve. AI drafts the name, objective, audience, channels, call to action, a graphic idea
        and a week-by-week plan. It’s saved as a draft for you to check, change and send for approval. Only what you
        type here goes to the AI: no lead or customer details.
      </p>
      <div className="st-form-grid">
        <div className="field span2">
          <label htmlFor="ai-goal">Goal</label>
          <textarea
            id="ai-goal"
            required
            minLength={10}
            maxLength={2000}
            rows={3}
            value={goal}
            placeholder="For example: get 30 physio clinics in Queensland to book a demo of online bookings before March"
            onChange={(e) => setGoal(e.target.value)}
          />
        </div>
        <ContentModePicker name="ai-mode" value={mode} onChange={setMode} />
        <fieldset className="span2 st-channel-set">
          <legend>Channels (optional)</legend>
          <div className="gx-pills">
            {studioChannels.map((c) => (
              <button
                key={c}
                type="button"
                className="gx-pill"
                aria-pressed={channels.includes(c)}
                onClick={() => toggle(c)}
              >
                {studioChannelLabels[c]}
              </button>
            ))}
          </div>
          <p className="muted small">Leave them all off and AI chooses.</p>
        </fieldset>
        <div className="field">
          <label htmlFor="ai-budget">Budget (AUD, optional)</label>
          <input
            id="ai-budget"
            type="number"
            min={0}
            step={1}
            inputMode="decimal"
            value={budget ?? ''}
            onChange={(e) => setBudget(e.target.value === '' ? null : Number(e.target.value))}
          />
        </div>
        <div className="field">
          <label htmlFor="ai-start">Start date (optional)</label>
          <input id="ai-start" type="date" value={startDate} onChange={(e) => setStartDate(e.target.value)} />
        </div>
        <div className="field">
          <label htmlFor="ai-end">End date (optional)</label>
          <input
            id="ai-end"
            type="date"
            min={startDate || undefined}
            value={endDate}
            onChange={(e) => setEndDate(e.target.value)}
          />
        </div>
      </div>
      <ErrorText error={error} />
      <div className="row">
        <button type="submit" className="primary" disabled={busy || goal.trim().length < 10}>
          {busy ? 'AI is planning the campaign…' : 'Create the campaign'}
        </button>
        <button type="button" className="secondary" onClick={onCancel} disabled={busy}>
          Cancel
        </button>
      </div>
    </form>
  );
}

function ProgramForm({
  program,
  onSaved,
  onCancel,
}: {
  program?: Program;
  onSaved: (d: ProgramDetail) => void;
  onCancel: () => void;
}) {
  const [form, setForm] = useState<ProgramInput>(toInput(program));
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const owners = useLoad(() => getOwners().then((r) => r.items), []);
  const set = (patch: Partial<ProgramInput>) => setForm({ ...form, ...patch });
  const toggle = (c: StudioChannel) =>
    set({ channels: form.channels.includes(c) ? form.channels.filter((x) => x !== c) : [...form.channels, c] });

  async function submit(e: FormEvent) {
    e.preventDefault();
    setError(null);
    if (form.endDate && form.startDate && form.endDate < form.startDate) {
      setError('The end date must be on or after the start date.');
      return;
    }
    setBusy(true);
    const body: ProgramInput = {
      ...form,
      startDate: form.startDate || null,
      endDate: form.endDate || null,
      landingUrl: form.landingUrl?.trim() || null,
      plan: form.plan?.trim() || null,
      imagePrompt: form.imagePrompt?.trim() || null,
    };
    try {
      onSaved(program ? await updateProgram(program.id, body) : await createProgram(body));
    } catch (err) {
      setError(errorMessage(err));
    } finally {
      setBusy(false);
    }
  }

  return (
    <form className="card st-brief-form" onSubmit={submit}>
      <h3 className="st-card-title">{program ? 'Edit the brief' : 'New campaign brief'}</h3>
      {program && program.status !== 'draft' && (
        <p className="notice warn small">
          Saving changes sends this campaign back to draft. It will need approving again.
        </p>
      )}
      <div className="st-form-grid">
        <div className="field span2">
          <label htmlFor="pf-name">Name</label>
          <input
            id="pf-name"
            required
            maxLength={200}
            value={form.name}
            onChange={(e) => set({ name: e.target.value })}
          />
        </div>
        <div className="field span2">
          <label htmlFor="pf-objective">Objective</label>
          <textarea
            id="pf-objective"
            rows={2}
            maxLength={2000}
            value={form.objective ?? ''}
            placeholder="What should this campaign achieve?"
            onChange={(e) => set({ objective: e.target.value })}
          />
        </div>
        <div className="field">
          <label htmlFor="pf-offer">Product or offer</label>
          <input
            id="pf-offer"
            maxLength={500}
            value={form.offer ?? ''}
            onChange={(e) => set({ offer: e.target.value })}
          />
        </div>
        <div className="field">
          <label htmlFor="pf-audience">Audience or segment</label>
          <input
            id="pf-audience"
            maxLength={1000}
            value={form.audience ?? ''}
            placeholder="For example: physio practice owners in NSW"
            onChange={(e) => set({ audience: e.target.value })}
          />
        </div>
        <div className="field">
          <label htmlFor="pf-budget">Budget (AUD)</label>
          <input
            id="pf-budget"
            type="number"
            min={0}
            step={1}
            inputMode="decimal"
            value={form.budget ?? ''}
            onChange={(e) => set({ budget: e.target.value === '' ? null : Number(e.target.value) })}
          />
        </div>
        <div className="field">
          <label htmlFor="pf-owner">Owner</label>
          <select id="pf-owner" value={form.ownerId ?? ''} onChange={(e) => set({ ownerId: e.target.value || null })}>
            <option value="">No owner</option>
            {owners.data?.map((o) => (
              <option key={o.id} value={o.id}>
                {o.name}
              </option>
            ))}
          </select>
        </div>
        <div className="field">
          <label htmlFor="pf-start">Start date</label>
          <input
            id="pf-start"
            type="date"
            value={form.startDate ?? ''}
            onChange={(e) => set({ startDate: e.target.value })}
          />
        </div>
        <div className="field">
          <label htmlFor="pf-end">End date</label>
          <input
            id="pf-end"
            type="date"
            min={form.startDate || undefined}
            value={form.endDate ?? ''}
            onChange={(e) => set({ endDate: e.target.value })}
          />
        </div>
        <div className="field">
          <label htmlFor="pf-target">Target conversion</label>
          <input
            id="pf-target"
            maxLength={500}
            value={form.targetConversion ?? ''}
            placeholder="For example: 20 demo bookings"
            onChange={(e) => set({ targetConversion: e.target.value })}
          />
        </div>
        <div className="field">
          <label htmlFor="pf-cta">Call to action</label>
          <input
            id="pf-cta"
            maxLength={200}
            value={form.callToAction ?? ''}
            placeholder="Book a demo"
            onChange={(e) => set({ callToAction: e.target.value })}
          />
        </div>
        <div className="field span2">
          <label htmlFor="pf-landing">Landing page</label>
          <input
            id="pf-landing"
            type="url"
            maxLength={500}
            value={form.landingUrl ?? ''}
            placeholder="https://kavanii.com.au/…"
            onChange={(e) => set({ landingUrl: e.target.value })}
          />
        </div>
        <fieldset className="span2 st-channel-set">
          <legend>Channels</legend>
          <div className="gx-pills">
            {studioChannels.map((c) => (
              <button
                key={c}
                type="button"
                className="gx-pill"
                aria-pressed={form.channels.includes(c)}
                onClick={() => toggle(c)}
              >
                {studioChannelLabels[c]}
              </button>
            ))}
          </div>
          <p className="muted small">Choose at least one before you submit it for approval.</p>
        </fieldset>
        <ContentModePicker name="pf-mode" value={form.contentMode} onChange={(m) => set({ contentMode: m })} />
        {form.contentMode === 'ai-full' && (
          <div className="field span2">
            <label htmlFor="pf-image-prompt">Graphic idea for AI (optional)</label>
            <textarea
              id="pf-image-prompt"
              rows={2}
              maxLength={1000}
              value={form.imagePrompt ?? ''}
              placeholder="What the AI graphic should show. No words, logos, real people or patients."
              onChange={(e) => set({ imagePrompt: e.target.value })}
            />
          </div>
        )}
        <div className="field span2">
          <label htmlFor="pf-plan">Plan (optional)</label>
          <textarea
            id="pf-plan"
            rows={6}
            maxLength={8000}
            value={form.plan ?? ''}
            placeholder="Key messages, timeline and the idea for each channel."
            onChange={(e) => set({ plan: e.target.value })}
          />
        </div>
      </div>
      <ErrorText error={error} />
      <div className="row">
        <button type="submit" className="primary" disabled={busy}>
          {busy ? 'Saving…' : program ? 'Save changes' : 'Save as draft'}
        </button>
        <button type="button" className="secondary" onClick={onCancel}>
          Cancel
        </button>
      </div>
    </form>
  );
}

function ProgramView({ id, me, manage }: { id: string; me: Me; manage: boolean }) {
  const { data, setData, error, reload } = useLoad(() => getProgram(id), [id]);
  const [editing, setEditing] = useState(false);
  const [message, setMessage] = useState<string | null>(null);
  const [actionError, setActionError] = useState<string | null>(null);
  const [reason, setReason] = useState('');
  const [rejecting, setRejecting] = useState<'campaign' | 'package' | null>(null);
  const [pickImage, setPickImage] = useState(false);
  const [ask, confirmUi] = useInlineConfirm();

  if (error) return <ErrorText error={error} />;
  if (!data) return <Skeleton rows={5} label="Loading campaign…" />;
  const p = data.campaign;
  const archived = p.status === 'archived';
  const inReview = data.items.filter((i) => i.status === 'in-review').length;
  const drafts = data.items.filter((i) => i.status === 'draft' || i.status === 'rejected').length;
  const missing = p.channels.filter((c) => !data.items.some((i) => i.channel === c && i.status !== 'cancelled'));

  async function run(action: () => Promise<ProgramDetail>, done: string) {
    setActionError(null);
    setMessage(null);
    try {
      setData(await action());
      setMessage(done);
    } catch (e) {
      setActionError(errorMessage(e));
    }
  }

  async function archive() {
    const ok = await ask(
      `Archive “${p.name}”?\n\nIt stays in the history but can’t be changed. Content waiting for approval is cancelled.`,
      { confirmLabel: 'Archive campaign', danger: true },
    );
    if (ok) await run(() => programAction(id, 'archive'), 'Campaign archived.');
  }

  async function reject() {
    const target = rejecting;
    setRejecting(null);
    if (target === 'campaign')
      await run(
        () => programAction(id, 'reject', reason),
        'Campaign rejected. The author can change it and submit again.',
      );
    else await run(() => packageAction(id, 'reject', reason), 'Changes asked for on the package.');
    setReason('');
  }

  return (
    <section aria-labelledby="st-program-title">
      <a className="gx-back" href="#/marketing/programs">
        <Icon name="back" size={16} /> All campaigns
      </a>
      <div className="gx-section-head">
        <div>
          <h2 id="st-program-title">
            {p.name}{' '}
            <span className={`badge ${programTone[p.displayStatus]}`}>{programStatusLabels[p.displayStatus]}</span>
          </h2>
          <p>
            {p.status === 'draft' && 'Draft brief. Submit it for approval when it’s ready.'}
            {p.status === 'submitted' && `Waiting for approval (submitted by ${p.submittedByName}).`}
            {p.status === 'approved' && !p.paused && `Approved by ${p.approvedByName}. You can make and queue content.`}
            {p.paused &&
              `Paused${p.pausedReason ? `: ${p.pausedReason}` : ''}. Nothing new can be made, scheduled or queued.`}
            {p.status === 'rejected' &&
              `Rejected${p.rejectedReason ? `: ${p.rejectedReason}` : ''}. Change the brief and submit it again.`}
            {archived && 'Archived. Kept for history; it can’t be changed.'}
          </p>
        </div>
        {manage && !archived && (
          <div className="row">
            {(p.status === 'draft' || p.status === 'rejected') && (
              <button
                type="button"
                className="primary"
                onClick={() => void run(() => programAction(id, 'submit'), 'Submitted for approval.')}
              >
                Submit for approval
              </button>
            )}
            {p.status === 'submitted' && data.canApprove && (
              <button
                type="button"
                className="primary"
                onClick={() => void run(() => programAction(id, 'approve'), 'Campaign approved.')}
              >
                Approve
              </button>
            )}
            {p.status === 'submitted' && (
              <button type="button" className="secondary" onClick={() => setRejecting('campaign')}>
                Reject
              </button>
            )}
            {p.status === 'approved' && !p.paused && missing.length > 0 && (
              <a className="core-button primary" href={`#/marketing/programs/${id}/studio`}>
                <Icon name="sparkles" size={16} /> Open Campaign Studio
              </a>
            )}
            {p.paused ? (
              <button
                type="button"
                className="secondary"
                onClick={() => void run(() => programAction(id, 'resume'), 'Campaign resumed.')}
              >
                Resume
              </button>
            ) : (
              <button
                type="button"
                className="secondary"
                onClick={() =>
                  void run(() => programAction(id, 'pause', ''), 'Campaign paused. Nothing new can be queued.')
                }
              >
                <Icon name="pause" size={16} /> Pause
              </button>
            )}
            <button type="button" className="secondary" aria-expanded={editing} onClick={() => setEditing(!editing)}>
              <Icon name="edit" size={16} /> Edit brief
            </button>
            {isAdminLike(me) && (
              <button type="button" className="danger" onClick={() => void archive()}>
                Archive
              </button>
            )}
          </div>
        )}
      </div>
      {confirmUi}
      {p.status === 'submitted' && data.approveBlockedReason && manage && (
        <p className="muted small">{data.approveBlockedReason}</p>
      )}
      {message && (
        <p className="notice ok" role="status">
          {message}
        </p>
      )}
      <ErrorText error={actionError} />
      {rejecting && (
        <div className="card st-reason">
          <div className="field">
            <label htmlFor="st-reason">What needs to change? (optional)</label>
            <textarea
              id="st-reason"
              rows={2}
              maxLength={1000}
              value={reason}
              onChange={(e) => setReason(e.target.value)}
            />
          </div>
          <div className="row">
            <button type="button" className="danger" onClick={() => void reject()}>
              {rejecting === 'campaign' ? 'Reject campaign' : 'Ask for changes'}
            </button>
            <button type="button" className="secondary" onClick={() => setRejecting(null)}>
              Cancel
            </button>
          </div>
        </div>
      )}
      {editing && (
        <ProgramForm
          program={p}
          onSaved={(d) => {
            setData(d);
            setEditing(false);
            setMessage(
              p.status === 'draft' ? 'Brief saved.' : 'Brief saved. It’s back in draft and needs approving again.',
            );
          }}
          onCancel={() => setEditing(false)}
        />
      )}
      <div className="st-two">
        <div className="card">
          <h3 className="st-card-title">Brief</h3>
          <dl className="st-facts">
            <Fact label="Objective">{p.objective}</Fact>
            <Fact label="Product or offer">{p.offer}</Fact>
            <Fact label="Audience">{p.audience}</Fact>
            <Fact label="Budget">{p.budget != null ? money.format(p.budget) : null}</Fact>
            <Fact label="Dates">
              {p.startDate ? `${formatDay(p.startDate)} to ${formatDay(p.endDate, 'open')}` : null}
            </Fact>
            <Fact label="Target conversion">{p.targetConversion}</Fact>
            <Fact label="Call to action">{p.callToAction}</Fact>
            <Fact label="Landing page">
              {p.landingUrl && (
                <a href={p.landingUrl} target="_blank" rel="noreferrer noopener">
                  {p.landingUrl}
                </a>
              )}
            </Fact>
            <Fact label="Owner">{p.ownerName}</Fact>
            <Fact label="Channels">
              <ChannelTags channels={p.channels} />
            </Fact>
            <Fact label="Tracking name">
              <code>{p.slug}</code>
            </Fact>
            <Fact label="Content">{p.contentMode ? contentModeLabels[p.contentMode] : 'Chosen each time'}</Fact>
            {p.contentMode === 'ai-full' && <Fact label="Graphic idea">{p.imagePrompt}</Fact>}
          </dl>
          {p.aiDrafted && (
            <p className="notice small">
              AI created this brief from a goal. Check it and change anything before you send it for approval.
            </p>
          )}
          {p.plan && (
            <details className="st-plan" open={p.status === 'draft'}>
              <summary>Campaign plan</summary>
              <div className="st-plan-text">{p.plan}</div>
            </details>
          )}
          <p className="muted small">
            Approval rule: someone other than the person who submitted it must approve it. Admins and Platform Owners
            can approve their own.
          </p>
        </div>
        <div className="card">
          <h3 className="st-card-title">Package graphic</h3>
          {p.imageUrl ? (
            <img className="st-package-img" src={p.imageUrl} alt="The graphic shared by this campaign's content" />
          ) : (
            <p className="muted small">No graphic chosen. Instagram content needs one.</p>
          )}
          {manage && !archived && (
            <>
              <button
                type="button"
                className="secondary"
                aria-expanded={pickImage}
                onClick={() => setPickImage(!pickImage)}
              >
                {pickImage ? 'Close' : 'Change graphic'}
              </button>
              {pickImage && (
                <>
                  <p className="muted small">
                    Changing it updates every piece of content; approved pieces go back to review.
                  </p>
                  <MediaPicker
                    value={p.imageId}
                    onChange={(img) => {
                      setPickImage(false);
                      void run(() => setProgramImage(id, img?.id ?? null), 'Package graphic changed.');
                    }}
                  />
                </>
              )}
            </>
          )}
        </div>
      </div>

      <div className="gx-section-head st-subsection">
        <div>
          <h3>Content package</h3>
          <p>One piece per channel. Errors in the checks block approval; warnings don’t.</p>
        </div>
        {manage && !archived && data.items.length > 0 && (
          <div className="row">
            {drafts > 0 && (
              <button
                type="button"
                className="secondary"
                onClick={() => void run(() => packageAction(id, 'submit'), 'Package sent for review.')}
              >
                Send all for review
              </button>
            )}
            {inReview > 0 && (
              <>
                <button
                  type="button"
                  className="primary"
                  onClick={() => void run(() => packageAction(id, 'approve'), 'Package approved.')}
                >
                  Approve all ({inReview})
                </button>
                <button type="button" className="secondary" onClick={() => setRejecting('package')}>
                  Ask for changes
                </button>
              </>
            )}
          </div>
        )}
      </div>
      {data.items.length === 0 ? (
        <EmptyState
          icon="edit"
          title="No content yet"
          text={
            p.status === 'approved' && !p.paused
              ? 'Open the Campaign Studio to make a draft for each channel.'
              : 'Content can be made once the campaign is approved (and not paused).'
          }
          action={
            manage && p.status === 'approved' && !p.paused ? (
              <a className="core-button primary" href={`#/marketing/programs/${id}/studio`}>
                Open Campaign Studio
              </a>
            ) : undefined
          }
        />
      ) : (
        <ItemCards items={data.items} />
      )}
      <button type="button" className="link small" onClick={reload}>
        Refresh
      </button>
    </section>
  );
}

function ItemCards({ items }: { items: StudioItemSummary[] }) {
  return (
    <ul className="st-board">
      {items.map((i) => (
        <li key={i.id}>
          <a className="st-card" href={`#/marketing/board/${i.id}`}>
            <span className="st-card-thumb">
              {i.imageUrl ? (
                <img src={i.imageUrl} alt={i.imageAlt ?? ''} loading="lazy" />
              ) : (
                <span className="muted small">No image</span>
              )}
            </span>
            <span className="st-card-body">
              <span className="st-card-top">
                <strong>{studioChannelLabels[i.channel]}</strong>
                <span className={`badge ${itemTone[i.status]}`}>{itemStatusLabels[i.status]}</span>
              </span>
              <span className="st-card-headline">{i.headline || i.snippet || 'No text yet'}</span>
              <span className="muted small">
                {i.programName} · {modeLabels[i.mode]} · v{i.version}
                {i.scheduledUtc && ` · ${formatDate(i.scheduledUtc)}`}
              </span>
              <span className="st-badges">
                <CheckBadges errors={i.errors} warnings={i.warnings} />
              </span>
            </span>
          </a>
        </li>
      ))}
    </ul>
  );
}

// ================= Governance =================

function GovernanceCard({ manage }: { manage: boolean }) {
  const { data, setData, error } = useLoad(getStudioSettings, []);
  const [form, setForm] = useState<{ disclaimer: string; forbidden: string; max: number } | null>(null);
  const [message, setMessage] = useState<string | null>(null);
  const [saveError, setSaveError] = useState<string | null>(null);
  useEffect(() => {
    if (data && !form)
      setForm({ disclaimer: data.disclaimer ?? '', forbidden: data.forbiddenTerms ?? '', max: data.maxHashtags });
  }, [data, form]);
  if (error) return <ErrorText error={error} />;
  if (!data || !form) return <Skeleton rows={3} label="Loading content rules…" />;

  async function save(e: FormEvent) {
    e.preventDefault();
    setSaveError(null);
    try {
      const s = await updateStudioSettings({
        disclaimer: form!.disclaimer || null,
        forbiddenTerms: form!.forbidden || null,
        maxHashtags: form!.max,
      });
      setData(s);
      setMessage('Content rules saved. They apply to every check from now on.');
    } catch (err) {
      setSaveError(errorMessage(err));
    }
  }

  return (
    <form className="card st-rules" onSubmit={save}>
      <h3 className="st-card-title">Content rules</h3>
      <p className="small">
        Every piece of content is checked against these automatically (no AI involved). Words that always need backing
        up and are flagged: {data.claimWords.join(', ')}.
      </p>
      <div className="st-form-grid">
        <div className="field span2">
          <label htmlFor="gv-disclaimer">Required disclaimer</label>
          <input
            id="gv-disclaimer"
            maxLength={500}
            disabled={!manage}
            value={form.disclaimer}
            placeholder="Leave empty if none is needed"
            onChange={(e) => setForm({ ...form, disclaimer: e.target.value })}
          />
          <span className="muted small">
            AI copy gets it added automatically; your own copy is flagged if it’s missing. Not used for SMS and ads.
          </span>
        </div>
        <div className="field">
          <label htmlFor="gv-forbidden">Words never to use (one per line)</label>
          <textarea
            id="gv-forbidden"
            rows={4}
            maxLength={4000}
            disabled={!manage}
            value={form.forbidden}
            onChange={(e) => setForm({ ...form, forbidden: e.target.value })}
          />
        </div>
        <div className="field">
          <label htmlFor="gv-max">Most hashtags before a warning</label>
          <input
            id="gv-max"
            type="number"
            min={0}
            max={30}
            disabled={!manage}
            value={form.max}
            onChange={(e) => setForm({ ...form, max: Number(e.target.value) })}
          />
        </div>
      </div>
      {message && <p className="notice ok small">{message}</p>}
      <ErrorText error={saveError} />
      {manage ? (
        <button type="submit" className="primary">
          Save rules
        </button>
      ) : (
        <p className="muted small">Only Marketing, Admin and Platform Owner can change these.</p>
      )}
      {data.updatedBy && (
        <p className="muted small">
          Last changed by {data.updatedBy}, {formatDate(data.updatedUtc)}.
        </p>
      )}
    </form>
  );
}

// ================= Campaign Studio wizard =================

type Approach = 'all-mine' | 'my-graphics' | 'ai-design' | 'all-ai';

const approaches: { id: Approach; title: string; text: string; copy: 'user' | 'ai'; image: 'user' | 'ai' }[] = [
  {
    id: 'all-mine',
    title: 'I bring it all',
    text: 'You write the copy and choose the graphic. AI can suggest, never replace.',
    copy: 'user',
    image: 'user',
  },
  {
    id: 'my-graphics',
    title: 'I bring the graphics',
    text: 'AI writes the copy for each channel; you choose the graphic.',
    copy: 'ai',
    image: 'user',
  },
  {
    id: 'ai-design',
    title: 'I write, AI designs',
    text: 'You write the copy; AI makes the graphic.',
    copy: 'user',
    image: 'ai',
  },
  {
    id: 'all-ai',
    title: 'AI creates it all',
    text: 'AI writes the copy and makes the graphic. You review everything.',
    copy: 'ai',
    image: 'ai',
  },
];

/** The approach a campaign's content mode allows (all of them when the campaign leaves it open). */
const approachesFor: Record<ContentMode, Approach[]> = {
  'ai-full': ['all-ai'],
  'ai-text': ['my-graphics'],
  manual: ['all-mine'],
};

const steps = ['Campaign and channels', 'Approach', 'Content', 'Delivery'];

function emptyFields(channel: StudioChannel): ItemFields {
  return { channel, headline: '', body: '', shortBody: '', hashtags: '', cta: '', landingUrl: '', paid: false };
}

function StudioWizard({ programId, conn }: { programId: string; conn: Connections }) {
  const program = useLoad(() => getProgram(programId), [programId]);
  const settings = useLoad(getStudioSettings, []);
  const defaultImage = useLoad(() => getDefaultImage().then((r) => r.image), []);
  const [step, setStep] = useState(0);
  const [channels, setChannels] = useState<StudioChannel[] | null>(null);
  const [approach, setApproach] = useState<Approach>('all-mine');
  const [fields, setFields] = useState<Partial<Record<StudioChannel, ItemFields>>>({});
  const [active, setActive] = useState<StudioChannel | null>(null);
  const [image, setImage] = useState<MediaImage | null>(null);
  const [useDefault, setUseDefault] = useState(false);
  const [imagePrompt, setImagePrompt] = useState('');
  const [imageAlt, setImageAlt] = useState('');
  const [aiSuggest, setAiSuggest] = useState(false);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [done, setDone] = useState<{ note: string | null; count: number } | null>(null);

  const p = program.data?.campaign;
  const available = useMemo(
    () =>
      p ? p.channels.filter((c) => !program.data!.items.some((i) => i.channel === c && i.status !== 'cancelled')) : [],
    [p, program.data],
  );
  const chosen = channels ?? available;
  const current = active && chosen.includes(active) ? active : chosen[0];
  const allowed = p?.contentMode
    ? approaches.filter((x) => approachesFor[p.contentMode!].includes(x.id))
    : approaches;
  const a = allowed.find((x) => x.id === approach) ?? allowed[0];
  const aiReady = settings.data?.aiConfigured ?? conn.ai.connected;
  const imageGen = settings.data?.imageGenerator;
  const currentFields = current ? (fields[current] ?? emptyFields(current)) : null;
  const previewImage = a.image === 'user' ? (useDefault ? defaultImage.data : image) : null;

  // Live checks for the copy you're writing.
  const debounced = useDebounced(JSON.stringify({ current, currentFields, img: previewImage?.id }), 500);
  const [live, setLive] = useState<CheckResult | null>(null);
  useEffect(() => {
    if (!current || !currentFields || a.copy !== 'user' || step !== 2) return;
    let stale = false;
    checkDraft(programId, { ...currentFields, channel: current }, previewImage?.id ?? null)
      .then((r) => !stale && setLive(r))
      .catch(() => !stale && setLive(null));
    return () => {
      stale = true;
    };
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [debounced, step, a.copy, programId]);

  if (program.error) return <ErrorText error={program.error} />;
  if (!p) return <Skeleton rows={5} label="Loading the studio…" />;
  if (p.status !== 'approved' || p.paused)
    return (
      <section aria-labelledby="st-studio-title">
        <a className="gx-back" href={`#/marketing/programs/${programId}`}>
          <Icon name="back" size={16} /> Back to the campaign
        </a>
        <h2 id="st-studio-title">Campaign Studio</h2>
        <EmptyState
          icon="shield"
          title={p.paused ? 'This campaign is paused' : 'This campaign isn’t approved yet'}
          text={
            p.paused
              ? 'Resume it to make new content.'
              : 'Content can only be made for an approved campaign. Submit the brief for approval first.'
          }
        />
      </section>
    );

  if (done)
    return (
      <section aria-labelledby="st-studio-title" className="st-studio">
        <h2 id="st-studio-title">Campaign Studio</h2>
        <div className="card">
          <p className="notice ok" role="status">
            Drafts created for {p.name}. Next, send them for review so someone else can approve them.
          </p>
          {done.note && <p className="notice small">{done.note}</p>}
          <div className="row">
            <a className="core-button primary" href={`#/marketing/board/campaign/${programId}`}>
              Open the content board
            </a>
            <a className="core-button" href={`#/marketing/programs/${programId}`}>
              Back to the campaign
            </a>
          </div>
        </div>
      </section>
    );

  const setField = (patch: Partial<ItemFields>) =>
    current && setFields({ ...fields, [current]: { ...currentFields!, ...patch } });

  function next() {
    setError(null);
    if (step === 0 && chosen.length === 0) return setError('Choose at least one channel.');
    if (step === 2) {
      if (a.copy === 'ai' && !aiReady)
        return setError(
          'AI isn’t set up on this server, so it can’t write the copy. Go back and choose an approach where you write it.',
        );
      if (a.image === 'user' && !useDefault && !image)
        return setError('Choose or upload the graphic, or use the default campaign image.');
      if (a.image === 'ai' && !imageGen?.configured)
        return setError(
          `AI graphics aren’t set up (${imageGen?.missingSettings.join(', ') || 'no provider'}). Go back and choose an approach where you bring the graphic.`,
        );
      if (a.copy === 'user') {
        const empty = chosen.filter((c) => !(fields[c]?.body || fields[c]?.shortBody));
        if (empty.length > 0)
          return setError(`Write the text for ${empty.map((c) => studioChannelLabels[c]).join(', ')}.`);
      }
    }
    setStep(step + 1);
  }

  async function create() {
    setBusy(true);
    setError(null);
    const input: PackageInput = {
      copySource: a.copy,
      imageSource: a.image === 'ai' ? 'ai' : useDefault ? 'default' : 'user',
      imageId: a.image === 'user' && !useDefault ? image?.id : null,
      imagePrompt: a.image === 'ai' ? imagePrompt || null : null,
      imageAltText: a.image === 'ai' ? imageAlt || null : null,
      aiSuggest: a.copy === 'user' && aiSuggest,
      channels: chosen,
      items: a.copy === 'user' ? chosen.map((c) => ({ ...(fields[c] ?? emptyFields(c)), channel: c })) : undefined,
    };
    try {
      const r = await createPackage(programId, input);
      setDone({ note: r.note, count: r.detail.items.length });
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  return (
    <section aria-labelledby="st-studio-title" className="st-studio">
      <a className="gx-back" href={`#/marketing/programs/${programId}`}>
        <Icon name="back" size={16} /> Back to {p.name}
      </a>
      <div className="gx-section-head">
        <div>
          <h2 id="st-studio-title">Campaign Studio</h2>
          <p>
            One brief, one package: a draft for each channel, checked automatically, then approved by someone else
            before anything is queued.
          </p>
        </div>
      </div>
      <ol className="mkt-stepper" aria-label="Steps">
        {steps.map((s, i) => (
          <li
            key={s}
            className={i < step ? 'done' : i === step ? 'current' : undefined}
            aria-current={i === step ? 'step' : undefined}
          >
            <span className="mkt-step-dot">{i < step ? <Icon name="check" size={14} /> : i + 1}</span>
            {s}
          </li>
        ))}
      </ol>

      {step === 0 && (
        <div className="card">
          <h3 className="st-card-title">{p.name}</h3>
          <p className="small">{p.objective ?? 'No objective written.'}</p>
          {available.length === 0 ? (
            <EmptyState
              icon="check"
              title="Every channel already has content"
              text="Edit or regenerate it from the content board."
            />
          ) : (
            <fieldset>
              <legend>Which channels should this package cover?</legend>
              <div className="gx-pills">
                {available.map((c) => (
                  <button
                    key={c}
                    type="button"
                    className="gx-pill"
                    aria-pressed={chosen.includes(c)}
                    onClick={() => setChannels(chosen.includes(c) ? chosen.filter((x) => x !== c) : [...chosen, c])}
                  >
                    {studioChannelLabels[c]}
                  </button>
                ))}
              </div>
            </fieldset>
          )}
        </div>
      )}

      {step === 1 && (
        <fieldset className="st-approaches">
          <legend className="visually-hidden">How do you want to make it?</legend>
          {p.contentMode && (
            <p className="notice small st-mode-note">
              This campaign is set to <strong>{contentModeLabels[p.contentMode]}</strong>. To make its content another
              way, change “How is the content made?” in the brief.
            </p>
          )}
          {allowed.map((x) => {
            const needsAi = x.copy === 'ai' && !aiReady;
            const needsGen = x.image === 'ai' && !imageGen?.configured;
            return (
              <label key={x.id} className={`st-approach${a.id === x.id ? ' chosen' : ''}`}>
                <input
                  type="radio"
                  name="approach"
                  value={x.id}
                  checked={a.id === x.id}
                  onChange={() => setApproach(x.id)}
                />
                <span className="st-approach-art" aria-hidden="true">
                  <span className={`st-art-copy ${x.copy}`}>
                    {x.copy === 'ai' ? <Icon name="sparkles" size={18} /> : <Icon name="edit" size={18} />}
                  </span>
                  <span className={`st-art-image ${x.image}`}>
                    {x.image === 'ai' ? <Icon name="sparkles" size={18} /> : <Icon name="inbox" size={18} />}
                  </span>
                </span>
                <strong>{x.title}</strong>
                <span className="small">{x.text}</span>
                {(needsAi || needsGen) && (
                  <span className="small st-approach-warn">
                    {needsAi ? 'AI writing isn’t set up on this server. ' : ''}
                    {needsGen ? 'AI graphics aren’t set up on this server.' : ''}
                  </span>
                )}
                {x.image === 'ai' && imageGen?.sample && (
                  <span className="small st-approach-warn">Graphics are sample placeholders (demo mode).</span>
                )}
              </label>
            );
          })}
        </fieldset>
      )}

      {step === 2 && current && currentFields && (
        <div className="st-compose">
          <div className="st-compose-main">
            <div className="card">
              <h3 className="st-card-title">Graphic</h3>
              {a.image === 'user' ? (
                <>
                  <label className="field checkbox">
                    <input type="checkbox" checked={useDefault} onChange={(e) => setUseDefault(e.target.checked)} /> Use
                    the default campaign image
                  </label>
                  {!useDefault && <MediaPicker value={image?.id ?? null} onChange={setImage} />}
                </>
              ) : (
                <>
                  {!imageGen?.configured && (
                    <p className="notice warn small">
                      {imageGen?.message} Go back and choose an approach where you bring the graphic.
                    </p>
                  )}
                  {imageGen?.sample && <p className="notice small">{imageGen.message}</p>}
                  <div className="field">
                    <label htmlFor="st-prompt">
                      Describe the graphic (optional: we’ll use {p.imagePrompt ? 'the campaign’s graphic idea' : 'the brief'})
                    </label>
                    <textarea
                      id="st-prompt"
                      rows={2}
                      maxLength={1000}
                      value={imagePrompt}
                      placeholder={p.imagePrompt ?? undefined}
                      onChange={(e) => setImagePrompt(e.target.value)}
                    />
                  </div>
                  <div className="field">
                    <label htmlFor="st-prompt-alt">Alt text (optional)</label>
                    <input
                      id="st-prompt-alt"
                      maxLength={300}
                      value={imageAlt}
                      onChange={(e) => setImageAlt(e.target.value)}
                    />
                  </div>
                </>
              )}
            </div>
            {a.copy === 'ai' ? (
              <div className="card">
                <h3 className="st-card-title">
                  <Icon name="sparkles" size={16} /> Copy
                </h3>
                {aiReady ? (
                  <p className="small">
                    AI will write a draft for {chosen.map((c) => studioChannelLabels[c]).join(', ')} from the brief, in
                    each channel’s style. It’s told never to make claims we can’t back up or mention patients, and its
                    copy goes through the same checks. You can edit or regenerate each piece afterwards.
                  </p>
                ) : (
                  <p className="notice warn small">
                    AI isn’t set up on this server, so it can’t write the copy. Go back and choose an approach where you
                    write it.
                  </p>
                )}
              </div>
            ) : (
              <div className="card">
                <div className="st-channel-tabs" role="tablist" aria-label="Channel">
                  {chosen.map((c) => (
                    <button
                      key={c}
                      type="button"
                      role="tab"
                      aria-selected={c === current}
                      className="st-preview-tab"
                      onClick={() => setActive(c)}
                    >
                      {studioChannelLabels[c]}
                      {(fields[c]?.body || fields[c]?.shortBody) && <Icon name="check" size={14} />}
                    </button>
                  ))}
                </div>
                <ItemFieldsEditor
                  channel={current}
                  value={currentFields}
                  onChange={setField}
                  limits={live?.limits ?? null}
                />
                <label className="field checkbox">
                  <input
                    type="checkbox"
                    checked={aiSuggest}
                    disabled={!aiReady}
                    onChange={(e) => setAiSuggest(e.target.checked)}
                  />{' '}
                  Ask AI for suggestions (your copy is kept exactly as you wrote it)
                </label>
                {!aiReady && <p className="muted small">AI isn’t set up on this server, so suggestions are off.</p>}
                <h4 className="st-subhead">Checks</h4>
                {live ? <ChecksList checks={live.checks} /> : <p className="muted small">Checking…</p>}
              </div>
            )}
          </div>
          <aside className="st-compose-side" aria-label="Live preview">
            <h3 className="st-card-title">Live preview</h3>
            <LivePreview
              fields={
                a.copy === 'user'
                  ? currentFields
                  : { headline: p.name, body: 'AI will write this from the brief.', cta: p.callToAction }
              }
              channel={current}
              imageUrl={previewImage?.url ?? null}
              imageAlt={previewImage?.altText ?? null}
              link={live?.trackedLink ?? p.landingUrl}
              serp={live?.serp}
            />
          </aside>
        </div>
      )}

      {step === 3 && (
        <div className="card">
          <h3 className="st-card-title">Delivery</h3>
          <dl className="st-facts">
            <Fact label="Channels">
              <ChannelTags channels={chosen} />
            </Fact>
            <Fact label="Approach">{a.title}</Fact>
            <Fact label="Graphic">
              {a.image === 'ai'
                ? imageGen?.sample
                  ? 'Sample placeholder (demo mode)'
                  : 'Made by AI'
                : useDefault
                  ? 'Default campaign image'
                  : image?.fileName}
            </Fact>
            <Fact label="Tracking">
              Links get <code>utm_source</code> (the channel), <code>utm_medium</code>,{' '}
              <code>utm_campaign={p.slug}</code> and <code>utm_content</code> (the content and version).
            </Fact>
          </dl>
          <p className="small">
            What happens next: the drafts are saved to the content board. Send them for review; someone else approves
            them (errors in the checks block approval). Then schedule and queue each piece. Queueing is a simulation for
            now: it’s recorded in the audit log and nothing is posted or sent.
          </p>
        </div>
      )}

      <ErrorText error={error} />
      <div className="row st-wizard-nav">
        {step > 0 && (
          <button type="button" className="secondary" onClick={() => setStep(step - 1)}>
            Back
          </button>
        )}
        {step < 3 ? (
          <button type="button" className="primary" onClick={next} disabled={step === 0 && available.length === 0}>
            Next
          </button>
        ) : (
          <button type="button" className="primary" disabled={busy} onClick={() => void create()}>
            {busy ? (a.copy === 'ai' ? 'AI is writing…' : 'Saving…') : 'Create drafts'}
          </button>
        )}
      </div>
    </section>
  );
}

function ItemFieldsEditor({
  channel,
  value,
  onChange,
  limits,
  disabled,
}: {
  channel: StudioChannel;
  value: ItemFields;
  onChange: (patch: Partial<ItemFields>) => void;
  limits: { headline: number; body: number; shortBody: number } | null;
  disabled?: boolean;
}) {
  const id = (name: string) => `if-${channel}-${name}`;
  const count = (text: string | null | undefined, max?: number) => (
    <span className="muted small st-count">
      {(text ?? '').length}
      {max ? ` / ${max}` : ''}
    </span>
  );
  const social = channel === 'linkedin' || channel === 'facebook' || channel === 'instagram';
  return (
    <div className="st-fields">
      {channel !== 'sms' && channel !== 'instagram' && (
        <div className="field">
          <label htmlFor={id('headline')}>{channel === 'email' ? 'Subject line' : 'Headline'}</label>
          <input
            id={id('headline')}
            disabled={disabled}
            value={value.headline ?? ''}
            onChange={(e) => onChange({ headline: e.target.value })}
          />
          {count(value.headline, limits?.headline)}
        </div>
      )}
      {channel === 'sms' ? (
        <div className="field">
          <label htmlFor={id('short')}>SMS text</label>
          <textarea
            id={id('short')}
            rows={3}
            disabled={disabled}
            value={value.shortBody ?? ''}
            onChange={(e) => onChange({ shortBody: e.target.value })}
          />
          {count(value.shortBody, 160)}
        </div>
      ) : (
        <>
          <div className="field">
            <label htmlFor={id('body')}>
              {channel === 'instagram' ? 'Caption' : channel === 'ads' ? 'Second description' : 'Text'}
            </label>
            <textarea
              id={id('body')}
              rows={channel === 'seo-article' || channel === 'landing-page' ? 12 : 6}
              disabled={disabled}
              value={value.body ?? ''}
              onChange={(e) => onChange({ body: e.target.value })}
            />
            {count(value.body, limits?.body)}
          </div>
          <div className="field">
            <label htmlFor={id('short')}>
              {channel === 'ads' ? 'Description' : channel === 'email' ? 'Preview text' : 'Short version'}
            </label>
            <input
              id={id('short')}
              disabled={disabled}
              value={value.shortBody ?? ''}
              onChange={(e) => onChange({ shortBody: e.target.value })}
            />
            {count(value.shortBody, limits?.shortBody)}
          </div>
        </>
      )}
      {social && (
        <div className="field">
          <label htmlFor={id('tags')}>Hashtags</label>
          <input
            id={id('tags')}
            disabled={disabled}
            value={value.hashtags ?? ''}
            placeholder="#physio #practicemanagement"
            onChange={(e) => onChange({ hashtags: e.target.value })}
          />
        </div>
      )}
      <div className="st-form-grid">
        <div className="field">
          <label htmlFor={id('cta')}>Call to action</label>
          <input
            id={id('cta')}
            maxLength={200}
            disabled={disabled}
            value={value.cta ?? ''}
            onChange={(e) => onChange({ cta: e.target.value })}
          />
        </div>
        <div className="field">
          <label htmlFor={id('link')}>Landing link (leave empty to use the campaign’s)</label>
          <input
            id={id('link')}
            type="url"
            maxLength={500}
            disabled={disabled}
            value={value.landingUrl ?? ''}
            onChange={(e) => onChange({ landingUrl: e.target.value })}
          />
        </div>
      </div>
      {social && (
        <label className="field checkbox">
          <input
            type="checkbox"
            disabled={disabled}
            checked={!!value.paid}
            onChange={(e) => onChange({ paid: e.target.checked })}
          />{' '}
          Paid or boosted post
        </label>
      )}
      {channel === 'seo-article' && (
        <div className="st-form-grid">
          <div className="field">
            <label htmlFor={id('kw')}>Target keyword</label>
            <input
              id={id('kw')}
              maxLength={200}
              disabled={disabled}
              value={value.targetKeyword ?? ''}
              onChange={(e) => onChange({ targetKeyword: e.target.value })}
            />
          </div>
          <div className="field">
            <label htmlFor={id('title')}>Page title</label>
            <input
              id={id('title')}
              disabled={disabled}
              value={value.pageTitle ?? ''}
              onChange={(e) => onChange({ pageTitle: e.target.value })}
            />
            {count(value.pageTitle, 60)}
          </div>
          <div className="field span2">
            <label htmlFor={id('meta')}>Meta description</label>
            <textarea
              id={id('meta')}
              rows={2}
              disabled={disabled}
              value={value.metaDescription ?? ''}
              onChange={(e) => onChange({ metaDescription: e.target.value })}
            />
            {count(value.metaDescription, 155)}
          </div>
          <div className="field">
            <label htmlFor={id('headings')}>Headings (one per line)</label>
            <textarea
              id={id('headings')}
              rows={3}
              disabled={disabled}
              value={value.headings ?? ''}
              onChange={(e) => onChange({ headings: e.target.value })}
            />
          </div>
          <div className="field">
            <label htmlFor={id('links')}>Internal links (one per line)</label>
            <textarea
              id={id('links')}
              rows={3}
              disabled={disabled}
              value={value.internalLinks ?? ''}
              placeholder="/features"
              onChange={(e) => onChange({ internalLinks: e.target.value })}
            />
          </div>
        </div>
      )}
    </div>
  );
}

// ================= Content board =================

const isSocialChannel = (c: string) => c === 'linkedin' || c === 'facebook' || c === 'instagram';

export function BoardTab({ manage, rest }: { manage: boolean; rest: string[] }) {
  const [first, second] = rest;
  if (first === 'campaign') return <Board key={second} initialCampaign={second ?? ''} />;
  if (first) return <StudioItemView id={first} manage={manage} />;
  return <Board initialCampaign="" />;
}

function Board({ initialCampaign }: { initialCampaign: string }) {
  const [status, setStatus] = useState('');
  const [channel, setChannel] = useState('');
  const [campaign, setCampaign] = useState(initialCampaign);
  const programs = useLoad(() => getPrograms().then((r) => r.items), []);
  const list = useLoad(
    () =>
      getStudioItems({
        programId: campaign || undefined,
        status: status || undefined,
        channel: channel || undefined,
      }).then((r) => r.items),
    [status, channel, campaign],
  );

  return (
    <section aria-labelledby="mkt-board">
      <div className="gx-section-head">
        <div>
          <h2 id="mkt-board">Content board</h2>
          <p>
            Every piece of campaign content, its checks and where it is in approval. Open one to preview, edit, approve
            or queue it.
          </p>
        </div>
      </div>
      <div className="gx-toolbar st-board-filters">
        <FilterChips
          label="Status"
          value={status}
          onChange={setStatus}
          options={[
            { value: '', label: 'All' },
            { value: 'draft', label: 'Draft' },
            { value: 'in-review', label: 'In review' },
            { value: 'approved', label: 'Approved' },
            { value: 'rejected', label: 'Changes asked for' },
            { value: 'queued', label: 'Queued' },
          ]}
        />
        <span className="gx-field">
          <label htmlFor="board-channel">Channel</label>
          <select id="board-channel" value={channel} onChange={(e) => setChannel(e.target.value)}>
            <option value="">All channels</option>
            {studioChannels.map((c) => (
              <option key={c} value={c}>
                {studioChannelLabels[c]}
              </option>
            ))}
          </select>
        </span>
        <span className="gx-field">
          <label htmlFor="board-campaign">Campaign</label>
          <select id="board-campaign" value={campaign} onChange={(e) => setCampaign(e.target.value)}>
            <option value="">All campaigns</option>
            {programs.data?.map((p) => (
              <option key={p.id} value={p.id}>
                {p.name}
              </option>
            ))}
          </select>
        </span>
      </div>
      <ErrorText error={list.error} />
      {!list.data && !list.error && <Skeleton rows={6} variant="cards" label="Loading content…" />}
      {list.data?.length === 0 && (
        <EmptyState
          icon="edit"
          title={status || channel || campaign ? 'Nothing matches these filters' : 'No campaign content yet'}
          text="Content is made in the Campaign Studio, from an approved campaign."
          action={
            <a className="core-button" href="#/marketing/programs">
              Go to campaigns
            </a>
          }
        />
      )}
      {list.data && list.data.length > 0 && <ItemCards items={list.data} />}
    </section>
  );
}

function toFields(d: StudioItemDetail): ItemFields {
  const i = d.item;
  return {
    headline: i.headline ?? '',
    body: i.body ?? '',
    shortBody: i.shortBody ?? '',
    hashtags: i.hashtags ?? '',
    cta: i.cta ?? '',
    landingUrl: i.landingUrl ?? '',
    targetKeyword: i.targetKeyword ?? '',
    pageTitle: i.pageTitle ?? '',
    metaDescription: i.metaDescription ?? '',
    headings: i.headings ?? '',
    internalLinks: i.internalLinks ?? '',
    paid: i.paid,
  };
}

const versionKinds: Record<string, string> = {
  created: 'Written',
  generated: 'Written by AI',
  edited: 'Edited',
  regenerated: 'Rewritten by AI',
  image: 'Graphic changed',
  submitted: 'Sent for review',
  approved: 'Approved',
};

function localInput(iso: string | null): string {
  if (!iso) return '';
  const d = new Date(iso);
  const pad = (n: number) => String(n).padStart(2, '0');
  return `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}T${pad(d.getHours())}:${pad(d.getMinutes())}`;
}

/** The JSON-LD that goes out with a website article or page, read-only, with any problems found. */
function StructuredDataCard({ id, version }: { id: string; version: string }) {
  const { data, error } = useLoad(() => getStudioItemSchema(id), [id, version]);
  return (
    <div className="card">
      <h3 className="st-card-title">Structured data</h3>
      {error && <ErrorText error={error} />}
      {!data && !error && <Skeleton />}
      {data && !data.enabled && (
        <p className="muted small">
          Structured data is switched off (Admin → Settings → Website). Pages are published without it.
        </p>
      )}
      {data?.enabled && data.valid && (
        <p className="muted small">
          Valid. This is published with the page as <code>schema</code> in its front matter, for the website to print in
          the page head. Dates are set when it’s published.
        </p>
      )}
      {data?.enabled && !data.valid && (
        <div className="notice warn small">
          <p>The page will be published without structured data until this is fixed:</p>
          <ul>
            {(data.problems ?? []).map((p) => (
              <li key={p}>{p}</li>
            ))}
          </ul>
        </div>
      )}
      {data?.json && <pre className="st-pre small">{data.json}</pre>}
    </div>
  );
}

function StudioItemView({ id, manage }: { id: string; manage: boolean }) {
  const { data, setData, error } = useLoad(() => getStudioItem(id), [id]);
  const [edit, setEdit] = useState<ItemFields | null>(null);
  const [message, setMessage] = useState<string | null>(null);
  const [actionError, setActionError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const [rejecting, setRejecting] = useState(false);
  const [reason, setReason] = useState('');
  const [when, setWhen] = useState<string | null>(null);
  const [pickImage, setPickImage] = useState(false);
  const [openVersion, setOpenVersion] = useState<string | null>(null);
  const [ask, confirmUi] = useInlineConfirm();

  if (error) return <ErrorText error={error} />;
  if (!data) return <Skeleton rows={6} label="Loading content…" />;
  const i = data.item;
  const c = data.campaign;
  const editable = manage && c.status !== 'archived' && i.status !== 'queued' && i.status !== 'cancelled';
  const fields = edit ?? toFields(data);

  async function run(action: () => Promise<StudioItemDetail>, done: string) {
    setBusy(true);
    setActionError(null);
    setMessage(null);
    try {
      setData(await action());
      setMessage(done);
    } catch (e) {
      setActionError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  async function queue() {
    const ok = await ask(
      i.publishesToWebsite
        ? `Queue this ${studioChannelLabels[i.channel]}?

With the website connected in Admin → Settings it’s published there through GitHub${i.scheduledUtc ? ' at its scheduled time' : ' now'}. Otherwise it’s recorded as a simulation.`
        : isSocialChannel(i.channel)
          ? `Queue this ${studioChannelLabels[i.channel]} post?

If ${studioChannelLabels[i.channel]} is connected in Admin → Settings it’s posted${i.scheduledUtc ? ' at its scheduled time' : ' now'}. Otherwise nothing is posted: use “Post it yourself” to post it by hand and record the link.`
          : `Queue this ${studioChannelLabels[i.channel]} content?

This is a simulation: the outbound event (schedule, mode, graphic and tracked link) is recorded in the audit log. Nothing is posted or sent.`,
      { confirmLabel: 'Queue it' },
    );
    if (!ok) return;
    setActionError(null);
    try {
      const r = await queueStudioItem(id);
      setData(r.detail);
      setMessage(r.message);
    } catch (e) {
      setActionError(errorMessage(e));
    }
  }

  async function publishAgain() {
    setBusy(true);
    setActionError(null);
    try {
      const r = await publishStudioItem(id);
      setData(r.detail);
      setMessage(r.message);
    } catch (e) {
      setActionError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  async function regenerate() {
    const ok = await ask(
      'Write a new version with AI?\n\nThe graphic, landing link and tracking stay the same. The current version is kept in the history.',
      { confirmLabel: 'Write new version' },
    );
    if (ok) await run(() => studioItemAction(id, 'regenerate'), 'New AI version written. Review it before approving.');
  }

  return (
    <section aria-labelledby="st-item-title">
      <a className="gx-back" href={`#/marketing/board/campaign/${c.id}`}>
        <Icon name="back" size={16} /> Content board
      </a>
      <div className="gx-section-head">
        <div>
          <h2 id="st-item-title">
            {studioChannelLabels[i.channel]} for <a href={`#/marketing/programs/${c.id}`}>{c.name}</a>{' '}
            {i.status === 'queued' && i.publishedUtc ? (
              <span className="badge ok">{i.publishesToWebsite ? 'Published' : 'Posted'}</span>
            ) : (
              <span className={`badge ${itemTone[i.status]}`}>{itemStatusLabels[i.status]}</span>
            )}
          </h2>
          <p>
            {modeLabels[i.mode]}
            {i.copySource === 'ai' ? ' · copy written by AI' : ' · copy written by staff'}
            {i.imageSource !== 'none' &&
              ` · graphic: ${i.imageSource === 'ai' ? 'AI' : i.imageSource === 'default' ? 'default image' : 'chosen by staff'}`}{' '}
            · version {i.version}
            {c.paused && ' · campaign paused'}
          </p>
        </div>
        {manage && (
          <div className="row">
            {editable && (i.status === 'draft' || i.status === 'rejected') && (
              <button
                type="button"
                className="primary"
                disabled={busy}
                onClick={() => void run(() => studioItemAction(id, 'submit'), 'Sent for review.')}
              >
                Send for review
              </button>
            )}
            {editable && i.status === 'in-review' && data.canApprove && (
              <button
                type="button"
                className="primary"
                disabled={busy}
                onClick={() => void run(() => studioItemAction(id, 'approve'), 'Approved.')}
              >
                Approve
              </button>
            )}
            {editable && (i.status === 'in-review' || i.status === 'approved') && (
              <button type="button" className="secondary" onClick={() => setRejecting(true)}>
                Ask for changes
              </button>
            )}
            {editable && i.status === 'approved' && (
              <button type="button" className="primary" disabled={!data.canQueue} onClick={() => void queue()}>
                <Icon name="send" size={16} /> Queue
              </button>
            )}
            {editable && i.copySource === 'ai' && (
              <button type="button" className="secondary" disabled={busy} onClick={() => void regenerate()}>
                <Icon name="sparkles" size={16} /> Regenerate
              </button>
            )}
            {editable && i.copySource === 'user' && (
              <button
                type="button"
                className="secondary"
                disabled={busy}
                onClick={() =>
                  void run(
                    () => studioItemAction(id, 'suggest'),
                    'AI suggestions added below. Your copy hasn’t changed.',
                  )
                }
              >
                <Icon name="sparkles" size={16} /> Ask AI for suggestions
              </button>
            )}
          </div>
        )}
      </div>
      {confirmUi}
      {i.status === 'in-review' && data.approveBlockedReason && (
        <p className="muted small">{data.approveBlockedReason}</p>
      )}
      {data.queueBlockedReason && <p className="notice warn small">{data.queueBlockedReason}</p>}
      {i.rejectedReason && i.status === 'rejected' && (
        <p className="notice warn">Changes asked for: {i.rejectedReason}</p>
      )}
      {message && (
        <p className="notice ok" role="status">
          {message}
        </p>
      )}
      <ErrorText error={actionError} />
      {rejecting && (
        <div className="card st-reason">
          <div className="field">
            <label htmlFor="st-item-reason">What needs to change? (optional)</label>
            <textarea
              id="st-item-reason"
              rows={2}
              maxLength={1000}
              value={reason}
              onChange={(e) => setReason(e.target.value)}
            />
          </div>
          <div className="row">
            <button
              type="button"
              className="danger"
              onClick={() => {
                setRejecting(false);
                void run(() => studioItemAction(id, 'reject', reason), 'Changes asked for.');
                setReason('');
              }}
            >
              Ask for changes
            </button>
            <button type="button" className="secondary" onClick={() => setRejecting(false)}>
              Cancel
            </button>
          </div>
        </div>
      )}

      <div className="st-compose">
        <div className="st-compose-main">
          <div className="card">
            <h3 className="st-card-title">Checks</h3>
            <ChecksList checks={data.checks} />
            <p className="muted small">Errors block approval and queueing; warnings are advice.</p>
          </div>
          <RankingCheckCard itemId={id} manage={manage} editable={editable} version={i.version} />
          <div className="card">
            <h3 className="st-card-title">Content</h3>
            {i.status === 'approved' && editable && (
              <p className="notice small">Approved. Any change sends it back to review.</p>
            )}
            <ItemFieldsEditor
              channel={i.channel}
              value={fields}
              onChange={(patch) => setEdit({ ...fields, ...patch })}
              limits={data.limits}
              disabled={!editable}
            />
            {editable && (
              <div className="row">
                <button
                  type="button"
                  className="primary"
                  disabled={!edit || busy}
                  onClick={() =>
                    void run(() => updateStudioItem(id, fields).then((r) => (setEdit(null), r)), 'Saved as a new version.')
                  }
                >
                  Save changes
                </button>
                {edit && (
                  <button type="button" className="secondary" onClick={() => setEdit(null)}>
                    Undo changes
                  </button>
                )}
              </div>
            )}
            {i.aiSuggestion && (
              <div className="st-suggestion">
                <h4 className="st-subhead">
                  <Icon name="sparkles" size={14} /> AI suggestions (not applied)
                </h4>
                <p className="st-pre small">{i.aiSuggestion}</p>
              </div>
            )}
          </div>
          <div className="card">
            <h3 className="st-card-title">Graphic</h3>
            {i.imageUrl ? (
              <img className="st-package-img" src={i.imageUrl} alt={i.imageAlt ?? ''} />
            ) : (
              <p className="muted small">No graphic.</p>
            )}
            {i.imageAlt && <p className="muted small">Alt text: {i.imageAlt}</p>}
            {editable && (
              <>
                <button
                  type="button"
                  className="secondary"
                  aria-expanded={pickImage}
                  onClick={() => setPickImage(!pickImage)}
                >
                  {pickImage ? 'Close' : 'Change graphic'}
                </button>
                {pickImage && (
                  <MediaPicker
                    value={i.imageId}
                    onChange={(img) => {
                      setPickImage(false);
                      void run(
                        () => setStudioItemImage(id, img?.id ?? null),
                        'Graphic changed (saved as a new version).',
                      );
                    }}
                  />
                )}
              </>
            )}
          </div>
          {isSocialChannel(i.channel) && (i.status === 'approved' || i.status === 'queued') && (
            <ManualPostCard
              itemId={id}
              version={`${i.version}-${i.status}-${i.publishedUtc ?? ''}-${i.publishedUrl ?? ''}-${i.imageId ?? ''}`}
              manage={manage}
              onChange={(detail, done) => {
                setData(detail);
                setActionError(null);
                setMessage(done);
              }}
            />
          )}
          <div className="card">
            <h3 className="st-card-title">Delivery</h3>
            <div className="field">
              <span className="small">Tracked link</span>
              {data.trackedLink ? (
                <code className="st-link">{data.trackedLink}</code>
              ) : (
                <span className="muted small">No landing link yet.</span>
              )}
            </div>
            <p className="muted small">
              utm_source={data.utm.source} · utm_medium={data.utm.medium} · utm_campaign={data.utm.campaign} ·
              utm_content=
              {data.utm.content}
            </p>
            <p className="small">
              {i.queuedUtc && (i.publishesToWebsite || i.publishedUtc)
                ? `Queued by ${i.queuedBy} on ${formatDate(i.queuedUtc)}.`
                : i.queuedUtc
                ? `Queued by ${i.queuedBy} on ${formatDate(i.queuedUtc)} (simulated: nothing was posted or sent).`
                : i.scheduledUtc
                  ? `Scheduled for ${formatDate(i.scheduledUtc)}.`
                  : 'Not scheduled: it goes as soon as it’s queued.'}
            </p>
            {i.publishedUtc && (
              <p className="notice ok small">
                {i.publishesToWebsite
                  ? `On the website since ${formatDate(i.publishedUtc)}`
                  : `Posted to ${studioChannelLabels[i.channel]} on ${formatDate(i.publishedUtc)}`}
                {i.publishedUrl && (
                  <>
                    :{' '}
                    <a href={i.publishedUrl} target="_blank" rel="noreferrer noopener">
                      {i.publishedUrl}
                    </a>
                  </>
                )}
                {i.publishedChangeUrl && i.publishedChangeUrl !== i.publishedUrl && (
                  <>
                    {' '}
                    (
                    <a href={i.publishedChangeUrl} target="_blank" rel="noreferrer noopener">
                      change on GitHub
                    </a>
                    )
                  </>
                )}
              </p>
            )}
            {i.publishError && <p className="notice warn small">{i.publishError}</p>}
            {manage &&
              i.status === 'queued' &&
              (i.publishesToWebsite ? i.publishError || i.publishedUtc : isSocialChannel(i.channel) && i.publishError && !i.publishedUtc) && (
              <button type="button" className="secondary" disabled={busy} onClick={() => void publishAgain()}>
                {i.publishedUtc ? 'Publish again (update the website)' : 'Publish again'}
              </button>
            )}
            {editable && (
              <div className="st-schedule">
                <div className="field">
                  <label htmlFor="st-when">Schedule for</label>
                  <input
                    id="st-when"
                    type="datetime-local"
                    value={when ?? localInput(i.scheduledUtc)}
                    min={localInput(new Date().toISOString())}
                    onChange={(e) => setWhen(e.target.value)}
                  />
                </div>
                <button
                  type="button"
                  className="secondary"
                  disabled={!when}
                  onClick={() =>
                    void run(() => scheduleStudioItem(id, new Date(when!).toISOString()), 'Scheduled.').then(() =>
                      setWhen(null),
                    )
                  }
                >
                  Save time
                </button>
                {i.scheduledUtc && (
                  <button
                    type="button"
                    className="link"
                    onClick={() => void run(() => scheduleStudioItem(id, null), 'Schedule cleared.')}
                  >
                    Clear
                  </button>
                )}
              </div>
            )}
          </div>
          {i.publishesToWebsite && <StructuredDataCard id={id} version={`${i.version}-${i.publishedUtc ?? ''}`} />}
          {i.channel === 'seo-article' && (i.status === 'approved' || i.status === 'queued') && (
            <RepurposePanel itemId={id} manage={manage} />
          )}
          <div className="card">
            <h3 className="st-card-title">History</h3>
            <ol className="st-history">
              {data.versions.map((v, n) => {
                const key = `${v.version}-${v.kind}-${n}`;
                return (
                  <li key={key}>
                    <button
                      type="button"
                      className="link"
                      aria-expanded={openVersion === key}
                      onClick={() => setOpenVersion(openVersion === key ? null : key)}
                    >
                      v{v.version} · {versionKinds[v.kind] ?? v.kind}
                    </button>{' '}
                    <span className="muted small">
                      {v.createdBy}, {formatDate(v.createdUtc)}
                    </span>
                    {openVersion === key && (
                      <div className="st-snapshot small">
                        {v.snapshot.headline && (
                          <p>
                            <strong>{v.snapshot.headline}</strong>
                          </p>
                        )}
                        <p className="st-pre">{v.snapshot.body || v.snapshot.shortBody || '(no text)'}</p>
                        {v.snapshot.hashtags && <p>{v.snapshot.hashtags}</p>}
                      </div>
                    )}
                  </li>
                );
              })}
            </ol>
          </div>
        </div>
        <aside className="st-compose-side" aria-label="Preview">
          <h3 className="st-card-title">Preview</h3>
          <LivePreview
            fields={fields}
            channel={i.channel}
            imageUrl={i.imageUrl}
            imageAlt={i.imageAlt}
            link={data.trackedLink}
            serp={edit ? null : data.serp}
          />
        </aside>
      </div>
    </section>
  );
}
