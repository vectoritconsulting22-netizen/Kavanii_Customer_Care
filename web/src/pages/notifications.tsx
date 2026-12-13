// The support desk's notification centre, in the shell on every page: the bell with the unread count, toasts for new
// tickets (and replies, SLA warnings, escalations and assignments, as each agent chooses), the sound, desktop
// notifications for an agent working in another tab, and the count in the tab title.
//
// Everything comes from the ticket events log (live.ts), so each event pops up once. Unread state lives on the server:
// dismissing a toast doesn't mark anything read. Only staff who can act on tickets get pop-ups (D2); anyone who can
// see tickets gets the bell and the count. A notification shows the ticket number, channel and masked subject, never
// message text (D5); a desktop one, which can show on a locked screen, only the channel and number.

import { createContext, useCallback, useContext, useEffect, useMemo, useRef, useState, type FormEvent, type ReactNode } from 'react';
import { api, can, errorMessage, P, ticketSourceLabels, type Me, type TicketSource } from '../api';
import { useLiveChanges, useLiveState, useTicketEvents, type TicketEvent } from '../live';
import { chime } from './chatSound';
import { useInlineConfirm } from './coreUi';
import { Icon, type IconName } from './shellIcons';
import { TopMenu } from './shellMenu';
import type { DeskSettings, NotificationPrefs, TicketSummary } from './supportApi';
import './notifications.css';

// ---------- Channels ----------

export const channelIcons: Record<TicketSource, IconName> = {
  kavanii: 'window',
  chat: 'chats',
  email: 'mail',
  import: 'history',
  'web-chat': 'globe',
  phone: 'phone',
};

export function ChannelIcon({ source, size = 16 }: { source: TicketSource; size?: number }) {
  return <Icon name={channelIcons[source] ?? 'ticket'} size={size} />;
}

// ---------- What a notice is ----------

export interface Notice {
  key: number;
  ticketId: string;
  number: string;
  subject: string;
  source: TicketSource;
  kind: string;
  utc: string;
}

const noticeTitles: Record<string, string> = {
  created: 'New support ticket',
  'customer-reply': 'New reply from the customer',
  assigned: 'Ticket assigned to you',
  escalated: 'Ticket escalated',
  'sla-approaching': 'SLA due soon',
  'sla-breached': 'SLA overdue',
};

export function noticeTitle(kind: string): string {
  return noticeTitles[kind] ?? 'Ticket updated';
}

export function quickViewHref(ticketId: string): string {
  return `#/support/q/${ticketId}`;
}

/** Whether this agent wants a pop-up for this event (their own actions never pop up). */
export function wantsNotice(e: TicketEvent, prefs: NotificationPrefs, meId: string): boolean {
  if (e.actorId === meId) return false;
  if (prefs.channels && !prefs.channels.includes(e.source as TicketSource)) return false;
  const mine = e.assigneeId === meId;
  const nobody = e.assigneeId === null;
  switch (e.kind) {
    case 'created':
      return (mine && prefs.assigned) || (nobody && prefs.unassigned);
    case 'customer-reply':
      return prefs.replies && ((mine && prefs.assigned) || (nobody && prefs.unassigned));
    case 'assigned':
      return mine && prefs.assigned;
    case 'escalated':
      return prefs.escalations;
    case 'sla-approaching':
    case 'sla-breached':
      return prefs.slaWarnings && (mine || nobody);
    default:
      return false;
  }
}

// ---------- The provider ----------

interface DeskNoticesValue {
  /** Can see tickets (has the bell and the counts). */
  enabled: boolean;
  /** Unread tickets still being worked, for this agent. */
  unread: number;
  summary: TicketSummary | null;
  settings: DeskSettings | null;
  saveSettings: (prefs: NotificationPrefs) => Promise<void>;
  /** This session's notices, newest first. */
  recent: Notice[];
  /** When each channel last had a new ticket arrive (for the header's pulse). */
  arrivals: Partial<Record<TicketSource, number>>;
  refresh: () => void;
  markAllRead: () => Promise<number>;
  openSettings: () => void;
}

const DeskNotices = createContext<DeskNoticesValue | null>(null);

export function useDeskNotices(): DeskNoticesValue | null {
  return useContext(DeskNotices);
}

const chatSoundKey = 'kbo.chatSound';
const movedKey = 'kbo.deskPrefsFromChat';

