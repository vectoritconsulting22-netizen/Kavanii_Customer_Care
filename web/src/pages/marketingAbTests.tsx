// Landing page A/B tests: versions published as their own pages, a split script, and a z-test before any winner.
import { useState, type FormEvent } from "react";
import { errorMessage, formatDate } from "../api";
import {
  createAbTest,
  deleteAbTest,
  deployAbWinner,
  getAbTest,
  listAbTests,
  startAbTest,
  stopAbTest,
  type AbTestDetail,
  type AbVariantInput,
} from "./marketingGrowthApi";
import {
  ConfirmButton,
  EmptyState,
  ErrorText,
  Skeleton,
  useLoad,
} from "./marketingShared";

const statusTone = {
  draft: "neutral",
  running: "ok",
  stopped: "warn",
  completed: "neutral",
} as const;
const pct = (n: number) => `${(n * 100).toFixed(1)}%`;

export function AbTestsTab({ manage, id }: { manage: boolean; id?: string }) {
  if (id) return <AbTestScreen id={id} manage={manage} />;
  return <AbTestList manage={manage} />;
}

function AbTestList({ manage }: { manage: boolean }) {
  const load = useLoad(() => listAbTests(), []);
  const [creating, setCreating] = useState(false);
  if (load.error && !load.data) return <ErrorText error={load.error} />;
  if (!load.data)
    return <Skeleton rows={4} variant="table" label="Loading A/B tests…" />;
  return (
    <section aria-labelledby="ab-title" className="stack">
      <div className="gx-section-head">
        <div>
          <h2 id="ab-title">Landing page A/B tests</h2>
          <p>
            Each version is published as its own page. Visitors are split by a
            cookie, and a winner is only called after enough visitors and a
            statistical test.
          </p>
        </div>
        {manage && !creating && (
          <button type="button" onClick={() => setCreating(true)}>
            New test
          </button>
        )}
      </div>
      {creating && (
        <NewTest
          onCancel={() => setCreating(false)}
          onCreated={(newId) => {
            setCreating(false);
            location.hash = `#/marketing/ab-tests/${newId}`;
          }}
        />
      )}
      {load.data.length === 0 ? (
        <EmptyState
          icon="chart"
          title="No A/B tests yet"
          text="Start one to compare two versions of a landing page."
        />
      ) : (
        <table className="responsive card">
          <thead>
            <tr>
              <th scope="col">Test</th>
              <th scope="col">Status</th>
              <th scope="col">Visitors</th>
              <th scope="col">Result</th>
            </tr>
          </thead>
          <tbody>
            {load.data.map((t) => (
              <tr key={t.id}>
                <th scope="row" data-label="Test">
                  <a href={`#/marketing/ab-tests/${t.id}`}>{t.name}</a>
                  <span className="small muted" style={{ display: "block" }}>
                    /{t.slug} · {t.variants} versions
                  </span>
                </th>
                <td data-label="Status">
                  <span className={`badge ${statusTone[t.status]}`}>
                    {t.status}
                  </span>
                </td>
                <td data-label="Visitors">{t.views.toLocaleString("en-AU")}</td>
                <td data-label="Result">
                  {t.status === "completed" && t.winnerKey
                    ? `Version ${t.winnerKey.toUpperCase()} deployed`
                    : t.summary}
                </td>
              </tr>
            ))}
          </tbody>
        </table>
      )}
    </section>
  );
}

const emptyVariant = (name: string): AbVariantInput => ({
  name,
  title: "",
  description: "",
  body: "",
});

