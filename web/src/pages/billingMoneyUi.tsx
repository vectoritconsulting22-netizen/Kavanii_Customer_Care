// Shared parts for the billing money screens (Invoices, Payments, Unpaid, Approvals, Disputes, Export, Notices,
// Costs and margin, Plans and pricing): summary tiles that filter, one filter bar, a side panel and remembered
// filters. Styles are in billingMoney.css; every class starts with "bm-".
import { useEffect, useRef, useState, type CSSProperties, type MouseEvent, type ReactNode } from 'react';
import { Icon } from './shellIcons';
import './billingMoney.css';

// ---------- Remembered state ----------

/** Like useState, but remembered for the browser tab (sessionStorage), so a filter survives moving between tabs. */
export function useStoredState<T>(key: string, initial: T): [T, (value: T) => void] {
  const storageKey = `kbo.bm.${key}`;
  const [value, setValue] = useState<T>(() => {
    try {
      const raw = window.sessionStorage.getItem(storageKey);
      return raw == null ? initial : (JSON.parse(raw) as T);
    } catch {
      return initial;
    }
  });
  function set(next: T) {
    setValue(next);
    try {
      window.sessionStorage.setItem(storageKey, JSON.stringify(next));
    } catch {
      // Remembering is only a convenience.
    }
  }
  return [value, set];
}

// ---------- Section header ----------

/** The line at the top of a tab: a heading, one plain sentence and the main actions on the right. */
export function BmHead({ id, title, sub, actions }: { id: string; title: ReactNode; sub?: ReactNode; actions?: ReactNode }) {
  return (
    <div className="bm-head">
      <div className="bm-head-text">
        <h2 id={id}>{title}</h2>
        {sub && <p className="bm-head-sub">{sub}</p>}
      </div>
      {actions && <div className="bm-head-actions">{actions}</div>}
    </div>
  );
}

// ---------- Summary tiles ----------

export type Tone = 'accent' | 'ok' | 'warn' | 'bad' | 'neutral';

export interface TileSpec {
  id: string;
  label: string;
  value: ReactNode;
  note?: ReactNode;
  tone?: Tone;
  pressed?: boolean;
  onClick?: () => void;
}

/** Summary numbers. A tile with onClick is a toggle button that filters the list below. */
export function BmTiles({ label, tiles, columns }: { label: string; tiles: TileSpec[]; columns?: number }) {
  return (
    <div className="bm-tiles" role="group" aria-label={label} style={columns ? ({ '--bm-cols': columns } as CSSProperties) : undefined}>
      {tiles.map((t) => {
        const body = (
          <>
            <span className="bm-tile-label">{t.label}</span>
            <span className="bm-tile-value">{t.value}</span>
            {t.note != null && <span className="bm-tile-note">{t.note}</span>}
          </>
        );
        return t.onClick ? (
          <button key={t.id} type="button" className={`bm-tile tone-${t.tone ?? 'accent'}`} aria-pressed={!!t.pressed} onClick={t.onClick}>
            {body}
          </button>
        ) : (
          <div key={t.id} className={`bm-tile tone-${t.tone ?? 'accent'}`}>
            {body}
          </div>
        );
      })}
    </div>
  );
}

// ---------- Filter bar ----------

/** One bar above a list: search, chips and selects. Shows "Clear filters" while anything is set. */
export function BmFilterBar({ children, active, onClear, end }: { children: ReactNode; active: boolean; onClear: () => void; end?: ReactNode }) {
  return (
    <div className="bm-filters">
      {children}
      <div className="bm-filters-end">
        {active && (
          <button type="button" className="link bm-clear" onClick={onClear}>
            Clear filters
          </button>
        )}
        {end}
      </div>
    </div>
  );
}

