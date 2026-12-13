// The referral program (Growth → Referrals and the Customer 360 card). Amounts are cents before GST.
import { api } from '../api';

export type ReferralStatus = 'signed_up' | 'trial' | 'waiting' | 'needs_review' | 'rewarded' | 'rejected' | 'lapsed';
export type RewardStatus = 'pending' | 'ready' | 'applied' | 'used' | 'reversed' | 'rejected';

export const referralStatusOrder: ReferralStatus[] = ['needs_review', 'signed_up', 'trial', 'waiting', 'rewarded', 'lapsed', 'rejected'];

export const referralStatusLabels: Record<ReferralStatus, string> = {
  signed_up: 'Signed up',
  trial: 'On trial',
  waiting: 'Paying, waiting',
  needs_review: 'Needs review',
  rewarded: 'Rewarded',
  rejected: 'Rejected',
  lapsed: 'Lapsed',
};

export const referralStatusTone: Record<ReferralStatus, 'ok' | 'warn' | 'bad' | 'neutral'> = {
  signed_up: 'neutral',
  trial: 'neutral',
  waiting: 'neutral',
  needs_review: 'warn',
  rewarded: 'ok',
  rejected: 'bad',
  lapsed: 'neutral',
};

export const rewardStatusTone: Record<RewardStatus, 'ok' | 'warn' | 'bad' | 'neutral'> = {
  pending: 'warn',
  ready: 'neutral',
  applied: 'ok',
  used: 'ok',
  reversed: 'neutral',
  rejected: 'neutral',
};

export interface ReferralReward {
  id: string;
  side: 'referrer' | 'referred';
  sideLabel: string;
  amountCents: number;
  status: RewardStatus;
  statusLabel: string;
  moneyRequestId: number | null;
  appliedUtc: string | null;
  usedUtc: string | null;
  reversedUtc: string | null;
  reversedReason: string | null;
  createdUtc: string;
}

export interface Referral {
  id: string;
  referrerAccountId: string;
  referrerName: string;
  referredAccountId: string;
  referredName: string;
  referredStatus: string;
  code: string;
  source: 'website' | 'kavanii' | 'staff';
  sourceLabel: string;
  status: ReferralStatus;
  statusLabel: string;
  statusReason: string | null;
  flags: { key: string; label: string }[];
  createdUtc: string;
  firstPaidUtc: string | null;
  qualifiesUtc: string | null;
  rewardedUtc: string | null;
  daysToReward: number | null;
  reviewApproved: boolean;
  reviewedByName: string | null;
  reviewedUtc: string | null;
  reviewNote: string | null;
  createdByName: string | null;
  rewards: ReferralReward[];
}

export interface ReferralList {
  items: Referral[];
  counts: Record<ReferralStatus, number>;
  total: number;
  canEdit: boolean;
}

export interface Funnel {
  referred: number;
  trial: number;
  paying: number;
  rewarded: number;
}

export interface ReferralSettings {
  enabled: boolean;
  referrerRewardCents: number;
  referredRewardCents: number;
  daysToWait: number;
  yearlyCap: number;
  linkBase: string;
}

export interface ReferralOverview {
  thisMonth: Funnel;
  allTime: Funnel;
  referredMrrCents: number;
  payingReferred: number;
  rewardCostCents: number;
  rewardCostThisMonthCents: number;
  welcomeCostCents: number;
  referrerCostCents: number;
  needsReview: number;
  activeReferrers: number;
  topReferrers: {
    accountId: string;
    practiceName: string;
    referred: number;
    paying: number;
    rewarded: number;
    earnedCents: number;
    mrrCents: number;
  }[];
  settings: ReferralSettings;
}

export interface ReferralSettingsView extends ReferralSettings {
  canEdit: boolean;
  approvalThresholdCents: number;
}

export interface AccountReferrals {
  enabled: boolean;
  canRefer: boolean;
  code: string | null;
  link: string | null;
  codeDisabledReason: string | null;
  referredBy: Referral | null;
  referrals: Referral[];
  earnedCents: number;
  pendingCents: number;
  referrerRewardCents: number;
  referredRewardCents: number;
  canEdit: boolean;
}

export interface RunResult {
  checked: number;
  moved: number;
  rewarded: number;
  needsReview: number;
  lapsed: number;
  applied: number;
}

type Changed = { message: string; referral: Referral };

export const getReferrals = (params: { status?: string; q?: string; month?: string }) => {
  const query = new URLSearchParams();
  if (params.status) query.set('status', params.status);
  if (params.q) query.set('q', params.q);
  if (params.month) query.set('month', params.month);
  const text = query.toString();
  return api<ReferralList>(`/api/referrals${text ? `?${text}` : ''}`);
};

export const getReferralOverview = () => api<ReferralOverview>('/api/referrals/overview');

export const getReferralSettings = () => api<ReferralSettingsView>('/api/referrals/settings');

export const saveReferralSettings = (s: ReferralSettings) =>
  api<{ message: string }>('/api/referrals/settings', { method: 'PUT', body: s });

export const getAccountReferrals = (accountId: string) => api<AccountReferrals>(`/api/referrals/accounts/${accountId}`);

export const linkReferral = (referredAccountId: string, code: string) =>
  api<Changed>('/api/referrals/link', { method: 'POST', body: { referredAccountId, code } });

export const approveReferral = (id: string, reason?: string) =>
  api<Changed>(`/api/referrals/${id}/approve`, { method: 'POST', body: { reason: reason ?? null } });

export const rejectReferral = (id: string, reason: string) =>
  api<Changed>(`/api/referrals/${id}/reject`, { method: 'POST', body: { reason } });

export const reverseReward = (id: string, reason: string) =>
  api<Changed>(`/api/referrals/rewards/${id}/reverse`, { method: 'POST', body: { reason } });

export const runReferrals = () => api<RunResult>('/api/referrals/run', { method: 'POST' });
