// SEO → Backlinks: the DataForSEO backlink index (referring domains over time, new and lost links, spam scores) above
// the manual tracker. Without DataForSEO it says what connecting adds. Every figure is DataForSEO's, never estimated.
import { useState } from "react";
import { errorMessage, formatDate, formatDay } from "../api";
import { ErrorText, Skeleton, useLoad } from "./marketingShared";
import {
  getBacklinkIndex,
  getDisavow,
  takeBacklinkSnapshot,
  type BacklinkDomainRow,
} from "./visibilityGoogleApi";

const num = new Intl.NumberFormat("en-AU");
const n = (v: number | null | undefined) => (v == null ? "—" : num.format(v));

function DomainTable({
  rows,
  empty,
  lost,
}: {
  rows: BacklinkDomainRow[];
  empty: string;
  lost?: boolean;
}) {
  if (rows.length === 0) return <p className="muted small">{empty}</p>;
  return (
    <table className="responsive">
      <thead>
        <tr>
          <th scope="col">Domain</th>
          <th scope="col" title="DataForSEO rank, 0–100">
            Rank
          </th>
          <th scope="col">Links</th>
          <th scope="col" title="DataForSEO spam score, 0–100">
            Spam score
          </th>
          <th scope="col">{lost ? "Lost" : "First seen"}</th>
        </tr>
      </thead>
      <tbody>
        {rows.map((r) => (
          <tr key={r.domain}>
            <td data-label="Domain">{r.domain}</td>
            <td data-label="Rank">{n(r.rank)}</td>
            <td data-label="Links">{n(r.backlinks)}</td>
            <td data-label="Spam score">{n(r.spamScore)}</td>
            <td data-label={lost ? "Lost" : "First seen"}>
              {formatDay(lost ? r.lostDate : r.firstSeen, "—")}
            </td>
          </tr>
        ))}
      </tbody>
    </table>
  );
}

export function BacklinkIndexPanel({
  siteId,
  manage,
}: {
  siteId: string;
  manage: boolean;
}) {
  const load = useLoad(
    () => (siteId ? getBacklinkIndex(siteId) : Promise.resolve(null)),
    [siteId],
  );
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [disavow, setDisavow] = useState<string | null>(null);
  const d = load.data;

  async function snapshot() {
    setBusy(true);
    setError(null);
    try {
      await takeBacklinkSnapshot(siteId);
      load.reload();
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  async function makeFile() {
    setError(null);
    try {
      setDisavow((await getDisavow(siteId)).text);
    } catch (e) {
      setError(errorMessage(e));
    }
  }

  const latest = d?.latest ?? null;
  const history = d?.snapshots ?? [];
  const max = Math.max(1, ...history.map((s) => s.referringDomains));

  return (
    <section aria-labelledby="bl-index" className="card">
      <div className="gx-section-head">
        <div>
          <h3 id="bl-index">Who links to us (DataForSEO)</h3>
          <p className="small muted">
            A monthly snapshot of the sites linking to your website.
          </p>
        </div>
        {manage && d?.connected && d.siteId && (
          <button
            type="button"
            className="secondary"
            disabled={busy}
            onClick={snapshot}
          >
            {busy ? "Taking snapshot…" : "Take a snapshot now"}
          </button>
        )}
      </div>
      <ErrorText error={error ?? load.error} />
      {!d && !load.error && (
        <Skeleton
          rows={3}
          variant="table"
          label="Loading the backlink index…"
        />
      )}
      {d && !latest && (
        <p className="muted">
          {d.message ??
            "No snapshot yet. The first one is taken within a month, or take one now."}{" "}
          {!d.connected &&
            "Once connected you also see new and lost links and domains worth reviewing."}
        </p>
      )}
      {d && latest && (
        <>
          <p className="small muted">
            {d.note} Snapshot of {formatDate(latest.fetchedUtc)}. This month:
            US${d.feature.spentUsd.toFixed(2)}
            {d.feature.limitUsd != null
              ? ` of the US$${d.feature.limitUsd.toFixed(2)} backlinks limit`
              : ""}
            .
          </p>
          <ul className="stats">
            <li className="stat">
              <span className="stat-label">Referring domains</span>
              <span className="stat-value">{n(latest.referringDomains)}</span>
            </li>
            <li className="stat">
              <span className="stat-label">Backlinks</span>
              <span className="stat-value">{n(latest.totalBacklinks)}</span>
            </li>
            <li className="stat">
              <span className="stat-label">New domains, 30 days</span>
              <span className="stat-value">{n(latest.newDomains30)}</span>
            </li>
            <li className="stat">
              <span className="stat-label">Lost domains, 30 days</span>
              <span className="stat-value">{n(latest.lostDomains30)}</span>
            </li>
          </ul>
          {history.length > 0 && (
            <>
              <h4>Referring domains over time</h4>
              <table className="responsive">
                <thead>
                  <tr>
                    <th scope="col">Snapshot</th>
                    <th scope="col">Referring domains</th>
                    <th scope="col">Backlinks</th>
                    <th scope="col">New / lost (30 days)</th>
                  </tr>
                </thead>
                <tbody>
                  {history.slice(-12).map((s) => (
                    <tr key={s.date}>
                      <td data-label="Snapshot">{formatDay(s.date)}</td>
                      <td data-label="Referring domains">
                        {n(s.referringDomains)}
                        <span className="vis-meter" aria-hidden="true">
                          <span
                            style={{
                              width: `${(s.referringDomains / max) * 100}%`,
                            }}
                          />
                        </span>
                      </td>
                      <td data-label="Backlinks">{n(s.totalBacklinks)}</td>
                      <td data-label="New / lost (30 days)">
                        {n(s.newDomains30)} / {n(s.lostDomains30)}
                      </td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </>
          )}
          <h4>Top referring domains</h4>
          <DomainTable
            rows={latest.top}
            empty="DataForSEO returned no referring domains."
          />
          <h4>New in the last 30 days</h4>
          <DomainTable
            rows={latest.newest}
            empty="No new referring domains in the last 30 days."
          />
          <h4>Lost in the last 30 days</h4>
          <DomainTable
            rows={latest.lost}
            lost
            empty="No referring domains lost in the last 30 days."
          />
          <h4>Worth a look</h4>
          <p className="small muted">
            Domains with a spam score of {d.reviewThreshold} or more. A high
            score is a hint, not proof, and Google usually ignores poor links
            without help. This is advice only: nothing is disavowed for you.
          </p>
          <DomainTable
            rows={latest.review}
            empty="No domains at or above that spam score."
          />
          {latest.review.length > 0 && (
            <div className="row">
              <button type="button" className="secondary" onClick={makeFile}>
                Make a disavow file (only if you're sure)
              </button>
            </div>
          )}
          {disavow && (
            <div className="field">
              <label htmlFor="bl-disavow">
                Disavow file. Only upload it to Google if you're sure these
                links are paid or spam.
              </label>
              <textarea id="bl-disavow" readOnly rows={6} value={disavow} />
            </div>
          )}
        </>
      )}
    </section>
  );
}
