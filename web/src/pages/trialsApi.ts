// Types and calls for the Trials page (native trial management, /api/trials).
import { api, type BillingInterval, type BillingStatus } from '../api';

export type TrialLaneId = 'starting' | 'engaged' | 'at-risk' | 'ending' | 'expired';

export interface LikelihoodReason {
  label: string;
  points: number;
}

export interface TrialCard {
  accountId: string;
  orgNumber: string;
  practiceName: string;
  status: BillingStatus;
  lane: TrialLaneId | '';
  day: number;
  lengthDays: number;
  daysLeft: number;
  startedUtc: string;
  endsUtc: string;
  salesRepId: string | null;
  repName: string | null;
  onboardingPercent: number | null;
  lastActiveUtc: string | null;
  likelihood: number;
  reasons: LikelihoodReason[];
  likely: boolean;
  taskMade: boolean;
  hasSubscription: boolean;
}

export interface TrialLane {
  id: TrialLaneId;
  label: string;
  count: number;
  items: TrialCard[];
}

export interface TrialBoard {
  lanes: TrialLane[];
  recentlyExpired: TrialLane;
  defaultTrialDays: number;
  likelyThreshold: number;
  stripeConnected: boolean;
}

export interface TrialExtension {
  id: string;
  days: number;
  reason: string;
  oldEndUtc: string | null;
  newEndUtc: string;
  staffName: string;
  createdUtc: string;
}

export interface TrialHistoryItem {
  id: number;
  action: string;
  actorName: string | null;
  actorType: 'staff' | 'service' | 'system';
  detail: string | null;
  status: string;
  occurredUtc: string;
}

export interface SalesTask {
  id: string;
  accountId: string;
  orgNumber: string;
  practiceName: string;
  assigneeId: string | null;
  assigneeName: string | null;
  kind: string;
  title: string;
  dueUtc: string | null;
  doneUtc: string | null;
  createdBy: string;
  createdUtc: string;
}

export interface TrialDetail {
  trial: TrialCard;
  practiceId: string;
  planCode: string | null;
  interval: BillingInterval;
  hasLiveSubscription: boolean;
  stripeConnected: boolean;
  extensions: TrialExtension[];
  history: TrialHistoryItem[];
  tasks: SalesTask[];
  /** The set-up steps Kavanii reports (null until onboarding has been read from Kavanii). */
  onboarding: { key: string; label: string; done: boolean }[] | null;
  activitySyncedUtc: string | null;
}

export interface TrialRep {
  id: string;
  name: string;
  role: string;
}

export const historyLabels: Record<string, string> = {
  'trials.extend': 'Trial extended',
  'trials.reactivate': 'Trial reactivated',
  'trials.assign-rep': 'Sales rep changed',
  'trials.progress': 'Progress recorded',
  'trials.subscribe-link': 'Subscribe link sent',
  'trials.task-made': 'Task made',
  'trials.task-done': 'Task done',
  'billing.extend-trial': 'Trial end changed (Billing)',
  'billing.checkout-link': 'Checkout link made (Billing)',
  'billing.legacy-price': 'Legacy price applied',
};

export const getBoard = () => api<TrialBoard>('/api/trials');

export const getTrial = (id: string) => api<TrialDetail>(`/api/trials/${id}`);

export const getReps = () => api<{ items: TrialRep[] }>('/api/trials/reps').then((r) => r.items);

export const getMyTasks = () => api<{ items: SalesTask[] }>('/api/trials/tasks?mine=true').then((r) => r.items);

export const extendTrial = (id: string, days: number, reason: string) =>
  api<TrialDetail>(`/api/trials/${id}/extend`, { method: 'POST', body: { days, reason } });

export const assignRep = (id: string, staffId: string | null) =>
  api<TrialDetail>(`/api/trials/${id}/rep`, { method: 'POST', body: { staffId } });

export const recordProgress = (id: string, onboardingPercent: number | null, lastActiveUtc: string | null) =>
  api<TrialDetail>(`/api/trials/${id}/progress`, {
    method: 'POST',
    body: { onboardingPercent, lastActiveUtc },
  });

/** Reads onboarding progress and last-active from Kavanii now. */
export const syncTrialActivity = (id: string) =>
  api<TrialDetail>(`/api/trials/${id}/sync-activity`, { method: 'POST' });

export const subscribeLink = (id: string, planCode: string, interval: BillingInterval) =>
  api<{ url: string }>(`/api/trials/${id}/subscribe-link`, { method: 'POST', body: { planCode, interval } });

export const taskDone = (id: string) => api<SalesTask>(`/api/trials/tasks/${id}/done`, { method: 'POST' });
