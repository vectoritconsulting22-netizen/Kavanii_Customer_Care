// Types and calls for the blog schedule (Growth → Campaigns & content → Blog schedule).
import { api } from '../api';

const base = '/api/marketing/blog';

export type BlogDay = 'mon' | 'tue' | 'wed' | 'thu' | 'fri' | 'sat' | 'sun';
export type BlogCadence = 'weekly' | 'fortnightly' | 'monthly';
export type BlogImageMode = 'ai' | 'default' | 'none';
export type BlogSlotState =
  | 'planned'
  | 'needs-attention'
  | 'to-review'
  | 'rejected'
  | 'approved'
  | 'waiting'
  | 'publishing'
  | 'published'
  | 'publish-failed'
  | 'skipped'
  | 'missed'
  | 'cancelled';
export type BlogTopicStatus = 'suggested' | 'accepted' | 'used' | 'rejected';

export interface BlogSettings {
  enabled: boolean;
  paused: boolean;
  programId: string | null;
  days: BlogDay[];
  time: string;
  cadence: BlogCadence;
  leadDays: number;
  reminderDays: number;
  imageMode: BlogImageMode;
  monthlyCap: number;
  reminderEmails: string | null;
  websitePostsCheckedUtc: string | null;
  websitePosts: number;
}

export interface BlogCheck {
  key: string;
  ok: boolean;
  label: string;
  fix: string | null;
  link: string | null;
}

export interface BlogTopicRef {
  id: string;
  title: string;
  keyword: string | null;
}

export interface BlogSlot {
  id: string;
  slotUtc: string;
  local: string;
  state: BlogSlotState;
  skipped: boolean;
  missed: boolean;
  movedToSlotId: string | null;
  attempts: number;
  lastError: string | null;
  draftedUtc: string | null;
  reminderSentUtc: string | null;
  draftsFrom: string;
  topic: BlogTopicRef | null;
  item: {
    id: string;
    status: string;
    title: string | null;
    publishedUrl: string | null;
    publishError: string | null;
    approvedByName: string | null;
    scheduledUtc: string | null;
    ranking: { score: number; comparisonUsed: boolean; stale: boolean } | null;
  } | null;
}

export interface BlogOverview {
  settings: BlogSettings;
  campaign: { id: string; name: string; status: string; paused: boolean; ready: boolean; reason: string | null } | null;
  checklist: BlogCheck[];
  draftsThisMonth: number;
  acceptedTopics: number;
  imagesConfigured: boolean;
  aiConfigured: boolean;
  canManage: boolean;
  slots: { slot: BlogSlot; nextTopic: BlogTopicRef | null }[];
}

export interface BlogTopic {
  id: string;
  title: string;
  keyword: string | null;
  notes: string | null;
  source: 'staff' | 'ai';
  status: BlogTopicStatus;
  position: number;
  similarTo: string | null;
  why: string | null;
  createdBy: string;
  decidedBy: string | null;
  decidedUtc: string | null;
  createdUtc: string;
  pinnedTo: string | null;
}

export interface BlogTopicList {
  status: BlogTopicStatus;
  counts: Record<BlogTopicStatus, number>;
  items: BlogTopic[];
}

export interface BlogSettingsBody {
  days: BlogDay[];
  time: string;
  cadence: BlogCadence;
  leadDays: number;
  reminderDays: number;
  imageMode: BlogImageMode;
  monthlyCap: number;
  reminderEmails: string;
  paused: boolean;
}

export const getBlog = () => api<BlogOverview>(base);
export const saveBlogSettings = (body: BlogSettingsBody) =>
  api<{ saved: boolean }>(`${base}/settings`, { method: 'PUT', body });
export const skipBlogSlot = (id: string, skip: boolean) =>
  api<unknown>(`${base}/slots/${id}/${skip ? 'skip' : 'unskip'}`, { method: 'POST' });
export const pinBlogTopic = (slotId: string, topicId: string | null) =>
  api<unknown>(`${base}/slots/${slotId}/topic`, { method: 'PUT', body: { topicId } });
export const draftBlogSlotNow = (id: string) =>
  api<{ id: string; itemId: string }>(`${base}/slots/${id}/draft-now`, { method: 'POST' });

export const getBlogTopics = (status: BlogTopicStatus) => api<BlogTopicList>(`${base}/topics?status=${status}`);
export const addBlogTopic = (body: { title: string; keyword: string; notes: string }) =>
  api<BlogTopic>(`${base}/topics`, { method: 'POST', body });
export const updateBlogTopic = (id: string, body: { title: string; keyword: string; notes: string }) =>
  api<BlogTopic>(`${base}/topics/${id}`, { method: 'PUT', body });
export const decideBlogTopic = (id: string, accept: boolean) =>
  api<BlogTopic>(`${base}/topics/${id}/${accept ? 'accept' : 'reject'}`, { method: 'POST' });
export const reorderBlogTopics = (ids: string[]) =>
  api<unknown>(`${base}/topics/reorder`, { method: 'POST', body: { ids } });
export const suggestBlogTopics = () =>
  api<{ created: number; message: string | null }>(`${base}/topics/suggest`, { method: 'POST' });

export const dayLabels: Record<BlogDay, string> = {
  mon: 'Mon',
  tue: 'Tue',
  wed: 'Wed',
  thu: 'Thu',
  fri: 'Fri',
  sat: 'Sat',
  sun: 'Sun',
};

export const slotStateLabels: Record<BlogSlotState, { label: string; tone: 'ok' | 'warn' | 'bad' | 'neutral' | 'info' }> = {
  planned: { label: 'Planned', tone: 'neutral' },
  'needs-attention': { label: 'Needs attention', tone: 'warn' },
  'to-review': { label: 'To review', tone: 'info' },
  rejected: { label: 'Rejected: needs work', tone: 'warn' },
  approved: { label: 'Approved', tone: 'ok' },
  waiting: { label: 'Approved, waiting to publish', tone: 'warn' },
  publishing: { label: 'Publishing', tone: 'info' },
  published: { label: 'Published', tone: 'ok' },
  'publish-failed': { label: 'Publish failed', tone: 'bad' },
  skipped: { label: 'Skipped', tone: 'neutral' },
  missed: { label: 'Missed', tone: 'bad' },
  cancelled: { label: 'Cancelled', tone: 'neutral' },
};
