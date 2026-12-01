// Types and calls for the technical workspace (/api/technical). Sanitised tickets only: no requester, practice name or
// contact details, just the organisation number.
import { api } from '../api';
import type { DeskStatus, Severity, Sla, WorkItem } from './supportApi';

export type TechnicalViewKey =
  | 'mine'
  | 'unassigned'
  | 'critical'
  | 'overdue'
  | 'investigate'
  | 'pending-customer'
  | 'defects'
  | 'features'
  | 'release'
  | 'recent';

export interface TechnicalView {
  key: TechnicalViewKey;
  label: string;
  count: number;
}

export interface TechnicalRow {
  id: string;
  number: string;
  subject: string;
  severity: Severity;
  status: DeskStatus;
  module: string | null;
  orgNumber: string | null;
  assigneeName: string | null;
  sla: Sla;
  updatedUtc: string;
}

export interface TechnicalDiagnostics {
  module: string | null;
  appVersion: string | null;
  environment: string;
  browser: string | null;
  route: string | null;
  productName: string | null;
  source: string;
}

export interface TechnicalMessage {
  id: number;
  visibility: 'public' | 'internal';
  from: 'customer' | 'support' | 'system';
  author: string;
  text: string;
  createdUtc: string;
  attachments: number;
}

export interface TechnicalLink {
  id: string;
  kind: 'related' | 'duplicate';
  ticketId: string;
  number: string;
  subject: string;
  status: DeskStatus;
}

export interface TechnicalRecord {
  reproductionSteps: string | null;
  investigationNotes: string | null;
  rootCause: string | null;
  permanentFix: string | null;
  release: string | null;
  updatedBy: string | null;
  updatedUtc: string | null;
}

export interface TechnicalDetail {
  id: string;
  number: string;
  subject: string;
  severity: Severity;
  status: DeskStatus;
  priority: string;
  classification: string | null;
  deskCategory: string | null;
  deskCategoryName: string | null;
  tags: string[];
  orgNumber: string | null;
  assigneeName: string | null;
  ownerIsSupport: boolean;
  assignedTeam: string | null;
  createdUtc: string;
  updatedUtc: string;
  resolvedUtc: string | null;
  sla: Sla;
  diagnostics: TechnicalDiagnostics;
  messages: TechnicalMessage[];
  links: TechnicalLink[];
  workItems: WorkItem[];
  record: TechnicalRecord;
  resolution: string | null;
  isActive: boolean;
}

export interface TechnicalRecordInput {
  reproductionSteps: string;
  investigationNotes: string;
  rootCause: string;
  permanentFix: string;
  release: string;
}

export interface WorkItemInput {
  ref: string;
  title: string;
  url: string;
  status: string;
  release: string;
}

/** Statuses technical staff set themselves (Pending customer goes through Support). */
export type TechnicalStatus = 'in-progress' | 'pending-technical' | 'pending-third-party';

export const technicalApi = {
  views: () => api<{ items: TechnicalView[] }>('/api/technical/views'),
  tickets: (view: TechnicalViewKey, search: string) =>
    api<{ view: string; items: TechnicalRow[] }>(
      `/api/technical/tickets?view=${encodeURIComponent(view)}${search ? `&search=${encodeURIComponent(search)}` : ''}`,
    ),
  ticket: (id: string) => api<TechnicalDetail>(`/api/technical/tickets/${id}`),
  saveRecord: (id: string, record: TechnicalRecordInput) =>
    api<TechnicalDetail>(`/api/technical/tickets/${id}/record`, { method: 'PUT', body: record }),
  setStatus: (id: string, status: TechnicalStatus) =>
    api<TechnicalDetail>(`/api/technical/tickets/${id}/status`, { method: 'POST', body: { status } }),
  requestInfo: (id: string, question: string) =>
    api<TechnicalDetail>(`/api/technical/tickets/${id}/request-info`, { method: 'POST', body: { question } }),
  resolve: (id: string, resolution: string) =>
    api<TechnicalDetail>(`/api/technical/tickets/${id}/resolve`, {
      method: 'POST',
      body: { resolution: resolution || null },
    }),
  addWorkItem: (id: string, item: WorkItemInput) =>
    api<TechnicalDetail>(`/api/technical/tickets/${id}/work-items`, { method: 'POST', body: item }),
  addLink: (id: string, ticket: string) =>
    api<TechnicalDetail>(`/api/technical/tickets/${id}/links`, { method: 'POST', body: { ticket } }),
};
