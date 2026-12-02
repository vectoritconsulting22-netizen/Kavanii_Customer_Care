// Types and calls for the contact centre (/api/calls). Caller ID is never proof of identity: a number match is only a
// suggestion until Verify caller passes.

import { api } from '../api';

export type CallDirection = 'inbound' | 'outbound';
export type CallState = 'ringing' | 'queued' | 'in-progress' | 'completed' | 'missed' | 'voicemail' | 'failed';
export type CallOutcome = 'answered' | 'voicemail' | 'no-answer' | 'wrong-number' | 'follow-up';
export type CallRelatedType = 'customer' | 'trial' | 'lead';

export const callStateLabels: Record<CallState, string> = {
  ringing: 'Ringing',
  queued: 'Waiting',
  'in-progress': 'Talking',
  completed: 'Completed',
  missed: 'Missed',
  voicemail: 'Voicemail',
  failed: 'Failed',
};

export const callStateTone: Record<CallState, 'ok' | 'warn' | 'bad' | 'neutral'> = {
  ringing: 'warn',
  queued: 'warn',
  'in-progress': 'ok',
  completed: 'neutral',
  missed: 'bad',
  voicemail: 'warn',
  failed: 'bad',
};

export const callOutcomeLabels: Record<CallOutcome, string> = {
  answered: 'Answered',
  voicemail: 'Voicemail',
  'no-answer': 'No answer',
  'wrong-number': 'Wrong number',
  'follow-up': 'Follow-up needed',
};

export interface ContactCentreStatus {
  configured: boolean;
  /** Settings still to add, for example "Twilio:AccountSid". */
  missing: string[];
  supportNumber: string | null;
  salesNumber: string | null;
  recordCalls: boolean;
  transcribe: boolean;
  aiFirst: boolean;
  aiConfigured: boolean;
  aiOutboundEnabled: boolean;
  open: boolean;
  hoursText: string;
  identity: string;
  queues: string[];
  canUseAiOutbound: boolean;
}

export interface VoiceToken {
  token: string;
  identity: string;
  expiresUtc: string;
  callerId: string | null;
}

export interface CallRow {
  id: string;
  direction: CallDirection;
  from: string;
  fromDisplay: string;
  to: string;
  toDisplay: string;
  state: CallState;
  handler: 'person' | 'ai';
  onHold: boolean;
  queue: string;
  outcome: CallOutcome | null;
  notes: string | null;
  staffId: string | null;
  staffName: string | null;
  accountId: string | null;
  customerName: string | null;
  orgNumberText: string | null;
  /** "matched by number, not verified", "verified on this call" or "chosen by staff". */
  matchLabel: string | null;
  startedUtc: string;
  answeredUtc: string | null;
  endedUtc: string | null;
  durationSeconds: number | null;
  ticketId: string | null;
  ticketRef: string | null;
  verified: boolean;
  verifiedBy: string | null;
  recordingUrl: string | null;
  hasTranscript: boolean;
  aiSummary: string | null;
  relatedType: CallRelatedType | null;
  relatedId: string | null;
}

export interface CallPage {
  items: CallRow[];
  total: number;
  page: number;
  pageSize: number;
}

export interface QueueCount {
  name: string;
  waiting: number;
}

export interface LiveCalls {
  configured: boolean;
  queues: QueueCount[];
  incoming: CallRow[];
  mine: CallRow[];
  missed: CallRow[];
  agentsAvailable: number;
  myPresence: 'available' | 'away';
}

export interface PopMatch {
  accountId: string;
  orgNumberText: string;
  name: string;
  planName: string | null;
  status: string;
  ownerName: string | null;
  contactName: string | null;
  contactRole: string | null;
  matchLabel: string;
  verified: boolean;
  link: string;
}

export interface PopTicket {
  id: string;
  reference: string;
  subject: string;
  status: string;
  statusLabel: string;
  module: string | null;
  updatedUtc: string;
  link: string;
}

export interface PopIssue {
  id: string;
  title: string;
  module: string | null;
  updatedUtc: string;
}

export interface PopInteraction {
  kind: 'call' | 'chat';
  whenUtc: string;
  title: string;
  detail: string | null;
  link: string | null;
}

export interface AiTurn {
  turn: number;
  callerText: string;
  agentText: string;
  action: string;
  reason: string | null;
  occurredUtc: string;
}

export interface Verification {
  accountId: string;
  nameConfirmed: boolean;
  abnConfirmed: boolean;
  /** Kavanii isn't connected or has no ABN, so that check is skipped. */
  abnUnavailable: boolean;
  codeSent: boolean;
  codeSentTo: string | null;
  codeExpiresUtc: string | null;
  triesLeft: number;
  codeConfirmed: boolean;
  verified: boolean;
}

