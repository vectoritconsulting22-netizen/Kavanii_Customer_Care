// Types and calls for Marketing (Phase 4 market intelligence and digital marketing, /api/marketing).
import { api, P, can, ApiError, type Me } from '../api';

const base = '/api/marketing';

/** Marketing, Admin and Platform Owner change competitors, content, campaigns, keywords and AI visibility. */
export function canManageMarketing(me: Me): boolean {
  return can(me, P.marketingEdit);
}

/** Who may change a tab: SEO tabs also allow the SEO role, content tabs the Content role. */
export function canManageMarketingTab(me: Me, tab: string): boolean {
  if (['seo', 'visibility', 'competitors', 'link-outreach', 'ai-signals'].includes(tab)) return can(me, P.marketingEdit, P.marketingSeoEdit);
  if (['content', 'board', 'programs', 'media', 'social', 'ab-tests', 'calendar'].includes(tab)) return can(me, P.marketingEdit, P.marketingContentEdit);
  return can(me, P.marketingEdit);
}

export interface ConnectionStatus {
  name: string;
  connected: boolean;
  missingSettings: string[];
  message: string;
}

export interface Connections {
  places: ConnectionStatus;
  searchConsole: ConnectionStatus;
  analytics: ConnectionStatus;
  ads: ConnectionStatus;
  sender: ConnectionStatus;
  ai: ConnectionStatus;
  canManage: boolean;
}

/** The 503 "not connected" answer (its message lists the settings that are missing). */
export function isNotConnected(error: unknown): boolean {
  return error instanceof ApiError && error.status === 503 && error.code === 'not_connected';
}

// ---------- Research ----------

export interface MarketPlace {
  id: string;
  placeId: string;
  name: string;
  address: string | null;
  suburb: string | null;
  state: string | null;
  postcode: string | null;
  phone: string | null;
  website: string | null;
  rating: number | null;
  reviewCount: number | null;
  specialtyGuess: string | null;
  alreadyCustomer: boolean;
  customerAccountId: string | null;
  customerName: string | null;
  matchedBy: string | null;
  leadId: string | null;
  firstSeenUtc: string;
  lastRefreshedUtc: string | null;
  detailsExpired: boolean;
}

export interface PlaceSearchInput {
  specialty: string;
  area?: string;
  latitude?: number;
  longitude?: number;
  radiusKm?: number;
  pageToken?: string;
}

export const searchPlaces = (input: PlaceSearchInput) =>
  api<{ items: MarketPlace[]; nextPageToken: string | null }>(`${base}/research/search`, { method: 'POST', body: input });

export const storedPlaces = (q: { state?: string; suburb?: string; specialty?: string; hideCustomers?: boolean }) =>
  api<{ items: MarketPlace[]; placesConnected: boolean }>(`${base}/research/places?${params(q)}`);

export const placeToLead = (id: string) => api<LeadDetail>(`${base}/research/places/${id}/lead`, { method: 'POST' });

// ---------- Leads ----------

export const leadStatuses = [
  'new',
  'researching',
  'contacted',
  'interested',
  'follow-up',
  'demo-booked',
  'demo-completed',
  'proposal',
  'trial',
  'trial-expired',
  'won',
  'lost',
  'not-interested',
  'do-not-contact',
] as const;
export type LeadStatus = (typeof leadStatuses)[number];

export const leadStatusLabels: Record<LeadStatus, string> = {
  new: 'New',
  researching: 'Researching',
  contacted: 'Contacted',
  interested: 'Interested',
  'follow-up': 'Follow-up',
  'demo-booked': 'Demo booked',
  'demo-completed': 'Demo completed',
  proposal: 'Proposal',
  trial: 'Trial active',
  'trial-expired': 'Trial expired',
  won: 'Won',
  lost: 'Lost',
  'not-interested': 'Not interested',
  'do-not-contact': 'Do not contact',
};

