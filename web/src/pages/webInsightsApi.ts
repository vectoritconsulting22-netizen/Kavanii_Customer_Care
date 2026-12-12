// Website visits and website chat intelligence (/api/marketing/web-insights, /api/marketing/scoring, chat journey).
import { api, can, P, type Me } from '../api';

export interface Kpi {
  key: string;
  label: string;
  value: number;
  previous: number;
  format: 'number' | 'percent' | 'seconds';
}

export interface CountRow {
  key: string;
  label: string;
  count: number;
  chats: number | null;
  leads: number | null;
}

export interface WeekRow {
  weekStart: string;
  sessions: number;
  chats: number;
  leads: number;
}

export interface ChatRow {
  chatId: string;
  ticketId: string;
  number: string;
  startedUtc: string;
  outcome: string;
  outcomeLabel: string;
  practiceType: string | null;
  practiceTypeLabel: string;
  summary: string | null;
  missedOpportunity: string | null;
  nextStep: string | null;
  leadId: string | null;
  leadBand: string | null;
  leadScore: number | null;
  region: string | null;
  channel: string | null;
  aiSummary: boolean;
}

export interface SuggestionRow {
  action: string;
  reason: string;
  link: string | null;
  impact: string;
}

export interface WebInsights {
  fromUtc: string;
  toUtc: string;
  days: number;
  tracking: boolean;
  aiSummaries: boolean;
  kpis: Kpi[];
  states: CountRow[];
  cities: CountRow[];
  funnel: CountRow[];
  channels: CountRow[];
  campaigns: CountRow[];
  devices: CountRow[];
  landing: CountRow[];
  weeks: WeekRow[];
  bands: CountRow[];
  practiceTypes: CountRow[];
  features: CountRow[];
  competitors: CountRow[];
  pains: CountRow[];
  outcomes: CountRow[];
  missed: ChatRow[];
  suggestions: SuggestionRow[];
}

export interface WebFilter {
  days: number;
  channel?: string;
  region?: string;
  device?: string;
  practiceType?: string;
}

export interface ChatDrill {
  outcome?: string;
  feature?: string;
  competitor?: string;
  pain?: string;
  missed?: boolean;
  practiceType?: string;
}

function query(values: Record<string, string | number | boolean | undefined | null>): string {
  const q = new URLSearchParams();
  for (const [k, v] of Object.entries(values)) if (v !== undefined && v !== null && v !== '') q.set(k, String(v));
  return q.toString();
}

export const getWebInsights = (f: WebFilter) => api<WebInsights>(`/api/marketing/web-insights?${query({ ...f })}`);

export const getWebChats = (f: WebFilter, drill: ChatDrill) =>
  api<{ total: number; chats: ChatRow[] }>(`/api/marketing/web-insights/chats?${query({ ...f, ...drill })}`);

export const forgetPerson = (email: string) =>
  api<{ chats: number; visits: number; visitors: number; leadIds: string[] }>('/api/marketing/web-insights/forget', {
    method: 'POST',
    body: { email },
  });

export interface ScoreWeight {
  key: string;
  label: string;
  group: string;
  default: number;
  value: number;
  help: string | null;
}

export interface Scoring {
  weights: ScoreWeight[];
  hotAt: number;
  warmAt: number;
  cooldownDays: number;
  alerts: boolean;
  max: number;
  canEdit: boolean;
  hot: number;
  warm: number;
  cold: number;
}

export const getScoring = () => api<Scoring>('/api/marketing/scoring');

export const saveScoring = (body: {
  weights?: Record<string, number>;
  hotAt?: number;
  warmAt?: number;
  cooldownDays?: number;
  alerts?: boolean;
}) => api<Scoring>('/api/marketing/scoring', { method: 'PUT', body });

export interface JourneyPage {
  atUtc: string;
  path: string;
  title: string | null;
  group: string | null;
}

export interface ChatJourney {
  chatId: string;
  journey: {
    startedUtc: string;
    landingPath: string | null;
    channel: string | null;
    source: string | null;
    campaign: string | null;
    region: string | null;
    city: string | null;
    device: string | null;
    pageViews: number;
    engagedSeconds: number;
    pricingViews: number;
    returning: boolean;
    bookingClicked: boolean;
    pages: JourneyPage[];
  } | null;
  profile: {
    practiceType: string | null;
    practiceTypeLabel: string;
    comingSoon: boolean;
    practiceName: string | null;
    practitioners: number | null;
    locations: number | null;
    software: string | null;
    features: string[];
    pains: string[];
    timeframe: string | null;
    salesEnquiry: boolean;
    customer: boolean;
    questionsAsked: number;
    emailConsent: boolean;
    smsConsent: boolean;
    leadId: string | null;
    leadBand: string | null;
    leadScore: number | null;
    outcome: string | null;
    summary: string | null;
    missedOpportunity: string | null;
    nextStep: string | null;
    aiSummary: boolean;
    clinicalMessages: number;
  } | null;
}

export const getChatJourney = (chatId: string) => api<ChatJourney>(`/api/support/chats/${chatId}/journey`);

export const canSeeWebInsights = (me: Me) => can(me, P.webInsightsView, P.marketingView);
export const canEditScoring = (me: Me) => can(me, P.scoringEdit, P.marketingOversight);

export const bandLabel = (band: string | null | undefined) =>
  band === 'hot' ? 'Hot' : band === 'warm' ? 'Warm' : band === 'cold' ? 'Cold' : null;

export const bandTone = (band: string | null | undefined) =>
  band === 'hot' ? 'ok' : band === 'warm' ? 'warn' : 'neutral';

// ---------- Live visitors (/api/marketing/visitors) ----------

export interface LiveVisitor {
  id: string;
  startedUtc: string;
  lastSeenUtc: string;
  online: boolean;
  country: string | null;
  region: string | null;
  city: string | null;
  /** Who runs the network they're on (their internet provider, or an organisation with its own network). */
  network: string | null;
  device: string;
  os: string | null;
  browser: string | null;
  channel: string;
  source: string | null;
  campaign: string | null;
  landing: string | null;
  currentPath: string | null;
  currentTitle: string | null;
  pageViews: number;
  engagedSeconds: number;
  pricingViews: number;
  featureViews: number;
  returning: boolean;
  /** Visits so far, only for browsers that chose "remember me". */
  visits: number | null;
  chatOpened: boolean;
  bookingClicked: boolean;
  chatId: string | null;
  chatState: string | null;
  name: string | null;
  email: string | null;
  leadId: string | null;
  leadName: string | null;
  leadBand: string | null;
  leadScore: number | null;
}

export interface LiveVisitors {
  onlineCount: number;
  todayCount: number;
  onlineMinutes: number;
  online: LiveVisitor[];
  earlier: LiveVisitor[];
  tracking: boolean;
  networkNames: boolean;
}

export interface VisitEvent {
  atUtc: string;
  kind: string;
  path: string | null;
  title: string | null;
  group: string | null;
}

export interface LiveVisitorDetail {
  visit: LiveVisitor;
  timeZone: string | null;
  events: VisitEvent[];
  earlierVisits: { id: string; startedUtc: string; pageViews: number; engagedSeconds: number; landing: string | null; channel: string }[];
}

export const getLiveVisitors = (hours = 24) => api<LiveVisitors>(`/api/marketing/visitors/live?hours=${hours}`);
export const getLiveVisitor = (id: string) => api<LiveVisitorDetail>(`/api/marketing/visitors/${id}`);
