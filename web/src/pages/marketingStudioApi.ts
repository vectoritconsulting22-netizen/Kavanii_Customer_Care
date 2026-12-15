// Types and calls for the Campaign Studio and Media library (/api/marketing/programs, /studio, /media).
import { api, ApiError } from '../api';

const base = '/api/marketing';

export const studioChannels = [
  'linkedin',
  'facebook',
  'instagram',
  'email',
  'landing-page',
  'ads',
  'seo-article',
  'sms',
] as const;
export type StudioChannel = (typeof studioChannels)[number];

export const studioChannelLabels: Record<StudioChannel, string> = {
  linkedin: 'LinkedIn',
  facebook: 'Facebook',
  instagram: 'Instagram',
  email: 'Email',
  'landing-page': 'Landing page',
  ads: 'Search ad',
  'seo-article': 'SEO article',
  sms: 'SMS',
};

export type ProgramStatus = 'draft' | 'submitted' | 'approved' | 'rejected' | 'archived';
export type ProgramDisplayStatus = ProgramStatus | 'paused';

export const programStatusLabels: Record<ProgramDisplayStatus, string> = {
  draft: 'Draft',
  submitted: 'Waiting for approval',
  approved: 'Approved',
  rejected: 'Rejected',
  archived: 'Archived',
  paused: 'Paused',
};

export const programTone: Record<ProgramDisplayStatus, string> = {
  draft: 'neutral',
  submitted: 'info',
  approved: 'ok',
  rejected: 'bad',
  archived: 'neutral',
  paused: 'warn',
};

export interface Program {
  id: string;
  name: string;
  objective: string | null;
  offer: string | null;
  audience: string | null;
  budget: number | null;
  startDate: string | null;
  endDate: string | null;
  targetConversion: string | null;
  callToAction: string | null;
  landingUrl: string | null;
  ownerId: string | null;
  ownerName: string | null;
  channels: StudioChannel[];
  status: ProgramStatus;
  paused: boolean;
  pausedReason: string | null;
  displayStatus: ProgramDisplayStatus;
  imageId: string | null;
  imageUrl: string | null;
  submittedByName: string | null;
  submittedUtc: string | null;
  approvedByName: string | null;
  approvedUtc: string | null;
  rejectedReason: string | null;
  slug: string;
  createdBy: string;
  createdUtc: string;
  updatedUtc: string;
  itemCounts: Record<string, number>;
  contentMode: ContentMode | null;
  plan: string | null;
  imagePrompt: string | null;
  aiDrafted: boolean;
}

/** How a campaign's content is made. */
export type ContentMode = 'ai-full' | 'ai-text' | 'manual';

export const contentModes: { id: ContentMode; title: string; text: string }[] = [
  {
    id: 'ai-full',
    title: 'Fully AI',
    text: 'AI writes the copy for every channel and makes the graphic. You review and approve everything.',
  },
  {
    id: 'ai-text',
    title: 'Your graphics, AI copy',
    text: 'You supply the graphic from the media library; AI writes the copy around it.',
  },
  {
    id: 'manual',
    title: 'Fully manual',
    text: 'You write the copy and bring the graphic. No AI is used.',
  },
];

export const contentModeLabels: Record<ContentMode, string> = {
  'ai-full': 'Fully AI',
  'ai-text': 'Your graphics, AI copy',
  manual: 'Fully manual',
};

export interface ProgramAiDraftInput {
  goal: string;
  channels?: StudioChannel[];
  budget?: number | null;
  startDate?: string | null;
  endDate?: string | null;
  landingUrl?: string | null;
  contentMode?: ContentMode | null;
}

export interface ProgramInput {
  name: string;
  objective?: string | null;
  offer?: string | null;
  audience?: string | null;
  budget?: number | null;
  startDate?: string | null;
  endDate?: string | null;
  targetConversion?: string | null;
  callToAction?: string | null;
  landingUrl?: string | null;
  ownerId?: string | null;
  channels: StudioChannel[];
  contentMode?: ContentMode | null;
  plan?: string | null;
  imagePrompt?: string | null;
}

export type ItemStatus = 'draft' | 'in-review' | 'approved' | 'rejected' | 'queued' | 'cancelled';

export const itemStatusLabels: Record<ItemStatus, string> = {
  draft: 'Draft',
  'in-review': 'In review',
  approved: 'Approved',
  rejected: 'Changes asked for',
  queued: 'Queued (simulated)',
  cancelled: 'Cancelled',
};

