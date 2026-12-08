import { useCallback, useEffect, useRef, useState, type KeyboardEvent as ReactKeyboardEvent } from 'react';
import { canWorkTrials, errorMessage, type Me } from '../api';
import { EmptyState, FilterChips, PageHeader, SearchBox, Skeleton, SortHeader, rowLink, type SortDir } from './coreUi';
import { Icon } from './shellIcons';
import { assignRep, getBoard, getMyTasks, getReps, type SalesTask, type TrialBoard, type TrialCard, type TrialRep } from './trialsApi';
import { TrialDrawer, panels, type Panel } from './trialsDetail';
import { EndsBadge, LikelyPill, RepChip, SetupBar, laneLabels, short, useTabState } from './trialsParts';
import { NewSignups } from './trialsSignups';
import { MyTasks } from './trialsTasks';
import './trials.css';

type Show = 'all' | 'likely' | 'mine' | 'norep' | 'starting' | 'engaged' | 'at-risk' | 'ending';
type View = 'board' | 'list';
type Tab = 'trials' | 'tasks' | 'signups';
type ColKey = 'name' | 'stage' | 'day' | 'setup' | 'ends' | 'rep' | 'active' | 'likely' | 'started';
interface Sort {
  key: ColKey;
  dir: SortDir;
}

const presets: { id: string; label: string; sort: Sort }[] = [
  { id: 'ends', label: 'Ends soonest', sort: { key: 'ends', dir: 'asc' } },
  { id: 'likely', label: 'Most likely to convert', sort: { key: 'likely', dir: 'desc' } },
  { id: 'newest', label: 'Newest first', sort: { key: 'started', dir: 'desc' } },
  { id: 'name', label: 'Name A to Z', sort: { key: 'name', dir: 'asc' } },
];

const laneHints: Record<string, string> = {
  starting: 'New this week. Help them set up.',
  engaged: 'Using Kavanii well. Keep them going.',
  'at-risk': 'Quiet or stuck. Reach out.',
  ending: 'Ends within 7 days. Ask them to subscribe.',
};

const laneEmpty: Record<string, string> = {
  starting: 'No new trials this week.',
  engaged: 'Nobody is in full swing yet.',
  'at-risk': 'Nobody looks stuck. Good news.',
  ending: 'No trials end in the next 7 days.',
};

const laneOrder = ['starting', 'engaged', 'at-risk', 'ending', 'expired'];
const quickShows = ['all', 'likely', 'mine', 'norep'];

/** How many cards a lane shows before "Show more" (a lane can hold hundreds). */
const laneStep = 25;

const viewKey = 'kbo.trials.view';

function compare(sort: Sort) {
  const value = (c: TrialCard): number | string => {
    switch (sort.key) {
      case 'name':
        return c.practiceName.toLowerCase();
      case 'stage':
        return laneOrder.indexOf(c.lane);
      case 'day':
        return c.day / Math.max(1, c.lengthDays);
      case 'setup':
        return c.onboardingPercent ?? -1;
      case 'rep':
        return (c.repName ?? '￿').toLowerCase();
      case 'active':
        return c.lastActiveUtc ? Date.parse(c.lastActiveUtc) : 0;
      case 'likely':
        return c.likelihood;
      case 'started':
        return Date.parse(c.startedUtc);
      default:
        return Date.parse(c.endsUtc);
    }
  };
  const sign = sort.dir === 'asc' ? 1 : -1;
  return (a: TrialCard, b: TrialCard) => {
    const x = value(a);
    const y = value(b);
    const r = typeof x === 'string' && typeof y === 'string' ? x.localeCompare(y) : (x as number) - (y as number);
    return r * sign || Date.parse(a.endsUtc) - Date.parse(b.endsUtc);
  };
}

interface Filters {
  search: string;
  show: Show;
  sort: Sort;
}

const emptyFilters: Filters = { search: '', show: 'all', sort: presets[0].sort };

