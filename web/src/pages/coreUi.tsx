// Small presentation helpers shared by the core screens (Home, Customers, Trials, Billing, Staff, Audit, Sign in):
// a page header, a search box with an icon, filter chips, skeleton rows, empty states, clickable table rows and an
// inline confirm that replaces window.confirm. Styles are in core.css (all classes start with "core-").
import { useCallback, useEffect, useRef, useState, type MouseEvent, type ReactNode, type Ref } from 'react';
import { Icon, type IconName } from './shellIcons';
import './core.css';

// ---------- Page header ----------

export function PageHeader({
  title,
  sub,
  actions,
  headingRef,
  headingId,
}: {
  title: ReactNode;
  sub?: ReactNode;
  actions?: ReactNode;
  headingRef?: Ref<HTMLHeadingElement>;
  headingId?: string;
}) {
  return (
    <header className="core-head">
      <div className="core-head-text">
        <h1 id={headingId} ref={headingRef} tabIndex={headingRef ? -1 : undefined}>
          {title}
        </h1>
        {sub && <p className="core-head-sub">{sub}</p>}
      </div>
      {actions && <div className="core-head-actions">{actions}</div>}
    </header>
  );
}

// ---------- Search ----------

/** The value, once it has stopped changing for `ms` milliseconds. */
export function useDebounced<T>(value: T, ms = 300): T {
  const [settled, setSettled] = useState(value);
  useEffect(() => {
    const timer = window.setTimeout(() => setSettled(value), ms);
    return () => window.clearTimeout(timer);
  }, [value, ms]);
  return settled;
}

export function SearchBox({
  id,
  label,
  placeholder,
  value,
  onChange,
  busy,
}: {
  id: string;
  label: string;
  placeholder?: string;
  value: string;
  onChange: (value: string) => void;
  busy?: boolean;
}) {
  return (
    <div className="core-search">
      <label htmlFor={id} className="visually-hidden">
        {label}
      </label>
      <span className="core-search-icon" aria-hidden="true">
        <Icon name="search" size={18} />
      </span>
      <input
        id={id}
        type="search"
        placeholder={placeholder}
        value={value}
        autoComplete="off"
        onChange={(e) => onChange(e.target.value)}
        onKeyDown={(e) => {
          if (e.key === 'Escape' && value) {
            e.preventDefault();
            onChange('');
          }
        }}
      />
      {busy && <span className="core-search-spin" aria-hidden="true" />}
    </div>
  );
}

// ---------- Filter chips ----------

export interface ChipOption {
  value: string;
  label: string;
  count?: number | null;
}

export function FilterChips({
  label,
  options,
  value,
  onChange,
}: {
  label: string;
  options: ChipOption[];
  value: string;
  onChange: (value: string) => void;
}) {
  return (
    <div className="core-chips" role="group" aria-label={label}>
      {options.map((o) => (
        <button
          key={o.value || 'all'}
          type="button"
          className="core-chip"
          aria-pressed={value === o.value}
          onClick={() => onChange(o.value)}
        >
          {o.label}
          {o.count != null && <span className="core-chip-count">{o.count}</span>}
        </button>
      ))}
    </div>
  );
}

// ---------- Loading and empty states ----------

export function SkeletonRows({ columns, rows = 6 }: { columns: number; rows?: number }) {
  return (
    <tbody className="core-skeleton-body" aria-hidden="true">
      {Array.from({ length: rows }, (_, r) => (
        <tr key={r}>
          {Array.from({ length: columns }, (_, c) => (
            <td key={c}>
              <span className="core-skel" style={{ width: `${45 + ((r * 7 + c * 13) % 45)}%` }} />
            </td>
          ))}
        </tr>
      ))}
    </tbody>
  );
}

/** A grey placeholder while something loads; `label` is read to screen readers. */
export function Skeleton({ lines = 3, label }: { lines?: number; label: string }) {
  return (
    <div className="core-skeleton" role="status" aria-live="polite">
      <span className="visually-hidden">{label}</span>
      {Array.from({ length: lines }, (_, i) => (
        <span key={i} className="core-skel" style={{ width: `${90 - ((i * 17) % 40)}%` }} aria-hidden="true" />
      ))}
    </div>
  );
}

export function EmptyState({ title, children, icon = 'search' }: { title: string; children?: ReactNode; icon?: IconName }) {
  return (
    <div className="core-empty">
      <span className="core-empty-icon" aria-hidden="true">
        <Icon name={icon} size={22} />
      </span>
      <p className="core-empty-title">{title}</p>
      {children && <div className="core-empty-body">{children}</div>}
    </div>
  );
}

// ---------- Clickable rows ----------

/**
 * Makes a whole table row open `href` on click. The row still holds a real link for keyboard and screen-reader
 * users; clicks on links, buttons and fields inside the row, and text selection, are left alone.
 */
