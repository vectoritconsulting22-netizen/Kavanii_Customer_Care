// Automatic Google AI Overview / AI Mode checks (DataForSEO) and the backlink index (DataForSEO Backlinks).
import { api } from "../api";

export interface DataForSeoFeatureUsage {
  key: string;
  label: string;
  limitUsd: number | null;
  spentUsd: number;
  settingKey?: string;
}

export interface AiSource {
  domain: string;
  url: string;
  title: string | null;
}

export interface GoogleAiCheck {
  id: string;
  engine: string;
  sourceLabel: string;
  hasOverview: boolean;
  overviewText: string | null;
  sources: AiSource[];
  kavaniiMentioned: boolean;
  kavaniiCited: boolean;
  competitorsMentioned: string[];
  competitorsCited: string[];
  checkedUtc: string;
}

export interface GoogleAiWeek {
  week: string;
  checks: number;
  withOverview: number;
  ours: number;
  competitorAppearances: number;
  shareOfVoice: number | null;
  competitors: Record<string, number>;
}

export interface GoogleAiGap {
  domain: string;
  prompts: number;
  examplePrompts: string[];
  urls: string[];
  competitor: string | null;
  hasIdea: boolean;
}

export interface GoogleAiOverview {
  connected: boolean;
  status: string;
  note: string;
  nextRun: string;
  feature: DataForSeoFeatureUsage;
  lastCheckedUtc: string | null;
  duePrompts: number;
  trend: GoogleAiWeek[];
  prompts: {
    id: string;
    text: string;
    active: boolean;
    latest: GoogleAiCheck[];
  }[];
  gap: GoogleAiGap[];
  canCreateIdea: boolean;
}

const g = "/api/marketing/visibility/google";

export const getGoogleAi = () => api<GoogleAiOverview>(g);
export const checkGoogleAi = (promptId?: string) =>
  api<{ checked: number; skipped: number; message: string | null }>(
    `${g}/check`,
    { method: "POST", body: { promptId } },
  );
export const createGapIdea = (domain: string) =>
  api<{ id: string; title: string }>(`${g}/gap-idea`, {
    method: "POST",
    body: { domain },
  });

export interface BacklinkDomainRow {
  domain: string;
  rank: number | null;
  backlinks: number;
  spamScore: number | null;
  firstSeen: string | null;
  lostDate: string | null;
  tracked: boolean;
}

export interface BacklinkSnapshotRow {
  date: string;
  totalBacklinks: number;
  referringDomains: number;
  rank: number | null;
  spamScore: number | null;
  newDomains30: number | null;
  lostDomains30: number | null;
  fetchedUtc: string;
}

export interface BacklinkIndexData {
  connected: boolean;
  status: string;
  message: string | null;
  feature: DataForSeoFeatureUsage;
  siteId: string | null;
  host?: string;
  note?: string;
  reviewThreshold?: number;
  snapshots: BacklinkSnapshotRow[];
  latest:
    | (BacklinkSnapshotRow & {
        top: BacklinkDomainRow[];
        newest: BacklinkDomainRow[];
        lost: BacklinkDomainRow[];
        review: BacklinkDomainRow[];
      })
    | null;
}

const b = "/api/marketing/seo/backlink-index";

export const getBacklinkIndex = (siteId: string) =>
  api<BacklinkIndexData>(`${b}?siteId=${encodeURIComponent(siteId)}`);
export const takeBacklinkSnapshot = (siteId: string) =>
  api<{ date: string; referringDomains: number; totalBacklinks: number }>(
    `${b}/snapshot`,
    { method: "POST", body: { siteId } },
  );
export const getDisavow = (siteId: string) =>
  api<{ fileName: string; count: number; text: string }>(
    `${b}/disavow?siteId=${encodeURIComponent(siteId)}`,
  );
