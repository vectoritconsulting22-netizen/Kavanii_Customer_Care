// Campaigns & content → Calendar: week and month views of everything scheduled (Sydney time), with drag or "Move" to
// reschedule studio items; and "Make social posts" for a blog post (shown on the content board).
import { useMemo, useState } from "react";
import { errorMessage } from "../api";
import { EmptyState, ErrorText, Skeleton, useLoad } from "./marketingShared";
import {
  scheduleStudioItem,
  studioChannelLabels,
  type StudioChannel,
} from "./marketingStudioApi";
import {
  getContentCalendar,
  getRepurposeOptions,
  repurposeItem,
  type CalendarKind,
  type ContentCalendarEntry,
  type RepurposeResult,
} from "./marketingCalendarApi";
import "./marketingCalendar.css";

const zone = "Australia/Sydney";

// ---------- Dates (all in Sydney; plain yyyy-MM-dd strings so the browser's own zone never matters) ----------

const pad = (n: number) => String(n).padStart(2, "0");
const toIso = (d: Date) =>
  `${d.getUTCFullYear()}-${pad(d.getUTCMonth() + 1)}-${pad(d.getUTCDate())}`;
const fromIso = (s: string) => new Date(`${s}T00:00:00Z`);
export const addDays = (s: string, n: number) =>
  toIso(new Date(fromIso(s).getTime() + n * 86400000));
/** Monday of the week containing the date. */
export const weekStart = (s: string) =>
  addDays(s, -((fromIso(s).getUTCDay() + 6) % 7));
const monthFirst = (s: string) => `${s.slice(0, 7)}-01`;
const addMonths = (s: string, n: number) => {
  const d = fromIso(monthFirst(s));
  d.setUTCMonth(d.getUTCMonth() + n);
  return toIso(d);
};

export function sydneyToday(): string {
  return new Date().toLocaleDateString("en-CA", { timeZone: zone });
}

function sydneyOffsetMs(utcMs: number): number {
  const p = new Intl.DateTimeFormat("en-GB", {
    timeZone: zone,
    hourCycle: "h23",
    year: "numeric",
    month: "2-digit",
    day: "2-digit",
    hour: "2-digit",
    minute: "2-digit",
  }).formatToParts(new Date(utcMs));
  const g = (t: string) => Number(p.find((x) => x.type === t)!.value);
  return (
    Date.UTC(g("year"), g("month") - 1, g("day"), g("hour"), g("minute")) -
    Math.floor(utcMs / 60000) * 60000
  );
}

/** A Sydney date and time (yyyy-MM-ddTHH:mm) as a UTC instant. */
export function sydneyToUtc(local: string): Date {
  const [d, t] = local.split("T");
  const [y, mo, da] = d.split("-").map(Number);
  const [h, mi] = t.split(":").map(Number);
  const wall = Date.UTC(y, mo - 1, da, h, mi);
  let utc = wall - sydneyOffsetMs(wall);
  utc = wall - sydneyOffsetMs(utc);
  return new Date(utc);
}

const dayLabel = (s: string) =>
  fromIso(s).toLocaleDateString("en-AU", {
    weekday: "long",
    day: "numeric",
    month: "long",
    timeZone: "UTC",
  });

// ---------- Look ----------

const kindLabels: Record<CalendarKind, string> = {
  content: "Content",
  "blog-slot": "Blog slot",
  "campaign-start": "Campaign",
  "campaign-end": "Campaign",
  "ab-test": "A/B test",
  email: "Email or SMS",
};

function tone(status: string): "ok" | "info" | "warn" | "neutral" {
  if (["published", "sent", "approved", "running", "recorded"].includes(status))
    return "ok";
  if (
    ["in-review", "submitted", "to-review", "queued", "publishing"].includes(
      status,
    )
  )
    return "info";
  if (
    ["paused", "missed", "rejected", "publish-failed", "waiting"].includes(
      status,
    )
  )
    return "warn";
  return "neutral";
}

const statusLabels: Record<string, string> = {
  draft: "Draft",
  "in-review": "In review",
  approved: "Approved",
  queued: "Queued",
  published: "Published",
  skipped: "Skipped",
  missed: "Missed",
  empty: "No post yet",
  paused: "Paused",
  sent: "Sent",
  recorded: "Recorded",
};
const statusLabel = (s: string) => statusLabels[s] ?? s.replace(/-/g, " ");

const channelOptions = Object.entries(studioChannelLabels) as [
  StudioChannel,
  string,
][];

// ---------- The tab ----------

