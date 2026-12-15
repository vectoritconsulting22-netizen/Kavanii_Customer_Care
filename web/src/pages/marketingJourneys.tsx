// Journeys: branching email, SMS and task flows, alongside the linear sequences. A list, a screen that shows one journey
// as an indented flow with counts and each person's path, and an editor for the steps.
import { useState, type FormEvent } from "react";
import { errorMessage, formatDate } from "../api";
import {
  getContent,
  leadStatusLabels,
  leadStatuses,
  type ContentSummary,
} from "./marketingApi";
import { trialStates } from "./marketingEngageApi";
import {
  conditionKinds,
  createJourney,
  createJourneyFromTemplate,
  getJourney,
  getJourneys,
  getJourneyTemplates,
  journeyAction,
  removeFromJourney,
  stepKinds,
  triggerKinds,
  updateJourney,
  type JourneyDetail,
  type JourneyInput,
  type JourneyStepDto,
  type JourneyStepInput,
  type JourneySummary,
  type StepKind,
  type TriggerKind,
} from "./marketingJourneysApi";
import {
  ConfirmButton,
  EmptyState,
  ErrorText,
  Skeleton,
  useLoad,
} from "./marketingShared";
import "./marketingJourneys.css";

const statusTone = { draft: "neutral", active: "ok", paused: "warn" } as const;
const cap = (s: string) => s.charAt(0).toUpperCase() + s.slice(1);
const kindLabel = (k: StepKind) =>
  stepKinds.find((s) => s.value === k)?.label ?? k;

function waitText(hours: number) {
  if (hours > 0 && hours % 24 === 0)
    return `${hours / 24} day${hours === 24 ? "" : "s"}`;
  return `${hours} hour${hours === 1 ? "" : "s"}`;
}

export function JourneysTab({ manage, id }: { manage: boolean; id?: string }) {
  if (id === "new")
    return (
      <JourneyEditor
        onDone={(newId) => (location.hash = `#/marketing/journeys/${newId}`)}
      />
    );
  if (id) return <JourneyScreen id={id} manage={manage} />;
  return <JourneyList manage={manage} />;
}

// ---------- List ----------

function JourneyList({ manage }: { manage: boolean }) {
  const list = useLoad(getJourneys, []);
  const templates = useLoad(getJourneyTemplates, []);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  async function addStarter(key: string) {
    setBusy(true);
    setError(null);
    try {
      const made = await createJourneyFromTemplate(key);
      location.hash = `#/marketing/journeys/${made.journey.id}`;
    } catch (e) {
      setError(errorMessage(e));
      setBusy(false);
    }
  }

  return (
    <section aria-labelledby="jr-title" className="stack">
      <div className="gx-section-head">
        <div>
          <h2 id="jr-title">Journeys</h2>
          <p>
            A journey sends emails and texts, creates tasks for the owner,
            waits, and branches on what people do. They sit alongside sequences,
            which stay as they are. Journeys run every 15 minutes, check consent
            each time, and never send the same step twice.
          </p>
        </div>
        {manage && (
          <a className="button primary" href="#/marketing/journeys/new">
            New journey
          </a>
        )}
      </div>
      <ErrorText error={error ?? list.error} />
      {!list.data && !list.error && (
        <Skeleton rows={3} variant="table" label="Loading journeys…" />
      )}
      {list.data && list.data.length === 0 && (
        <EmptyState
          icon="clock"
          title="No journeys yet"
          text="Start with a trial journey below, or build your own. Nothing sends until the content is approved and you start it."
        />
      )}
      {list.data && list.data.length > 0 && (
        <table className="responsive card">
          <thead>
            <tr>
              <th scope="col">Journey</th>
              <th scope="col">Status</th>
              <th scope="col">Starts when</th>
              <th scope="col">In progress</th>
              <th scope="col">Finished</th>
              <th scope="col">Left</th>
            </tr>
          </thead>
          <tbody>
            {list.data.map((j) => (
              <tr key={j.id}>
                <th scope="row" data-label="Journey">
                  <a href={`#/marketing/journeys/${j.id}`}>{j.name}</a>
                  {j.version > 1 && (
                    <span className="muted small"> · version {j.version}</span>
                  )}
                </th>
                <td data-label="Status">
                  <span className={`badge ${statusTone[j.status]}`}>
                    {cap(j.status)}
                  </span>
                </td>
                <td data-label="Starts when">{j.trigger}</td>
                <td data-label="In progress">{j.enrolled.active}</td>
                <td data-label="Finished">{j.enrolled.completed}</td>
                <td data-label="Left">{j.enrolled.stopped}</td>
              </tr>
            ))}
          </tbody>
        </table>
      )}
      {manage && templates.data && templates.data.length > 0 && (
        <div className="card jr-starters">
          <h3 className="jr-h3">Starter journeys for trials</h3>
          <p className="muted small">
            Each one is made as a draft with draft wording. Read the emails and
            text, send them for approval, then start the journey.
          </p>
          <ul className="jr-starter-list">
            {templates.data.map((t) => (
              <li key={t.key}>
                <div>
                  <strong>{t.name}</strong>
                  <p className="small">{t.description}</p>
                </div>
                <button
                  type="button"
                  className="secondary"
                  disabled={busy}
                  onClick={() => void addStarter(t.key)}
                >
                  Add {t.name}
                </button>
              </li>
            ))}
          </ul>
        </div>
      )}
    </section>
  );
}