export const lostReasons = ['price', 'features', 'timing', 'competitor', 'no-response', 'not-a-fit', 'other'] as const;
export type LostReason = (typeof lostReasons)[number];
export const lostReasonLabels: Record<LostReason, string> = {
  price: 'Price',
  features: 'Missing features',
  timing: 'Not the right time',
  competitor: 'Chose a competitor',
  'no-response': 'Stopped responding',
  'not-a-fit': 'Not a fit',
  other: 'Other',
};

export interface LeadPipeline {
  opportunityValueCents: number | null;
  expectedCloseDate: string | null;
  demoAtUtc: string | null;
  demoCompletedUtc: string | null;
  lostReason: LostReason | null;
  lostNote: string | null;
  nextAction: string | null;
  nextActionDueUtc: string | null;
}

export type TodayKind = 'demo' | 'overdue' | 'today' | 'trial-ending' | 'trial-expired' | 'close-date';

export interface TodayItem {
  kind: TodayKind;
  leadId: string;
  practiceName: string;
  status: LeadStatus;
  ownerId: string | null;
  ownerName: string | null;
  what: string;
  dueUtc: string | null;
  opportunityValueCents: number | null;
}

export interface TodayList {
  date: string;
  owner: string;
  items: TodayItem[];
  byOwner: { owner: string; count: number }[];
}

export const leadSources = ['manual', 'places', 'website', 'referral', 'event', 'chat'] as const;
export const leadSizes = ['solo', 'small', 'medium', 'large'] as const;
export const sizeLabels: Record<string, string> = {
  solo: 'Solo',
  small: 'Small (2 to 5)',
  medium: 'Medium (6 to 15)',
  large: 'Large (16 or more)',
};

export const specialties = [
  'physiotherapy',
  'chiropractic',
  'podiatry',
  'psychology',
  'dental',
  'occupational therapy',
  'osteopathy',
  'speech pathology',
  'dietetics',
  'exercise physiology',
  'massage and myotherapy',
  'general practice',
  'medical specialist',
];

export const australianStates = ['NSW', 'VIC', 'QLD', 'WA', 'SA', 'TAS', 'ACT', 'NT'];

export interface LeadSummary {
  id: string;
  practiceName: string;
  contactName: string | null;
  specialty: string | null;
  suburb: string | null;
  state: string | null;
  status: LeadStatus;
  source: string;
  score: number;
  ownerId: string | null;
  ownerName: string | null;
  emailConsent: boolean;
  callConsent: boolean;
  doNotCall: boolean;
  linkedAccountId: string | null;
  updatedUtc: string;
  stage: LeadStage;
  /** hot, warm or cold, from the score (Marketing → Leads & prospects → Scoring). */
  band?: string | null;
}

/** new, then mql (marketing-qualified, at the score threshold), then sql once handed to Sales. */
export type LeadStage = 'new' | 'mql' | 'sql';

export interface ScoreReason {
  label: string;
  points: number;
}

export interface Consent {
  given: boolean;
  givenUtc: string | null;
  source: string | null;
}

export interface CallCheck {
  allowed: boolean;
  reason: string;
  link: string | null;
}

export interface LeadDetail {
  id: string;
  source: string;
  placeId: string | null;
  practiceName: string;
  contactName: string | null;
  contactEmail: string | null;
  contactPhone: string | null;
  website: string | null;
  specialty: string | null;
  suburb: string | null;
  state: string | null;
  postcode: string | null;
  rating: number | null;
  reviewCount: number | null;
  sizeEstimate: string | null;
  status: LeadStatus;
  ownerId: string | null;
  ownerName: string | null;
  score: number;
  reasons: ScoreReason[];
  scoreExplanation: string | null;
  email: Consent;
  sms: Consent;
  call: Consent;
  doNotCall: boolean;
  notes: string | null;
  wonUtc: string | null;
  linkedAccountId: string | null;
  linkedAccountName: string | null;
  lastContactedUtc: string | null;
  band?: string | null;
  practiceType?: string | null;
  practitionerCount?: number | null;
  locationCount?: number | null;
  callCheck: CallCheck;
  createdUtc: string;
  updatedUtc: string;
  stage: LeadStage;
  currentSoftware: string | null;
  /** On create: "created", or "merged" when it matched an existing lead's email or phone. */
  result?: 'created' | 'merged' | null;
  pipeline?: LeadPipeline | null;
}

