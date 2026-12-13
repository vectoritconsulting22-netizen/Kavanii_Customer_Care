// Types and calls for the strategy scorecard (KPIs, cost ledger, channel plan, roadmap, gates), satisfaction (NPS),
// partners, practice migrations and ad-platform conversion feedback.
import { api } from '../api';

const base = '/api/marketing';

// ---------- Scorecard ----------

export type KpiStatus = 'met' | 'close' | 'off' | 'no-data';
export type KpiUnit = 'count' | 'money' | 'percent' | 'months' | 'score';

export interface ScorecardPoint {
  month: string;
  label: string;
  partial: boolean;
  value: number | null;
}

export interface ScorecardKpi {
  key: string;
  label: string;
  unit: KpiUnit;
  direction: 'up' | 'down';
  target: number | null;
  actual: number | null;
  status: KpiStatus;
  window: string;
  howMeasured: string;
  detail: string | null;
  link: string;
  trend: ScorecardPoint[];
}

export interface ScorecardFunnelStage {
  key: string;
  label: string;
  thisMonth: number;
  neededPerMonth: number | null;
  dueByNow: number | null;
}

export type GateStatus = 'passed' | 'met' | 'watch' | 'missed' | 'held';

export interface ScorecardGate {
  id: string;
  name: string;
  kpi: string;
  kpiLabel: string;
  unit: KpiUnit;
  direction: 'up' | 'down';
  threshold: number;
  checkDate: string;
  opensPhase: number;
  opensPhaseLabel: string;
  actual: number | null;
  status: GateStatus;
  decision: 'go' | 'hold' | null;
  decisionNote: string | null;
  decidedBy: string | null;
  decidedUtc: string | null;
}

export type RoadmapStatus = 'not-started' | 'in-progress' | 'done' | 'blocked';

export interface RoadmapItem {
  id: string;
  phase: number;
  phaseLabel: string;
  title: string;
  owner: string | null;
  startDate: string | null;
  dueDate: string | null;
  status: RoadmapStatus;
  overdue: boolean;
  note: string | null;
  updatedBy: string | null;
  updatedUtc: string;
}

export interface ScorecardChannel {
  key: string;
  label: string;
  plannedShare: number;
  monthlyBudget: number | null;
  spend: number;
  spendShare: number;
  leads: number | null;
  customers: number | null;
  costPerCustomer: number | null;
  mapping: string | null;
}

export interface ScorecardTargets {
  targetMrrDollars: number;
  visitorToTrialPercent: number;
  activationPercent: number;
  trialToPaidPercent: number;
  costPerTrialMaxDollars: number;
  cacMaxDollars: number;
  paybackMaxMonths: number;
  monthlyChurnMaxPercent: number;
  nrrMinPercent: number;
  creditRevenuePerPracticeDollars: number;
  salesLedLeadToDemoPercent: number;
  salesLedMinPractitioners: number;
  saved: boolean;
  updatedBy: string | null;
  updatedUtc: string | null;
}

export interface ScorecardHold {
  holding: boolean;
  reason: string | null;
  gates: string[];
}

export interface Scorecard {
  generatedUtc: string;
  window: string;
  targetCustomers: number;
  targetDate: string;
  targetStatus: string;
  targets: ScorecardTargets;
  kpis: ScorecardKpi[];
  funnel: ScorecardFunnelStage[];
  gates: ScorecardGate[];
  hold: ScorecardHold;
  roadmap: RoadmapItem[];
  channels: ScorecardChannel[];
  channelPlanSaved: boolean;
  notes: string[];
}

export interface ScorecardSummary {
  activeCustomers: number;
  targetCustomers: number;
  mrr: number | null;
  targetMrr: number;
  met: number;
  off: number;
  noData: number;
  hold: ScorecardHold;
  attention: ScorecardKpi[];
}

export interface CostRow {
  id: string;
  month: string;
  channel: string;
  channelLabel: string;
  kind: string;
  kindLabel: string;
  amount: number;
  note: string | null;
  createdBy: string;
  createdUtc: string;
}