function NewTest({
  onCancel,
  onCreated,
}: {
  onCancel: () => void;
  onCreated: (id: string) => void;
}) {
  const [name, setName] = useState("");
  const [slug, setSlug] = useState("");
  const [hypothesis, setHypothesis] = useState("");
  const [variants, setVariants] = useState<AbVariantInput[]>([
    emptyVariant("Control"),
    emptyVariant("Variant B"),
  ]);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  const update = (i: number, change: Partial<AbVariantInput>) =>
    setVariants((vs) => vs.map((v, j) => (j === i ? { ...v, ...change } : v)));

  async function submit(e: FormEvent) {
    e.preventDefault();
    setBusy(true);
    setError(null);
    try {
      const r = await createAbTest({ name, slug, hypothesis, variants });
      onCreated(r.id);
    } catch (err) {
      setError(errorMessage(err));
    } finally {
      setBusy(false);
    }
  }

  return (
    <form className="card stack" onSubmit={submit} aria-labelledby="ab-new">
      <h3 id="ab-new">New A/B test</h3>
      <div className="row wrap gap">
        <label>
          Name
          <input
            value={name}
            onChange={(e) => setName(e.target.value)}
            maxLength={200}
            required
          />
        </label>
        <label>
          Page address
          <input
            value={slug}
            onChange={(e) => setSlug(e.target.value)}
            placeholder="pricing-offer"
            maxLength={80}
          />
        </label>
      </div>
      <label>
        What you expect to happen
        <input
          value={hypothesis}
          onChange={(e) => setHypothesis(e.target.value)}
          maxLength={1000}
        />
      </label>
      {variants.map((v, i) => (
        <fieldset key={i} className="stack">
          <legend>
            Version {String.fromCharCode(65 + i)}
            {i === 0 ? " (control)" : ""}
          </legend>
          <div className="row wrap gap">
            <label>
              Label
              <input
                value={v.name}
                onChange={(e) => update(i, { name: e.target.value })}
                maxLength={100}
              />
            </label>
            <label>
              Page title
              <input
                value={v.title}
                onChange={(e) => update(i, { title: e.target.value })}
                maxLength={200}
                required
              />
            </label>
            <label>
              Description
              <input
                value={v.description}
                onChange={(e) => update(i, { description: e.target.value })}
                maxLength={300}
              />
            </label>
          </div>
          <label>
            Page text (Markdown, with the lead form)
            <textarea
              value={v.body}
              onChange={(e) => update(i, { body: e.target.value })}
              rows={6}
              required
            />
          </label>
          {i > 1 && (
            <button
              type="button"
              className="secondary"
              onClick={() => setVariants((vs) => vs.filter((_, j) => j !== i))}
            >
              Remove version {String.fromCharCode(65 + i)}
            </button>
          )}
        </fieldset>
      ))}
      {variants.length < 4 && (
        <div>
          <button
            type="button"
            className="secondary"
            onClick={() =>
              setVariants((vs) => [
                ...vs,
                emptyVariant(`Variant ${String.fromCharCode(65 + vs.length)}`),
              ])
            }
          >
            Add a version
          </button>
        </div>
      )}
      <ErrorText error={error} />
      <div className="row gap">
        <button type="submit" disabled={busy}>
          {busy ? "Saving…" : "Save as draft"}
        </button>
        <button type="button" className="secondary" onClick={onCancel}>
          Cancel
        </button>
      </div>
    </form>
  );
}

function AbTestScreen({ id, manage }: { id: string; manage: boolean }) {
  const load = useLoad(() => getAbTest(id), [id]);
  if (load.error && !load.data) return <ErrorText error={load.error} />;
  if (!load.data) return <Skeleton rows={5} label="Loading the test…" />;
  return (
    <AbTestDetailView t={load.data} manage={manage} reload={load.reload} />
  );
}