export function rowLink(href: string) {
  return {
    className: 'core-row-link',
    onClick: (event: MouseEvent<HTMLElement>) => {
      const target = event.target as HTMLElement;
      if (target.closest('a, button, input, select, textarea, label, summary')) return;
      if (window.getSelection()?.toString()) return;
      if (event.ctrlKey || event.metaKey) {
        window.open(href, '_blank', 'noopener');
        return;
      }
      window.location.href = href;
    },
  };
}

// ---------- Sorting ----------

export type SortDir = 'asc' | 'desc';

export function useSort<K extends string>(initial: K, dir: SortDir = 'asc') {
  const [sort, setSort] = useState<{ key: K; dir: SortDir }>({ key: initial, dir });
  const toggle = useCallback(
    (key: K) => setSort((s) => (s.key === key ? { key, dir: s.dir === 'asc' ? 'desc' : 'asc' } : { key, dir: 'asc' })),
    [],
  );
  return { sort, toggle };
}

export function SortHeader<K extends string>({
  label,
  sortKey,
  sort,
  onSort,
  className,
}: {
  label: string;
  sortKey: K;
  sort: { key: K; dir: SortDir };
  onSort: (key: K) => void;
  className?: string;
}) {
  const active = sort.key === sortKey;
  return (
    <th scope="col" className={className} aria-sort={active ? (sort.dir === 'asc' ? 'ascending' : 'descending') : 'none'}>
      <button type="button" className="core-sort" onClick={() => onSort(sortKey)}>
        {label}
        <span className={`core-sort-mark${active ? ' on' : ''}`} aria-hidden="true">
          {active ? (sort.dir === 'asc' ? '▲' : '▼') : '▲'}
        </span>
      </button>
    </th>
  );
}

// ---------- Inline confirm ----------

interface PendingConfirm {
  message: string;
  confirmLabel: string;
  danger: boolean;
  resolve: (ok: boolean) => void;
}

/**
 * An in-page replacement for window.confirm: `await ask(message)` resolves true or false, and `ui` (render it where
 * the confirm should appear, next to the action) shows the question with Confirm and Cancel buttons.
 */
export function useInlineConfirm(): [
  (message: string, options?: { confirmLabel?: string; danger?: boolean }) => Promise<boolean>,
  ReactNode,
] {
  const [pending, setPending] = useState<PendingConfirm | null>(null);
  const ask = useCallback(
    (message: string, options?: { confirmLabel?: string; danger?: boolean }) =>
      new Promise<boolean>((resolve) => {
        setPending((old) => {
          old?.resolve(false);
          return {
            message,
            confirmLabel: options?.confirmLabel ?? 'Yes, go ahead',
            danger: options?.danger ?? false,
            resolve,
          };
        });
      }),
    [],
  );
  const ui = pending ? (
    <InlineConfirm
      pending={pending}
      onAnswer={(ok) => {
        pending.resolve(ok);
        setPending(null);
      }}
    />
  ) : null;
  return [ask, ui];
}

function InlineConfirm({ pending, onAnswer }: { pending: PendingConfirm; onAnswer: (ok: boolean) => void }) {
  const yes = useRef<HTMLButtonElement>(null);
  const [title, ...rest] = pending.message.split('\n\n');
  useEffect(() => {
    yes.current?.focus();
  }, [pending]);
  return (
    <div
      className={`core-confirm${pending.danger ? ' danger' : ''}`}
      role="alertdialog"
      aria-labelledby="core-confirm-title"
      aria-describedby={rest.length ? 'core-confirm-body' : undefined}
      onKeyDown={(e) => {
        if (e.key === 'Escape') {
          e.preventDefault();
          onAnswer(false);
        }
      }}
    >
      <p id="core-confirm-title" className="core-confirm-title">
        {title}
      </p>
      {rest.length > 0 && (
        <p id="core-confirm-body" className="core-confirm-body">
          {rest.join('\n\n')}
        </p>
      )}
      <div className="row">
        <button ref={yes} type="button" className={pending.danger ? 'danger' : 'primary'} onClick={() => onAnswer(true)}>
          {pending.confirmLabel}
        </button>
        <button type="button" className="secondary" onClick={() => onAnswer(false)}>
          Cancel
        </button>
      </div>
    </div>
  );
}

// ---------- Pager ----------

export function Pager({
  page,
  pages,
  total,
  noun,
  onPage,
  disabled,
  prevLabel = 'Previous',
  nextLabel = 'Next',
}: {
  page: number;
  pages: number;
  total?: number;
  noun?: string;
  onPage: (page: number) => void;
  disabled?: boolean;
  prevLabel?: string;
  nextLabel?: string;
}) {
  return (
    <nav className="core-pager" aria-label="Pages">
      <span className="muted small">
        {total != null && noun ? `${total.toLocaleString('en-AU')} ${noun} · ` : ''}Page {page} of {pages}
      </span>
      <div className="row">
        <button type="button" className="secondary" disabled={disabled || page <= 1} onClick={() => onPage(page - 1)}>
          {prevLabel}
        </button>
        <button type="button" className="secondary" disabled={disabled || page >= pages} onClick={() => onPage(page + 1)}>
          {nextLabel}
        </button>
      </div>
    </nav>
  );
}
