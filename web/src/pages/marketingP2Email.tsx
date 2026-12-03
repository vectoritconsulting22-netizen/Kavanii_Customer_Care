// Email, SMS & reviews → Mailchimp and Review history; SEO & visibility → Backlink outreach.
import { useState, type FormEvent } from "react";
import { errorMessage } from "../api";
import { getContent } from "./marketingApi";
import { engageOverview } from "./marketingEngageApi";
import { getSeoBacklinks } from "./seoApi";
import {
  approveOutreachEmail,
  closeOutreach,
  draftOutreachFollowUp,
  editOutreachEmail,
  getMailchimp,
  getOutreach,
  getReviewHistory,
  labelReviewSentiment,
  markReviewReplied,
  outreachStatusLabels,
  previewMailchimp,
  pullMailchimpReport,
  sendMailchimp,
  startOutreach,
  syncMailchimp,
  type MailchimpPreview,
  type Outreach,
  type OutreachEmail,
  type ReviewPoint,
} from "./marketingP2EmailApi";
import {
  ConfirmButton,
  EmptyState,
  ErrorText,
  Skeleton,
  useLoad,
} from "./marketingShared";
import "./marketingP2Email.css";

const when = (iso: string | null | undefined) =>
  iso
    ? new Date(iso).toLocaleString("en-AU", {
        day: "numeric",
        month: "short",
        year: "numeric",
      })
    : "—";

// ---------- Mailchimp ----------

