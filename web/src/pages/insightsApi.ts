// Types and calls for Ask & insights (/api/insights) and the AI settings (/api/ai).
import { api } from '../api';

export interface InsightsOverview {
  aiConnected: boolean;
  askAvailable: boolean;
  seesMoney: boolean;
  canFollowUp: boolean;
  canEditForecast: boolean;
  isAdmin: boolean;
  suggestedQuestions: string[];
}

export interface InsightFigure {
  tool: string;
  label: string;
  value: string;
}

export interface AskTool {
  name: string;
  input: string;
  ok: boolean;
}

export interface AskResponse {
  connected: boolean;
  ok: boolean;
  answer: string | null;
  error: string | null;
  toolsUsed: AskTool[];
  figures: InsightFigure[];
}

export type HealthBand = 'healthy' | 'watch' | 'at-risk';

export interface HealthReason {
  label: string;
  points: number;
}

export interface CustomerHealth {
  accountId: string;
  orgNumber: string;
  practiceName: string;
  status: string;
  score: number;
  band: HealthBand;
  change: number | null;
  reasons: HealthReason[];
  actions: string[];
}

export interface HealthList {
  generatedUtc: string;
  healthy: number;
  watch: number;
  atRisk: number;
  customers: CustomerHealth[];
}

export interface HealthExplain {
  connected: boolean;
  ok: boolean;
  explanation: string | null;
  error: string | null;
}

export interface ForecastMonth {
  month: number;
  label: string;
  startMrrCents: number;
  churnCents: number;
  scheduledCancellationsCents: number;
  legacyPriceEndsCents: number;
  trialConversionsCents: number;
  newTrialConversionsCents: number;
  priceChangeCents: number;
  endMrrCents: number;
}

export type AssumptionKey =
  | 'monthlyChurnPercent'
  | 'trialConversionPercent'
  | 'newTrialsPerMonth'
  | 'averageNewMrrCents'
  | 'priceChangePercent'
  | 'priceChangeMonth';

export interface ForecastAssumption {
  key: AssumptionKey;
  label: string;
  value: number;
  observed: number | null;
  source: 'edited' | 'observed' | 'default';
  note: string;
}

export interface Forecast {
  generatedUtc: string;
  currentMrrCents: number;
  months: ForecastMonth[];
  summary: { months: number; mrrCents: number; changeCents: number }[];
  assumptions: ForecastAssumption[];
  notes: string[];
  updatedBy: string | null;
  updatedUtc: string | null;
}

/** null = use what the data shows. */
export type AssumptionsRequest = Record<AssumptionKey, number | null>;

export type FollowUpKind = 'trial' | 'at-risk' | 'lead';

export interface FollowUpSuggestion {
  key: string;
  kind: FollowUpKind;
  accountId: string | null;
  leadId: string | null;
  orgNumber: string;
  practiceName: string;
  reason: string;
  action: string;
  priority: number;
  draftId: string | null;
}

export interface FollowUpDraft {
  id: string;
  kind: FollowUpKind;
  accountId: string | null;
  leadId: string | null;
  practiceName: string;
  contactName: string | null;
  reason: string;
  subject: string;
  body: string;
  source: 'ai' | 'template';
  status: 'draft' | 'done' | 'dismissed';
  createdByName: string;
  createdUtc: string;
  updatedUtc: string;
}

export interface FollowUps {
  suggestions: FollowUpSuggestion[];
  drafts: FollowUpDraft[];
  aiAvailable: boolean;
  note: string;
}

export interface AiProviderStatus {
  name: string;
  location: string;
  australianHosted: boolean;
  configured: boolean;
  model: string;
}

export interface AiFeatureStatus {
  purpose: string;
  on: boolean;
  customerSensitive: boolean;
  monthlyTokenBudget: number;
  usedThisMonth: number;
}

export interface AiStatus {
  configured: boolean;
  model: string;
  defaultProvider: string | null;
  sensitiveProvider: string | null;
  defaultRoute: string | null;
  providers: AiProviderStatus[];
  features: AiFeatureStatus[];
  monthStartUtc: string;
  note: string;
  /** The provider Growth (Marketing) features use right now; null = none. */
  growthRoute?: string | null;
  /** The provider Growth asks for (Ai:Growth:Provider, default openai). */
  growthProvider?: string | null;
}

export interface AiUsageRow {
  purpose: string;
  provider: string;
  calls: number;
  failed: number;
  inputTokens: number;
  outputTokens: number;
}

export interface AiUsage {
  month: string;
  fromUtc: string;
  toUtc: string;
  totalTokens: number;
  rows: AiUsageRow[];
}

export const getOverview = () => api<InsightsOverview>('/api/insights/overview');
export const ask = (question: string) =>
  api<AskResponse>('/api/insights/ask', { method: 'POST', body: { question } });
export const getHealth = (band?: HealthBand) =>
  api<HealthList>(`/api/insights/health${band ? `?band=${band}` : ''}`);
export const explainHealth = (accountId: string) =>
  api<HealthExplain>(`/api/insights/health/${accountId}/explain`, { method: 'POST', body: {} });
export const getForecast = () => api<Forecast>('/api/insights/forecast');
export const saveAssumptions = (body: AssumptionsRequest) =>
  api<Forecast>('/api/insights/forecast/assumptions', { method: 'PUT', body });
export const getFollowUps = () => api<FollowUps>('/api/insights/follow-ups');
export const createDraft = (kind: FollowUpKind, accountId: string | null, leadId: string | null) =>
  api<FollowUpDraft>('/api/insights/follow-ups/drafts', { method: 'POST', body: { kind, accountId, leadId } });
export const updateDraft = (id: string, body: { subject?: string; body?: string; status?: FollowUpDraft['status'] }) =>
  api<FollowUpDraft>(`/api/insights/follow-ups/drafts/${id}`, { method: 'PUT', body });
export const getAiStatus = () => api<AiStatus>('/api/ai/status');
export const getAiUsage = (month?: string) => api<AiUsage>(`/api/ai/usage${month ? `?month=${month}` : ''}`);

export const bandLabels: Record<HealthBand, string> = {
  healthy: 'Healthy',
  watch: 'Watch',
  'at-risk': 'At risk',
};

export const purposeLabels: Record<string, string> = {
  triage: 'Ticket triage',
  'knowledge-draft': 'Knowledge base drafts',
  'chat-agent': 'Chat assistant',
  'ticket-answer': 'Ticket auto-answers',
  'insights-ask': 'Ask Kavanii Back Office',
  'customer-health': 'Customer health explanations',
  'sales-follow-up': 'Sales follow-up drafts',
};
