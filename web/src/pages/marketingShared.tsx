// Small pieces shared by the Marketing tabs: the "Not connected" card, plain HTML bars and a loader hook.
import { useCallback, useEffect, useState } from 'react';
import { errorMessage } from '../api';
import type { ConnectionStatus } from './marketingApi';

export function NotConnected({ status, what }: { status: ConnectionStatus; what?: string }) {
  return (
    <div className="card mkt-not-connected" role="status">
      <h3>
        {status.name}: not connected <span className="badge warn">Not connected</span>
      </h3>
      {what && <p>{what}</p>}
      <p>Add these settings on the server (environment variables use <code>__</code> for <code>:</code>), then restart:</p>
      <ul className="mkt-settings">
        {status.missingSettings.map((s) => (
          <li key={s}>
            <code>{s}</code>
          </li>
        ))}
      </ul>
      <p className="muted small">Keys and secrets are only read from server settings. They're never shown or logged.</p>
    </div>
  );
}

export function ConnectedNote({ status }: { status: ConnectionStatus }) {
  return (
    <p className="muted small">
      <span className="badge ok">Connected</span> {status.message}
    </p>
  );
}

/** A horizontal bar chart in plain HTML. Values are scaled to the largest. */
export function Bars({
  rows,
  format = (n) => String(n),
  label,
}: {
  rows: { key: string; value: number; note?: string }[];
  format?: (n: number) => string;
  label: string;
}) {
  const max = Math.max(1, ...rows.map((r) => r.value));
  if (rows.length === 0) return <p className="muted">No data for this period.</p>;
  return (
    <ul className="mkt-bars" aria-label={label}>
      {rows.map((r) => (
        <li key={r.key}>
          <span className="mkt-bar-label break" title={r.key}>
            {r.key || '(not set)'}
          </span>
          <span className="mkt-bar-track" aria-hidden="true">
            <span className="mkt-bar-fill" style={{ width: `${(r.value / max) * 100}%` }} />
          </span>
          <span className="mkt-bar-value">
            {format(r.value)}
            {r.note && <span className="muted small"> {r.note}</span>}
          </span>
        </li>
      ))}
    </ul>
  );
}

export function ErrorText({ error }: { error: string | null }) {
  return error ? (
    <p className="error" role="alert">
      {error}
    </p>
  ) : null;
}

/** Loads data with a reload function; keeps the last error as text. */
export function useLoad<T>(load: () => Promise<T>, deps: unknown[]) {
  const [data, setData] = useState<T | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [raw, setRaw] = useState<unknown>(null);
  // eslint-disable-next-line react-hooks/exhaustive-deps
  const reload = useCallback(() => {
    load()
      .then((d) => {
        setData(d);
        setError(null);
        setRaw(null);
      })
      .catch((e) => {
        setError(errorMessage(e));
        setRaw(e);
      });
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, deps);
  useEffect(reload, [reload]);
  return { data, setData, error, raw, reload };
}

export function Score({ value }: { value: number }) {
  const tone = value >= 70 ? 'ok' : value >= 40 ? 'warn' : 'neutral';
  return (
    <span className={`badge ${tone}`} title="Lead score out of 100">
      {value}
    </span>
  );
}

export function blank(text: string | null | undefined, empty = '—'): string {
  return text && text.trim() ? text : empty;
}