export interface CostLedger {
  from: string;
  to: string;
  items: CostRow[];
  months: { month: string; ledger: number; ads: number; total: number }[];
  kinds: { key: string; label: string }[];
  channels: { key: string; label: string }[];
}

export type TargetsRequest = Partial<Omit<ScorecardTargets, 'saved' | 'updatedBy' | 'updatedUtc'>>;

export const getScorecard = () => api<Scorecard>(`${base}/scorecard`);
export const getScorecardSummary = () => api<ScorecardSummary>(`${base}/scorecard/summary`);
export const saveScorecardTargets = (body: TargetsRequest) =>
  api<ScorecardTargets>(`${base}/scorecard/targets`, { method: 'PUT', body });
export const getCosts = (from?: string, to?: string) =>
  api<CostLedger>(`${base}/scorecard/costs${from && to ? `?from=${from}&to=${to}` : ''}`);
export const addCost = (body: { month: string; channel: string; kind: string; amount: number; note?: string }) =>
  api<{ id: string }>(`${base}/scorecard/costs`, { method: 'POST', body });
export const deleteCost = (id: string) => api<{ deleted: boolean }>(`${base}/scorecard/costs/${id}`, { method: 'DELETE' });
export const saveChannelPlan = (
  channels: { key?: string; label: string; sharePercent: number; monthlyBudgetDollars: number | null }[],
) => api<{ saved: number }>(`${base}/scorecard/channels`, { method: 'PUT', body: { channels } });
export const seedRoadmap = () => api<{ items: number; gates: number }>(`${base}/scorecard/seed`, { method: 'POST' });

export interface RoadmapRequest {
  phase?: number;
  title?: string;
  owner?: string;
  startDate?: string | null;
  dueDate?: string | null;
  status?: RoadmapStatus;
  note?: string;
}

export const addRoadmapItem = (body: RoadmapRequest) =>
  api<RoadmapItem>(`${base}/scorecard/roadmap`, { method: 'POST', body });
export const updateRoadmapItem = (id: string, body: RoadmapRequest) =>
  api<RoadmapItem>(`${base}/scorecard/roadmap/${id}`, { method: 'PUT', body });
export const deleteRoadmapItem = (id: string) =>
  api<{ deleted: boolean }>(`${base}/scorecard/roadmap/${id}`, { method: 'DELETE' });
export const updateGate = (
  id: string,
  body: { threshold?: number; checkDate?: string; decision?: 'go' | 'hold'; note?: string; clearDecision?: boolean },
) => api<{ saved: boolean }>(`${base}/scorecard/gates/${id}`, { method: 'PUT', body });

// ---------- Satisfaction (NPS) ----------

export interface Nps {
  responses: number;
  promoters: number;
  passives: number;
  detractors: number;
  score: number | null;
}

export interface SatisfactionView {
  days: number;
  nps: Nps;
  months: { month: string; nps: Nps }[];
  recent: {
    id: string;
    accountId: string;
    practiceName: string;
    score: number;
    band: 'promoter' | 'passive' | 'detractor';
    comment: string | null;
    role: string | null;
    ratedUtc: string;
  }[];
  notes: string[];
}

export const getSatisfaction = (days = 90) => api<SatisfactionView>(`${base}/satisfaction?days=${days}`);

// ---------- Partners ----------

export interface PartnerResult {
  leads: number;
  trials: number;
  redemptions: number;
  newPaying: number;
  payingNow: number;
  mrrCents: number;
  payoutCents: number;
}

export interface Partner {
  id: string;
  name: string;
  kind: 'association' | 'consultant' | 'accountant' | 'other';
  status: 'prospect' | 'active' | 'paused' | 'ended';
  code: string;
  contactName: string | null;
  contactEmail: string | null;
  terms: string | null;
  payoutPerCustomer: number | null;
  agreementStart: string | null;
  agreementEnd: string | null;
  notes: string | null;
  promotions: { id: string; code: string; status: string; audience: string }[];
  result: PartnerResult;
  trackedLinkExample: string;
}