export function TrialsPage({ me, subPath }: { me: Me; subPath: string }) {
  const [selectedId, action] = subPath.split('/');
  const initialPanel = panels.includes(action as Panel) ? (action as Panel) : null;
  const [board, setBoard] = useState<TrialBoard | null>(null);
  const [tasks, setTasks] = useState<SalesTask[] | null>(null);
  const [reps, setReps] = useState<TrialRep[] | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [signupCounts, setSignupCounts] = useState<{ total: number; problems: number } | null>(null);
  const [tab, setTab] = useTabState<Tab>('kbo.trials.tab', 'trials');
  const [filters, setFilters] = useTabState<Filters>('kbo.trials.filters', emptyFilters);
  const [boardNotice, setBoardNotice] = useState<{ text: string; ok: boolean } | null>(null);
  const tabRefs = useRef<Record<Tab, HTMLButtonElement | null>>({ trials: null, tasks: null, signups: null });

  const load = useCallback(() => {
    getBoard()
      .then((b) => {
        setBoard(b);
        setError(null);
      })
      .catch((e) => setError(errorMessage(e)));
    getMyTasks()
      .then(setTasks)
      .catch(() => setTasks([]));
  }, []);

  useEffect(load, [load]);
  useEffect(() => {
    if (!canWorkTrials(me)) return;
    getReps()
      .then(setReps)
      .catch(() => setReps([]));
  }, [me]);

  const onSignupCounts = useCallback((total: number, problems: number) => setSignupCounts({ total, problems }), []);

  const { search, show, sort } = { ...emptyFilters, ...filters };
  const setSearch = (v: string) => setFilters({ ...filters, search: v });
  const setShow = (v: Show) => setFilters({ ...filters, show: v });
  const setSort = (v: Sort) => setFilters({ ...filters, sort: v });
  const clearFilters = () => setFilters({ ...filters, search: '', show: 'all' });

  const [view, setViewState] = useState<View>(() => (localStorage.getItem(viewKey) === 'list' ? 'list' : 'board'));
  const [expiredOpen, setExpiredOpen] = useState(false);
  const setView = (v: View) => {
    setViewState(v);
    try {
      localStorage.setItem(viewKey, v);
    } catch {
      // Private mode: the choice just isn't remembered.
    }
  };

  const needle = search.trim().toLowerCase();
  const keep = (c: TrialCard) =>
    (!needle ||
      c.practiceName.toLowerCase().includes(needle) ||
      (c.orgNumber ?? '').toLowerCase().includes(needle) ||
      (c.repName ?? '').toLowerCase().includes(needle)) &&
    (show === 'all' ||
      (show === 'likely' && c.likely) ||
      (show === 'mine' && c.salesRepId === me.id) ||
      (show === 'norep' && !c.salesRepId) ||
      c.lane === show);
  const all = board ? board.lanes.flatMap((l) => l.items) : [];
  const shown = all.filter(keep).sort(compare(sort));
  const filtering = needle !== '' || show !== 'all';
  const openTasks = tasks?.length ?? 0;
  const laneCount = (id: string) => board?.lanes.find((l) => l.id === id)?.count ?? 0;
  const expired = board ? board.recentlyExpired.items.filter(keep).sort(compare(sort)) : [];
  const canAssignMe = !!reps?.some((r) => r.id === me.id);
  const preset = presets.find((p) => p.sort.key === sort.key && p.sort.dir === sort.dir);

  async function assignToMe(c: TrialCard) {
    setBoardNotice(null);
    try {
      await assignRep(c.accountId, me.id);
      setBoardNotice({ text: `${c.practiceName} is now yours.`, ok: true });
      load();
    } catch (e) {
      setBoardNotice({ text: `${c.practiceName}: ${errorMessage(e)}`, ok: false });
    }
  }

  function goToTab(t: Tab) {
    setTab(t);
    tabRefs.current[t]?.focus();
  }

  const tabs: { id: Tab; label: string; count: number | null; alert?: number }[] = [
    { id: 'trials', label: 'Trials', count: board ? all.length : null },
    { id: 'tasks', label: 'My tasks', count: tasks ? openTasks : null },
    { id: 'signups', label: 'Website sign-ups', count: signupCounts?.total ?? null, alert: signupCounts?.problems },
  ];

  function onTabKey(e: ReactKeyboardEvent) {
    const i = tabs.findIndex((t) => t.id === tab);
    const next = e.key === 'ArrowRight' ? i + 1 : e.key === 'ArrowLeft' ? i - 1 : e.key === 'Home' ? 0 : e.key === 'End' ? tabs.length - 1 : null;
    if (next == null) return;
    e.preventDefault();
    goToTab(tabs[(next + tabs.length) % tabs.length].id);
  }

  const pick = (s: Show) => setShow(show === s ? 'all' : s);
  const tiles: { id: Show; label: string; value: number; note: string; tone: string }[] = board
    ? [
        { id: 'all', label: 'In trial', value: all.length, note: `${board.defaultTrialDays}-day trials`, tone: 'accent' },
        { id: 'ending', label: 'Ending in 7 days', value: laneCount('ending'), note: 'Ask them to subscribe', tone: 'warn' },
        { id: 'at-risk', label: 'At risk', value: laneCount('at-risk'), note: 'Quiet or stuck', tone: 'bad' },
        {
          id: 'likely',
          label: 'Likely to convert',
          value: all.filter((c) => c.likely).length,
          note: `Score ${board.likelyThreshold}% or more`,
          tone: 'peach',
        },
        { id: 'norep', label: 'No rep yet', value: all.filter((c) => !c.salesRepId).length, note: 'Needs an owner', tone: 'neutral' },
      ]
    : [];

  const cardProps = { me, selectedId, canAct: canWorkTrials(me), canAssignMe, onAssignMe: assignToMe };

  return (
    <div className="tr-page">
      <PageHeader
        title="Trials"
        sub="Practices try Kavanii free, without a card. Nobody is charged until they subscribe in Stripe Checkout."
        actions={
          <button type="button" className="primary" onClick={() => goToTab('tasks')}>
            My tasks{tasks ? ` (${openTasks})` : ''}
          </button>
        }
      />

      <div className="tr-tabs" role="tablist" aria-label="Trials sections" onKeyDown={onTabKey}>
        {tabs.map((t) => (
          <button
            key={t.id}
            ref={(el) => {
              tabRefs.current[t.id] = el;
            }}
            type="button"
            role="tab"
            id={`tr-tab-${t.id}`}
            aria-selected={tab === t.id}
            aria-controls={`tr-panel-${t.id}`}
            tabIndex={tab === t.id ? 0 : -1}
            className="tr-tab"
            onClick={() => setTab(t.id)}
          >
            {t.label}
            {t.count != null && <span className="tr-tab-count">{t.count}</span>}
            {!!t.alert && (
              <span className="badge bad tr-tab-alert">
                {t.alert}
                <span className="tr-tab-alert-word"> problem{t.alert === 1 ? '' : 's'}</span>
              </span>
            )}
          </button>
        ))}
      </div>

      <div role="tabpanel" id="tr-panel-trials" aria-labelledby="tr-tab-trials" hidden={tab !== 'trials'}>
        {error && (
          <p className="error" role="alert">
            {error}
          </p>
        )}
        {!board && !error && (
          <div className="tr-lanes" aria-busy="true">
            {[0, 1, 2, 3].map((i) => (
              <div key={i} className="tr-lane tr-lane-loading">
                <Skeleton lines={5} label={i === 0 ? 'Loading trials…' : ''} />
              </div>
            ))}
          </div>
        )}
        {board && (
          <>
            <div className="tr-tiles" role="group" aria-label="Trials at a glance. Choose one to filter.">
              {tiles.map((t) => (
                <button
                  key={t.id}
                  type="button"
                  className={`tr-tile tone-${t.tone}`}
                  aria-pressed={show === t.id && (t.id !== 'all' || !needle)}
                  onClick={() => (t.id === 'all' ? clearFilters() : pick(t.id))}
                >
                  <span className="tr-tile-label">{t.label}</span>
                  <span className="tr-tile-value">{t.value}</span>
                  <span className="tr-tile-note">{t.note}</span>
                </button>
              ))}
            </div>

            <div className="tr-toolbar" role="search" aria-label="Filter trials">
              <SearchBox
                id="trials-search"
                label="Filter trials by practice, ORG number or rep"
                placeholder="Practice, ORG or rep"
                value={search}
                onChange={setSearch}
              />
              <FilterChips
                label="Show"
                value={quickShows.includes(show) ? show : ''}
                onChange={(v) => setShow(v as Show)}
                options={[
                  { value: 'all', label: 'All', count: all.length },
                  { value: 'mine', label: 'My trials', count: all.filter((c) => c.salesRepId === me.id).length },
                  { value: 'likely', label: 'Likely to convert', count: all.filter((c) => c.likely).length },
                  { value: 'norep', label: 'No rep', count: all.filter((c) => !c.salesRepId).length },
                ]}
              />
              <div className="tr-toolbar-end">
                <div className="tr-select">
                  <label htmlFor="trials-sort">Sort</label>
                  <select
                    id="trials-sort"
                    value={preset?.id ?? 'custom'}
                    onChange={(e) => {
                      const p = presets.find((x) => x.id === e.target.value);
                      if (p) setSort(p.sort);
                    }}
                  >
                    {presets.map((p) => (
                      <option key={p.id} value={p.id}>
                        {p.label}
                      </option>
                    ))}
                    {!preset && (
                      <option value="custom" disabled>
                        By column
                      </option>
                    )}
                  </select>
                </div>
                <div className="tr-view" role="group" aria-label="View">
                  <button type="button" aria-pressed={view === 'board'} onClick={() => setView('board')}>
                    <Icon name="trials" size={15} /> Board
                  </button>
                  <button type="button" aria-pressed={view === 'list'} onClick={() => setView('list')}>
                    <Icon name="menu" size={15} /> List
                  </button>
                </div>
              </div>
            </div>

            <div className="tr-showing" role="status">
              {filtering && (
                <>
                  <span>
                    Showing <strong>{shown.length}</strong> of {all.length} trials
                    {!quickShows.includes(show) && <> in “{board.lanes.find((l) => l.id === show)?.label}”</>}
                    {needle && <> matching “{search.trim()}”</>}.
                  </span>
                  <button type="button" className="secondary tr-clear" onClick={clearFilters}>
                    <Icon name="close" size={14} /> Clear filters
                  </button>
                </>
              )}
              {boardNotice && <span className={`tr-board-notice${boardNotice.ok ? '' : ' bad'}`}>{boardNotice.text}</span>}
            </div>

            {view === 'board' ? (
              <div
                className="tr-lanes"
                style={{
                  ['--tr-cols' as string]: board.lanes
                    .map((l) => (shown.some((c) => c.lane === l.id) ? 'minmax(0, 1fr)' : 'minmax(0, 0.72fr)'))
                    .join(' '),
                }}
              >
                {board.lanes.map((lane) => (
                  <Lane
                    key={lane.id}
                    id={lane.id}
                    label={lane.label}
                    total={lane.count}
                    items={shown.filter((c) => c.lane === lane.id)}
                    filtering={filtering}
                    focused={show === lane.id}
                    dimmed={!quickShows.includes(show) && show !== lane.id}
                    onFocusLane={() => pick(lane.id as Show)}
                    cardProps={cardProps}
                  />
                ))}
              </div>
            ) : (
              <TrialTable cards={shown} sort={sort} onSort={setSort} me={me} selectedId={selectedId} onClear={filtering ? clearFilters : null} />
            )}

            <section className="card tr-expired" aria-labelledby="expired-heading">
              <button
                type="button"
                className="tr-expired-toggle"
                aria-expanded={expiredOpen}
                aria-controls="expired-list"
                onClick={() => setExpiredOpen(!expiredOpen)}
              >
                <span className="tr-chevron" aria-hidden="true">
                  ›
                </span>
                <span className="tr-expired-text">
                  <span id="expired-heading" className="tr-expired-title">
                    Recently expired <span className="tr-count">{board.recentlyExpired.count}</span>
                  </span>
                  <span className="muted small tr-block">Trials that ended in the last 30 days without subscribing. Worth a win-back call.</span>
                </span>
              </button>
              {expiredOpen && (
                <div id="expired-list" className="tr-expired-body">
                  {expired.length === 0 ? (
                    <p className="muted small">{filtering ? 'None match the filters.' : 'None. Every recent trial subscribed or is still going.'}</p>
                  ) : (
                    <ul className="tr-cards tr-cards-grid">
                      {expired.map((c) => (
                        <li key={c.accountId}>
                          <TrialCardItem card={c} {...cardProps} />
                        </li>
                      ))}
                    </ul>
                  )}
                </div>
              )}
            </section>
          </>
        )}
      </div>

      <div role="tabpanel" id="tr-panel-tasks" aria-labelledby="tr-tab-tasks" hidden={tab !== 'tasks'}>
        <MyTasks me={me} tasks={tasks} onChanged={load} />
      </div>

      <div role="tabpanel" id="tr-panel-signups" aria-labelledby="tr-tab-signups" hidden={tab !== 'signups'}>
        <NewSignups me={me} onCounts={onSignupCounts} />
      </div>

      {selectedId && <TrialDrawer me={me} id={selectedId} initial={initialPanel} onChanged={load} />}
    </div>
  );
}