/** The ticket the support desk has open, from #/support/.../<ticket id>, if any. */
function openTicketId(): string | null {
  const m = /^#\/support\/.*?([0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12})/i.exec(window.location.hash);
  return m ? m[1].toLowerCase() : null;
}

export function DeskNoticesProvider({ me, children }: { me: Me; children: ReactNode }) {
  const enabled = can(me, P.ticketsView);
  const [settings, setSettings] = useState<DeskSettings | null>(null);
  const [summary, setSummary] = useState<TicketSummary | null>(null);
  const [recent, setRecent] = useState<Notice[]>([]);
  const [toasts, setToasts] = useState<Notice[]>([]);
  const [arrivals, setArrivals] = useState<Partial<Record<TicketSource, number>>>({});
  const [settingsOpen, setSettingsOpen] = useState(false);
  const countsTimer = useRef<number | null>(null);

  const loadCounts = useCallback(() => {
    if (!enabled) return;
    api<TicketSummary>('/api/support/tickets/summary')
      .then(setSummary)
      .catch(() => {
        // The bell keeps its last count.
      });
  }, [enabled]);

  /** Reloads the counts soon: several changes at once make one request. */
  const refresh = useCallback(() => {
    if (countsTimer.current !== null) return;
    countsTimer.current = window.setTimeout(() => {
      countsTimer.current = null;
      loadCounts();
    }, 400);
  }, [loadCounts]);

  useEffect(() => {
    if (!enabled) return;
    loadCounts();
    api<DeskSettings>('/api/support/me/settings')
      .then(async (s) => {
        // D4: the chat page's sound switch, kept in this browser until now, moves to the server once.
        try {
          if (localStorage.getItem(chatSoundKey) === 'off' && !localStorage.getItem(movedKey) && s.notifications.sound) {
            s = await api<DeskSettings>('/api/support/me/settings', {
              method: 'PUT',
              body: { ...s.notifications, sound: false },
            });
          }
          localStorage.setItem(movedKey, '1');
        } catch {
          // Private browsing or offline: try again next time.
        }
        setSettings(s);
      })
      .catch(() => setSettings(null));
    // Counts also refresh every minute while the page is open (SLA clocks move without events).
    const timer = window.setInterval(() => document.visibilityState === 'visible' && loadCounts(), 60000);
    return () => window.clearInterval(timer);
  }, [enabled, loadCounts]);

  // Any ticket change, and this agent's own read changes (from any of their tabs), move the counts.
  useLiveChanges((c) => {
    if (c.kind === 'ticket' || c.kind === 'read') refresh();
  }, enabled);

  const meId = me.id;
  useTicketEvents((e) => {
    if (e.kind === 'created') setArrivals((a) => ({ ...a, [e.source]: Date.now() }));
    if (!settings?.canAct || !wantsNotice(e, settings.notifications, meId)) return;
    const notice: Notice = {
      key: e.id,
      ticketId: e.ticketId,
      number: e.number,
      subject: e.subject,
      source: e.source as TicketSource,
      kind: e.kind,
      utc: e.utc,
    };
    setRecent((r) => [notice, ...r.filter((x) => x.key !== notice.key)].slice(0, 30));
    if (openTicketId() === notice.ticketId) return; // already on screen
    setToasts((t) => [notice, ...t.filter((x) => x.key !== notice.key)].slice(0, 3));
    if (settings.notifications.sound) chime();
    if (settings.notifications.desktop) showDesktop(notice);
  }, enabled);

  // Opening a ticket (quick view or full page) clears its pop-ups.
  useEffect(() => {
    const clear = () => {
      const id = openTicketId();
      if (id) setToasts((t) => (t.some((x) => x.ticketId === id) ? t.filter((x) => x.ticketId !== id) : t));
    };
    window.addEventListener('hashchange', clear);
    return () => window.removeEventListener('hashchange', clear);
  }, []);

  const saveSettings = useCallback(async (prefs: NotificationPrefs) => {
    setSettings(await api<DeskSettings>('/api/support/me/settings', { method: 'PUT', body: prefs }));
  }, []);

  const markAllRead = useCallback(async () => {
    const r = await api<{ marked: number }>('/api/support/tickets/read-all', { method: 'POST' });
    loadCounts();
    return r.marked;
  }, [loadCounts]);

  const unread = summary?.cards.new ?? 0;
  useUnreadTitle(enabled ? unread : 0);

  const value = useMemo<DeskNoticesValue>(
    () => ({
      enabled,
      unread,
      summary,
      settings,
      saveSettings,
      recent,
      arrivals,
      refresh,
      markAllRead,
      openSettings: () => setSettingsOpen(true),
    }),
    [enabled, unread, summary, settings, saveSettings, recent, arrivals, refresh, markAllRead],
  );

  return (
    <DeskNotices.Provider value={value}>
      {children}
      {enabled && (
        <ToastStack toasts={toasts} onDismiss={(key) => setToasts((t) => t.filter((x) => x.key !== key))} />
      )}
      {settingsOpen && settings && <NotificationSettingsDialog onClose={() => setSettingsOpen(false)} />}
    </DeskNotices.Provider>
  );
}