export const itemTone: Record<ItemStatus, string> = {
  draft: 'neutral',
  'in-review': 'info',
  approved: 'ok',
  rejected: 'bad',
  queued: 'ok',
  cancelled: 'neutral',
};

export type Mode = 'user' | 'hybrid' | 'full-ai';
export const modeLabels: Record<Mode, string> = { user: 'Written by you', hybrid: 'Hybrid', 'full-ai': 'Full AI' };

export interface StudioItemSummary {
  id: string;
  programId: string;
  programName: string;
  channel: StudioChannel;
  mode: Mode;
  copySource: 'user' | 'ai';
  imageSource: 'user' | 'ai' | 'default' | 'none';
  headline: string | null;
  snippet: string | null;
  status: ItemStatus;
  version: number;
  imageId: string | null;
  imageUrl: string | null;
  imageAlt: string | null;
  errors: number;
  warnings: number;
  scheduledUtc: string | null;
  queuedUtc: string | null;
  updatedUtc: string;
}

export interface ProgramDetail {
  campaign: Program;
  items: StudioItemSummary[];
  canApprove: boolean;
  approveBlockedReason: string | null;
  gate: { allowed: boolean; reason: string | null };
}

export interface StudioCheck {
  id: string;
  level: 'error' | 'warning';
  message: string;
}

export interface ItemFields {
  channel?: StudioChannel;
  headline?: string | null;
  body?: string | null;
  shortBody?: string | null;
  hashtags?: string | null;
  cta?: string | null;
  landingUrl?: string | null;
  targetKeyword?: string | null;
  pageTitle?: string | null;
  metaDescription?: string | null;
  headings?: string | null;
  internalLinks?: string | null;
  paid?: boolean;
}

export interface Serp {
  title: string;
  displayUrl: string;
  description: string;
}

export interface Limits {
  headline: number;
  body: number;
  shortBody: number;
  softBody: number;
}

export interface StudioSnapshot extends ItemFields {
  imageId: string | null;
  imageSource: string;
  copySource: string;
  status: string;
}

export interface StudioItemDetail {
  item: ItemFields & {
    id: string;
    programId: string;
    channel: StudioChannel;
    mode: Mode;
    copySource: 'user' | 'ai';
    imageSource: 'user' | 'ai' | 'default' | 'none';
    aiSuggest: boolean;
    aiSuggestion: string | null;
    paid: boolean;
    imageId: string | null;
    imageUrl: string | null;
    imageAlt: string | null;
    status: ItemStatus;
    version: number;
    submittedByName: string | null;
    approvedByName: string | null;
    approvedUtc: string | null;
    rejectedReason: string | null;
    scheduledUtc: string | null;
    queuedUtc: string | null;
    queuedBy: string | null;
    /** Where it went (website, or LinkedIn, Facebook or Instagram), or why it didn't. */
    publishedUrl: string | null;
    publishedChangeUrl: string | null;
    publishedUtc: string | null;
    publishError: string | null;
    publishesToWebsite: boolean;
    createdBy: string;
    updatedUtc: string;
  };
  campaign: {
    id: string;
    name: string;
    status: ProgramStatus;
    paused: boolean;
    displayStatus: ProgramDisplayStatus;
    landingUrl: string | null;
    callToAction: string | null;
    channels: StudioChannel[];
  };
  checks: StudioCheck[];
  hasErrors: boolean;
  trackedLink: string | null;
  utm: { source: string; medium: string; campaign: string; content: string };
  serp: Serp | null;
  limits: Limits;
  versions: { version: number; kind: string; createdBy: string; createdUtc: string; snapshot: StudioSnapshot }[];
  canApprove: boolean;
  approveBlockedReason: string | null;
  canQueue: boolean;
  queueBlockedReason: string | null;
}

export interface CheckResult {
  checks: StudioCheck[];
  hasErrors: boolean;
  trackedLink: string | null;
  serp: Serp | null;
  limits: Limits;
}

export interface PackageInput {
  copySource: 'user' | 'ai';
  imageSource: 'user' | 'ai' | 'default' | 'none';
  imageId?: string | null;
  imagePrompt?: string | null;
  imageAltText?: string | null;
  aiSuggest: boolean;
  channels?: StudioChannel[];
  items?: ItemFields[];
}

