// Types and calls for Revenue analytics (/api/revenue) and Retention (/api/retention).
import { api } from '../api';

export interface MonthFigures {
  month: string;
  name: string;
  openingMrrCents: number;
  newMrrCents: number;
  expansionMrrCents: number;
  contractionMrrCents: number;
  churnedMrrCents: number;
  reactivationMrrCents: number;
  closingMrrCents: number;
  netNewMrrCents: number;
  customersStart: number;
  customersEnd: number;
  newCustomers: number;
  churnedCustomers: number;
  reactivatedCustomers: number;
  refundsCents: number;
  provisional: boolean;
}

export interface PeriodMetrics {
  from: string;
  to: string;
  months: number;
  openingMrrCents: number;
  closingMrrCents: number;
  newMrrCents: number;
  expansionMrrCents: number;
  contractionMrrCents: number;
  churnedMrrCents: number;
  reactivationMrrCents: number;
  netNewMrrCents: number;
  mrrGrowthPercent: number | null;
  arrCents: number;
  nrrPercent: number | null;
  grrPercent: number | null;
  arpaCents: number | null;
  customerChurnPercent: number | null;
  revenueChurnPercent: number | null;
  ltvCents: number | null;
  grossMarginPercent: number;
  customersStart: number;
  customersEnd: number;
  newCustomers: number;
  churnedCustomers: number;
  reactivatedCustomers: number;
  refundsCents: number;
}

export interface TrialCohort {
  month: string;
  name: string;
  started: number;
  converted: number;
  stillOnTrial: number;
  notConverted: number;
  conversionPercent: number | null;
  decidedConversionPercent: number | null;
  medianDaysToConvert: number | null;
}

export interface MethodNote {
  name: string;
  text: string;
}

export interface RevenueSummary {
  generatedUtc: string;
  from: string;
  to: string;
  compareFrom: string | null;
  compareTo: string | null;
  compareLabel: string | null;
  months: MonthFigures[];
  period: PeriodMetrics;
  comparison: PeriodMetrics | null;
  cohorts: TrialCohort[];
  settings: { grossMarginPercent: number; default: boolean };
  lastComputedUtc: string | null;
  historyKeptSinceUtc: string | null;
  refundSources: string[];
  notes: string[];
  methods: MethodNote[];
}

export type Movement = 'new' | 'expansion' | 'contraction' | 'churned' | 'reactivation' | 'paying' | 'all';

export interface RevenueAccountRow {
  month: string;
  accountId: string;
  orgNumber: string;
  practiceName: string;
  planCode: string | null;
  status: string | null;
  previousMrrCents: number;
  mrrCents: number;
  movement: string;
  changeCents: number;
}

export interface RevenueAccounts {
  from: string;
  to: string;
  movement: string;
  total: number;
  truncated: boolean;
  rows: RevenueAccountRow[];
}

export type Compare = 'previous' | 'year' | 'none';

function query(params: Record<string, string>): string {
  return new URLSearchParams(params).toString();
}

export const getRevenueSummary = (from: string, to: string, compare: Compare) =>
  api<RevenueSummary>(`/api/revenue/summary?${query({ from, to, compare })}`);

export const getRevenueAccounts = (from: string, to: string, movement: Movement) =>
  api<RevenueAccounts>(`/api/revenue/accounts?${query({ from, to, movement })}`);

export const exportUrl = (kind: 'csv' | 'xlsx' | 'report', from: string, to: string, compare: Compare) =>
  `/api/revenue/${kind === 'report' ? 'report' : `export.${kind}`}?${query({ from, to, compare })}`;

export const runSnapshots = (rebuild: boolean) =>
  api<{ monthsWritten: number; rows: number; firstMonth: string; lastMonth: string }>('/api/revenue/snapshots/run', {
    method: 'POST',
    body: { rebuild },
  });

