// Social posts and inbox (LinkedIn, Facebook, Instagram), Google Business Profile, and AI visibility signals
// (AI referrals from GA4, AI crawler access, llms.txt, answer trends). Nothing here asks an AI assistant anything.
import { useState } from "react";
import "./marketingSocial.css";
import { errorMessage, formatDate } from "../api";
import { isNotConnected } from "./marketingApi";
import {
  approveLlms,
  approveLocalPost,
  approveLocalReply,
  checkAiCrawlers,
  createLocalPost,
  deleteLocalPost,
  dismissSocialComment,
  draftLocalReply,
  draftSocialReply,
  getAiReferrals,
  getAiSignals,
  getLocal,
  getLocalMetrics,
  getSocial,
  getSocialInbox,
  publishLlms,
  publishLocalPost,
  publishSocialAgain,
  refreshLocalReviews,
  refreshSocialInbox,
  saveLlms,
  sendLocalReply,
  sendSocialReply,
  suggestLocalReply,
  suggestSocialReply,
  type LlmsDraft,
  type LocalReview,
  type SocialComment,
  type SocialPostState,
} from "./marketingSocialApi";
import {
  Bars,
  ConfirmButton,
  EmptyState,
  ErrorText,
  Icon,
  Skeleton,
  useLoad,
} from "./marketingShared";

const stateLabel: Record<SocialPostState, string> = {
  posted: "Posted",
  "posted-by-hand": "Posted by hand",
  waiting: "Waiting for its time",
  simulated: "Simulated (not connected)",
  failed: "Failed",
};
const stateTone: Record<SocialPostState, string> = {
  posted: "ok",
  "posted-by-hand": "ok",
  waiting: "neutral",
  simulated: "warn",
  failed: "bad",
};

/** Runs one action at a time, shows its message or error, then reloads. */
function useAction(reload: () => void) {
  const [busy, setBusy] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [message, setMessage] = useState<string | null>(null);
  async function run(
    key: string,
    action: () => Promise<unknown>,
    done?: (result: unknown) => string | null,
  ) {
    setBusy(key);
    setError(null);
    setMessage(null);
    try {
      const result = await action();
      setMessage(done ? done(result) : null);
      reload();
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(null);
    }
  }
  return { busy, error, message, run };
}

// ---------- Social posts and inbox ----------

