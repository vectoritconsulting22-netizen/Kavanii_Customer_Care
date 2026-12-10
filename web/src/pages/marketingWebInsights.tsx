// Marketing → Results → Website & chat, and Leads & prospects → Scoring.
// Charts are plain HTML: one series each in the accent colour (no colour legend needed), a hover/focus tooltip on every
// mark, and every number also readable as text or a table.
import { useMemo, useState, type FormEvent } from 'react';
import { errorMessage, type Me } from '../api';
import { Bars, EmptyState, ErrorText, Skeleton, useLoad } from './marketingShared';
import {
  bandLabel,
  bandTone,
  canEditScoring,
  forgetPerson,
  getScoring,
  getWebChats,
  getWebInsights,
  saveScoring,
  type ChatDrill,
  type ChatRow,
  type CountRow,
  type Kpi,
  type Scoring,
  type WebFilter,
  type WebInsights,
  type WeekRow,
} from './webInsightsApi';
import './marketingDashboard.css';
import './marketingWebInsights.css';

const count = new Intl.NumberFormat('en-AU');

function formatKpi(k: Pick<Kpi, 'format'>, v: number): string {
  if (k.format === 'percent') return `${v.toFixed(1)}%`;
  if (k.format === 'seconds') return v >= 60 ? `${Math.floor(v / 60)} min ${Math.round(v % 60)} s` : `${Math.round(v)} s`;
  return count.format(v);
}

function Change({ now, before }: { now: number; before: number }) {
  if (before === 0)
    return <span className="ed-change muted">{now === 0 ? 'Same as before' : 'None in the previous period'}</span>;
  const pct = Math.round(((now - before) / before) * 100);
  if (pct === 0) return <span className="ed-change muted">Same as the previous period</span>;
  const up = pct > 0;
  return (
    <span className={`ed-change ${up ? 'good' : 'bad'}`}>
      <span aria-hidden="true">{up ? '↑' : '↓'}</span> {up ? 'Up' : 'Down'} {Math.abs(pct)}% on the previous period
    </span>
  );
}

// The states and territories laid out roughly as on a map (a tile map: every state the same size, so small ones count).
const TILES: { key: string; label: string; col: number; row: number }[] = [
  { key: 'WA', label: 'WA', col: 1, row: 2 },
  { key: 'NT', label: 'NT', col: 2, row: 1 },
  { key: 'SA', label: 'SA', col: 2, row: 2 },
  { key: 'QLD', label: 'QLD', col: 3, row: 1 },
  { key: 'NSW', label: 'NSW', col: 3, row: 2 },
  { key: 'ACT', label: 'ACT', col: 4, row: 3 },
  { key: 'VIC', label: 'VIC', col: 3, row: 3 },
  { key: 'TAS', label: 'TAS', col: 3, row: 4 },
];

function StateMap({ states, onPick, picked }: { states: CountRow[]; onPick: (key: string) => void; picked?: string }) {
  const max = Math.max(1, ...states.filter((s) => TILES.some((t) => t.key === s.key)).map((s) => s.count));
  const [showTable, setShowTable] = useState(false);
  const extra = states.filter((s) => !TILES.some((t) => t.key === s.key));
  return (
    <div>
      <div className="wi-map" role="group" aria-label="Visits by state and territory">
        {TILES.map((t) => {
          const s = states.find((x) => x.key === t.key);
          const n = s?.count ?? 0;
          // One hue, light to dark, by share of the busiest state; empty states stay plain.
          const strength = n === 0 ? 0 : 12 + Math.round((n / max) * 70);
          const tip = `${t.label}: ${count.format(n)} visits, ${count.format(s?.chats ?? 0)} chats, ${count.format(s?.leads ?? 0)} leads`;
          return (
            <button
              key={t.key}
              type="button"
              className={`wi-tile${picked === t.key ? ' picked' : ''}${strength > 55 ? ' dark' : ''}`}
              style={{ gridColumn: t.col, gridRow: t.row, ['--wi-strength' as string]: `${strength}%` }}
              title={tip}
              aria-label={tip}
              aria-pressed={picked === t.key}
              onClick={() => onPick(t.key)}
            >
              <span className="wi-tile-name">{t.label}</span>
              <span className="wi-tile-num">{count.format(n)}</span>
            </button>
          );
        })}
      </div>
      <p className="muted small">
        Darker means more visits. Choose a state to filter the whole page.{' '}
        {extra.map((e) => `${e.label}: ${count.format(e.count)}`).join(' · ')}{' '}
        <button type="button" className="link-button" onClick={() => setShowTable((v) => !v)}>
          {showTable ? 'Hide table' : 'Show as a table'}
        </button>
      </p>
      {showTable && (
        <table className="compact">
          <thead>
            <tr>
              <th>State</th>
              <th className="num">Visits</th>
              <th className="num">Chats</th>
              <th className="num">Leads</th>
            </tr>
          </thead>
          <tbody>
            {states.map((s) => (
              <tr key={s.key}>
                <td>{s.label}</td>
                <td className="num">{count.format(s.count)}</td>
                <td className="num">{s.chats == null ? '—' : count.format(s.chats)}</td>
                <td className="num">{s.leads == null ? '—' : count.format(s.leads)}</td>
              </tr>
            ))}
          </tbody>
        </table>
      )}
    </div>
  );
}