/** A desktop notification while the agent is in another tab (only if they turned it on and allowed it). */
function showDesktop(n: Notice) {
  if (typeof Notification === 'undefined' || Notification.permission !== 'granted') return;
  if (document.visibilityState === 'visible') return;
  try {
    const label = ticketSourceLabels[n.source] ?? 'Support';
    const title = n.kind === 'created' ? `New ticket in ${label}` : `${noticeTitle(n.kind)} · ${label}`;
    const note = new Notification(title, { body: n.number, tag: `kbo-${n.key}` });
    note.onclick = () => {
      window.focus();
      window.location.hash = quickViewHref(n.ticketId);
      note.close();
    };
  } catch {
    // Some browsers only allow notifications from a service worker; the toast and tab title still show it.
  }
}

/** "(3) Support desk · Kavanii Back Office": the unread count in the tab title (the chats page shows its own). */
function useUnreadTitle(count: number) {
  useEffect(() => {
    const apply = () => {
      if (window.location.hash.startsWith('#/chats')) return;
      const base = document.title.replace(/^\(\d+\) /, '');
      document.title = count > 0 ? `(${count}) ${base}` : base;
    };
    // The shell sets the title when the page changes, so apply again just after.
    const later = () => window.setTimeout(apply, 0);
    apply();
    window.addEventListener('hashchange', later);
    return () => window.removeEventListener('hashchange', later);
  }, [count]);
}

// ---------- Toasts ----------

function ToastStack({ toasts, onDismiss }: { toasts: Notice[]; onDismiss: (key: number) => void }) {
  return (
    <section className="nc-toasts" aria-label="New ticket notifications" aria-live="polite">
      {toasts.map((t) => (
        <Toast key={t.key} notice={t} onDismiss={() => onDismiss(t.key)} />
      ))}
    </section>
  );
}

function Toast({ notice: n, onDismiss }: { notice: Notice; onDismiss: () => void }) {
  const [paused, setPaused] = useState(false);
  useEffect(() => {
    if (paused) return;
    const timer = window.setTimeout(onDismiss, 20000);
    return () => window.clearTimeout(timer);
  }, [paused, onDismiss]);
  const urgent = n.kind === 'sla-breached' || n.kind === 'escalated';
  return (
    <article
      className={`nc-toast${urgent ? ' urgent' : ''}`}
      onMouseEnter={() => setPaused(true)}
      onMouseLeave={() => setPaused(false)}
      onFocus={() => setPaused(true)}
      onBlur={() => setPaused(false)}
    >
      <p className="nc-toast-title">
        <Icon name={n.kind === 'sla-breached' || n.kind === 'sla-approaching' ? 'clock' : 'bell'} size={16} />
        {noticeTitle(n.kind)}
      </p>
      <dl className="nc-toast-facts">
        <dt>Ticket</dt>
        <dd>{n.number}</dd>
        <dt>Channel</dt>
        <dd>
          <ChannelIcon source={n.source} size={14} /> {ticketSourceLabels[n.source] ?? n.source}
        </dd>
        <dt>Subject</dt>
        <dd className="nc-toast-subject">{n.subject}</dd>
        <dt>Received</dt>
        <dd>
          <TimeAgo utc={n.utc} />
        </dd>
      </dl>
      <div className="nc-toast-actions">
        <a className="nc-view" href={quickViewHref(n.ticketId)} onClick={onDismiss}>
          View ticket
        </a>
        <button type="button" className="secondary small" onClick={onDismiss}>
          Dismiss
        </button>
      </div>
    </article>
  );
}

