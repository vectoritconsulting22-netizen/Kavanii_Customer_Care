// Growth → Campaigns & content → Blog schedule: regular blog posts, drafted ahead from accepted topics, approved by a
// person, and published to the website at their slot.
import { useState, type FormEvent } from "react";
import { errorMessage } from "../api";
import { RankingScore } from "./marketingRanking";
import {
  addBlogTopic,
  dayLabels,
  decideBlogTopic,
  draftBlogSlotNow,
  getBlog,
  getBlogTopics,
  pinBlogTopic,
  reorderBlogTopics,
  saveBlogSettings,
  skipBlogSlot,
  slotStateLabels,
  suggestBlogTopics,
  updateBlogTopic,
  type BlogCadence,
  type BlogDay,
  type BlogImageMode,
  type BlogOverview,
  type BlogSlot,
  type BlogTopic,
  type BlogTopicRef,
  type BlogTopicStatus,
} from "./blogApi";
import { FilterChips } from "./coreUi";
import { EmptyState, ErrorText, Skeleton, useLoad } from "./marketingShared";
import "./blog.css";

const allDays: BlogDay[] = ["mon", "tue", "wed", "thu", "fri", "sat", "sun"];

/** "2026-12-15T09:00" (Sydney) as "Tue 15 Dec, 9:00 am". */
function slotLabel(local: string): string {
  const [d, t] = local.split("T");
  const [y, m, day] = d.split("-").map(Number);
  const [h, min] = t.split(":").map(Number);
  const date = new Date(Date.UTC(y, m - 1, day));
  const wd = date.toLocaleDateString("en-AU", {
    weekday: "short",
    timeZone: "UTC",
  });
  const mon = date.toLocaleDateString("en-AU", {
    month: "short",
    timeZone: "UTC",
  });
  const hour = h % 12 === 0 ? 12 : h % 12;
  return `${wd} ${day} ${mon}, ${hour}:${String(min).padStart(2, "0")} ${h < 12 ? "am" : "pm"}`;
}

function shortDate(utc: string): string {
  return new Date(utc).toLocaleDateString("en-AU", {
    day: "numeric",
    month: "short",
    timeZone: "Australia/Sydney",
  });
}

export function BlogTab() {
  const { data, error, reload } = useLoad(() => getBlog(), []);
  const [message, setMessage] = useState<string | null>(null);
  const [topicsKey, setTopicsKey] = useState(0);
  if (error && !data) return <ErrorText error={error} />;
  if (!data)
    return (
      <Skeleton rows={5} variant="table" label="Loading the blog schedule…" />
    );
  const refresh = () => {
    reload();
    setTopicsKey((k) => k + 1);
  };
  const missing = data.checklist.filter((c) => !c.ok);

  return (
    <div className="blog">
      <section className="card blog-hero" aria-labelledby="blog-title">
        <div>
          <h2 id="blog-title">Blog schedule</h2>
          <p className="muted small">
            Posts are drafted by AI from your accepted topics{" "}
            {data.settings.leadDays} days before each slot. Someone approves
            each one, and it goes to the website at its slot. Nothing is
            published without approval. A post not approved in time moves to the
            next free slot.
          </p>
        </div>
        <dl className="blog-facts">
          <div>
            <dt>Status</dt>
            <dd>
              {!data.settings.enabled
                ? "Not set up"
                : data.settings.paused
                  ? "Paused"
                  : missing.length
                    ? "Not ready"
                    : "Running"}
            </dd>
          </div>
          <div>
            <dt>Accepted topics</dt>
            <dd>{data.acceptedTopics}</dd>
          </div>
          <div>
            <dt>Drafts this month</dt>
            <dd>
              {data.draftsThisMonth} of {data.settings.monthlyCap}
            </dd>
          </div>
        </dl>
      </section>

      {message && (
        <p className="notice ok" role="status">
          {message}
        </p>
      )}

      <Checklist data={data} />
      <Slots data={data} onChanged={refresh} onMessage={setMessage} />
      <Topics
        key={topicsKey}
        canManage={data.canManage}
        aiConfigured={data.aiConfigured}
        onChanged={refresh}
      />
      {data.canManage && (
        <ScheduleSettings
          data={data}
          onSaved={refresh}
          onMessage={setMessage}
        />
      )}
    </div>
  );
}