export interface PartnersView {
  from: string;
  to: string;
  partners: Partner[];
  totals: { leads: number; trials: number; newPaying: number; payingNow: number; mrrCents: number; payoutCents: number };
  availablePromotions: { id: string; code: string; status: string; audience: string; partnerId: string | null }[];
  canEdit: boolean;
  notes: string[];
}

export interface PartnerRequest {
  name?: string;
  kind?: Partner['kind'];
  status?: Partner['status'];
  code?: string;
  contactName?: string;
  contactEmail?: string;
  terms?: string;
  payoutPerCustomer?: number;
  agreementStart?: string | null;
  agreementEnd?: string | null;
  notes?: string;
  promotionIds?: string[];
}

export const getPartners = (from?: string, to?: string) =>
  api<PartnersView>(`${base}/partners${from && to ? `?from=${from}&to=${to}` : ''}`);
export const createPartner = (body: PartnerRequest) => api<{ id: string }>(`${base}/partners`, { method: 'POST', body });
export const updatePartner = (id: string, body: PartnerRequest) =>
  api<{ saved: boolean }>(`${base}/partners/${id}`, { method: 'PUT', body });
export const deletePartner = (id: string) => api<{ deleted: boolean }>(`${base}/partners/${id}`, { method: 'DELETE' });

// ---------- Migrations ----------

export interface Migration {
  id: string;
  leadId: string | null;
  accountId: string | null;
  practiceName: string;
  fromSystem: string;
  fromSystemLabel: string;
  stage: string;
  stageLabel: string;
  practitioners: number | null;
  contactStaffId: string | null;
  contactName: string | null;
  targetGoLive: string | null;
  late: boolean;
  checklist: { key: string; label: string; done: boolean }[];
  percentDone: number;
  migrationCentreUrl: string | null;
  notes: string | null;
  createdUtc: string;
  updatedUtc: string;
  liveUtc: string | null;
  daysToLive: number | null;
}

export interface MigrationsView {
  items: Migration[];
  counts: Record<string, number>;
  averageDaysToLive: number | null;
  withinTwoWeeks: number | null;
  stages: { key: string; label: string }[];
  systems: { key: string; label: string }[];
  checklist: { key: string; label: string }[];
}

export interface MigrationRequest {
  leadId?: string;
  accountId?: string;
  practiceName?: string;
  fromSystem?: string;
  stage?: string;
  practitioners?: number;
  contactStaffId?: string;
  targetGoLive?: string;
  migrationCentreUrl?: string;
  notes?: string;
  done?: string[];
}

export const getMigrations = (q: { leadId?: string; accountId?: string; stage?: string } = {}) => {
  const p = new URLSearchParams();
  if (q.leadId) p.set('leadId', q.leadId);
  if (q.accountId) p.set('accountId', q.accountId);
  if (q.stage) p.set('stage', q.stage);
  const s = p.toString();
  return api<MigrationsView>(`${base}/migrations${s ? `?${s}` : ''}`);
};
export const createMigration = (body: MigrationRequest) => api<Migration>(`${base}/migrations`, { method: 'POST', body });
export const updateMigration = (id: string, body: MigrationRequest) =>
  api<Migration>(`${base}/migrations/${id}`, { method: 'PUT', body });
export const deleteMigration = (id: string) => api<{ deleted: boolean }>(`${base}/migrations/${id}`, { method: 'DELETE' });

// ---------- Conversion feedback ----------

export interface ConversionsView {
  platforms: { key: string; label: string; ready: boolean; counts: Record<string, number> }[];
  recent: {
    id: string;
    accountId: string;
    practiceName: string;
    event: 'trial' | 'paid';
    platform: string;
    platformLabel: string;
    status: string;
    occurredUtc: string;
    valueDollars: number | null;
    hasClick: boolean;
    message: string | null;
    sentUtc: string | null;
  }[];
  notes: string[];
}

export const getConversions = () => api<ConversionsView>(`${base}/conversions`);
export const runConversions = () =>
  api<{ queued: number; sent: number; simulated: number; skipped: number; failed: number }>(`${base}/conversions/run`, {
    method: 'POST',
  });
