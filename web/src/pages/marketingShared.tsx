// Small pieces shared by the Marketing tabs (and the Contact centre and Ask & insights pages, which use the same
// growth kit): page header, the friendly "set up" card, skeletons, empty states, inline confirms, a debounce hook,
// plain HTML bars, icons and a loader hook. The kit's styles live in marketing.css (classes start with gx-).
import { useCallback, useEffect, useState, type ReactNode } from 'react';
import { errorMessage } from '../api';
import type { ConnectionStatus } from './marketingApi';
import './marketing.css';

// ---------- Icons (inline, decorative: always next to words) ----------

const iconPaths: Record<string, ReactNode> = {
  phone: <path d="M22 16.9v3a2 2 0 0 1-2.2 2 19.8 19.8 0 0 1-8.6-3.1 19.5 19.5 0 0 1-6-6A19.8 19.8 0 0 1 2.1 4.2 2 2 0 0 1 4.1 2h3a2 2 0 0 1 2 1.7c.1.9.4 1.8.7 2.7a2 2 0 0 1-.5 2.1L8 9.8a16 16 0 0 0 6 6l1.3-1.3a2 2 0 0 1 2.1-.4c.9.3 1.8.6 2.7.7a2 2 0 0 1 1.7 2z" />,
  phoneIn: (
    <>
      <path d="M16 2v6h6M22 2l-6 6" />
      <path d="M22 16.9v3a2 2 0 0 1-2.2 2 19.8 19.8 0 0 1-8.6-3.1 19.5 19.5 0 0 1-6-6A19.8 19.8 0 0 1 2.1 4.2 2 2 0 0 1 4.1 2h3a2 2 0 0 1 2 1.7c.1.9.4 1.8.7 2.7a2 2 0 0 1-.5 2.1L8 9.8a16 16 0 0 0 6 6l1.3-1.3a2 2 0 0 1 2.1-.4c.9.3 1.8.6 2.7.7a2 2 0 0 1 1.7 2z" />
    </>
  ),
  phoneOut: (
    <>
      <path d="M22 8V2h-6M16 8l6-6" />
      <path d="M22 16.9v3a2 2 0 0 1-2.2 2 19.8 19.8 0 0 1-8.6-3.1 19.5 19.5 0 0 1-6-6A19.8 19.8 0 0 1 2.1 4.2 2 2 0 0 1 4.1 2h3a2 2 0 0 1 2 1.7c.1.9.4 1.8.7 2.7a2 2 0 0 1-.5 2.1L8 9.8a16 16 0 0 0 6 6l1.3-1.3a2 2 0 0 1 2.1-.4c.9.3 1.8.6 2.7.7a2 2 0 0 1 1.7 2z" />
    </>
  ),
  hangup: (
    <path d="M10.7 13.3a16 16 0 0 0 3.4 2.6l1.3-1.3a2 2 0 0 1 2.1-.4c.9.3 1.8.6 2.7.7a2 2 0 0 1 1.7 2v3a2 2 0 0 1-2.2 2A19.8 19.8 0 0 1 3.1 4.2 2 2 0 0 1 5.1 2h3a2 2 0 0 1 2 1.7c.1.9.4 1.8.7 2.7a2 2 0 0 1-.5 2.1L9 9.8M22 2 2 22" />
  ),
  plug: <path d="M12 22v-5M9 8V2M15 8V2M18 8v5a4 4 0 0 1-4 4h-4a4 4 0 0 1-4-4V8z" />,
  search: (
    <>
      <circle cx="11" cy="11" r="7" />
      <path d="m21 21-4.3-4.3" />
    </>
  ),
  sparkles: (
    <path d="M9.9 15.5A2 2 0 0 0 8.5 14l-6.1-1.6a.5.5 0 0 1 0-1L8.5 9.9A2 2 0 0 0 10 8.5l1.6-6.1a.5.5 0 0 1 1 0L14 8.5A2 2 0 0 0 15.5 10l6.1 1.6a.5.5 0 0 1 0 1L15.5 14a2 2 0 0 0-1.4 1.4l-1.6 6.1a.5.5 0 0 1-1 0zM20 3v4M22 5h-4" />
  ),
  check: <path d="M20 6 9 17l-5-5" />,
  x: <path d="M18 6 6 18M6 6l12 12" />,
  mail: (
    <>
      <rect x="2" y="4" width="20" height="16" rx="2" />
      <path d="m22 7-10 6L2 7" />
    </>
  ),
  sms: <path d="M21 15a2 2 0 0 1-2 2H7l-4 4V5a2 2 0 0 1 2-2h14a2 2 0 0 1 2 2z" />,
  shield: <path d="M12 22s8-4 8-10V5l-8-3-8 3v7c0 6 8 10 8 10z" />,
  alert: <path d="M10.3 3.9 1.8 18a2 2 0 0 0 1.7 3h17a2 2 0 0 0 1.7-3L13.7 3.9a2 2 0 0 0-3.4 0zM12 9v4M12 17h.01" />,
  users: (
    <>
      <path d="M16 21v-2a4 4 0 0 0-4-4H6a4 4 0 0 0-4 4v2" />
      <circle cx="9" cy="7" r="4" />
      <path d="M22 21v-2a4 4 0 0 0-3-3.9M16 3.1a4 4 0 0 1 0 7.8" />
    </>
  ),
  clock: (
    <>
      <circle cx="12" cy="12" r="10" />
      <path d="M12 6v6l4 2" />
    </>
  ),
  mapPin: (
    <>
      <path d="M20 10c0 6-8 12-8 12s-8-6-8-12a8 8 0 0 1 16 0z" />
      <circle cx="12" cy="10" r="3" />
    </>
  ),
  star: <path d="m12 2 3.1 6.3 6.9 1-5 4.9 1.2 6.8-6.2-3.2-6.2 3.2L7 14.2 2 9.3l6.9-1z" />,
  globe: (
    <>
      <circle cx="12" cy="12" r="10" />
      <path d="M2 12h20M12 2a15.3 15.3 0 0 1 4 10 15.3 15.3 0 0 1-4 10 15.3 15.3 0 0 1-4-10 15.3 15.3 0 0 1 4-10z" />
    </>
  ),
  copy: (
    <>
      <rect x="9" y="9" width="13" height="13" rx="2" />
      <path d="M5 15H4a2 2 0 0 1-2-2V4a2 2 0 0 1 2-2h9a2 2 0 0 1 2 2v1" />
    </>
  ),
  edit: <path d="M12 20h9M16.5 3.5a2.1 2.1 0 0 1 3 3L7 19l-4 1 1-4z" />,
  send: <path d="m22 2-7 20-4-9-9-4zM22 2 11 13" />,
  chart: <path d="M3 3v18h18M7 16v-4M12 16V8M17 16v-7" />,
  inbox: (
    <>
      <path d="M22 12h-6l-2 3h-4l-2-3H2" />
      <path d="M5.5 5.1 2 12v6a2 2 0 0 0 2 2h16a2 2 0 0 0 2-2v-6l-3.5-6.9A2 2 0 0 0 16.8 4H7.2a2 2 0 0 0-1.7 1.1z" />
    </>
  ),
  heart: <path d="M19 14c1.5-1.5 3-3.2 3-5.5A5.5 5.5 0 0 0 16.5 3c-1.8 0-3 .5-4.5 2-1.5-1.5-2.7-2-4.5-2A5.5 5.5 0 0 0 2 8.5c0 2.3 1.5 4 3 5.5l7 7z" />,
  mic: (
    <>
      <rect x="9" y="2" width="6" height="12" rx="3" />
      <path d="M19 10v1a7 7 0 0 1-14 0v-1M12 18v4" />
    </>
  ),
  pause: <path d="M8 5v14M16 5v14" />,
  transfer: <path d="M17 3l4 4-4 4M3 7h18M7 21l-4-4 4-4M21 17H3" />,
  back: <path d="M19 12H5M12 19l-7-7 7-7" />,
  circle: <circle cx="12" cy="12" r="9" />,
};