function Checklist({ data }: { data: BlogOverview }) {
  const missing = data.checklist.filter((c) => !c.ok);
  if (missing.length === 0) return null;
  return (
    <section className="card" aria-labelledby="blog-check">
      <h3 id="blog-check">Before it can run</h3>
      <ul className="blog-checklist">
        {data.checklist.map((c) => (
          <li key={c.key} className={c.ok ? "ok" : "todo"}>
            <span aria-hidden="true">{c.ok ? "✓" : "•"}</span>
            <span>
              <strong>{c.label}</strong>
              {!c.ok && c.fix && <span className="muted small"> {c.fix}</span>}
              {!c.ok && c.link && (
                <>
                  {" "}
                  <a href={c.link}>Open</a>
                </>
              )}
            </span>
          </li>
        ))}
      </ul>
      <p className="small muted">
        Your website must build its blog from Markdown files in the GitHub
        folder set in Settings (default content/blog).
      </p>
    </section>
  );
}

function Slots({
  data,
  onChanged,
  onMessage,
}: {
  data: BlogOverview;
  onChanged: () => void;
  onMessage: (m: string | null) => void;
}) {
  const [busy, setBusy] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [topics, setTopics] = useState<BlogTopic[] | null>(null);
  const [pinning, setPinning] = useState<string | null>(null);

  async function act(id: string, fn: () => Promise<unknown>, done?: string) {
    setBusy(id);
    setError(null);
    try {
      await fn();
      onMessage(done ?? null);
      onChanged();
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(null);
    }
  }

  async function startPin(id: string) {
    setPinning(id);
    if (!topics) {
      try {
        setTopics((await getBlogTopics("accepted")).items);
      } catch (e) {
        setError(errorMessage(e));
      }
    }
  }

  if (!data.settings.enabled)
    return (
      <section className="card">
        <EmptyState
          icon="clock"
          title="No schedule yet"
          text="Choose the days and time in Schedule settings below, then save."
        />
      </section>
    );

  const now = Date.now();
  return (
    <section className="card" aria-labelledby="blog-slots">
      <h3 id="blog-slots">Upcoming posts</h3>
      <ErrorText error={error} />
      {data.slots.length === 0 ? (
        <p className="muted">No slots in the next 8 weeks.</p>
      ) : (
        <table className="responsive blog-table">
          <thead>
            <tr>
              <th scope="col">When (Sydney)</th>
              <th scope="col">Post</th>
              <th scope="col">State</th>
              <th scope="col">
                <span className="visually-hidden">Actions</span>
              </th>
            </tr>
          </thead>
          <tbody>
            {data.slots.map(({ slot, nextTopic }) => (
              <SlotRow
                key={slot.id}
                slot={slot}
                nextTopic={nextTopic}
                future={new Date(slot.slotUtc).getTime() > now}
                canManage={data.canManage}
                busy={busy === slot.id}
                pinning={pinning === slot.id}
                topics={topics}
                onSkip={(skip) =>
                  act(slot.id, () => skipBlogSlot(slot.id, skip))
                }
                onDraft={() =>
                  act(
                    slot.id,
                    () => draftBlogSlotNow(slot.id),
                    "Drafted. It is waiting for review.",
                  )
                }
                onPin={() => startPin(slot.id)}
                onPinned={(topicId) => {
                  setPinning(null);
                  void act(slot.id, () => pinBlogTopic(slot.id, topicId));
                }}
                onCancelPin={() => setPinning(null)}
              />
            ))}
          </tbody>
        </table>
      )}
    </section>
  );
}

