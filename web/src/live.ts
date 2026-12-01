// Live updates for the support desk: one SignalR connection to /hubs/support (the session cookie signs it in), shared by
// every page that listens. The hub only says what changed; pages reload that item. When the connection is down, pages
// keep polling, so nothing depends on it.

import { useEffect, useRef, useState } from 'react';
import { HubConnectionBuilder, HubConnectionState, LogLevel, type HubConnection } from '@microsoft/signalr';

export interface LiveChange {
  kind: 'ticket' | 'chat' | 'presence';
  id: string | null;
}

type Listener = (change: LiveChange) => void;

const listeners = new Set<Listener>();
const stateListeners = new Set<(connected: boolean) => void>();
let connection: HubConnection | null = null;
let starting: Promise<void> | null = null;

function setConnected(value: boolean) {
  stateListeners.forEach((l) => l(value));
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
    connection.on('changed', (change: LiveChange) => listeners.forEach((l) => l(change)));
    connection.onreconnecting(() => setConnected(false));
    connection.onreconnected(() => setConnected(true));
    connection.onclose(() => {
      setConnected(false);
      // Try again later; polling covers the gap.
      setTimeout(() => listeners.size > 0 && ensureStarted(), 30000);
    });
  }
  starting = connection
    .start()
    .then(() => setConnected(true))
    .catch(() => {
      setConnected(false);
      setTimeout(() => listeners.size > 0 && ensureStarted(), 30000);
    })
    .finally(() => {
      starting = null;
    });
}

export function isLive(): boolean {
  return connection?.state === HubConnectionState.Connected;
}

/**
 * Calls onChange for live changes, and onPoll every pollMs (faster when there's no live connection). Returns whether the
 * live connection is up, so a page can say "Updates every few seconds" instead.
 */
export function useSupportLive(onChange: Listener, onPoll: () => void, pollMs = 30000, fallbackPollMs = 5000): boolean {
  const [connected, setConnectedState] = useState(isLive());
  const change = useRef(onChange);
  const poll = useRef(onPoll);
  change.current = onChange;
  poll.current = onPoll;

  useEffect(() => {
    const listener: Listener = (c) => change.current(c);
    listeners.add(listener);
    stateListeners.add(setConnectedState);
    ensureStarted();
    return () => {
      listeners.delete(listener);
      stateListeners.delete(setConnectedState);
    };
  }, []);

  useEffect(() => {
    const timer = window.setInterval(() => {
      if (document.visibilityState === 'visible') poll.current();
    }, connected ? pollMs : fallbackPollMs);
    return () => window.clearInterval(timer);
  }, [connected, pollMs, fallbackPollMs]);

  return connected;
}
