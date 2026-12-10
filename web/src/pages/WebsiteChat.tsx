// Support → Website chat: the chat button on Kavanii's website. Switch it on or off, set how it looks, choose which
// websites may use it, preview it, try a real chat here, and put it on the website (published through the website's
// GitHub repository, or pasted by hand). The widget reads these settings each time a page loads.
import { useCallback, useEffect, useState, type FormEvent } from 'react';
import { api, errorMessage, type Me } from '../api';
import { PageHeader, Skeleton } from './coreUi';
import logoWhite from '../assets/kavanii-logo-white.png';
import './websiteChat.css';

interface Check {
  key: string;
  label: string;
  ok: boolean;
  detail: string;
}

interface WebsiteChatSettings {
  enabled: boolean;
  title: string;
  colour: string;
  greeting: string;
  position: 'right' | 'left';
  origins: string[];
  publicUrl: string;
  publicUrlSaved: boolean;
  scriptPath: string;
  scriptUrl: string;
  layoutPath: string | null;
  snippet: string;
  websiteConnected: boolean;
  websiteRepository: string | null;
  websiteSiteUrl: string | null;
  websiteMode: string;
  checks: Check[];
  chatsLast30Days: number;
  agentsOnline: number;
  canEdit: boolean;
  bookingUrl: string | null;
  salesOnline: number;
  intelligence: Intelligence;
  practiceTypes: { key: string; label: string; group: string }[];
  aiConnected: boolean;
  welcome: string;
  quickReplies: QuickReply[];
}

/** A welcome button: what it says and what happens when a visitor picks it. */
interface QuickReply {
  label: string;
  kind: 'answer' | 'demo' | 'team' | 'ask';
  reply?: string | null;
  link?: string | null;
  sales?: boolean;
}

const quickKinds: { value: QuickReply['kind']; label: string }[] = [
  { value: 'answer', label: 'Answer with a reply and link' },
  { value: 'demo', label: 'Book a demo (salesperson or booking link)' },
  { value: 'team', label: 'Talk to the team (person, else take details)' },
  { value: 'ask', label: 'Ask the assistant (as if typed)' },
];

/** Privacy and tracking, retention, and the sales side of the chat. */
interface Intelligence {
  tracking: boolean;
  privacyUrl: string | null;
  pageGroups: string | null;
  appOrigins: string[];
  eventDays: number;
  sessionMonths: number;
  unlinkedChatMonths: number;
  qualify: boolean;
  insights: boolean;
  leads: boolean;
  comingSoon: string[];
  comingSoonReply: string | null;
}

interface PublishResult {
  changeUrl: string;
  pullRequest: boolean;
  scriptUrl: string;
  layoutChanged: boolean;
  message: string;
}

interface Draft {
  enabled: boolean;
  title: string;
  colour: string;
  greeting: string;
  position: 'right' | 'left';
  origins: string;
  publicUrl: string;
  scriptPath: string;
  layoutPath: string;
  bookingUrl: string;
  tracking: boolean;
  privacyUrl: string;
  pageGroups: string;
  appOrigins: string;
  eventDays: number;
  sessionMonths: number;
  unlinkedChatMonths: number;
  qualify: boolean;
  insights: boolean;
  leads: boolean;
  comingSoon: string[];
  comingSoonReply: string;
  welcome: string;
  quickReplies: QuickReply[];
}

const warning = "Please don't share patient details (names, Medicare numbers or health information) in this chat.";

