import { useCallback, useEffect, useRef, useState, type FormEvent } from 'react';
import {
  api,
  canSeeCustomers,
  canWorkTrials,
  errorMessage,
  formatDate,
  formatDay,
  formatMoney,
  gstOf,
  intervalLabel,
  type BillingInterval,
  type Me,
  type PlanList,
  type StaffPlan,
} from '../api';
import { StatusBadge } from './Billing';
import {
  assignRep,
  extendTrial,
  getBoard,
  getMyTasks,
  getReps,
  getTrial,
  historyLabels,
  recordProgress,
  syncTrialActivity,
  subscribeLink,
  taskDone,
  type SalesTask,
  type TrialBoard,
  type TrialCard,
  type TrialDetail,
  type TrialRep,
} from './trialsApi';
import { EmptyState, FilterChips, PageHeader, SearchBox, Skeleton, rowLink } from './coreUi';
import { initials } from './Support';
import { NewSignups } from './trialsSignups';
import './trials.css';

const shortDay = new Intl.DateTimeFormat('en-AU', { day: 'numeric', month: 'short' });

function short(value: string | null): string {
  return value ? shortDay.format(new Date(value)) : 'not known';
}

type Show = 'all' | 'likely' | 'mine' | 'norep' | 'starting' | 'engaged' | 'at-risk' | 'ending';
type SortKey = 'ends' | 'likely' | 'newest' | 'name';
type View = 'board' | 'list';

const sortLabels: Record<SortKey, string> = {
  ends: 'Ends soonest',
  likely: 'Most likely to convert',
  newest: 'Newest first',
  name: 'Name A to Z',
};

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

/** How many cards a lane shows before "Show more" (a lane can hold hundreds). */
const laneStep = 25;

const viewKey = 'kbo.trials.view';

function sorter(sort: SortKey) {
  return (a: TrialCard, b: TrialCard) => {
    switch (sort) {
      case 'likely':
        return b.likelihood - a.likelihood || a.daysLeft - b.daysLeft;
      case 'newest':
        return Date.parse(b.startedUtc) - Date.parse(a.startedUtc);
      case 'name':
        return a.practiceName.localeCompare(b.practiceName);
      default:
        return Date.parse(a.endsUtc) - Date.parse(b.endsUtc);
    }
  };
}

