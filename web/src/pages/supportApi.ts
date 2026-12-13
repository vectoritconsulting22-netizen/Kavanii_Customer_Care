// Types and labels for the phase 2 service desk (statuses, severity, SLA, assignment, triage, links, work items, CSAT).
// Kept here rather than in api.ts so the support desk owns them.
import { api, type Role, type TicketDetail, type TicketRow, type TicketSource } from '../api';

export type DeskStatus =
  | 'new'
  | 'assigned'
  | 'acknowledged'
  | 'in-progress'
  | 'pending-customer'
  | 'pending-technical'
  | 'pending-third-party'
  | 'resolved'
  | 'customer-confirmation'
  | 'closed'
  | 'reopened'
  | 'escalated'
  | 'duplicate'
  | 'junk';

/** Older rows may still show these until the upgrade has run. */
export type AnyTicketStatus = DeskStatus | 'open' | 'pending' | 'solved';

export const deskStatuses: DeskStatus[] = [
  'new',
  'assigned',
  'acknowledged',
  'in-progress',
  'pending-customer',
  'pending-technical',
  'pending-third-party',
  'resolved',
  'customer-confirmation',
  'closed',
  'reopened',
  'escalated',
  'duplicate',
  'junk',
];

export const deskStatusLabels: Record<AnyTicketStatus, string> = {
  new: 'New',
  assigned: 'Assigned',
  acknowledged: 'Acknowledged',
  'in-progress': 'In progress',
  'pending-customer': 'Pending customer',
  'pending-technical': 'Pending technical team',
  'pending-third-party': 'Pending third party',
  resolved: 'Resolved',
  'customer-confirmation': 'Customer confirmation',
  closed: 'Closed',
  reopened: 'Reopened',
  escalated: 'Escalated',
  duplicate: 'Duplicate',
  junk: 'Junk',
  open: 'Open',
  pending: 'Waiting on customer',
  solved: 'Solved',
};

export const deskStatusTone: Record<AnyTicketStatus, 'ok' | 'warn' | 'bad' | 'neutral'> = {
  new: 'warn',
  assigned: 'warn',
  acknowledged: 'warn',
  'in-progress': 'warn',
  'pending-customer': 'neutral',
  'pending-technical': 'neutral',
  'pending-third-party': 'neutral',
  resolved: 'ok',
  'customer-confirmation': 'ok',
  closed: 'neutral',
  reopened: 'bad',
  escalated: 'bad',
  duplicate: 'neutral',
  junk: 'neutral',
  open: 'warn',
  pending: 'neutral',
  solved: 'ok',
};

export function statusLabel(status: string): string {
  return deskStatusLabels[status as AnyTicketStatus] ?? status;
}

export function statusTone(status: string): 'ok' | 'warn' | 'bad' | 'neutral' {
  return deskStatusTone[status as AnyTicketStatus] ?? 'neutral';
}

export function isClosedStatus(status: string): boolean {
  return status === 'closed' || status === 'duplicate' || status === 'junk';
}

export function isFinishedStatus(status: string): boolean {
  return ['resolved', 'customer-confirmation', 'closed', 'duplicate', 'junk', 'solved'].includes(status);
}

/** What Kavanii shows the customer for each desk status (contract 6 knows only these four). */
export const kavaniiStatusLabels: Record<string, string> = {
  open: 'Open',
  pending: 'Waiting on the customer',
  solved: 'Solved',
  closed: 'Closed',
};

export type Severity = 's1' | 's2' | 's3' | 's4';
export const severities: Severity[] = ['s1', 's2', 's3', 's4'];
export const severityLabels: Record<Severity, string> = {
  s1: 'S1 Critical',
  s2: 'S2 Major',
  s3: 'S3 Moderate',
  s4: 'S4 Minor',
};

export type Environment = 'production' | 'staging' | 'training';
export const environmentLabels: Record<Environment, string> = {
  production: 'Production',
  staging: 'Staging',
  training: 'Training',
};

export type SlaState = 'none' | 'running' | 'due-soon' | 'overdue' | 'paused' | 'met' | 'breached';

export interface Sla {
  policy: string | null;
  responseDueUtc: string | null;
  resolveDueUtc: string | null;
  firstResponseUtc: string | null;
  pausedUtc: string | null;
  pausedMinutes: number;
  responseMinutesLeft: number | null;
  resolveMinutesLeft: number | null;
  responseState: SlaState;
  resolveState: SlaState;
  state: SlaState;
  nextDueUtc: string | null;
  minutesLeft: number | null;
}

