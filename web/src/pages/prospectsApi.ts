// Types and calls for prospect review (/api/marketing/prospects) and lead qualification (stages, signals, touches,
// handover briefings).
import { api } from '../api';
import type { LeadDetail, LeadStage, ScoreReason } from './marketingApi';

const base = '/api/marketing';

// ---------- Prospects ----------

export type ProspectStatus = 'pending' | 'approved' | 'rejected' | 'pushed';
export const prospectStatuses: ProspectStatus[] = ['pending', 'approved', 'rejected', 'pushed'];
export const prospectStatusLabels: Record<ProspectStatus, string> = {
  pending: 'To review',
  approved: 'Approved',
  rejected: 'Rejected',
  pushed: 'Now a lead',
};

export type ContactCheck = 'found' | 'nothing-found' | 'no-website' | 'blocked' | 'failed';

export interface Prospect {
  id: string;
  campaignId: string;
  placeId: string | null;
  name: string;
  address: string | null;
  suburb: string | null;
  state: string | null;
  postcode: string | null;
  phone: string | null;
  email: string | null;
  website: string | null;
  specialty: string | null;
  rating: number | null;
  reviewCount: number | null;
  sourceName: string;
  sourceUrl: string;
  retrievedUtc: string;
  isSample: boolean;
  status: ProspectStatus;
  reviewedBy: string | null;
  reviewedUtc: string | null;
  rejectReason: string | null;
  leadId: string | null;
  pushedUtc: string | null;
  contactCheck: ContactCheck | null;
  contactCheckNote: string | null;
  foundEmails: string[];
  foundPhones: string[];
  pagesRead: string[];
  contactCheckedUtc: string | null;
  filledFromWebsite: string[];
  canPush: boolean;
  pushBlockedReason: string | null;
}

export interface ResearchInput {
  campaignId: string;
  specialty?: string;
  area?: string;
  pageToken?: string;
  sample?: boolean;
}

export interface ResearchResult {
  items: Prospect[];
  added: number;
  updated: number;
  dropped: number;
  skippedCustomers: number;
  nextPageToken: string | null;
}

export type BulkAction = 'approve' | 'reject' | 'push' | 'find-contacts';

export interface BulkResult {
  results: { id: string; ok: boolean; result: string | null; error: string | null }[];
  done: number;
  failed: number;
  items: Prospect[];
}

export const getProspects = (campaignId: string, status?: string) =>
  api<{ items: Prospect[]; counts: Record<ProspectStatus, number> }>(
    `${base}/prospects?campaignId=${encodeURIComponent(campaignId)}${status ? `&status=${encodeURIComponent(status)}` : ''}`,
  );
export const researchProspects = (input: ResearchInput) =>
  api<ResearchResult>(`${base}/prospects/research`, { method: 'POST', body: input });
export const updateProspect = (id: string, input: { email: string; phone: string }) =>
  api<Prospect>(`${base}/prospects/${id}`, { method: 'PUT', body: input });
export const approveProspect = (id: string) => api<Prospect>(`${base}/prospects/${id}/approve`, { method: 'POST' });
export const rejectProspect = (id: string, reason?: string) =>
  api<Prospect>(`${base}/prospects/${id}/reject`, { method: 'POST', body: { reason } });
export const findProspectContacts = (id: string) =>
  api<Prospect>(`${base}/prospects/${id}/find-contacts`, { method: 'POST' });
export const pushProspect = (id: string) =>
  api<{ prospect: Prospect; result: 'created' | 'merged'; leadId: string }>(`${base}/prospects/${id}/push`, {
    method: 'POST',
  });
export const bulkProspects = (input: { campaignId?: string; ids?: string[]; action: BulkAction; reason?: string }) =>
  api<BulkResult>(`${base}/prospects/bulk`, { method: 'POST', body: input });

// ---------- Qualification ----------

export type IntentSignal = 'website-form' | 'demo-request' | 'email-click' | 'reply';
export const intentSignalLabels: Record<IntentSignal, string> = {
  'website-form': 'Website form',
  'demo-request': 'Demo request',
  'email-click': 'Email click',
  reply: 'Reply',
};

export interface LeadEvent {
  id: string;
  kind: 'touch' | 'signal' | 'merge' | 'stage' | 'handover';
  code: string | null;
  detail: string | null;
  landingPage: string | null;
  referrer: string | null;
  utmSource: string | null;
  utmMedium: string | null;
  utmCampaign: string | null;
  utmTerm: string | null;
  utmContent: string | null;
  createdBy: string;
  occurredUtc: string;
}

export interface LeadBriefing {
  id: string;
  body: string;
  aiDrafted: boolean;
  ownerId: string;
  ownerName: string | null;
  nextAction: string | null;
  nextActionDueUtc: string | null;
  scoreAtHandover: number;
  createdBy: string;
  createdUtc: string;
}

export interface Attribution {
  channel: string | null;
  landingPage: string | null;
  referrer: string | null;
  utmSource: string | null;
  utmMedium: string | null;
  utmCampaign: string | null;
  utmTerm: string | null;
  utmContent: string | null;
  firstTouchUtc: string | null;
  sourceCampaignId: string | null;
}

export interface LeadQualification {
  leadId: string;
  stage: LeadStage;
  mqlUtc: string | null;
  sqlUtc: string | null;
  handedOverUtc: string | null;
  threshold: number;
  score: number;
  fitReasons: ScoreReason[];
  intentReasons: ScoreReason[];
  signals: { websiteForms: number; demoRequests: number; emailClicks: number; replies: number; lastUtc: string | null };
  currentSoftware: string | null;
  attribution: Attribution;
  ownerId: string | null;
  ownerName: string | null;
  nextAction: string | null;
  nextActionDueUtc: string | null;
  history: LeadEvent[];
  briefings: LeadBriefing[];
  canHandover: boolean;
  handoverBlockedReason: string | null;
}

export interface TouchInput {
  landingPage?: string;
  referrer?: string;
  utmSource?: string;
  utmMedium?: string;
  utmCampaign?: string;
  utmTerm?: string;
  utmContent?: string;
  note?: string;
}

export const getQualification = (id: string) => api<LeadQualification>(`${base}/leads/${id}/qualification`);
export const addSignal = (id: string, kind: IntentSignal, detail?: string) =>
  api<LeadQualification>(`${base}/leads/${id}/signals`, { method: 'POST', body: { kind, detail } });
export const addTouch = (id: string, input: TouchInput) =>
  api<LeadQualification>(`${base}/leads/${id}/touches`, { method: 'POST', body: input });
export const handoverLead = (id: string, input: { ownerId: string; nextAction?: string; nextActionDueUtc?: string }) =>
  api<LeadQualification>(`${base}/leads/${id}/handover`, { method: 'POST', body: input });
export const setNextAction = (id: string, nextAction: string, nextActionDueUtc?: string) =>
  api<LeadQualification>(`${base}/leads/${id}/next-action`, { method: 'POST', body: { nextAction, nextActionDueUtc } });
export const captureLead = (input: Record<string, string | undefined>) =>
  api<{ result: 'created' | 'merged'; lead: LeadDetail; qualification: LeadQualification }>(`${base}/leads/capture`, {
    method: 'POST',
    body: input,
  });
