// The top bar's search: customers and support tickets in one list. Press "/" anywhere (outside a field) to jump here.
import { useEffect, useId, useRef, useState, type KeyboardEvent as ReactKeyboardEvent } from 'react';
import { api, canSeeCustomers, type Me, type TicketRow } from '../api';
import type { CustomerPage } from './customersApi';
import { Icon } from './shellIcons';

interface Result {
  key: string;
  href: string;
  kind: 'Customer' | 'Ticket';
  title: string;
  detail: string;
}

/** Roles the API lets read the support desk (the SupportView policy). */
export function canSearchTickets(me: Me): boolean {
  return ['Admin', 'PlatformOwner', 'Support', 'Billing'].includes(me.role);
}

export function GlobalSearch({ me }: { me: Me }) {
  const seesCustomers = canSeeCustomers(me);
  const seesTickets = canSearchTickets(me);
  const [query, setQuery] = useState('');
  const [open, setOpen] = useState(false);
  const [loading, setLoading] = useState(false);
  const [failed, setFailed] = useState(false);
  const [results, setResults] = useState<Result[]>([]);
  const [active, setActive] = useState(-1);
  const input = useRef<HTMLInputElement>(null);
  const box = useRef<HTMLDivElement>(null);
  const listId = useId();

  // "/" focuses the search, unless the person is typing somewhere.
  useEffect(() => {
    const onKey = (e: KeyboardEvent) => {
      if (e.key !== '/' || e.ctrlKey || e.metaKey || e.altKey) return;
      const t = e.target as HTMLElement | null;
      if (t && (t.isContentEditable || ['INPUT', 'TEXTAREA', 'SELECT'].includes(t.tagName))) return;
      e.preventDefault();
      input.current?.focus();
      input.current?.select();
    };
    window.addEventListener('keydown', onKey);
    return () => window.removeEventListener('keydown', onKey);
  }, []);

  // Close on navigation and when clicking elsewhere.
  useEffect(() => {
    const onHash = () => {
      setOpen(false);
      setQuery('');
    };
    const onDown = (e: MouseEvent) => {
      if (box.current && !box.current.contains(e.target as Node)) setOpen(false);
    };
    window.addEventListener('hashchange', onHash);
    document.addEventListener('mousedown', onDown);
    return () => {
      window.removeEventListener('hashchange', onHash);
      document.removeEventListener('mousedown', onDown);
    };
  }, []);

  const term = query.trim();
  useEffect(() => {
    if (term.length < 2) {
      setResults([]);
      setLoading(false);
      setFailed(false);
      return;
    }
    let cancelled = false;
    setLoading(true);
    const timer = window.setTimeout(async () => {
      const q = encodeURIComponent(term);
      const [customers, tickets] = await Promise.allSettled([
        seesCustomers ? api<CustomerPage>(`/api/customers?search=${q}&pageSize=5`) : Promise.resolve(null),
        seesTickets
          ? api<{ items: TicketRow[] }>(`/api/support/tickets?status=all&search=${q}&pageSize=5`)
          : Promise.resolve(null),
      ]);
      if (cancelled) return;
      const next: Result[] = [];
      if (customers.status === 'fulfilled' && customers.value) {
        for (const c of customers.value.items) {
          next.push({
            key: `c-${c.id}`,
            href: `#/customers/${c.id}`,
            kind: 'Customer',
            title: c.name,
            detail: [c.orgNumberText, c.planName].filter(Boolean).join(' · '),
          });
        }
      }
      if (tickets.status === 'fulfilled' && tickets.value) {
        for (const t of tickets.value.items) {
          next.push({
            key: `t-${t.id}`,
            href: `#/support/tickets/${t.id}`,
            kind: 'Ticket',
            title: t.subject,
            detail: [t.number, t.practiceName ?? t.requesterName].filter(Boolean).join(' · '),
          });
        }
      }
      setFailed(customers.status === 'rejected' && tickets.status === 'rejected');
      setResults(next);
      setActive(next.length ? 0 : -1);
      setLoading(false);
    }, 250);
    return () => {
      cancelled = true;
      window.clearTimeout(timer);
    };
  }, [term, seesCustomers, seesTickets]);

  if (!seesCustomers && !seesTickets) return null;

  const placeholder = seesCustomers && seesTickets ? 'Search customers, tickets…' : seesCustomers ? 'Search customers…' : 'Search tickets…';
  const showList = open && term.length >= 2;

  function go(r: Result) {
    window.location.hash = r.href;
    setOpen(false);
    setQuery('');
    input.current?.blur();
  }

  function onKeyDown(e: ReactKeyboardEvent<HTMLInputElement>) {
    if (e.key === 'Escape') {
      if (open && term) {
        e.preventDefault();
        setOpen(false);
      } else {
        input.current?.blur();
      }
    } else if (e.key === 'ArrowDown') {
      e.preventDefault();
      setOpen(true);
      if (results.length) setActive((a) => (a + 1) % results.length);
    } else if (e.key === 'ArrowUp') {
      e.preventDefault();
      if (results.length) setActive((a) => (a <= 0 ? results.length - 1 : a - 1));
    } else if (e.key === 'Enter' && showList && active >= 0 && results[active]) {
      e.preventDefault();
      go(results[active]);
    }
  }

  return (
    <div className="shell-search" ref={box}>
      <label htmlFor="shell-search-input" className="sr-only">
        {placeholder.replace('…', '')}
      </label>
      <span className="shell-search-icon">
        <Icon name="search" size={16} />
      </span>
      <input
        id="shell-search-input"
        ref={input}
        type="search"
        role="combobox"
        autoComplete="off"
        aria-expanded={showList}
        aria-controls={listId}
        aria-autocomplete="list"
        aria-activedescendant={showList && active >= 0 ? `${listId}-${active}` : undefined}
        aria-keyshortcuts="/"
        placeholder={placeholder}
        value={query}
        onChange={(e) => {
          setQuery(e.target.value);
          setOpen(true);
        }}
        onFocus={() => setOpen(true)}
        onKeyDown={onKeyDown}
      />
      <kbd className="shell-search-key" aria-hidden="true">
        /
      </kbd>
      {showList && (
        <div className="shell-search-panel">
          <ul id={listId} role="listbox" aria-label="Search results">
            {results.map((r, i) => (
              <li
                key={r.key}
                id={`${listId}-${i}`}
                role="option"
                aria-selected={i === active}
                className={i === active ? 'active' : undefined}
                onMouseEnter={() => setActive(i)}
                onMouseDown={(e) => {
                  e.preventDefault();
                  go(r);
                }}
              >
                <span className="shell-search-kind">
                  <Icon name={r.kind === 'Customer' ? 'customers' : 'ticket'} size={16} />
                  <span className="sr-only">{r.kind}: </span>
                </span>
                <span className="shell-search-text">
                  <span className="shell-search-title">{r.title}</span>
                  {r.detail && <span className="shell-search-detail">{r.detail}</span>}
                </span>
                <span className="shell-search-tag" aria-hidden="true">
                  {r.kind}
                </span>
              </li>
            ))}
          </ul>
          <p className="shell-search-status" role="status">
            {loading ? 'Searching…' : failed ? "Search isn't working right now." : results.length ? '' : `No matches for “${term}”.`}
          </p>
        </div>
      )}
    </div>
  );
}