export type IconName = keyof typeof iconPaths;

export function Icon({ name, size = 18, className }: { name: IconName; size?: number; className?: string }) {
  return (
    <svg
      className={`gx-icon${className ? ` ${className}` : ''}`}
      width={size}
      height={size}
      viewBox="0 0 24 24"
      fill="none"
      stroke="currentColor"
      strokeWidth={2}
      strokeLinecap="round"
      strokeLinejoin="round"
      aria-hidden="true"
      focusable="false"
    >
      {iconPaths[name]}
    </svg>
  );
}

// ---------- Page header: navy title, one line of purpose, main action on the right ----------

export function PageHeader({ title, purpose, actions }: { title: string; purpose: ReactNode; actions?: ReactNode }) {
  return (
    <header className="gx-head">
      <div className="gx-head-text">
        <h1>{title}</h1>
        <p className="gx-purpose">{purpose}</p>
      </div>
      {actions && <div className="gx-head-actions">{actions}</div>}
    </header>
  );
}

// ---------- Setup card ("not connected") ----------

/** A friendly "connect this" card: what connecting unlocks, the settings as a checklist, and what works without it. */
export function SetupCard({
  icon = 'plug',
  title,
  unlocks,
  settings,
  settingsNote,
  stillWorks,
  children,
}: {
  icon?: IconName;
  title: string;
  unlocks: ReactNode;
  /** Settings still to add (shown unticked) or steps with a done state. */
  settings: (string | { label: ReactNode; done: boolean; code?: boolean })[];
  settingsNote?: ReactNode;
  stillWorks?: ReactNode;
  children?: ReactNode;
}) {
  return (
    <div className="card gx-setup" role="status">
      <div className="gx-setup-icon" aria-hidden="true">
        <Icon name={icon} size={24} />
      </div>
      <div className="gx-setup-body">
        <h2 className="gx-setup-title">
          {title} <span className="badge warn">Not connected</span>
        </h2>
        <p className="gx-setup-unlocks">{unlocks}</p>
        {settings.length > 0 && (
          <>
            <p className="gx-setup-label">{settingsNote ?? 'Add these settings on the server, then restart:'}</p>
            <ul className={`gx-checklist${settings.some((x) => typeof x !== 'string' && x.code === false) ? ' prose' : ''}`}>
              {settings.map((s, i) => {
                const item = typeof s === 'string' ? { label: s, done: false, code: true } : s;
                return (
                  <li key={i} className={item.done ? 'done' : undefined}>
                    <span className="gx-check-mark" aria-hidden="true">
                      {item.done && <Icon name="check" size={12} />}
                    </span>
                    {item.code !== false && typeof item.label === 'string' ? <code>{item.label}</code> : item.label}
                    <span className="visually-hidden">{item.done ? ' (done)' : ' (to do)'}</span>
                  </li>
                );
              })}
            </ul>
          </>
        )}
        {children}
        {stillWorks && (
          <p className="gx-still">
            <Icon name="check" size={16} /> <span>{stillWorks}</span>
          </p>
        )}
      </div>
    </div>
  );
}

