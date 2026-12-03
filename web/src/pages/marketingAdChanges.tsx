// Paid ads: Google Ads recommendations and changes. Nothing changes in Google Ads until a person approves it here.
import { useState, type FormEvent } from "react";
import { errorMessage, formatDate } from "../api";
import { formatDollars } from "./marketingEngageApi";
import {
  approveAdChange,
  getAdsManager,
  proposeAdChange,
  refreshAds,
  rejectAdChange,
  saveAdsSettings,
  syncAdSpend,
  type AdChange,
  type AdChangeKind,
  type AdsManagerView,
} from "./marketingGrowthApi";
import {
  ConfirmButton,
  EmptyState,
  ErrorText,
  Skeleton,
  useLoad,
} from "./marketingShared";

const statusTone = {
  proposed: "warn",
  applied: "ok",
  failed: "bad",
  rejected: "neutral",
} as const;
const modeText = {
  advisory: "Advisory: recommendations only. Approving is switched off.",
  approval: "Approval: each change is applied when a person approves it.",
  autopilot:
    "Autopilot: negative keywords are added within the daily limit; budgets and pauses still need a person.",
};

export function AdChangesTab({ manage }: { manage: boolean }) {
  const [status, setStatus] = useState("");
  const load = useLoad(() => getAdsManager(status || undefined), [status]);
  const data = load.data;
  if (load.error && !data) return <ErrorText error={load.error} />;
  if (!data)
    return <Skeleton rows={5} variant="table" label="Loading ad changes…" />;
  return (
    <AdChangesScreen
      data={data}
      manage={manage}
      status={status}
      setStatus={setStatus}
      reload={load.reload}
    />
  );
}