export function CalendarTab({ manage }: { manage: boolean }) {
  const [view, setView] = useState<"month" | "week">("month");
  const [anchor, setAnchor] = useState(sydneyToday);
  const [channel, setChannel] = useState("");
  const [campaign, setCampaign] = useState("");
  const [moving, setMoving] = useState<ContentCalendarEntry | null>(null);
  const [message, setMessage] = useState<string | null>(null);
  const [moveError, setMoveError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const [dragKey, setDragKey] = useState<string | null>(null);

  const first =
    view === "month" ? weekStart(monthFirst(anchor)) : weekStart(anchor);
  const lastDay =
    view === "month" ? addDays(addMonths(anchor, 1), -1) : addDays(first, 6);
  const last = addDays(weekStart(lastDay), 6);
  const days = useMemo(() => {
    const out: string[] = [];
    for (let d = first; d <= last; d = addDays(d, 1)) out.push(d);
    return out;
  }, [first, last]);

  const load = useLoad(
    () => getContentCalendar(first, last, channel, campaign),
    [first, last, channel, campaign],
  );
  const today = load.data?.today ?? sydneyToday();
  const byDay = new Map<string, ContentCalendarEntry[]>();
  for (const e of load.data?.entries ?? [])
    byDay.set(e.date, [...(byDay.get(e.date) ?? []), e]);

  const title =
    view === "month"
      ? fromIso(monthFirst(anchor)).toLocaleDateString("en-AU", {
          month: "long",
          year: "numeric",
          timeZone: "UTC",
        })
      : `${fromIso(first).toLocaleDateString("en-AU", { day: "numeric", month: "short", timeZone: "UTC" })} to ${fromIso(addDays(first, 6)).toLocaleDateString("en-AU", { day: "numeric", month: "short", year: "numeric", timeZone: "UTC" })}`;

  async function moveTo(entry: ContentCalendarEntry, local: string) {
    if (!entry.itemId) return;
    setBusy(true);
    setMoveError(null);
    setMessage(null);
    try {
      await scheduleStudioItem(entry.itemId, sydneyToUtc(local).toISOString());
      setMessage(
        `Moved “${entry.title}” to ${local.replace("T", " at ")} (Sydney time).`,
      );
      setMoving(null);
      load.reload();
    } catch (e) {
      setMoveError(errorMessage(e));
    } finally {
      setBusy(false);
      setDragKey(null);
    }
  }

  function drop(day: string) {
    const entry = load.data?.entries.find((e) => e.key === dragKey);
    if (!entry || !entry.local || entry.date === day) return setDragKey(null);
    void moveTo(entry, `${day}T${entry.local.slice(11)}`);
  }

  function step(n: number) {
    setAnchor((a) => (view === "month" ? addMonths(a, n) : addDays(a, 7 * n)));
  }

  return (
    <section aria-labelledby="cal-title" className="card cal stack">
      <div className="cal-bar">
        <h3 id="cal-title">{title}</h3>
        <div className="row gap wrap">
          <div className="row gap" role="group" aria-label="View">
            {(["month", "week"] as const).map((v) => (
              <button
                key={v}
                type="button"
                className={view === v ? "" : "secondary"}
                aria-pressed={view === v}
                onClick={() => setView(v)}
              >
                {v === "month" ? "Month" : "Week"}
              </button>
            ))}
          </div>
          <div className="row gap">
            <button
              type="button"
              className="secondary"
              onClick={() => step(-1)}
            >
              Previous {view}
            </button>
            <button
              type="button"
              className="secondary"
              onClick={() => setAnchor(sydneyToday())}
            >
              Today
            </button>
            <button type="button" className="secondary" onClick={() => step(1)}>
              Next {view}
            </button>
          </div>
        </div>
      </div>
      <div className="row gap wrap">
        <div className="field">
          <label htmlFor="cal-channel">Channel</label>
          <select
            id="cal-channel"
            value={channel}
            onChange={(e) => setChannel(e.target.value)}
          >
            <option value="">All channels</option>
            {channelOptions.map(([id, label]) => (
              <option key={id} value={id}>
                {label}
              </option>
            ))}
          </select>
        </div>
        <div className="field">
          <label htmlFor="cal-campaign">Campaign</label>
          <select
            id="cal-campaign"
            value={campaign}
            onChange={(e) => setCampaign(e.target.value)}
          >
            <option value="">All campaigns</option>
            {(load.data?.campaigns ?? []).map((c) => (
              <option key={c.id} value={c.id}>
                {c.name}
              </option>
            ))}
          </select>
        </div>
      </div>
      <p className="muted small">
        Times are Sydney time.{" "}
        {manage
          ? "Drag a draft, in-review or approved post to another day, or select Move. "
          : ""}
        Queued and published posts, blog slots, campaign dates, A/B tests and
        email sends can’t be moved here.
      </p>
      {message && (
        <p className="notice ok" role="status">
          {message}
        </p>
      )}
      <ErrorText error={moveError ?? load.error} />
      {!load.data && !load.error && (
        <Skeleton rows={4} label="Loading the calendar…" />
      )}
      {load.data && load.data.entries.length === 0 && (
        <EmptyState
          icon="clock"
          title="Nothing scheduled in this period"
          text="Scheduled posts, blog slots, campaign dates, A/B tests and email sends appear here."
        />
      )}
      {load.data && (
        <div className={`cal-grid ${view}`} aria-busy={busy}>
          {days.slice(0, 7).map((d) => (
            <div key={d} className="cal-head" aria-hidden="true">
              {fromIso(d).toLocaleDateString("en-AU", {
                weekday: "short",
                timeZone: "UTC",
              })}
            </div>
          ))}
          {days.map((d) => {
            const entries = byDay.get(d) ?? [];
            const outside =
              view === "month" && d.slice(0, 7) !== anchor.slice(0, 7);
            return (
              <section
                key={d}
                aria-label={`${dayLabel(d)}, ${entries.length} ${entries.length === 1 ? "item" : "items"}`}
                className={`cal-day${d === today ? " today" : ""}${outside ? " outside" : ""}${dragKey ? " droppable" : ""}`}
                onDragOver={(e) => manage && dragKey && e.preventDefault()}
                onDrop={(e) => {
                  e.preventDefault();
                  if (manage) drop(d);
                }}
              >
                <h4 className="cal-date">
                  {Number(d.slice(8))}
                  {d === today && <span className="sr-only"> (today)</span>}
                </h4>
                <ul>
                  {entries.map((e) => (
                    <li key={e.key}>
                      <CalendarEntry
                        entry={e}
                        manage={manage}
                        onDragStart={() => setDragKey(e.key)}
                        onDragEnd={() => setDragKey(null)}
                        onMove={() => {
                          setMoveError(null);
                          setMoving(e);
                        }}
                      />
                      {moving?.key === e.key && (
                        <MoveForm
                          entry={e}
                          busy={busy}
                          onCancel={() => setMoving(null)}
                          onSave={(local) => void moveTo(e, local)}
                        />
                      )}
                    </li>
                  ))}
                </ul>
              </section>
            );
          })}
        </div>
      )}
    </section>
  );
}

function CalendarEntry({
  entry: e,
  manage,
  onDragStart,
  onDragEnd,
  onMove,
}: {
  entry: ContentCalendarEntry;
  manage: boolean;
  onDragStart: () => void;
  onDragEnd: () => void;
  onMove: () => void;
}) {
  const movable = manage && e.canMove;
  return (
    <div
      className={`cal-entry ch-${e.channel ?? e.kind}${movable ? " movable" : ""}`}
      draggable={movable}
      onDragStart={movable ? onDragStart : undefined}
      onDragEnd={movable ? onDragEnd : undefined}
    >
      <div className="cal-entry-top">
        {e.local && <span className="cal-time">{e.local.slice(11)}</span>}
        <span className={`badge ${tone(e.status)}`}>
          {statusLabel(e.status)}
        </span>
      </div>
      {e.link ? <a href={e.link}>{e.title}</a> : <span>{e.title}</span>}
      <span className="muted small">
        {kindLabels[e.kind]}
        {e.channel && e.kind === "content"
          ? `: ${studioChannelLabels[e.channel as StudioChannel] ?? e.channel}`
          : ""}
        {e.campaignName ? ` · ${e.campaignName}` : ""}
      </span>
      {movable && (
        <button
          type="button"
          className="link small"
          onClick={onMove}
          aria-label={`Move “${e.title}”`}
        >
          Move
        </button>
      )}
    </div>
  );
}

function MoveForm({
  entry,
  busy,
  onCancel,
  onSave,
}: {
  entry: ContentCalendarEntry;
  busy: boolean;
  onCancel: () => void;
  onSave: (local: string) => void;
}) {
  const [date, setDate] = useState(entry.date);
  const [time, setTime] = useState((entry.local ?? "T09:00").slice(11));
  const id = `mv-${entry.key.replace(/[^a-z0-9]/gi, "")}`;
  return (
    <form
      className="cal-move"
      aria-label={`Move “${entry.title}”`}
      onSubmit={(ev) => {
        ev.preventDefault();
        onSave(`${date}T${time}`);
      }}
    >
      <div className="field">
        <label htmlFor={`${id}-d`}>New date</label>
        <input
          id={`${id}-d`}
          type="date"
          value={date}
          onChange={(ev) => setDate(ev.target.value)}
          required
        />
      </div>
      <div className="field">
        <label htmlFor={`${id}-t`}>Time (Sydney)</label>
        <input
          id={`${id}-t`}
          type="time"
          value={time}
          onChange={(ev) => setTime(ev.target.value)}
          required
        />
      </div>
      <div className="row gap">
        <button type="submit" disabled={busy || !date || !time}>
          Save
        </button>
        <button type="button" className="secondary" onClick={onCancel}>
          Cancel
        </button>
      </div>
    </form>
  );
}

// ---------- Make social posts (blog post → LinkedIn, Facebook and Instagram drafts) ----------

export function RepurposePanel({
  itemId,
  manage,
}: {
  itemId: string;
  manage: boolean;
}) {
  const load = useLoad(() => getRepurposeOptions(itemId), [itemId]);
  const [chosen, setChosen] = useState<string[]>([
    "linkedin",
    "facebook",
    "instagram",
  ]);
  const [campaignId, setCampaignId] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [result, setResult] = useState<RepurposeResult | null>(null);
  const o = load.data;
  if (!o || !o.canRepurpose) return null;

  const target = o.campaigns.find(
    (c) => c.id === (campaignId ?? o.sourceCampaign.id),
  );
  const missing = chosen.filter((c) => !target?.channels.includes(c));
  const alternatives = o.campaigns.filter(
    (c) => chosen.every((ch) => c.channels.includes(ch)) && c.id !== target?.id,
  );
  const labelOf = (c: string) =>
    o.channels.find((x) => x.channel === c)?.label ?? c;

  async function make() {
    setBusy(true);
    setError(null);
    try {
      setResult(await repurposeItem(itemId, chosen, campaignId));
      load.reload();
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  return (
    <div className="card stack" aria-labelledby="rp-title">
      <h3 id="rp-title" className="st-card-title">
        Make social posts
      </h3>
      <p className="muted small">
        Turn this blog post into drafts for the networks you choose. They are
        drafts: someone still reviews and approves them.
        {o.aiAvailable
          ? " AI writes each one in the style of the network."
          : " AI isn’t set up, so the drafts use the headline and first paragraph."}
      </p>
      {!o.articleUrl && (
        <p className="notice warn small">
          The post isn’t live yet, so the drafts won’t have a link until you add
          one.
        </p>
      )}
      {o.existing.length > 0 && (
        <p className="muted small">
          Already made: {o.existing.map((x) => labelOf(x.channel)).join(", ")}.
        </p>
      )}
      {manage && (
        <>
          <fieldset>
            <legend>Networks</legend>
            <div className="row gap wrap">
              {o.channels.map((c) => (
                <label key={c.channel} className="row gap">
                  <input
                    type="checkbox"
                    checked={chosen.includes(c.channel)}
                    onChange={(e) =>
                      setChosen((cur) =>
                        e.target.checked
                          ? [...cur, c.channel]
                          : cur.filter((x) => x !== c.channel),
                      )
                    }
                  />
                  {c.label}
                </label>
              ))}
            </div>
          </fieldset>
          <div className="field">
            <label htmlFor="rp-campaign">Put the drafts in</label>
            <select
              id="rp-campaign"
              value={campaignId ?? o.sourceCampaign.id}
              onChange={(e) => setCampaignId(e.target.value)}
            >
              {!o.campaigns.some((c) => c.id === o.sourceCampaign.id) && (
                <option value={o.sourceCampaign.id}>
                  {o.sourceCampaign.name} (this post’s campaign)
                </option>
              )}
              {o.campaigns.map((c) => (
                <option key={c.id} value={c.id}>
                  {c.name}
                  {c.id === o.sourceCampaign.id
                    ? " (this post’s campaign)"
                    : ""}
                </option>
              ))}
            </select>
          </div>
          {chosen.length > 0 && missing.length > 0 && (
            <p className="notice warn small" role="status">
              {target?.name ?? "This campaign"} doesn’t include{" "}
              {missing.map(labelOf).join(", ")}.{" "}
              {alternatives.length > 0
                ? `Choose another approved campaign that does (${alternatives.map((a) => a.name).join(", ")}), or untick those networks.`
                : "No other approved campaign has all of them. Untick those networks, or add them to a campaign brief and get it approved again."}{" "}
              An approved campaign is never changed from here.
            </p>
          )}
          <ErrorText error={error ?? load.error} />
          <button
            type="button"
            disabled={
              busy || chosen.length === 0 || missing.length > 0 || !target
            }
            onClick={() => void make()}
          >
            {busy ? "Making drafts…" : "Make social posts"}
          </button>
        </>
      )}
      {result && (
        <div className="notice ok" role="status">
          <p>
            Made {result.items.length} draft
            {result.items.length === 1 ? "" : "s"} in “{result.campaignName}”.
            They still need review and approval.{" "}
            <a href={result.link}>Open the content board</a>
          </p>
          {result.note && <p className="small">{result.note}</p>}
          {result.warning && <p className="small">{result.warning}</p>}
        </div>
      )}
    </div>
  );
}
