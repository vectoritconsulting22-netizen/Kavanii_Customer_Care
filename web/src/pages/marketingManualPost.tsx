// "Post it yourself": the approved words and graphic for LinkedIn, Facebook or Instagram, a link to the network,
// and a place to record where the post went (so it's tracked and never posted again automatically).
import { useState } from "react";
import { errorMessage, formatDate } from "../api";
import { useInlineConfirm } from "./coreUi";
import { ErrorText, Icon, useLoad } from "./marketingShared";
import {
  getPostKit,
  markStudioItemPosted,
  unmarkStudioItemPosted,
  type StudioItemDetail,
} from "./marketingStudioApi";

export function ManualPostCard({
  itemId,
  version,
  manage,
  onChange,
}: {
  itemId: string;
  /** Reloads the kit when the item changes (status, words or graphic). */
  version: string;
  manage: boolean;
  onChange: (detail: StudioItemDetail, message: string) => void;
}) {
  const kit = useLoad(() => getPostKit(itemId), [itemId, version]);
  const [url, setUrl] = useState("");
  const [editing, setEditing] = useState(false);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [copied, setCopied] = useState(false);
  const [ask, confirmUi] = useInlineConfirm();

  const k = kit.data;
  if (!k) return kit.error ? <ErrorText error={kit.error} /> : null;

  async function copy() {
    try {
      await navigator.clipboard.writeText(k!.text);
      setCopied(true);
      window.setTimeout(() => setCopied(false), 2500);
    } catch {
      setError(
        "Copying was blocked by the browser. Select the text and copy it instead.",
      );
    }
  }

  async function act(
    action: () => Promise<{ detail: StudioItemDetail; message: string }>,
  ) {
    setBusy(true);
    setError(null);
    try {
      const r = await action();
      setUrl("");
      setEditing(false);
      onChange(r.detail, r.message);
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  async function undo() {
    const ok = await ask(
      `Remove the record that this was posted to ${k!.label}?\n\nUse this if it was recorded on the wrong item or the post was deleted. Nothing changes on ${k!.label}.`,
      { confirmLabel: "Remove record", danger: true },
    );
    if (ok) await act(() => unmarkStudioItemPosted(itemId));
  }

  const over = k.text.length > k.limit.body && k.limit.body > 0;
  const showForm =
    manage && k.canPost && (!k.posted || (k.postedByHand && editing));

  return (
    <div className="card mp-card" aria-labelledby="mp-title">
      <h3 className="st-card-title" id="mp-title">
        Post it yourself
      </h3>
      {k.posted ? (
        <p className="notice ok small">
          {k.postedByHand ? "Posted by hand" : "Posted automatically"}
          {k.postedUtc && ` on ${formatDate(k.postedUtc)}`}
          {k.postedUrl?.startsWith("https://") && (
            <>
              :{" "}
              <a href={k.postedUrl} target="_blank" rel="noreferrer noopener">
                {k.postedUrl}
              </a>
            </>
          )}
        </p>
      ) : (
        <p className="muted small">
          {k.connected
            ? `${k.label} is connected, so Queue can post this for you. You can also post it yourself and record the link here.`
            : `${k.label} isn't connected, so the Back Office can't post this. Post it yourself, then record the link so it's tracked.`}
        </p>
      )}
      {k.blockedReason && !k.posted && (
        <p className="notice warn small">{k.blockedReason}</p>
      )}
      {k.warnings.map((w) => (
        <p key={w} className="notice warn small">
          {w}
        </p>
      ))}

      {!k.posted && (
        <ol className="mp-steps">
          <li>
            <div className="mp-step-head">
              <span>Copy the post</span>
              <button
                type="button"
                className="secondary"
                onClick={() => void copy()}
              >
                <Icon name={copied ? "check" : "copy"} size={14} />{" "}
                {copied ? "Copied" : "Copy text"}
              </button>
            </div>
            <textarea
              className="mp-text"
              readOnly
              rows={Math.min(
                14,
                Math.max(
                  6,
                  k.text
                    .split("\n")
                    .reduce(
                      (n, line) => n + Math.ceil((line.length || 1) / 60),
                      1,
                    ),
                ),
              )}
              value={k.text}
              aria-label={`Words for the ${k.label} post`}
              onFocus={(e) => e.currentTarget.select()}
            />
            <p className={`small ${over ? "au-error" : "muted"}`}>
              {k.text.length} characters
              {k.limit.body > 0 && ` (${k.label} allows ${k.limit.body})`}
              {k.link &&
                k.channel !== "instagram" &&
                " · includes the tracked link"}
            </p>
          </li>
          <li>
            <span>{k.imageUrl ? "Download the graphic" : "No graphic"}</span>
            {k.imageUrl && (
              <div className="mp-image">
                <img src={k.imageUrl} alt={k.imageAlt ?? ""} />
                <div>
                  <a
                    className="button secondary"
                    href={k.imageUrl}
                    download={k.imageFileName ?? "graphic"}
                  >
                    Download graphic
                  </a>
                  {k.imageAlt && (
                    <p className="muted small">Alt text to add: {k.imageAlt}</p>
                  )}
                </div>
              </div>
            )}
          </li>
          <li>
            <span>Post it on {k.label}</span>
            <p className="small">
              <a href={k.openUrl} target="_blank" rel="noreferrer noopener">
                <Icon name="globe" size={14} /> Open {k.label}
              </a>{" "}
              <span className="muted">
                {k.channel === "linkedin"
                  ? "Post as the company page, not your own profile."
                  : k.channel === "instagram"
                    ? "Post from the business account (Meta Business Suite or the app)."
                    : "Post as the business page (Meta Business Suite)."}
              </span>
            </p>
          </li>
          <li>
            <span>Record the link to the post</span>
          </li>
        </ol>
      )}

      {showForm && (
        <form
          className="mp-record"
          onSubmit={(e) => {
            e.preventDefault();
            void act(() => markStudioItemPosted(itemId, url));
          }}
        >
          <div className="field">
            <label htmlFor="mp-url">Link to the {k.label} post</label>
            <input
              id="mp-url"
              type="url"
              inputMode="url"
              maxLength={500}
              placeholder={
                k.channel === "linkedin"
                  ? "https://www.linkedin.com/feed/update/…"
                  : k.channel === "instagram"
                    ? "https://www.instagram.com/p/…"
                    : "https://www.facebook.com/…"
              }
              value={url}
              onChange={(e) => setUrl(e.target.value)}
              required
            />
          </div>
          <button
            type="submit"
            className="primary"
            disabled={busy || url.trim() === ""}
          >
            <Icon name="check" size={16} />{" "}
            {k.posted ? "Save link" : "Mark as posted"}
          </button>
          {editing && (
            <button
              type="button"
              className="secondary"
              onClick={() => setEditing(false)}
            >
              Cancel
            </button>
          )}
        </form>
      )}
      {manage && k.postedByHand && !editing && (
        <div className="row">
          <button
            type="button"
            className="secondary"
            disabled={busy}
            onClick={() => {
              setUrl(k.postedUrl ?? "");
              setEditing(true);
            }}
          >
            <Icon name="edit" size={14} /> Change link
          </button>
          <button
            type="button"
            className="secondary"
            disabled={busy}
            onClick={() => void undo()}
          >
            Remove record
          </button>
        </div>
      )}
      {confirmUi}
      <ErrorText error={error} />
    </div>
  );
}
