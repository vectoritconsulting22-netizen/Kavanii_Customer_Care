/** Types for /api/pricing (plans and versions, add-ons, policies, promotions, one-off discounts). */

export interface PricingPlan {
  code: string;
  name: string;
  includedPractitioners: number;
  monthlyExGstCents: number;
  annualExGstCents: number;
  extraPractitionerCents: number;
  includedLocations: number;
  extraLocationCents: number;
  version: number;
  active: boolean;
  needsSync: boolean;
  hasStripePrices: boolean;
  sortOrder: number;
}

export interface PricingPlanList {
  plans: PricingPlan[];
  stripeConnected: boolean;
}

export interface PriceVersion {
  id: string;
  planCode: string;
  version: number;
  monthlyExGstCents: number;
  annualExGstCents: number;
  includedPractitioners: number;
  extraPractitionerCents: number;
  includedLocations: number;
  extraLocationCents: number;
  inStripe: boolean;
  createdUtc: string;
  createdBy: string;
  isCurrent: boolean;
}

export interface PricingPolicies {
  trialDays: number;
  graceDays: number;
  cancelAtPeriodEnd: boolean;
  includedLocations: number;
  extraLocationCents: number;
}

export type AddOnKind = 'ai-credits' | 'sms-credits' | 'phone-usage' | 'premium-module';

export const addOnKindLabels: Record<AddOnKind, string> = {
  'ai-credits': 'AI credits',
  'sms-credits': 'SMS credits',
  'phone-usage': 'Phone usage',
  'premium-module': 'Premium module',
};

export interface AddOn {
  id: string;
  code: string;
  name: string;
  kind: AddOnKind;
  quantity: number | null;
  priceExGstCents: number;
  recurring: boolean;
  active: boolean;
  needsSync: boolean;
  inStripe: boolean;
  createdUtc: string;
  updatedUtc: string;
}

export interface AddOnList {
  addOns: AddOn[];
  stripeConnected: boolean;
}

export interface AddOnSyncLine {
  code: string;
  result: string;
}

export type PromotionKind = 'percent' | 'amount' | 'free-months' | 'free-credits';
export type PromotionTarget = 'all' | 'plans' | 'yearly' | 'add-on';
export type PromotionAudience = 'new' | 'existing' | 'specialty' | 'partner';
export type PromotionDuration = 'once' | 'repeating' | 'forever';
export type PromotionStatus = 'draft' | 'pending-approval' | 'live' | 'ended';
export type PromotionAction = 'draft' | 'submit' | 'live';

export const promotionKindLabels: Record<PromotionKind, string> = {
  percent: 'Percent off',
  amount: 'Dollars off',
  'free-months': 'Free months',
  'free-credits': 'Free credits',
};

export const promotionTargetLabels: Record<PromotionTarget, string> = {
  all: 'All plans',
  plans: 'Chosen plans',
  yearly: 'Yearly plans',
  'add-on': 'An add-on',
};

export const audienceLabels: Record<PromotionAudience, string> = {
  new: 'New customers',
  existing: 'Existing customers',
  specialty: 'A specialty',
  partner: 'Partner',
};

export const promotionStatusLabels: Record<PromotionStatus, string> = {
  draft: 'Draft',
  'pending-approval': 'Waiting for approval',
  live: 'Live',
  ended: 'Ended',
};

export interface Promotion {
  id: string;
  code: string;
  kind: PromotionKind;
  value: number;
  appliesTo: PromotionTarget;
  appliesToCodes: string[];
  audience: PromotionAudience;
  duration: PromotionDuration;
  durationMonths: number | null;
  startsUtc: string | null;
  endsUtc: string | null;
  maxRedemptions: number | null;
  onePerCustomer: boolean;
  status: PromotionStatus;
  inStripe: boolean;
  createdBy: string;
  approvedBy: string | null;
  replacesId: string | null;
  redemptions: number;
  createdUtc: string;
  updatedUtc: string;
}

export interface PromotionRequest {
  code: string;
  kind: PromotionKind;
  value: number;
  appliesTo: PromotionTarget;
  planCodes: string[];
  addOnCode: string | null;
  audience: PromotionAudience;
  duration: PromotionDuration;
  durationMonths: number | null;
  startsUtc: string | null;
  endsUtc: string | null;
  maxRedemptions: number | null;
  onePerCustomer: boolean;
  action: PromotionAction;
}

export interface CustomerDiscount {
  id: string;
  percentOff: number;
  months: number;
  reason: string;
  appliedToSubscription: boolean;
  createdBy: string;
  createdUtc: string;
}

export interface DiscountResult {
  discount: CustomerDiscount;
  message: string;
}

/** Billing staff may give up to this percentage without a Platform Owner (the server enforces it). */
export const billingDiscountLimit = 20;