export interface LeadInput {
  source?: string;
  practiceName: string;
  contactName?: string;
  contactEmail?: string;
  contactPhone?: string;
  website?: string;
  specialty?: string;
  suburb?: string;
  state?: string;
  postcode?: string;
  sizeEstimate?: string;
  notes?: string;
  currentSoftware?: string;
}

export interface Owner {
  id: string;
  name: string;
  role: string;
}

export const getLeads = (q: { status?: string; q?: string; mine?: boolean; state?: string }) =>
  api<{ items: LeadSummary[]; counts: Record<LeadStatus, number> }>(`${base}/leads?${params(q)}`);
export const getShortlist = (perArea: number, state?: string) =>
  api<{ perArea: number; items: LeadSummary[] }>(`${base}/leads/shortlist?${params({ perArea, state })}`);
export const getLead = (id: string) => api<LeadDetail>(`${base}/leads/${id}`);
export const createLead = (input: LeadInput) => api<LeadDetail>(`${base}/leads`, { method: 'POST', body: input });
export const updateLead = (id: string, input: LeadInput) =>
  api<LeadDetail>(`${base}/leads/${id}`, { method: 'PUT', body: input });
/** Deletes a lead for good (marketing.leads:delete, Platform owner by default). Do-not-contact leads are kept. */
export const deleteLead = (id: string) => api<void>(`${base}/leads/${id}`, { method: 'DELETE' });
export const setLeadStatus = (id: string, status: LeadStatus, lostReason?: LostReason, lostNote?: string) =>
  api<LeadDetail>(`${base}/leads/${id}/status`, { method: 'POST', body: { status, lostReason, lostNote } });
export const scheduleDemo = (id: string, at: string, note?: string) =>
  api<LeadDetail>(`${base}/leads/${id}/demo`, { method: 'POST', body: { at, note } });
export const demoOutcome = (id: string, outcome: 'completed' | 'no-show', note?: string, followUpAt?: string) =>
  api<LeadDetail>(`${base}/leads/${id}/demo/outcome`, { method: 'POST', body: { outcome, note, followUpAt } });
export const setOpportunity = (id: string, monthlyValue: number | null, expectedClose: string | null) =>
  api<LeadDetail>(`${base}/leads/${id}/opportunity`, { method: 'PUT', body: { monthlyValue, expectedClose } });
export const getToday = (owner: string) => api<TodayList>(`${base}/today?${params({ owner })}`);
export const setLeadOwner = (id: string, ownerId: string | null) =>
  api<LeadDetail>(`${base}/leads/${id}/owner`, { method: 'POST', body: { ownerId } });
export const setLeadConsent = (id: string, channel: 'email' | 'sms' | 'call', given: boolean, source?: string) =>
  api<LeadDetail>(`${base}/leads/${id}/consent`, { method: 'POST', body: { channel, given, source } });
export const setDoNotCall = (id: string, doNotCall: boolean) =>
  api<LeadDetail>(`${base}/leads/${id}/do-not-call`, { method: 'POST', body: { doNotCall } });
export const convertLead = (id: string) => api<LeadDetail>(`${base}/leads/${id}/convert`, { method: 'POST' });
export const explainLead = (id: string) => api<LeadDetail>(`${base}/leads/${id}/explain`, { method: 'POST' });
export const linkAccounts = () => api<{ linked: number; trials: number }>(`${base}/leads/link-accounts`, { method: 'POST' });
export const getOwners = () => api<{ items: Owner[] }>(`${base}/owners`);
export const addSuppression = (kind: 'email' | 'phone', value: string) =>
  api<void>(`${base}/suppressions`, { method: 'POST', body: { kind, value } });
