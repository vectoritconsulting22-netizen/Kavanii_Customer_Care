// Types and calls for Marketing's Engage (audience, sequences, email, SMS, reviews) and Results (per campaign and
// ad spend).
import { api } from '../api';

const base = '/api/marketing';

function query(values: Record<string, string | number | boolean | undefined | null>): string {
  const search = new URLSearchParams();
  for (const [k, v] of Object.entries(values)) if (v !== undefined && v !== null && v !== '') search.set(k, String(v));
  return search.toString();
}

export type Channel = 'email' | 'sms';

export interface Consent {
  given: boolean;
  givenUtc: string | null;
  source: string | null;
}

export interface Subscriber {
  id: string;
  name: string | null;
  practiceName: string | null;
  email: string | null;
  mobile: string | null;
  tags: string[];
  leadId: string | null;
  source: string;
  emailConsent: Consent;
  smsConsent: Consent;
  emailUnsubscribed: boolean;
  smsUnsubscribed: boolean;
  firstClickUtc: string | null;
  lastOpenUtc: string | null;
  createdUtc: string;
  updatedUtc: string;
}

export interface SubscriberDetail {
  subscriber: Subscriber;
  lead: {
    id: string;
    practiceName: string;
    status: string;
    score: number;
    nextAction: string | null;
    nextActionDueUtc: string | null;
    engagedUtc: string | null;
  } | null;
  consentHistory: {
    channel: Channel;
    given: boolean;
    source: string;
    effectiveUtc: string;
    recordedBy: string;
    recordedUtc: string;
  }[];
  messages: {
    id: string;
    channel: Channel;
    kind: string;
    status: string;
    title: string | null;
    createdUtc: string;
    firstOpenUtc: string | null;
    opens: number;
    firstClickUtc: string | null;
    clicks: number;
  }[];
  sequences: {
    sequenceId: string;
    name: string | null;
    status: string;
    stopReason: string | null;
    nextPosition: number;
    nextDueUtc: string;
    enrolledUtc: string;
  }[];
}

export interface EngageOverview {
  subscribers: number;
  emailConsent: number;
  smsConsent: number;
  unsubscribed: number;
  activeSequences: number;
  email: { ready: boolean; real: boolean; missing: string[]; message: string };
  sms: { real: boolean; senderName: string; message: string };
  tags: { tag: string; count: number }[];
}

export const engageOverview = () => api<EngageOverview>(`${base}/engage/overview`);

export const getSubscribers = (q: { q?: string; tag?: string; consent?: string }) =>
  api<{ total: number; items: Subscriber[] }>(`${base}/engage/subscribers?${query(q)}`);

export const getSubscriber = (id: string) => api<SubscriberDetail>(`${base}/engage/subscribers/${id}`);

export interface ConsentInput {
  given: boolean;
  source?: string;
  givenUtc?: string;
}

export interface SubscriberInput {
  name?: string;
  practiceName?: string;
  email?: string;
  mobile?: string;
  tags?: string;
  emailConsent?: ConsentInput;
  smsConsent?: ConsentInput;
}

export const createSubscriber = (input: SubscriberInput) =>
  api<SubscriberDetail>(`${base}/engage/subscribers`, { method: 'POST', body: input });

export const updateSubscriber = (id: string, input: SubscriberInput) =>
  api<SubscriberDetail>(`${base}/engage/subscribers/${id}`, { method: 'PUT', body: input });

export const setSubscriberConsent = (id: string, channel: Channel, given: boolean, source?: string) =>
  api<SubscriberDetail>(`${base}/engage/subscribers/${id}/consent`, {
    method: 'POST',
    body: { channel, given, source },
  });

export interface ImportResult {
  dryRun: boolean;
  added: number;
  updated: number;
  skippedCount: number;
  skipped: { line: number; reason: string }[];
}

export const importSubscribers = (
  csv: string,
  options: { channels: string; confirmConsent: boolean; consentSource: string; tags: string; dryRun: boolean },
) =>
  api<ImportResult>(`${base}/engage/subscribers/import?${query(options)}`, {
    method: 'POST',
    raw: { text: csv, contentType: 'text/csv' },
  });

// ---------- Sequences ----------

export interface SequenceStep {
  id: string;
  position: number;
  delayDays: number;
  contentDraftId: string;
  contentTitle: string | null;
  contentStatus: string | null;
  ready: boolean;
  sent: number;
  opened: number;
  clicked: number;
}

export interface Sequence {
  id: string;
  name: string;
  enrolTag: string | null;
  enrolLeadStatus: string | null;
  enrolTrialState: string | null;
  enrolTrialStateLabel: string | null;
  campaignId: string | null;
  campaignName: string | null;
  status: 'draft' | 'active' | 'paused';
  createdBy: string;
  createdUtc: string;
  updatedUtc: string;
  steps: SequenceStep[];
  enrolled: { active: number; completed: number; stopped: number };
}