function AdChangesScreen({
  data,
  manage,
  status,
  setStatus,
  reload,
}: {
  data: AdsManagerView;
  manage: boolean;
  status: string;
  setStatus: (s: string) => void;
  reload: () => void;
}) {
  const [busy, setBusy] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [note, setNote] = useState<string | null>(null);

  async function run(key: string, action: () => Promise<string>) {
    setBusy(key);
    setError(null);
    setNote(null);
    try {
      setNote(await action());
      reload();
    } catch (err) {
      setError(errorMessage(err));
      reload();
    } finally {
      setBusy(null);
    }
  }

  const proposed = data.changes.filter((c) => c.status === "proposed");
  return (
    <section aria-labelledby="ac-title" className="stack">
      <div className="gx-section-head">
        <div>
          <h2 id="ac-title">Ad changes</h2>
          <p>
            Recommendations from Google Ads search terms and campaign results.{" "}
            {modeText[data.mode]}{" "}
            <a href="#/marketing/automation">Change the mode</a>.
          </p>
        </div>
        {manage && data.connected && (
          <button
            type="button"
            disabled={busy !== null}
            onClick={() =>
              run("refresh", async () => {
                const r = await refreshAds();
                return `${r.proposed} new recommendation${r.proposed === 1 ? "" : "s"}${
                  r.autoApplied
                    ? `, ${r.autoApplied} negative keyword${r.autoApplied === 1 ? "" : "s"} added on autopilot`
                    : ""
                }.`;
              })
            }
          >
            {busy === "refresh"
              ? "Checking Google Ads…"
              : "Check Google Ads now"}
          </button>
        )}
      </div>

      {!data.connected && (
        <p className="notice warn">
          {data.connection} Recommendations need Google Ads connected in
          Settings.
        </p>
      )}
      {data.stopped && (
        <p className="notice bad" role="status">
          The ads emergency stop is on
          {data.stopReason ? `: ${data.stopReason}` : ""}. Nothing can be
          changed in Google Ads until it's turned off in{" "}
          <a href="#/marketing/automation">Automation</a>.
        </p>
      )}
      {data.settings.refreshError && (
        <p className="notice bad">
          Last check failed: {data.settings.refreshError}
        </p>
      )}
      <ErrorText error={error} />
      {note && (
        <p className="notice ok" role="status">
          {note}
        </p>
      )}

      <div className="card stack">
        <div className="row wrap gap" style={{ alignItems: "flex-end" }}>
          <label>
            Show{" "}
            <select value={status} onChange={(e) => setStatus(e.target.value)}>
              <option value="">All</option>
              <option value="proposed">Waiting for approval</option>
              <option value="applied">Applied</option>
              <option value="failed">Failed</option>
              <option value="rejected">Rejected</option>
            </select>
          </label>
          <span className="muted small">
            {proposed.length} waiting
            {data.settings.refreshedUtc
              ? ` · last checked ${formatDate(data.settings.refreshedUtc)}`
              : ""}
          </span>
        </div>
        {data.changes.length === 0 ? (
          <EmptyState
            icon="check"
            title="No ad changes"
            text={
              data.connected
                ? "Check Google Ads to look for wasted spend and budget moves."
                : undefined
            }
          />
        ) : (
          <table className="responsive">
            <thead>
              <tr>
                <th scope="col">Change</th>
                <th scope="col">Before → after</th>
                <th scope="col">Why</th>
                <th scope="col">Effect (estimate)</th>
                <th scope="col">Status</th>
              </tr>
            </thead>
            <tbody>
              {data.changes.map((c) => (
                <ChangeRow
                  key={c.id}
                  c={c}
                  manage={manage && data.mode !== "advisory" && !data.stopped}
                  busy={busy}
                  onApprove={() =>
                    run(c.id, async () => (await approveAdChange(c.id)).message)
                  }
                  onReject={() =>
                    run(c.id, async () => {
                      await rejectAdChange(c.id);
                      return "Rejected. It won’t be suggested again for 90 days.";
                    })
                  }
                />
              ))}
            </tbody>
          </table>
        )}
      </div>

      {manage && data.connected && (
        <ProposeForm
          onDone={(m) => {
            setNote(m);
            reload();
          }}
        />
      )}
      {manage && <SettingsForm data={data} onSaved={reload} />}
      <SpendApis data={data} manage={manage} />

      <ul className="small muted">
        {data.notes.map((n) => (
          <li key={n}>{n}</li>
        ))}
      </ul>
    </section>
  );
}

function ChangeRow({
  c,
  manage,
  busy,
  onApprove,
  onReject,
}: {
  c: AdChange;
  manage: boolean;
  busy: string | null;
  onApprove: () => void;
  onReject: () => void;
}) {
  const value = (v: string | null) =>
    v == null
      ? "—"
      : c.kind === "budget" && !Number.isNaN(Number(v))
        ? `${formatDollars(Number(v))} a day`
        : v;
  return (
    <tr>
      <th scope="row" data-label="Change">
        {c.kindLabel}
        <span className="small muted" style={{ display: "block" }}>
          {c.campaignName}
          {c.kind === "negative-keyword" && c.target ? ` · “${c.target}”` : ""}
        </span>
      </th>
      <td data-label="Before → after">
        {value(c.before)} → {value(c.after)}
      </td>
      <td data-label="Why">
        {c.reason}
        {c.evidence && (
          <span className="small muted" style={{ display: "block" }}>
            {c.evidence}
          </span>
        )}
      </td>
      <td data-label="Effect (estimate)">
        {c.monthlyEffect != null
          ? `about ${formatDollars(c.monthlyEffect)} a month`
          : "—"}
      </td>
      <td data-label="Status">
        <span className={`badge ${statusTone[c.status]}`}>
          {c.status === "proposed" ? "Waiting" : c.status}
        </span>
        {c.decidedBy && (
          <span className="small muted" style={{ display: "block" }}>
            {c.decidedBy}
            {c.decidedUtc ? `, ${formatDate(c.decidedUtc)}` : ""}
          </span>
        )}
        {c.error && <span className="small bad-text">{c.error}</span>}
        {manage && (c.status === "proposed" || c.status === "failed") && (
          <span className="row gap" style={{ marginTop: 6 }}>
            <ConfirmButton
              label={
                busy === c.id
                  ? "Applying…"
                  : c.status === "failed"
                    ? "Try again"
                    : "Approve and apply"
              }
              question="Apply this change in Google Ads now?"
              confirmLabel="Apply"
              className="primary"
              disabled={busy !== null}
              onConfirm={onApprove}
            />
            <button
              type="button"
              className="secondary"
              disabled={busy !== null}
              onClick={onReject}
            >
              Reject
            </button>
          </span>
        )}
      </td>
    </tr>
  );
}

