// AI search visibility → Google AI Overview and AI Mode, checked automatically through DataForSEO. These are what Google
// showed for the search in Australia. ChatGPT, Perplexity and the like are only ever the answers staff paste in by hand.
import { useState } from "react";
import { errorMessage, formatDate, formatDay } from "../api";
import { EmptyState, ErrorText, Skeleton, useLoad } from "./marketingShared";
import {
  checkGoogleAi,
  createGapIdea,
  getGoogleAi,
  type GoogleAiCheck,
  type GoogleAiOverview,
} from "./visibilityGoogleApi";

const pct = (v: number | null) => (v == null ? "—" : `${Math.round(v * 100)}%`);

function Trend({ data }: { data: GoogleAiOverview }) {
  const weeks = data.trend.slice(-12);
  if (weeks.length === 0) return null;
  return (
    <div className="card">
      <h4>Share of voice, by week</h4>
      <p className="small muted">
        Our appearances (named or cited) out of all appearances by us and the
        competitors you track, in answers Google showed. Blank means nobody
        appeared.
      </p>
      <table className="responsive">
        <thead>
          <tr>
            <th scope="col">Week of</th>
            <th scope="col">Checks</th>
            <th scope="col">With an AI answer</th>
            <th scope="col">Kavanii</th>
            <th scope="col">Competitors</th>
            <th scope="col">Share of voice</th>
          </tr>
        </thead>
        <tbody>
          {weeks.map((w) => (
            <tr key={w.week}>
              <td data-label="Week of">{formatDay(w.week)}</td>
              <td data-label="Checks">{w.checks}</td>
              <td data-label="With an AI answer">{w.withOverview}</td>
              <td data-label="Kavanii">{w.ours}</td>
              <td data-label="Competitors">
                {w.competitorAppearances === 0
                  ? "—"
                  : Object.entries(w.competitors)
                      .map(([name, c]) => `${name} ${c}`)
                      .join(", ")}
              </td>
              <td data-label="Share of voice">
                <strong>{pct(w.shareOfVoice)}</strong>
                {w.shareOfVoice != null && (
                  <span className="vis-meter" aria-hidden="true">
                    <span style={{ width: `${w.shareOfVoice * 100}%` }} />
                  </span>
                )}
              </td>
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  );
}

function Check({ c }: { c: GoogleAiCheck }) {
  return (
    <div className="vis-answer">
      <p className="small">
        <strong>{c.sourceLabel}</strong> · {formatDate(c.checkedUtc)}
      </p>
      {!c.hasOverview ? (
        <p className="muted">
          Google didn't show an AI answer for this search.
        </p>
      ) : (
        <>
          <p>
            <span
              className={`badge ${c.kavaniiCited ? "ok" : c.kavaniiMentioned ? "warn" : "bad"}`}
            >
              {c.kavaniiCited
                ? "Kavanii cited"
                : c.kavaniiMentioned
                  ? "Kavanii named, not cited"
                  : "Kavanii absent"}
            </span>{" "}
            {c.competitorsCited.map((n) => (
              <span key={`c${n}`} className="badge neutral">
                {n} cited
              </span>
            ))}{" "}
            {c.competitorsMentioned
              .filter((n) => !c.competitorsCited.includes(n))
              .map((n) => (
                <span key={`m${n}`} className="badge neutral">
                  {n} named
                </span>
              ))}
          </p>
          {c.overviewText && (
            <p className="small" style={{ whiteSpace: "pre-wrap" }}>
              {c.overviewText}
            </p>
          )}
          {c.sources.length > 0 && (
            <>
              <p className="small muted">Sources Google cited</p>
              <ul className="small">
                {c.sources.map((s) => (
                  <li key={s.url}>
                    <a href={s.url} target="_blank" rel="noopener noreferrer">
                      {s.title ?? s.domain}
                    </a>{" "}
                    <span className="muted">{s.domain}</span>
                  </li>
                ))}
              </ul>
            </>
          )}
        </>
      )}
    </div>
  );
}

export function GoogleAiPanel({ manage }: { manage: boolean }) {
  const load = useLoad(() => getGoogleAi(), []);
  const [busy, setBusy] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [note, setNote] = useState<string | null>(null);
  const [open, setOpen] = useState<string | null>(null);
  const d = load.data;

  async function act(key: string, fn: () => Promise<string | null>) {
    setBusy(key);
    setError(null);
    setNote(null);
    try {
      setNote(await fn());
      load.reload();
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(null);
    }
  }

  return (
    <section aria-labelledby="vis-google" className="vis-google">
      <div className="gx-section-head">
        <div>
          <h3 id="vis-google">Google AI Overviews and AI Mode</h3>
          <p>
            Checked automatically once a week with DataForSEO: what Google
            showed in Australia, who it cited, and whether Kavanii or a
            competitor was in it.
          </p>
        </div>
        {manage && d?.connected && (
          <button
            type="button"
            className="secondary"
            disabled={busy !== null}
            onClick={() =>
              act("all", async () => {
                const r = await checkGoogleAi();
                return `${r.checked} checks done.${r.message ? ` ${r.message}` : ""}`;
              })
            }
          >
            {busy === "all" ? "Checking…" : "Check all now"}
          </button>
        )}
      </div>
      <ErrorText error={error ?? load.error} />
      {note && (
        <p className="notice" role="status">
          {note}
        </p>
      )}
      {!d && !load.error && (
        <Skeleton rows={3} variant="cards" label="Loading Google AI checks…" />
      )}
      {d && !d.connected && (
        <EmptyState
          icon="search"
          title="DataForSEO isn't connected"
          text="Connect it under Admin → Settings → DataForSEO and Google's AI answers for your questions are checked every week. Until then, record answers by hand below. Nothing is estimated."
        />
      )}
      {d?.connected && (
        <>
          <p className="small muted">
            {d.note} {d.nextRun} This month: US${d.feature.spentUsd.toFixed(2)}
            {d.feature.limitUsd != null
              ? ` of the US$${d.feature.limitUsd.toFixed(2)} limit`
              : ""}
            .
            {d.lastCheckedUtc
              ? ` Last checked ${formatDate(d.lastCheckedUtc)}.`
              : " Not checked yet."}
          </p>
          <Trend data={d} />
          {d.gap.length > 0 && (
            <div className="card">
              <h4>Sources Google cites where we're absent</h4>
              <p className="small muted">
                Domains cited in the latest answers for our questions, when
                Kavanii wasn't cited. A link or a mention from one of these may
                help. Advice only.
              </p>
              <table className="responsive">
                <thead>
                  <tr>
                    <th scope="col">Domain</th>
                    <th scope="col">Questions</th>
                    <th scope="col">Example</th>
                    <th scope="col">
                      <span className="visually-hidden">Action</span>
                    </th>
                  </tr>
                </thead>
                <tbody>
                  {d.gap.map((g) => (
                    <tr key={g.domain}>
                      <td data-label="Domain">
                        {g.domain}{" "}
                        {g.competitor && (
                          <span className="badge neutral">{g.competitor}</span>
                        )}
                      </td>
                      <td data-label="Questions">{g.prompts}</td>
                      <td data-label="Example" className="small">
                        {g.examplePrompts[0] ?? "—"}
                      </td>
                      <td data-label="Action">
                        {manage &&
                          (g.hasIdea ? (
                            <span className="small muted">
                              Backlink idea added
                            </span>
                          ) : (
                            <button
                              type="button"
                              className="secondary"
                              disabled={busy !== null || !d.canCreateIdea}
                              onClick={() =>
                                act(`gap-${g.domain}`, async () => {
                                  await createGapIdea(g.domain);
                                  return `Added a backlink idea for ${g.domain}. Find it under SEO → Backlinks → Ideas.`;
                                })
                              }
                            >
                              Make a backlink idea
                            </button>
                          ))}
                      </td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          )}
          <div className="card">
            <h4>Latest answer for each question</h4>
            {d.prompts.length === 0 && (
              <p className="muted">Add a question below to start.</p>
            )}
            <ul className="vis-google-list">
              {d.prompts.map((p) => (
                <li key={p.id}>
                  <div className="row">
                    <strong className="grow">{p.text}</strong>
                    {p.latest.length === 0 ? (
                      <span className="small muted">Not checked yet</span>
                    ) : (
                      <span className="small muted">
                        {formatDay(p.latest[0]!.checkedUtc)}
                      </span>
                    )}
                    {p.latest.length > 0 && (
                      <button
                        type="button"
                        className="link"
                        aria-expanded={open === p.id}
                        onClick={() => setOpen(open === p.id ? null : p.id)}
                      >
                        {open === p.id ? "Hide" : "Show"}
                      </button>
                    )}
                    {manage && (
                      <button
                        type="button"
                        className="secondary"
                        disabled={busy !== null}
                        onClick={() =>
                          act(`p-${p.id}`, async () => {
                            const r = await checkGoogleAi(p.id);
                            setOpen(p.id);
                            return `${r.checked} checks done.${r.message ? ` ${r.message}` : ""}`;
                          })
                        }
                      >
                        {busy === `p-${p.id}` ? "Checking…" : "Check now"}
                      </button>
                    )}
                  </div>
                  {open === p.id &&
                    p.latest.map((c) => <Check key={c.id} c={c} />)}
                </li>
              ))}
            </ul>
          </div>
        </>
      )}
    </section>
  );
}
