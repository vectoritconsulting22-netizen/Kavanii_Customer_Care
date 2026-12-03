// Types and calls for AI sales calls (/api/calls/sales): the compliance sign-off, campaigns, washing and outcomes.
import { api } from '../api';

const base = '/api/calls/sales';

export interface SalesSignOff {
  id: string;
  signedById: string;
  signedByName: string;
  signerRole: string;
  scriptVersion: string;
  notes: string | null;
  signedUtc: string;
  revokedUtc: string | null;
  revokedBy: string | null;
  revokeReason: string | null;
}

export interface SalesSignOffItem {
  key: SignOffKey;
  label: string;
  help: string;
}

export type SignOffKey =
  'spamAct' | 'doNotCallRegisterAct' | 'telemarketingStandard' | 'callingHours' | 'recordingNotice' | 'scriptReviewed';

export interface SalesCampaign {
  id: string;
  name: string;
  leadStatuses: string[];
  ownerId: string | null;
  status: 'draft' | 'active' | 'paused' | 'finished';
  maxAttempts: number;
  retryHours: number;
  createdBy: string;
  createdUtc: string;
  lastDialUtc: string | null;
  states: Record<string, number>;
  outcomes: Record<string, number>;
}

export interface SalesTargetRow {
  id: string;
  campaignId: string;
  leadId: string;
  lead: string;
  contactName: string | null;
  leadStatus: string;
  leadState: string | null;
  state: 'pending' | 'calling' | 'done' | 'blocked' | 'exhausted';
  attempts: number;
  lastAttemptUtc: string | null;
  nextAttemptUtc: string | null;
  blockedReason: string | null;
  outcome: string | null;
  outcomeLabel: string;
  answers: string | null;
  summary: string | null;
  lastCallId: string | null;
  wash: 'not washed' | 'clear' | 'expired' | 'on the Register';
  washExpiresUtc: string | null;
  consent: boolean;
  doNotCall: boolean;
}

export interface SalesOverview {
  signOff: {
    active: boolean;
    locked: string | null;
    latest: SalesSignOff | null;
    canSignOff: boolean;
    scriptVersion: string;
    script: { key: string; text: string }[];
    items: SalesSignOffItem[];
  };
  mode: 'advisory' | 'approval' | 'autopilot';
  outboundStopped: boolean;
  switchOn: boolean;
  twilioConnected: boolean;
  aiConnected: boolean;
  dncr: {
    configured: boolean;
    washed: number;
    current: number;
    registered: number;
    lastWashUtc: string | null;
    policy: string;
  };
  campaigns: SalesCampaign[];
  recent: SalesTargetRow[];
  callableStatuses: string[];
  outcomeLabels: Record<string, string>;
  live: boolean;
}

export type SignOffRequest = Record<SignOffKey, boolean> & {
  signerRole: string;
  scriptVersion: string;
  notes?: string;
};

export interface CampaignRequest {
  name?: string;
  leadStatuses?: string[];
  ownerId?: string | null;
  maxAttempts?: number;
  retryHours?: number;
  status?: SalesCampaign['status'];
}

export const getSalesCalls = () => api<SalesOverview>(base);
export const signOffSalesCalls = (r: SignOffRequest) =>
  api<SalesSignOff>(`${base}/sign-off`, { method: 'POST', body: r });
export const revokeSalesCalls = (reason: string) =>
  api<SalesSignOff>(`${base}/sign-off/revoke`, {
    method: 'POST',
    body: { reason },
  });
export const createSalesCampaign = (r: CampaignRequest) =>
  api<{ campaign: SalesCampaign; enrolled: number }>(`${base}/campaigns`, {
    method: 'POST',
    body: r,
  });
export const updateSalesCampaign = (id: string, r: CampaignRequest) =>
  api<SalesCampaign>(`${base}/campaigns/${id}`, { method: 'PUT', body: r });
export const enrolSalesCampaign = (id: string) =>
  api<{ enrolled: number }>(`${base}/campaigns/${id}/enrol`, {
    method: 'POST',
  });
export const washSalesCampaign = (id: string) =>
  api<{ washed: number; registered: number }>(`${base}/campaigns/${id}/wash`, {
    method: 'POST',
  });
export const callNextSalesCampaign = (id: string) =>
  api<{ placed: boolean; callId: string | null }>(`${base}/campaigns/${id}/call-next`, { method: 'POST' });
export const getSalesTargets = (id: string) => api<SalesTargetRow[]>(`${base}/campaigns/${id}/targets`);