/** A small labelled select for the filter bar. */
export function BmSelect({
  id,
  label,
  value,
  onChange,
  options,
}: {
  id: string;
  label: string;
  value: string;
  onChange: (value: string) => void;
  options: { value: string; label: string }[];
}) {
  return (
    <div className="bm-select">
      <label htmlFor={id}>{label}</label>
      <select id={id} value={value} onChange={(e) => onChange(e.target.value)}>
        {options.map((o) => (
          <option key={o.value} value={o.value}>
            {o.label}
          </option>
        ))}
      </select>
    </div>
  );
}

// ---------- Messages ----------

export function BmNotice({ error, message }: { error: string | null; message: string | null }) {
  return (
    <>
      {error && (
        <p className="error bm-msg" role="alert">
          {error}
        </p>
      )}
      <div role="status">{message && <p className="notice ok bm-msg">{message}</p>}</div>
    </>
  );
}

/** Longer help, folded away until wanted. */
export function BmHelp({ summary = 'How this works', children }: { summary?: string; children: ReactNode }) {
  return (
    <details className="bm-help">
      <summary>{summary}</summary>
      <div className="bm-help-body">{children}</div>
    </details>
  );
}

/** Label and value pairs, for a side panel. */
export function BmFacts({ items }: { items: [string, ReactNode][] }) {
  return (
    <dl className="bm-facts">
      {items.map(([k, v]) => (
        <div key={k}>
          <dt>{k}</dt>
          <dd>{v}</dd>
        </div>
      ))}
    </dl>
  );
}

// ---------- Side panel ----------

/**
 * A panel that slides in from the right over the list. Esc, the close button or the backdrop closes it; focus moves
 * to its heading and back to where it was on close.
 */
export function BmDrawer({
  title,
  sub,
  onClose,
  children,
  wide,
}: {
  title: ReactNode;
  sub?: ReactNode;
  onClose: () => void;
  children: ReactNode;
  wide?: boolean;
}) {
  const heading = useRef<HTMLHeadingElement>(null);
  const close = useRef(onClose);
  close.current = onClose;

  useEffect(() => {
    const before = document.activeElement as HTMLElement | null;
    heading.current?.focus();
    function onKey(e: KeyboardEvent) {
      if (e.key === 'Escape' && !(e.target as HTMLElement).closest('.core-confirm')) close.current();
    }
    window.addEventListener('keydown', onKey);
    document.body.classList.add('bm-drawer-open');
    return () => {
      window.removeEventListener('keydown', onKey);
      document.body.classList.remove('bm-drawer-open');
      before?.focus?.();
    };
  }, []);

  return (
    <div className="bm-drawer-wrap">
      <div className="bm-backdrop" onClick={() => close.current()} aria-hidden="true" />
      <div className={`bm-drawer${wide ? ' wide' : ''}`} role="dialog" aria-modal="true" aria-labelledby="bm-drawer-title">
        <div className="bm-drawer-head">
          <div className="bm-drawer-title">
            <h2 id="bm-drawer-title" ref={heading} tabIndex={-1}>
              {title}
            </h2>
            {sub && <p className="muted small">{sub}</p>}
          </div>
          <button type="button" className="bm-icon-button" onClick={() => close.current()} aria-label="Close">
            <Icon name="close" size={18} />
          </button>
        </div>
        <div className="bm-drawer-body">{children}</div>
      </div>
    </div>
  );
}

// ---------- Small helpers ----------

export function sumCents<T>(items: T[], pick: (item: T) => number): number {
  return items.reduce((total, item) => total + pick(item), 0);
}

export function includesText(haystack: (string | null | undefined)[], needle: string): boolean {
  const n = needle.trim().toLowerCase();
  if (!n) return true;
  return haystack.some((h) => h != null && h.toLowerCase().includes(n));
}

/** Makes a whole row open its side panel on click. The row also holds a real button, for keyboard users. */
export function rowOpen(open: () => void) {
  return {
    className: 'bm-row',
    onClick: (event: MouseEvent<HTMLElement>) => {
      const target = event.target as HTMLElement;
      if (target.closest('a, button, input, select, textarea, label, summary')) return;
      if (window.getSelection()?.toString()) return;
      open();
    },
  };
}