function SlotRow({
  slot,
  nextTopic,
  future,
  canManage,
  busy,
  pinning,
  topics,
  onSkip,
  onDraft,
  onPin,
  onPinned,
  onCancelPin,
}: {
  slot: BlogSlot;
  nextTopic: BlogTopicRef | null;
  future: boolean;
  canManage: boolean;
  busy: boolean;
  pinning: boolean;
  topics: BlogTopic[] | null;
  onSkip: (skip: boolean) => void;
  onDraft: () => void;
  onPin: () => void;
  onPinned: (topicId: string | null) => void;
  onCancelPin: () => void;
}) {
  const state = slotStateLabels[slot.state];
  const title = slot.item?.title ?? slot.topic?.title ?? nextTopic?.title;
  const empty = !slot.item && !slot.skipped && !slot.missed && future;
  return (
    <tr className={slot.skipped || slot.missed ? "blog-dim" : undefined}>
      <td data-label="When">{slotLabel(slot.local)}</td>
      <td data-label="Post">
        {slot.item && !slot.missed ? (
          <a href={`#/marketing/board/${slot.item.id}`}>
            {title ?? "Untitled post"}
          </a>
        ) : title ? (
          <span>
            {title}
            {!slot.topic && nextTopic && (
              <span className="muted small"> (next topic in the list)</span>
            )}
            {slot.topic && !slot.item && (
              <span className="badge neutral">Pinned</span>
            )}
          </span>
        ) : (
          <span className="muted">{empty ? "No topic yet" : "—"}</span>
        )}
        {slot.missed && slot.movedToSlotId && (
          <span className="muted small"> Moved to the next free slot.</span>
        )}
        {slot.item?.ranking && (
          <>
            {" "}
            <a href={`#/marketing/board/${slot.item.id}`} title="Ranking check: advice only">
              <RankingScore
                score={slot.item.ranking.score}
                comparisonUsed={slot.item.ranking.comparisonUsed}
              />
            </a>
          </>
        )}
        {slot.item?.publishedUrl && (
          <>
            {" "}
            <a
              href={slot.item.publishedUrl}
              target="_blank"
              rel="noreferrer"
              className="small"
            >
              View live
            </a>
          </>
        )}
        {(slot.lastError || slot.item?.publishError) && !slot.missed && (
          <p className="small blog-error">
            {slot.item?.publishError ?? slot.lastError}
          </p>
        )}
        {empty && !slot.lastError && (
          <p className="small muted">
            {new Date(slot.draftsFrom).getTime() > Date.now()
              ? `Drafted from ${shortDate(slot.draftsFrom)}.`
              : "Drafted on the next run (within 15 minutes)."}
          </p>
        )}
        {pinning && (
          <div className="row blog-pin">
            <label className="visually-hidden" htmlFor={`pin-${slot.id}`}>
              Topic for this slot
            </label>
            <select
              id={`pin-${slot.id}`}
              defaultValue=""
              onChange={(e) => e.target.value && onPinned(e.target.value)}
            >
              <option value="">Choose an accepted topic…</option>
              {(topics ?? []).map((t) => (
                <option key={t.id} value={t.id}>
                  {t.title}
                </option>
              ))}
            </select>
            {slot.topic && (
              <button
                type="button"
                className="link"
                onClick={() => onPinned(null)}
              >
                Unpin
              </button>
            )}
            <button type="button" className="link" onClick={onCancelPin}>
              Cancel
            </button>
          </div>
        )}
      </td>
      <td data-label="State">
        <span className={`badge ${state.tone}`}>{state.label}</span>
      </td>
      <td data-label="Actions" className="blog-actions">
        <div className="blog-action-row">
          {canManage && empty && !pinning && (
            <>
              <button
                type="button"
                className="secondary"
                disabled={busy}
                onClick={onDraft}
              >
                {busy ? "Working…" : "Draft now"}
              </button>
              <button
                type="button"
                className="link"
                disabled={busy}
                onClick={onPin}
              >
                {slot.topic ? "Change topic" : "Pin a topic"}
              </button>
              <button
                type="button"
                className="link"
                disabled={busy}
                onClick={() => onSkip(true)}
              >
                Skip
              </button>
            </>
          )}
          {canManage && slot.skipped && future && (
            <button
              type="button"
              className="link"
              disabled={busy}
              onClick={() => onSkip(false)}
            >
              Un-skip
            </button>
          )}
          {slot.item &&
            !slot.missed &&
            ["to-review", "rejected"].includes(slot.state) && (
              <a href={`#/marketing/board/${slot.item.id}`}>Review</a>
            )}
        </div>
      </td>
    </tr>
  );
}

const topicTabs: { value: BlogTopicStatus; label: string }[] = [
  { value: "accepted", label: "Accepted" },
  { value: "suggested", label: "Suggested" },
  { value: "used", label: "Used" },
  { value: "rejected", label: "Rejected" },
];