/** Chats per week as columns, with the part that became a lead shown darker inside each column. */
function Weeks({ weeks }: { weeks: WeekRow[] }) {
  const max = Math.max(1, ...weeks.map((w) => w.chats));
  if (weeks.every((w) => w.chats === 0)) return <p className="muted">No website chats in this period.</p>;
  return (
    <figure className="wi-weeks-figure">
      <ul className="wi-legend" aria-label="Legend">
        <li>
          <span className="wi-key wi-key-chats" aria-hidden="true" /> Chats
        </li>
        <li>
          <span className="wi-key wi-key-leads" aria-hidden="true" /> Became leads
        </li>
      </ul>
      <ol className="wi-weeks" aria-label="Website chats per week">
        {weeks.map((w) => {
          const label = new Date(w.weekStart).toLocaleDateString('en-AU', { day: 'numeric', month: 'short' });
          const tip = `Week of ${label}: ${w.chats} chats, ${w.leads} became leads, ${count.format(w.sessions)} visits`;
          return (
            <li key={w.weekStart} title={tip} aria-label={tip} tabIndex={0}>
              <span className="wi-col" style={{ height: `${(w.chats / max) * 100}%` }}>
                {w.leads > 0 && <span className="wi-col-leads" style={{ height: `${(w.leads / Math.max(1, w.chats)) * 100}%` }} />}
              </span>
              <span className="wi-col-label">{label}</span>
            </li>
          );
        })}
      </ol>
    </figure>
  );
}

function Clickable({
  rows,
  label,
  onPick,
  note,
}: {
  rows: CountRow[];
  label: string;
  onPick?: (row: CountRow) => void;
  note?: (row: CountRow) => string | undefined;
}) {
  if (rows.length === 0) return <p className="muted">Nothing yet for this period.</p>;
  return (
    <>
      <Bars label={label} rows={rows.map((r) => ({ key: r.label, value: r.count, note: note?.(r) }))} format={(n) => count.format(n)} />
      {onPick && (
        <p className="wi-picks">
          {rows.map((r) => (
            <button key={r.key} type="button" className="link-button" onClick={() => onPick(r)}>
              {r.label}
            </button>
          ))}
        </p>
      )}
    </>
  );
}

function ChatList({ chats }: { chats: ChatRow[] }) {
  if (chats.length === 0) return <p className="muted">No chats match.</p>;
  return (
    <ul className="wi-chats">
      {chats.map((c) => (
        <li key={c.chatId}>
          <div className="wi-chat-head">
            <a href={`#/support/tickets/${c.ticketId}`}>Chat {c.number}</a>
            <span className="muted small">{new Date(c.startedUtc).toLocaleString('en-AU')}</span>
            <span className="badge neutral">{c.outcomeLabel}</span>
            {c.practiceType && <span className="badge neutral">{c.practiceTypeLabel}</span>}
            {c.leadId && (
              <a className={`badge ${bandTone(c.leadBand)}`} href={`#/marketing/leads/${c.leadId}`}>
                {bandLabel(c.leadBand) ?? 'Lead'} lead{c.leadScore != null ? ` · ${c.leadScore}` : ''}
              </a>
            )}
            {c.aiSummary && <span className="muted small">AI summary</span>}
          </div>
          {c.summary && <p>{c.summary}</p>}
          {c.missedOpportunity && (
            <p className="wi-missed">
              <strong>Missed:</strong> {c.missedOpportunity}
            </p>
          )}
          {c.nextStep && (
            <p className="muted small">
              <strong>Next:</strong> {c.nextStep}
            </p>
          )}
        </li>
      ))}
    </ul>
  );
}

