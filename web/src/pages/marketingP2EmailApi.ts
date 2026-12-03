// Types and calls for Mailchimp (audience sync, broadcasts, reports), backlink outreach and Google review history.
import { api } from "../api";

const base = "/api/marketing";

// ---------- Mailchimp ----------

export interface MailchimpCampaignRow {
  id: string;
  contentDraftId: string;
  campaignId: string | null;
  tag: string;
  title: string;
  subject: string;
  subjectB: string | null;
  status: "sending" | "sent" | "failed";
  error: string | null;
  recipients: number;
  emailsSent: number;
  opens: number;
  uniqueOpens: number;
  clicks: number;
  uniqueClicks: number;
  bounces: number;
  unsubscribes: number;
  reportUtc: string | null;
  createdBy: string;
  createdUtc: string;
  sentUtc: string | null;
  openRate: number | null;
  clickRate: number | null;
}

export interface MailchimpOverview {
  connected: boolean;
  missing: string[];
  sendsBroadcasts: boolean;
  datacenter: string | null;
  audienceId: string | null;
  webhookReady: boolean;
  webhookUrl: string | null;
  members: { status: string; count: number }[];
  lastSync: string | null;
  campaigns: MailchimpCampaignRow[];
  note: string;
}

export interface MailchimpSyncResult {
  checked: number;
  subscribed: number;
  unsubscribed: number;
  excluded: number;
  error: string | null;
}

export interface MailchimpSendInput {
  contentDraftId: string;
  tag: string;
  campaignId?: string | null;
  subjectB?: string | null;
}

export interface MailchimpPreview {
  connected: boolean;
  included: number;
  excluded: number;
  exclusions: {
    id: string;
    name: string | null;
    address: string | null;
    reason: string;
  }[];
  stopped: string | null;
}

export const getMailchimp = () => api<MailchimpOverview>(`${base}/mailchimp`);
export const syncMailchimp = () =>
  api<MailchimpSyncResult>(`${base}/mailchimp/sync`, { method: "POST" });
export const previewMailchimp = (input: MailchimpSendInput) =>
  api<MailchimpPreview>(`${base}/mailchimp/campaigns/preview`, {
    method: "POST",
    body: input,
  });
export const sendMailchimp = (input: MailchimpSendInput) =>
  api<{
    id: string;
    mailchimpId: string;
    sent: number;
    skipped: number;
    abTest: boolean;
    message: string;
  }>(`${base}/mailchimp/campaigns`, { method: "POST", body: input });
export const pullMailchimpReport = (id: string) =>
  api<unknown>(`${base}/mailchimp/campaigns/${id}/report`, { method: "POST" });

// ---------- Backlink outreach ----------

export type OutreachStatus =
  "draft" | "awaiting-reply" | "replied" | "no-reply" | "closed";

export interface OutreachEmail {
  id: string;
  step: number;
  subject: string;
  body: string;
  status: "draft" | "sent" | "failed" | "cancelled";
  approvedBy: string | null;
  approvedUtc: string | null;
  autoSent: boolean;
  sentUtc: string | null;
  error: string | null;
}

export interface Outreach {
  id: string;
  backlinkId: string;
  backlink: string | null;
  domain: string | null;
  contactEmail: string;
  contactName: string | null;
  status: OutreachStatus;
  followUpsSent: number;
  nextFollowUpUtc: string | null;
  repliedUtc: string | null;
  replyFrom: string | null;
  replySnippet: string | null;
  closedReason: string | null;
  createdBy: string;
  createdUtc: string;
  updatedUtc: string;
  emails: OutreachEmail[];
}

export interface OutreachList {
  canSend: boolean;
  mailbox: string | null;
  sendNote: string | null;
  items: Outreach[];
}

export const outreachStatusLabels: Record<OutreachStatus, string> = {
  draft: "Draft",
  "awaiting-reply": "Waiting for a reply",
  replied: "Replied",
  "no-reply": "No reply",
  closed: "Closed",
};

export const getOutreach = () => api<OutreachList>(`${base}/seo/outreach`);
export const startOutreach = (
  backlinkId: string,
  contactEmail: string,
  contactName?: string,
) =>
  api<{ id: string }>(`${base}/seo/backlinks/${backlinkId}/outreach/start`, {
    method: "POST",
    body: { contactEmail, contactName },
  });
export const editOutreachEmail = (id: string, subject: string, body: string) =>
  api<void>(`${base}/seo/outreach/emails/${id}`, {
    method: "PUT",
    body: { subject, body },
  });
export const approveOutreachEmail = (id: string) =>
  api<{ sent: boolean }>(`${base}/seo/outreach/emails/${id}/approve`, {
    method: "POST",
  });
export const draftOutreachFollowUp = (id: string) =>
  api<{ id: string }>(`${base}/seo/outreach/${id}/follow-up`, {
    method: "POST",
  });
export const closeOutreach = (id: string, reason?: string) =>
  api<void>(`${base}/seo/outreach/${id}/close`, {
    method: "POST",
    body: { reason },
  });

// ---------- Review history ----------

export type Sentiment = "positive" | "neutral" | "negative" | "mixed";

export interface ReviewRecord {
  id: string;
  author: string;
  rating: number;
  text: string;
  when: string | null;
  publishedUtc: string | null;
  link: string | null;
  firstSeenUtc: string;
  isNew: boolean;
  sentiment: Sentiment | null;
  sentimentSource: string | null;
  replied: boolean;
  repliedUtc: string | null;
  repliedBy: string | null;
}

export interface ReviewPoint {
  day: string;
  rating: number;
  count: number;
}

export interface ReviewHistoryView {
  connected: boolean;
  trend: ReviewPoint[];
  latest: ReviewPoint | null;
  first: ReviewPoint | null;
  unreplied: number;
  reviews: ReviewRecord[];
  note: string;
}

export const getReviewHistory = (days: number) =>
  api<ReviewHistoryView>(`${base}/reviews/history?days=${days}`);
export const markReviewReplied = (id: string, replied: boolean) =>
  api<void>(`${base}/reviews/records/${id}/replied`, {
    method: "POST",
    body: { replied },
  });
export const labelReviewSentiment = () =>
  api<{ labelled: number; left: number }>(`${base}/reviews/records/sentiment`, {
    method: "POST",
  });