interface CardProps {
  me: Me;
  selectedId: string | undefined;
  canAct: boolean;
  canAssignMe: boolean;
  onAssignMe: (c: TrialCard) => Promise<void>;
}

function Lane({
  id,
  label,
  total,
  items,
  filtering,
  focused,
  dimmed,
  onFocusLane,
  cardProps,
}: {
  id: string;
  label: string;
  total: number;
  items: TrialCard[];
  filtering: boolean;
  focused: boolean;
  dimmed: boolean;
  onFocusLane: () => void;
  cardProps: CardProps;
}) {
  const [limit, setLimit] = useState(laneStep);
  const visible = items.slice(0, limit);
  return (
    <section className={`tr-lane tr-lane-${id}${dimmed ? ' tr-dimmed' : ''}`} aria-labelledby={`lane-${id}`}>
      <div className="tr-lane-head">
        <h2 id={`lane-${id}`} className="tr-lane-title">
          <button
            type="button"
            className="tr-lane-name"
            onClick={onFocusLane}
            aria-pressed={focused}
            title={focused ? 'Show every lane' : 'Show only this lane'}
          >
            <span className="tr-lane-dot" aria-hidden="true" />
            {label}
          </button>
          <span className="tr-count" aria-label={filtering ? `${items.length} of ${total} shown` : `${total} trials`}>
            {filtering ? `${items.length} of ${total}` : total}
          </span>
        </h2>
        <p className="tr-lane-hint">{laneHints[id]}</p>
      </div>
      <div className="tr-lane-body">
        {items.length === 0 ? (
          <p className="tr-lane-empty">{filtering ? 'None match the filters.' : laneEmpty[id] ?? 'None right now.'}</p>
        ) : (
          <ul className="tr-cards">
            {visible.map((c) => (
              <li key={c.accountId}>
                <TrialCardItem card={c} {...cardProps} />
              </li>
            ))}
          </ul>
        )}
        {items.length > limit && (
          <button type="button" className="secondary tr-more" onClick={() => setLimit(limit + laneStep * 4)}>
            Show {Math.min(laneStep * 4, items.length - limit)} more
            <span className="muted small"> ({items.length - limit} hidden)</span>
          </button>
        )}
      </div>
    </section>
  );
}

