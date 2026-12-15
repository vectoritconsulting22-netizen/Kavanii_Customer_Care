// The weekly growth report card on the Automation tab: who gets it, a preview, and a test send.
import { useState } from "react";
import { errorMessage, formatDate } from "../api";
import {
  getWeeklyReport,
  saveWeeklyReport,
  sendWeeklyReportTest,
  type WeeklyReportView,
} from "./marketingFormsApi";
import { ErrorText, Skeleton, useLoad } from "./marketingShared";

export function WeeklyReportCard() {
  const load = useLoad(() => getWeeklyReport(), []);
  if (load.error && !load.data) return <ErrorText error={load.error} />;
  if (!load.data)
    return <Skeleton rows={3} label="Loading the weekly report…" />;
  return <WeeklyReportBody data={load.data} onSaved={(v) => load.setData(v)} />;
}

function WeeklyReportBody({
  data,
  onSaved,
}: {
  data: WeeklyReportView;
  onSaved: (v: WeeklyReportView) => void;
}) {
  const [recipients, setRecipients] = useState(data.recipients);
  const [busy, setBusy] = useState<"save" | "test" | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [note, setNote] = useState<string | null>(null);

  async function save() {
    setBusy("save");
    setError(null);
    setNote(null);
    try {
      const v = await saveWeeklyReport(recipients);
      onSaved(v);
      setRecipients(v.recipients);
      setNote("Saved.");
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(null);
    }
  }

  async function test() {
    setBusy("test");
    setError(null);
    setNote(null);
    try {
      const r = await sendWeeklyReportTest();
      setNote(
        r.realEmail
          ? `Sent a test to ${r.sentTo}.`
          : `Email isn't connected on this server, so nothing left it. The test for ${r.sentTo} was only logged.`,
      );
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(null);
    }
  }

  return (
    <div className="card" aria-labelledby="au-weekly">
      <h3 id="au-weekly">Weekly growth report</h3>
      <p className="small muted">
        {data.schedule} Progress to target, last week’s funnel, spend and cost
        per customer, and the top things to do. It’s an internal email, so the
        emergency stop for outbound messages doesn’t block it.
      </p>
      <form
        className="row au-email"
        onSubmit={(e) => {
          e.preventDefault();
          void save();
        }}
      >
        <div className="field inline grow">
          <label htmlFor="au-weekly-to">Send to</label>
          <input
            id="au-weekly-to"
            type="text"
            maxLength={2000}
            value={recipients}
            disabled={!data.canManage}
            placeholder="Leave empty for owners, admins and the marketing manager"
            onChange={(e) => setRecipients(e.target.value)}
          />
        </div>
        {data.canManage && (
          <>
            <button
              type="submit"
              className="secondary"
              disabled={busy !== null || recipients.trim() === data.recipients}
            >
              Save
            </button>
            <button
              type="button"
              className="secondary"
              disabled={busy !== null}
              onClick={test}
            >
              Send a test to me now
            </button>
          </>
        )}
      </form>
      <p className="small muted">
        {data.usingDefault ? "Using the default list: " : "Goes to: "}
        {data.effectiveRecipients.length > 0
          ? data.effectiveRecipients.join(", ")
          : "nobody yet. Add an address."}
      </p>
      <p className="small muted">
        {data.lastSentUtc
          ? `Last sent ${formatDate(data.lastSentUtc)}.`
          : "Not sent yet."}
      </p>
      <ErrorText error={error} />
      {note && (
        <p className="notice" role="status">
          {note}
        </p>
      )}
      <details>
        <summary>Preview</summary>
        <p className="small muted">{data.preview.subject}</p>
        <pre className="small" style={{ whiteSpace: "pre-wrap" }}>
          {data.preview.text}
        </pre>
      </details>
    </div>
  );
}