function AbTestDetailView({
  t,
  manage,
  reload,
}: {
  t: AbTestDetail;
  manage: boolean;
  reload: () => void;
}) {
  const [busy, setBusy] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);

  async function run(
    key: string,
    action: () => Promise<unknown>,
    after?: () => void,
  ) {
    setBusy(key);
    setError(null);
    try {
      await action();
      if (after) after();
      else reload();
    } catch (err) {
      setError(errorMessage(err));
      reload();
    } finally {
      setBusy(null);
    }
  }

  const winner = t.result.winnerKey;
  return (
    <section aria-labelledby="abd-title" className="stack">
      <p>
        <a href="#/marketing/ab-tests">← All A/B tests</a>
      </p>
      <div className="gx-section-head">
        <div>
          <h2 id="abd-title">{t.name}</h2>
          <p>
            <span className={`badge ${statusTone[t.status]}`}>{t.status}</span>{" "}
            /{t.slug}
            {t.startedUtc ? ` · started ${formatDate(t.startedUtc)}` : ""}
            {t.hypothesis ? ` · ${t.hypothesis}` : ""}
          </p>
        </div>
        {manage && (
          <div className="row gap wrap">
            {(t.status === "draft" || t.status === "stopped") && (
              <ConfirmButton
                label={
                  busy === "start"
                    ? "Publishing…"
                    : t.status === "draft"
                      ? "Publish and start"
                      : "Start again"
                }
                question="Publish every version to the website and start splitting visitors?"
                confirmLabel="Publish"
                className="primary"
                disabled={busy !== null}
                onConfirm={() => run("start", () => startAbTest(t.id))}
              />
            )}
            {t.status === "running" && (
              <button
                type="button"
                className="secondary"
                disabled={busy !== null}
                onClick={() => run("stop", () => stopAbTest(t.id))}
              >
                Stop counting
              </button>
            )}
            {(t.status === "running" || t.status === "stopped") && winner && (
              <ConfirmButton
                label={
                  busy === "deploy"
                    ? "Deploying…"
                    : `Deploy version ${winner.toUpperCase()}`
                }
                question={`Republish /${t.slug} with version ${winner.toUpperCase()} and end the test?`}
                confirmLabel="Deploy"
                className="primary"
                disabled={busy !== null}
                onConfirm={() => run("deploy", () => deployAbWinner(t.id))}
              />
            )}
            {t.status === "draft" && (
              <ConfirmButton
                label="Delete draft"
                question="Delete this draft test?"
                confirmLabel="Delete"
                tone="bad"
                disabled={busy !== null}
                onConfirm={() =>
                  run(
                    "delete",
                    () => deleteAbTest(t.id),
                    () => (location.hash = "#/marketing/ab-tests"),
                  )
                }
              />
            )}
          </div>
        )}
      </div>
      <ErrorText error={error ?? t.error} />
      {t.deployedUtc && (
        <p className="notice ok">
          Version {t.winnerKey?.toUpperCase()} deployed by {t.deployedBy} on{" "}
          {formatDate(t.deployedUtc)}.{" "}
          {t.deployChangeUrl && (
            <a href={t.deployChangeUrl} target="_blank" rel="noreferrer">
              See the change
            </a>
          )}
        </p>
      )}

      <div className="card stack">
        <h3>{t.result.summary}</h3>
        <table className="responsive">
          <thead>
            <tr>
              <th scope="col">Version</th>
              <th scope="col">Visitors</th>
              <th scope="col">Form starts</th>
              <th scope="col">Conversions</th>
              <th scope="col">Rate</th>
              <th scope="col">Against the control</th>
            </tr>
          </thead>
          <tbody>
            {t.result.variants.map((s) => {
              const v = t.variants.find((x) => x.key === s.key);
              return (
                <tr key={s.key}>
                  <th scope="row" data-label="Version">
                    {s.key.toUpperCase()} · {v?.name}
                    {v && (
                      <span
                        className="small muted"
                        style={{ display: "block" }}
                      >
                        {v.publishedUrl ? (
                          <a
                            href={v.publishedUrl}
                            target="_blank"
                            rel="noreferrer"
                          >
                            {v.path}
                          </a>
                        ) : (
                          v.path
                        )}
                      </span>
                    )}
                  </th>
                  <td data-label="Visitors">
                    {s.views.toLocaleString("en-AU")}
                  </td>
                  <td data-label="Form starts">
                    {s.formStarts.toLocaleString("en-AU")}
                  </td>
                  <td data-label="Conversions">
                    {s.conversions.toLocaleString("en-AU")}
                  </td>
                  <td data-label="Rate">{pct(s.rate)}</td>
                  <td data-label="Against the control">
                    {s.verdict}
                    {s.lift != null &&
                      ` · ${s.lift >= 0 ? "+" : ""}${(s.lift * 100).toFixed(0)}%`}
                    {s.pValue != null && ` · p = ${s.pValue.toFixed(3)}`}
                  </td>
                </tr>
              );
            })}
          </tbody>
        </table>
      </div>

      {t.scriptTag && (
        <details className="card">
          <summary>The split script</summary>
          <p className="small muted">
            Added to every version when it’s published. To count a conversion
            that isn’t a form send, call
            <code> window.kavaniiAb.convert()</code> on the thank-you step.
          </p>
          <pre className="small">{t.scriptTag}</pre>
        </details>
      )}

      <ul className="small muted">
        {t.notes.map((n) => (
          <li key={n}>{n}</li>
        ))}
      </ul>
    </section>
  );
}
