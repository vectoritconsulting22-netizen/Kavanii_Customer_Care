// "My tasks": the sales tasks assigned to the signed-in person, soonest due first, with Done.
import { useState } from 'react';
import { canWorkTrials, errorMessage, formatDay, type Me } from '../api';
import { EmptyState, Skeleton } from './coreUi';
import { taskDone, type SalesTask } from './trialsApi';

const dayMs = 86_400_000;

function startOfDay(d: Date): number {
  return new Date(d.getFullYear(), d.getMonth(), d.getDate()).getTime();
}

function due(task: SalesTask): { label: string; tone: string } {
  if (!task.dueUtc) return { label: 'No due date', tone: 'neutral' };
  const days = Math.round((startOfDay(new Date(task.dueUtc)) - startOfDay(new Date())) / dayMs);
  if (days < 0) return { label: `Overdue, ${formatDay(task.dueUtc)}`, tone: 'bad' };
  if (days === 0) return { label: 'Due today', tone: 'warn' };
  if (days === 1) return { label: 'Due tomorrow', tone: 'warn' };
  return { label: `Due ${formatDay(task.dueUtc)}`, tone: 'info' };
}

export function MyTasks({ me, tasks, onChanged }: { me: Me; tasks: SalesTask[] | null; onChanged: () => void }) {
  const [busyId, setBusyId] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [notice, setNotice] = useState<string | null>(null);

  async function markDone(task: SalesTask) {
    setBusyId(task.id);
    setError(null);
    setNotice(null);
    try {
      await taskDone(task.id);
      setNotice(`Done: ${task.title}`);
      onChanged();
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusyId(null);
    }
  }

  const sorted = tasks
    ? [...tasks].sort((a, b) => (a.dueUtc ? Date.parse(a.dueUtc) : Infinity) - (b.dueUtc ? Date.parse(b.dueUtc) : Infinity))
    : null;
  const overdue = sorted?.filter((t) => due(t).tone === 'bad').length ?? 0;

  return (
    <section className="card tr-panel-card" aria-labelledby="tasks-heading">
      <div className="tr-panel-head">
        <div>
          <h2 id="tasks-heading" tabIndex={-1}>
            My tasks
          </h2>
          <p className="muted small">
            Calls and follow-ups assigned to you, soonest due first.
            {overdue > 0 && (
              <>
                {' '}
                <strong className="tr-bad-text">{overdue} overdue.</strong>
              </>
            )}
          </p>
        </div>
      </div>
      {error && (
        <p className="error" role="alert">
          {error}
        </p>
      )}
      <div role="status">{notice && <p className="notice ok tr-inline-notice">{notice}</p>}</div>
      {!sorted && <Skeleton lines={3} label="Loading your tasks…" />}
      {sorted && sorted.length === 0 && (
        <EmptyState icon="trials" title="No open tasks for you">
          <p>Tasks are made when a trial looks likely to convert. They show here when assigned to you.</p>
        </EmptyState>
      )}
      {sorted && sorted.length > 0 && (
        <ul className="tr-tasks">
          {sorted.map((task) => {
            const d = due(task);
            return (
              <li key={task.id}>
                <span className={`badge ${d.tone} tr-task-due`}>{d.label}</span>
                <span className="tr-task-main">
                  <a href={`#/trials/${task.accountId}`}>{task.title}</a>
                  <span className="muted small tr-block">
                    {task.practiceName}
                    {task.orgNumber ? ` · ${task.orgNumber}` : ''} · made by {task.createdBy === 'system' ? 'the system' : task.createdBy}
                  </span>
                </span>
                {canWorkTrials(me) && (
                  <button type="button" className="secondary" disabled={busyId === task.id} onClick={() => markDone(task)}>
                    {busyId === task.id ? 'Saving…' : 'Done'}
                    <span className="visually-hidden">: {task.title}</span>
                  </button>
                )}
              </li>
            );
          })}
        </ul>
      )}
    </section>
  );
}