export interface SequenceInput {
  name: string;
  enrolTag?: string;
  enrolLeadStatus?: string;
  enrolTrialState?: string;
  campaignId?: string;
  steps: { contentDraftId: string; delayDays: number }[];
}

export const getSequences = () => api<{ items: Sequence[] }>(`${base}/engage/sequences`);

export const getSequence = (id: string) =>
  api<{
    sequence: Sequence;
    enrolments: {
      id: string;
      subscriberId: string;
      name: string | null;
      status: string;
      stopReason: string | null;
      nextPosition: number;
      nextDueUtc: string;
      enrolledUtc: string;
    }[];
  }>(`${base}/engage/sequences/${id}`);

export const createSequence = (input: SequenceInput) =>
  api<Sequence>(`${base}/engage/sequences`, { method: 'POST', body: input });

export const sequenceAction = (id: string, action: 'activate' | 'pause') =>
  api<Sequence>(`${base}/engage/sequences/${id}/${action}`, { method: 'POST' });

export interface RunResult {
  enrolled: number;
  sent: number;
  stopped: number;
  completed: number;
  waiting: number;
  reviewsChecked: boolean;
}

export const runEngage = () => api<RunResult>(`${base}/engage/run`, { method: 'POST' });

// ---------- Sends ----------

export interface SmsComposition {
  text: string;
  length: number;
  segments: number;
  unicode: boolean;
  problem: string | null;
  warning: string | null;
}

export interface SendPreview {
  included: number;
  excluded: number;
  recipients: { id: string; name: string | null; practiceName: string | null; address: string | null }[];
  exclusions: { id: string; name: string | null; address: string | null; reason: string }[];
  blocked: string | null;
  simulated: boolean;
  sms: SmsComposition | null;
  reviewLink?: string | null;
}

export interface SendInput {
  channel: Channel;
  contentDraftId: string;
  tag: string;
  campaignId?: string;
}

export interface SendResult {
  batchId: string;
  sent: number;
  skipped: number;
  simulated: boolean;
  message: string;
}

export const previewSend = (input: SendInput) =>
  api<SendPreview>(`${base}/engage/send/preview`, { method: 'POST', body: input });

export const send = (input: SendInput) => api<SendResult>(`${base}/engage/send`, { method: 'POST', body: input });

export const checkSms = (input: { contentDraftId?: string; text?: string }) =>
  api<SmsComposition>(`${base}/engage/sms/check`, { method: 'POST', body: input });

export interface Batch {
  id: string;
  kind: string;
  channel: Channel;
  tag: string;
  title: string | null;
  campaignName: string | null;
  sent: number;
  skipped: number;
  simulated: boolean;
  createdBy: string;
  createdUtc: string;
}

export const getMessages = (channel?: Channel) =>
  api<{
    items: {
      id: string;
      channel: Channel;
      kind: string;
      address: string;
      status: string;
      title: string | null;
      segments: number;
      createdUtc: string;
      opens: number;
      clicks: number;
    }[];
    batches: Batch[];
  }>(`${base}/engage/messages?${query({ channel })}`);

// ---------- Reviews ----------

export interface GoogleReview {
  author: string;
  rating: number;
  text: string;
  when: string | null;
  publishedUtc: string | null;
  link: string | null;
}

export interface ReviewsView {
  connected: boolean;
  missingSettings: string[];
  isSample: boolean;
  sampleNote: string | null;
  rating: number | null;
  reviewCount: number | null;
  reviews: GoogleReview[];
  checkedUtc: string | null;
  reviewLink: string | null;
  askedLast90Days: number;
  requests: {
    id: string;
    channel: Channel;
    tag: string;
    sent: number;
    skipped: number;
    simulated: boolean;
    createdBy: string;
    createdUtc: string;
  }[];
}

export const getReviews = () => api<ReviewsView>(`${base}/reviews`);

export const refreshReviews = () => api<unknown>(`${base}/reviews/refresh`, { method: 'POST' });

export const checkReviewText = (text: string) =>
  api<{ problems: string[] }>(`${base}/reviews/check-text`, { method: 'POST', body: { text } });

export const previewReviewRequest = (input: SendInput) =>
  api<SendPreview>(`${base}/reviews/requests/preview`, { method: 'POST', body: input });

export const sendReviewRequest = (input: SendInput) =>
  api<SendResult>(`${base}/reviews/requests`, { method: 'POST', body: input });

export const draftReviewReply = (input: { author?: string; rating?: number; text?: string }) =>
  api<{ draft: string; note: string }>(`${base}/reviews/reply-draft`, { method: 'POST', body: input });

// ---------- Results ----------

export interface CampaignResult {
  campaignId: string | null;
  name: string;
  leads: number;
  qualified: number;
  contentItems: number;
  emailsSent: number;
  emailsOpened: number;
  emailsClicked: number;
  openRate: number | null;
  clickRate: number | null;
  smsSent: number;
  smsParts: number;
  adSpend: number;
  costPerLead: number | null;
  costPerQualified: number | null;
}

