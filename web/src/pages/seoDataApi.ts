// DataForSEO: keyword metrics, true Google ranks in Australia by device, competitor keywords and the backlink gap.
import { api } from '../api';

const base = '/api/marketing/seo/data';

export type Device = 'desktop' | 'mobile';

export interface KeywordMetric {
  searchVolume: number | null;
  cpc: number | null;
  competition: string | null;
  competitionIndex: number | null;
  difficulty: number | null;
  intent: string | null;
  source: string;
  fetchedUtc: string;
  monthly: { month: string; volume: number }[] | null;
}

export interface RankCompetitor {
  domain: string;
  rank: number | null;
  tracked: boolean;
}

export interface LatestRank {
  date: string;
  rank: number | null;
  rankAbsolute: number | null;
  url: string | null;
  features: string[];
  competitors: RankCompetitor[];
  checkedUtc: string;
}

export interface TrackedKeywordData {
  id: string;
  keyword: string;
  targetPage: string | null;
  /** Search Console average position: a different, averaged figure. */
  gscPosition: number | null;
  metric: KeywordMetric | null;
  desktop: LatestRank | null;
  mobile: LatestRank | null;
  history: { date: string; device: Device; rank: number | null }[];
}

export interface KeywordCluster {
  name: string;
  keywords: string[];
  volume: number | null;
  intent: string | null;
}

export interface SeoData {
  connected: boolean;
  status: string;
  budgetUsd: number;
  spentUsd: number;
  /** Monthly limit and spend for each DataForSEO feature. */
  features: { key: string; label: string; limitUsd: number | null; spentUsd: number }[];
  rankChecks: number;
  maxRankChecks: number;
  rankNote: string;
  clusterNote: string;
  keywords: TrackedKeywordData[];
  suggestions: { keyword: string; metric: KeywordMetric | null }[];
  clusters: KeywordCluster[];
}

export interface RankRunResult {
  checked: number;
  skipped: number;
  message: string | null;
}

export interface CompetitorSummary {
  id: string;
  name: string;
  domain: string | null;
  keywords: number;
  fetchedUtc: string | null;
}

export interface CompetitorKeywordRow {
  keyword: string;
  rank: number | null;
  url: string | null;
  searchVolume: number | null;
  cpc: number | null;
  fetchedUtc: string;
  tracked: boolean;
}

export interface GapIdea {
  id: string;
  siteId: string;
  domain: string | null;
  title: string;
  guidance: string | null;
  status: string;
  createdUtc: string;
}

export const getSeoData = () => api<SeoData>(base);
export const refreshSeoMetrics = () => api<{ updated: number }>(`${base}/metrics/refresh`, { method: 'POST' });
export const refreshSeoRanks = (keywordId?: string) =>
  api<RankRunResult>(`${base}/ranks/refresh`, {
    method: 'POST',
    body: { keywordId: keywordId ?? null },
  });
export const getSeoDataCompetitors = () => api<{ items: CompetitorSummary[] }>(`${base}/competitors`);
export const getCompetitorKeywords = (id: string) =>
  api<{ items: CompetitorKeywordRow[] }>(`${base}/competitors/${id}/keywords`);
export const refreshCompetitorKeywords = (id: string) =>
  api<{ keywords: number }>(`${base}/competitors/${id}/keywords/refresh`, {
    method: 'POST',
  });
export const getBacklinkGap = () => api<{ items: GapIdea[] }>(`${base}/backlink-gap`);
export const runBacklinkGap = (siteId?: string) =>
  api<{ added: number }>(`${base}/backlink-gap`, {
    method: 'POST',
    body: { siteId: siteId ?? null },
  });
