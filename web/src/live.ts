// Live updates for the support desk: one SignalR connection to /hubs/support (the session cookie signs it in), shared by
// every page that listens. The hub only says what changed; pages reload that item. When the connection is down, pages
// keep polling, so nothing depends on it.
//
// Ticket changes also carry a sequence number. The full story of each one (what happened, the ticket's number, channel,
// owner) comes from GET /api/support/events?after=<last seen>: fetched straight after each push, after a reconnect and
// every minute, so events pushed by another server, or missed while offline, still arrive, each exactly once.

import { useEffect, useRef, useState } from 'react';
import { HubConnectionBuilder, HubConnectionState, LogLevel, type HubConnection } from '@microsoft/signalr';
import { api } from './api';

export interface LiveChange {
  kind: 'ticket' | 'chat' | 'presence' | 'read';
  id: string | null;
  /** For tickets: created, customer-reply, assigned, status, escalated, resolved, reopened, sla-*, updated. */
  event?: string;
  seq?: number | null;
  source?: string | null;
}

/** One ticket event, as the events log tells it (the subject is masked for notifications). */
export interface TicketEvent {
  id: number;
  ticketId: string;
  kind: string;
  source: string;
  utc: string;
  number: string;
  subject: string;
  status: string;
  assigneeId: string | null;
  detail: string | null;
  /** Who did it, when a person did (to skip telling them about their own action). */
  actorId: string | null;
}

export type LiveState = 'live' | 'reconnecting' | 'offline';

type Listener = (change: LiveChange) => void;
type EventListener = (event: TicketEvent) => void;

const listeners = new Set<Listener>();
const eventListeners = new Set<EventListener>();
const stateListeners = new Set<(state: LiveState) => void>();
let connection: HubConnection | null = null;
let starting: Promise<void> | null = null;
let state: LiveState = 'offline';

// Catch-up: the last event id fetched from the log, and the ids already handed out (pushes and catch-ups overlap).
let cursor: number | null = null;
const seen = new Set<number>();
let catchUpTimer: number | null = null;
let catchingUp: Promise<void> | null = null;
let again = false;

function setState(value: LiveState) {
  state = value;
  stateListeners.forEach((l) => l(value));
}

function markSeen(id: number) {
  seen.add(id);
  if (seen.size > 3000) {
    // Keep the newest; the cursor already covers everything older.
    const oldest = [...seen].sort((a, b) => a - b).slice(0, 1000);
    oldest.forEach((x) => seen.delete(x));
  }
}

async function catchUpNow(): Promise<void> {
  if (eventListeners.size === 0 && listeners.size === 0) return;
  if (cursor === null) {
    // First time: start from now, so nothing that happened before the page opened pops up.
    const r = await api<{ lastEventId: number }>(`/api/support/events?after=${Number.MAX_SAFE_INTEGER}&limit=1`);
    cursor = r.lastEventId;
    return;
  }
  for (let page = 0; page < 10; page++) {
    const r = await api<{ items: TicketEvent[]; lastEventId: number; reset: boolean }>(
      `/api/support/events?after=${cursor}&limit=200`,
    );
    if (r.reset) {
      // Too far behind (over 14 days): start from now and let pages reload everything.
      cursor = r.lastEventId;
      listeners.forEach((l) => l({ kind: 'ticket', id: null, event: 'updated' }));
      return;
    }
    for (const e of r.items) {
      cursor = Math.max(cursor, e.id);
      if (seen.has(e.id)) continue;
      markSeen(e.id);
      eventListeners.forEach((l) => l(e));
    }
    if (r.items.length < 200) return;
  }
}

/** Fetches what's new from the events log, soon (several pushes in a moment make one request). */
export function catchUp(delayMs = 250) {
  if (catchUpTimer !== null) return;
  catchUpTimer = window.setTimeout(() => {
    catchUpTimer = null;
    if (catchingUp) {
      again = true;
      return;
    }
    catchingUp = catchUpNow()
      .catch(() => {
        // Offline or signed out: the next push, reconnect or minute tries again.
      })
      .finally(() => {
        catchingUp = null;
        if (again) {
          again = false;
          catchUp(0);
        }
      });
  }, delayMs);
}

