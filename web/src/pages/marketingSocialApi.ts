// Types and calls for social publishing (LinkedIn, Facebook, Instagram) and its comment inbox, Google Business
// Profile, and AI visibility signals (AI referrals, AI crawlers, llms.txt, answer trends).
import { api } from "../api";

const base = "/api/marketing";

// ---------- Social ----------

export interface SocialNetwork {
  channel: "linkedin" | "facebook" | "instagram";
  label: string;
  connected: boolean;
  missing: string[];
  note: string | null;
}

export type SocialPostState = "posted" | "posted-by-hand" | "waiting" | "simulated" | "failed";

export interface SocialPost {
  id: string;
  programId: string;
  channel: string;
  headline: string | null;
  scheduledUtc: string | null;
  queuedUtc: string | null;
  queuedBy: string | null;
  publishedUrl: string | null;
  publishedUtc: string | null;
  publishError: string | null;
  state: SocialPostState;
  platformPostId: string | null;
  attempts: number;
}

export interface SocialOverview {
  networks: SocialNetwork[];
  mode: string;
  stopped: string | null;
  posts: SocialPost[];
  canManage: boolean;
}

export type ReplyStatus = "none" | "draft" | "sent" | "dismissed";

export interface SocialComment {
  id: string;
  channel: string;
  author: string | null;
  text: string;
  commentedUtc: string | null;
  replyStatus: ReplyStatus;
  replyDraft: string | null;
  draftedBy: string | null;
  draftFromAi: boolean;
  repliedBy: string | null;
  repliedUtc: string | null;
  replyError: string | null;
  postUrl: string | null;
  postHeadline: string | null;
}

export interface SocialInbox {
  lastChecked: string | null;
  note: string;
  items: SocialComment[];
}

export const getSocial = () => api<SocialOverview>(`${base}/social`);
export const getSocialInbox = (status: "open" | "done" | "all") =>
  api<SocialInbox>(`${base}/social/inbox?status=${status}`);
export const refreshSocialInbox = () =>
  api<{
    added: number;
    checkedPosts: number;
    errors: string[];
    message: string;
  }>(`${base}/social/inbox/refresh`, {
    method: "POST",
  });
export const draftSocialReply = (id: string, text: string) =>
  api<SocialComment>(`${base}/social/inbox/${id}/draft`, {
    method: "PUT",
    body: { text },
  });
export const suggestSocialReply = (id: string) =>
  api<SocialComment>(`${base}/social/inbox/${id}/suggest`, { method: "POST" });
export const sendSocialReply = (id: string) =>
  api<{ message: string }>(`${base}/social/inbox/${id}/send`, {
    method: "POST",
  });
export const dismissSocialComment = (id: string) =>
  api<SocialComment>(`${base}/social/inbox/${id}/dismiss`, { method: "POST" });
/** Retries a failed or simulated post (the studio's "Publish again"). */
export const publishSocialAgain = (itemId: string) =>
  api<{ message: string }>(`${base}/studio/items/${itemId}/publish`, {
    method: "POST",
  });

// ---------- Google Business Profile ----------

export interface LocalPost {
  id: string;
  location: string;
  summary: string;
  actionType: string | null;
  actionUrl: string | null;
  status: "draft" | "approved" | "published" | "failed";
  createdBy: string;
  createdUtc: string;
  approvedBy: string | null;
  approvedUtc: string | null;
  publishedBy: string | null;
  publishedUtc: string | null;
  url: string | null;
  error: string | null;
}

export interface LocalReview {
  id: string;
  reviewer: string | null;
  starRating: number | null;
  comment: string | null;
  reviewedUtc: string | null;
  existingReply: string | null;
  replyDraft: string | null;
  replyStatus: "draft" | "approved" | "sent" | "failed" | null;
  draftedBy: string | null;
  draftFromAi: boolean;
  approvedBy: string | null;
  sentBy: string | null;
  sentUtc: string | null;
  error: string | null;
  mayApprove: boolean;
}

export interface LocalOverview {
  eligible: boolean;
  eligibilityNote: string;
  connection: {
    name: string;
    connected: boolean;
    missingSettings: string[];
    message: string;
  };
  location: string | null;
  stopped: string | null;
  localRank: { available: boolean; source: string | null; note: string };
  posts: LocalPost[];
  reviews: LocalReview[];
  actionTypes: string[];
  canManage: boolean;
}