// ---------- One journey ----------

interface FlowRow {
  step: JourneyStepDto;
  depth: number;
  via: string | null;
  /** The step was already shown above: this row only points back to it. */
  again: boolean;
}

/** The steps as an indented flow: each branch is indented under its yes or no; a step shown twice becomes a pointer. */
export function flowRows(steps: JourneyStepDto[], startKey: string): FlowRow[] {
  const byKey = new Map(steps.map((s) => [s.key, s]));
  const rows: FlowRow[] = [];
  const seen = new Set<string>();
  function visit(key: string | null, depth: number, via: string | null) {
    const step = key ? byKey.get(key) : undefined;
    if (!step) return;
    if (seen.has(step.key)) {
      rows.push({ step, depth, via, again: true });
      return;
    }
    seen.add(step.key);
    rows.push({ step, depth, via, again: false });
    if (step.kind === "branch" || step.kind === "wait-until") {
      visit(step.yesKey, depth + 1, step.kind === "branch" ? "Yes" : "Met");
      visit(step.noKey, depth + 1, step.kind === "branch" ? "No" : "Timed out");
    } else visit(step.nextKey, depth, null);
  }
  visit(startKey, 0, null);
  for (const s of steps) if (!seen.has(s.key)) visit(s.key, 0, "Not reachable");
  return rows;
}

function stepSummary(s: JourneyStepDto) {
  switch (s.kind) {
    case "email":
    case "sms":
      return s.contentTitle ?? "No content chosen";
    case "task":
      return s.taskTitle ?? "";
    case "wait":
      return waitText(s.waitHours);
    case "wait-until":
      return `until ${s.condition ?? "the condition"}, up to ${waitText(s.timeoutHours)}`;
    case "branch":
      return `if ${s.condition ?? "the condition"}`;
    default:
      return "";
  }
}