export interface StudioSettings {
  disclaimer: string | null;
  forbiddenTerms: string | null;
  maxHashtags: number;
  defaultImageId: string | null;
  updatedBy: string | null;
  updatedUtc: string | null;
  claimWords: string[];
  limits: Record<StudioChannel, Limits>;
  aiConfigured: boolean;
  imageGenerator: { configured: boolean; sample: boolean; message: string; missingSettings: string[] };
}

export interface MediaImage {
  id: string;
  fileName: string;
  contentType: string;
  sizeBytes: number;
  width: number | null;
  height: number | null;
  altText: string;
  source: 'upload' | 'ai' | 'default';
  isSample: boolean;
  prompt: string | null;
  isDefault: boolean;
  isBuiltIn: boolean;
  usedBy: number;
  url: string;
  createdBy: string;
  createdUtc: string;
}

export interface MediaUsage {
  kind: 'campaign' | 'content';
  id: string;
  programId: string;
  programName: string;
  channel: StudioChannel | null;
  status: string | null;
  label: string;
}

// ---------- Campaigns ----------

export const getPrograms = (status?: string) =>
  api<{ items: Program[] }>(`${base}/programs${status ? `?status=${encodeURIComponent(status)}` : ''}`);
export const getProgram = (id: string) => api<ProgramDetail>(`${base}/programs/${id}`);
export const createProgram = (input: ProgramInput) =>
  api<ProgramDetail>(`${base}/programs`, { method: 'POST', body: input });
/** AI drafts the brief and plan from a goal; saved as a draft that still needs approval. */
export const draftProgramWithAi = (input: ProgramAiDraftInput) =>
  api<ProgramDetail>(`${base}/programs/ai-draft`, { method: 'POST', body: input });
export const updateProgram = (id: string, input: ProgramInput) =>
  api<ProgramDetail>(`${base}/programs/${id}`, { method: 'PUT', body: input });
export const programAction = (
  id: string,
  action: 'submit' | 'approve' | 'reject' | 'pause' | 'resume' | 'archive',
  reason?: string,
) =>
  api<ProgramDetail>(`${base}/programs/${id}/${action}`, {
    method: 'POST',
    body: reason !== undefined ? { reason } : undefined,
  });
export const setProgramImage = (id: string, imageId: string | null) =>
  api<ProgramDetail>(`${base}/programs/${id}/image`, { method: 'PUT', body: { imageId } });
export const createPackage = (id: string, input: PackageInput) =>
  api<{ detail: ProgramDetail; note: string | null }>(`${base}/programs/${id}/package`, {
    method: 'POST',
    body: input,
  });
export const packageAction = (id: string, action: 'submit' | 'approve' | 'reject', reason?: string) =>
  api<ProgramDetail>(`${base}/programs/${id}/package/${action}`, {
    method: 'POST',
    body: reason !== undefined ? { reason } : undefined,
  });

// ---------- Content ----------

export const getStudioItems = (q: { programId?: string; status?: string; channel?: string }) => {
  const p = new URLSearchParams();
  for (const [k, v] of Object.entries(q)) if (v) p.set(k, v);
  return api<{ items: StudioItemSummary[] }>(`${base}/studio/items?${p.toString()}`);
};
export interface StudioItemSchema {
  applies: boolean;
  enabled?: boolean;
  valid?: boolean;
  problems?: string[];
  json?: string | null;
}

export const getStudioItemSchema = (id: string) => api<StudioItemSchema>(`${base}/studio/items/${id}/schema`);

export const getStudioItem = (id: string) => api<StudioItemDetail>(`${base}/studio/items/${id}`);
export const updateStudioItem = (id: string, fields: ItemFields) =>
  api<StudioItemDetail>(`${base}/studio/items/${id}`, { method: 'PUT', body: fields });
export const setStudioItemImage = (id: string, imageId: string | null) =>
  api<StudioItemDetail>(`${base}/studio/items/${id}/image`, { method: 'PUT', body: { imageId } });
export const studioItemAction = (
  id: string,
  action: 'submit' | 'approve' | 'reject' | 'regenerate' | 'suggest',
  reason?: string,
) =>
  api<StudioItemDetail>(`${base}/studio/items/${id}/${action}`, {
    method: 'POST',
    body: reason !== undefined ? { reason } : undefined,
  });
export const scheduleStudioItem = (id: string, scheduledUtc: string | null) =>
  api<StudioItemDetail>(`${base}/studio/items/${id}/schedule`, { method: 'POST', body: { scheduledUtc } });
export const queueStudioItem = (id: string) =>
  api<{ detail: StudioItemDetail; message: string }>(`${base}/studio/items/${id}/queue`, { method: 'POST' });