function Topics({
  canManage,
  aiConfigured,
  onChanged,
}: {
  canManage: boolean;
  aiConfigured: boolean;
  onChanged: () => void;
}) {
  const [status, setStatus] = useState<BlogTopicStatus>("accepted");
  const { data, error, reload } = useLoad(
    () => getBlogTopics(status),
    [status],
  );
  const [adding, setAdding] = useState(false);
  const [editing, setEditing] = useState<string | null>(null);
  const [busy, setBusy] = useState<string | null>(null);
  const [actionError, setActionError] = useState<string | null>(null);
  const [note, setNote] = useState<string | null>(null);

  async function act(key: string, fn: () => Promise<unknown>) {
    setBusy(key);
    setActionError(null);
    try {
      await fn();
      reload();
      onChanged();
    } catch (e) {
      setActionError(errorMessage(e));
    } finally {
      setBusy(null);
    }
  }

  async function move(index: number, by: -1 | 1) {
    if (!data) return;
    const ids = data.items.map((t) => t.id);
    const [moved] = ids.splice(index, 1);
    ids.splice(index + by, 0, moved);
    await act("reorder", () => reorderBlogTopics(ids));
  }

  async function suggest() {
    setNote(null);
    await act("suggest", async () => {
      const r = await suggestBlogTopics();
      setNote(
        r.message ??
          `${r.created} new topic${r.created === 1 ? "" : "s"} suggested. Accept the ones you want under Suggested.`,
      );
      if (r.created > 0) setStatus("suggested");
    });
  }

  return (
    <section className="card" aria-labelledby="blog-topics">
      <div className="blog-head">
        <h3 id="blog-topics">Topics</h3>
        {canManage && (
          <div className="row">
            <button
              type="button"
              className="secondary"
              onClick={() => setAdding(true)}
              disabled={adding}
            >
              Add a topic
            </button>
            <button
              type="button"
              className="secondary"
              onClick={suggest}
              disabled={busy !== null || !aiConfigured}
            >
              {busy === "suggest" ? "Thinking…" : "Suggest topics"}
            </button>
          </div>
        )}
      </div>
      <p className="small muted">
        Accepted topics are written in this order. Suggestions come from your
        SEO keyword ideas, tracked keywords and AI search questions, and wait
        here until someone accepts them. A warning shows when a topic looks like
        something already written, including posts already on the website.
      </p>
      {note && (
        <p className="notice ok" role="status">
          {note}
        </p>
      )}
      <ErrorText error={actionError ?? error} />
      {adding && (
        <TopicForm
          onCancel={() => setAdding(false)}
          onSave={async (body) => {
            await addBlogTopic(body);
            setAdding(false);
            setStatus("accepted");
            reload();
            onChanged();
          }}
        />
      )}
      <FilterChips
        label="Topic status"
        value={status}
        onChange={(v) => setStatus(v as BlogTopicStatus)}
        options={topicTabs.map((t) => ({
          ...t,
          count: data?.counts[t.value] ?? null,
        }))}
      />
      {!data && !error && <Skeleton rows={3} label="Loading topics…" />}
      {data && data.items.length === 0 && (
        <EmptyState
          icon="sparkles"
          title={
            status === "accepted" ? "No accepted topics" : `No ${status} topics`
          }
          text={
            status === "accepted"
              ? "Add a topic, or ask for suggestions and accept the good ones."
              : undefined
          }
        />
      )}
      {data && data.items.length > 0 && (
        <ol className="blog-topics">
          {data.items.map((t, i) =>
            editing === t.id ? (
              <li key={t.id}>
                <TopicForm
                  topic={t}
                  onCancel={() => setEditing(null)}
                  onSave={async (body) => {
                    await updateBlogTopic(t.id, body);
                    setEditing(null);
                    reload();
                  }}
                />
              </li>
            ) : (
              <li key={t.id} className="blog-topic">
                <div>
                  <strong>{t.title}</strong>
                  {t.keyword && (
                    <span className="muted small"> · {t.keyword}</span>
                  )}
                  {t.source === "ai" && (
                    <span className="badge info">AI idea</span>
                  )}
                  {t.pinnedTo && (
                    <span className="badge neutral">
                      Pinned to {shortDate(t.pinnedTo)}
                    </span>
                  )}
                  {t.why && <p className="small muted">{t.why}</p>}
                  {t.notes && <p className="small">{t.notes}</p>}
                  {t.similarTo && (
                    <p className="small blog-warn">
                      Looks close to an existing post: “{t.similarTo}”
                    </p>
                  )}
                </div>
                {canManage && (
                  <div className="row blog-topic-actions">
                    {status === "accepted" && (
                      <>
                        <button
                          type="button"
                          className="link"
                          disabled={busy !== null || i === 0}
                          onClick={() => move(i, -1)}
                          aria-label={`Move ${t.title} up`}
                        >
                          ↑
                        </button>
                        <button
                          type="button"
                          className="link"
                          disabled={
                            busy !== null || i === data.items.length - 1
                          }
                          onClick={() => move(i, 1)}
                          aria-label={`Move ${t.title} down`}
                        >
                          ↓
                        </button>
                      </>
                    )}
                    {(status === "suggested" || status === "rejected") && (
                      <button
                        type="button"
                        className="primary"
                        disabled={busy !== null}
                        onClick={() =>
                          act(t.id, () => decideBlogTopic(t.id, true))
                        }
                      >
                        Accept
                      </button>
                    )}
                    {status !== "used" && (
                      <button
                        type="button"
                        className="link"
                        disabled={busy !== null}
                        onClick={() => setEditing(t.id)}
                      >
                        Edit
                      </button>
                    )}
                    {(status === "suggested" || status === "accepted") && (
                      <button
                        type="button"
                        className="link"
                        disabled={busy !== null}
                        onClick={() =>
                          act(t.id, () => decideBlogTopic(t.id, false))
                        }
                      >
                        Reject
                      </button>
                    )}
                  </div>
                )}
              </li>
            ),
          )}
        </ol>
      )}
    </section>
  );
}