export interface ScreenPop {
  call: CallRow;
  matchNote: string;
  matches: PopMatch[];
  openTickets: PopTicket[];
  knownIssues: PopIssue[];
  issuesForTheirModules: boolean;
  lastInteractions: PopInteraction[];
  aiTurns: AiTurn[];
  verifications: Verification[];
}

export interface CallbackRow {
  id: string;
  ticketId: string;
  ticketRef: string | null;
  name: string;
  phone: string;
  phoneE164: string | null;
  preferredTime: string | null;
  note: string | null;
  requestedBy: string;
  createdUtc: string;
  practiceId: string | null;
}

export interface StaffOption {
  id: string;
  name: string;
  role: string;
  available: boolean;
}

export interface DialResult {
  callId: string;
  to: string;
  callerId: string;
}

export interface TicketFromCall {
  ticketId: string;
  reference: string;
  assigneeName: string | null;
  /** sent, failed, not-connected, not-a-mobile or not-sent. */
  smsState: string;
}

export interface CallFilters {
  direction?: string;
  state?: string;
  outcome?: string;
  search?: string;
  mine?: boolean;
  page?: number;
}

function query(params: Record<string, string | number | boolean | undefined>): string {
  const q = new URLSearchParams();
  for (const [k, v] of Object.entries(params)) if (v !== undefined && v !== '' && v !== false) q.set(k, String(v));
  const s = q.toString();
  return s ? `?${s}` : '';
}

export const callsApi = {
  status: () => api<ContactCentreStatus>('/api/calls/status'),
  token: () => api<VoiceToken>('/api/calls/token'),
  live: () => api<LiveCalls>('/api/calls/live'),
  list: (f: CallFilters) => api<CallPage>(`/api/calls${query({ ...f })}`),
  pop: (id: string) => api<ScreenPop>(`/api/calls/${id}/pop`),
  agents: () => api<{ items: StaffOption[] }>('/api/calls/agents'),
  presence: (status: 'available' | 'away') =>
    api<{ status: string }>('/api/calls/presence', { method: 'POST', body: { status } }),
  dial: (phone: string, relatedType?: CallRelatedType, relatedId?: string) =>
    api<DialResult>('/api/calls/dial', { method: 'POST', body: { phone, relatedType, relatedId } }),
  outcome: (id: string, outcome: CallOutcome, notes: string) =>
    api<CallRow>(`/api/calls/${id}/outcome`, { method: 'POST', body: { outcome, notes } }),
  seen: (id: string) => api<void>(`/api/calls/${id}/seen`, { method: 'POST' }),
  hold: (id: string, hold: boolean) =>
    api<{ onHold: boolean; resume: string }>(`/api/calls/${id}/hold`, { method: 'POST', body: { hold } }),
  transfer: (id: string, target: { queue?: string; staffId?: string }) =>
    api<CallRow>(`/api/calls/${id}/transfer`, { method: 'POST', body: target }),
  toAi: (id: string) => api<CallRow>(`/api/calls/${id}/to-ai`, { method: 'POST' }),
  verify: (id: string, accountId: string, nameOnAccount: boolean, abnLast3: string) =>
    api<Verification>(`/api/calls/${id}/verify`, {
      method: 'POST',
      body: { accountId, nameOnAccount, abnLast3: abnLast3 || undefined },
    }),
  sendCode: (id: string, accountId: string) =>
    api<Verification>(`/api/calls/${id}/verify/send-code`, { method: 'POST', body: { accountId } }),
  checkCode: (id: string, accountId: string, code: string) =>
    api<Verification>(`/api/calls/${id}/verify/code`, { method: 'POST', body: { accountId, code } }),
  ticket: (id: string, body: { accountId?: string; module?: string; summary: string; sendSms: boolean }) =>
    api<TicketFromCall>(`/api/calls/${id}/ticket`, { method: 'POST', body }),
  callbacks: (state: 'open' | 'mine' | 'done' = 'open') =>
    api<{ items: CallbackRow[] }>(`/api/calls/callbacks?state=${state}`),
  callbackDone: (id: string) => api<void>(`/api/calls/callbacks/${id}/done`, { method: 'POST' }),
};

export function formatDuration(seconds: number | null): string {
  if (seconds === null || seconds === undefined) return '';
  const m = Math.floor(seconds / 60);
  const s = seconds % 60;
  return `${m}:${String(s).padStart(2, '0')}`;
}

/** The other party's number for a call. */
export function otherParty(c: CallRow): string {
  return c.direction === 'inbound' ? c.fromDisplay : c.toDisplay;
}