function ensureStarted() {
  if (connection && connection.state !== HubConnectionState.Disconnected) return;
  if (starting) return;
  if (!connection) {
    connection = new HubConnectionBuilder()
      .withUrl('/hubs/support', { withCredentials: true })
      .withAutomaticReconnect([0, 2000, 5000, 10000, 30000])
      .configureLogging(LogLevel.None)
      .build();
    connection.on('changed', (change: LiveChange) => {
      listeners.forEach((l) => l(change));
      if (change.kind === 'ticket') catchUp();
    });
    connection.onreconnecting(() => setState('reconnecting'));
    connection.onreconnected(() => {
      setState('live');
      catchUp(0);
      // Anything could have changed while we were away.
      listeners.forEach((l) => l({ kind: 'ticket', id: null, event: 'updated' }));
    });
    connection.onclose(() => {
      setState('offline');
      // Try again later; polling covers the gap.
      setTimeout(() => (listeners.size > 0 || eventListeners.size > 0) && ensureStarted(), 30000);
    });
  }
  setState(state === 'live' ? 'live' : 'reconnecting');
  starting = connection
    .start()
    .then(() => {
      setState('live');
      catchUp(0);
    })
    .catch(() => {
      setState('offline');
      setTimeout(() => (listeners.size > 0 || eventListeners.size > 0) && ensureStarted(), 30000);
    })
    .finally(() => {
      starting = null;
    });
}

export function isLive(): boolean {
  return connection?.state === HubConnectionState.Connected;
}

/** Live, reconnecting or offline: for the connection pill. */
export function useLiveState(): LiveState {
  const [value, setValue] = useState<LiveState>(state);
  useEffect(() => {
    stateListeners.add(setValue);
    setValue(state);
    return () => {
      stateListeners.delete(setValue);
    };
  }, []);
  return value;
}

/**
 * Calls onChange for live changes, and onPoll every pollMs (faster when there's no live connection). Returns whether the
 * live connection is up, so a page can say "Updates every few seconds" instead.
 */
export function useSupportLive(onChange: Listener, onPoll: () => void, pollMs = 30000, fallbackPollMs = 5000): boolean {
  const live = useLiveState() === 'live';
  const change = useRef(onChange);
  const poll = useRef(onPoll);
  change.current = onChange;
  poll.current = onPoll;

  useEffect(() => {
    const listener: Listener = (c) => change.current(c);
    listeners.add(listener);
    ensureStarted();
    return () => {
      listeners.delete(listener);
    };
  }, []);

  useEffect(() => {
    const timer = window.setInterval(() => {
      if (document.visibilityState === 'visible') poll.current();
    }, live ? pollMs : fallbackPollMs);
    return () => window.clearInterval(timer);
  }, [live, pollMs, fallbackPollMs]);

  return live;
}

/**
 * Calls onEvent once for each ticket event from now on, with its details, whether it was pushed or caught up after a
 * dropped connection. Checks the log every minute too (pushes from another server arrive that way), also from a
 * background tab, so notifications reach an agent working elsewhere.
 */
export function useTicketEvents(onEvent: EventListener, enabled = true) {
  const handler = useRef(onEvent);
  handler.current = onEvent;
  useEffect(() => {
    if (!enabled) return;
    const listener: EventListener = (e) => handler.current(e);
    eventListeners.add(listener);
    ensureStarted();
    catchUp(0);
    const timer = window.setInterval(() => catchUp(0), 60000);
    return () => {
      eventListeners.delete(listener);
      window.clearInterval(timer);
    };
  }, [enabled]);
}

/** Calls onChange for every live change (no polling), only while enabled: for listeners that aren't a page. */
export function useLiveChanges(onChange: Listener, enabled = true) {
  const handler = useRef(onChange);
  handler.current = onChange;
  useEffect(() => {
    if (!enabled) return;
    const listener: Listener = (c) => handler.current(c);
    listeners.add(listener);
    ensureStarted();
    return () => {
      listeners.delete(listener);
    };
  }, [enabled]);
}
