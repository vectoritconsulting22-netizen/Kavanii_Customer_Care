// Types and calls for the Command centre: recommendations, automation controls and jobs, usage and cost.
import { api } from '../api';

const base = '/api/marketing';

// ---------- Recommendations ----------

export type RecommendationStatus = 'open' | 'approved' | 'scheduled' | 'done' | 'rejected' | 'resolved';
export type RecommendationImpact = 'high' | 'medium' | 'low';
export type RecommendationAction = 'approve' | 'reject' | 'schedule' | 'done' | 'reopen' | 'do';

export interface Recommendation {
  id: string;
  source: string;
  sourceKey: string;
  area: string;
  action: string;
  reason: string;
  evidence: string | null;
  impact: RecommendationImpact;
  cost: string;
  priority: number;
  automationEligible: boolean;
  requiresApproval: boolean;
  link: string | null;
  status: RecommendationStatus;
  scheduledForUtc: string | null;
  outcome: string | null;
  decidedBy: string | null;
  decidedUtc: string | null;
  createdUtc: string;
  updatedUtc: string;
  lastSeenUtc: string;
}

export interface CommandList {
  items: Recommendation[];
  byArea: { area: string; count: number }[];
  high: number;
  refreshedUtc: string;
  canManage: boolean;
}

export const areaLabels: Record<string, string> = {
  seo: 'SEO',
  content: 'Content',
  sales: 'Sales',
  trials: 'Trials',
  growth: 'Growth',
  operations: 'Operations',
  ads: 'Paid ads',
};

export const recommendationStatusLabels: Record<RecommendationStatus, string> = {
  open: 'Open',
  approved: 'Approved',
  scheduled: 'Scheduled',
  done: 'Done',
  rejected: 'Rejected',
  resolved: 'No longer applies',
};

export const sourceLabels: Record<string, string> = {
  'seo-finding': 'SEO audit',
  'seo-fix': 'SEO fix to review',
  'content-review': 'Content to review',
  'follow-up': 'Follow-up due',
  'trial-risk': 'Trial at risk',
  'pace-alert': 'Growth pace',
  'job-failure': 'Failed job',
  'search-opportunity': 'Search Console',
  'content-refresh': 'Content decay',
  'usage-cap': 'Usage and cost',
  'social-post': 'Social post',
  'social-comment': 'Social comments',
  'gbp-review': 'Google review',
  'gbp-post': 'Business Profile update',
  'ai-crawler': 'AI crawler access',
  'llms-txt': 'llms.txt',
  'ai-answers': 'AI answers',
  'ad-change': 'Google Ads',
  'ab-winner': 'A/B test',
  'budget-shift': 'Strategy planner',
  'rank-drop': 'Rank tracking',
  'competitor-gap': 'Competitor keywords',
  'backlink-outreach': 'Backlink outreach',
  'review-alert': 'Review alerts',
};

export const getCommand = (status: string, area: string) =>
  api<CommandList>(`${base}/command?${new URLSearchParams({ status, ...(area ? { area } : {}) }).toString()}`);
export const refreshCommand = () =>
  api<{ added: number; resolved: number }>(`${base}/command/refresh`, { method: 'POST' });
export const decideRecommendation = (
  id: string,
  action: RecommendationAction,
  extra: { scheduledFor?: string; note?: string } = {},
) => api<Recommendation>(`${base}/command/${id}/decide`, { method: 'POST', body: { action, ...extra } });

// ---------- Automation ----------

export type AutomationMode = 'advisory' | 'approval' | 'autopilot';

export interface JobRun {
  id: string;
  job: string;
  trigger: string;
  startedBy: string | null;
  attempt: number;
  status: 'running' | 'ok' | 'failed';
  summary: string | null;
  error: string | null;
  alertSent: boolean;
  startedUtc: string;
  finishedUtc: string | null;
}

export interface AutomationView {
  settings: {
    stopPublishing: boolean;
    stopOutbound: boolean;
    stopAds: boolean;
    stopReason: string | null;
    stoppedBy: string | null;
    stoppedUtc: string | null;
    alertEmail: string | null;
    updatedBy: string | null;
    updatedUtc: string | null;
  };
  activities: { key: string; label: string; mode: AutomationMode; explain: string }[];
  jobs: {
    job: string;
    label: string;
    lastRun: JobRun | null;
    lastSuccessUtc: string | null;
    failing: boolean;
    failuresLast30Days: number;
    runs: JobRun[];
  }[];
  adsNote: string;
  canManage: boolean;
}

export interface AutomationChange {
  stopPublishing?: boolean;
  stopOutbound?: boolean;
  stopAds?: boolean;
  stopReason?: string | null;
  websitePublishingMode?: AutomationMode;
  emailSequencesMode?: AutomationMode;
  seoAgentMode?: AutomationMode;
  aiSalesCallsMode?: AutomationMode;
  backlinkOutreachMode?: AutomationMode;
  socialPublishingMode?: AutomationMode;
  adsMode?: AutomationMode;
  alertEmail?: string;
}

export const modeLabels: Record<AutomationMode, string> = {
  advisory: 'Advisory (suggest only)',
  approval: 'Approval (runs after a person approves)',
  autopilot: 'Autopilot (runs on its own within the rules)',
};

/** The request field for each activity's mode. */
export const modeField: Record<string, keyof AutomationChange> = {
  'website-publishing': 'websitePublishingMode',
  'email-sequences': 'emailSequencesMode',
  'seo-agent': 'seoAgentMode',
  'ai-sales-calls': 'aiSalesCallsMode',
  'backlink-outreach': 'backlinkOutreachMode',
  'social-publishing': 'socialPublishingMode',
  ads: 'adsMode',
};

export const getAutomation = () => api<AutomationView>(`${base}/automation`);
export const updateAutomation = (change: AutomationChange) =>
  api<AutomationView>(`${base}/automation`, { method: 'PUT', body: change });
export const runJobNow = (job: string) =>
  api<JobRun>(`${base}/automation/jobs/${encodeURIComponent(job)}/run`, { method: 'POST' });

// ---------- Usage and cost ----------

export interface UsageLine {
  category: 'ai' | 'images' | 'sms' | 'email';
  label: string;
  units: string;
  quantity: number;
  quantity2: number | null;
  cost: number | null;
  cap: number | null;
  capPercent: number | null;
  priced: boolean;
  basis: string;
}

export interface UsageSettings {
  aiInputPerMillion: number | null;
  aiOutputPerMillion: number | null;
  imagePrice: number | null;
  smsPerSegment: number | null;
  emailPerThousand: number | null;
  aiCap: number | null;
  imagesCap: number | null;
  smsCap: number | null;
  emailCap: number | null;
  alertPercent: number;
}

export interface UsageView {
  monthStartUtc: string;
  lines: UsageLine[];
  total: number | null;
  unpriced: string[];
  settings: UsageSettings & { updatedBy: string | null; updatedUtc: string | null };
  aiTokenBudget: number | null;
  canManage: boolean;
  note: string;
}

export const getUsage = () => api<UsageView>(`${base}/usage`);
export const updateUsage = (s: UsageSettings) => api<void>(`${base}/usage`, { method: 'PUT', body: s });
