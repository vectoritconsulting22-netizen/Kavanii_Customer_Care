// The strategy planner: channel mix and cost from attribution, against the growth target and ad spend, with
// rule-based budget suggestions; and a month calendar of scheduled content, campaigns and A/B tests.
import { useState } from "react";
import { formatDay } from "../api";
import { adPlatformLabels, formatDollars } from "./marketingEngageApi";
import {
  getCalendar,
  getStrategy,
  type CalendarEntry,
  type StrategyView,
} from "./marketingGrowthApi";
import { EmptyState, ErrorText, Skeleton, useLoad } from "./marketingShared";

const confidenceTone = { high: "ok", medium: "warn", low: "neutral" } as const;
const money = (cents: number) => formatDollars(cents / 100);

export function StrategyTab() {
  const load = useLoad(() => getStrategy(), []);
  if (load.error && !load.data) return <ErrorText error={load.error} />;
  if (!load.data)
    return (
      <Skeleton
        rows={5}
        variant="table"
        label="Loading the strategy planner…"
      />
    );
  return (
    <div className="stack">
      <StrategyScreen data={load.data} />
      <Calendar />
    </div>
  );
}

function StrategyScreen({ data }: { data: StrategyView }) {
  return (
    <section aria-labelledby="st-title" className="stack">
      <div className="gx-section-head">
        <div>
          <h2 id="st-title">Strategy planner</h2>
          <p>
            Where new customers came from and what they cost,{" "}
            {formatDay(data.from)} to {formatDay(data.to)}.
          </p>
        </div>
      </div>

      {data.target && (
        <div className="card">
          <p>
            Target:{" "}
            <strong>
              {data.target.targetCustomers.toLocaleString("en-AU")}
            </strong>{" "}
            customers by {formatDay(data.target.targetDate)} (
            {data.target.activeCustomers.toLocaleString("en-AU")} now). Needed:{" "}
            <strong>{data.target.neededPerMonth.toFixed(1)}</strong> new
            customers a month; at today’s pace:{" "}
            <strong>{data.target.atPacePerMonth.toFixed(1)}</strong>.{" "}
            <a href="#/marketing/target">Growth target</a>
          </p>
        </div>
      )}

      <div className="card stack" aria-labelledby="st-suggest">
        <h3 id="st-suggest">Suggestions</h3>
        <p className="small muted">
          Rule-based suggestions from the numbers below. Nothing moves money on
          its own.
        </p>
        {data.suggestions.length === 0 ? (
          <EmptyState
            icon="check"
            title="No suggestions"
            text="There isn’t enough spend or attributed customers to suggest a change yet."
          />
        ) : (
          <ul className="stack">
            {data.suggestions.map((s) => (
              <li key={s.key}>
                <strong>Suggestion: {s.title}</strong>{" "}
                <span className={`badge ${confidenceTone[s.confidence]}`}>
                  {s.confidence} confidence
                </span>
                <p>{s.explanation}</p>
                <p className="small muted">
                  {s.evidence}
                  {s.monthlyAmount != null &&
                    ` Amount: about ${formatDollars(s.monthlyAmount)} a month (estimate).`}
                </p>
              </li>
            ))}
          </ul>
        )}
      </div>

      <div className="card">
        <h3>Channel mix</h3>
        <table className="responsive">
          <thead>
            <tr>
              <th scope="col">Channel</th>
              <th scope="col">Leads</th>
              <th scope="col">Customers</th>
              <th scope="col">MRR won</th>
              <th scope="col">Ad spend</th>
              <th scope="col">Cost per customer</th>
            </tr>
          </thead>
          <tbody>
            {data.channels.map((c) => (
              <tr key={c.key}>
                <th scope="row" data-label="Channel">
                  {c.label}
                </th>
                <td data-label="Leads">
                  {c.leads}{" "}
                  <span className="muted small">({c.leadShare}%)</span>
                </td>
                <td data-label="Customers">
                  {c.customers}{" "}
                  <span className="muted small">({c.customerShare}%)</span>
                </td>
                <td data-label="MRR won">{money(c.mrrCents)}</td>
                <td data-label="Ad spend">
                  {c.spend > 0 ? formatDollars(c.spend) : "—"}
                </td>
                <td data-label="Cost per customer">
                  {formatDollars(c.cacDollars)}
                </td>
              </tr>
            ))}
          </tbody>
        </table>
        {data.spendByPlatform.length > 0 && (
          <p className="small muted">
            Ad spend by platform:{" "}
            {data.spendByPlatform
              .map(
                (p) =>
                  `${adPlatformLabels[p.platform] ?? p.platform} ${formatDollars(p.spend)}`,
              )
              .join(" · ")}
          </p>
        )}
      </div>

      <ul className="small muted">
        {data.notes.map((n) => (
          <li key={n}>{n}</li>
        ))}
      </ul>
    </section>
  );
}

const kindLabels: Record<CalendarEntry["kind"], string> = {
  content: "Content",
  "campaign-start": "Campaign",
  "campaign-end": "Campaign",
  "ab-test": "A/B test",
};

function thisMonth() {
  const d = new Date();
  return `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, "0")}`;
}

function shift(month: string, by: number) {
  const [y, m] = month.split("-").map(Number);
  const d = new Date(y, m - 1 + by, 1);
  return `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, "0")}`;
}

function Calendar() {
  const [month, setMonth] = useState(thisMonth);
  const load = useLoad(() => getCalendar(month), [month]);
  const label = new Date(`${month}-01T00:00:00`).toLocaleDateString("en-AU", {
    month: "long",
    year: "numeric",
  });
  const byDay = new Map<string, CalendarEntry[]>();
  for (const e of load.data?.entries ?? [])
    byDay.set(e.date, [...(byDay.get(e.date) ?? []), e]);

  return (
    <section aria-labelledby="cal-title" className="card stack">
      <div className="row wrap gap" style={{ justifyContent: "space-between" }}>
        <h3 id="cal-title">Marketing calendar, {label}</h3>
        <div className="row gap">
          <button
            type="button"
            className="secondary"
            onClick={() => setMonth((m) => shift(m, -1))}
          >
            Previous month
          </button>
          <button
            type="button"
            className="secondary"
            onClick={() => setMonth((m) => shift(m, 1))}
          >
            Next month
          </button>
        </div>
      </div>
      <ErrorText error={load.error} />
      {!load.data ? (
        <Skeleton rows={3} label="Loading the calendar…" />
      ) : load.data.entries.length === 0 ? (
        <EmptyState
          icon="clock"
          title="Nothing scheduled"
          text="Scheduled content, campaign dates and A/B tests appear here."
        />
      ) : (
        <ol className="stack">
          {[...byDay.entries()].map(([day, entries]) => (
            <li key={day}>
              <strong>{formatDay(day)}</strong>
              <ul>
                {entries.map((e, i) => (
                  <li key={i}>
                    <span className="badge neutral">{kindLabels[e.kind]}</span>{" "}
                    {e.link ? <a href={e.link}>{e.title}</a> : e.title}
                    {e.channel && (
                      <span className="muted small"> · {e.channel}</span>
                    )}
                    <span className="muted small"> · {e.status}</span>
                  </li>
                ))}
              </ul>
            </li>
          ))}
        </ol>
      )}
    </section>
  );
}