export function MailchimpTab({ manage }: { manage: boolean }) {
  const { data, error, reload } = useLoad(getMailchimp, []);
  const content = useLoad(() => getContent("approved"), []);
  const overview = useLoad(engageOverview, []);
  const [busy, setBusy] = useState(false);
  const [message, setMessage] = useState<string | null>(null);
  const [problem, setProblem] = useState<string | null>(null);
  const [form, setForm] = useState({
    contentDraftId: "",
    tag: "",
    subjectB: "",
  });
  const [preview, setPreview] = useState<MailchimpPreview | null>(null);

  if (error) return <ErrorText error={error} />;
  if (!data) return <Skeleton rows={4} label="Loading Mailchimp…" />;
  const emails = (content.data?.items ?? []).filter((c) => c.type === "email");

  async function run(action: () => Promise<string>) {
    setBusy(true);
    setProblem(null);
    setMessage(null);
    try {
      setMessage(await action());
      reload();
    } catch (e) {
      setProblem(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  const input = () => ({
    contentDraftId: form.contentDraftId,
    tag: form.tag,
    subjectB: form.subjectB || null,
  });

  async function onPreview(e: FormEvent) {
    e.preventDefault();
    setProblem(null);
    try {
      setPreview(await previewMailchimp(input()));
    } catch (err) {
      setProblem(errorMessage(err));
    }
  }

  if (!data.connected)
    return (
      <section className="card mc-card">
        <h2>Mailchimp isn't connected</h2>
        <p className="muted">
          An Admin adds the API key and audience ID in Settings → Mailchimp.
          Missing: {data.missing.join(", ")}.
        </p>
        <p className="muted small">{data.note}</p>
      </section>
    );

  return (
    <div className="mc">
      <section className="card mc-card" aria-labelledby="mc-status">
        <h2 id="mc-status">Audience</h2>
        <p>
          Audience <strong>{data.audienceId}</strong> on {data.datacenter}.{" "}
          {data.sendsBroadcasts
            ? "Tag broadcasts go through Mailchimp."
            : 'Broadcasts still go from the Back Office (turn on "Send broadcasts through Mailchimp" in Settings).'}
        </p>
        <p className="muted small">
          {data.members.length === 0
            ? "Nobody synced yet."
            : data.members.map((m) => `${m.count} ${m.status}`).join(", ") +
              `. Last sync ${when(data.lastSync)}.`}{" "}
          Only subscribers with recorded email consent are added; nobody
          unsubscribed or bounced is resubscribed.
        </p>
        {!data.webhookReady && (
          <p className="notice warn small">
            No webhook yet: unsubscribes made in Mailchimp won't reach the Back
            Office until the webhook secret and public address are set and the
            webhook is added in Mailchimp
            {data.webhookUrl ? ` (${data.webhookUrl})` : ""}.
          </p>
        )}
        {manage && (
          <button
            type="button"
            className="secondary"
            disabled={busy}
            onClick={() =>
              run(async () => {
                const r = await syncMailchimp();
                return `Synced ${r.checked}: ${r.subscribed} subscribed, ${r.unsubscribed} marked unsubscribed, ${r.excluded} left out.`;
              })
            }
          >
            Sync audience now
          </button>
        )}
      </section>

      {manage && (
        <form
          className="card grid-form mc-card"
          onSubmit={onPreview}
          aria-labelledby="mc-send"
        >
          <h2 id="mc-send">Send a broadcast through Mailchimp</h2>
          <div className="field">
            <label htmlFor="mc-content">Approved email</label>
            <select
              id="mc-content"
              required
              value={form.contentDraftId}
              onChange={(e) => {
                setForm({ ...form, contentDraftId: e.target.value });
                setPreview(null);
              }}
            >
              <option value="">Choose…</option>
              {emails.map((c) => (
                <option key={c.id} value={c.id}>
                  {c.title}
                </option>
              ))}
            </select>
          </div>
          <div className="field">
            <label htmlFor="mc-tag">To everyone tagged</label>
            <select
              id="mc-tag"
              required
              value={form.tag}
              onChange={(e) => {
                setForm({ ...form, tag: e.target.value });
                setPreview(null);
              }}
            >
              <option value="">Choose…</option>
              {(overview.data?.tags ?? []).map((t) => (
                <option key={t.tag} value={t.tag}>
                  #{t.tag} ({t.count})
                </option>
              ))}
            </select>
          </div>
          <div className="field">
            <label htmlFor="mc-subject-b">
              Second subject for an A/B test (optional)
            </label>
            <input
              id="mc-subject-b"
              maxLength={150}
              value={form.subjectB}
              onChange={(e) => setForm({ ...form, subjectB: e.target.value })}
            />
          </div>
          <div className="row">
            <button type="submit" className="secondary" disabled={busy}>
              Check who gets it
            </button>
            {preview && (
              <ConfirmButton
                label="Send through Mailchimp"
                className="primary"
                question={`Send to ${preview.included} people now?`}
                confirmLabel="Send"
                disabled={busy || preview.included === 0 || !!preview.stopped}
                onConfirm={() =>
                  run(async () => {
                    const r = await sendMailchimp(input());
                    setPreview(null);
                    return r.message;
                  })
                }
              />
            )}
          </div>
          {preview && (
            <p className="muted small" role="status">
              {preview.included} will get it; {preview.excluded} left out (no
              consent, unsubscribed, or already got it).
              {preview.stopped && <strong> {preview.stopped}</strong>}
            </p>
          )}
        </form>
      )}

      {message && (
        <p className="notice ok" role="status">
          {message}
        </p>
      )}
      <ErrorText error={problem} />

      <section aria-labelledby="mc-campaigns">
        <h2 id="mc-campaigns">Campaigns</h2>
        {data.campaigns.length === 0 ? (
          <p className="muted">Nothing sent through Mailchimp yet.</p>
        ) : (
          <table className="responsive card">
            <thead>
              <tr>
                <th scope="col">Sent</th>
                <th scope="col">Campaign</th>
                <th scope="col">Delivered</th>
                <th scope="col">Opens</th>
                <th scope="col">Clicks</th>
                <th scope="col">Bounces</th>
                <th scope="col">Unsubscribes</th>
                <th scope="col">
                  <span className="visually-hidden">Report</span>
                </th>
              </tr>
            </thead>
            <tbody>
              {data.campaigns.map((c) => (
                <tr key={c.id}>
                  <td data-label="Sent">{when(c.sentUtc ?? c.createdUtc)}</td>
                  <td data-label="Campaign">
                    {c.subject}
                    {c.subjectB && (
                      <span className="muted small"> / {c.subjectB} (A/B)</span>
                    )}
                    <div className="muted small">
                      #{c.tag} · {c.createdBy}
                      {c.status !== "sent" && (
                        <span className="badge warn"> {c.status}</span>
                      )}
                      {c.error && <span> · {c.error}</span>}
                    </div>
                  </td>
                  <td data-label="Delivered">
                    {c.reportUtc ? c.emailsSent : c.recipients}
                  </td>
                  <td data-label="Opens">
                    {c.reportUtc
                      ? `${c.uniqueOpens}${c.openRate !== null ? ` (${c.openRate}%)` : ""}`
                      : "—"}
                  </td>
                  <td data-label="Clicks">
                    {c.reportUtc
                      ? `${c.uniqueClicks}${c.clickRate !== null ? ` (${c.clickRate}%)` : ""}`
                      : "—"}
                  </td>
                  <td data-label="Bounces">{c.reportUtc ? c.bounces : "—"}</td>
                  <td data-label="Unsubscribes">
                    {c.reportUtc ? c.unsubscribes : "—"}
                  </td>
                  <td>
                    {manage && c.status === "sent" && (
                      <button
                        type="button"
                        className="secondary small"
                        disabled={busy}
                        onClick={() =>
                          run(
                            async () => (
                              await pullMailchimpReport(c.id),
                              "Report updated."
                            ),
                          )
                        }
                      >
                        Update report
                      </button>
                    )}
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        )}
        <p className="muted small">
          {data.note} Reports refresh every 6 hours for 30 days.
        </p>
      </section>
    </div>
  );
}

// ---------- Backlink outreach ----------

export function LinkOutreachTab({ manage }: { manage: boolean }) {
  const { data, error, reload } = useLoad(getOutreach, []);
  const ideas = useLoad(async () => {
    const [idea, pursuing] = await Promise.all([
      getSeoBacklinks({ status: "idea" }),
      getSeoBacklinks({ status: "pursuing" }),
    ]);
    return [...pursuing.items, ...idea.items];
  }, []);
  const [form, setForm] = useState({ backlinkId: "", email: "", name: "" });
  const [problem, setProblem] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  async function act(action: () => Promise<unknown>) {
    setBusy(true);
    setProblem(null);
    try {
      await action();
      reload();
    } catch (e) {
      setProblem(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  if (error) return <ErrorText error={error} />;
  if (!data) return <Skeleton rows={4} label="Loading outreach…" />;

  return (
    <div className="lo">
      <p className="muted">
        One email at a time from {data.mailbox ?? "the Microsoft 365 mailbox"},
        each sent only after a person approves it. Up to two follow-ups, 7 days
        apart (sent on their own only if Automation → Backlink outreach
        follow-ups is on autopilot). Replies are picked up from the mailbox. The
        emergency stop and the unsubscribe list apply.
      </p>
      {data.sendNote && <p className="notice warn">{data.sendNote}</p>}
      {manage && (
        <form
          className="card grid-form lo-card"
          onSubmit={(e) => {
            e.preventDefault();
            act(async () => {
              await startOutreach(
                form.backlinkId,
                form.email,
                form.name || undefined,
              );
              setForm({ backlinkId: "", email: "", name: "" });
            });
          }}
        >
          <h2>Start outreach</h2>
          <div className="field">
            <label htmlFor="lo-link">Backlink idea</label>
            <select
              id="lo-link"
              required
              value={form.backlinkId}
              onChange={(e) => setForm({ ...form, backlinkId: e.target.value })}
            >
              <option value="">Choose…</option>
              {(ideas.data ?? []).map((b) => (
                <option key={b.id} value={b.id}>
                  {b.title}
                  {b.domain ? ` (${b.domain})` : ""}
                </option>
              ))}
            </select>
          </div>
          <div className="field">
            <label htmlFor="lo-email">
              Contact email (published on their site)
            </label>
            <input
              id="lo-email"
              type="email"
              required
              maxLength={254}
              value={form.email}
              onChange={(e) => setForm({ ...form, email: e.target.value })}
            />
          </div>
          <div className="field">
            <label htmlFor="lo-name">Contact name (optional)</label>
            <input
              id="lo-name"
              maxLength={200}
              value={form.name}
              onChange={(e) => setForm({ ...form, name: e.target.value })}
            />
          </div>
          <div className="row">
            <button type="submit" className="primary" disabled={busy}>
              Draft the email
            </button>
          </div>
        </form>
      )}
      <ErrorText error={problem} />
      {data.items.length === 0 ? (
        <EmptyState
          icon="send"
          title="No outreach yet"
          text="Start from a backlink idea above."
        />
      ) : (
        <div className="lo-list">
          {data.items.map((o) => (
            <OutreachCard
              key={o.id}
              o={o}
              manage={manage}
              canSend={data.canSend}
              busy={busy}
              act={act}
            />
          ))}
        </div>
      )}
    </div>
  );
}

function OutreachCard({
  o,
  manage,
  canSend,
  busy,
  act,
}: {
  o: Outreach;
  manage: boolean;
  canSend: boolean;
  busy: boolean;
  act: (a: () => Promise<unknown>) => void;
}) {
  const open = o.status === "draft" || o.status === "awaiting-reply";
  const hasDraft = o.emails.some((e) => e.status === "draft");
  return (
    <article
      className="card lo-card"
      aria-label={`Outreach to ${o.contactEmail}`}
    >
      <header className="lo-head">
        <h3>{o.domain ?? o.backlink ?? "Backlink"}</h3>
        <span
          className={`badge ${o.status === "replied" ? "ok" : o.status === "awaiting-reply" ? "info" : "neutral"}`}
        >
          {outreachStatusLabels[o.status]}
        </span>
      </header>
      <p className="muted small">
        {o.contactName ? `${o.contactName} · ` : ""}
        {o.contactEmail} · {o.followUpsSent} follow-up
        {o.followUpsSent === 1 ? "" : "s"} sent
        {o.nextFollowUpUtc &&
          ` · next follow-up due ${when(o.nextFollowUpUtc)}`}
        {o.closedReason && ` · ${o.closedReason}`}
      </p>
      {o.replySnippet && (
        <blockquote className="lo-reply">
          <span className="muted small">
            Reply from {o.replyFrom} on {when(o.repliedUtc)}:
          </span>
          <br />
          {o.replySnippet}
        </blockquote>
      )}
      {o.emails.map((e) => (
        <OutreachEmailView
          key={e.id}
          e={e}
          manage={manage}
          canSend={canSend}
          busy={busy}
          act={act}
        />
      ))}
      {manage && open && (
        <div className="row">
          {o.status === "awaiting-reply" &&
            !hasDraft &&
            o.followUpsSent < 2 && (
              <button
                type="button"
                className="secondary"
                disabled={busy}
                onClick={() => act(() => draftOutreachFollowUp(o.id))}
              >
                Draft a follow-up now
              </button>
            )}
          <ConfirmButton
            label="Close"
            question="Close this outreach? Nothing more will be sent."
            confirmLabel="Close it"
            onConfirm={() => act(() => closeOutreach(o.id, "Closed by staff"))}
          />
        </div>
      )}
    </article>
  );
}

function OutreachEmailView({
  e,
  manage,
  canSend,
  busy,
  act,
}: {
  e: OutreachEmail;
  manage: boolean;
  canSend: boolean;
  busy: boolean;
  act: (a: () => Promise<unknown>) => void;
}) {
  const [subject, setSubject] = useState(e.subject);
  const [body, setBody] = useState(e.body);
  const label = e.step === 0 ? "First email" : `Follow-up ${e.step}`;
  if (e.status !== "draft" || !manage)
    return (
      <details className="lo-email">
        <summary>
          {label}:{" "}
          {e.status === "sent"
            ? `sent ${when(e.sentUtc)} (${e.autoSent ? "autopilot" : `approved by ${e.approvedBy}`})`
            : e.status}
        </summary>
        <p>
          <strong>{e.subject}</strong>
        </p>
        <pre className="lo-body">{e.body}</pre>
      </details>
    );
  const changed = subject !== e.subject || body !== e.body;
  return (
    <div className="lo-email lo-draft">
      <p>
        <strong>{label} (draft)</strong>
        {e.error && <span className="badge warn"> {e.error}</span>}
      </p>
      <div className="field">
        <label htmlFor={`lo-s-${e.id}`}>Subject</label>
        <input
          id={`lo-s-${e.id}`}
          maxLength={300}
          value={subject}
          onChange={(x) => setSubject(x.target.value)}
        />
      </div>
      <div className="field">
        <label htmlFor={`lo-b-${e.id}`}>Message</label>
        <textarea
          id={`lo-b-${e.id}`}
          rows={8}
          value={body}
          onChange={(x) => setBody(x.target.value)}
        />
      </div>
      <p className="muted small">
        An opt-out line and our sender name are added when it's sent.
      </p>
      <div className="row">
        <button
          type="button"
          className="secondary"
          disabled={busy || !changed}
          onClick={() => act(() => editOutreachEmail(e.id, subject, body))}
        >
          Save changes
        </button>
        <ConfirmButton
          label="Approve and send"
          className="primary"
          question="Send this one email now from the mailbox?"
          confirmLabel="Send"
          disabled={busy || changed || !canSend}
          onConfirm={() => act(() => approveOutreachEmail(e.id))}
        />
      </div>
    </div>
  );
}

// ---------- Review history ----------

const sentimentTone: Record<string, string> = {
  positive: "ok",
  neutral: "neutral",
  negative: "bad",
  mixed: "warn",
};

export function ReviewHistoryTab({ manage }: { manage: boolean }) {
  const [days, setDays] = useState(90);
  const { data, error, reload } = useLoad(() => getReviewHistory(days), [days]);
  const [problem, setProblem] = useState<string | null>(null);
  const [note, setNote] = useState<string | null>(null);

  async function act(action: () => Promise<string | void>) {
    setProblem(null);
    try {
      const r = await action();
      if (r) setNote(r);
      reload();
    } catch (e) {
      setProblem(errorMessage(e));
    }
  }

  if (error) return <ErrorText error={error} />;
  if (!data)
    return (
      <Skeleton rows={4} variant="cards" label="Loading review history…" />
    );

  return (
    <div className="rh">
      {!data.connected && (
        <p className="notice warn">
          Google reviews aren't connected (Places API key and Google Place ID).
          History builds up from the first daily check.
        </p>
      )}
      <div className="row rh-toolbar">
        <label htmlFor="rh-days">Period</label>
        <select
          id="rh-days"
          value={days}
          onChange={(e) => setDays(Number(e.target.value))}
        >
          <option value={30}>Last 30 days</option>
          <option value={90}>Last 90 days</option>
          <option value={365}>Last 12 months</option>
        </select>
        {manage && (
          <button
            type="button"
            className="secondary"
            onClick={() =>
              act(async () => {
                const r = await labelReviewSentiment();
                return `${r.labelled} labelled by AI; ${r.left} without a label.`;
              })
            }
          >
            Label sentiment with AI
          </button>
        )}
      </div>
      {note && (
        <p className="notice ok" role="status">
          {note}
        </p>
      )}
      <ErrorText error={problem} />

      <div className="rh-tiles">
        <section className="card rh-tile" aria-label="Google rating">
          <p className="muted small">Google rating</p>
          <p className="rh-big">
            {data.latest ? data.latest.rating.toFixed(1) : "—"}
          </p>
          {data.latest && data.first && (
            <Change
              from={data.first.rating}
              to={data.latest.rating}
              digits={1}
            />
          )}
        </section>
        <section className="card rh-tile" aria-label="Number of reviews">
          <p className="muted small">Reviews</p>
          <p className="rh-big">{data.latest ? data.latest.count : "—"}</p>
          {data.latest && data.first && (
            <Change from={data.first.count} to={data.latest.count} digits={0} />
          )}
        </section>
        <section
          className="card rh-tile"
          aria-label="New reviews without a reply"
        >
          <p className="muted small">New, not replied</p>
          <p className="rh-big">{data.unreplied}</p>
        </section>
      </div>

      {data.trend.length >= 2 ? (
        <div className="rh-charts">
          <TrendChart
            title="Rating"
            points={data.trend}
            value={(p) => p.rating}
            format={(v) => v.toFixed(1)}
          />
          <TrendChart
            title="Number of reviews"
            points={data.trend}
            value={(p) => p.count}
            format={(v) => String(Math.round(v))}
          />
        </div>
      ) : (
        <p className="muted">The trend appears after two daily checks.</p>
      )}
      <details className="rh-table">
        <summary>Show the daily figures as a table</summary>
        <table className="responsive card">
          <thead>
            <tr>
              <th scope="col">Day</th>
              <th scope="col">Rating</th>
              <th scope="col">Reviews</th>
            </tr>
          </thead>
          <tbody>
            {data.trend.map((p) => (
              <tr key={p.day}>
                <td data-label="Day">{when(p.day)}</td>
                <td data-label="Rating">{p.rating.toFixed(1)}</td>
                <td data-label="Reviews">{p.count}</td>
              </tr>
            ))}
          </tbody>
        </table>
      </details>

      <h2>Reviews</h2>
      {data.reviews.length === 0 ? (
        <p className="muted">No reviews recorded yet.</p>
      ) : (
        <ul className="rh-reviews">
          {data.reviews.map((r) => (
            <li key={r.id} className="card rh-review">
              <p>
                <strong>{r.author}</strong>{" "}
                <span aria-label={`${r.rating} stars`}>
                  {"★".repeat(r.rating)}
                  {"☆".repeat(5 - r.rating)}
                </span>{" "}
                <span className="muted small">
                  {r.when ?? when(r.publishedUtc)}
                </span>
                {r.isNew && !r.replied && (
                  <span className="badge warn"> New</span>
                )}
                {r.sentiment && (
                  <span
                    className={`badge ${sentimentTone[r.sentiment] ?? "neutral"}`}
                    title="Labelled by AI"
                  >
                    {" "}
                    {r.sentiment} (AI)
                  </span>
                )}
              </p>
              <p>{r.text || <span className="muted">(no text)</span>}</p>
              <p className="muted small">
                {r.replied
                  ? `Replied on Google (marked by ${r.repliedBy} on ${when(r.repliedUtc)}).`
                  : "No reply recorded."}{" "}
                {r.link && (
                  <a href={r.link} target="_blank" rel="noreferrer">
                    Open on Google
                  </a>
                )}
              </p>
              {manage && (
                <button
                  type="button"
                  className="secondary small"
                  onClick={() => act(() => markReviewReplied(r.id, !r.replied))}
                >
                  {r.replied ? "Mark as not replied" : "Mark as replied"}
                </button>
              )}
            </li>
          ))}
        </ul>
      )}
      <p className="muted small">{data.note}</p>
    </div>
  );
}

function Change({
  from,
  to,
  digits,
}: {
  from: number;
  to: number;
  digits: number;
}) {
  const d = to - from;
  if (Math.abs(d) < 10 ** -digits / 2)
    return <p className="muted small">No change in this period</p>;
  return (
    <p className={`small ${d > 0 ? "rh-up" : "rh-down"}`}>
      {d > 0 ? "▲" : "▼"} {Math.abs(d).toFixed(digits)} in this period
    </p>
  );
}

/** One series over time: a 2px line, a crosshair and a tooltip on hover or focus. */
function TrendChart({
  title,
  points,
  value,
  format,
}: {
  title: string;
  points: ReviewPoint[];
  value: (p: ReviewPoint) => number;
  format: (v: number) => string;
}) {
  const [hover, setHover] = useState<number | null>(null);
  const w = 480;
  const h = 160;
  const pad = { l: 36, r: 12, t: 12, b: 24 };
  const values = points.map(value);
  let min = Math.min(...values);
  let max = Math.max(...values);
  if (max - min < 1e-9) {
    min -= 1;
    max += 1;
  }
  const span = max - min;
  min -= span * 0.1;
  max += span * 0.1;
  const x = (i: number) =>
    pad.l + (i * (w - pad.l - pad.r)) / Math.max(1, points.length - 1);
  const y = (v: number) =>
    pad.t + (1 - (v - min) / (max - min)) * (h - pad.t - pad.b);
  const path = values
    .map(
      (v, i) => `${i === 0 ? "M" : "L"}${x(i).toFixed(1)},${y(v).toFixed(1)}`,
    )
    .join(" ");
  const ticks = [
    min + (max - min) * 0.1,
    (min + max) / 2,
    max - (max - min) * 0.1,
  ];

  function onMove(e: React.MouseEvent<SVGRectElement>) {
    const box = e.currentTarget.getBoundingClientRect();
    const px = ((e.clientX - box.left) / box.width) * (w - pad.l - pad.r);
    setHover(
      Math.max(
        0,
        Math.min(
          points.length - 1,
          Math.round((px / (w - pad.l - pad.r)) * (points.length - 1)),
        ),
      ),
    );
  }

  const hp = hover === null ? null : points[hover];
  return (
    <figure className="card rh-chart">
      <figcaption>{title}</figcaption>
      <svg
        viewBox={`0 0 ${w} ${h}`}
        role="img"
        aria-label={`${title}: ${format(values[0])} to ${format(values[values.length - 1])}`}
      >
        {ticks.map((t) => (
          <g key={t}>
            <line
              className="rh-grid"
              x1={pad.l}
              x2={w - pad.r}
              y1={y(t)}
              y2={y(t)}
            />
            <text
              className="rh-axis"
              x={pad.l - 6}
              y={y(t) + 4}
              textAnchor="end"
            >
              {format(t)}
            </text>
          </g>
        ))}
        <text className="rh-axis" x={pad.l} y={h - 6}>
          {when(points[0].day)}
        </text>
        <text className="rh-axis" x={w - pad.r} y={h - 6} textAnchor="end">
          {when(points[points.length - 1].day)}
        </text>
        <path className="rh-line" d={path} />
        {hover !== null && hp && (
          <g>
            <line
              className="rh-cross"
              x1={x(hover)}
              x2={x(hover)}
              y1={pad.t}
              y2={h - pad.b}
            />
            <circle
              className="rh-dot"
              cx={x(hover)}
              cy={y(values[hover])}
              r={4.5}
            />
          </g>
        )}
        <rect
          x={pad.l}
          y={0}
          width={w - pad.l - pad.r}
          height={h}
          fill="transparent"
          tabIndex={0}
          aria-label={`Explore ${title.toLowerCase()} by day`}
          onMouseMove={onMove}
          onMouseLeave={() => setHover(null)}
          onFocus={() => setHover(points.length - 1)}
          onBlur={() => setHover(null)}
          onKeyDown={(e) => {
            if (e.key === "ArrowLeft")
              setHover((v) => Math.max(0, (v ?? 0) - 1));
            if (e.key === "ArrowRight")
              setHover((v) => Math.min(points.length - 1, (v ?? 0) + 1));
          }}
        />
      </svg>
      {hp && (
        <p className="rh-tip" role="status">
          {when(hp.day)}: <strong>{format(value(hp))}</strong>
        </p>
      )}
    </figure>
  );
}