function TopicForm({
  topic,
  onSave,
  onCancel,
}: {
  topic?: BlogTopic;
  onSave: (body: {
    title: string;
    keyword: string;
    notes: string;
  }) => Promise<void>;
  onCancel: () => void;
}) {
  const [title, setTitle] = useState(topic?.title ?? "");
  const [keyword, setKeyword] = useState(topic?.keyword ?? "");
  const [notes, setNotes] = useState(topic?.notes ?? "");
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const id = topic?.id ?? "new";

  async function submit(e: FormEvent) {
    e.preventDefault();
    setBusy(true);
    setError(null);
    try {
      await onSave({ title, keyword, notes });
    } catch (err) {
      setError(errorMessage(err));
    } finally {
      setBusy(false);
    }
  }

  return (
    <form className="blog-form" onSubmit={submit}>
      <label htmlFor={`bt-title-${id}`}>Working title</label>
      <input
        id={`bt-title-${id}`}
        value={title}
        maxLength={200}
        onChange={(e) => setTitle(e.target.value)}
        required
      />
      <label htmlFor={`bt-kw-${id}`}>Target keyword (optional)</label>
      <input
        id={`bt-kw-${id}`}
        value={keyword}
        maxLength={120}
        onChange={(e) => setKeyword(e.target.value)}
      />
      <label htmlFor={`bt-notes-${id}`}>Notes for the writer (optional)</label>
      <textarea
        id={`bt-notes-${id}`}
        rows={3}
        value={notes}
        maxLength={2000}
        onChange={(e) => setNotes(e.target.value)}
      />
      <ErrorText error={error} />
      <div className="row">
        <button
          type="submit"
          className="primary"
          disabled={busy || title.trim().length < 5}
        >
          {busy ? "Saving…" : topic ? "Save" : "Add topic"}
        </button>
        <button type="button" className="secondary" onClick={onCancel}>
          Cancel
        </button>
      </div>
    </form>
  );
}

