// Types and calls for the Knowledge base (/api/knowledge).
import { api, P, can, type Me } from '../api';

export type KbKind =
  | 'guide'
  | 'faq'
  | 'troubleshooting'
  | 'video'
  | 'configuration'
  | 'integration'
  | 'release-notes'
  | 'known-issue'
  | 'internal-procedure'
  | 'sales'
  | 'ai-answer';

export type KbAudience = 'public' | 'customers' | 'staff';
export type KbStatus = 'draft' | 'in-review' | 'published' | 'archived';
export type KbIssueState = 'active' | 'resolved';

export const kbKindLabels: Record<KbKind, string> = {
  guide: 'Guide',
  faq: 'FAQ',
  troubleshooting: 'Troubleshooting',
  video: 'Video',
  configuration: 'Configuration',
  integration: 'Integration',
  'release-notes': 'Release notes',
  'known-issue': 'Known issue',
  'internal-procedure': 'Internal procedure',
  sales: 'Sales',
  'ai-answer': 'AI answer',
};

export const kbAudienceLabels: Record<KbAudience, string> = {
  public: 'Public',
  customers: 'Customers',
  staff: 'Staff only',
};

export const kbStatusLabels: Record<KbStatus, string> = {
  draft: 'Draft',
  'in-review': 'In review',
  published: 'Published',
  archived: 'Archived',
};

export const kbStatusTone: Record<KbStatus, string> = {
  draft: 'neutral',
  'in-review': 'warn',
  published: 'ok',
  archived: 'neutral',
};

export interface KbArticle {
  id: string;
  slug: string;
  title: string;
  kind: KbKind;
  audience: KbAudience;
  module: string | null;
  ownerId: string | null;
  ownerName: string | null;
  reviewDueUtc: string | null;
  status: KbStatus;
  currentVersion: number;
  publishedVersion: number | null;
  externalHelpUrl: string | null;
  tags: string[];
  /** The owner's choice. */
  usableByAi: boolean;
  /** What the AI support agent actually gets: allowed, published and not archived. */
  aiUsable: boolean;
  issueState: KbIssueState | null;
  isAiDraft: boolean;
  aiSourceTicketCount: number;
  reviewRequestedBy: string | null;
  summary: string | null;
  createdUtc: string;
  updatedUtc: string;
}

export interface KbVersion {
  version: number;
  title: string;
  body: string;
  summary: string | null;
  changeNote: string | null;
  authorId: string;
  authorName: string;
  createdUtc: string;
}

export interface KbVersionSummary {
  version: number;
  title: string;
  changeNote: string | null;
  authorName: string;
  createdUtc: string;
}

export interface KbApproval {
  version: number;
  requestedBy: string | null;
  approvedBy: string;
  decision: 'approved' | 'changes-requested';
  comment: string | null;
  utc: string;
}

export interface KbLinkedTicket {
  ticketId: string;
  number: string;
  subject: string;
  status: string;
}

export interface KbArticleDetail {
  article: KbArticle;
  current: KbVersion;
  published: KbVersion | null;
  versions: KbVersionSummary[];
  approvals: KbApproval[];
  tickets: KbLinkedTicket[];
  canEdit: boolean;
  canApprove: boolean;
  /** Why approval isn't available to this person, when it isn't. */
  approveNote: string | null;
}

export interface KbPage {
  items: KbArticle[];
  total: number;
  page: number;
  pageSize: number;
}

export interface KbOwner {
  id: string;
  name: string;
}

export interface KbArticleRequest {
  title: string;
  body: string;
  summary: string | null;
  changeNote: string | null;
  kind: KbKind;
  audience: KbAudience;
  module: string | null;
  ownerId: string | null;
  reviewDueUtc: string | null;
  externalHelpUrl: string | null;
  tags: string[];
  usableByAi: boolean;
  issueState: KbIssueState | null;
}

/** A ticket row from the support desk, as far as the draft picker needs it. */
export interface KbTicketChoice {
  id: string;
  number: string;
  subject: string;
  status: string;
  updatedUtc: string;
}

/** Statuses that count as resolved for an AI draft (same list as the server). */
export const resolvedTicketStatuses = ['solved', 'resolved', 'closed', 'customer-confirmation'];

/** What an Ask Kavanii import did, or would do (dryRun). */
export interface AskKavaniiImportResult {
  catalogueVersion: string | null;
  appVersion: string | null;
  reviewed: string | null;
  dryRun: boolean;
  publish: boolean;
  total: number;
  created: number;
  updated: number;
  unchanged: number;
  keptEdits: number;
  skippedArchived: number;
  archived: number;
  keptEditTitles: string[];
}

export const maxBody = 50000;
export const minDraftTickets = 2;
export const maxDraftTickets = 20;

/** Support, Admin and Platform Owner write articles. */
export function canEditKnowledge(me: Me): boolean {
  return can(me, P.knowledgeEdit);
}

export const knowledgeApi = {
  list: (params: URLSearchParams) => api<KbPage>(`/api/knowledge?${params}`),
  get: (id: string) => api<KbArticleDetail>(`/api/knowledge/${id}`),
  version: (id: string, version: number) => api<KbVersion>(`/api/knowledge/${id}/versions/${version}`),
  owners: () => api<{ items: KbOwner[] }>('/api/knowledge/owners'),
  create: (body: KbArticleRequest) => api<KbArticleDetail>('/api/knowledge', { method: 'POST', body }),
  edit: (id: string, body: KbArticleRequest) => api<KbArticleDetail>(`/api/knowledge/${id}`, { method: 'PUT', body }),
  submit: (id: string) => api<KbArticleDetail>(`/api/knowledge/${id}/submit`, { method: 'POST' }),
  approve: (id: string, comment: string) =>
    api<KbArticleDetail>(`/api/knowledge/${id}/approve`, { method: 'POST', body: { comment } }),
  requestChanges: (id: string, comment: string) =>
    api<KbArticleDetail>(`/api/knowledge/${id}/request-changes`, { method: 'POST', body: { comment } }),
  archive: (id: string) => api<KbArticleDetail>(`/api/knowledge/${id}/archive`, { method: 'POST' }),
  issueState: (id: string, state: KbIssueState) =>
    api<KbArticleDetail>(`/api/knowledge/${id}/issue-state`, { method: 'POST', body: { state } }),
  unlinkTicket: (id: string, ticketId: string) =>
    api<KbArticleDetail>(`/api/knowledge/${id}/tickets/${ticketId}`, { method: 'DELETE' }),
  askKavaniiPreview: () => api<AskKavaniiImportResult>('/api/knowledge/import/ask-kavanii'),
  askKavaniiImport: (publish: boolean, catalogue: unknown | null, dryRun: boolean) =>
    api<AskKavaniiImportResult>(`/api/knowledge/import/ask-kavanii${dryRun ? '?dryRun=true' : ''}`, {
      method: 'POST',
      body: { publish, catalogue },
    }),
  draftFromTickets: (ticketIds: string[]) =>
    api<KbArticleDetail>('/api/knowledge/drafts/from-tickets', { method: 'POST', body: { ticketIds } }),
  searchTickets: (search: string) => {
    const params = new URLSearchParams({ status: 'all', pageSize: '50', page: '1' });
    if (search) params.set('search', search);
    return api<{ items: KbTicketChoice[] }>(`/api/support/tickets?${params}`);
  },
};
