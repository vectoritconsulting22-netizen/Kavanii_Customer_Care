// Marketing → Results → Live visitors: who's on kavanii.com.au right now, who visited today, and each visit's pages.
// Everyone the website script tracks, whether or not they chat. Approximate location and the network's name only.
import { useEffect, useState } from 'react';
import { errorMessage, type Me } from '../api';
import { EmptyState, ErrorText, Skeleton } from './marketingShared';
import {
  bandLabel,
  bandTone,
  canSeeWebInsights,
  getLiveVisitor,
  getLiveVisitors,
  type LiveVisitor,
  type LiveVisitorDetail,
  type LiveVisitors,
  type VisitEvent,
} from './webInsightsApi';
import './marketingWebInsights.css';
import './marketingLiveVisitors.css';

const REFRESH_MS = 10000;
const time = new Intl.DateTimeFormat('en-AU', { hour: 'numeric', minute: '2-digit' });
const dayTime = new Intl.DateTimeFormat('en-AU', { weekday: 'short', day: 'numeric', month: 'short', hour: 'numeric', minute: '2-digit' });

function ago(iso: string, now: number): string {
  const s = Math.max(0, Math.round((now - Date.parse(iso)) / 1000));
  if (s < 45) return 'just now';
  const m = Math.round(s / 60);
  if (m < 60) return `${m} min ago`;
  const h = Math.floor(m / 60);
  return h < 24 ? `${h} h ${m % 60} min ago` : dayTime.format(new Date(iso));
}

function duration(seconds: number): string {
  if (seconds < 60) return `${seconds} s`;
  const m = Math.floor(seconds / 60);
  return m < 60 ? `${m} min` : `${Math.floor(m / 60)} h ${m % 60} min`;
}

const where = (v: LiveVisitor) =>
  [v.city, v.region, v.country && v.country !== 'AU' ? v.country : null].filter(Boolean).join(', ') ||
  (v.country === 'AU' ? 'Australia' : 'Unknown');

const device = (v: LiveVisitor) =>
  [v.device.charAt(0).toUpperCase() + v.device.slice(1), v.os, v.browser].filter(Boolean).join(' · ');

const cameFrom = (v: LiveVisitor) => [v.channel, v.source && v.source !== v.channel ? v.source : null].filter(Boolean).join(' · ');

function Who({ v }: { v: LiveVisitor }) {
  const known = v.name ?? v.leadName;
  return (
    <span className="lv-who">
      {known ? <strong>{known}</strong> : <span className="muted">Anonymous visitor</span>}
      {v.email && <span className="muted small">{v.email}</span>}
      {v.leadName && v.name && <span className="muted small">{v.leadName}</span>}
    </span>
  );
}

function Tags({ v }: { v: LiveVisitor }) {
  const band = bandLabel(v.leadBand);
  return (
    <span className="lv-tags">
      {band && <span className={`badge ${bandTone(v.leadBand)}`}>{band} lead</span>}
      {v.chatState && v.chatState !== 'ended' && <span className="badge ok">Chatting</span>}
      {v.chatId && v.chatState === 'ended' && <span className="badge neutral">Chatted</span>}
      {v.bookingClicked && <span className="badge ok">Clicked booking</span>}
      {v.pricingViews > 0 && <span className="badge warn">Viewed pricing</span>}
      {v.returning && <span className="badge neutral">Returning{v.visits ? ` · ${v.visits} visits` : ''}</span>}
    </span>
  );
}