export const getSuppressions = () =>
  api<{ items: { id: string; kind: string; value: string; source: string; createdUtc: string }[] }>(`${base}/suppressions`);

export interface DailyResult {
  placesRefreshed: number;
  placesCleared: number;
  keywordsSnapshotted: number;
  leadsLinked: number;
  leadsRescored: number;
  searchConsoleError: string | null;
}
export const runDaily = () => api<DailyResult>(`${base}/jobs/daily`, { method: 'POST' });

// ---------- Competitors ----------

export interface Competitor {
  id: string;
  name: string;
  website: string | null;
  segments: string | null;
  pricingNotes: string | null;
  strengths: string | null;
  weaknesses: string | null;
  sourceLinks: string | null;
  researchBrief: string | null;
  briefUtc: string | null;
  lastReviewedUtc: string | null;
  createdUtc: string;
  updatedUtc: string;
}

export type CompetitorInput = Partial<Omit<Competitor, 'id' | 'researchBrief' | 'briefUtc' | 'createdUtc' | 'updatedUtc'>> & {
  name: string;
  markReviewed?: boolean;
};

export const getCompetitors = () => api<{ items: Competitor[] }>(`${base}/competitors`);
export const createCompetitor = (input: CompetitorInput) =>
  api<Competitor>(`${base}/competitors`, { method: 'POST', body: input });
export const updateCompetitor = (id: string, input: CompetitorInput) =>
  api<Competitor>(`${base}/competitors/${id}`, { method: 'PUT', body: input });
export const deleteCompetitor = (id: string) => api<void>(`${base}/competitors/${id}`, { method: 'DELETE' });
export const competitorBrief = (id: string, text: string) =>
  api<Competitor>(`${base}/competitors/${id}/brief`, { method: 'POST', body: { text } });

// ---------- SEO ----------

export interface SearchRow {
  key: string;
  clicks: number;
  impressions: number;
  ctr: number;
  position: number;
}

export interface Mover {
  query: string;
  previousPosition: number | null;
  currentPosition: number;
  change: number;
  clicks: number;
  impressions: number;
}

export interface SearchConsoleReport {
  site: string;
  startDate: string;
  endDate: string;
  dimension: 'query' | 'page';
  totals: { clicks: number; impressions: number; ctr: number };
  rows: SearchRow[];
  moversUp: Mover[];
  moversDown: Mover[];
}

export interface TrackedKeyword {
  id: string;
  keyword: string;
  targetPage: string | null;
  currentPosition: number | null;
  clicks: number | null;
  impressions: number | null;
  lastCheckedUtc: string | null;
  history: { date: string; position: number | null; clicks: number; impressions: number }[];
}

export const getSearchConsole = (days: number, dimension: 'query' | 'page') =>
  api<SearchConsoleReport>(`${base}/seo/search-console?${params({ days, dimension })}`);
export const getKeywords = () =>
  api<{ searchConsole: ConnectionStatus; items: TrackedKeyword[] }>(`${base}/seo/keywords`);
export const addKeyword = (keyword: string, targetPage: string) =>
  api<TrackedKeyword>(`${base}/seo/keywords`, { method: 'POST', body: { keyword, targetPage } });
export const deleteKeyword = (id: string) => api<void>(`${base}/seo/keywords/${id}`, { method: 'DELETE' });

// ---------- GA4 ----------

export interface Ga4Row {
  key: string;
  sessions: number;
  users: number;
  keyEvents: number;
  trialSignups: number;
}

export interface AnalyticsReport {
  days: number;
  trialEvent: string;
  totals: { sessions: number; users: number; keyEvents: number; trialSignups: number; trialConversionRate: number };
  byChannel: Ga4Row[];
  byLandingPage: Ga4Row[];
}

export const getAnalytics = (days: number) => api<AnalyticsReport>(`${base}/analytics?days=${days}`);