function draftOf(s: WebsiteChatSettings): Draft {
  return {
    enabled: s.enabled,
    title: s.title,
    colour: s.colour,
    greeting: s.greeting,
    position: s.position,
    origins: s.origins.join('\n'),
    publicUrl: s.publicUrlSaved ? s.publicUrl : '',
    scriptPath: s.scriptPath,
    layoutPath: s.layoutPath ?? '',
    bookingUrl: s.bookingUrl ?? '',
    tracking: s.intelligence.tracking,
    privacyUrl: s.intelligence.privacyUrl ?? '',
    pageGroups: s.intelligence.pageGroups ?? '',
    appOrigins: s.intelligence.appOrigins.join('\n'),
    eventDays: s.intelligence.eventDays,
    sessionMonths: s.intelligence.sessionMonths,
    unlinkedChatMonths: s.intelligence.unlinkedChatMonths,
    qualify: s.intelligence.qualify,
    insights: s.intelligence.insights,
    leads: s.intelligence.leads,
    comingSoon: s.intelligence.comingSoon,
    comingSoonReply: s.intelligence.comingSoonReply ?? '',
    welcome: s.welcome,
    quickReplies: s.quickReplies.map((q) => ({ ...q })),
  };
}

const validColour = (c: string) => /^#[0-9a-fA-F]{6}$/.test(c);