export interface LocalMetrics {
  location: string;
  start: string;
  end: string;
  metrics: {
    metric: string;
    label: string;
    total: number;
    daily: { date: string; value: number }[];
  }[];
}

export const getLocal = () => api<LocalOverview>(`${base}/local`);
export const getLocalMetrics = (days: number) =>
  api<LocalMetrics>(`${base}/local/metrics?days=${days}`);
export const refreshLocalReviews = () =>
  api<{ total: number; added: number; message: string }>(
    `${base}/local/reviews/refresh`,
    { method: "POST" },
  );
export const draftLocalReply = (id: string, text: string) =>
  api<LocalReview>(`${base}/local/reviews/${id}/draft`, {
    method: "PUT",
    body: { text },
  });
export const suggestLocalReply = (id: string) =>
  api<LocalReview>(`${base}/local/reviews/${id}/suggest`, { method: "POST" });
export const approveLocalReply = (id: string) =>
  api<LocalReview>(`${base}/local/reviews/${id}/approve`, { method: "POST" });
export const sendLocalReply = (id: string) =>
  api<LocalReview>(`${base}/local/reviews/${id}/send`, { method: "POST" });
export const createLocalPost = (post: {
  summary: string;
  actionType: string | null;
  actionUrl: string | null;
}) => api<LocalPost>(`${base}/local/posts`, { method: "POST", body: post });
export const approveLocalPost = (id: string) =>
  api<LocalPost>(`${base}/local/posts/${id}/approve`, { method: "POST" });
export const publishLocalPost = (id: string) =>
  api<LocalPost>(`${base}/local/posts/${id}/publish`, { method: "POST" });
export const deleteLocalPost = (id: string) =>
  api<unknown>(`${base}/local/posts/${id}`, { method: "DELETE" });

// ---------- AI visibility signals ----------

export interface CrawlerRow {
  bot: string;
  owner: string;
  purpose: string;
  answers: boolean;
  results: {
    siteUrl: string;
    allowed: boolean | null;
    namedGroup: boolean;
    detail: string | null;
    checkedUtc: string;
  }[];
}

export interface LlmsDraft {
  id: string;
  body: string;
  status: "draft" | "approved" | "published" | "failed";
  editedBy: string;
  updatedUtc: string;
  approvedBy: string | null;
  publishedBy: string | null;
  publishedUtc: string | null;
  changeUrl: string | null;
  error: string | null;
  mayApprove: boolean;
}

export interface AiSignals {
  crawlers: CrawlerRow[];
  sites: string[];
  llms: { path: string; websiteConnected: boolean; drafts: LlmsDraft[] };
  answers: {
    weeks: { week: string; checks: number; mentioned: number; rate: number }[];
    engines: {
      engine: string;
      checks: number;
      mentioned: number;
      rate: number;
      lastCheckedUtc: string;
    }[];
    competitors: { name: string; mentions: number }[];
    total: number;
    note: string;
  };
  canManage: boolean;
  canPublish: boolean;
}

export interface AiReferrals {
  days: number;
  total: number;
  sources: {
    source: string;
    assistant: string;
    sessions: number;
    users: number;
    keyEvents: number;
  }[];
  weekly: { week: string; assistant: string; sessions: number }[];
  note: string;
}

export const getAiSignals = () => api<AiSignals>(`${base}/visibility/ai`);
export const getAiReferrals = (days: number) =>
  api<AiReferrals>(`${base}/visibility/ai/referrals?days=${days}`);
export const checkAiCrawlers = (url?: string) =>
  api<unknown>(`${base}/visibility/ai/crawlers/check`, {
    method: "POST",
    body: url ? { url } : {},
  });
export const saveLlms = (body?: string) =>
  api<LlmsDraft>(`${base}/visibility/ai/llms`, {
    method: "POST",
    body: body ? { body } : {},
  });
export const approveLlms = (id: string) =>
  api<LlmsDraft>(`${base}/visibility/ai/llms/${id}/approve`, {
    method: "POST",
  });
export const publishLlms = (id: string) =>
  api<LlmsDraft>(`${base}/visibility/ai/llms/${id}/publish`, {
    method: "POST",
  });