function ProposeForm({ onDone }: { onDone: (message: string) => void }) {
  const [kind, setKind] = useState<AdChangeKind>("negative-keyword");
  const [campaignId, setCampaignId] = useState("");
  const [term, setTerm] = useState("");
  const [budget, setBudget] = useState("");
  const [reason, setReason] = useState("");
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  async function submit(e: FormEvent) {
    e.preventDefault();
    setBusy(true);
    setError(null);
    try {
      await proposeAdChange({
        kind,
        campaignId: campaignId.trim(),
        searchTerm: kind === "negative-keyword" ? term : undefined,
        dailyBudget: kind === "budget" ? Number(budget) : undefined,
        reason: reason || undefined,
      });
      setTerm("");
      setBudget("");
      setReason("");
      onDone("Proposed. It waits for approval like the recommendations.");
    } catch (err) {
      setError(errorMessage(err));
    } finally {
      setBusy(false);
    }
  }

  return (
    <details className="card">
      <summary>Propose a change by hand</summary>
      <form className="stack" onSubmit={submit}>
        <div className="row wrap gap">
          <label>
            Change
            <select
              value={kind}
              onChange={(e) => setKind(e.target.value as AdChangeKind)}
            >
              <option value="negative-keyword">Add negative keyword</option>
              <option value="budget">Change daily budget</option>
              <option value="pause">Pause campaign</option>
            </select>
          </label>
          <label>
            Google Ads campaign ID
            <input
              value={campaignId}
              onChange={(e) => setCampaignId(e.target.value)}
              inputMode="numeric"
              required
            />
          </label>
          {kind === "negative-keyword" && (
            <label>
              Search term (exact match)
              <input
                value={term}
                onChange={(e) => setTerm(e.target.value)}
                maxLength={80}
                required
              />
            </label>
          )}
          {kind === "budget" && (
            <label>
              New daily budget (A$)
              <input
                value={budget}
                onChange={(e) => setBudget(e.target.value)}
                inputMode="decimal"
                required
              />
            </label>
          )}
        </div>
        <label>
          Why
          <input
            value={reason}
            onChange={(e) => setReason(e.target.value)}
            maxLength={1000}
          />
        </label>
        <ErrorText error={error} />
        <div>
          <button type="submit" disabled={busy}>
            {busy ? "Proposing…" : "Propose"}
          </button>
        </div>
      </form>
    </details>
  );
}

