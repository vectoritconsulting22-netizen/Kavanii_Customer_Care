// Types and calls for paid ads changes, ad spend APIs, landing page A/B tests and the strategy planner.
import { api } from "../api";

const base = "/api/marketing";

// ---------- Ad changes ----------

export type AdChangeKind = "negative-keyword" | "budget" | "pause";
export type AdChangeStatus = "proposed" | "applied" | "failed" | "rejected";

export interface AdChange {
  id: string;
  kind: AdChangeKind;
  kindLabel: string;
  campaignId: string;
  campaignName: string;
  target: string | null;
  before: string | null;
  after: string;
  dailyDelta: number | null;
  reason: string;
  evidence: string | null;
  monthlyEffect: number | null;
  status: AdChangeStatus;
  origin: "recommendation" | "manual";
  proposedBy: string;
  proposedUtc: string;
  decidedBy: string | null;
  decidedUtc: string | null;
  appliedUtc: string | null;
  result: string | null;
  error: string | null;
}

export interface AdsSettings {
  monthlyBudgetCap: number | null;
  minWastedSpend: number;
  minWastedClicks: number;
  autopilotNegativesPerDay: number;
  lookbackDays: number;
  refreshedUtc: string | null;
  refreshError: string | null;
  updatedBy: string | null;
  updatedUtc: string | null;
}

export interface AdsManagerView {
  connected: boolean;
  connection: string;
  mode: "advisory" | "approval" | "autopilot";
  stopped: boolean;
  stopReason: string | null;
  canManage: boolean;
  settings: AdsSettings;
  changes: AdChange[];
  spendApis: { platform: string; label: string; configured: boolean }[];
  notes: string[];
}

export interface AdsSettingsChange {
  monthlyBudgetCap?: number | null;
  clearCap?: boolean;
  minWastedSpend?: number;
  minWastedClicks?: number;
  autopilotNegativesPerDay?: number;
  lookbackDays?: number;
}

export interface AdSpendSync {
  platform: string;
  from: string;
  to: string;
  rows: number;
  campaigns: number;
  spend: number;
  replaced: number;
}

export const getAdsManager = (status?: string) =>
  api<AdsManagerView>(
    `${base}/ads/manager${status ? `?status=${encodeURIComponent(status)}` : ""}`,
  );
export const saveAdsSettings = (body: AdsSettingsChange) =>
  api<{ saved: boolean }>(`${base}/ads/settings`, { method: "PUT", body });
export const refreshAds = () =>
  api<{ proposed: number; autoApplied: number }>(`${base}/ads/refresh`, {
    method: "POST",
  });
export const proposeAdChange = (body: {
  kind: AdChangeKind;
  campaignId: string;
  searchTerm?: string;
  dailyBudget?: number;
  reason?: string;
}) => api<{ id: string }>(`${base}/ads/changes`, { method: "POST", body });
export const approveAdChange = (id: string) =>
  api<{ applied: boolean; message: string }>(
    `${base}/ads/changes/${id}/approve`,
    { method: "POST" },
  );
export const rejectAdChange = (id: string, reason?: string) =>
  api<{ rejected: boolean }>(
    `${base}/ads/changes/${id}/reject${reason ? `?reason=${encodeURIComponent(reason)}` : ""}`,
    { method: "POST" },
  );
export const syncAdSpend = (platform: string, days = 30) =>
  api<AdSpendSync>(`${base}/ads/spend/${platform}/sync?days=${days}`, {
    method: "POST",
  });

// ---------- A/B tests ----------

export type AbTestStatus = "draft" | "running" | "stopped" | "completed";

export interface AbTestSummary {
  id: string;
  name: string;
  slug: string;
  status: AbTestStatus;
  createdUtc: string;
  startedUtc: string | null;
  endedUtc: string | null;
  winnerKey: string | null;
  deployedUtc: string | null;
  variants: number;
  views: number;
  leader: string | null;
  summary: string;
}

export interface AbVariantStats {
  key: string;
  views: number;
  formStarts: number;
  conversions: number;
  rate: number;
  lift: number | null;
  z: number | null;
  pValue: number | null;
  significant: boolean;
  verdict: string;
}