/** Calendly's embed code (badge, popup or inline) pasted whole: keep just its booking link. Anything else as typed. */
export function bookingLinkFrom(value: string): string {
  if (!/<script|<div|Calendly\./i.test(value)) return value;
  const found = value.match(/https:\/\/calendly\.com\/[^\s'"<>]+/i);
  return found ? found[0] : value;
}

export function WebsiteChatPage({ me }: { me: Me }) {
  void me;
  const [settings, setSettings] = useState<WebsiteChatSettings | null>(null);
  const [draft, setDraft] = useState<Draft | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [saving, setSaving] = useState(false);
  const [saved, setSaved] = useState<string | null>(null);
  const [publishing, setPublishing] = useState(false);
  const [published, setPublished] = useState<PublishResult | null>(null);
  const [publishError, setPublishError] = useState<string | null>(null);
  const [copied, setCopied] = useState(false);
  const [trying, setTrying] = useState(false);

  const load = useCallback(() => {
    api<WebsiteChatSettings>('/api/support/website-chat')
      .then((s) => {
        setSettings(s);
        setDraft(draftOf(s));
      })
      .catch((e) => setError(errorMessage(e)));
  }, []);
  useEffect(load, [load]);

  if (error && !settings) {
    return (
      <div className="wc-page">
        <PageHeader title="Website chat" />
        <p className="error" role="alert">
          {error}
        </p>
      </div>
    );
  }
  if (!settings || !draft) {
    return (
      <div className="wc-page">
        <PageHeader title="Website chat" />
        <Skeleton lines={6} label="Loading the website chat" />
      </div>
    );
  }

  const s = settings;
  const d = draft;
  const editable = s.canEdit;
  const dirty = JSON.stringify(d) !== JSON.stringify(draftOf(s));
  const set = <K extends keyof Draft>(key: K, value: Draft[K]) => {
    setDraft({ ...d, [key]: value });
    setSaved(null);
  };
  const colour = validColour(d.colour) ? d.colour : s.colour;
  const ready = s.checks.filter((c) => c.ok).length;

  async function save(e: FormEvent) {
    e.preventDefault();
    setSaving(true);
    setError(null);
    try {
      const next = await api<WebsiteChatSettings>('/api/support/website-chat', {
        method: 'PUT',
        body: {
          enabled: d.enabled,
          title: d.title,
          colour: d.colour,
          greeting: d.greeting,
          position: d.position,
          origins: d.origins.split(/[\n,\s]+/).map((o) => o.trim()).filter(Boolean),
          publicUrl: d.publicUrl,
          scriptPath: d.scriptPath,
          layoutPath: d.layoutPath,
          bookingUrl: d.bookingUrl,
          welcome: d.welcome,
          quickReplies: d.quickReplies.filter((q) => q.label.trim()),
          intelligence: {
            tracking: d.tracking,
            privacyUrl: d.privacyUrl,
            pageGroups: d.pageGroups,
            appOrigins: d.appOrigins.split(/[\n,\s]+/).map((o) => o.trim()).filter(Boolean),
            eventDays: d.eventDays,
            sessionMonths: d.sessionMonths,
            unlinkedChatMonths: d.unlinkedChatMonths,
            qualify: d.qualify,
            insights: d.insights,
            leads: d.leads,
            comingSoon: d.comingSoon,
            comingSoonReply: d.comingSoonReply,
          },
        },
      });
      setSettings(next);
      setDraft(draftOf(next));
      setSaved('Saved. The website shows the change the next time a page loads.');
    } catch (err) {
      setError(errorMessage(err));
    } finally {
      setSaving(false);
    }
  }

  async function publish() {
    setPublishing(true);
    setPublishError(null);
    setPublished(null);
    try {
      setPublished(await api<PublishResult>('/api/support/website-chat/publish', { method: 'POST' }));
      load();
    } catch (err) {
      setPublishError(errorMessage(err));
    } finally {
      setPublishing(false);
    }
  }

  async function copy() {
    try {
      await navigator.clipboard.writeText(s.snippet);
      setCopied(true);
      window.setTimeout(() => setCopied(false), 2500);
    } catch {
      setCopied(false);
    }
  }

  function tryHere() {
    const w = window as unknown as { KavaniiChatWidget?: { open: () => void } };
    if (w.KavaniiChatWidget) {
      w.KavaniiChatWidget.open();
      return;
    }
    const script = document.createElement('script');
    script.src = `${window.location.origin}/widget/chat-widget.js`;
    script.setAttribute('data-api', window.location.origin);
    script.defer = true;
    script.onload = () => window.setTimeout(() => w.KavaniiChatWidget?.open(), 600);
    document.body.appendChild(script);
    setTrying(true);
  }

  return (
    <div className="wc-page">
      <PageHeader
        title="Website chat"
        sub="The chat button on Kavanii's website. Visitors talk to the assistant first, and a person from support can take over. Every chat arrives under Chats."
        actions={
          <>
            <a className="button secondary" href="#/chats">
              Open Chats
            </a>
            <button type="button" className="secondary" onClick={tryHere} disabled={!s.enabled}>
              {trying ? 'Open the test chat' : 'Try a real chat here'}
            </button>
          </>
        }
      />

      <ul className="wc-tiles" aria-label="Website chat at a glance">
        <li className={s.enabled ? 'wc-tile ok' : 'wc-tile off'}>
          <span className="wc-tile-label">Status</span>
          <span className="wc-tile-value">{s.enabled ? 'On' : 'Off'}</span>
          <span className="wc-tile-note">{s.enabled ? 'Visitors see the button' : 'Hidden on every website'}</span>
        </li>
        <li className="wc-tile">
          <span className="wc-tile-label">Chats, last 30 days</span>
          <span className="wc-tile-value">{s.chatsLast30Days}</span>
          <span className="wc-tile-note">From the website</span>
        </li>
        <li className={s.agentsOnline > 0 ? 'wc-tile ok' : 'wc-tile'}>
          <span className="wc-tile-label">People online</span>
          <span className="wc-tile-value">{s.agentsOnline}</span>
          <span className="wc-tile-note">
            {s.agentsOnline > 0 ? 'Can take over a chat' : 'The assistant answers alone'}
            {s.salesOnline > 0 ? ` · ${s.salesOnline} in sales` : ''}
          </span>
        </li>
        <li className={ready === s.checks.length ? 'wc-tile ok' : 'wc-tile warn'}>
          <span className="wc-tile-label">Ready for the website</span>
          <span className="wc-tile-value">
            {ready} of {s.checks.length}
          </span>
          <span className="wc-tile-note">Checks below</span>
        </li>
      </ul>

      <div className="wc-grid">
        <form className="card wc-form" onSubmit={save} aria-labelledby="wc-setup">
          <h2 id="wc-setup">Set up</h2>
          {!editable && <p className="muted">Only an Admin can change these. You can still preview and try the chat.</p>}
          <fieldset disabled={!editable || saving}>
            <label className="wc-switch">
              <input type="checkbox" checked={d.enabled} onChange={(e) => set('enabled', e.target.checked)} />
              <span>Show the chat on the website</span>
            </label>

            <div className="field">
              <label htmlFor="wc-title">Button and window title</label>
              <input id="wc-title" maxLength={40} value={d.title} onChange={(e) => set('title', e.target.value)} />
            </div>

            <div className="field">
              <label htmlFor="wc-colour">Colour</label>
              <div className="wc-colour">
                <input
                  type="color"
                  aria-label="Pick a colour"
                  value={validColour(d.colour) ? d.colour : '#0f6e6e'}
                  onChange={(e) => set('colour', e.target.value)}
                />
                <input
                  id="wc-colour"
                  value={d.colour}
                  maxLength={7}
                  onChange={(e) => set('colour', e.target.value.trim())}
                  aria-invalid={!validColour(d.colour)}
                />
              </div>
            </div>

            <div className="field">
              <label htmlFor="wc-greeting">Greeting</label>
              <textarea
                id="wc-greeting"
                rows={3}
                maxLength={300}
                value={d.greeting}
                onChange={(e) => set('greeting', e.target.value)}
              />
              <p className="hint">Shown above the name and email form when someone opens the chat.</p>
            </div>

            <div className="field">
              <label htmlFor="wc-welcome">Welcome message</label>
              <textarea
                id="wc-welcome"
                rows={5}
                maxLength={600}
                value={d.welcome}
                onChange={(e) => set('welcome', e.target.value)}
              />
              <p className="hint">Shown once the visitor has given their name and email. Leave it blank for the standard welcome.</p>
            </div>

            <fieldset className="wc-quick-edit">
              <legend>Question buttons</legend>
              <p className="hint">
                Shown under the welcome, and again after each answer. Up to 8. Keep answers in step with the website
                (prices especially).
              </p>
              {d.quickReplies.map((q, i) => {
                const update = (change: Partial<QuickReply>) =>
                  set(
                    'quickReplies',
                    d.quickReplies.map((x, j) => (j === i ? { ...x, ...change } : x)),
                  );
                const move = (by: number) => {
                  const list = [...d.quickReplies];
                  const [item] = list.splice(i, 1);
                  list.splice(i + by, 0, item);
                  set('quickReplies', list);
                };
                return (
                  <div className="wc-quick-row" key={i}>
                    <div className="wc-quick-top">
                      <label>
                        <span>Button {i + 1}</span>
                        <input value={q.label} maxLength={60} onChange={(e) => update({ label: e.target.value })} />
                      </label>
                      <label>
                        <span>What it does</span>
                        <select value={q.kind} onChange={(e) => update({ kind: e.target.value as QuickReply['kind'] })}>
                          {quickKinds.map((k) => (
                            <option key={k.value} value={k.value}>
                              {k.label}
                            </option>
                          ))}
                        </select>
                      </label>
                    </div>
                    {q.kind === 'answer' && (
                      <>
                        <label>
                          <span>Reply</span>
                          <textarea
                            rows={4}
                            maxLength={1000}
                            value={q.reply ?? ''}
                            onChange={(e) => update({ reply: e.target.value })}
                          />
                        </label>
                        <label>
                          <span>Link (optional)</span>
                          <input
                            type="url"
                            value={q.link ?? ''}
                            placeholder="https://kavanii.com.au/pricing"
                            onChange={(e) => update({ link: e.target.value })}
                          />
                        </label>
                      </>
                    )}
                    <div className="wc-quick-actions">
                      <label className="wc-check">
                        <input type="checkbox" checked={!!q.sales} onChange={(e) => update({ sales: e.target.checked })} />{' '}
                        Counts as a sales enquiry
                      </label>
                      <button type="button" className="secondary" disabled={i === 0} onClick={() => move(-1)}>
                        Move up
                      </button>
                      <button
                        type="button"
                        className="secondary"
                        disabled={i === d.quickReplies.length - 1}
                        onClick={() => move(1)}
                      >
                        Move down
                      </button>
                      <button
                        type="button"
                        className="secondary"
                        onClick={() =>
                          set(
                            'quickReplies',
                            d.quickReplies.filter((_, j) => j !== i),
                          )
                        }
                      >
                        Remove
                      </button>
                    </div>
                  </div>
                );
              })}
              {d.quickReplies.length < 8 && (
                <button
                  type="button"
                  className="secondary"
                  onClick={() => set('quickReplies', [...d.quickReplies, { label: '', kind: 'ask' }])}
                >
                  Add a button
                </button>
              )}
            </fieldset>

            <fieldset className="wc-radios">
              <legend>Corner of the page</legend>
              {(['right', 'left'] as const).map((p) => (
                <label key={p}>
                  <input type="radio" name="wc-position" checked={d.position === p} onChange={() => set('position', p)} />
                  Bottom {p}
                </label>
              ))}
            </fieldset>

            <div className="field">
              <label htmlFor="wc-origins">Websites allowed to show the chat</label>
              <textarea
                id="wc-origins"
                rows={3}
                value={d.origins}
                placeholder={'https://kavanii.com.au\nhttps://www.kavanii.com.au'}
                onChange={(e) => set('origins', e.target.value)}
              />
              <p className="hint">One a line, just the start of the address. Browsers block the chat on any other site.</p>
            </div>

            <div className="field">
              <label htmlFor="wc-booking">Sales booking link (Calendly)</label>
              <input
                id="wc-booking"
                type="text"
                inputMode="url"
                value={d.bookingUrl}
                placeholder="https://calendly.com/kavanii/demo"
                onChange={(e) => set('bookingUrl', bookingLinkFrom(e.target.value))}
              />
              <p className="hint">
                When a visitor wants sales (a demo, prices, signing up), the chat goes to a salesperson who's online. If
                nobody in sales is online, the assistant offers this link to book a time. Salespeople need the Sales role
                or the &quot;sales&quot; skill, and the support desk permission to take chats.
              </p>
              <p className="hint">
                A Calendly link opens Calendly's booking window on the website page instead of a new tab. You can paste
                Calendly's embed code here; only its link is kept.
              </p>
            </div>

            <details className="wc-advanced">
              <summary>Privacy and tracking</summary>
              <label className="wc-check">
                <input type="checkbox" checked={d.tracking} onChange={(e) => set('tracking', e.target.checked)} /> Count
                visits to the website (pages seen, time on site, where visitors come from)
              </label>
              <p className="hint">
                No cookies or fingerprinting: a random key for the browser tab only, and a lasting one only if the visitor
                ticks &quot;Remember me&quot;. Browsers asking not to be tracked (GPC or Do Not Track) are never remembered.
                Locations are approximate (state and city, from Vercel in Australia) and internet addresses aren't kept.
              </p>
              <div className="field">
                <label htmlFor="wc-privacy">Privacy policy address</label>
                <input
                  id="wc-privacy"
                  type="url"
                  value={d.privacyUrl}
                  placeholder="https://kavanii.com.au/privacy"
                  onChange={(e) => set('privacyUrl', e.target.value)}
                />
                <p className="hint">Linked from the chat's privacy panel and its start form.</p>
              </div>
              <div className="field">
                <label htmlFor="wc-groups">Page groups</label>
                <input id="wc-groups" value={d.pageGroups} onChange={(e) => set('pageGroups', e.target.value)} />
                <p className="hint">name=/path,/other; for example pricing=/pricing,/plans; features=/features. Pricing visits add to lead scores.</p>
              </div>
              <div className="field">
                <label htmlFor="wc-app">Never track these addresses (the Kavanii app)</label>
                <textarea id="wc-app" rows={2} value={d.appOrigins} onChange={(e) => set('appOrigins', e.target.value)} />
                <p className="hint">The app's billing return addresses are always refused as well.</p>
              </div>
              <div className="wc-row">
                <div className="field">
                  <label htmlFor="wc-events">Keep page views (days)</label>
                  <input id="wc-events" type="number" min={7} max={400} value={d.eventDays} onChange={(e) => set('eventDays', Number(e.target.value))} />
                </div>
                <div className="field">
                  <label htmlFor="wc-sessions">Keep visits (months)</label>
                  <input id="wc-sessions" type="number" min={1} max={36} value={d.sessionMonths} onChange={(e) => set('sessionMonths', Number(e.target.value))} />
                </div>
                <div className="field">
                  <label htmlFor="wc-unlinked">Keep chats that didn&apos;t become a lead (months)</label>
                  <input
                    id="wc-unlinked"
                    type="number"
                    min={3}
                    max={120}
                    value={d.unlinkedChatMonths}
                    onChange={(e) => set('unlinkedChatMonths', Number(e.target.value))}
                  />
                </div>
              </div>
              <p className="hint">Daily totals are kept. Everything is stored in Australia.</p>
            </details>

            <details className="wc-advanced">
              <summary>Sales questions, summaries and leads</summary>
              <label className="wc-check">
                <input type="checkbox" checked={d.qualify} onChange={(e) => set('qualify', e.target.checked)} /> Ask up to
                three questions in a sales chat while nobody from sales is online (practice type, size, software)
              </label>
              <label className="wc-check">
                <input type="checkbox" checked={d.insights} onChange={(e) => set('insights', e.target.checked)} /> Summarise
                each chat when it ends {s.aiConnected ? '(by AI)' : '(rules only: AI isn\'t connected)'}
              </label>
              <label className="wc-check">
                <input type="checkbox" checked={d.leads} onChange={(e) => set('leads', e.target.checked)} /> Make a lead from
                a sales chat (never from an existing customer&apos;s chat)
              </label>
              <p className="hint">Patient or clinical details are never used: those messages are skipped and removed before any summary.</p>
              <fieldset className="field">
                <legend>Practice types that are coming soon</legend>
                {s.practiceTypes.map((t) => (
                  <label key={t.key} className="wc-check">
                    <input
                      type="checkbox"
                      checked={d.comingSoon.includes(t.key)}
                      onChange={(e) =>
                        set('comingSoon', e.target.checked ? [...d.comingSoon, t.key] : d.comingSoon.filter((k) => k !== t.key))
                      }
                    />{' '}
                    {t.label}
                  </label>
                ))}
              </fieldset>
              <div className="field">
                <label htmlFor="wc-soon">What the chat says to them</label>
                <textarea id="wc-soon" rows={3} maxLength={500} value={d.comingSoonReply} onChange={(e) => set('comingSoonReply', e.target.value)} />
                <p className="hint">{'{type}'} becomes the practice type, like &quot;general practices&quot;. Their interest is recorded as a lead.</p>
              </div>
            </details>

            <div className="field">
              <label htmlFor="wc-api">Back Office public address</label>
              <input
                id="wc-api"
                value={d.publicUrl}
                placeholder={s.publicUrl}
                onChange={(e) => set('publicUrl', e.target.value)}
              />
              <p className="hint">Where the website reaches the chat. Leave empty to use {s.publicUrl}.</p>
            </div>

            <details className="wc-advanced">
              <summary>Website files (for publishing)</summary>
              <div className="field">
                <label htmlFor="wc-script">Chat file in the website repository</label>
                <input id="wc-script" value={d.scriptPath} onChange={(e) => set('scriptPath', e.target.value)} />
                <p className="hint">Served on the site as {s.scriptUrl}.</p>
              </div>
              <div className="field">
                <label htmlFor="wc-layout">Layout file (has the page's &lt;body&gt;)</label>
                <input
                  id="wc-layout"
                  value={d.layoutPath}
                  placeholder="src/layouts/BaseLayout.astro"
                  onChange={(e) => set('layoutPath', e.target.value)}
                />
                <p className="hint">Publishing adds the chat just before &lt;/body&gt; here, so it shows on every page.</p>
              </div>
            </details>
          </fieldset>
          {error && (
            <p className="error" role="alert">
              {error}
            </p>
          )}
          {saved && (
            <p className="wc-ok" role="status">
              {saved}
            </p>
          )}
          {editable && (
            <div className="wc-actions">
              <button type="submit" disabled={!dirty || saving}>
                {saving ? 'Saving…' : 'Save'}
              </button>
              {dirty && (
                <button type="button" className="secondary" onClick={() => setDraft(draftOf(s))}>
                  Undo changes
                </button>
              )}
            </div>
          )}
        </form>

        <div className="wc-side">
          <section className="card" aria-labelledby="wc-preview-h">
            <h2 id="wc-preview-h">Preview</h2>
            <div className={`wc-preview ${d.position}`} aria-hidden="true">
              <div className="wc-site">
                <span />
                <span />
                <span />
              </div>
              <div className="wc-panel">
                <div className="wc-panel-head" style={{ background: colour }}>
                  <span className="wc-panel-brand">
                    <img src={logoWhite} alt="Kavanii" />
                  </span>
                  <span>×</span>
                </div>
                <p className="wc-panel-warn">{warning}</p>
                <div className="wc-panel-body">
                  <p className="wc-panel-welcome">{d.welcome || ' '}</p>
                  <span className="wc-quick">
                    {d.quickReplies
                      .filter((q) => q.label.trim())
                      .slice(0, 8)
                      .map((q, i) => (
                        <span key={i} style={{ borderColor: colour, color: colour }}>
                          {q.label}
                        </span>
                      ))}
                  </span>
                  <span className="wc-fake">Or type your own question</span>
                </div>
              </div>
              <span className="wc-launch" style={{ background: colour }}>
                💬 {d.title || "Let's Talk Kavanii"}
              </span>
            </div>
            {!d.enabled && <p className="muted">The chat is off, so visitors won't see this.</p>}
          </section>

          <section className="card" aria-labelledby="wc-checks-h">
            <h2 id="wc-checks-h">Checklist</h2>
            <ul className="wc-checks">
              {s.checks.map((c) => (
                <li key={c.key} className={c.ok ? 'ok' : 'todo'}>
                  <span className="wc-check-mark" aria-hidden="true">
                    {c.ok ? '✓' : '!'}
                  </span>
                  <span className="wc-check-text">
                    <strong>{c.label}</strong>
                    <span className="visually-hidden">{c.ok ? ' (done)' : ' (to do)'}</span>
                    <span>{c.detail}</span>
                  </span>
                </li>
              ))}
            </ul>
          </section>
        </div>
      </div>

      <section className="card wc-publish" aria-labelledby="wc-publish-h">
        <h2 id="wc-publish-h">Put it on the website</h2>
        <div className="wc-publish-grid">
          <div>
            <h3>Publish from here</h3>
            {s.websiteConnected ? (
              <p>
                Adds the chat to <strong>{s.websiteRepository}</strong>
                {s.websiteMode === 'pull-request' ? ' as a pull request to merge' : ' straight to the live branch'}
                {s.layoutPath ? `, including the script tag in ${s.layoutPath}` : ''}.
                {s.websiteSiteUrl ? ` ${new URL(s.websiteSiteUrl).origin} is allowed automatically.` : ''}
              </p>
            ) : (
              <p className="muted">
                The website repository isn't connected. An Admin connects it in Settings → Website and blog, or you can
                add the code by hand.
              </p>
            )}
            {editable && (
              <button type="button" onClick={publish} disabled={!s.websiteConnected || publishing || dirty}>
                {publishing ? 'Publishing…' : 'Publish to website'}
              </button>
            )}
            {dirty && editable && <p className="hint">Save your changes first.</p>}
            {publishError && (
              <p className="error" role="alert">
                {publishError}
              </p>
            )}
            {published && (
              <p className="wc-ok" role="status">
                {published.message}{' '}
                <a href={published.changeUrl} target="_blank" rel="noreferrer">
                  {published.pullRequest ? 'Open the pull request' : 'See the change'}
                </a>
              </p>
            )}
          </div>
          <div>
            <h3>Or add it by hand</h3>
            <p>Paste this before &lt;/body&gt; on every page (in the site's layout), and add the site to the allowed websites.</p>
            <pre className="wc-snippet">
              <code>{s.snippet}</code>
            </pre>
            <button type="button" className="secondary" onClick={copy}>
              {copied ? 'Copied' : 'Copy the code'}
            </button>
          </div>
        </div>
      </section>
    </div>
  );
}