export function WebInsightsTab({ me }: { me: Me }) {
  const [filter, setFilter] = useState<WebFilter>({ days: 30 });
  const data = useLoad(() => getWebInsights(filter), [JSON.stringify(filter)]);
  const [drill, setDrill] = useState<{ title: string; drill: ChatDrill } | null>(null);
  const drilled = useLoad(
    () => (drill ? getWebChats(filter, drill.drill) : Promise.resolve(null)),
    [JSON.stringify(filter), JSON.stringify(drill)],
  );
  const d = data.data;
  const set = (patch: Partial<WebFilter>) => {
    setFilter((f) => ({ ...f, ...patch }));
    setDrill(null);
  };

  return (
    <section className="wi" aria-label="Website and chat">
      <form className="wi-filters" onSubmit={(e) => e.preventDefault()} aria-label="Filters">
        <label>
          Period
          <select value={filter.days} onChange={(e) => set({ days: Number(e.target.value) })}>
            <option value={7}>Last 7 days</option>
            <option value={30}>Last 30 days</option>
            <option value={90}>Last 90 days</option>
            <option value={365}>Last 12 months</option>
          </select>
        </label>
        <label>
          Source
          <select value={filter.channel ?? ''} onChange={(e) => set({ channel: e.target.value || undefined })}>
            <option value="">All sources</option>
            {(d?.channels ?? []).map((c) => (
              <option key={c.key} value={c.key}>
                {c.label}
              </option>
            ))}
          </select>
        </label>
        <label>
          Device
          <select value={filter.device ?? ''} onChange={(e) => set({ device: e.target.value || undefined })}>
            <option value="">All devices</option>
            <option value="desktop">Desktop</option>
            <option value="mobile">Mobile</option>
            <option value="tablet">Tablet</option>
          </select>
        </label>
        <label>
          Practice type
          <select value={filter.practiceType ?? ''} onChange={(e) => set({ practiceType: e.target.value || undefined })}>
            <option value="">All types</option>
            {(d?.practiceTypes ?? []).filter((t) => t.key !== 'unknown').map((t) => (
              <option key={t.key} value={t.key}>
                {t.label}
              </option>
            ))}
          </select>
        </label>
        {filter.region && (
          <button type="button" className="secondary" onClick={() => set({ region: undefined })}>
            {filter.region} only: show all states
          </button>
        )}
      </form>

      <ErrorText error={data.error} />
      {!d && !data.error && <Skeleton variant="cards" rows={6} />}
      {d && <Dashboard d={d} filter={filter} set={set} openDrill={(title, x) => setDrill({ title, drill: x })} />}

      {drill && (
        <section className="card" aria-label={drill.title}>
          <div className="wi-drill-head">
            <h3>{drill.title}</h3>
            <button type="button" className="secondary" onClick={() => setDrill(null)}>
              Close
            </button>
          </div>
          <ErrorText error={drilled.error} />
          {!drilled.data && !drilled.error && <Skeleton rows={3} />}
          {drilled.data && (
            <>
              <p className="muted small">
                {drilled.data.total} chat{drilled.data.total === 1 ? '' : 's'}
                {drilled.data.total > drilled.data.chats.length ? ` (newest ${drilled.data.chats.length} shown)` : ''}
              </p>
              <ChatList chats={drilled.data.chats} />
            </>
          )}
        </section>
      )}

      {canEditScoring(me) && <ForgetPerson />}
    </section>
  );
}