function JourneyScreen({ id, manage }: { id: string; manage: boolean }) {
  const load = useLoad(() => getJourney(id), [id]);
  const [editing, setEditing] = useState(false);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  async function act(
    work: () => Promise<unknown>,
    then?: (r: unknown) => void,
  ) {
    setBusy(true);
    setError(null);
    try {
      const r = await work();
      then?.(r);
      load.reload();
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  if (load.error && !load.data) return <ErrorText error={load.error} />;
  if (!load.data)
    return <Skeleton rows={4} variant="table" label="Loading journey…" />;
  const { journey: j, steps, problems, enrolments } = load.data;

  if (editing)
    return (
      <JourneyEditor
        existing={load.data}
        onCancel={() => setEditing(false)}
        onDone={() => {
          setEditing(false);
          load.reload();
        }}
      />
    );

  const rows = flowRows(steps, j.startKey);
  return (
    <section aria-labelledby="jr-name" className="stack">
      <p>
        <a href="#/marketing/journeys">← All journeys</a>
      </p>
      <div className="gx-section-head">
        <div>
          <h2 id="jr-name">
            {j.name}{" "}
            <span className={`badge ${statusTone[j.status]}`}>
              {cap(j.status)}
            </span>
          </h2>
          <p className="small">
            Starts when: {j.trigger}
            {j.campaignName && ` · campaign ${j.campaignName}`} ·{" "}
            {j.enrolled.active} in progress, {j.enrolled.completed} finished,{" "}
            {j.enrolled.stopped} left
            {j.version > 1 && ` · version ${j.version}`}
          </p>
          <p className="small muted">
            People leave when they unsubscribe or lose consent
            {j.exitOnCustomer ? ", become a paying customer," : ""} or you
            remove them.
          </p>
        </div>
        {manage && (
          <div className="row">
            {j.status !== "active" ? (
              <button
                type="button"
                className="primary"
                disabled={busy}
                onClick={() => void act(() => journeyAction(id, "activate"))}
              >
                {j.status === "paused" ? "Resume" : "Start"}
              </button>
            ) : (
              <button
                type="button"
                className="secondary"
                disabled={busy}
                onClick={() => void act(() => journeyAction(id, "pause"))}
              >
                Pause
              </button>
            )}
            {!j.locked && (
              <button
                type="button"
                className="secondary"
                onClick={() => setEditing(true)}
              >
                Edit steps
              </button>
            )}
            <button
              type="button"
              className="secondary"
              disabled={busy}
              onClick={() =>
                void act(
                  () => journeyAction(id, "copy"),
                  (r) =>
                    (location.hash = `#/marketing/journeys/${(r as JourneySummary).id}`),
                )
              }
            >
              Copy to new version
            </button>
          </div>
        )}
      </div>
      <ErrorText error={error} />
      {j.locked && (
        <p className="notice" role="note">
          People have joined, so the steps are locked. Pause it, or copy it to a
          new version and change the copy.
        </p>
      )}
      {problems.length > 0 && (
        <div className="notice warn" role="alert">
          <strong>Fix before starting:</strong>
          <ul>
            {problems.map((p) => (
              <li key={p}>{p}</li>
            ))}
          </ul>
        </div>
      )}

      <div className="card">
        <h3 className="jr-h3">Flow</h3>
        <p className="small muted">
          Counts show how many people have passed each step and how many are on
          it now. Opens use a small tracking image, and some mail apps load it
          without the person reading, so clicks are the safer thing to branch
          on.
        </p>
        <ol className="jr-flow" aria-label="Journey flow">
          {rows.map((r, i) => (
            <li
              key={`${r.step.key}-${i}`}
              className={`jr-row jr-depth-${Math.min(r.depth, 6)}`}
            >
              {r.via && <span className="jr-via">{r.via}</span>}
              <span className="jr-kind">{kindLabel(r.step.kind)}</span>
              {r.again ? (
                <span className="muted">
                  {" "}
                  goes to step “{r.step.key}” (shown above)
                </span>
              ) : (
                <>
                  <span className="jr-text"> {stepSummary(r.step)}</span>
                  {(r.step.kind === "email" || r.step.kind === "sms") &&
                    r.step.contentStatus &&
                    !r.step.ready && (
                      <span className="badge warn">
                        {" "}
                        Content {r.step.contentStatus.replace("-", " ")}: needs
                        approval
                      </span>
                    )}
                  <span className="jr-counts small">
                    {r.step.passed} passed · {r.step.waiting} waiting
                    {r.step.kind === "email" &&
                      r.step.sent > 0 &&
                      ` · ${r.step.sent} sent, ${r.step.opened} opened, ${r.step.clicked} clicked`}
                  </span>
                </>
              )}
            </li>
          ))}
        </ol>
      </div>

      <div className="card">
        <h3 className="jr-h3">People</h3>
        {enrolments.length === 0 ? (
          <p className="muted">
            Nobody has joined yet. People join when this journey is started and
            they match.
          </p>
        ) : (
          <ul className="jr-people">
            {enrolments.map((p) => (
              <li key={p.id}>
                <details>
                  <summary>
                    <strong>{p.name || "Unnamed"}</strong>{" "}
                    <span
                      className={`badge ${p.status === "active" ? "ok" : p.status === "completed" ? "neutral" : "warn"}`}
                    >
                      {p.status === "stopped"
                        ? "Left"
                        : p.status === "active"
                          ? "In progress"
                          : "Finished"}
                    </span>{" "}
                    <span className="small muted">
                      {p.status === "active"
                        ? `on “${p.currentKey}”${p.note ? `, held: ${p.note}` : `, next check ${formatDate(p.nextRunUtc)}`}`
                        : p.exitReason
                          ? p.exitReason
                          : ""}
                    </span>
                  </summary>
                  <ol
                    className="jr-path"
                    aria-label={`Path for ${p.name || "this person"}`}
                  >
                    {p.path.map((x, i) => (
                      <li key={i}>
                        <span className="jr-kind">{x.stepKey}</span> {x.outcome}{" "}
                        <span className="small muted">
                          {formatDate(x.atUtc)}
                        </span>
                      </li>
                    ))}
                    {p.path.length === 0 && (
                      <li className="muted">No steps yet.</li>
                    )}
                  </ol>
                  {manage && p.status === "active" && (
                    <ConfirmButton
                      label="Remove from journey"
                      question={`Remove ${p.name || "this person"} from the journey?`}
                      confirmLabel="Yes, remove"
                      className="secondary"
                      onConfirm={() => act(() => removeFromJourney(id, p.id))}
                    />
                  )}
                </details>
              </li>
            ))}
          </ul>
        )}
      </div>
    </section>
  );
}

// ---------- Editor ----------

const emptyStep = (n: number): JourneyStepInput => ({
  key: `step-${n}`,
  kind: "email",
});

function fromDetail(d: JourneyDetail): JourneyInput {
  return {
    name: d.journey.name,
    triggerKind: d.journey.triggerKind,
    triggerValue: d.journey.triggerValue,
    campaignId: d.journey.campaignId,
    exitOnCustomer: d.journey.exitOnCustomer,
    startKey: d.journey.startKey,
    steps: d.steps.map((s) => ({
      key: s.key,
      kind: s.kind,
      label: s.label,
      contentDraftId: s.contentDraftId,
      waitHours: s.waitHours,
      timeoutHours: s.timeoutHours,
      conditionKind: s.conditionKind,
      conditionValue: s.conditionValue,
      refKey: s.refKey,
      taskTitle: s.taskTitle,
      nextKey: s.nextKey,
      yesKey: s.yesKey,
      noKey: s.noKey,
    })),
  };
}

function JourneyEditor({
  existing,
  onCancel,
  onDone,
}: {
  existing?: JourneyDetail;
  onCancel?: () => void;
  onDone: (id: string) => void;
}) {
  const initial: JourneyInput = existing
    ? fromDetail(existing)
    : {
        name: "",
        triggerKind: "trial-state",
        triggerValue: trialStates[0].value,
        exitOnCustomer: true,
        startKey: "step-1",
        steps: [emptyStep(1)],
      };
  const [form, setForm] = useState<JourneyInput>(initial);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const content = useLoad(
    async () =>
      (await getContent()).items.filter(
        (c) => c.type === "email" || c.type === "sms",
      ),
    [],
  );
  const keys = form.steps.map((s) => s.key);

  const setStep = (i: number, patch: Partial<JourneyStepInput>) => {
    const old = form.steps[i].key;
    const renamed = patch.key !== undefined && patch.key !== old;
    const move = (k?: string | null) => (renamed && k === old ? patch.key : k);
    setForm({
      ...form,
      startKey: move(form.startKey) ?? form.startKey,
      steps: form.steps.map((s, j) =>
        j === i
          ? { ...s, ...patch }
          : renamed
            ? {
                ...s,
                nextKey: move(s.nextKey),
                yesKey: move(s.yesKey),
                noKey: move(s.noKey),
                refKey: move(s.refKey),
              }
            : s,
      ),
    });
  };

  function changeTrigger(kind: TriggerKind) {
    const value =
      kind === "trial-state"
        ? trialStates[0].value
        : kind === "lead-status"
          ? "new"
          : "";
    setForm({ ...form, triggerKind: kind, triggerValue: value });
  }

  function removeStep(i: number) {
    const gone = form.steps[i].key;
    const fix = (k?: string | null) => (k === gone ? null : k);
    const steps = form.steps
      .filter((_, j) => j !== i)
      .map((s) => ({
        ...s,
        nextKey: fix(s.nextKey),
        yesKey: fix(s.yesKey),
        noKey: fix(s.noKey),
        refKey: fix(s.refKey),
      }));
    setForm({
      ...form,
      steps,
      startKey: form.startKey === gone ? (steps[0]?.key ?? "") : form.startKey,
    });
  }

  function addStep() {
    let n = form.steps.length + 1;
    while (keys.includes(`step-${n}`)) n++;
    setForm({ ...form, steps: [...form.steps, emptyStep(n)] });
  }

  async function submit(e: FormEvent) {
    e.preventDefault();
    setBusy(true);
    setError(null);
    try {
      const body = { ...form, campaignId: form.campaignId?.trim() || null };
      const saved = existing
        ? await updateJourney(existing.journey.id, body)
        : await createJourney(body);
      onDone(saved.id);
    } catch (err) {
      setError(errorMessage(err));
      setBusy(false);
    }
  }

  return (
    <form
      className="card grid-form jr-editor"
      onSubmit={submit}
      aria-label={existing ? "Edit journey" : "New journey"}
    >
      <p>
        <a href="#/marketing/journeys">← All journeys</a>
      </p>
      <div className="field">
        <label htmlFor="jr-name-in">Name</label>
        <input
          id="jr-name-in"
          required
          maxLength={200}
          value={form.name}
          onChange={(e) => setForm({ ...form, name: e.target.value })}
        />
      </div>
      <div className="field">
        <label htmlFor="jr-trigger">Starts when</label>
        <select
          id="jr-trigger"
          value={form.triggerKind}
          onChange={(e) => changeTrigger(e.target.value as TriggerKind)}
        >
          {triggerKinds.map((t) => (
            <option key={t.value} value={t.value}>
              {t.label}
            </option>
          ))}
        </select>
      </div>
      <div className="field">
        <label htmlFor="jr-trigger-value">
          {form.triggerKind === "tag"
            ? "Tag"
            : form.triggerKind === "lead-status"
              ? "Lead status"
              : "Trial stage"}
        </label>
        {form.triggerKind === "tag" ? (
          <input
            id="jr-trigger-value"
            required
            maxLength={60}
            value={form.triggerValue}
            onChange={(e) => setForm({ ...form, triggerValue: e.target.value })}
          />
        ) : (
          <select
            id="jr-trigger-value"
            value={form.triggerValue}
            onChange={(e) => setForm({ ...form, triggerValue: e.target.value })}
          >
            {form.triggerKind === "trial-state"
              ? trialStates.map((s) => (
                  <option key={s.value} value={s.value}>
                    {s.label}
                  </option>
                ))
              : leadStatuses
                  .filter((s) => s !== "won" && s !== "do-not-contact")
                  .map((s) => (
                    <option key={s} value={s}>
                      {leadStatusLabels[s]}
                    </option>
                  ))}
          </select>
        )}
        <span className="small muted">
          Only people with email consent join.
        </span>
      </div>
      <div className="field">
        <label htmlFor="jr-campaign">Campaign id (optional)</label>
        <input
          id="jr-campaign"
          value={form.campaignId ?? ""}
          onChange={(e) => setForm({ ...form, campaignId: e.target.value })}
        />
        <span className="small muted">
          The campaign must be approved and not paused for this journey to send.
        </span>
      </div>
      <label className="jr-check">
        <input
          type="checkbox"
          checked={form.exitOnCustomer}
          onChange={(e) =>
            setForm({ ...form, exitOnCustomer: e.target.checked })
          }
        />{" "}
        Leave the journey when they become a paying customer
      </label>
      <p className="small muted">
        People always leave if they unsubscribe or lose consent.
      </p>

      <fieldset className="jr-steps">
        <legend>Steps</legend>
        <p className="small muted">
          Each step says which step comes next. If / else and “wait until” take
          two ways. The flow ends at an End step.
        </p>
        <div className="field">
          <label htmlFor="jr-start">First step</label>
          <select
            id="jr-start"
            value={form.startKey}
            onChange={(e) => setForm({ ...form, startKey: e.target.value })}
          >
            {keys.map((k) => (
              <option key={k} value={k}>
                {k}
              </option>
            ))}
          </select>
        </div>
        {form.steps.map((s, i) => (
          <StepEditor
            key={i}
            index={i}
            step={s}
            keys={keys}
            content={content.data}
            onChange={(patch) => setStep(i, patch)}
            onRemove={form.steps.length > 1 ? () => removeStep(i) : undefined}
          />
        ))}
        {form.steps.length < 40 && (
          <button type="button" className="secondary" onClick={addStep}>
            Add a step
          </button>
        )}
      </fieldset>
      <ErrorText error={error} />
      <div className="row">
        <button type="submit" className="primary" disabled={busy}>
          {existing ? "Save journey" : "Create journey"}
        </button>
        {onCancel && (
          <button type="button" className="secondary" onClick={onCancel}>
            Cancel
          </button>
        )}
      </div>
    </form>
  );
}

function KeySelect({
  id,
  label,
  value,
  keys,
  self,
  onChange,
}: {
  id: string;
  label: string;
  value: string | null | undefined;
  keys: string[];
  self: string;
  onChange: (v: string | null) => void;
}) {
  return (
    <div className="field">
      <label htmlFor={id}>{label}</label>
      <select
        id={id}
        value={value ?? ""}
        onChange={(e) => onChange(e.target.value || null)}
      >
        <option value="">Choose a step…</option>
        {keys
          .filter((k) => k !== self)
          .map((k) => (
            <option key={k} value={k}>
              {k}
            </option>
          ))}
      </select>
    </div>
  );
}

function StepEditor({
  index,
  step: s,
  keys,
  content,
  onChange,
  onRemove,
}: {
  index: number;
  step: JourneyStepInput;
  keys: string[];
  content: ContentSummary[] | null;
  onChange: (patch: Partial<JourneyStepInput>) => void;
  onRemove?: () => void;
}) {
  const p = `jr-s${index}`;
  const isSend = s.kind === "email" || s.kind === "sms";
  const twoWay = s.kind === "branch" || s.kind === "wait-until";
  const hasCondition = twoWay;
  const days = Math.floor((s.waitHours ?? 0) / 24);
  const hours = (s.waitHours ?? 0) % 24;
  const tDays = Math.floor((s.timeoutHours ?? 0) / 24);
  const tHours = (s.timeoutHours ?? 0) % 24;
  const emailKeys = (keys ?? []).filter((_, i) => i !== index);
  const options = (content ?? []).filter((c) => c.type === s.kind);
  return (
    <div className="jr-step" role="group" aria-label={`Step ${index + 1}`}>
      <div className="jr-step-head">
        <h4 className="jr-h4">Step {index + 1}</h4>
        {onRemove && (
          <button type="button" className="secondary" onClick={onRemove}>
            Remove<span className="visually-hidden"> step {index + 1}</span>
          </button>
        )}
      </div>
      <div className="field">
        <label htmlFor={`${p}-key`}>Step id</label>
        <input
          id={`${p}-key`}
          required
          pattern="[a-z0-9][a-z0-9\-]*"
          maxLength={40}
          value={s.key}
          onChange={(e) => onChange({ key: e.target.value.toLowerCase() })}
        />
      </div>
      <div className="field">
        <label htmlFor={`${p}-kind`}>What it does</label>
        <select
          id={`${p}-kind`}
          value={s.kind}
          onChange={(e) =>
            onChange({ kind: e.target.value as StepKind, contentDraftId: null })
          }
        >
          {stepKinds.map((k) => (
            <option key={k.value} value={k.value}>
              {k.label}
            </option>
          ))}
        </select>
      </div>
      {isSend && (
        <div className="field">
          <label htmlFor={`${p}-content`}>
            {s.kind === "sms" ? "SMS content" : "Email content"}
          </label>
          <select
            id={`${p}-content`}
            required
            value={s.contentDraftId ?? ""}
            onChange={(e) =>
              onChange({ contentDraftId: e.target.value || null })
            }
          >
            <option value="">
              {content === null ? "Loading…" : "Choose…"}
            </option>
            {options.map((c) => (
              <option key={c.id} value={c.id}>
                {c.title} ({c.status.replace("-", " ")})
              </option>
            ))}
          </select>
          <span className="small muted">
            It must be approved before the journey can start.
          </span>
        </div>
      )}
      {s.kind === "task" && (
        <div className="field">
          <label htmlFor={`${p}-task`}>Task title</label>
          <input
            id={`${p}-task`}
            required
            maxLength={300}
            value={s.taskTitle ?? ""}
            onChange={(e) => onChange({ taskTitle: e.target.value })}
          />
          <span className="small muted">
            Use {"{practice}"} for the practice's name. It goes to the lead's
            owner, or the sales queue.
          </span>
        </div>
      )}
      {s.kind === "wait" && (
        <div className="row">
          <div className="field">
            <label htmlFor={`${p}-days`}>Days</label>
            <input
              id={`${p}-days`}
              type="number"
              min={0}
              max={90}
              value={days}
              onChange={(e) =>
                onChange({ waitHours: Number(e.target.value) * 24 + hours })
              }
            />
          </div>
          <div className="field">
            <label htmlFor={`${p}-hours`}>Hours</label>
            <input
              id={`${p}-hours`}
              type="number"
              min={0}
              max={23}
              value={hours}
              onChange={(e) =>
                onChange({ waitHours: days * 24 + Number(e.target.value) })
              }
            />
          </div>
        </div>
      )}
      {hasCondition && (
        <>
          <div className="field">
            <label htmlFor={`${p}-cond`}>Condition</label>
            <select
              id={`${p}-cond`}
              value={s.conditionKind ?? ""}
              onChange={(e) =>
                onChange({
                  conditionKind: e.target.value || null,
                  conditionValue: null,
                  refKey: null,
                })
              }
            >
              <option value="">Choose…</option>
              {conditionKinds.map((c) => (
                <option key={c.value} value={c.value}>
                  {c.label}
                </option>
              ))}
            </select>
          </div>
          {(s.conditionKind === "clicked" || s.conditionKind === "opened") && (
            <KeySelect
              id={`${p}-ref`}
              label="Which email step"
              value={s.refKey}
              keys={emailKeys}
              self={s.key}
              onChange={(v) => onChange({ refKey: v })}
            />
          )}
          {s.conditionKind === "lead-status" && (
            <div className="field">
              <label htmlFor={`${p}-val`}>Lead status</label>
              <select
                id={`${p}-val`}
                value={s.conditionValue ?? ""}
                onChange={(e) => onChange({ conditionValue: e.target.value })}
              >
                <option value="">Choose…</option>
                {leadStatuses.map((l) => (
                  <option key={l} value={l}>
                    {leadStatusLabels[l]}
                  </option>
                ))}
              </select>
            </div>
          )}
          {(s.conditionKind === "onboarding-at-least" ||
            s.conditionKind === "active-within-days") && (
            <div className="field">
              <label htmlFor={`${p}-val`}>
                {s.conditionKind === "onboarding-at-least" ? "Percent" : "Days"}
              </label>
              <input
                id={`${p}-val`}
                type="number"
                min={0}
                max={s.conditionKind === "onboarding-at-least" ? 100 : 365}
                value={s.conditionValue ?? ""}
                onChange={(e) => onChange({ conditionValue: e.target.value })}
              />
              <span className="small muted">
                From the trial data synced from Kavanii. No data counts as no.
              </span>
            </div>
          )}
          {s.conditionKind === "has-tag" && (
            <div className="field">
              <label htmlFor={`${p}-val`}>Tag</label>
              <input
                id={`${p}-val`}
                maxLength={60}
                value={s.conditionValue ?? ""}
                onChange={(e) => onChange({ conditionValue: e.target.value })}
              />
            </div>
          )}
        </>
      )}
      {s.kind === "wait-until" && (
        <div className="row">
          <div className="field">
            <label htmlFor={`${p}-tdays`}>Give up after (days)</label>
            <input
              id={`${p}-tdays`}
              type="number"
              min={0}
              max={90}
              value={tDays}
              onChange={(e) =>
                onChange({ timeoutHours: Number(e.target.value) * 24 + tHours })
              }
            />
          </div>
          <div className="field">
            <label htmlFor={`${p}-thours`}>and hours</label>
            <input
              id={`${p}-thours`}
              type="number"
              min={0}
              max={23}
              value={tHours}
              onChange={(e) =>
                onChange({ timeoutHours: tDays * 24 + Number(e.target.value) })
              }
            />
          </div>
        </div>
      )}
      {twoWay ? (
        <>
          <KeySelect
            id={`${p}-yes`}
            label={
              s.kind === "branch" ? "If yes, go to" : "When it happens, go to"
            }
            value={s.yesKey}
            keys={keys}
            self={s.key}
            onChange={(v) => onChange({ yesKey: v })}
          />
          <KeySelect
            id={`${p}-no`}
            label={
              s.kind === "branch" ? "If no, go to" : "If it times out, go to"
            }
            value={s.noKey}
            keys={keys}
            self={s.key}
            onChange={(v) => onChange({ noKey: v })}
          />
        </>
      ) : (
        s.kind !== "end" && (
          <KeySelect
            id={`${p}-next`}
            label="Then go to"
            value={s.nextKey}
            keys={keys}
            self={s.key}
            onChange={(v) => onChange({ nextKey: v })}
          />
        )
      )}
    </div>
  );
}
