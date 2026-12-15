// The ranking check on drafts and the internal link advice (/api/marketing/studio/items/{id}/ranking).
import { api } from "../api";

export interface RankingLine {
  key: string;
  label: string;
  ok: boolean;
  points: number;
  earned: number;
  detail: string;
}

export interface RankingFix {
  key: string;
  level: "high" | "medium" | "low";
  text: string;
  why: string;
}

export interface SerpPage {
  rank: number;
  url: string;
  domain: string;
  title: string | null;
  words: number | null;
  headings: number;
  faq: boolean;
  skipped: string | null;
}

export interface RankingCompare {
  pagesRead: number;
  pagesSkipped: number;
  medianWords: number | null;
  draftWords: number;
  topics: string[];
  missing: string[];
  faqPages: number;
  draftHasFaq: boolean;
  fetchedUtc: string;
  cached: boolean;
  pages: SerpPage[];
}

export interface RankingResult {
  score: number;
  keyword: string;
  comparisonUsed: boolean;
  comparisonNote: string | null;
  auto: boolean;
  checkedBy: string;
  checkedUtc: string;
  stale: boolean;
  itemVersion: number;
  checks: RankingLine[];
  fixes: RankingFix[];
  compare: RankingCompare | null;
}

export interface LinkAdvice {
  url: string;
  title: string;
  anchor: string;
  reason: string;
}

export interface RankingPanelData {
  supported: boolean;
  keyword: string | null;
  connected: boolean;
  comparisonsThisMonth: number;
  comparisonLimit: number;
  cacheDays: number;
  check: RankingResult | null;
  advice: {
    internalLinks: number;
    wanted: number;
    listed: string[];
    backlinks: LinkAdvice[];
    note: string;
  } | null;
  note: string;
}

const base = "/api/marketing/studio/items";

export const getRanking = (id: string) =>
  api<RankingPanelData>(`${base}/${id}/ranking`);
export const runRankingCheck = (id: string, keyword?: string) =>
  api<RankingPanelData>(`${base}/${id}/ranking-check`, {
    method: "POST",
    body: { keyword: keyword || null },
  });
