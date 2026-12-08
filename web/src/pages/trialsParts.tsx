// Small pieces shared by the Trials board, list, detail panel and tasks.
import { useEffect, useState } from 'react';
import type { Me } from '../api';
import { initials } from './Support';
import type { TrialCard } from './trialsApi';

const shortDay = new Intl.DateTimeFormat('en-AU', { day: 'numeric', month: 'short' });

export function short(value: string | null): string {
  return value ? shortDay.format(new Date(value)) : 'not known';
}

export const laneLabels: Record<string, string> = {
  starting: 'Starting',
  engaged: 'Engaged',
  'at-risk': 'At risk',
  ending: 'Ending in 7 days',
  expired: 'Expired',
};

export function endsText(c: TrialCard): string {
  if (c.status === 'trial_expired') return `Ended ${short(c.endsUtc)}`;
  if (c.daysLeft <= 0) return 'Ends today';
  if (c.daysLeft === 1) return 'Ends tomorrow';
  return `${c.daysLeft} days left`;
}

export function endsTone(c: TrialCard): string {
  if (c.status === 'trial_expired') return 'neutral';
  if (c.daysLeft <= 2) return 'bad';
  if (c.daysLeft <= 7) return 'warn';
  return 'ok';
}

/** The badge for how long a trial has left, or "Subscribed". */
export function EndsBadge({ c }: { c: TrialCard }) {
  if (c.hasSubscription) return <span className="badge ok tr-ends">Subscribed</span>;
  return <span className={`badge ${endsTone(c)} tr-ends`}>{endsText(c)}</span>;
}

/** "★ 72% likely" (peach when the score passes the threshold), with the reasons as a tooltip. */
export function LikelyPill({ c }: { c: TrialCard }) {
  const reasons = c.reasons.map((r) => `${r.label}: +${r.points}`).join('\n');
  return (
    <span className={`tr-likely${c.likely ? ' on' : ''}`} title={reasons || undefined}>
      {c.likely && <span aria-hidden="true">★ </span>}
      {c.likelihood}%<span className="tr-likely-word"> likely</span>
      {c.likely && <span className="visually-hidden"> (likely to convert)</span>}
    </span>
  );
}

/** Set-up progress as a labelled bar, or a quiet "not reported". */
export function SetupBar({ percent, compact }: { percent: number | null; compact?: boolean }) {
  if (percent == null)
    return (
      <span className={`tr-setup${compact ? ' compact' : ''}`}>
        <span className="tr-setup-label">Set-up</span>
        <span className="tr-setup-none">not reported</span>
      </span>
    );
  const p = Math.max(0, Math.min(100, percent));
  return (
    <span className={`tr-setup${compact ? ' compact' : ''}`}>
      <span className="tr-setup-label">Set-up</span>
      <span
        className={`tr-bar${p >= 60 ? ' good' : p < 25 ? ' low' : ''}`}
        role="progressbar"
        aria-label="Set-up done"
        aria-valuemin={0}
        aria-valuemax={100}
        aria-valuenow={p}
      >
        <span style={{ width: `${Math.max(3, p)}%` }} />
      </span>
      <span className="tr-setup-pct">{p}%</span>
    </span>
  );
}

export function RepChip({ c, me }: { c: TrialCard; me: Me }) {
  if (!c.salesRepId) return <span className="tr-norep">No rep</span>;
  return (
    <span className="tr-rep" title={`Rep: ${c.repName ?? ''}`}>
      <span className="dk-avatar sm support" aria-hidden="true">
        {initials(c.repName)}
      </span>
      <span className="tr-rep-name">{c.salesRepId === me.id ? 'You' : c.repName}</span>
    </span>
  );
}

/** State kept for this browser tab (sessionStorage), like the Customers filters. */
export function useTabState<T>(key: string, initial: T): [T, (value: T) => void] {
  const [value, setValue] = useState<T>(() => {
    try {
      const raw = sessionStorage.getItem(key);
      return raw ? (JSON.parse(raw) as T) : initial;
    } catch {
      return initial;
    }
  });
  useEffect(() => {
    try {
      sessionStorage.setItem(key, JSON.stringify(value));
    } catch {
      // Private mode: nothing to remember.
    }
  }, [key, value]);
  return [value, setValue];
}