// ---------- Ads ----------

export interface AdsCampaign {
  id: string;
  name: string;
  status: string;
  cost: number;
  clicks: number;
  impressions: number;
  conversions: number;
  costPerConversion: number | null;
}

export interface AdsReport {
  days: number;
  note: string;
  totals: { cost: number; clicks: number; impressions: number; conversions: number; costPerTrial: number | null };
  items: AdsCampaign[];
}

export const getAds = (days: number) => api<AdsReport>(`${base}/ads/campaigns?days=${days}`);

// ---------- AI search visibility ----------

export interface VisibilityCheck {
  id: string;
  engine: string;
  resultText: string;
  kavaniiMentioned: boolean;
  competitorsMentioned: string | null;
  source: string;
  recordedBy: string;
  checkedUtc: string;
}

export interface VisibilityPrompt {
  id: string;
  text: string;
  specialty: string | null;
  active: boolean;
  createdUtc: string;
  checks: number;
  mentioned: number;
  recent: VisibilityCheck[];
}

export const getVisibility = () =>
  api<{ mentionRate: number; totalChecks: number; items: VisibilityPrompt[] }>(`${base}/visibility`);
export const addPrompt = (text: string, specialty?: string) =>
  api<VisibilityPrompt>(`${base}/visibility/prompts`, { method: 'POST', body: { text, specialty } });
export const togglePrompt = (id: string) => api<VisibilityPrompt>(`${base}/visibility/prompts/${id}/active`, { method: 'POST' });
export const addCheck = (
  id: string,
  input: { engine: string; resultText: string; kavaniiMentioned?: boolean; competitorsMentioned?: string },
) => api<VisibilityCheck>(`${base}/visibility/prompts/${id}/checks`, { method: 'POST', body: input });
export const visibilitySuggest = () => api<{ suggestions: string }>(`${base}/visibility/suggest`, { method: 'POST' });

// ---------- Content ----------

export const contentTypes = ['blog', 'landing-page', 'social', 'email', 'ad-copy', 'sms'] as const;
export type ContentType = (typeof contentTypes)[number];
export const contentTypeLabels: Record<ContentType, string> = {
  blog: 'Blog post',
  'landing-page': 'Landing page',
  social: 'Social post',
  email: 'Email',
  'ad-copy': 'Ad copy',
  sms: 'SMS',
};

export type ContentStatus = 'draft' | 'in-review' | 'approved' | 'published' | 'archived';
export const contentStatusLabels: Record<ContentStatus, string> = {
  draft: 'Draft',
  'in-review': 'In review',
  approved: 'Approved',
  published: 'Published',
  archived: 'Archived',
};

export interface ContentSummary {
  id: string;
  type: ContentType;
  title: string;
  targetKeyword: string | null;
  status: ContentStatus;
  ownerId: string;
  ownerName: string;
  approverName: string | null;
  aiDrafted: boolean;
  version: number;
  publishedUrl: string | null;
  publishedUtc: string | null;
  updatedUtc: string;
}

export interface ContentDraft extends ContentSummary {
  brief: string | null;
  body: string;
  approverId: string | null;
  approvedUtc: string | null;
  createdUtc: string;
}

export interface ContentDetail {
  draft: ContentDraft;
  versions: { version: number; title: string; body: string; createdBy: string; createdUtc: string }[];
  canApprove: boolean;
  approveBlockedReason: string | null;
  /** Claim and brand-profile checks (Admin → Settings → Brand & product). Errors block approval. */
  checks: BrandCheck[];
  /** Set after publishing to the website (or an auto-publish on approval): what happened. */
  message?: string | null;
}

/** Publishing to the website answers { detail, message }; everything else answers the detail itself. */
function withMessage(r: ContentDetail | { detail: ContentDetail; message: string | null }): ContentDetail {
  return 'detail' in r ? { ...r.detail, message: r.message } : r;
}