function SettingsForm({
  data,
  onSaved,
}: {
  data: AdsManagerView;
  onSaved: () => void;
}) {
  const s = data.settings;
  const [cap, setCap] = useState(s.monthlyBudgetCap?.toString() ?? "");
  const [wasted, setWasted] = useState(String(s.minWastedSpend));
  const [clicks, setClicks] = useState(String(s.minWastedClicks));
  const [perDay, setPerDay] = useState(String(s.autopilotNegativesPerDay));
  const [days, setDays] = useState(String(s.lookbackDays));
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [saved, setSaved] = useState(false);

  async function save(e: FormEvent) {
    e.preventDefault();
    setBusy(true);
    setError(null);
    setSaved(false);
    try {
      await saveAdsSettings({
        ...(cap.trim()
          ? { monthlyBudgetCap: Number(cap) }
          : { clearCap: true }),
        minWastedSpend: Number(wasted),
        minWastedClicks: Number(clicks),
        autopilotNegativesPerDay: Number(perDay),
        lookbackDays: Number(days),
      });
      setSaved(true);
      onSaved();
    } catch (err) {
      setError(errorMessage(err));
    } finally {
      setBusy(false);
    }
  }

  return (
    <form className="card stack" onSubmit={save} aria-labelledby="ac-settings">
      <h3 id="ac-settings">Budget cap and thresholds</h3>
      <p className="small muted">
        Budget increases are refused when Google Ads daily budgets would come to
        more than the cap over a month. Cuts and pauses are always allowed.
      </p>
      <div
        style={{
          display: "grid",
          gridTemplateColumns: "repeat(auto-fill, minmax(200px, 1fr))",
          gap: 12,
        }}
      >
        <label>
          Monthly ad budget cap (A$)
          <input
            value={cap}
            onChange={(e) => setCap(e.target.value)}
            inputMode="decimal"
            placeholder="No cap"
          />
        </label>
        <label>
          Wasted spend from (A$)
          <input
            value={wasted}
            onChange={(e) => setWasted(e.target.value)}
            inputMode="decimal"
          />
        </label>
        <label>
          And at least (clicks)
          <input
            value={clicks}
            onChange={(e) => setClicks(e.target.value)}
            inputMode="numeric"
          />
        </label>
        <label>
          Autopilot negatives a day
          <input
            value={perDay}
            onChange={(e) => setPerDay(e.target.value)}
            inputMode="numeric"
          />
        </label>
        <label>
          Look back (days)
          <input
            value={days}
            onChange={(e) => setDays(e.target.value)}
            inputMode="numeric"
          />
        </label>
      </div>
      <ErrorText error={error} />
      {saved && (
        <p className="small" role="status">
          Saved.
        </p>
      )}
      <div>
        <button type="submit" className="secondary" disabled={busy}>
          {busy ? "Saving…" : "Save"}
        </button>
      </div>
    </form>
  );
}

function SpendApis({
  data,
  manage,
}: {
  data: AdsManagerView;
  manage: boolean;
}) {
  const [busy, setBusy] = useState<string | null>(null);
  const [message, setMessage] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);

  async function sync(platform: string) {
    setBusy(platform);
    setError(null);
    setMessage(null);
    try {
      const r = await syncAdSpend(platform, 30);
      setMessage(
        `${r.rows} days of spend across ${r.campaigns} campaigns (${formatDollars(r.spend)}) saved; ${r.replaced} older rows replaced.`,
      );
    } catch (err) {
      setError(errorMessage(err));
    } finally {
      setBusy(null);
    }
  }

  return (
    <div className="card stack" aria-labelledby="ac-spend">
      <h3 id="ac-spend">Ad spend from other platforms</h3>
      <p className="small muted">
        Spend syncs daily for the last 7 days when a platform is connected in
        Settings. A sync replaces that platform’s imported rows for the same
        days. The CSV import on the Results tab still works.
      </p>
      <ul className="stack">
        {data.spendApis.map((p) => (
          <li key={p.platform} className="row wrap gap">
            <strong>{p.label}</strong>
            <span className={`badge ${p.configured ? "ok" : "neutral"}`}>
              {p.configured ? "Connected" : "Not connected"}
            </span>
            {manage && p.configured && (
              <button
                type="button"
                className="secondary"
                disabled={busy !== null}
                onClick={() => sync(p.platform)}
              >
                {busy === p.platform ? "Syncing…" : "Sync last 30 days"}
              </button>
            )}
          </li>
        ))}
      </ul>
      <ErrorText error={error} />
      {message && (
        <p className="small" role="status">
          {message}
        </p>
      )}
    </div>
  );
}