function ScheduleSettings({
  data,
  onSaved,
  onMessage,
}: {
  data: BlogOverview;
  onSaved: () => void;
  onMessage: (m: string | null) => void;
}) {
  const s = data.settings;
  const [days, setDays] = useState<BlogDay[]>(s.days.length ? s.days : ["tue"]);
  const [time, setTime] = useState(s.time);
  const [cadence, setCadence] = useState<BlogCadence>(s.cadence);
  const [leadDays, setLeadDays] = useState(s.leadDays);
  const [reminderDays, setReminderDays] = useState(s.reminderDays);
  const [imageMode, setImageMode] = useState<BlogImageMode>(s.imageMode);
  const [monthlyCap, setMonthlyCap] = useState(s.monthlyCap);
  const [emails, setEmails] = useState(s.reminderEmails ?? "");
  const [paused, setPaused] = useState(s.paused);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  function toggle(d: BlogDay) {
    setDays((cur) =>
      cur.includes(d)
        ? cur.filter((x) => x !== d)
        : allDays.filter((x) => cur.includes(x) || x === d),
    );
  }

  async function submit(e: FormEvent) {
    e.preventDefault();
    setBusy(true);
    setError(null);
    try {
      await saveBlogSettings({
        days,
        time,
        cadence,
        leadDays,
        reminderDays,
        imageMode,
        monthlyCap,
        reminderEmails: emails,
        paused,
      });
      onMessage(
        s.enabled
          ? "Schedule saved."
          : 'Schedule saved. A "Blog" campaign was created: submit it for approval in Campaigns so posts can be drafted and published.',
      );
      onSaved();
    } catch (err) {
      setError(errorMessage(err));
    } finally {
      setBusy(false);
    }
  }

  return (
    <section className="card" aria-labelledby="blog-settings">
      <h3 id="blog-settings">Schedule settings</h3>
      <form className="blog-form" onSubmit={submit}>
        <fieldset>
          <legend>Days (up to 3)</legend>
          <div className="row blog-days">
            {allDays.map((d) => (
              <label key={d} className="blog-day">
                <input
                  type="checkbox"
                  checked={days.includes(d)}
                  onChange={() => toggle(d)}
                />{" "}
                {dayLabels[d]}
              </label>
            ))}
          </div>
        </fieldset>
        <div className="blog-grid">
          <div>
            <label htmlFor="blog-time">Time (Sydney)</label>
            <input
              id="blog-time"
              type="time"
              value={time}
              onChange={(e) => setTime(e.target.value)}
              required
            />
          </div>
          <div>
            <label htmlFor="blog-cadence">How often</label>
            <select
              id="blog-cadence"
              value={cadence}
              onChange={(e) => setCadence(e.target.value as BlogCadence)}
            >
              <option value="weekly">Every week</option>
              <option value="fortnightly">Every second week</option>
              <option value="monthly">Monthly (first of those days)</option>
            </select>
          </div>
          <div>
            <label htmlFor="blog-lead">Draft this many days before</label>
            <input
              id="blog-lead"
              type="number"
              min={1}
              max={21}
              value={leadDays}
              onChange={(e) => setLeadDays(Number(e.target.value))}
            />
          </div>
          <div>
            <label htmlFor="blog-remind">Remind this many days before</label>
            <input
              id="blog-remind"
              type="number"
              min={0}
              max={20}
              value={reminderDays}
              onChange={(e) => setReminderDays(Number(e.target.value))}
            />
          </div>
          <div>
            <label htmlFor="blog-image">Image</label>
            <select
              id="blog-image"
              value={imageMode}
              onChange={(e) => setImageMode(e.target.value as BlogImageMode)}
            >
              <option value="ai">AI image (default image if that fails)</option>
              <option value="default">The default campaign image</option>
              <option value="none">No image</option>
            </select>
            {imageMode === "ai" && !data.imagesConfigured && (
              <p className="small muted">
                AI images aren't set up, so the default image is used.
              </p>
            )}
          </div>
          <div>
            <label htmlFor="blog-cap">Most AI drafts a month</label>
            <input
              id="blog-cap"
              type="number"
              min={1}
              max={60}
              value={monthlyCap}
              onChange={(e) => setMonthlyCap(Number(e.target.value))}
            />
          </div>
        </div>
        <label htmlFor="blog-emails">Send reminders to (optional)</label>
        <input
          id="blog-emails"
          value={emails}
          placeholder="Empty: the Blog campaign's owner"
          onChange={(e) => setEmails(e.target.value)}
        />
        {s.enabled && (
          <label className="blog-day">
            <input
              type="checkbox"
              checked={paused}
              onChange={(e) => setPaused(e.target.checked)}
            />{" "}
            Pause drafting (approved posts still publish at their slot)
          </label>
        )}
        <ErrorText error={error} />
        <div className="row">
          <button
            type="submit"
            className="primary"
            disabled={busy || days.length === 0}
          >
            {busy
              ? "Saving…"
              : s.enabled
                ? "Save schedule"
                : "Start the schedule"}
          </button>
        </div>
      </form>
    </section>
  );
}