function TrialCardItem({ card: c, me, selectedId, canAct, canAssignMe, onAssignMe }: CardProps & { card: TrialCard }) {
  const expired = c.status === 'trial_expired';
  const selected = c.accountId === selectedId;
  return (
    <article className={`tr-card${c.likely && !expired ? ' likely' : ''}${selected ? ' selected' : ''}${expired ? ' expired' : ''}`}>
      <div className="tr-card-head">
        <a href={`#/trials/${c.accountId}`} className="tr-card-name" aria-current={selected ? 'true' : undefined}>
          {c.practiceName}
        </a>
        {canAct && <CardMenu card={c} canAssignMe={canAssignMe && c.salesRepId !== me.id} onAssignMe={onAssignMe} />}
      </div>
      <p className="tr-card-meta">
        {c.orgNumber}
        {!expired && c.lengthDays > 0 && <> · Day {c.day} of {c.lengthDays}</>}
      </p>
      <div className="tr-card-badges">
        <EndsBadge c={c} />
        {!expired && <LikelyPill c={c} />}
        {c.taskMade && !expired && <span className="tr-taskmade">Task made</span>}
      </div>
      <SetupBar percent={c.onboardingPercent} compact />
      <div className="tr-card-foot">
        <RepChip c={c} me={me} />
        <span className="tr-card-active">{c.lastActiveUtc ? `Active ${short(c.lastActiveUtc)}` : 'No activity yet'}</span>
      </div>
    </article>
  );
}