function Dashboard({
  d,
  filter,
  set,
  openDrill,
}: {
  d: WebInsights;
  filter: WebFilter;
  set: (p: Partial<WebFilter>) => void;
  openDrill: (title: string, drill: ChatDrill) => void;
}) {
  const totalBands = d.bands.reduce((n, b) => n + b.count, 0);
  return (
    <>
      {!d.tracking && (
        <p className="notice">
          Website visits aren't being counted (Support → Website chat → Privacy and tracking). Chats are still summarised.
        </p>
      )}
      <ul className="ed-kpis wi-kpis" aria-label="Key numbers for the period">
        {d.kpis.map((k) => (
          <li key={k.key}>
            <div className="ed-kpi">
              <span className="ed-kpi-label">{k.label}</span>
              <strong>{formatKpi(k, k.value)}</strong>
              {k.key === 'hot' ? <span className="ed-change muted">Open leads from the website or chat</span> : <Change now={k.value} before={k.previous} />}
            </div>
          </li>
        ))}
      </ul>

      {d.suggestions.length > 0 && (
        <section className="card" aria-label="What to do">
          <h3>What to do</h3>
          <ul className="wi-suggestions">
            {d.suggestions.map((s) => (
              <li key={s.action}>
                <span className={`badge ${s.impact === 'high' ? 'warn' : 'neutral'}`}>{s.impact === 'high' ? 'High impact' : 'Worth doing'}</span>{' '}
                {s.link ? <a href={s.link}>{s.action}</a> : s.action}
                <span className="muted small"> {s.reason}</span>
              </li>
            ))}
          </ul>
        </section>
      )}

      <div className="wi-grid">
        <section className="card" aria-label="Where visitors are">
          <h3>Where visitors are</h3>
          <StateMap states={d.states} picked={filter.region} onPick={(key) => set({ region: filter.region === key ? undefined : key })} />
          <h4>Top cities</h4>
          <Clickable rows={d.cities} label="Visits by city" />
        </section>

        <section className="card" aria-label="From visit to lead">
          <h3>From visit to lead</h3>
          <Bars
            label="Visitors at each step"
            rows={d.funnel.map((f, i) => ({
              key: f.label,
              value: f.count,
              note: i === 0 || d.funnel[0].count === 0 ? undefined : `${((f.count / d.funnel[0].count) * 100).toFixed(1)}%`,
            }))}
            format={(n) => count.format(n)}
          />
          <h4>Website chats per week</h4>
          <Weeks weeks={d.weeks} />
        </section>

        <section className="card" aria-label="Where visits come from">
          <h3>Where visits come from</h3>
          {d.channels.length === 0 ? (
            <p className="muted">No visits in this period.</p>
          ) : (
            <table className="compact">
              <thead>
                <tr>
                  <th>Source</th>
                  <th className="num">Visits</th>
                  <th className="num">Chats</th>
                  <th className="num">Leads</th>
                </tr>
              </thead>
              <tbody>
                {d.channels.map((c) => (
                  <tr key={c.key}>
                    <td>
                      <button type="button" className="link-button" onClick={() => set({ channel: c.key })}>
                        {c.label}
                      </button>
                    </td>
                    <td className="num">{count.format(c.count)}</td>
                    <td className="num">{count.format(c.chats ?? 0)}</td>
                    <td className="num">{count.format(c.leads ?? 0)}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          )}
          {d.campaigns.length > 0 && (
            <>
              <h4>Campaigns</h4>
              <Clickable rows={d.campaigns} label="Visits by campaign" note={(r) => (r.leads ? `${r.leads} leads` : undefined)} />
            </>
          )}
          <h4>Landing pages</h4>
          <Clickable rows={d.landing} label="Visits by landing page" note={(r) => (r.chats ? `${r.chats} chats` : undefined)} />
          <h4>Devices</h4>
          <Clickable rows={d.devices} label="Visits by device" />
        </section>

        <section className="card" aria-label="Who is chatting">
          <h3>Who is chatting</h3>
          <h4>Practice types</h4>
          <Clickable
            rows={d.practiceTypes}
            label="Chats by practice type"
            note={(r) => (r.leads ? `${r.leads} leads` : undefined)}
            onPick={(r) => openDrill(`Chats: ${r.label}`, { practiceType: r.key })}
          />
          <h4>Outcome</h4>
          <Clickable rows={d.outcomes} label="Chats by outcome" onPick={(r) => openDrill(`Chats: ${r.label}`, { outcome: r.key })} />
          <h4>Leads from chat, by band</h4>
          {totalBands === 0 ? (
            <p className="muted">No chat leads in this period.</p>
          ) : (
            <p className="wi-bands">
              {d.bands.map((b) => (
                <span key={b.key} className={`badge ${bandTone(b.key)}`}>
                  {b.label}: {b.count}
                </span>
              ))}
            </p>
          )}
        </section>

        <section className="card" aria-label="What they ask about">
          <h3>What they ask about</h3>
          <Clickable rows={d.features} label="Features asked about" onPick={(r) => openDrill(`Asked about ${r.label.toLowerCase()}`, { feature: r.key })} />
          <h4>Software they use now</h4>
          <Clickable rows={d.competitors} label="Software in use" onPick={(r) => openDrill(`Uses ${r.label}`, { competitor: r.key })} />
          <h4>What's not working for them</h4>
          <Clickable rows={d.pains} label="Pain points" onPick={(r) => openDrill(`Pain point: ${r.label}`, { pain: r.key })} />
        </section>
      </div>

      <section className="card" aria-label="Missed opportunities">
        <div className="wi-drill-head">
          <h3>Missed opportunities</h3>
          {d.missed.length > 0 && (
            <button type="button" className="secondary" onClick={() => openDrill('Missed opportunities', { missed: true })}>
              See all
            </button>
          )}
        </div>
        {!d.aiSummaries && <p className="muted small">Summaries come from Kavanii's rules (AI summaries are off or not connected).</p>}
        {d.missed.length === 0 ? (
          <EmptyState icon="check" title="Nothing missed" text="Sales chats in this period were picked up or booked." />
        ) : (
          <ChatList chats={d.missed} />
        )}
      </section>
    </>
  );
}

function ForgetPerson() {
  const [email, setEmail] = useState('');
  const [result, setResult] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  async function submit(e: FormEvent) {
    e.preventDefault();
    setBusy(true);
    try {
      const r = await forgetPerson(email.trim());
      setResult(
        `Done: ${r.chats} chat${r.chats === 1 ? '' : 's'} cleared, ${r.visits} visits and ${r.visitors} remembered visitor records deleted.` +
          (r.leadIds.length ? ` ${r.leadIds.length} lead${r.leadIds.length === 1 ? '' : 's'} with this email: delete or update them in Leads.` : ''),
      );
      setEmail('');
    } catch (err) {
      setResult(errorMessage(err));
    } finally {
      setBusy(false);
    }
  }
  return (
    <details className="card">
      <summary>Privacy request: forget a person</summary>
      <p className="muted small">
        Removes the person's details and messages from their website chats, and deletes the visits linked to them. Leads are
        kept for you to delete or update, as they may hold more than the website gave us.
      </p>
      <form className="wi-forget" onSubmit={submit}>
        <label>
          Their email
          <input type="email" value={email} onChange={(e) => setEmail(e.target.value)} required maxLength={256} />
        </label>
        <button type="submit" disabled={busy || !email.trim()}>
          Forget this person
        </button>
      </form>
      {result && (
        <p role="status" className="notice">
          {result}
        </p>
      )}
    </details>
  );
}

// ---------- Scoring ----------

export function ScoringTab({ me }: { me: Me }) {
  const scoring = useLoad(getScoring, []);
  if (scoring.error) return <ErrorText error={scoring.error} />;
  if (!scoring.data) return <Skeleton rows={6} />;
  return <ScoringForm key={JSON.stringify(scoring.data)} s={scoring.data} canEdit={canEditScoring(me) && scoring.data.canEdit} onSaved={scoring.setData} />;
}

function ScoringForm({ s, canEdit, onSaved }: { s: Scoring; canEdit: boolean; onSaved: (s: Scoring) => void }) {
  const [weights, setWeights] = useState<Record<string, number>>(() => Object.fromEntries(s.weights.map((w) => [w.key, w.value])));
  const [hotAt, setHotAt] = useState(s.hotAt);
  const [warmAt, setWarmAt] = useState(s.warmAt);
  const [cooldown, setCooldown] = useState(s.cooldownDays);
  const [alerts, setAlerts] = useState(s.alerts);
  const [busy, setBusy] = useState(false);
  const [message, setMessage] = useState<string | null>(null);
  const groups = useMemo(() => [...new Set(s.weights.map((w) => w.group))], [s.weights]);
  const total = s.hot + s.warm + s.cold;

  async function save(e: FormEvent) {
    e.preventDefault();
    setBusy(true);
    setMessage(null);
    try {
      const saved = await saveScoring({ weights, hotAt, warmAt, cooldownDays: cooldown, alerts });
      setMessage('Saved. Every open lead has been re-scored.');
      onSaved(saved);
    } catch (err) {
      setMessage(errorMessage(err));
    } finally {
      setBusy(false);
    }
  }

  return (
    <form className="wi-scoring" onSubmit={save}>
      <section className="card" aria-label="Bands">
        <h3>Hot, warm and cold</h3>
        <p className="muted">
          A lead's score (0 to 100) puts it in a band. When a lead becomes hot, its owner (or Sales, if it has none) gets a
          task and an email.
        </p>
        <p className="wi-bands">
          <span className="badge ok">Hot: {s.hot}</span> <span className="badge warn">Warm: {s.warm}</span>{' '}
          <span className="badge neutral">Cold: {s.cold}</span> <span className="muted small">{total} open leads now</span>
        </p>
        <div className="wi-row">
          <label>
            Hot from
            <input type="number" min={2} max={100} value={hotAt} disabled={!canEdit} onChange={(e) => setHotAt(Number(e.target.value))} />
          </label>
          <label>
            Warm from
            <input type="number" min={1} max={99} value={warmAt} disabled={!canEdit} onChange={(e) => setWarmAt(Number(e.target.value))} />
          </label>
          <label>
            Alert again after (days)
            <input type="number" min={1} max={90} value={cooldown} disabled={!canEdit} onChange={(e) => setCooldown(Number(e.target.value))} />
          </label>
          <label className="wi-check">
            <input type="checkbox" checked={alerts} disabled={!canEdit} onChange={(e) => setAlerts(e.target.checked)} /> Hot-lead alerts on
          </label>
        </div>
      </section>

      {groups.map((g) => (
        <section key={g} className="card" aria-label={g}>
          <h3>{g}</h3>
          <table className="compact">
            <thead>
              <tr>
                <th>Signal</th>
                <th className="num">Points</th>
                <th className="num">Default</th>
              </tr>
            </thead>
            <tbody>
              {s.weights
                .filter((w) => w.group === g)
                .map((w) => (
                  <tr key={w.key}>
                    <td>
                      <label htmlFor={`w-${w.key}`}>{w.label}</label>
                      {w.help && <div className="muted small">{w.help}</div>}
                    </td>
                    <td className="num">
                      <input
                        id={`w-${w.key}`}
                        className="wi-points"
                        type="number"
                        min={0}
                        max={s.max}
                        value={weights[w.key]}
                        disabled={!canEdit}
                        onChange={(e) => setWeights({ ...weights, [w.key]: Number(e.target.value) })}
                      />
                    </td>
                    <td className="num muted">{w.default}</td>
                  </tr>
                ))}
            </tbody>
          </table>
        </section>
      ))}

      {canEdit ? (
        <div className="wi-row">
          <button type="submit" disabled={busy}>
            {busy ? 'Saving…' : 'Save and re-score'}
          </button>
          <button
            type="button"
            className="secondary"
            disabled={busy}
            onClick={() => {
              setWeights(Object.fromEntries(s.weights.map((w) => [w.key, w.default])));
              setHotAt(70);
              setWarmAt(40);
              setCooldown(14);
            }}
          >
            Back to the defaults
          </button>
        </div>
      ) : (
        <p className="muted">Only marketing managers can change the scoring.</p>
      )}
      {message && (
        <p role="status" className="notice">
          {message}
        </p>
      )}
    </form>
  );
}