/** Who set the priority, how sure the AI was and why. The AI sets it once, when the ticket arrives; then it's the agent's. */
export interface PriorityInfo {
  source: 'ai' | 'rules' | 'agent' | null;
  confidence: number | null;
  reasons: string[];
  /** The AI wasn't sure: an agent is to set the priority. */
  checkNeeded: boolean;
  setUtc: string | null;
}

export const prioritySourceLabels: Record<'ai' | 'rules' | 'agent', string> = {
  ai: 'Set by AI',
  rules: 'Set by rules',
  agent: 'Set by agent',
};

export interface DeskRow extends Omit<TicketRow, 'status'> {
  status: DeskStatus;
  severity: Severity;
  deskCategory: string | null;
  assignedTeam: string | null;
  sla: Sla;
  priorityInfo: PriorityInfo | null;
  /** For the signed-in agent: never opened (new), the customer wrote since (reply), or marked unread. */
  unread: UnreadKind | null;
  lastCustomerUtc: string | null;
}

export type UnreadKind = 'new' | 'reply' | 'unread';

/** The Command Centre's cards: fixed views, as the pills were. */
export interface CardCounts {
  all: number;
  new: number;
  mine: number;
  unassigned: number;
  priorityCheck: number;
  overdue: number;
  dueSoon: number;
  pendingCustomer: number;
  escalated: number;
}

/** One channel's numbers for the list's current filters: every matching ticket, not just a page. */
export interface ChannelSummary {
  source: TicketSource;
  total: number;
  new: number;
  replies: number;
  unread: number;
  unassigned: number;
  overdue: number;
  dueSoon: number;
  latestUtc: string | null;
}

export interface TicketSummary {
  cards: CardCounts;
  total: number;
  channels: ChannelSummary[];
  lastEventId: number;
}

export type TicketSort = 'activity' | 'sla' | 'priority' | 'created';

/** One agent's notification choices, kept on the server (D4). */
export interface NotificationPrefs {
  sound: boolean;
  desktop: boolean;
  /** Only these channels pop up; null means every channel. */
  channels: TicketSource[] | null;
  assigned: boolean;
  unassigned: boolean;
  slaWarnings: boolean;
  escalations: boolean;
  replies: boolean;
  sort: TicketSort;
}

export interface DeskSettings {
  notifications: NotificationPrefs;
  readAllBeforeUtc: string;
  /** Can act on tickets: only they get pop-ups (D2). */
  canAct: boolean;
}

export interface DeskPage {
  page: number;
  pageSize: number;
  total: number;
  items: DeskRow[];
}

export interface TicketRef {
  id: string;
  number: string;
  subject: string;
  status: DeskStatus;
}

export interface TicketLink {
  id: string;
  kind: 'related' | 'duplicate';
  direction: 'to' | 'from';
  ticket: TicketRef;
  createdBy: string | null;
  createdUtc: string;
}

export interface WorkItem {
  id: string;
  ref: string;
  title: string | null;
  url: string | null;
  status: string | null;
  release: string | null;
  updatedUtc: string;
}

export interface TriageSuggestion {
  category: string;
  categoryName: string;
  severity: Severity;
  priority: TicketRow['priority'];
  confidence: number;
  reasons: string[];
  assigneeId: string | null;
  assigneeName: string | null;
  team: string | null;
}

export interface DeskDetail extends Omit<TicketDetail, 'status'> {
  status: DeskStatus;
  severity: Severity;
  deskCategory: string | null;
  deskCategoryName: string | null;
  environment: Environment;
  assignedTeam: string | null;
  sla: Sla;
  resolvedUtc: string | null;
  reopenedCount: number;
  kavaniiStatus: 'open' | 'pending' | 'solved' | 'closed';
  duplicateOf: TicketRef | null;
  links: TicketLink[];
  workItems: WorkItem[];
  csatScore: number | null;
  csatComment: string | null;
  csatUtc: string | null;
  canBeRated: boolean;
  suggestion: TriageSuggestion | null;
  priorityInfo: PriorityInfo | null;
}

export interface AssignmentDecision {
  id: number;
  kind: 'auto' | 'leave' | 'escalation' | 'manual';
  ruleId: string | null;
  ruleName: string | null;
  chosenStaffId: string | null;
  chosenName: string | null;
  team: string | null;
  reason: string;
  candidates: string | null;
  createdUtc: string;
}

export type AssignmentAction = 'team' | 'person' | 'previous-owner';
export type AssignmentMethod = 'round-robin' | 'skill-workload' | 'ownership' | 'lead-on-duty';