export function TrialsPage({ me, subPath }: { me: Me; subPath: string }) {
  const selectedId = subPath.split('/')[0] || null;
  const [board, setBoard] = useState<TrialBoard | null>(null);
  const [tasks, setTasks] = useState<SalesTask[] | null>(null);
  const [error, setError] = useState<string | null>(null);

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

  const [search, setSearch] = useState('');
  const [show, setShow] = useState<Show>('all');
  const [sort, setSort] = useState<SortKey>('ends');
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
  const shown = all.filter(keep).sort(sorter(sort));
  const filtering = needle !== '' || show !== 'all';
  const openTasks = tasks?.length ?? 0;
  const laneCount = (id: string) => board?.lanes.find((l) => l.id === id)?.count ?? 0;
  const expired = board ? board.recentlyExpired.items.filter(keep) : [];

  function goToTasks() {
    const el = document.getElementById('tasks-heading');
    el?.scrollIntoView({ behavior: 'smooth', block: 'start' });
    el?.focus({ preventScroll: true });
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

  return (
    <>
      <PageHeader
        title="Trials"
        sub="Practices try Kavanii without a card. Nobody is charged until they choose a plan in Stripe Checkout."
        actions={
          <button type="button" className="primary" onClick={goToTasks}>
            My tasks{tasks ? ` (${openTasks})` : ''}
          </button>
        }
      />
      {error && (
        <p className="error" role="alert">
          {error}
        </p>
      )}
      {!board && !error && (
        <div className="trials-lanes" aria-busy="true">
          {[0, 1, 2, 3].map((i) => (
            <div key={i} className="trials-lane">
              <Skeleton lines={4} label={i === 0 ? 'Loading trials…' : ''} />
            </div>
          ))}
        </div>
      )}
      {board && (
        <>
          <div className="tr-tiles" role="group" aria-label="Trials at a glance">
            {tiles.map((t) => (
              <button
                key={t.id}
                type="button"
                className={`tr-tile tone-${t.tone}`}
                aria-pressed={show === t.id && (t.id !== 'all' || !needle)}
                onClick={() => (t.id === 'all' ? (setShow('all'), setSearch('')) : pick(t.id))}
              >
                <span className="tr-tile-label">{t.label}</span>
                <span className="tr-tile-value">{t.value}</span>
                <span className="tr-tile-note">{t.note}</span>
              </button>
            ))}
          </div>

          <div className="core-toolbar trials-toolbar tr-toolbar" role="search" aria-label="Filter trials">
            <SearchBox
              id="trials-search"
              label="Filter trials by practice, ORG number or rep"
              placeholder="Filter by practice, ORG number or rep"
              value={search}
              onChange={setSearch}
            />
            <FilterChips
              label="Show"
              value={['all', 'likely', 'mine', 'norep'].includes(show) ? show : ''}
              onChange={(v) => setShow(v as Show)}
              options={[
                { value: 'all', label: 'All', count: all.length },
                { value: 'mine', label: 'My trials', count: all.filter((c) => c.salesRepId === me.id).length },
                { value: 'likely', label: 'Likely to convert', count: all.filter((c) => c.likely).length },
                { value: 'norep', label: 'No rep', count: all.filter((c) => !c.salesRepId).length },
              ]}
            />
            <div className="core-select">
              <label htmlFor="trials-sort">Sort</label>
              <select id="trials-sort" value={sort} onChange={(e) => setSort(e.target.value as SortKey)}>
                {(Object.keys(sortLabels) as SortKey[]).map((k) => (
                  <option key={k} value={k}>
                    {sortLabels[k]}
                  </option>
                ))}
              </select>
            </div>
            <div className="tr-view" role="group" aria-label="View">
              <button type="button" aria-pressed={view === 'board'} onClick={() => setView('board')}>
                Board
              </button>
              <button type="button" aria-pressed={view === 'list'} onClick={() => setView('list')}>
                List
              </button>
            </div>
          </div>
          {filtering && (
            <p className="tr-showing" role="status">
              Showing <strong>{shown.length}</strong> of {all.length} trials
              {show !== 'all' && !['likely', 'mine', 'norep'].includes(show) && (
                <> in “{board.lanes.find((l) => l.id === show)?.label}”</>
              )}
              .{' '}
              <button type="button" className="link-button" onClick={() => (setShow('all'), setSearch(''))}>
                Show everything
              </button>
            </p>
          )}

          {view === 'board' ? (
            <div className="trials-lanes tr-lanes">
              {board.lanes.map((lane) => (
                <Lane
                  key={lane.id}
                  id={lane.id}
                  label={lane.label}
                  total={lane.count}
                  items={shown.filter((c) => c.lane === lane.id)}
                  filtering={filtering}
                  dimmed={!['all', 'likely', 'mine', 'norep'].includes(show) && show !== lane.id}
                  selectedId={selectedId}
                  me={me}
                  onFocusLane={() => pick(lane.id as Show)}
                />
              ))}
            </div>
          ) : (
            <TrialTable cards={shown} selectedId={selectedId} me={me} />
          )}

          <section className="card tr-expired" aria-labelledby="expired-heading">
            <button
              type="button"
              className="tr-expired-toggle"
              aria-expanded={expiredOpen}
              aria-controls="expired-list"
              onClick={() => setExpiredOpen(!expiredOpen)}
            >
              <span>
                <span id="expired-heading" className="tr-expired-title">
                  Recently expired
                </span>
                <span className="trials-count">{board.recentlyExpired.count}</span>
                <span className="muted small"> Trials that ended in the last 30 days without subscribing. Worth a win-back call.</span>
              </span>
              <span className="tr-chevron" aria-hidden="true">
                ›
              </span>
            </button>
            {expiredOpen && (
              <div id="expired-list">
                {expired.length === 0 ? (
                  <p className="muted small">{filtering ? 'None match.' : 'None. Every recent trial subscribed or is still going.'}</p>
                ) : (
                  <ul className="trials-cards trials-expired">
                    {expired.map((c) => (
                      <li key={c.accountId}>
                        <TrialCardLink card={c} selected={c.accountId === selectedId} me={me} />
                      </li>
                    ))}
                  </ul>
                )}
              </div>
            )}
          </section>
        </>
      )}

      <NewSignups me={me} />

      <MyTasks me={me} tasks={tasks} onChanged={load} />

      {selectedId && <TrialDrawer me={me} id={selectedId} onChanged={load} />}
    </>
  );
}

function Lane({
  id,
  label,
  total,
  items,
  filtering,
  dimmed,
  selectedId,
  me,
  onFocusLane,
}: {
  id: string;
  label: string;
  total: number;
  items: TrialCard[];
  filtering: boolean;
  dimmed: boolean;
  selectedId: string | null;
  me: Me;
  onFocusLane: () => void;
}) {
  const [limit, setLimit] = useState(laneStep);
  const visible = items.slice(0, limit);
  return (
    <section className={`trials-lane trials-lane-${id}${dimmed ? ' tr-dimmed' : ''}`} aria-labelledby={`lane-${id}`}>
      <div className="tr-lane-head">
        <h2 id={`lane-${id}`} className="trials-lane-title">
          <button type="button" className="tr-lane-name" onClick={onFocusLane} title="Show only this lane">
            {label}
          </button>
          <span className="trials-count">{filtering ? `${items.length}/${total}` : total}</span>
        </h2>
        <p className="tr-lane-hint">{laneHints[id]}</p>
      </div>
      <div className="tr-lane-body">
        {items.length === 0 ? (
          <p className="tr-lane-empty">{filtering ? 'None match.' : laneEmpty[id] ?? 'None right now.'}</p>
        ) : (
          <ul className="trials-cards">
            {visible.map((c) => (
              <li key={c.accountId}>
                <TrialCardLink card={c} selected={c.accountId === selectedId} me={me} />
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

function endsText(c: TrialCard): string {
  if (c.status === 'trial_expired') return `Ended ${short(c.endsUtc)}`;
  if (c.daysLeft <= 0) return 'Ends today';
  if (c.daysLeft === 1) return 'Ends tomorrow';
  return `${c.daysLeft} days left`;
}

function endsTone(c: TrialCard): string {
  if (c.status === 'trial_expired') return 'neutral';
  if (c.daysLeft <= 2) return 'bad';
  if (c.daysLeft <= 7) return 'warn';
  return 'ok';
}

function RepChip({ c, me }: { c: TrialCard; me: Me }) {
  if (!c.salesRepId) return <span className="tr-norep">No rep</span>;
  return (
    <span className="tr-rep" title={`Rep: ${c.repName ?? ''}`}>
      <span className="dk-avatar sm support" aria-hidden="true">
        {initials(c.repName)}
      </span>
      {c.salesRepId === me.id ? 'You' : c.repName}
    </span>
  );
}

function TrialCardLink({ card: c, selected, me }: { card: TrialCard; selected: boolean; me: Me }) {
  const expired = c.status === 'trial_expired';
  return (
    <a
      href={`#/trials/${c.accountId}`}
      className={`trials-card tr-card${c.likely && !expired ? ' likely' : ''}${selected ? ' selected' : ''}`}
      aria-current={selected ? 'true' : undefined}
    >
      <span className="tr-card-top">
        <span className="trials-card-name">{c.practiceName}</span>
        {c.hasSubscription ? (
          <span className="badge ok">Subscribed</span>
        ) : (
          <span className={`badge ${endsTone(c)} tr-ends`}>{endsText(c)}</span>
        )}
      </span>
      <span className="small muted">
        {c.orgNumber}
        {!expired && ` · Day ${c.day} of ${c.lengthDays}`}
        {c.onboardingPercent != null && ` · set-up ${c.onboardingPercent}%`}
      </span>
      {!expired && c.lengthDays > 0 && (
        <span className="trials-day-track" aria-hidden="true">
          <span style={{ width: `${Math.min(100, Math.max(4, (c.day / c.lengthDays) * 100))}%` }} />
        </span>
      )}
      <span className="tr-card-foot">
        <RepChip c={c} me={me} />
        {c.likely && !expired && (
          <span className="trials-likely small" title={c.reasons.map((r) => r.label).join(', ')}>
            ★ {c.likelihood}%{c.taskMade ? ' · task made' : ''}
          </span>
        )}
        {!c.likely && c.lastActiveUtc && <span className="muted small">Active {short(c.lastActiveUtc)}</span>}
      </span>
    </a>
  );
}

const laneLabels: Record<string, string> = {
  starting: 'Starting',
  engaged: 'Engaged',
  'at-risk': 'At risk',
  ending: 'Ending in 7 days',
  expired: 'Expired',
};

function TrialTable({ cards, selectedId, me }: { cards: TrialCard[]; selectedId: string | null; me: Me }) {
  const [limit, setLimit] = useState(100);
  if (cards.length === 0)
    return (
      <div className="card">
        <EmptyState icon="trials" title="No trials match">
          <p>Try a shorter search or another filter.</p>
        </EmptyState>
      </div>
    );
  return (
    <section className="card core-table-card tr-table-card" aria-label="Trials">
      <table className="responsive core-table">
        <thead>
          <tr>
            <th scope="col">Practice</th>
            <th scope="col">Stage</th>
            <th scope="col">Progress</th>
            <th scope="col">Ends</th>
            <th scope="col">Rep</th>
            <th scope="col" className="num">
              Likely
            </th>
          </tr>
        </thead>
        <tbody>
          {cards.slice(0, limit).map((c) => (
            <tr
              key={c.accountId}
              {...rowLink(`#/trials/${c.accountId}`)}
              className={`core-row-link${c.accountId === selectedId ? ' tr-row-selected' : ''}`}
            >
              <td data-label="Practice">
                <a href={`#/trials/${c.accountId}`}>
                  <strong>{c.practiceName}</strong>
                </a>
                <span className="core-sub">{c.orgNumber}</span>
              </td>
              <td data-label="Stage">
                <span className={`tr-stage trials-lane-${c.lane}`}>{laneLabels[c.lane] ?? '—'}</span>
              </td>
              <td data-label="Progress">
                <span className="tr-progress">
                  <span className="trials-day-track" aria-hidden="true">
                    <span style={{ width: `${Math.min(100, Math.max(4, (c.day / Math.max(1, c.lengthDays)) * 100))}%` }} />
                  </span>
                  <span className="small muted">
                    Day {c.day} of {c.lengthDays}
                  </span>
                </span>
              </td>
              <td data-label="Ends">
                <span className={`badge ${endsTone(c)}`}>{endsText(c)}</span>
              </td>
              <td data-label="Rep">
                <RepChip c={c} me={me} />
              </td>
              <td data-label="Likely" className="num">
                <span className={c.likely ? 'trials-likely' : 'muted'}>{c.likelihood}%</span>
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

/** The trial, in a panel that slides over the board. Esc or the backdrop closes it. */
function TrialDrawer({ me, id, onChanged }: { me: Me; id: string; onChanged: () => void }) {
  useEffect(() => {
    function onKey(e: KeyboardEvent) {
      if (e.key === 'Escape') window.location.hash = '#/trials';
    }
    window.addEventListener('keydown', onKey);
    document.body.classList.add('tr-drawer-open');
    return () => {
      window.removeEventListener('keydown', onKey);
      document.body.classList.remove('tr-drawer-open');
    };
  }, []);
  return (
    <div className="tr-drawer-wrap">
      <a href="#/trials" className="tr-backdrop" aria-label="Close the trial" tabIndex={-1} />
      <div className="tr-drawer" role="dialog" aria-modal="true" aria-labelledby="trial-heading">
        <DetailPanel me={me} id={id} onChanged={onChanged} />
      </div>
    </div>
  );
}

// ---------- Detail ----------

type Panel = 'extend' | 'link' | 'rep' | 'progress' | null;

function DetailPanel({ me, id, onChanged }: { me: Me; id: string; onChanged: () => void }) {
  const [detail, setDetail] = useState<TrialDetail | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [message, setMessage] = useState<string | null>(null);
  const [panel, setPanel] = useState<Panel>(null);
  const heading = useRef<HTMLHeadingElement>(null);

  useEffect(() => {
    setDetail(null);
    setError(null);
    setMessage(null);
    setPanel(null);
    getTrial(id)
      .then((d) => {
        setDetail(d);
        heading.current?.focus();
      })
      .catch((e) => setError(errorMessage(e)));
  }, [id]);

  function done(updated: TrialDetail, text: string) {
    setDetail(updated);
    setMessage(text);
    setPanel(null);
    onChanged();
  }

  if (error)
    return (
      <p className="error" role="alert">
        {error}
      </p>
    );
  if (!detail)
    return (
      <div className="card">
        <Skeleton lines={4} label="Loading the trial…" />
      </div>
    );

  const t = detail.trial;
  const expired = t.status === 'trial_expired';
  const canAct = canWorkTrials(me);
  const isTrial = t.status === 'trial' || expired;

  return (
    <section className="card trials-detail" aria-labelledby="trial-heading">
      <div className="trials-detail-head">
        <h2 id="trial-heading" ref={heading} tabIndex={-1} className="core-band-h">
          <span className="visually-hidden">Trial: </span>
          {t.practiceName} <StatusBadge status={t.status} />
        </h2>
        <div className="row">
          {canSeeCustomers(me) && (
            <a href={`#/customers/${t.accountId}`} className="core-button">
              Customer 360
            </a>
          )}
          <a href="#/trials" className="core-button" aria-label="Close the trial">
            Close
          </a>
        </div>
      </div>
      <dl className="core-facts">
        {t.orgNumber && (
          <div>
            <dt>Org</dt>
            <dd>{t.orgNumber}</dd>
          </div>
        )}
        <div>
          <dt>Started</dt>
          <dd>{short(t.startedUtc)}</dd>
        </div>
        <div>
          <dt>{expired ? 'Ended' : 'Ends'}</dt>
          <dd>{short(t.endsUtc)}</dd>
        </div>
        <div>
          <dt>Rep</dt>
          <dd>{t.repName ?? 'none'}</dd>
        </div>
        <div>
          <dt>Onboarding</dt>
          <dd>{t.onboardingPercent == null ? 'not reported' : `${t.onboardingPercent}%`}</dd>
        </div>
        <div>
          <dt>Last active</dt>
          <dd>{t.lastActiveUtc ? formatDate(t.lastActiveUtc) : 'not reported'}</dd>
        </div>
      </dl>
      <div role="status">{message && <p className="notice ok trials-saved">{message}</p>}</div>
      <Onboarding detail={detail} canAct={canAct} onDone={done} />

      <div className={`trials-score${t.likely ? ' likely' : ''}`}>
        <p className="trials-score-head">
          <span className="trials-meter" aria-hidden="true">
            <span style={{ width: `${Math.min(100, t.likelihood)}%` }} />
          </span>
          <strong>Likely to convert: {t.likelihood}%</strong>
          {t.taskMade && <span className="muted small"> · task made</span>}
        </p>
        <ul className="small">
          {t.reasons.map((r) => (
            <li key={r.label}>
              {r.label}: <strong>+{r.points}</strong>
            </li>
          ))}
        </ul>
        <p className="muted small">A simple rule-based score, not a prediction. It updates as progress is recorded.</p>
      </div>

      {canAct && (
        <>
          <div className="row trials-actions">
            {isTrial && !detail.hasLiveSubscription && (
              <button type="button" className="secondary" aria-expanded={panel === 'extend'} onClick={() => setPanel(panel === 'extend' ? null : 'extend')}>
                {expired ? 'Reactivate' : 'Extend trial'}
              </button>
            )}
            {!detail.hasLiveSubscription && (
              <button type="button" className="secondary" aria-expanded={panel === 'link'} onClick={() => setPanel(panel === 'link' ? null : 'link')}>
                Send subscribe link
              </button>
            )}
            <button type="button" className="secondary" aria-expanded={panel === 'rep'} onClick={() => setPanel(panel === 'rep' ? null : 'rep')}>
              Assign rep
            </button>
            <button type="button" className="secondary" aria-expanded={panel === 'progress'} onClick={() => setPanel(panel === 'progress' ? null : 'progress')}>
              Record progress
            </button>
          </div>
          {detail.hasLiveSubscription && (
            <p className="muted small">This practice has subscribed in Stripe, so its trial and plan are set there.</p>
          )}
          {panel === 'extend' && <ExtendForm detail={detail} onDone={done} />}
          {panel === 'link' && <LinkForm detail={detail} />}
          {panel === 'rep' && <RepForm detail={detail} onDone={done} />}
          {panel === 'progress' && <ProgressForm detail={detail} onDone={done} />}
        </>
      )}

      <div className="trials-detail-grid">
        <div>
          <h3>Extensions</h3>
          {detail.extensions.length === 0 ? (
            <p className="muted small">None.</p>
          ) : (
            <ul className="trials-history">
              {detail.extensions.map((x) => (
                <li key={x.id}>
                  <strong>+{x.days} days</strong> to {formatDay(x.newEndUtc)} by {x.staffName}, {formatDate(x.createdUtc)}
                  <br />
                  <span className="small">{x.reason}</span>
                </li>
              ))}
            </ul>
          )}
          <h3>Tasks</h3>
          {detail.tasks.length === 0 ? (
            <p className="muted small">None.</p>
          ) : (
            <ul className="trials-history">
              {detail.tasks.map((task) => (
                <li key={task.id}>
                  {task.title} <span className="muted small">({task.doneUtc ? `done ${formatDay(task.doneUtc)}` : `for ${task.assigneeName ?? 'anyone in Sales'}`})</span>
                </li>
              ))}
            </ul>
          )}
        </div>
        <div>
          <h3>History</h3>
          {detail.history.length === 0 ? (
            <p className="muted small">Nothing yet.</p>
          ) : (
            <ul className="trials-history">
              {detail.history.map((h) => (
                <li key={h.id}>
                  <strong>{historyLabels[h.action] ?? h.action}</strong>
                  {h.status !== 'success' && <span className="badge bad"> Failed</span>}{' '}
                  <span className="muted small">
                    {h.actorName ?? h.actorType}, {formatDate(h.occurredUtc)}
                  </span>
                  {h.detail && (
                    <>
                      <br />
                      <span className="small">{h.detail}</span>
                    </>
                  )}
                </li>
              ))}
            </ul>
          )}
        </div>
      </div>
    </section>
  );
}

type DoneHandler = (updated: TrialDetail, message: string) => void;

/** The set-up steps Kavanii reports, and a button to read them again now. */
function Onboarding({ detail, canAct, onDone }: { detail: TrialDetail; canAct: boolean; onDone: DoneHandler }) {
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  async function sync() {
    setBusy(true);
    setError(null);
    try {
      onDone(await syncTrialActivity(detail.trial.accountId), 'Progress read from Kavanii.');
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  const steps = detail.onboarding;
  return (
    <div className="trials-onboarding">
      <div className="trials-onboarding-head">
        <h3>Set-up in Kavanii</h3>
        {canAct && (
          <button type="button" className="secondary" disabled={busy} onClick={sync}>
            {busy ? 'Reading…' : 'Sync from Kavanii'}
          </button>
        )}
      </div>
      {steps ? (
        <>
          <ul className="trials-steps">
            {steps.map((s) => (
              <li key={s.key} className={s.done ? 'done' : ''}>
                <span aria-hidden="true">{s.done ? '✓' : '○'}</span> {s.label}
                <span className="visually-hidden">{s.done ? ' (done)' : ' (not yet)'}</span>
              </li>
            ))}
          </ul>
          <p className="muted small">
            Synced from Kavanii {formatDate(detail.activitySyncedUtc)}. Updated every hour while the trial runs.
          </p>
        </>
      ) : (
        <p className="muted small">
          Not read from Kavanii yet. The hourly sync fills this in; until then progress can be recorded by hand.
        </p>
      )}
      <FormError error={error} />
    </div>
  );
}

function FormError({ error }: { error: string | null }) {
  return error ? (
    <p className="error" role="alert">
      {error}
    </p>
  ) : null;
}

function ExtendForm({ detail, onDone }: { detail: TrialDetail; onDone: DoneHandler }) {
  const t = detail.trial;
  const expired = t.status === 'trial_expired';
  const [days, setDays] = useState(expired ? 14 : 7);
  const [reason, setReason] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  async function submit(event: FormEvent) {
    event.preventDefault();
    if (!reason.trim()) {
      setError('Give a reason for the extension.');
      return;
    }
    setBusy(true);
    setError(null);
    try {
      const updated = await extendTrial(t.accountId, days, reason.trim());
      onDone(
        updated,
        `${expired ? 'Trial reactivated' : 'Trial extended'} to ${formatDay(updated.trial.endsUtc)}. Kavanii will be told within a minute.`,
      );
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  return (
    <form className="action trials-form" onSubmit={submit} aria-labelledby="extend-heading">
      <h3 id="extend-heading">{expired ? 'Reactivate trial' : 'Extend trial'}</h3>
      <p className="muted small">
        {expired
          ? 'Puts the practice back on a trial from today. Nothing is charged.'
          : 'Gives the practice longer to try Kavanii. Nothing is charged.'}
      </p>
      <div className="grid-form">
        <div className="field">
          <label htmlFor="extend-days">Days (1 to 30)</label>
          <input id="extend-days" type="number" min={1} max={30} required value={days} onChange={(e) => setDays(Number(e.target.value))} />
        </div>
        <div className="field">
          <label htmlFor="extend-reason">Reason (required)</label>
          <textarea id="extend-reason" required maxLength={500} rows={2} value={reason} onChange={(e) => setReason(e.target.value)} />
        </div>
      </div>
      <FormError error={error} />
      <button type="submit" className="primary" disabled={busy || days < 1 || days > 30}>
        {busy ? 'Saving…' : expired ? 'Reactivate' : 'Extend trial'}
      </button>
    </form>
  );
}

function LinkForm({ detail }: { detail: TrialDetail }) {
  const t = detail.trial;
  const [plans, setPlans] = useState<StaffPlan[]>([]);
  const [planCode, setPlanCode] = useState(detail.planCode ?? 'KAV101');
  const [interval, setBillingInterval] = useState<BillingInterval>(detail.interval);
  const [url, setUrl] = useState<string | null>(null);
  const [copied, setCopied] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    api<PlanList>('/api/billing/plans')
      .then((r) => setPlans(r.plans.filter((p) => p.active)))
      .catch(() => setPlans([]));
  }, []);

  const plan = plans.find((p) => p.code === planCode);
  const price = plan ? (interval === 'year' ? plan.annualExGstCents : plan.monthlyExGstCents) : 0;

  async function submit(event: FormEvent) {
    event.preventDefault();
    if (!plan) return;
    setBusy(true);
    setError(null);
    setUrl(null);
    setCopied(null);
    try {
      setUrl((await subscribeLink(t.accountId, planCode, interval)).url);
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  async function copy() {
    if (!url) return;
    try {
      await navigator.clipboard.writeText(url);
      setCopied('Copied. Send it to the practice.');
    } catch {
      setCopied("Couldn't copy. Select the link and copy it yourself.");
    }
  }

  return (
    <form className="action trials-form" onSubmit={submit} aria-labelledby="link-heading">
      <h3 id="link-heading">Send subscribe link</h3>
      <p className="small">
        A Stripe Checkout page where the practice chooses to subscribe and adds their card or direct debit. No card is
        charged until they subscribe, and if their trial still has days left, the first charge is when it ends.
      </p>
      {!detail.stripeConnected && <p className="notice">Billing isn't connected to Stripe on this server.</p>}
      <div className="grid-form">
        <div className="field">
          <label htmlFor="link-plan">Plan</label>
          <select id="link-plan" value={planCode} onChange={(e) => setPlanCode(e.target.value)}>
            {plans.map((p) => (
              <option key={p.code} value={p.code}>
                {p.name}
              </option>
            ))}
          </select>
        </div>
        <fieldset className="field">
          <legend>Billing</legend>
          <div className="row">
            {(['month', 'year'] as BillingInterval[]).map((i) => (
              <label key={i} className="choice">
                <input type="radio" name="link-interval" checked={interval === i} onChange={() => setBillingInterval(i)} />
                {intervalLabel(i)}
              </label>
            ))}
          </div>
        </fieldset>
      </div>
      {plan && (
        <p className="small">
          {formatMoney(price)} ex GST, {formatMoney(price + gstOf(price))} inc GST, each {interval === 'year' ? 'year' : 'month'}.
        </p>
      )}
      <FormError error={error} />
      <button type="submit" className="primary" disabled={busy || !plan || !detail.stripeConnected}>
        {busy ? 'Making the link…' : 'Make the link'}
      </button>
      {url && (
        <div className="link-result">
          <p className="secret break">
            <code>{url}</code>
          </p>
          <div className="row">
            <button type="button" className="secondary" onClick={copy}>
              Copy link
            </button>
            <a href={url} target="_blank" rel="noreferrer noopener">
              Open Stripe Checkout<span className="visually-hidden"> (opens in a new tab)</span>
            </a>
          </div>
          <p className="muted small" role="status">
            {copied ?? 'Stripe links stop working after 24 hours.'}
          </p>
        </div>
      )}
    </form>
  );
}

function RepForm({ detail, onDone }: { detail: TrialDetail; onDone: DoneHandler }) {
  const t = detail.trial;
  const [reps, setReps] = useState<TrialRep[] | null>(null);
  const [staffId, setStaffId] = useState(t.salesRepId ?? '');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    getReps()
      .then(setReps)
      .catch((e) => setError(errorMessage(e)));
  }, []);

  async function submit(event: FormEvent) {
    event.preventDefault();
    setBusy(true);
    setError(null);
    try {
      const updated = await assignRep(t.accountId, staffId || null);
      onDone(updated, updated.trial.repName ? `${updated.trial.repName} is now the rep.` : 'No rep now.');
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  return (
    <form className="action trials-form" onSubmit={submit} aria-labelledby="rep-heading">
      <h3 id="rep-heading">Assign rep</h3>
      <div className="field">
        <label htmlFor="rep-select">Sales rep</label>
        <select id="rep-select" value={staffId} onChange={(e) => setStaffId(e.target.value)} disabled={!reps}>
          <option value="">No rep</option>
          {reps?.map((r) => (
            <option key={r.id} value={r.id}>
              {r.name} ({r.role === 'PlatformOwner' ? 'Platform Owner' : r.role})
            </option>
          ))}
        </select>
      </div>
      <FormError error={error} />
      <button type="submit" className="primary" disabled={busy || !reps}>
        {busy ? 'Saving…' : 'Save'}
      </button>
    </form>
  );
}

function ProgressForm({ detail, onDone }: { detail: TrialDetail; onDone: DoneHandler }) {
  const t = detail.trial;
  const [percent, setPercent] = useState(t.onboardingPercent == null ? '' : String(t.onboardingPercent));
  const [lastActive, setLastActive] = useState(t.lastActiveUtc ? t.lastActiveUtc.slice(0, 10) : '');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  async function submit(event: FormEvent) {
    event.preventDefault();
    const pct = percent.trim() === '' ? null : Number(percent);
    if (pct != null && (!Number.isInteger(pct) || pct < 0 || pct > 100)) {
      setError('Onboarding progress must be a whole number from 0 to 100.');
      return;
    }
    const seen = lastActive ? new Date(`${lastActive}T12:00:00`).toISOString() : null;
    if (pct == null && !seen) {
      setError('Enter the onboarding progress or when the practice was last active.');
      return;
    }
    setBusy(true);
    setError(null);
    try {
      onDone(await recordProgress(t.accountId, pct, seen), 'Progress recorded.');
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  return (
    <form className="action trials-form" onSubmit={submit} aria-labelledby="progress-heading">
      <h3 id="progress-heading">Record progress</h3>
      <p className="muted small">Until Kavanii reports these itself, record what the practice tells you.</p>
      <div className="grid-form">
        <div className="field">
          <label htmlFor="progress-percent">Onboarding done (%)</label>
          <input id="progress-percent" type="number" min={0} max={100} value={percent} onChange={(e) => setPercent(e.target.value)} />
        </div>
        <div className="field">
          <label htmlFor="progress-active">Last active</label>
          <input
            id="progress-active"
            type="date"
            max={new Date().toISOString().slice(0, 10)}
            value={lastActive}
            onChange={(e) => setLastActive(e.target.value)}
          />
        </div>
      </div>
      <FormError error={error} />
      <button type="submit" className="primary" disabled={busy}>
        {busy ? 'Saving…' : 'Save'}
      </button>
    </form>
  );
}

// ---------- My tasks ----------

function MyTasks({ me, tasks, onChanged }: { me: Me; tasks: SalesTask[] | null; onChanged: () => void }) {
  const [busyId, setBusyId] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);

  async function markDone(task: SalesTask) {
    setBusyId(task.id);
    setError(null);
    try {
      await taskDone(task.id);
      onChanged();
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusyId(null);
    }
  }

  return (
    <section className="card" aria-labelledby="tasks-heading">
      <h2 id="tasks-heading" tabIndex={-1}>
        My tasks
      </h2>
      <FormError error={error} />
      {!tasks && <Skeleton lines={2} label="Loading your tasks…" />}
      {tasks && tasks.length === 0 && (
        <EmptyState icon="trials" title="No open tasks for you">
          <p>Tasks are made when a trial looks likely to convert. They show here when assigned to you.</p>
        </EmptyState>
      )}
      {tasks && tasks.length > 0 && (
        <ul className="trials-tasks">
          {tasks.map((task) => (
            <li key={task.id}>
              <div>
                <a href={`#/trials/${task.accountId}`}>{task.title}</a>
                <br />
                <span className="muted small">
                  {task.dueUtc ? `Due ${formatDay(task.dueUtc)}` : 'No due date'} · made by {task.createdBy === 'system' ? 'the system' : task.createdBy}
                </span>
              </div>
              {canWorkTrials(me) && (
                <button type="button" className="secondary" disabled={busyId === task.id} onClick={() => markDone(task)}>
                  {busyId === task.id ? 'Saving…' : 'Done'}
                  <span className="visually-hidden">: {task.title}</span>
                </button>
              )}
            </li>
          ))}
        </ul>
      )}
    </section>
  );
}