export interface ContentInput {
  type?: ContentType;
  title: string;
  brief?: string;
  body?: string;
  targetKeyword?: string;
}

export const getContent = (status?: string) => api<{ items: ContentSummary[] }>(`${base}/content?${params({ status })}`);
export const getContentDetail = (id: string) => api<ContentDetail>(`${base}/content/${id}`);
export const createContent = (input: ContentInput) => api<ContentDetail>(`${base}/content`, { method: 'POST', body: input });
export const aiDraftContent = (input: { type: ContentType; brief: string; targetKeyword?: string; title?: string }) =>
  api<ContentDetail>(`${base}/content/ai-draft`, { method: 'POST', body: input });
export const updateContent = (id: string, input: ContentInput) =>
  api<ContentDetail>(`${base}/content/${id}`, { method: 'PUT', body: input });
export const contentAction = (id: string, action: 'submit' | 'approve' | 'reject' | 'archive') =>
  api<ContentDetail | { detail: ContentDetail; message: string | null }>(`${base}/content/${id}/${action}`, {
    method: 'POST',
    body: {},
  }).then(withMessage);
/** With no address and the website connected, blog posts and landing pages go to the website (GitHub). */
export const publishContent = (id: string, url: string) =>
  api<ContentDetail | { detail: ContentDetail; message: string | null }>(`${base}/content/${id}/publish`, {
    method: 'POST',
    body: { url: url.trim() || null },
  }).then(withMessage);

// ---------- Settings (Admin → Settings) ----------

export interface GrowthSettingField {
  key: string;
  label: string;
  kind: 'text' | 'secret' | 'multiline-secret' | 'url' | 'email' | 'number' | 'bool' | 'select';
  help: string | null;
  placeholder: string | null;
  options: string[] | null;
  secret: boolean;
  /** app: saved here (encrypted); server: from the server's configuration; none: not set. */
  source: 'app' | 'server' | 'none';
  /** The current value, for settings that aren't secret. */
  value: string | null;
}

export interface GrowthSettingGroup {
  id: string;
  title: string;
  purpose: string;
  note: string | null;
  testable: boolean;
  connected: boolean;
  status: string;
  fields: GrowthSettingField[];
}

export interface GrowthSettings {
  groups: GrowthSettingGroup[];
  canEdit: boolean;
}

export const getGrowthSettings = () => api<GrowthSettings>(`${base}/settings`);
/** A value replaces what's saved; '' removes the saved value; keys left out don't change. */
export const saveGrowthSettings = (values: Record<string, string>) =>
  api<GrowthSettings>(`${base}/settings`, { method: 'PUT', body: { values } });
export const testGrowthSettings = (group: string) =>
  api<{ ok: boolean; message: string }>(`${base}/settings/test/${group}`, { method: 'POST' });

// ---------- Campaigns ----------

export const campaignChannels = ['email', 'sms', 'ads', 'social'] as const;
export type CampaignChannel = (typeof campaignChannels)[number];
export const channelLabels: Record<CampaignChannel, string> = { email: 'Email', sms: 'SMS', ads: 'Ads', social: 'Social' };

export interface Campaign {
  id: string;
  name: string;
  channel: CampaignChannel;
  audienceKind: 'leads' | 'customers';
  leadStatuses: string | null;
  specialty: string | null;
  state: string | null;
  suburb: string | null;
  planCode: string | null;
  scheduledUtc: string | null;
  status: 'draft' | 'scheduled' | 'recorded' | 'sent' | 'cancelled';
  contentDraftId: string | null;
  contentTitle: string | null;
  contentStatus: ContentStatus | null;
  sends: number;
  createdBy: string;
  createdUtc: string;
  updatedUtc: string;
}

export interface ComplianceCheck {
  id: string;
  label: string;
  passed: boolean;
  detail: string;
}

export interface CampaignDetail {
  campaign: Campaign;
  checks: ComplianceCheck[];
  sends: { status: string; count: number }[];
  senderConnected: boolean;
}

