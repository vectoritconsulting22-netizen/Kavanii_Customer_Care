// Types and calls for the SEO agent (advise-only), under /api/marketing/seo.
import { api } from '../api';

const base = '/api/marketing/seo';

export type Severity = 'high' | 'medium' | 'low';
export type FindingStatus = 'open' | 'dismissed' | 'resolved';
export type RecommendationStatus = 'to-review' | 'approved' | 'exported' | 'rejected';
export type RecommendationField = 'title' | 'meta-description' | 'h1' | 'canonical';
export type SuggestionStatus = 'suggested' | 'approved' | 'rejected';
export type BacklinkStatus = 'idea' | 'pursuing' | 'live' | 'lost' | 'skipped';
export type SeoMode = 'manual' | 'auto';
export type SeoFrequency = 'daily' | 'weekly';
export type DraftPolicy = 'draft-only' | 'auto-approve-gaps';

export interface SeoSettings {
  paused: boolean;
  mode: SeoMode;
  frequency: SeoFrequency;
  draftPolicy: DraftPolicy;
  brandInfo: string | null;
  lastAutoRunUtc: string | null;
  lastAutoRunSummary: string | null;
  updatedBy: string | null;
  updatedUtc: string | null;
}

export interface SeoSiteSummary {
  id: string;
  name: string;
  baseUrl: string;
  host: string;
  lastAuditUtc: string | null;
  open: { high: number; medium: number; low: number };
}

export interface SeoAlert {
  id: string;
  kind: 'high-finding' | 'broken-link' | 'lost-backlink';
  siteId: string | null;
  message: string;
  url: string | null;
  isSample: boolean;
  createdUtc: string;
}

export interface SeoOverview {
  settings: SeoSettings;
  sampleMode: boolean;
  aiConfigured: boolean;
  searchConsoleConnected: boolean;
  canManage: boolean;
  sites: SeoSiteSummary[];
  alerts: SeoAlert[];
  counts: {
    findingsOpen: number;
    highOpen: number;
    toReview: number;
    approved: number;
    backlinksLive: number;
    backlinksLost: number;
  };
  organicAttribution: { available: boolean; reason: string };
}

export interface SeoRun {
  id: string;
  siteId: string;
  status: 'running' | 'done' | 'failed';
  trigger: 'staff' | 'auto';
  startedBy: string;
  isSample: boolean;
  pagesCrawled: number;
  findingsOpen: number;
  newFindings: number;
  error: string | null;
  startedUtc: string;
  finishedUtc: string | null;
}

export interface SeoFinding {
  id: string;
  siteId: string;
  check: string;
  severity: Severity;
  pageUrl: string;
  message: string;
  /** What the problem costs the site. */
  impact: string | null;
  /** How to fix it. */
  fix: string | null;
  status: FindingStatus;
  dismissNote: string | null;
  dismissedBy: string | null;
  dismissedUtc: string | null;
  isSample: boolean;
  firstSeenUtc: string;
  lastSeenUtc: string;
}

export interface SeoRecommendation {
  id: string;
  field: RecommendationField;
  current: string | null;
  proposed: string;
  reason: string | null;
  status: RecommendationStatus;
  isSample: boolean;
  autoApproved: boolean;
  edited: boolean;
  createdBy: string;
  decidedBy: string | null;
  decidedUtc: string | null;
  exportedUtc: string | null;
  createdUtc: string;
  maxLength: number;
}

export interface SeoRecommendationGroup {
  siteId: string;
  siteName: string | null;
  pageUrl: string;
  isSample: boolean;
  items: SeoRecommendation[];
}

export interface SeoDraftResult {
  aiConfigured: boolean;
  created: number;
  autoApproved: number;
  skipped: { pageUrl: string; field: RecommendationField; reason: string }[];
  message: string | null;
}

export interface SeoExportResult {
  count: number;
  items: { url: string; field: RecommendationField; current: string | null; proposed: string }[];
  csv: string | null;
  fileName: string;
}

export interface SeoKeywordIdea {
  id: string;
  keyword: string;
  source: 'search-console' | 'brand';
  reason: string | null;
  status: SuggestionStatus;
  decidedBy: string | null;
  decidedUtc: string | null;
  createdUtc: string;
}

export interface SeoBacklink {
  id: string;
  siteId: string;
  kind: string;
  title: string;
  guidance: string | null;
  domain: string | null;
  pageUrl: string | null;
  status: BacklinkStatus;
  rel: string | null;
  anchorText: string | null;
  linkTarget: string | null;
  paid: boolean;
  notes: string | null;
  lastCheckResult: string | null;
  firstSeenUtc: string | null;
  lastCheckedUtc: string | null;
  createdUtc: string;
  updatedUtc: string;
  paidNotSponsored: boolean;
}

export interface SeoCycleResult {
  sitesAudited: number;
  newFindings: number;
  drafted: number;
  autoApproved: number;
  backlinksChecked: number;
  backlinksLost: number;
  note: string | null;
}

function query(values: Record<string, string | undefined | null>): string {
  const search = new URLSearchParams();
  for (const [k, v] of Object.entries(values)) if (v) search.set(k, v);
  const s = search.toString();
  return s ? `?${s}` : '';
}

// ---------- Overview, settings and alerts ----------

export const getSeoOverview = () => api<SeoOverview>(`${base}/overview`);