/** Retries a queued blog post or landing page on the website (GitHub). */
export const publishStudioItem = (id: string) =>
  api<{ detail: StudioItemDetail; message: string }>(`${base}/studio/items/${id}/publish`, { method: 'POST' });
/** Posting by hand on LinkedIn, Facebook or Instagram: the exact words, the graphic and where to post. */
export interface PostKit {
  channel: StudioChannel;
  label: string;
  text: string;
  link: string | null;
  title: string | null;
  imageUrl: string | null;
  imageAlt: string | null;
  imageFileName: string | null;
  openUrl: string;
  connected: boolean;
  limit: Limits;
  warnings: string[];
  canPost: boolean;
  blockedReason: string | null;
  posted: boolean;
  postedByHand: boolean;
  postedUrl: string | null;
  postedUtc: string | null;
}
export const getPostKit = (id: string) => api<PostKit>(`${base}/studio/items/${id}/post-kit`);
/** Records that a person posted the item themselves (or corrects the link of a hand-posted record). */
export const markStudioItemPosted = (id: string, url: string) =>
  api<{ detail: StudioItemDetail; message: string }>(`${base}/studio/items/${id}/mark-posted`, {
    method: 'POST',
    body: { url },
  });
export const unmarkStudioItemPosted = (id: string) =>
  api<{ detail: StudioItemDetail; message: string }>(`${base}/studio/items/${id}/unmark-posted`, { method: 'POST' });
export const checkDraft = (programId: string, item: ItemFields, imageId?: string | null) =>
  api<CheckResult>(`${base}/studio/check`, { method: 'POST', body: { programId, imageId, item } });

export const getStudioSettings = () => api<StudioSettings>(`${base}/studio/settings`);
export const updateStudioSettings = (s: {
  disclaimer: string | null;
  forbiddenTerms: string | null;
  maxHashtags: number;
}) => api<StudioSettings>(`${base}/studio/settings`, { method: 'PUT', body: s });

// ---------- Media ----------

export const getMedia = () => api<{ items: MediaImage[] }>(`${base}/media`);
export const getMediaDetail = (id: string) => api<{ image: MediaImage; usage: MediaUsage[] }>(`${base}/media/${id}`);
export const getDefaultImage = () => api<{ image: MediaImage }>(`${base}/media/default`);
export const setDefaultImage = (imageId: string) =>
  api<{ image: MediaImage }>(`${base}/media/default`, { method: 'POST', body: { imageId } });
export const resetDefaultImage = () => api<{ image: MediaImage }>(`${base}/media/default/reset`, { method: 'POST' });
export const updateMediaAlt = (id: string, altText: string) =>
  api<{ image: MediaImage; usage: MediaUsage[] }>(`${base}/media/${id}`, { method: 'PUT', body: { altText } });
export const deleteMedia = (id: string) => api<void>(`${base}/media/${id}`, { method: 'DELETE' });
export const generateMedia = (prompt: string, altText?: string) =>
  api<{ image: MediaImage; usage: MediaUsage[] }>(`${base}/media/generate`, {
    method: 'POST',
    body: { prompt, altText },
  });

export const maxUploadBytes = 5 * 1024 * 1024;
export const allowedImageTypes = ['image/png', 'image/jpeg', 'image/gif', 'image/webp'];

/** Sends the file's bytes as the request body (the server decides the type from the bytes, not from this). */
export async function uploadMedia(
  file: File,
  altText: string,
): Promise<{ image: MediaImage; duplicate: boolean; message: string | null }> {
  const response = await fetch(
    `${base}/media?alt=${encodeURIComponent(altText)}&name=${encodeURIComponent(file.name)}`,
    {
      method: 'POST',
      credentials: 'same-origin',
      headers: {
        Accept: 'application/json',
        'X-Requested-With': 'backoffice',
        'Content-Type': 'application/octet-stream',
      },
      body: file,
    },
  );
  const text = await response.text();
  const json = text ? (JSON.parse(text) as Record<string, unknown>) : {};
  if (!response.ok) {
    throw new ApiError(
      response.status,
      (json.title as string) ?? 'The upload didn’t work. Try again.',
      (json.code as string) ?? null,
    );
  }
  return json as unknown as { image: MediaImage; duplicate: boolean; message: string | null };
}

/** The 409 "checks_failed"/"in_use" answers carry extra detail. */
export function problemCode(error: unknown): string | null {
  return error instanceof ApiError ? error.code : null;
}