export interface ResultsView {
  from: string;
  to: string;
  totals: {
    leads: number;
    qualified: number;
    adSpend: number;
    costPerLead: number | null;
    costPerQualified: number | null;
    emailsSent: number;
    smsSent: number;
  };
  qualifiedMeans: string;
  opensNote: string;
  campaigns: CampaignResult[];
  leadsBySource: { source: string; leads: number; qualified: number }[];
  /** The referral program as a channel: practices referred in the period and the rewards (cents, ex GST). */
  referrals?: { referred: number; paying: number; rewarded: number; rewardCostCents: number; costPerPayingCents: number | null };
  spendByPlatform: { platform: string; spend: number }[];
  unmatchedAdCampaigns: { platform: string; adCampaign: string; spend: number }[];
}

export const getResults = (from?: string, to?: string) => api<ResultsView>(`${base}/results?${query({ from, to })}`);

export const adPlatforms = ['google-ads', 'linkedin', 'meta', 'other', 'microsoft'] as const;
export type AdPlatform = (typeof adPlatforms)[number];
export const adPlatformLabels: Record<string, string> = {
  'google-ads': 'Google Ads',
  linkedin: 'LinkedIn',
  meta: 'Meta (Facebook and Instagram)',
  other: 'Other',
  microsoft: 'Microsoft Advertising',
};

export interface AdSpendView {
  from: string;
  to: string;
  total: number;
  campaigns: {
    platform: string;
    adCampaign: string;
    spend: number;
    days: number;
    first: string;
    last: string;
    clicks: number;
    impressions: number;
    campaignId: string | null;
    campaignName: string | null;
  }[];
  manual: { id: string; platform: string; date: string; adCampaign: string; spend: number; createdBy: string }[];
}

export const getAdSpend = (from?: string, to?: string) =>
  api<AdSpendView>(`${base}/results/ad-spend?${query({ from, to })}`);

export interface AdImportResult {
  dryRun: boolean;
  platform: string;
  from: string;
  to: string;
  rows: number;
  campaigns: number;
  spend: number;
  replacedRows: number;
  problems: string[];
  skippedTotals: number;
}

export const importAdSpend = (platform: string, csv: string, dryRun: boolean) =>
  api<AdImportResult>(`${base}/results/ad-spend/import?${query({ platform, dryRun })}`, {
    method: 'POST',
    raw: { text: csv, contentType: 'text/csv' },
  });

export const addAdSpend = (input: {
  platform: string;
  date: string;
  adCampaign: string;
  spend: number;
  campaignId?: string;
}) => api<unknown>(`${base}/results/ad-spend`, { method: 'POST', body: input });

export const deleteAdSpend = (id: string) => api<void>(`${base}/results/ad-spend/${id}`, { method: 'DELETE' });

export const linkAdCampaign = (platform: string, adCampaign: string, campaignId: string | null) =>
  api<void>(`${base}/results/ad-campaigns/link`, { method: 'POST', body: { platform, adCampaign, campaignId } });

const money = new Intl.NumberFormat('en-AU', { style: 'currency', currency: 'AUD' });

/** Dollars (not cents) to "$1,234.50". */
export const formatDollars = (n: number | null | undefined, empty = '—') => (n == null ? empty : money.format(n));

/** A GUID typed or pasted by staff (campaign ids, until campaigns have their own picker). */
export const isGuid = (text: string) =>
  /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(text.trim());

// ---------- Revenue attribution (Results → Revenue and return) ----------

export interface AttributionRow {
  key: string;
  label: string;
  campaignId: string | null;
  leads: number;
  trials: number;
  customers: number;
  mrrCents: number;
  adSpend: number;
  cacDollars: number | null;
  roiPercent: number | null;
}

export interface RevenueView {
  from: string;
  to: string;
  model: 'first' | 'last';
  totals: {
    customers: number;
    mrrCents: number;
    adSpend: number;
    cacDollars: number | null;
    roiPercent: number | null;
    unattributedCustomers: number;
    unattributedMrrCents: number;
    unspentAdSpend: number;
  };
  channels: AttributionRow[];
  campaigns: AttributionRow[];
  notes: string[];
}

export const getRevenue = (from: string, to: string, model: 'first' | 'last') =>
  api<RevenueView>(`${base}/results/revenue?${query({ from, to, model })}`);

/** Trial states that enrol a practice's contacts in a lifecycle sequence (Trials.TrialStates on the server). */
export const trialStates = [
  { value: 'trial-started', label: 'Trial started (welcome)' },
  { value: 'trial-low-setup', label: 'Trial under half set up after 3 days (education)' },
  { value: 'trial-ending', label: 'Trial ending within 5 days (expiry reminder)' },
  { value: 'trial-expired', label: 'Trial ended without paying, last 30 days (conversion)' },
] as const;