export function TimeAgo({ utc }: { utc: string }) {
  const [now, setNow] = useState(() => Date.now());
  useEffect(() => {
    const timer = window.setInterval(() => setNow(Date.now()), 30000);
    return () => window.clearInterval(timer);
  }, []);
  return <time dateTime={utc}>{timeAgo(utc, now)}</time>;
}

export function timeAgo(utc: string, now = Date.now()): string {
  const minutes = Math.floor((now - new Date(utc).getTime()) / 60000);
  if (minutes < 1) return 'Just now';
  if (minutes < 60) return `${minutes} min ago`;
  const hours = Math.floor(minutes / 60);
  if (hours < 24) return `${hours} h ago`;
  const days = Math.floor(hours / 24);
  return days === 1 ? 'Yesterday' : `${days} days ago`;
}

// ---------- The bell ----------

export function NotificationBell() {
  const notices = useDeskNotices();
  const state = useLiveState();
  const [ask, confirmUi] = useInlineConfirm();
  const [message, setMessage] = useState<string | null>(null);
  if (!notices?.enabled) return null;
  const { unread, recent, settings } = notices;

  async function readAll() {
    if (!(await ask(`Mark all ${unread} unread tickets as read?\n\nThis is only for you. Nothing about the tickets changes.`, {
      confirmLabel: 'Mark all as read',
    })))
      return;
    try {
      const marked = await notices!.markAllRead();
      setMessage(`Marked ${marked} as read.`);
    } catch (e) {
      setMessage(errorMessage(e));
    }
  }

  return (
    <TopMenu
      label={unread > 0 ? `Notifications: ${unread} unread tickets` : 'Notifications: no unread tickets'}
      buttonClass="top-icon-button nc-bell"
      buttonContent={
        <>
          <Icon name="bell" size={18} />
          {unread > 0 && (
            <span className="nc-bell-count" aria-hidden="true">
              {unread > 99 ? '99+' : unread}
            </span>
          )}
        </>
      }
    >
      {(close) => (
        <div className="nc-panel">
          <div className="nc-panel-head">
            <strong>Notifications</strong>
            <span className={`nc-conn ${state}`}>
              <span className="nc-conn-dot" aria-hidden="true" />
              {state === 'live' ? 'Live' : state === 'reconnecting' ? 'Reconnecting' : 'Offline'}
            </span>
          </div>
          <p className="small nc-panel-sum">
            {unread > 0 ? (
              <a href="#/support/new" onClick={close}>
                {unread} unread {unread === 1 ? 'ticket' : 'tickets'}
              </a>
            ) : (
              'No unread tickets.'
            )}
          </p>
          {settings?.canAct && recent.length === 0 && <p className="muted small">New tickets will show here as they arrive.</p>}
          {recent.length > 0 && (
            <ul className="nc-list">
              {recent.map((n) => (
                <li key={n.key}>
                  <a href={quickViewHref(n.ticketId)} onClick={close}>
                    <span className="nc-list-icon" aria-hidden="true">
                      <ChannelIcon source={n.source} size={15} />
                    </span>
                    <span className="nc-list-text">
                      <span className="nc-list-kind">{noticeTitle(n.kind)}</span>
                      <span className="nc-list-subject">
                        {n.number} · {n.subject}
                      </span>
                      <span className="muted small">
                        {ticketSourceLabels[n.source]} · <TimeAgo utc={n.utc} />
                      </span>
                    </span>
                  </a>
                </li>
              ))}
            </ul>
          )}
          {confirmUi}
          {message && (
            <p className="small" role="status">
              {message}
            </p>
          )}
          <div className="nc-panel-actions">
            {unread > 0 && (
              <button type="button" className="secondary small" onClick={readAll}>
                Mark all as read
              </button>
            )}
            <button
              type="button"
              className="link small"
              onClick={() => {
                close();
                notices!.openSettings();
              }}
            >
              Notification settings
            </button>
          </div>
        </div>
      )}
    </TopMenu>
  );
}

// ---------- Settings ----------

const sources = Object.keys(ticketSourceLabels) as TicketSource[];