export interface AudiencePreview {
  included: number;
  excluded: number;
  recipients: { recipientType: string; recipientId: string; name: string; address: string; basis: string }[];
  exclusions: { name: string; address: string | null; reason: string }[];
  note: string | null;
  checks: ComplianceCheck[];
  footer: string | null;
}

export interface CampaignInput {
  name: string;
  channel: CampaignChannel;
  audienceKind: 'leads' | 'customers';
  leadStatuses?: string;
  specialty?: string;
  state?: string;
  suburb?: string;
  planCode?: string;
  scheduledUtc?: string | null;
  contentDraftId?: string | null;
}

export const getCampaigns = () => api<{ items: Campaign[] }>(`${base}/campaigns`);
export const getCampaign = (id: string) => api<CampaignDetail>(`${base}/campaigns/${id}`);
export const createCampaign = (input: CampaignInput) =>
  api<CampaignDetail>(`${base}/campaigns`, { method: 'POST', body: input });
export const updateCampaign = (id: string, input: CampaignInput) =>
  api<CampaignDetail>(`${base}/campaigns/${id}`, { method: 'PUT', body: input });
export const previewCampaign = (id: string) => api<AudiencePreview>(`${base}/campaigns/${id}/preview`);
export const sendCampaign = (id: string) =>
  api<{ sent: number; recorded: number; excluded: number; message: string }>(`${base}/campaigns/${id}/send`, {
    method: 'POST',
  });
export const cancelCampaign = (id: string) => api<CampaignDetail>(`${base}/campaigns/${id}/cancel`, { method: 'POST' });

// ---------- Helpers ----------

export const connections = () => api<Connections>(`${base}/connections`);

function params(values: Record<string, string | number | boolean | undefined | null>): string {
  const search = new URLSearchParams();
  for (const [k, v] of Object.entries(values)) if (v !== undefined && v !== null && v !== '') search.set(k, String(v));
  return search.toString();
}

const numberFormat = new Intl.NumberFormat('en-AU');
export const formatNumber = (n: number) => numberFormat.format(Math.round(n));
export const formatPercent = (n: number) => `${(n * 100).toFixed(1)}%`;
const audFormat = new Intl.NumberFormat('en-AU', { style: 'currency', currency: 'AUD' });
export const formatAud = (n: number) => audFormat.format(n);

// ---------- Brand & product profile (Admin → Settings → Brand & product) ----------

export type BrandFeatureStatus = 'available' | 'coming-soon' | 'not-available';

export interface BrandFeature {
  name: string;
  status: BrandFeatureStatus;
  note: string | null;
  keywords: string | null;
}

export interface BrandProfileFields {
  productName: string;
  summary: string | null;
  websiteUrl: string | null;
  idealCustomers: string | null;
  specialties: string | null;
  regions: string | null;
  voice: string | null;
  approvedClaims: string | null;
  restrictedTerms: string | null;
  pricingNote: string | null;
  features: BrandFeature[];
}

export interface BrandProfile extends BrandProfileFields {
  updatedBy: string | null;
  updatedUtc: string | null;
  /** False until someone saves it: the values are suggestions from the help catalogue. */
  saved: boolean;
  /** The approved facts every marketing AI prompt is given. */
  prompt: string;
}

export interface BrandCheck {
  id: string;
  level: 'error' | 'warning';
  message: string;
}

export const getBrand = () => api<BrandProfile>(`${base}/brand`);
export const saveBrand = (profile: BrandProfileFields) => api<BrandProfile>(`${base}/brand`, { method: 'PUT', body: profile });
export const checkBrandText = (text: string) =>
  api<{ checks: BrandCheck[] }>(`${base}/brand/check`, { method: 'POST', body: { text } });
export const getCatalogueFeatures = () => api<{ features: BrandFeature[] }>(`${base}/brand/catalogue-features`);

// ---------- Growth target (Results & analytics → Growth target) ----------