export interface AbTestDetail {
  id: string;
  name: string;
  slug: string;
  hypothesis: string | null;
  status: AbTestStatus;
  createdBy: string;
  createdUtc: string;
  startedBy: string | null;
  startedUtc: string | null;
  endedUtc: string | null;
  winnerKey: string | null;
  deployedBy: string | null;
  deployedUtc: string | null;
  deployChangeUrl: string | null;
  error: string | null;
  variants: {
    key: string;
    name: string;
    title: string;
    description: string | null;
    body: string;
    path: string;
    publishedUrl: string | null;
    publishedChangeUrl: string | null;
    publishedUtc: string | null;
  }[];
  result: {
    variants: AbVariantStats[];
    winnerKey: string | null;
    enoughData: boolean;
    summary: string;
  };
  scriptTag: string | null;
  minViews: number;
  minConversions: number;
  alpha: number;
  notes: string[];
}

export interface AbVariantInput {
  name: string;
  title: string;
  description: string;
  body: string;
}

export const listAbTests = () => api<AbTestSummary[]>(`${base}/ab-tests`);
export const getAbTest = (id: string) =>
  api<AbTestDetail>(`${base}/ab-tests/${id}`);
export const createAbTest = (body: {
  name: string;
  slug: string;
  hypothesis: string;
  variants: AbVariantInput[];
}) => api<{ id: string }>(`${base}/ab-tests`, { method: "POST", body });
export const deleteAbTest = (id: string) =>
  api<{ deleted: boolean }>(`${base}/ab-tests/${id}`, { method: "DELETE" });
export const startAbTest = (id: string) =>
  api<{ started: boolean }>(`${base}/ab-tests/${id}/start`, { method: "POST" });
export const stopAbTest = (id: string) =>
  api<{ stopped: boolean }>(`${base}/ab-tests/${id}/stop`, { method: "POST" });
export const deployAbWinner = (id: string) =>
  api<{ deployed: boolean; winner: string; changeUrl: string | null }>(
    `${base}/ab-tests/${id}/deploy`,
    {
      method: "POST",
    },
  );

// ---------- Strategy ----------

export interface StrategyChannel {
  key: string;
  label: string;
  leads: number;
  customers: number;
  mrrCents: number;
  spend: number;
  cacDollars: number | null;
  roiPercent: number | null;
  leadShare: number;
  customerShare: number;
  spendShare: number;
}

export interface StrategySuggestion {
  key: string;
  title: string;
  explanation: string;
  evidence: string;
  monthlyAmount: number | null;
  confidence: "high" | "medium" | "low";
}

export interface StrategyView {
  from: string;
  to: string;
  days: number;
  totals: {
    customers: number;
    mrrCents: number;
    adSpend: number;
    cacDollars: number | null;
    roiPercent: number | null;
    unattributedCustomers: number;
  };
  channels: StrategyChannel[];
  campaigns: {
    key: string;
    label: string;
    leads: number;
    customers: number;
    mrrCents: number;
    adSpend: number;
    cacDollars: number | null;
  }[];
  spendByPlatform: { platform: string; spend: number }[];
  target: {
    targetCustomers: number;
    targetDate: string;
    activeCustomers: number;
    monthsLeft: number;
    neededPerMonth: number;
    atPacePerMonth: number;
    status: string;
  } | null;
  suggestions: StrategySuggestion[];
  notes: string[];
}

export interface CalendarEntry {
  date: string;
  kind: "content" | "campaign-start" | "campaign-end" | "ab-test";
  title: string;
  channel: string | null;
  status: string;
  link: string | null;
}

export const getStrategy = (from?: string, to?: string) =>
  api<StrategyView>(
    `${base}/strategy?${new URLSearchParams({ ...(from ? { from } : {}), ...(to ? { to } : {}) }).toString()}`,
  );
export const getCalendar = (month: string) =>
  api<{ month: string; entries: CalendarEntry[] }>(
    `${base}/strategy/calendar?month=${month}`,
  );