/** The "⋯" menu on a card: act on a trial without leaving the board. */
function CardMenu({ card: c, canAssignMe, onAssignMe }: { card: TrialCard; canAssignMe: boolean; onAssignMe: (c: TrialCard) => Promise<void> }) {
  const [open, setOpen] = useState(false);
  const [pos, setPos] = useState<{ top: number; left: number }>({ top: 0, left: 0 });
  const [busy, setBusy] = useState(false);
  const button = useRef<HTMLButtonElement>(null);
  const menu = useRef<HTMLDivElement>(null);
  const expired = c.status === 'trial_expired';
  const base = `#/trials/${c.accountId}`;

  const items: { label: string; run: () => void }[] = [
    { label: 'Open details', run: () => (window.location.hash = base) },
    ...(canAssignMe
      ? [
          {
            label: 'Assign to me',
            run: () => {
              setBusy(true);
              void onAssignMe(c).finally(() => setBusy(false));
            },
          },
        ]
      : []),
    { label: c.salesRepId ? 'Change rep…' : 'Assign rep…', run: () => (window.location.hash = `${base}/rep`) },
    ...(!c.hasSubscription
      ? [
          { label: expired ? 'Reactivate…' : 'Extend trial…', run: () => (window.location.hash = `${base}/extend`) },
          { label: 'Send subscribe link…', run: () => (window.location.hash = `${base}/link`) },
        ]
      : []),
    { label: 'Record progress…', run: () => (window.location.hash = `${base}/progress`) },
  ];

  useEffect(() => {
    if (!open) return;
    const close = (e: Event) => {
      if (menu.current?.contains(e.target as Node) || button.current?.contains(e.target as Node)) return;
      setOpen(false);
    };
    const closeOnScroll = (e: Event) => {
      if (menu.current?.contains(e.target as Node)) return;
      setOpen(false);
    };
    document.addEventListener('mousedown', close);
    window.addEventListener('scroll', closeOnScroll, true);
    window.addEventListener('resize', closeOnScroll);
    menu.current?.querySelector<HTMLButtonElement>('button')?.focus();
    return () => {
      document.removeEventListener('mousedown', close);
      window.removeEventListener('scroll', closeOnScroll, true);
      window.removeEventListener('resize', closeOnScroll);
    };
  }, [open]);

  function toggle() {
    if (!open && button.current) {
      const r = button.current.getBoundingClientRect();
      const width = 220;
      const height = items.length * 38 + 12;
      const top = r.bottom + 4 + height > window.innerHeight ? Math.max(8, r.top - 4 - height) : r.bottom + 4;
      setPos({ top, left: Math.max(8, Math.min(window.innerWidth - width - 8, r.right - width)) });
    }
    setOpen(!open);
  }

  function onMenuKey(e: ReactKeyboardEvent) {
    const buttons = [...(menu.current?.querySelectorAll<HTMLButtonElement>('button') ?? [])];
    const i = buttons.indexOf(document.activeElement as HTMLButtonElement);
    if (e.key === 'Escape') {
      e.preventDefault();
      e.stopPropagation();
      setOpen(false);
      button.current?.focus();
    } else if (e.key === 'ArrowDown' || e.key === 'ArrowUp') {
      e.preventDefault();
      buttons[(i + (e.key === 'ArrowDown' ? 1 : -1) + buttons.length) % buttons.length]?.focus();
    } else if (e.key === 'Tab') {
      setOpen(false);
    }
  }

  return (
    <>
      <button
        ref={button}
        type="button"
        className="tr-card-menu-button"
        aria-haspopup="menu"
        aria-expanded={open}
        disabled={busy}
        onClick={toggle}
        title="Actions"
      >
        <span aria-hidden="true">{busy ? '…' : '⋯'}</span>
        <span className="visually-hidden">Actions for {c.practiceName}</span>
      </button>
      {open && (
        <div
          ref={menu}
          className="tr-menu"
          role="menu"
          aria-label={`Actions for ${c.practiceName}`}
          style={{ top: pos.top, left: pos.left }}
          onKeyDown={onMenuKey}
        >
          {items.map((item) => (
            <button
              key={item.label}
              type="button"
              role="menuitem"
              onClick={() => {
                setOpen(false);
                item.run();
              }}
            >
              {item.label}
            </button>
          ))}
        </div>
      )}
    </>
  );
}