export function NotConnected({ status, what, still }: { status: ConnectionStatus; what?: string; still?: string }) {
  return (
    <SetupCard
      title={status.name}
      unlocks={what ?? status.message}
      settings={status.missingSettings}
      settingsNote={
        <>
          Add these settings on the server (environment variables use <code>__</code> for <code>:</code>), then restart:
        </>
      }
      stillWorks={still}
    >
      <p className="muted small gx-setup-foot">Keys and secrets are only read from server settings. They're never shown or logged.</p>
    </SetupCard>
  );
}

export function ConnectedNote({ status }: { status: ConnectionStatus }) {
  return (
    <p className="gx-connected small">
      <span className="badge ok">
        <Icon name="check" size={14} /> Connected
      </span>{' '}
      <span className="muted">{status.message}</span>
    </p>
  );
}

// ---------- Loading and empty states ----------

/** Grey placeholder lines while something loads. */
export function Skeleton({ rows = 3, label = 'Loading…', variant = 'lines' }: { rows?: number; label?: string; variant?: 'lines' | 'cards' | 'table' }) {
  return (
    <div className={`gx-skeleton gx-skeleton-${variant}`} role="status" aria-live="polite">
      <span className="visually-hidden">{label}</span>
      {Array.from({ length: rows }, (_, i) => (
        <span key={i} className="gx-skel-item" aria-hidden="true">
          <span className="gx-skel-line" style={{ width: `${88 - ((i * 17) % 40)}%` }} />
          {variant !== 'lines' && <span className="gx-skel-line short" />}
        </span>
      ))}
    </div>
  );
}

