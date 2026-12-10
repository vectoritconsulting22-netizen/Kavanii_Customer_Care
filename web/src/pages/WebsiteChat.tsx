// Support → Website chat: the chat button on Kavanii's website. Switch it on or off, set how it looks, choose which
// websites may use it, preview it, try a real chat here, and put it on the website (published through the website's
// GitHub repository, or pasted by hand). The widget reads these settings each time a page loads.
import { useCallback, useEffect, useState, type FormEvent } from 'react';
import { api, errorMessage, type Me } from '../api';
import { PageHeader, Skeleton } from './coreUi';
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
  };
}

const validColour = (c: string) => /^#[0-9a-fA-F]{6}$/.test(c);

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
              <p className="hint">Shown above the form when someone opens the chat.</p>
            </div>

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
                type="url"
                value={d.bookingUrl}
                placeholder="https://calendly.com/kavanii/demo"
                onChange={(e) => set('bookingUrl', e.target.value)}
              />
              <p className="hint">
                When a visitor wants sales (a demo, prices, signing up), the chat goes to a salesperson who's online. If
                nobody in sales is online, the assistant offers this link to book a time. Salespeople need the Sales role
                or the &quot;sales&quot; skill, and the support desk permission to take chats.
              </p>
            </div>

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
                  <span>{d.title || 'Chat with Kavanii'}</span>
                  <span>×</span>
                </div>
                <p className="wc-panel-warn">{warning}</p>
                <div className="wc-panel-body">
                  <p>{d.greeting || ' '}</p>
                  <span className="wc-fake">Your name</span>
                  <span className="wc-fake">Email</span>
                  <span className="wc-fake tall">Your question</span>
                  <span className="wc-fake-btn" style={{ background: colour }}>
                    Start chat
                  </span>
                </div>
              </div>
              <span className="wc-launch" style={{ background: colour }}>
                {d.title || 'Chat with Kavanii'}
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