function VisitorTable({ rows, now, live, selected, onPick }: {
  rows: LiveVisitor[];
  now: number;
  live: boolean;
  selected: string | null;
  onPick: (id: string) => void;
}) {
  return (
    <div className="lv-scroll">
      <table className="compact lv-table">
        <thead>
          <tr>
            <th scope="col">Visitor</th>
            <th scope="col">Where</th>
            <th scope="col">Network</th>
            <th scope="col">Device</th>
            <th scope="col">Came from</th>
            <th scope="col">{live ? 'Looking at' : 'Last page'}</th>
            <th scope="col" className="num">Pages</th>
            <th scope="col" className="num">Time on site</th>
            <th scope="col">{live ? 'Arrived' : 'Last seen'}</th>
          </tr>
        </thead>
        <tbody>
          {rows.map((v) => (
            <tr key={v.id} className={selected === v.id ? 'lv-picked' : undefined}>
              <td>
                <button type="button" className="link-button lv-open" onClick={() => onPick(v.id)} aria-label={`Open this visit`}>
                  <Who v={v} />
                </button>
                <Tags v={v} />
              </td>
              <td>{where(v)}</td>
              <td>{v.network ?? <span className="muted">Unknown</span>}</td>
              <td>{device(v)}</td>
              <td>
                {cameFrom(v)}
                {v.campaign && <span className="muted small lv-block">Campaign: {v.campaign}</span>}
              </td>
              <td className="lv-page">
                {v.currentTitle ?? v.currentPath ?? <span className="muted">Unknown</span>}
                {v.currentTitle && v.currentPath && <span className="muted small lv-block">{v.currentPath}</span>}
              </td>
              <td className="num">{v.pageViews}</td>
              <td className="num">{duration(v.engagedSeconds)}</td>
              <td>{live ? time.format(new Date(v.startedUtc)) : ago(v.lastSeenUtc, now)}</td>
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  );
}

const eventLabel = (e: VisitEvent) =>
  e.kind === 'page_view'
    ? e.title ?? e.path ?? 'A page'
    : e.kind === 'chat_open'
      ? 'Opened the chat'
      : e.kind === 'chat_start'
        ? 'Started a chat'
        : e.kind === 'chat_end'
          ? 'Ended the chat'
          : e.kind === 'booking_click'
            ? 'Clicked the demo booking link'
            : e.kind;

function VisitDetail({ id, onClose, now }: { id: string; onClose: () => void; now: number }) {
  const [d, setD] = useState<LiveVisitorDetail | null>(null);
  const [error, setError] = useState<string | null>(null);
  useEffect(() => {
    let live = true;
    const load = () =>
      getLiveVisitor(id)
        .then((x) => live && (setD(x), setError(null)))
        .catch((e) => live && setError(errorMessage(e)));
    load();
    const t = window.setInterval(load, REFRESH_MS);
    return () => {
      live = false;
      window.clearInterval(t);
    };
  }, [id]);
  const v = d?.visit;
  return (
    <section className="card lv-detail" aria-label="Visit details">
      <div className="lv-detail-head">
        <h3>{v ? <Who v={v} /> : 'Visit'}</h3>
        <button type="button" className="secondary" onClick={onClose}>
          Close
        </button>
      </div>
      <ErrorText error={error} />
      {!d && !error && <Skeleton rows={4} label="Loading the visit…" />}
      {v && d && (
        <>
          <Tags v={v} />
          <dl className="lv-facts">
            <dt>Status</dt>
            <dd>{v.online ? <span className="lv-online">On the site now</span> : `Left ${ago(v.lastSeenUtc, now)}`}</dd>
            <dt>Where</dt>
            <dd>
              {where(v)}
              {d.timeZone && <span className="muted"> · {d.timeZone}</span>}
            </dd>
            <dt>Network</dt>
            <dd>{v.network ?? 'Unknown'}</dd>
            <dt>Device</dt>
            <dd>{device(v)}</dd>
            <dt>Came from</dt>
            <dd>
              {cameFrom(v)}
              {v.campaign && ` · campaign ${v.campaign}`}
            </dd>
            <dt>Landed on</dt>
            <dd>{v.landing ?? 'Unknown'}</dd>
            <dt>Arrived</dt>
            <dd>{dayTime.format(new Date(v.startedUtc))}</dd>
            <dt>Time on site</dt>
            <dd>
              {duration(v.engagedSeconds)} · {v.pageViews} page{v.pageViews === 1 ? '' : 's'}
              {v.pricingViews > 0 && ` · pricing ${v.pricingViews}×`}
              {v.featureViews > 0 && ` · features ${v.featureViews}×`}
            </dd>
            {v.chatId && (
              <>
                <dt>Chat</dt>
                <dd>
                  <a href={`#/chats/${v.chatId}`}>Open the chat</a>
                </dd>
              </>
            )}
            {v.leadId && (
              <>
                <dt>Lead</dt>
                <dd>
                  <a href={`#/marketing/leads/${v.leadId}`}>{v.leadName ?? 'Open the lead'}</a>
                  {v.leadScore != null && <span className="muted"> · score {v.leadScore}</span>}
                </dd>
              </>
            )}
          </dl>
          <h4>What they did</h4>
          {d.events.length === 0 ? (
            <p className="muted">No pages recorded yet.</p>
          ) : (
            <ol className="lv-timeline">
              {d.events.map((e, i) => (
                <li key={i} className={e.kind === 'page_view' ? undefined : 'lv-action'}>
                  <time dateTime={e.atUtc}>{time.format(new Date(e.atUtc))}</time>
                  <span>
                    {eventLabel(e)}
                    {e.kind === 'page_view' && e.title && e.path && <span className="muted small lv-block">{e.path}</span>}
                  </span>
                </li>
              ))}
            </ol>
          )}
          {d.earlierVisits.length > 0 && (
            <>
              <h4>Earlier visits</h4>
              <ul className="lv-earlier">
                {d.earlierVisits.map((e) => (
                  <li key={e.id}>
                    {dayTime.format(new Date(e.startedUtc))} · {e.channel} · {e.pageViews} page{e.pageViews === 1 ? '' : 's'},{' '}
                    {duration(e.engagedSeconds)}
                    {e.landing && <span className="muted"> · landed on {e.landing}</span>}
                  </li>
                ))}
              </ul>
            </>
          )}
        </>
      )}
    </section>
  );
}

export function LiveVisitorsTab({ me }: { me: Me }) {
  const [data, setData] = useState<LiveVisitors | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [selected, setSelected] = useState<string | null>(null);
  const [now, setNow] = useState(() => Date.now());
  const allowed = canSeeWebInsights(me);

  useEffect(() => {
    if (!allowed) return;
    let live = true;
    const load = () =>
      getLiveVisitors()
        .then((d) => {
          if (!live) return;
          setData(d);
          setError(null);
          setNow(Date.now());
        })
        .catch((e) => live && setError(errorMessage(e)));
    load();
    const t = window.setInterval(() => {
      if (!document.hidden) load();
    }, REFRESH_MS);
    return () => {
      live = false;
      window.clearInterval(t);
    };
  }, [allowed]);

  if (!allowed) return <p className="notice">You don't have access to website visitors.</p>;

  return (
    <div className="wi lv">
      <div className="lv-summary" role="status" aria-live="polite">
        <span className="lv-count">
          <span className={`lv-dot${data && data.onlineCount > 0 ? ' on' : ''}`} aria-hidden="true" />
          <strong>{data?.onlineCount ?? '–'}</strong> on kavanii.com.au now
        </span>
        <span className="muted">{data ? `${data.todayCount} visits in the last 24 hours` : ''}</span>
        <span className="muted small">Updates every 10 seconds</span>
      </div>
      {data && !data.tracking && (
        <p className="notice">
          Website tracking is off, so no visits are being recorded. Turn it on in Support → Website chat → Website
          intelligence.
        </p>
      )}
      <ErrorText error={error} />
      {!data && !error && <Skeleton rows={5} variant="table" label="Loading visitors…" />}

      {selected && <VisitDetail id={selected} now={now} onClose={() => setSelected(null)} />}

      {data && (
        <>
          <section className="card" aria-labelledby="lv-now">
            <h3 id="lv-now">On the site now</h3>
            <p className="muted small">Seen in the last {data.onlineMinutes} minutes.</p>
            {data.online.length === 0 ? (
              <EmptyState icon="globe" title="Nobody is on the site right now" text="Visitors appear here within a few seconds of opening a page." />
            ) : (
              <VisitorTable rows={data.online} now={now} live selected={selected} onPick={setSelected} />
            )}
          </section>
          <section className="card" aria-labelledby="lv-earlier">
            <h3 id="lv-earlier">Earlier in the last 24 hours</h3>
            {data.earlier.length === 0 ? (
              <p className="muted">No other visits.</p>
            ) : (
              <VisitorTable rows={data.earlier} now={now} live={false} selected={selected} onPick={setSelected} />
            )}
          </section>
        </>
      )}

      <p className="muted small lv-note">
        Everyone browsing kavanii.com.au, whether or not they chat. Location is approximate (city level), and the network is
        who runs the connection they're on, usually their internet provider. IP addresses are never stored. A name shows
        only when the visitor gave it in a chat or is linked to a lead. Bots are left out.
        {data?.networkNames ? (
          <>
            {' '}
            Network names: IP to ASN data by{' '}
            <a href="https://db-ip.com" target="_blank" rel="noopener noreferrer">
              DB-IP
            </a>
            .
          </>
        ) : (
          ' Network names are not available on this server yet.'
        )}
      </p>
    </div>
  );
}