export function SocialTab({ manage }: { manage: boolean }) {
  const overview = useLoad(getSocial, []);
  const [status, setStatus] = useState<"open" | "done" | "all">("open");
  const inbox = useLoad(() => getSocialInbox(status), [status]);
  const reload = () => {
    overview.reload();
    inbox.reload();
  };
  const act = useAction(reload);
  const data = overview.data;

  return (
    <section className="cc" aria-labelledby="so-title">
      <div className="gx-section-head">
        <div>
          <h2 id="so-title">Social posts</h2>
          <p>
            Approved studio content queued for LinkedIn, Facebook and Instagram.
            A network that isn't connected is simulated: nothing is posted, and
            it says so. You can always post an item yourself: open it, copy the
            post, and record the link.
          </p>
        </div>
      </div>
      <ErrorText error={overview.error ?? act.error} />
      {act.message && (
        <p className="notice" role="status">
          {act.message}
        </p>
      )}
      {!data ? (
        <Skeleton />
      ) : (
        <>
          {data.stopped && (
            <p className="notice bad" role="status">
              Publishing is stopped: {data.stopped}
            </p>
          )}
          <ul className="so-networks" aria-label="Networks">
            {data.networks.map((n) => (
              <li key={n.channel} className="card">
                <strong>{n.label}</strong>{" "}
                <span className={`badge ${n.connected ? "ok" : "warn"}`}>
                  {n.connected ? "Connected" : "Simulated"}
                </span>
                {!n.connected && (
                  <p className="small muted">
                    Add {n.missing.join(" and ")} in Admin → Settings.
                  </p>
                )}
                {n.note && <p className="small muted">{n.note}</p>}
              </li>
            ))}
          </ul>
          <p className="small muted">
            Scheduled posts go out every 15 minutes unless social publishing is
            set to advisory (now: {data.mode}) in Command centre → Automation.
          </p>
          {data.posts.length === 0 ? (
            <EmptyState
              icon="send"
              title="Nothing queued for social yet"
              text="Approve LinkedIn, Facebook or Instagram content on the content board, then queue it."
            />
          ) : (
            <table className="responsive">
              <thead>
                <tr>
                  <th>Post</th>
                  <th>Network</th>
                  <th>Status</th>
                  <th>When</th>
                  <th>
                    <span className="visually-hidden">Actions</span>
                  </th>
                </tr>
              </thead>
              <tbody>
                {data.posts.map((p) => (
                  <tr key={p.id}>
                    <td>
                      <a href={`#/marketing/board/${p.id}`}>
                        {p.headline ?? "Untitled"}
                      </a>
                      {p.publishError && (
                        <p className="small au-error">{p.publishError}</p>
                      )}
                    </td>
                    <td>{p.channel}</td>
                    <td>
                      <span className={`badge ${stateTone[p.state]}`}>
                        {stateLabel[p.state]}
                      </span>
                    </td>
                    <td className="small">
                      {p.publishedUtc
                        ? formatDate(p.publishedUtc)
                        : p.scheduledUtc
                          ? `Scheduled ${formatDate(p.scheduledUtc)}`
                          : `Queued ${formatDate(p.queuedUtc)}`}
                    </td>
                    <td>
                      {p.publishedUrl?.startsWith("https://") && (
                        <a
                          href={p.publishedUrl}
                          target="_blank"
                          rel="noreferrer"
                        >
                          View
                        </a>
                      )}
                      {manage &&
                        (p.state === "failed" || p.state === "simulated") && (
                          <button
                            type="button"
                            className="secondary"
                            disabled={act.busy !== null}
                            onClick={() =>
                              act.run(
                                p.id,
                                () => publishSocialAgain(p.id),
                                (r) => (r as { message: string }).message,
                              )
                            }
                          >
                            Publish again
                          </button>
                        )}
                      {manage &&
                        (p.state === "failed" || p.state === "simulated") && (
                          <a href={`#/marketing/board/${p.id}`}>
                            Post it yourself
                          </a>
                        )}
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          )}
        </>
      )}

      <div className="gx-section-head">
        <div>
          <h2 id="so-inbox">Comments inbox</h2>
          <p>
            {inbox.data?.note ??
              "Comments on our posts, with reply drafts a person checks and sends."}
          </p>
        </div>
        {manage && (
          <button
            type="button"
            className="secondary"
            disabled={act.busy !== null}
            onClick={() =>
              act.run(
                "refresh",
                refreshSocialInbox,
                (r) => (r as { message: string }).message,
              )
            }
          >
            Refresh comments
          </button>
        )}
      </div>
      <div className="row" role="group" aria-label="Show">
        {(["open", "done", "all"] as const).map((s) => (
          <button
            key={s}
            type="button"
            className={status === s ? "primary" : "secondary"}
            aria-pressed={status === s}
            onClick={() => setStatus(s)}
          >
            {s === "open"
              ? "Waiting for a reply"
              : s === "done"
                ? "Replied or dismissed"
                : "All"}
          </button>
        ))}
      </div>
      <ErrorText error={inbox.error} />
      {!inbox.data ? (
        <Skeleton />
      ) : inbox.data.items.length === 0 ? (
        <EmptyState
          icon="sms"
          title="No comments here"
          text={`Last checked ${formatDate(inbox.data.lastChecked)}.`}
        />
      ) : (
        <ul className="cc-list">
          {inbox.data.items.map((c) => (
            <CommentRow key={c.id} comment={c} manage={manage} act={act} />
          ))}
        </ul>
      )}
    </section>
  );
}

function CommentRow({
  comment: c,
  manage,
  act,
}: {
  comment: SocialComment;
  manage: boolean;
  act: ReturnType<typeof useAction>;
}) {
  const [text, setText] = useState(c.replyDraft ?? "");
  const busy = act.busy !== null;
  return (
    <li className="card">
      <p className="small muted">
        {c.channel} · {c.author ?? "Someone"} · {formatDate(c.commentedUtc)}
        {c.postHeadline && <> · on “{c.postHeadline}”</>}
        {c.postUrl?.startsWith("https://") && (
          <>
            {" "}
            ·{" "}
            <a href={c.postUrl} target="_blank" rel="noreferrer">
              post
            </a>
          </>
        )}
      </p>
      <p className="break">{c.text}</p>
      {c.replyStatus === "sent" ? (
        <p className="small">
          <span className="badge ok">Replied</span> by {c.repliedBy} on{" "}
          {formatDate(c.repliedUtc)}: {c.replyDraft}
        </p>
      ) : (
        manage && (
          <>
            <div className="field">
              <label htmlFor={`reply-${c.id}`}>
                Reply
                {c.draftFromAi && " (drafted by AI: check it before sending)"}
              </label>
              <textarea
                id={`reply-${c.id}`}
                rows={3}
                maxLength={1250}
                value={text}
                onChange={(e) => setText(e.target.value)}
              />
            </div>
            {c.replyError && <p className="small au-error">{c.replyError}</p>}
            <div className="row">
              <button
                type="button"
                className="secondary"
                disabled={busy || text.trim() === (c.replyDraft ?? "")}
                onClick={() =>
                  act.run(
                    c.id,
                    () => draftSocialReply(c.id, text),
                    () => "Draft saved.",
                  )
                }
              >
                Save draft
              </button>
              <button
                type="button"
                className="secondary"
                disabled={busy}
                onClick={() =>
                  act.run(
                    c.id,
                    () => suggestSocialReply(c.id),
                    () => "AI draft ready. Check and edit it.",
                  )
                }
              >
                <Icon name="sparkles" size={14} /> Suggest a reply
              </button>
              <ConfirmButton
                label="Send reply"
                className="primary"
                question={`Post this reply publicly on ${c.channel}?`}
                confirmLabel="Send"
                disabled={
                  busy || !c.replyDraft || text.trim() !== (c.replyDraft ?? "")
                }
                onConfirm={() =>
                  act.run(
                    c.id,
                    () => sendSocialReply(c.id),
                    () => "Reply sent.",
                  )
                }
              />
              <button
                type="button"
                className="secondary"
                disabled={busy}
                onClick={() => act.run(c.id, () => dismissSocialComment(c.id))}
              >
                {c.replyStatus === "dismissed" ? "Restore" : "Dismiss"}
              </button>
            </div>
          </>
        )
      )}
    </li>
  );
}

// ---------- Google Business Profile ----------

export function LocalTab({ manage }: { manage: boolean }) {
  const local = useLoad(getLocal, []);
  const [days, setDays] = useState(28);
  const eligible =
    local.data?.eligible === true && local.data.connection.connected;
  const metrics = useLoad(
    () => (eligible ? getLocalMetrics(days) : Promise.resolve(null)),
    [eligible, days],
  );
  const act = useAction(local.reload);
  const [summary, setSummary] = useState("");
  const [actionType, setActionType] = useState("");
  const [actionUrl, setActionUrl] = useState("");
  const data = local.data;

  if (!data)
    return (
      <>{local.error ? <ErrorText error={local.error} /> : <Skeleton />}</>
    );
  if (!data.eligible)
    return (
      <section className="cc" aria-labelledby="gbp-title">
        <h2 id="gbp-title">Google Business Profile is off</h2>
        <p className="notice">{data.eligibilityNote}</p>
        <p className="muted">
          When Kavanii has a real address or service area, an admin can switch
          it on in Admin → Settings → Google Business Profile, then connect it.
        </p>
      </section>
    );

  return (
    <section className="cc" aria-labelledby="gbp-title">
      <div className="gx-section-head">
        <div>
          <h2 id="gbp-title">Google Business Profile</h2>
          <p>{data.connection.message}</p>
        </div>
      </div>
      <ErrorText error={act.error} />
      {act.message && (
        <p className="notice" role="status">
          {act.message}
        </p>
      )}
      {data.stopped && (
        <p className="notice bad">Publishing is stopped: {data.stopped}</p>
      )}

      <h3>Performance</h3>
      <div className="row">
        <label htmlFor="gbp-days">Period</label>
        <select
          id="gbp-days"
          value={days}
          onChange={(e) => setDays(Number(e.target.value))}
        >
          <option value={28}>Last 28 days</option>
          <option value={90}>Last 90 days</option>
          <option value={180}>Last 180 days</option>
        </select>
      </div>
      <ErrorText error={isNotConnected(metrics.raw) ? null : metrics.error} />
      {metrics.data ? (
        <Bars
          label="Profile performance"
          rows={metrics.data.metrics.map((m) => ({
            key: m.label,
            value: m.total,
          }))}
        />
      ) : (
        eligible && !metrics.error && <Skeleton rows={2} />
      )}
      <p className="small muted">
        <strong>Local rank:</strong> {data.localRank.note}
      </p>

      <h3>Updates</h3>
      {manage && (
        <form
          className="card"
          onSubmit={(e) => {
            e.preventDefault();
            act.run(
              "post",
              () =>
                createLocalPost({
                  summary,
                  actionType: actionType || null,
                  actionUrl: actionUrl || null,
                }),
              () => {
                setSummary("");
                return "Draft saved. Someone else approves it before it can be published.";
              },
            );
          }}
        >
          <div className="field">
            <label htmlFor="gbp-summary">New update</label>
            <textarea
              id="gbp-summary"
              rows={3}
              maxLength={1500}
              value={summary}
              onChange={(e) => setSummary(e.target.value)}
            />
          </div>
          <div className="row">
            <div className="field inline">
              <label htmlFor="gbp-action">Button</label>
              <select
                id="gbp-action"
                value={actionType}
                onChange={(e) => setActionType(e.target.value)}
              >
                <option value="">None</option>
                {data.actionTypes.map((a) => (
                  <option key={a} value={a}>
                    {a.replace("_", " ").toLowerCase()}
                  </option>
                ))}
              </select>
            </div>
            {actionType && actionType !== "CALL" && (
              <div className="field inline grow">
                <label htmlFor="gbp-url">Button link</label>
                <input
                  id="gbp-url"
                  type="url"
                  value={actionUrl}
                  onChange={(e) => setActionUrl(e.target.value)}
                  placeholder="https://kavanii.com.au/..."
                />
              </div>
            )}
            <button
              type="submit"
              className="primary"
              disabled={act.busy !== null || !summary.trim()}
            >
              Save draft
            </button>
          </div>
        </form>
      )}
      {data.posts.length === 0 ? (
        <p className="muted">No updates yet.</p>
      ) : (
        <ul className="cc-list">
          {data.posts.map((p) => (
            <li key={p.id} className="card">
              <p className="small muted">
                <span
                  className={`badge ${p.status === "published" ? "ok" : p.status === "failed" ? "bad" : "neutral"}`}
                >
                  {p.status}
                </span>{" "}
                by {p.createdBy} · {formatDate(p.createdUtc)}
                {p.approvedBy && ` · approved by ${p.approvedBy}`}
              </p>
              <p className="break">{p.summary}</p>
              {p.error && <p className="small au-error">{p.error}</p>}
              {p.url?.startsWith("https://") && (
                <a href={p.url} target="_blank" rel="noreferrer">
                  View on Google
                </a>
              )}
              {manage && p.status !== "published" && (
                <div className="row">
                  {p.status === "draft" && (
                    <button
                      type="button"
                      className="secondary"
                      disabled={act.busy !== null}
                      onClick={() =>
                        act.run(
                          p.id,
                          () => approveLocalPost(p.id),
                          () => "Approved.",
                        )
                      }
                    >
                      Approve
                    </button>
                  )}
                  {(p.status === "approved" || p.status === "failed") && (
                    <ConfirmButton
                      label="Publish"
                      className="primary"
                      question="Publish this update on Google now?"
                      confirmLabel="Publish"
                      disabled={act.busy !== null}
                      onConfirm={() =>
                        act.run(
                          p.id,
                          () => publishLocalPost(p.id),
                          () => "Published.",
                        )
                      }
                    />
                  )}
                  <ConfirmButton
                    label="Delete"
                    className="secondary"
                    question="Delete this draft?"
                    confirmLabel="Delete"
                    disabled={act.busy !== null}
                    onConfirm={() => act.run(p.id, () => deleteLocalPost(p.id))}
                  />
                </div>
              )}
            </li>
          ))}
        </ul>
      )}

      <div className="gx-section-head">
        <div>
          <h3>Reviews</h3>
          <p>Replies are drafted here, approved by someone else, then sent.</p>
        </div>
        {manage && (
          <button
            type="button"
            className="secondary"
            disabled={act.busy !== null}
            onClick={() =>
              act.run(
                "reviews",
                refreshLocalReviews,
                (r) => (r as { message: string }).message,
              )
            }
          >
            Refresh reviews
          </button>
        )}
      </div>
      {data.reviews.length === 0 ? (
        <p className="muted">No reviews read yet.</p>
      ) : (
        <ul className="cc-list">
          {data.reviews.map((r) => (
            <ReviewRow key={r.id} review={r} manage={manage} act={act} />
          ))}
        </ul>
      )}
    </section>
  );
}

function ReviewRow({
  review: r,
  manage,
  act,
}: {
  review: LocalReview;
  manage: boolean;
  act: ReturnType<typeof useAction>;
}) {
  const [text, setText] = useState(r.replyDraft ?? "");
  const busy = act.busy !== null;
  return (
    <li className="card">
      <p className="small muted">
        {r.starRating ? `${r.starRating} stars` : "No rating"} ·{" "}
        {r.reviewer ?? "Someone"} · {formatDate(r.reviewedUtc)}
      </p>
      <p className="break">{r.comment ?? "(no text)"}</p>
      {r.existingReply ? (
        <p className="small">
          <span className="badge ok">Replied</span> {r.existingReply}
        </p>
      ) : (
        manage && (
          <>
            <div className="field">
              <label htmlFor={`gbp-reply-${r.id}`}>
                Reply
                {r.replyStatus &&
                  ` (${r.replyStatus}${r.approvedBy ? `, approved by ${r.approvedBy}` : ""})`}
                {r.draftFromAi && ", drafted by AI"}
              </label>
              <textarea
                id={`gbp-reply-${r.id}`}
                rows={3}
                maxLength={4000}
                value={text}
                onChange={(e) => setText(e.target.value)}
              />
            </div>
            {r.error && <p className="small au-error">{r.error}</p>}
            <div className="row">
              <button
                type="button"
                className="secondary"
                disabled={busy || !text.trim() || text === r.replyDraft}
                onClick={() =>
                  act.run(
                    r.id,
                    () => draftLocalReply(r.id, text),
                    () => "Draft saved.",
                  )
                }
              >
                Save draft
              </button>
              <button
                type="button"
                className="secondary"
                disabled={busy}
                onClick={() =>
                  act.run(
                    r.id,
                    () => suggestLocalReply(r.id),
                    () => "AI draft ready. Check and edit it.",
                  )
                }
              >
                <Icon name="sparkles" size={14} /> Suggest a reply
              </button>
              {r.replyStatus === "draft" &&
                r.mayApprove &&
                text === r.replyDraft && (
                  <button
                    type="button"
                    className="secondary"
                    disabled={busy}
                    onClick={() =>
                      act.run(
                        r.id,
                        () => approveLocalReply(r.id),
                        () => "Approved.",
                      )
                    }
                  >
                    Approve
                  </button>
                )}
              {(r.replyStatus === "approved" || r.replyStatus === "failed") && (
                <ConfirmButton
                  label="Send reply"
                  className="primary"
                  question="Post this reply publicly on Google?"
                  confirmLabel="Send"
                  disabled={busy}
                  onConfirm={() =>
                    act.run(
                      r.id,
                      () => sendLocalReply(r.id),
                      () => "Reply sent.",
                    )
                  }
                />
              )}
            </div>
          </>
        )
      )}
    </li>
  );
}

// ---------- AI visibility signals ----------

export function AiSignalsTab({ manage }: { manage: boolean }) {
  const signals = useLoad(getAiSignals, []);
  const [days, setDays] = useState(90);
  const referrals = useLoad(() => getAiReferrals(days), [days]);
  const act = useAction(signals.reload);
  const data = signals.data;

  return (
    <section className="cc" aria-labelledby="ai-title">
      <div className="gx-section-head">
        <div>
          <h2 id="ai-title">Visits from AI assistants</h2>
          <p>
            Sessions Google Analytics attributes to ChatGPT, Perplexity,
            Copilot, Gemini and Claude.
          </p>
        </div>
        <select
          aria-label="Period"
          style={{ width: "auto" }}
          value={days}
          onChange={(e) => setDays(Number(e.target.value))}
        >
          <option value={30}>Last 30 days</option>
          <option value={90}>Last 90 days</option>
          <option value={365}>Last 12 months</option>
        </select>
      </div>
      {isNotConnected(referrals.raw) ? (
        <p className="muted">
          Connect Google Analytics in Admin → Settings to see these visits.
        </p>
      ) : (
        <ErrorText error={referrals.error} />
      )}
      {referrals.data && (
        <>
          <p>
            <strong>{referrals.data.total.toLocaleString("en-AU")}</strong>{" "}
            sessions
          </p>
          <Bars
            label="Sessions by assistant"
            rows={referrals.data.sources.map((s) => ({
              key: `${s.assistant} (${s.source})`,
              value: s.sessions,
              note: `${s.keyEvents} key events`,
            }))}
          />
          <p className="small muted">{referrals.data.note}</p>
        </>
      )}

      <ErrorText error={signals.error ?? act.error} />
      {act.message && (
        <p className="notice" role="status">
          {act.message}
        </p>
      )}
      {!data ? (
        <Skeleton />
      ) : (
        <>
          <div className="gx-section-head">
            <div>
              <h2>AI crawler access</h2>
              <p>
                What the site's robots.txt lets each AI crawler read
                {data.sites.length > 0 && ` (${data.sites.join(", ")})`}.
              </p>
            </div>
            {manage && (
              <button
                type="button"
                className="secondary"
                disabled={act.busy !== null}
                onClick={() =>
                  act.run(
                    "crawl",
                    () => checkAiCrawlers(),
                    () => "Checked.",
                  )
                }
              >
                Check robots.txt
              </button>
            )}
          </div>
          <table className="responsive">
            <thead>
              <tr>
                <th>Crawler</th>
                <th>What it's for</th>
                <th>Verdict</th>
              </tr>
            </thead>
            <tbody>
              {data.crawlers.map((c) => (
                <tr key={c.bot}>
                  <td>
                    <strong>{c.bot}</strong>{" "}
                    <span className="small muted">{c.owner}</span>
                  </td>
                  <td className="small">{c.purpose}</td>
                  <td>
                    {c.results.length === 0 ? (
                      <span className="muted">Not checked</span>
                    ) : (
                      c.results.map((r) => (
                        <p key={r.siteUrl} className="small">
                          <span
                            className={`badge ${r.allowed === null ? "neutral" : r.allowed ? "ok" : c.answers ? "bad" : "warn"}`}
                          >
                            {r.allowed === null
                              ? "Unknown"
                              : r.allowed
                                ? "Allowed"
                                : "Blocked"}
                          </span>{" "}
                          {r.detail}
                        </p>
                      ))
                    )}
                  </td>
                </tr>
              ))}
            </tbody>
          </table>

          <LlmsSection
            data={data.llms}
            manage={manage}
            canPublish={data.canPublish}
            act={act}
          />

          <h2>AI answer trends</h2>
          <p className="small muted">{data.answers.note}</p>
          {data.answers.total === 0 ? (
            <p className="muted">
              No answers recorded in the last 26 weeks. Record them on the{" "}
              <a href="#/marketing/visibility">AI search visibility</a> tab.
            </p>
          ) : (
            <>
              <Bars
                label="Share of answers mentioning Kavanii, by week"
                format={(n) => `${n}%`}
                rows={data.answers.weeks.map((w) => ({
                  key: `Week of ${w.week}`,
                  value: Math.round(w.rate * 100),
                  note: `${w.mentioned} of ${w.checks}`,
                }))}
              />
              <Bars
                label="Share of answers mentioning Kavanii, by assistant"
                format={(n) => `${n}%`}
                rows={data.answers.engines.map((e) => ({
                  key: e.engine,
                  value: Math.round(e.rate * 100),
                  note: `${e.mentioned} of ${e.checks}`,
                }))}
              />
              {data.answers.competitors.length > 0 && (
                <Bars
                  label="Competitors named in answers"
                  rows={data.answers.competitors.map((c) => ({
                    key: c.name,
                    value: c.mentions,
                  }))}
                />
              )}
            </>
          )}
        </>
      )}
    </section>
  );
}

function LlmsSection({
  data,
  manage,
  canPublish,
  act,
}: {
  data: { path: string; websiteConnected: boolean; drafts: LlmsDraft[] };
  manage: boolean;
  canPublish: boolean;
  act: ReturnType<typeof useAction>;
}) {
  const latest = data.drafts[0];
  const [text, setText] = useState(latest?.body ?? "");
  const busy = act.busy !== null;
  return (
    <>
      <div className="gx-section-head">
        <div>
          <h2>llms.txt</h2>
          <p>
            A plain summary of Kavanii for AI tools, published at {data.path} on
            the website. Drafted from the brand profile's approved facts,
            approved by someone else, then published.
          </p>
        </div>
      </div>
      {!data.websiteConnected && (
        <p className="small muted">
          The website isn't connected, so it can be drafted and approved but not
          published yet.
        </p>
      )}
      {latest && (
        <p className="small muted">
          Latest: <span className="badge neutral">{latest.status}</span> by{" "}
          {latest.editedBy} · {formatDate(latest.updatedUtc)}
          {latest.approvedBy && ` · approved by ${latest.approvedBy}`}
          {latest.changeUrl && (
            <>
              {" "}
              ·{" "}
              <a href={latest.changeUrl} target="_blank" rel="noreferrer">
                change
              </a>
            </>
          )}
        </p>
      )}
      {latest?.error && <p className="small au-error">{latest.error}</p>}
      {manage && (
        <>
          <div className="field">
            <label htmlFor="llms-body">Text</label>
            <textarea
              id="llms-body"
              rows={14}
              value={text}
              onChange={(e) => setText(e.target.value)}
              placeholder="Press “Start from the brand profile”."
            />
          </div>
          <div className="row">
            <button
              type="button"
              className="secondary"
              disabled={busy}
              onClick={() =>
                act.run(
                  "llms",
                  () => saveLlms(),
                  (r) => {
                    setText((r as LlmsDraft).body);
                    return "Draft made from the brand profile.";
                  },
                )
              }
            >
              Start from the brand profile
            </button>
            <button
              type="button"
              className="secondary"
              disabled={busy || !text.trim() || text === latest?.body}
              onClick={() =>
                act.run(
                  "llms",
                  () => saveLlms(text),
                  () => "Draft saved.",
                )
              }
            >
              Save draft
            </button>
            {latest?.status === "draft" &&
              latest.mayApprove &&
              text === latest.body && (
                <button
                  type="button"
                  className="secondary"
                  disabled={busy}
                  onClick={() =>
                    act.run(
                      "llms",
                      () => approveLlms(latest.id),
                      () => "Approved.",
                    )
                  }
                >
                  Approve
                </button>
              )}
            {canPublish &&
              (latest?.status === "approved" ||
                latest?.status === "failed") && (
                <ConfirmButton
                  label="Publish to the website"
                  className="primary"
                  question={`Publish this llms.txt to ${data.path}?`}
                  confirmLabel="Publish"
                  disabled={busy || !data.websiteConnected}
                  onConfirm={() =>
                    act.run(
                      "llms",
                      () => publishLlms(latest.id),
                      () => "Published.",
                    )
                  }
                />
              )}
          </div>
        </>
      )}
    </>
  );
}