export function EmptyState({ icon = 'inbox', title, text, action }: { icon?: IconName; title: string; text?: ReactNode; action?: ReactNode }) {
  return (
    <div className="gx-empty">
      <span className="gx-empty-icon" aria-hidden="true">
        <Icon name={icon} size={22} />
      </span>
      <p className="gx-empty-title">{title}</p>
      {text && <p className="gx-empty-text">{text}</p>}
      {action && <div className="gx-empty-action">{action}</div>}
    </div>
  );
}

// ---------- Inline confirm (instead of window.confirm) ----------

/** A button that asks "are you sure?" in place, with the consequence spelled out. */
export function ConfirmButton({
  label,
  question,
  confirmLabel,
  onConfirm,
  className = 'secondary',
  tone = 'warn',
  disabled,
}: {
  label: ReactNode;
  question: ReactNode;
  confirmLabel: string;
  onConfirm: () => void;
  className?: string;
  tone?: 'warn' | 'bad';
  disabled?: boolean;
}) {
  const [asking, setAsking] = useState(false);
  if (!asking)
    return (
      <button type="button" className={className} disabled={disabled} onClick={() => setAsking(true)}>
        {label}
      </button>
    );
  return (
    <InlineConfirm
      question={question}
      confirmLabel={confirmLabel}
      tone={tone}
      onConfirm={() => {
        setAsking(false);
        onConfirm();
      }}
      onCancel={() => setAsking(false)}
    />
  );
}

/** The question and two buttons; focus goes to the safe choice. */
export function InlineConfirm({
  question,
  confirmLabel,
  onConfirm,
  onCancel,
  tone = 'warn',
}: {
  question: ReactNode;
  confirmLabel: string;
  onConfirm: () => void;
  onCancel: () => void;
  tone?: 'warn' | 'bad';
}) {
  return (
    <span className={`gx-confirm ${tone}`} role="alertdialog" aria-label="Please confirm">
      <span className="gx-confirm-q">{question}</span>
      <span className="gx-confirm-actions">
        <button type="button" className={tone === 'bad' ? 'danger' : 'primary'} onClick={onConfirm}>
          {confirmLabel}
        </button>
        <button type="button" className="secondary" onClick={onCancel} autoFocus>
          Cancel
        </button>
      </span>
    </span>
  );
}

// ---------- Hooks ----------

/** The value, once it has stopped changing for `ms`. */
export function useDebounced<T>(value: T, ms = 300): T {
  const [debounced, setDebounced] = useState(value);
  useEffect(() => {
    const t = window.setTimeout(() => setDebounced(value), ms);
    return () => window.clearTimeout(t);
  }, [value, ms]);
  return debounced;
}

// ---------- Bars, score ----------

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

export function scoreTone(value: number): 'ok' | 'warn' | 'neutral' {
  return value >= 70 ? 'ok' : value >= 40 ? 'warn' : 'neutral';
}

export function Score({ value }: { value: number }) {
  return (
    <span className={`badge ${scoreTone(value)}`} title="Lead score out of 100">
      {value}
    </span>
  );
}

/** The score as a number with a small bar under it. */
export function ScoreBar({ value }: { value: number }) {
  const tone = scoreTone(value);
  return (
    <span className={`gx-score ${tone}`} title="Lead score out of 100">
      <span className="gx-score-num">{value}</span>
      <span className="gx-score-track" aria-hidden="true">
        <span className="gx-score-fill" style={{ width: `${Math.max(3, Math.min(100, value))}%` }} />
      </span>
      <span className="visually-hidden"> out of 100</span>
    </span>
  );
}

export function blank(text: string | null | undefined, empty = '—'): string {
  return text && text.trim() ? text : empty;
}
