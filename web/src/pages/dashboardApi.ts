// Types for GET /api/dashboard. Money parts are null for roles that don't see money (Support).

export interface FailedPayments {
  count: number;
  mrrCents: number;
}

export interface Churn {
  cancelled: number;
  activeAtStart: number;
  /** Null when there were no accounts to measure against. */
  ratePercent: number | null;
  note: string;
}

export interface TrialConversion {
  converted: number;
  leftTrial: number;
  ratePercent: number | null;
  note: string;
}

export interface GstEstimate {
  estimatedCents: number;
  /** For example "Oct–Dec 2026". */
  quarter: string;
  quarterStartUtc: string;
  monthsElapsed: number;
  estimated: boolean;
  note: string;
}

export interface DashboardMoney {
  mrrCents: number;
  arrCents: number;
  payingAccounts: number;
  failedPayments: FailedPayments;
  churn: Churn;
  trialConversion: TrialConversion;
  gst: GstEstimate;
}

export interface PlanRevenue {
  code: string;
  name: string;
  accounts: number;
  mrrCents: number;
}

export interface SpecialtyRevenue {
  specialty: string;
  accounts: number;
  mrrCents: number;
}

export interface AttentionItem {
  key: string;
  text: string;
  count: number;
  /** A hash route, for example "#/billing". */
  link: string;
}

export interface Dashboard {
  generatedUtc: string;
  showsMoney: boolean;
  money: DashboardMoney | null;
  customers: { activeTrials: number; trialsEndingIn7Days: number };
  support: { openTickets: number; waitingOnUs: number };
  revenueByPlan: PlanRevenue[] | null;
  bySpecialty: SpecialtyRevenue[] | null;
  attention: AttentionItem[];
}