export interface GrowthRate {
  key: 'leadToMqlPercent' | 'mqlToDemoPercent' | 'demoToTrialPercent' | 'trialToPaidPercent' | 'monthlyChurnPercent';
  label: string;
  percent: number;
  observed: number | null;
  sample: number | null;
  source: 'edited' | 'observed' | 'estimate';
  note: string;
}

export interface GrowthNeed {
  leads: number;
  mqls: number;
  demos: number;
  trials: number;
  customers: number;
}

export interface GrowthMonth {
  month: string;
  label: string;
  partial: boolean;
  leads: number;
  mqls: number;
  demos: number;
  trials: number;
  newCustomers: number;
  cancelled: number;
  activeAtEnd: number;
}

export interface GrowthTarget {
  targetCustomers: number;
  targetDate: string;
  activeCustomers: number;
  monthsLeft: number;
  saved: boolean;
  updatedBy: string | null;
  updatedUtc: string | null;
  rates: GrowthRate[];
  perMonth: GrowthNeed;
  newCustomersPerMonthAtPace: number;
  newTrialsPerMonthAtPace: number;
  projectedAtTargetDate: number;
  forecastMonth: string | null;
  status: 'on-track' | 'behind' | 'reached' | 'passed';
  alerts: { level: 'error' | 'warning'; stage: string; message: string }[];
  months: GrowthMonth[];
  projection: { month: string; label: string; required: number; atPace: number }[];
  notes: string[];
}

export type GrowthTargetRequest = {
  targetCustomers: number;
  targetDate: string;
} & Partial<Record<GrowthRate['key'], number | null>>;

export const getGrowthTarget = () => api<GrowthTarget>(`${base}/target`);
export const saveGrowthTarget = (r: GrowthTargetRequest) => api<GrowthTarget>(`${base}/target`, { method: 'PUT', body: r });

// ---------- Executive dashboard ----------

export type FunnelStageKey = 'leads' | 'mqls' | 'demos' | 'trials' | 'customers';

export interface FunnelStage {
  key: FunnelStageKey;
  label: string;
  count: number;
  previous: number;
  /** This stage as a % of the one before it, in the same period. */
  fromPrevious: number | null;
}

export interface ChannelRow {
  key: string;
  label: string;
  leads: number;
  qualified: number;
  trials: number;
  customers: number;
  mrrCents: number;
}

export interface MarketingDashboard {
  from: string;
  to: string;
  previousFrom: string;
  previousTo: string;
  progress: {
    activeCustomers: number;
    targetCustomers: number;
    targetDate: string;
    monthsLeft: number;
    neededPerMonth: number;
    atPacePerMonth: number;
    projectedAtTargetDate: number;
    forecastMonth: string | null;
    status: 'on-track' | 'behind' | 'reached' | 'passed';
    newThisMonth: number;
  };
  funnel: FunnelStage[];
  money: {
    adSpend: number;
    previousAdSpend: number;
    costPerLead: number | null;
    previousCostPerLead: number | null;
    costPerCustomer: number | null;
    previousCostPerCustomer: number | null;
    marketingSourcedCustomers: number;
    marketingSourcedMrrCents: number;
    newMrrCents: number;
  };
  channels: ChannelRow[];
  notes: string[];
}

export interface DrillRow {
  kind: 'lead' | 'account';
  id: string;
  name: string;
  status: string;
  channel: string | null;
  channelLabel: string | null;
  when: string;
  mrrCents: number | null;
  leadId: string | null;
}

export interface DrillResult {
  stage: FunnelStageKey;
  label: string;
  channel: string | null;
  items: DrillRow[];
  more: boolean;
}

export const getMarketingDashboard = (from: string, to: string) =>
  api<MarketingDashboard>(`${base}/dashboard?${params({ from, to })}`);
export const getDashboardDrill = (stage: FunnelStageKey, from: string, to: string, channel?: string | null) =>
  api<DrillResult>(`${base}/dashboard/drill?${params({ stage, from, to, channel })}`);
