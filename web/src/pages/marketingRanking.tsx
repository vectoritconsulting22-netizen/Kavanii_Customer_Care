// The ranking check card and the internal link advice on one content item's page.
import { useState } from "react";
import { errorMessage, formatDate } from "../api";
import { ErrorText, Skeleton, useLoad } from "./marketingShared";
import {
  getRanking,
  runRankingCheck,
  type RankingPanelData,
} from "./rankingApi";

function scoreTone(score: number) {
  return score >= 80 ? "ok" : score >= 55 ? "warn" : "bad";
}

/** A score out of 100 with its fixes. Advice only: it never blocks approval. */
export function RankingScore({
  score,
  comparisonUsed,
}: {
  score: number;
  comparisonUsed: boolean;
}) {
  return (
    <span
      className={`badge ${scoreTone(score)}`}
      title={
        comparisonUsed ? "Compared with the top results" : "On-page checks only"
      }
    >
      {score}/100{comparisonUsed ? "" : " (on-page)"}
    </span>
  );
}

export function RankingCheckCard({
  itemId,
  manage,
  editable,
  version,
}: {
  itemId: string;
  manage: boolean;
  editable: boolean;
  version: number;
}) {
  const { data, setData, error } = useLoad(
    () => getRanking(itemId),
    [itemId, version],
  );
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState<string | null>(null);
  const [keyword, setKeyword] = useState("");

  if (error) return <ErrorText error={error} />;
  if (!data) return <Skeleton rows={3} label="Loading ranking check…" />;
  if (!data.supported && !data.advice) return null;

  async function run(d: RankingPanelData) {
    setBusy(true);
    setProblem(null);
    try {
      setData(
        await runRankingCheck(itemId, d.keyword ? undefined : keyword.trim()),
      );
    } catch (e) {
      setProblem(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  const check = data.check;
  return (
    <>
      {data.supported && (
        <div className="card">
          <h3 className="st-card-title">Ranking check</h3>
          <p className="muted small">
            How this draft compares with what already ranks on Google Australia.{" "}
            {data.note}
          </p>
          {!data.connected && (
            <p className="notice small">
              DataForSEO isn’t connected, so only the draft’s own on-page checks
              run. Connect it in Admin → Settings to compare with the top 10
              results.
            </p>
          )}
          {manage && (
            <div className="row">
              {!data.keyword && (
                <input
                  type="text"
                  aria-label="Keyword to check"
                  placeholder="Target keyword, for example appointment reminders"
                  maxLength={200}
                  value={keyword}
                  onChange={(e) => setKeyword(e.target.value)}
                />
              )}
              <button
                type="button"
                className="primary"
                disabled={
                  busy || (!data.keyword && keyword.trim() === "") || !editable
                }
                onClick={() => void run(data)}
              >
                {busy
                  ? "Checking…"
                  : check
                    ? "Run it again"
                    : "Run ranking check"}
              </button>
            </div>
          )}
          {problem && <ErrorText error={problem} />}
          {check && (
            <>
              <p>
                <RankingScore
                  score={check.score}
                  comparisonUsed={check.comparisonUsed}
                />{" "}
                for “{check.keyword}”{" "}
                <span className="muted small">
                  {check.auto
                    ? "Checked automatically"
                    : `Checked by ${check.checkedBy}`}
                  , {formatDate(check.checkedUtc)}.
                </span>
              </p>
              {check.stale && (
                <p className="notice small">
                  The draft has changed since this check. Run it again for a
                  current score.
                </p>
              )}
              {check.comparisonNote && (
                <p className="muted small">{check.comparisonNote}</p>
              )}
              {check.fixes.length > 0 ? (
                <>
                  <h4 className="st-subhead">Fixes</h4>
                  <ul>
                    {check.fixes.map((f) => (
                      <li key={f.key}>
                        <strong>{f.text}</strong>
                        <br />
                        <span className="muted small">{f.why}</span>
                      </li>
                    ))}
                  </ul>
                </>
              ) : (
                <p className="muted small">Nothing to fix.</p>
              )}
              {check.compare && (
                <>
                  <h4 className="st-subhead">Compared with the top results</h4>
                  <p className="small">
                    {check.compare.pagesRead} top pages read
                    {check.compare.pagesSkipped > 0
                      ? ` (${check.compare.pagesSkipped} couldn’t be read)`
                      : ""}
                    . Middle length about {check.compare.medianWords ?? "?"}{" "}
                    words; this draft has {check.compare.draftWords}.{" "}
                    {check.compare.faqPages} of {check.compare.pagesRead} have a
                    FAQ.
                  </p>
                  {check.compare.topics.length > 0 && (
                    <p className="small">
                      Common topics: {check.compare.topics.join(", ")}.
                      {check.compare.missing.length > 0 && (
                        <>
                          {" "}
                          Not yet covered: {check.compare.missing.join(", ")}.
                        </>
                      )}
                    </p>
                  )}
                  <p className="muted small">
                    From DataForSEO on {formatDate(check.compare.fetchedUtc)}
                    {check.compare.cached
                      ? ` (kept for ${data.cacheDays} days, so no new request)`
                      : ""}
                    . This month: {data.comparisonsThisMonth} of{" "}
                    {data.comparisonLimit} comparisons.
                  </p>
                </>
              )}
              <details>
                <summary className="small">All checks</summary>
                <ul className="small">
                  {check.checks.map((c) => (
                    <li key={c.key}>
                      {c.ok ? "✓" : "✗"} {c.label}: {c.detail} ({c.earned}/
                      {c.points})
                    </li>
                  ))}
                </ul>
              </details>
            </>
          )}
        </div>
      )}
      {data.advice && (
        <div className="card">
          <h3 className="st-card-title">Internal links</h3>
          <p className="small">
            {data.advice.internalLinks >= data.advice.wanted
              ? `Links to ${data.advice.internalLinks} pages on our site.`
              : `Links to ${data.advice.internalLinks} page${data.advice.internalLinks === 1 ? "" : "s"} on our site. Aim for at least ${data.advice.wanted}.`}
          </p>
          {data.advice.listed.length > 0 && (
            <ul className="small">
              {data.advice.listed.map((l) => (
                <li key={l}>{l}</li>
              ))}
            </ul>
          )}
          <h4 className="st-subhead">Older pages that should link here</h4>
          {data.advice.backlinks.length === 0 ? (
            <p className="muted small">No related pages found yet.</p>
          ) : (
            <ul className="small">
              {data.advice.backlinks.map((b) => (
                <li key={b.url}>
                  <a href={b.url} target="_blank" rel="noreferrer">
                    {b.title}
                  </a>
                  : link the words “{b.anchor}” to this article.{" "}
                  <span className="muted">{b.reason}</span>
                </li>
              ))}
            </ul>
          )}
          <p className="muted small">{data.advice.note}</p>
        </div>
      )}
    </>
  );
}