export const assignmentActionLabels: Record<AssignmentAction, string> = {
  team: 'Team or skill group',
  person: 'A named person',
  'previous-owner': 'Previous owner',
};

export const assignmentMethodLabels: Record<AssignmentMethod, string> = {
  'round-robin': 'Round robin',
  'skill-workload': 'Skill and workload',
  ownership: 'Ownership (previous owner first)',
  'lead-on-duty': 'Team lead on duty',
};

export interface AssignmentRule {
  id: string;
  order: number;
  name: string;
  severity: Severity | null;
  category: string | null;
  module: string | null;
  planCode: string | null;
  source: string | null;
  action: AssignmentAction;
  team: string | null;
  skill: string | null;
  staffId: string | null;
  staffName: string | null;
  method: AssignmentMethod;
  isActive: boolean;
  updatedUtc: string;
}

export interface TeamMember {
  staffId: string;
  name: string;
  role: Role;
  team: string | null;
  isTeamLead: boolean;
  maxOpenTickets: number | null;
  onLeaveUntilUtc: string | null;
  onLeave: boolean;
  skills: string[];
  openTickets: number;
}

export interface SlaPolicy {
  id: string;
  severity: Severity;
  planCode: string | null;
  respondMinutes: number;
  resolveMinutes: number;
  businessHoursOnly: boolean;
  updatedUtc: string;
}

export interface DeskCategory {
  id: string;
  key: string;
  name: string;
  keywords: string | null;
  order: number;
  isActive: boolean;
}

/** "45 min", "3 h 10 min", "2 d 4 h"; negative is overdue. */
export function formatLeft(minutes: number): string {
  const m = Math.abs(minutes);
  let text: string;
  if (m < 60) text = `${m} min`;
  else if (m < 60 * 24) text = `${Math.floor(m / 60)} h${m % 60 ? ` ${m % 60} min` : ''}`;
  else text = `${Math.floor(m / 1440)} d${Math.floor((m % 1440) / 60) ? ` ${Math.floor((m % 1440) / 60)} h` : ''}`;
  return minutes < 0 ? `${text} overdue` : `${text} left`;
}

/** The colour of an SLA clock: amber under 30 minutes, red when overdue. */
export function slaTone(state: SlaState): 'ok' | 'warn' | 'bad' | 'neutral' {
  switch (state) {
    case 'overdue':
    case 'breached':
      return 'bad';
    case 'due-soon':
      return 'warn';
    case 'met':
      return 'ok';
    default:
      return 'neutral';
  }
}

export const slaStateLabels: Record<SlaState, string> = {
  none: 'No target',
  running: 'On track',
  'due-soon': 'Due soon',
  overdue: 'Overdue',
  paused: 'Paused',
  met: 'Met',
  breached: 'Missed',
};

/** Marks a ticket read for the signed-in agent once it has been shown to them. Never changes the ticket itself. */
export function markRead(ticketId: string): Promise<void> {
  return api<unknown>(`/api/support/tickets/${ticketId}/read`, { method: 'POST' }).then(
    () => undefined,
    () => undefined, // Offline or view-only: it stays unread, nothing else is affected.
  );
}

/** Marks a ticket unread again for the signed-in agent. */
export function markUnread(ticketId: string): Promise<unknown> {
  return api<unknown>(`/api/support/tickets/${ticketId}/unread`, { method: 'POST' });
}

/** Moves a ticket to Junk: it leaves the queues and nothing is sent to the sender. */
export function markJunk(ticketId: string): Promise<DeskDetail> {
  return api<DeskDetail>(`/api/support/tickets/${ticketId}/junk`, { method: 'POST' });
}

/** Takes a ticket out of Junk, back to New (or Assigned when it has an owner). */
export function notJunk(ticketId: string): Promise<DeskDetail> {
  return api<DeskDetail>(`/api/support/tickets/${ticketId}/not-junk`, { method: 'POST' });
}

/** Deletes a junk ticket for good (support.tickets:delete, Platform owner by default). */
export function deleteJunkTicket(ticketId: string): Promise<unknown> {
  return api<unknown>(`/api/support/tickets/${ticketId}`, { method: 'DELETE' });
}

export interface JunkDeleteResult {
  deleted: number;
  kept: number;
  left: number;
}

/** Deletes junk tickets for good, up to 200 a time; tickets tied to a chat or technical case are kept. */
export function deleteAllJunk(): Promise<JunkDeleteResult> {
  return api<JunkDeleteResult>('/api/support/tickets/junk/delete-all', { method: 'POST' });
}