export function NotificationSettingsDialog({ onClose }: { onClose: () => void }) {
  const notices = useDeskNotices();
  const [prefs, setPrefs] = useState<NotificationPrefs | null>(notices?.settings?.notifications ?? null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [permission, setPermission] = useState(() =>
    typeof Notification === 'undefined' ? 'unsupported' : Notification.permission,
  );
  const dialog = useRef<HTMLDialogElement>(null);

  useEffect(() => {
    const d = dialog.current;
    if (d && !d.open) d.showModal();
  }, []);

  if (!prefs || !notices) return null;
  const canAct = notices.settings?.canAct ?? false;

  function set<K extends keyof NotificationPrefs>(key: K, value: NotificationPrefs[K]) {
    setPrefs((p) => (p ? { ...p, [key]: value } : p));
  }

  async function turnDesktop(on: boolean) {
    if (on && typeof Notification !== 'undefined' && Notification.permission === 'default') {
      // Asked only now, from the click, as browsers require.
      const answer = await Notification.requestPermission();
      setPermission(answer);
      if (answer !== 'granted') return set('desktop', false);
    }
    set('desktop', on);
  }

  function toggleChannel(source: TicketSource, on: boolean) {
    const current = prefs!.channels ?? sources;
    const next = on ? [...new Set([...current, source])] : current.filter((s) => s !== source);
    set('channels', next.length === sources.length ? null : next);
  }

  async function save(event: FormEvent) {
    event.preventDefault();
    setBusy(true);
    setError(null);
    try {
      await notices!.saveSettings(prefs!);
      onClose();
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  const check = (id: string, label: ReactNode, value: boolean, onChange: (v: boolean) => void, disabled = false) => (
    <div className="field checkbox">
      <input id={id} type="checkbox" checked={value} disabled={disabled} onChange={(e) => onChange(e.target.checked)} />
      <label htmlFor={id}>{label}</label>
    </div>
  );

  return (
    <dialog ref={dialog} className="nc-dialog" aria-labelledby="nc-settings-title" onClose={onClose}>
      <form onSubmit={save}>
        <h2 id="nc-settings-title">Notification settings</h2>
        <p className="muted small">
          Kept with your account, so they follow you to any computer. Unread markers and counts always show; these only
          choose what pops up.
        </p>
        {!canAct && (
          <p className="notice small">Pop-ups are for staff who work tickets. You still get the bell and the unread count.</p>
        )}
        <fieldset disabled={!canAct}>
          <legend>How</legend>
          {check(
            'nc-sound',
            <>
              Play a sound{' '}
              <button type="button" className="link small" onClick={() => chime()}>
                Test
              </button>
            </>,
            prefs.sound,
            (v) => set('sound', v),
          )}
          {check('nc-desktop', 'Desktop notifications when I’m in another tab', prefs.desktop, turnDesktop, permission === 'unsupported')}
          {permission === 'denied' && (
            <p className="muted small">Your browser blocks notifications from the Back Office. Allow them in its site settings.</p>
          )}
        </fieldset>
        <fieldset disabled={!canAct}>
          <legend>What</legend>
          {check('nc-assigned', 'Tickets assigned to me', prefs.assigned, (v) => set('assigned', v))}
          {check('nc-unassigned', 'New tickets nobody has yet', prefs.unassigned, (v) => set('unassigned', v))}
          {check('nc-replies', 'New replies from customers', prefs.replies, (v) => set('replies', v))}
          {check('nc-sla', 'SLA due soon and overdue', prefs.slaWarnings, (v) => set('slaWarnings', v))}
          {check('nc-escalations', 'Escalations', prefs.escalations, (v) => set('escalations', v))}
        </fieldset>
        <fieldset disabled={!canAct}>
          <legend>Channels</legend>
          <div className="nc-channels">
            {sources.map((s) =>
              check(
                `nc-ch-${s}`,
                <>
                  <ChannelIcon source={s} size={14} /> {ticketSourceLabels[s]}
                </>,
                (prefs.channels ?? sources).includes(s),
                (v) => toggleChannel(s, v),
              ),
            )}
          </div>
        </fieldset>
        {error && (
          <p className="error" role="alert">
            {error}
          </p>
        )}
        <div className="row">
          <button type="submit" className="primary" disabled={busy}>
            {busy ? 'Saving…' : 'Save settings'}
          </button>
          <button type="button" className="secondary" onClick={onClose}>
            Cancel
          </button>
        </div>
      </form>
    </dialog>
  );
}