export const saveMargin = (grossMarginPercent: number) =>
  api<{ grossMarginPercent: number }>('/api/revenue/settings', { method: 'PUT', body: { grossMarginPercent } });

// ---------- Retention ----------

export type OfferKind = 'percent-off' | 'extended-grace' | 'free-credits';

export interface RetentionOffer {
  id: string;
  accountId: string;
  practiceName: string;
  kind: OfferKind;
  kindLabel: string;
  description: string;
  percentOff: number | null;
  months: number | null;
  graceDays: number | null;
  credits: number | null;
  valueCents: number;
  reason: string;
  status: 'pending-approval' | 'applied' | 'rejected' | 'withdrawn' | 'failed';
  approvalReason: string | null;
  approverPermission: string | null;
  outcome: 'open' | 'accepted' | 'declined' | 'stayed' | 'left';
  outcomeNote: string | null;
  requestedByName: string;
  decidedByName: string | null;
  decidedUtc: string | null;
  decisionNote: string | null;
  result: string | null;
  createdUtc: string;
  canDecide: boolean;
  canWithdraw: boolean;
}

export interface RetentionReason {
  code: string;
  label: string;
  points: number;
}

export interface RetentionAccount {
  accountId: string;
  orgNumber: string;
  practiceName: string;
  status: string;
  statusLabel: string;
  planCode: string | null;
  mrrCents: number;
  score: number;
  change: number | null;
  band: 'high' | 'medium' | 'low';
  bandLabel: string;
  reasons: RetentionReason[];
  actions: string[];
  suggestedOffer: OfferKind | null;
  cancellationReason: string | null;
  cancellationReasonLabel: string | null;
  smsLast30Days: number | null;
  previousSmsLast30Days: number | null;
  usageUtc: string | null;
  computedUtc: string;
  latestOffer: RetentionOffer | null;
  openOffers: number;
}

export interface RetentionList {
  generatedUtc: string;
  computedUtc: string | null;
  high: number;
  medium: number;
  low: number;
  mrrAtRiskCents: number;
  accounts: RetentionAccount[];
  pendingApprovals: RetentionOffer[];
  approvalThresholdCents: number;
  creditValueCents: number;
  canEdit: boolean;
  canApproveDiscounts: boolean;
  usageConnected: boolean;
  notes: string[];
}

export interface OfferRequest {
  kind: OfferKind;
  percentOff?: number;
  months?: number;
  graceDays?: number;
  credits?: number;
  reason: string;
}

export const getRetention = (band: string) => api<RetentionList>(`/api/retention/?${query({ band })}`);

export const getRetentionAccount = (id: string) =>
  api<{ account: RetentionAccount; offers: RetentionOffer[] }>(`/api/retention/accounts/${id}`);

export const runRetention = () =>
  api<{ scored: number; highRisk: number; someRisk: number; usageRead: number; usageNote: string | null }>(
    '/api/retention/run',
    { method: 'POST' },
  );

export const makeOffer = (accountId: string, body: OfferRequest) =>
  api<{ offer: RetentionOffer; message: string }>(`/api/retention/accounts/${accountId}/offers`, {
    method: 'POST',
    body,
  });

export const approveOffer = (id: string, note?: string) =>
  api<{ offer: RetentionOffer; message: string }>(`/api/retention/offers/${id}/approve`, {
    method: 'POST',
    body: { note: note ?? null },
  });

export const rejectOffer = (id: string, note: string) =>
  api<RetentionOffer>(`/api/retention/offers/${id}/reject`, { method: 'POST', body: { note } });

export const withdrawOffer = (id: string) =>
  api<RetentionOffer>(`/api/retention/offers/${id}/withdraw`, { method: 'POST' });

export const setOutcome = (id: string, outcome: RetentionOffer['outcome'], note?: string) =>
  api<RetentionOffer>(`/api/retention/offers/${id}/outcome`, { method: 'PUT', body: { outcome, note: note ?? null } });