export const updateSeoSettings = (
  input: Partial<Pick<SeoSettings, 'paused' | 'mode' | 'frequency' | 'draftPolicy'>> & { brandInfo?: string },
) => api<SeoSettings>(`${base}/settings`, { method: 'PUT', body: input });

export const runSeoNow = () => api<SeoCycleResult>(`${base}/run-now`, { method: 'POST', body: {} });

export const readSeoAlert = (id: string) => api<void>(`${base}/alerts/${id}/read`, { method: 'POST' });

export const readAllSeoAlerts = () => api<void>(`${base}/alerts/read-all`, { method: 'POST' });

// ---------- Sites ----------

export const addSeoSite = (name: string, url: string) =>
  api<SeoSiteSummary>(`${base}/sites`, { method: 'POST', body: { name, url } });

export const removeSeoSite = (id: string) => api<void>(`${base}/sites/${id}`, { method: 'DELETE' });

// ---------- Audits and findings ----------

export const runSeoAudit = (siteId: string) => api<SeoRun>(`${base}/audit`, { method: 'POST', body: { siteId } });

export const getSeoRuns = (siteId?: string) => api<{ items: SeoRun[] }>(`${base}/runs${query({ siteId })}`);

export const getSeoFindings = (q: { siteId?: string; status?: FindingStatus }) =>
  api<{ status: FindingStatus; counts: Record<Severity, number>; items: SeoFinding[] }>(`${base}/findings${query(q)}`);

export const dismissSeoFinding = (id: string, note: string) =>
  api<SeoFinding>(`${base}/findings/${id}/dismiss`, { method: 'POST', body: { note } });

export const reopenSeoFinding = (id: string) => api<SeoFinding>(`${base}/findings/${id}/reopen`, { method: 'POST' });

// ---------- Recommendations ----------

export const getSeoRecommendations = (q: { siteId?: string; status?: RecommendationStatus }) =>
  api<{ status: RecommendationStatus; counts: Record<RecommendationStatus, number>; groups: SeoRecommendationGroup[] }>(
    `${base}/recommendations${query(q)}`,
  );

export const draftSeoRecommendations = (siteId?: string) =>
  api<SeoDraftResult>(`${base}/recommendations/draft`, { method: 'POST', body: { siteId: siteId || null } });

export const editSeoRecommendation = (id: string, proposed: string) =>
  api<SeoRecommendation>(`${base}/recommendations/${id}`, { method: 'PUT', body: { proposed } });

export const decideSeoRecommendation = (id: string, decision: 'approve' | 'reject') =>
  api<SeoRecommendation>(`${base}/recommendations/${id}/${decision}`, { method: 'POST' });

export const exportSeoRecommendations = (siteId?: string) =>
  api<SeoExportResult>(`${base}/recommendations/export`, { method: 'POST', body: { siteId: siteId || null } });

// ---------- Keyword ideas ----------

export const getSeoKeywordIdeas = (status: SuggestionStatus) =>
  api<{ status: SuggestionStatus; counts: Record<SuggestionStatus, number>; items: SeoKeywordIdea[] }>(
    `${base}/keyword-suggestions${query({ status })}`,
  );

export const suggestSeoKeywords = () =>
  api<{ created: number; notes: string[] }>(`${base}/keyword-suggestions/suggest`, { method: 'POST', body: {} });

export const decideSeoKeyword = (id: string, decision: 'approve' | 'reject') =>
  api<SeoKeywordIdea>(`${base}/keyword-suggestions/${id}/${decision}`, { method: 'POST' });

// ---------- Backlinks ----------

export const getSeoBacklinks = (q: { siteId?: string; status?: BacklinkStatus }) =>
  api<{ status: BacklinkStatus; counts: Record<BacklinkStatus, number>; items: SeoBacklink[] }>(
    `${base}/backlinks${query(q)}`,
  );

export const suggestSeoBacklinks = (siteId: string) =>
  api<{ added: number }>(`${base}/backlinks/suggest`, { method: 'POST', body: { siteId } });

export const importSeoBacklinks = (siteId: string, text: string) =>
  api<{ added: number; duplicates: number; invalid: number }>(`${base}/backlinks/import`, {
    method: 'POST',
    body: { siteId, text },
  });

export const updateSeoBacklink = (
  id: string,
  input: { status?: BacklinkStatus; pageUrl?: string; notes?: string; paid?: boolean },
) => api<SeoBacklink>(`${base}/backlinks/${id}`, { method: 'PUT', body: input });

export interface SeoBacklinkCheck {
  result: { checked: boolean; found: boolean; message: string; paidNotSponsored: boolean };
  backlink: SeoBacklink;
}

export const checkSeoBacklink = (id: string) =>
  api<SeoBacklinkCheck>(`${base}/backlinks/${id}/check`, { method: 'POST' });

export const seoOutreachDraft = (id: string) =>
  api<{ draft: string; sent: false; note: string }>(`${base}/backlinks/${id}/outreach`, { method: 'POST' });

// ---------- Labels ----------

export const fieldLabels: Record<RecommendationField, string> = {
  title: 'Page title',
  'meta-description': 'Meta description',
  h1: 'Main heading (H1)',
  canonical: 'Canonical link',
};

export const severityLabels: Record<Severity, string> = { high: 'High', medium: 'Medium', low: 'Low' };

export const backlinkStatusLabels: Record<BacklinkStatus, string> = {
  idea: 'Ideas',
  pursuing: 'Pursuing',
  live: 'Live',
  lost: 'Lost',
  skipped: 'Skipped',
};