function TrialTable({
  cards,
  sort,
  onSort,
  me,
  selectedId,
  onClear,
}: {
  cards: TrialCard[];
  sort: Sort;
  onSort: (s: Sort) => void;
  me: Me;
  selectedId: string | undefined;
  onClear: (() => void) | null;
}) {
  const [limit, setLimit] = useState(100);
  const toggle = (key: ColKey) =>
    onSort(sort.key === key ? { key, dir: sort.dir === 'asc' ? 'desc' : 'asc' } : { key, dir: key === 'likely' || key === 'setup' || key === 'active' ? 'desc' : 'asc' });
  if (cards.length === 0)
    return (
      <div className="card">
        <EmptyState icon="trials" title="No trials match">
          <p>Try a shorter search or another filter.</p>
          {onClear && (
            <button type="button" className="secondary" onClick={onClear}>
              Clear filters
            </button>
          )}
        </EmptyState>
      </div>
    );
  const head = (label: string, key: ColKey, className?: string) => (
    <SortHeader label={label} sortKey={key} sort={sort} onSort={toggle} className={className} />
  );
  return (
    <section className="card core-table-card tr-table-card" aria-label="Trials">
      <table className="responsive core-table tr-table">
        <thead>
          <tr>
            {head('Practice', 'name', 'tr-col-name')}
            {head('Stage', 'stage', 'tr-col-wide')}
            {head('Trial', 'day', 'tr-col-wide')}
            {head('Set-up', 'setup', 'tr-col-setup')}
            {head('Ends', 'ends')}
            {head('Rep', 'rep')}
            {head('Last active', 'active', 'tr-col-active')}
            {head('Likely', 'likely', 'num')}
          </tr>
        </thead>
        <tbody>
          {cards.slice(0, limit).map((c) => (
            <tr
              key={c.accountId}
              {...rowLink(`#/trials/${c.accountId}`)}
              className={`core-row-link${c.accountId === selectedId ? ' tr-row-selected' : ''}`}
            >
              <td data-label="Practice" className="tr-col-name">
                <a href={`#/trials/${c.accountId}`}>
                  <strong>{c.practiceName}</strong>
                </a>
                <span className="core-sub">{c.orgNumber}</span>
                <span className="core-sub tr-narrow-only">
                  {laneLabels[c.lane] ?? '—'} · Day {c.day} of {c.lengthDays}
                  {c.onboardingPercent != null && ` · set-up ${c.onboardingPercent}%`}
                </span>
              </td>
              <td data-label="Stage" className="tr-col-wide">
                <span className={`tr-stage tr-stage-${c.lane}`}>{laneLabels[c.lane] ?? '—'}</span>
              </td>
              <td data-label="Trial" className="tr-nowrap tr-col-wide">
                Day {c.day} of {c.lengthDays}
              </td>
              <td data-label="Set-up" className="tr-col-setup">
                {c.onboardingPercent == null ? <span className="muted small">not reported</span> : <SetupBar percent={c.onboardingPercent} compact />}
              </td>
              <td data-label="Ends">
                <EndsBadge c={c} />
              </td>
              <td data-label="Rep">
                <RepChip c={c} me={me} />
              </td>
              <td data-label="Last active" className="tr-nowrap tr-col-active">
                {c.lastActiveUtc ? short(c.lastActiveUtc) : <span className="muted">—</span>}
              </td>
              <td data-label="Likely" className="num">
                <LikelyPill c={c} />
              </td>
            </tr>
          ))}
        </tbody>
      </table>
      {cards.length > limit && (
        <div className="core-pager">
          <span className="muted small">
            Showing {limit} of {cards.length}
          </span>
          <button type="button" className="secondary" onClick={() => setLimit(limit + 200)}>
            Show more
          </button>
        </div>
      )}
    </section>
  );
}
