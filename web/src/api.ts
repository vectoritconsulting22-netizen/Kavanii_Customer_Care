// Small typed wrapper around fetch for the staff API. The session is an HttpOnly cookie, so nothing is stored here.

export type Role = 'Admin' | 'PlatformOwner' | 'Billing' | 'Support' | 'Sales' | 'Technical' | 'Marketing';

export const roleLabels: Record<Role, string> = {
  Admin: 'Admin',
  PlatformOwner: 'Platform Owner',
  Billing: 'Billing',
  Support: 'Support',
  Sales: 'Sales',
  Technical: 'Technical',
  Marketing: 'Marketing',
};

/** Permission keys the screens check. Same keys as the API's catalogue (Security/Permissions.cs). */
export const P = {
  customersView: 'customers.records:view',
  customersEdit: 'customers.records:edit',
  dashboardView: 'customers.dashboard:view',
  revenueView: 'customers.revenue:view',
  retentionView: 'customers.retention:view',
  retentionEdit: 'customers.retention:edit',
  insightsView: 'customers.insights:view',
  trialsView: 'trials.trials:view',
  trialsEdit: 'trials.trials:edit',
  billingView: 'billing.accounts:view',
  billingEdit: 'billing.accounts:edit',
  pricesEdit: 'billing.prices:edit',
  forecastEdit: 'billing.forecast:edit',
  moneyEdit: 'billing.money:edit',
  moneyApprove: 'billing.approve:edit',
  outstandingView: 'billing.outstanding:view',
  outstandingEdit: 'billing.outstanding:edit',
  exportView: 'billing.export:view',
  noticesView: 'billing.notices:view',
  noticesEdit: 'billing.notices:edit',
  ticketsView: 'support.tickets:view',
  ticketsEdit: 'support.tickets:edit',
  ticketsDelete: 'support.tickets:delete',
  deskSettings: 'support.settings:edit',
  deskSupervise: 'support.supervise:edit',
  accessResets: 'support.access:edit',
  accessApprove: 'support.access-approve:edit',
  calls: 'calls.calls:edit',
  outboundAi: 'calls.outbound-ai:edit',
  technical: 'technical.workspace:edit',
  knowledgePublished: 'knowledge.published:view',
  knowledgeDrafts: 'knowledge.articles:view',
  knowledgeEdit: 'knowledge.articles:edit',
  knowledgeOversight: 'knowledge.oversight:edit',
  marketingView: 'marketing.marketing:view',
  marketingEdit: 'marketing.marketing:edit',
  marketingOversight: 'marketing.oversight:edit',
  webInsightsView: 'marketing.web-insights:view',
  scoringEdit: 'marketing.scoring:edit',
  leadsDelete: 'marketing.leads:delete',
  referralsView: 'growth.referrals:view',
  referralsEdit: 'growth.referrals:edit',
  marketingSeoEdit: 'marketing.seo:edit',
  marketingContentEdit: 'marketing.content:edit',
  staffView: 'admin.staff:view',
  staffCreate: 'admin.staff:create',
  staffEdit: 'admin.staff:edit',
  rolesView: 'admin.roles:view',
  rolesCreate: 'admin.roles:create',
  rolesEdit: 'admin.roles:edit',
  rolesDelete: 'admin.roles:delete',
  auditView: 'admin.audit:view',
  connectionsView: 'admin.integrations:view',
  aiAdminView: 'admin.ai:view',
} as const;

/** True when the signed-in person has any of these permissions. */
export function can(me: Me, ...permissions: string[]): boolean {
  return permissions.some((p) => me.permissions?.includes(p));
}

/** The staff list or roles: the Staff & roles page. */
export function isAdminLike(me: Me): boolean {
  return can(me, P.staffView, P.rolesView);
}

/** Prices, plan versions, add-ons, promotions and policies. */
export function canEditPricing(me: Me): boolean {
  return can(me, P.pricesEdit);
}

/** Customer 360. */
export function canSeeCustomers(me: Me): boolean {
  return can(me, P.customersView);
}

/** Extend, assign and convert trials. */
export function canWorkTrials(me: Me): boolean {
  return can(me, P.trialsEdit);
}

export interface Me {
  id: string;
  email: string;
  name: string;
  /** Their main responsibility (the highest one they hold). */
  role: Role;
  /** Every responsibility they hold, highest first. */
  access: Role[];
  /** The role they were given, such as "Support team". */
  roleName: string;
  /** Everything they can do (permission keys, see P). */
  permissions: string[];
  /** Signed in with a temporary password: they must choose their own before anything else works. */
  mustChangePassword: boolean;
}

/** The 403 code the API sends while a temporary password still has to be changed. */
export const passwordChangeRequiredCode = 'password_change_required';

/** Same rule as the server (and the create-staff command). */
export const minimumPasswordLength = 12;

export interface SignInStep {
  step: 'mfa' | 'enrol';
  mfaToken: string;
}

export interface EnrolStart {
  secret: string;
  otpauthUri: string;
}

export interface StaffMember {
  id: string;
  email: string;
  name: string;
  role: Role;
  isActive: boolean;
  mfaEnabled: boolean;
  lockedUntilUtc: string | null;
  createdUtc: string;
  lastSignInUtc: string | null;
  mustChangePassword: boolean;
  temporaryPasswordExpiresUtc: string | null;
  roleId: string | null;
  roleName: string;
  access: Role[];
  permissionCount: number;
}

export interface PermissionFeature {
  key: string;
  name: string;
  description: string;
  actions: ('view' | 'create' | 'edit' | 'delete')[];
}

export interface PermissionArea {
  key: string;
  name: string;
  description: string;
  icon: string;
  features: PermissionFeature[];
}

export interface PermissionCatalogue {
  areas: PermissionArea[];
  /** What each permission needs; turning it on turns these on too. */
  needs: Record<string, string[]>;
  /** Kept by the standard Admin and Platform owner roles. */
  locked: string[];
  total: number;
}

export interface StaffRoleDef {
  id: string;
  name: string;
  description: string;
  isBuiltIn: boolean;
  permissions: string[];
  members: number;
  activeMembers: number;
  areasUsed: number;
  areasTotal: number;
  accessLevel: string;
  updatedUtc: string;
  /** A standard role whose permissions differ from standard. */
  modified: boolean;
  locked: string[];
}

export interface StaffRolesResponse {
  catalogue: PermissionCatalogue;
  roles: StaffRoleDef[];
}

export interface RoleMember {
  id: string;
  name: string;
  email: string;
  isActive: boolean;
  lastSignInUtc: string | null;
}

export interface RoleHistoryItem {
  occurredUtc: string;
  actorName: string | null;
  action: string;
  detail: string | null;
}

export interface CreatedStaff {
  staff: StaffMember;
  temporaryPassword: string;
}

export interface AuditEvent {
  id: number;
  actorType: 'staff' | 'service' | 'system';
  actorId: string | null;
  actorName: string | null;
  action: string;
  target: string | null;
  detail: string | null;
  ip: string | null;
  status: string;
  occurredUtc: string;
}

export interface AuditPage {
  page: number;
  pageSize: number;
  total: number;
  items: AuditEvent[];
}

export interface KavaniiConnection {
  configured: boolean;
  reachable: boolean;
  clientId: string | null;
  scopes: string[];
  error: string | null;
}

// ---------- Billing ----------

/** The 11 subscription statuses (contract 7.1). */
export type BillingStatus =
  | 'pending_activation'
  | 'trial'
  | 'trial_extended'
  | 'trial_expired'
  | 'active'
  | 'past_due'
  | 'grace_period'
  | 'suspended'
  | 'cancellation_scheduled'
  | 'cancelled'
  | 'reactivated';

export const trialStatuses: BillingStatus[] = ['pending_activation', 'trial', 'trial_extended'];

export function isTrialStatus(status: string): boolean {
  return (trialStatuses as string[]).includes(status);
}
export type BillingInterval = 'month' | 'year';

export interface BillingSummary {
  mrrCents: number;
  active: number;
  trial: number;
  pastDue: number;
  cancelledThisMonth: number;
  total: number;
  stripeConnected: boolean;
  kavaniiConnected: boolean;
  lastKavaniiSyncUtc: string | null;
  trialExpired?: number;
  renewingIn30Days?: number;
  trialsEndingIn7Days?: number;
  cancellingAtPeriodEnd?: number;
  /** Monthly revenue (ex GST) by plan, largest first. */
  mrrByPlan?: { planCode: string | null; name: string; mrrCents: number; accounts: number }[];
  gracePeriod?: number;
  suspended?: number;
  /** Differences with Stripe waiting for review. */
  openMismatches?: number;
  /** Accounts in each status. */
  byStatus?: Partial<Record<BillingStatus, number>>;
}

export interface AccountRow {
  id: string;
  practiceId: string;
  practiceName: string;
  status: BillingStatus;
  planCode: string | null;
  planName: string | null;
  interval: BillingInterval;
  places: number;
  mrrCents: number;
  trialEndsUtc: string | null;
  currentPeriodEndUtc: string | null;
  cancelAtPeriodEnd: boolean;
  /** When the practice registered in Kavanii; null until the sync has read it. */
  registeredUtc?: string | null;
  /** The registered owner (an Owner contact, else the primary contact). */
  ownerName?: string | null;
  ownerEmail?: string | null;
}

export interface AccountPage {
  page: number;
  pageSize: number;
  total: number;
  items: AccountRow[];
}

export interface NextPayment {
  dueAt: string;
  amountExGst: number;
  gst: number;
  amountIncGst: number;
}

export interface KavaniiPush {
  state: 'never' | 'pending' | 'failing' | 'sent';
  sentUtc: string | null;
  lastAttemptUtc: string | null;
  nextAttemptUtc: string | null;
  attempts: number;
  lastError: string | null;
}

export interface AccountDetail extends AccountRow {
  cancelledUtc: string | null;
  nextPayment: NextPayment | null;
  paymentMethodType: string | null;
  paymentMethodLabel: string | null;
  stripeCustomerId: string | null;
  stripeSubscriptionId: string | null;
  hasStripeCustomer: boolean;
  hasLiveSubscription: boolean;
  legacyAmountOffCents: number | null;
  legacyPercentOff: number | null;
  legacyPriceUntilUtc: string | null;
  hasLegacyCoupon: boolean;
  lastKavaniiSyncUtc: string | null;
  createdUtc: string;
  updatedUtc: string;
  kavaniiPush: KavaniiPush;
  stripeConnected: boolean;
  /** Moved from Zoho Billing: the old Zoho subscription number, when it moved, and what Zoho charged (cents inc GST). */
  zohoSubscriptionId?: string | null;
  movedFromZohoUtc?: string | null;
  zohoAmountCents?: number | null;
  zohoCustomerId?: string | null;
  /** What Zoho says is still owed, and credit not yet used, in cents including GST. */
  zohoOwedCents?: number;
  zohoUnusedCreditCents?: number;
  abn?: string | null;
  billingAddress?: string | null;
  billingEmail?: string | null;
  statusLabel?: string | null;
  /** The last day to pay, while in grace_period. */
  graceEndsUtc?: string | null;
  statusChangedUtc?: string | null;
  onTrial?: boolean;
  /** Billing notices held back for this practice (test and QA practices). */
  noticesHeld?: boolean;
  noticesHeldReason?: string | null;
  /** Active practitioners Kavanii last reported; null until read. */
  kavaniiPractitioners?: number | null;
}

/** One change to an account's status or plan. */
export interface SubscriptionChange {
  id: number;
  field: 'status' | 'plan' | 'price';
  oldValue: string | null;
  newValue: string | null;
  oldLabel: string | null;
  newLabel: string | null;
  changedBy: string;
  changedByName: string;
  reason: string | null;
  changedUtc: string;
}

export interface TrialCreditGrant {
  id: number;
  credits: number;
  reason: string;
  reference: string;
  outcome: 'sending' | 'granted' | 'duplicate' | 'not-on-trial' | 'failed';
  balance: number | null;
  staffName: string | null;
  createdUtc: string;
}

export interface SubscriptionPolicy {
  trialDays: number;
  graceDays: number;
  trialAiCredits: number;
  unusedTrialRetentionDays: number;
  pushPending: boolean;
  lastSentUtc: string | null;
  lastError: string | null;
  kavaniiConnected: boolean;
  message?: string | null;
}

export interface StripeMismatch {
  id: number;
  accountId: string;
  practiceName: string;
  field: string;
  fieldLabel: string;
  backOfficeValue: string | null;
  stripeValue: string | null;
  foundUtc: string;
  lastSeenUtc: string;
  resolvedUtc: string | null;
  resolvedBy: string | null;
  resolutionNote: string | null;
}

export interface StripeMismatchList {
  open: StripeMismatch[];
  recentlyResolved: StripeMismatch[];
  lastRunUtc: string | null;
  stripeConnected: boolean;
}

export interface Invoice {
  id: string;
  number: string | null;
  date: string;
  totalIncGst: number;
  status: 'paid' | 'open' | 'void' | 'uncollectible' | 'overdue';
  pdfUrl: string | null;
  /** "zoho" for history imported from Zoho Billing. */
  source?: 'stripe' | 'zoho';
}

export interface StaffPlan {
  code: string;
  name: string;
  practitioners: number;
  monthlyExGstCents: number;
  annualExGstCents: number;
  active: boolean;
  needsSync: boolean;
  syncedUtc: string | null;
  hasStripePrices: boolean;
  sortOrder: number;
}

export interface PlanList {
  plans: StaffPlan[];
  stripeConnected: boolean;
}

export interface PlanSyncResult {
  plans: { code: string; name: string; result: string }[];
  taxRate: string;
}

/** One step of moving practices off Zoho Billing (preview reports what would change and saves nothing). */
export interface ZohoMoveResult {
  preview: boolean;
  rows: number;
  matched: number;
  updated: number;
  skipped: number;
  problems: string[];
}

export interface ZohoReconciliationRow {
  accountId: string;
  practiceName: string;
  status: string;
  zohoSubscriptionId: string | null;
  zohoCustomerId: string | null;
  paidToUtc: string | null;
  hasStripeCustomer: boolean;
  onStripe: boolean;
  invoiceCount: number;
  invoicedCents: number;
  paidCents: number;
  creditedCents: number;
  unusedCreditCents: number;
  owedCents: number;
  differenceCents: number;
  issues: string[];
}

/** Zoho money check before cut-over: invoiced − paid − credit used must equal what is owed, for every practice. */
export interface ZohoReconciliation {
  generatedUtc: string;
  practices: number;
  invoicedCents: number;
  paidCents: number;
  creditedCents: number;
  unusedCreditCents: number;
  owedCents: number;
  mismatches: number;
  blocking: number;
  ready: boolean;
  rows: ZohoReconciliationRow[];
}

export interface KavaniiSyncResult {
  seen: number;
  created: number;
  renamed: number;
  removed?: number;
  restored?: number;
}

// ---------- Support desk ----------

export type TicketStatus = 'open' | 'pending' | 'solved' | 'closed';
export type TicketSource = 'kavanii' | 'chat' | 'email' | 'import' | 'web-chat' | 'phone';
export type ChatState = 'waiting' | 'active' | 'ended';

export interface TicketRow {
  id: string;
  number: string;
  subject: string;
  status: TicketStatus;
  source: TicketSource;
  practiceId: string | null;
  practiceName: string | null;
  requesterName: string | null;
  requesterEmail: string | null;
  assigneeId: string | null;
  assigneeName: string | null;
  chatState: ChatState | null;
  createdUtc: string;
  updatedUtc: string;
  priority: TicketPriority;
}

export interface TicketPage {
  page: number;
  pageSize: number;
  total: number;
  items: TicketRow[];
}

export interface TicketAttachment {
  id: string;
  fileName: string;
  contentType: string;
  size: number;
}

export interface TicketMessage {
  id: number;
  visibility: 'public' | 'internal';
  from: 'customer' | 'support' | 'system';
  author: string;
  text: string;
  channel: string;
  createdUtc: string;
  attachments: TicketAttachment[];
}

export interface TicketChat {
  id: string;
  state: ChatState;
  agentId: string | null;
  agentName: string | null;
  startedUtc: string;
  acceptedUtc: string | null;
  endedUtc: string | null;
  endedBy: string | null;
}

export interface TicketDetail extends Omit<TicketRow, 'chatState'> {
  kavaniiUserId: string | null;
  category: string | null;
  impact: string | null;
  route: string | null;
  module: string | null;
  appVersion: string | null;
  browser: string | null;
  externalRef: string | null;
  solvedUtc: string | null;
  closedUtc: string | null;
  chat: TicketChat | null;
  messages: TicketMessage[];
  canEmailRequester: boolean;
  classification: TicketClassification | null;
  tags: string[];
  phone: string | null;
  productName: string | null;
  ccEmails: string[];
  resolution: string | null;
  resolutionBy: string | null;
  resolutionUtc: string | null;
  timeMinutes: number;
}

export type TicketPriority = 'none' | 'low' | 'medium' | 'high' | 'urgent';
export type TicketClassification = 'question' | 'problem' | 'feature' | 'billing' | 'other';

export const ticketPriorityLabels: Record<TicketPriority, string> = {
  none: 'None',
  low: 'Low',
  medium: 'Medium',
  high: 'High',
  urgent: 'Urgent',
};

export const ticketClassificationLabels: Record<TicketClassification, string> = {
  question: 'Question',
  problem: 'Problem',
  feature: 'Feature request',
  billing: 'Billing',
  other: 'Other',
};

/** The channel a ticket came in on. */
export const ticketChannelLabels: Record<TicketSource, string> = {
  kavanii: 'Web (Kavanii)',
  chat: 'Chat',
  email: 'Email',
  import: 'Imported',
  'web-chat': 'Website chat',
  phone: 'Phone',
};

export interface TimeEntry {
  id: string;
  staffId: string;
  staffName: string;
  minutes: number;
  note: string | null;
  workDateUtc: string;
  createdUtc: string;
}

export interface TicketHistoryItem {
  id: number;
  actorName: string | null;
  actorType: 'staff' | 'service' | 'system';
  action: string;
  detail: string | null;
  occurredUtc: string;
}

export interface Macro {
  id: string;
  name: string;
  text: string;
  setStatus: 'open' | 'pending' | 'solved' | null;
  isActive: boolean;
  updatedUtc: string;
}

/** "95" to "1 h 35 min". */
export function formatMinutes(minutes: number): string {
  const h = Math.floor(minutes / 60);
  const m = minutes % 60;
  return h === 0 ? `${m} min` : m === 0 ? `${h} h` : `${h} h ${m} min`;
}

export interface Agent {
  id: string;
  name: string;
  role: Role;
  status: 'available' | 'away';
  online: boolean;
  lastSeenUtc: string | null;
}

export interface SupportHours {
  timeZone: string;
  days: string;
  opens: string;
  closes: string;
  text: string;
}

export interface Availability {
  available: boolean;
  agentsOnline: number;
  withinHours: boolean;
  hours: SupportHours;
  nextOpenUtc: string | null;
}

export interface Presence {
  status: 'available' | 'away';
  online: boolean;
  availability: Availability;
}

export interface ChatRow {
  id: string;
  ticketId: string;
  number: string;
  subject: string;
  state: ChatState;
  practiceId: string | null;
  practiceName: string | null;
  requesterName: string | null;
  agentId: string | null;
  agentName: string | null;
  startedUtc: string;
  acceptedUtc: string | null;
  endedUtc: string | null;
  lastActivityUtc: string;
  lastMessage: string | null;
}

export interface PracticeOption {
  practiceId: string;
  name: string;
}

export interface PracticeSummary {
  practiceId: string;
  name: string;
  abn: string | null;
  owners: { name: string; email: string }[];
  activePractitioners: number;
  activeStaff: number;
  locations: number;
  smsSentLast30Days: number;
  subscription: { id: string | null; status: string | null; planCode: string | null; places: number | null } | null;
}

export const ticketStatusLabels: Record<TicketStatus, string> = {
  open: 'Open',
  pending: 'Waiting on customer',
  solved: 'Solved',
  closed: 'Closed',
};

export const ticketStatusTone: Record<TicketStatus, 'ok' | 'warn' | 'bad' | 'neutral'> = {
  open: 'warn',
  pending: 'neutral',
  solved: 'ok',
  closed: 'neutral',
};

export const ticketSourceLabels: Record<TicketSource, string> = {
  kavanii: 'Raised in Kavanii',
  chat: 'Chat',
  email: 'Email',
  import: 'Imported (old help desk)',
  'web-chat': 'Website chat',
  phone: 'Phone',
};

export function canActOnSupport(me: Me): boolean {
  return can(me, P.ticketsEdit);
}

export class ApiError extends Error {
  readonly status: number;
  /** The API's own error code, when it sends one (for example "password_change_required"). */
  readonly code: string | null;
  constructor(status: number, message: string, code: string | null = null) {
    super(message);
    this.status = status;
    this.code = code;
  }
}

let onSessionEnded: (() => void) | null = null;
let onPasswordChangeRequired: (() => void) | null = null;

/** The app shell registers this so any 401 while signed in sends the person back to sign-in. */
export function setSessionEndedHandler(handler: (() => void) | null) {
  onSessionEnded = handler;
}

/** The app registers this so a "choose a new password first" answer shows the change-password form. */
export function setPasswordChangeRequiredHandler(handler: (() => void) | null) {
  onPasswordChangeRequired = handler;
}

function fallbackMessage(status: number): string {
  switch (status) {
    case 401:
      return 'You are signed out. Please sign in again.';
    case 403:
      return "Your role doesn't allow this.";
    case 404:
      return "That wasn't found.";
    case 429:
      return 'Too many tries in a short time. Wait a minute and try again.';
    default:
      return status >= 500
        ? 'Something went wrong on our side. Please try again.'
        : 'That request could not be completed.';
  }
}

export async function api<T>(
  path: string,
  options: {
    method?: 'GET' | 'POST' | 'PUT' | 'DELETE';
    body?: unknown;
    /** Sent as it is (for example a CSV file's text), instead of JSON. */
    raw?: { text: string; contentType: string };
    quiet401?: boolean;
  } = {},
): Promise<T> {
  const headers: Record<string, string> = {
    Accept: 'application/json',
    // Required by the API on every state-changing call (anti-forgery).
    'X-Requested-With': 'backoffice',
  };
  if (options.body !== undefined) headers['Content-Type'] = 'application/json';
  if (options.raw) headers['Content-Type'] = options.raw.contentType;

  let response: Response;
  try {
    response = await fetch(path, {
      method: options.method ?? 'GET',
      credentials: 'same-origin',
      headers,
      body: options.raw ? options.raw.text : options.body === undefined ? undefined : JSON.stringify(options.body),
    });
  } catch {
    throw new ApiError(0, "Couldn't reach the Back Office. Check your connection and try again.");
  }

  if (response.status === 204) return undefined as T;
  const data = await response.json().catch(() => null);

  if (!response.ok) {
    if (response.status === 401 && !options.quiet401) onSessionEnded?.();
    const code = (data && typeof data.code === 'string' && (data.code as string)) || null;
    if (response.status === 403 && code === passwordChangeRequiredCode) onPasswordChangeRequired?.();
    const message = (data && (data.title as string)) || fallbackMessage(response.status);
    throw new ApiError(response.status, message, code);
  }
  return data as T;
}

export function errorMessage(error: unknown): string {
  return error instanceof ApiError ? error.message : 'Something went wrong. Please try again.';
}

const dateFormat = new Intl.DateTimeFormat('en-AU', {
  day: 'numeric',
  month: 'short',
  year: 'numeric',
  hour: 'numeric',
  minute: '2-digit',
});

export function formatDate(value: string | null): string {
  return value ? dateFormat.format(new Date(value)) : 'Never';
}

const dayFormat = new Intl.DateTimeFormat('en-AU', { day: 'numeric', month: 'short', year: 'numeric' });

/** A date without the time, for trial ends and billing periods. */
export function formatDay(value: string | null, empty = 'None'): string {
  return value ? dayFormat.format(new Date(value)) : empty;
}

const sydneyDayFormat = new Intl.DateTimeFormat('en-AU', { day: 'numeric', month: 'short', year: 'numeric', timeZone: 'Australia/Sydney' });

/**
 * A trial's last day in Sydney. A trial ends at a moment (often midnight at the end of its last day), so the day shown is
 * the one just before that moment: "26 Dec" for a trial that ends at 00:00 on 27 December (defect 84).
 */
export function formatTrialEnd(value: string | null, empty = 'None'): string {
  return value ? sydneyDayFormat.format(new Date(Date.parse(value) - 1000)) : empty;
}

const moneyFormat = new Intl.NumberFormat('en-AU', { style: 'currency', currency: 'AUD' });

/** Cents to "$85.00". */
export function formatMoney(cents: number): string {
  return moneyFormat.format(cents / 100);
}

/** GST is 10%, added on top, rounded to the cent (matches the server). */
export function gstOf(cents: number): number {
  return Math.round(cents * 0.1);
}

/** "85" or "85.5" or "$1,234.50" to cents; null when it isn't a sensible amount. */
export function parseDollars(text: string): number | null {
  const cleaned = text.replace(/[$,\s]/g, '');
  if (!/^\d+(\.\d{1,2})?$/.test(cleaned)) return null;
  return Math.round(parseFloat(cleaned) * 100);
}

/** Plain names for staff (the same words the server uses). */
export const statusLabels: Record<BillingStatus, string> = {
  pending_activation: 'Waiting for email confirmation',
  trial: 'On trial',
  trial_extended: 'Trial extended',
  trial_expired: 'Trial ended',
  active: 'Paying',
  past_due: 'Payment overdue',
  grace_period: 'Last days to pay',
  suspended: 'Suspended for non-payment',
  cancellation_scheduled: 'Cancelling at period end',
  cancelled: 'Cancelled',
  reactivated: 'Paying again',
};

export const statusTone: Record<BillingStatus, 'ok' | 'warn' | 'bad' | 'neutral'> = {
  pending_activation: 'neutral',
  trial: 'neutral',
  trial_extended: 'neutral',
  trial_expired: 'bad',
  active: 'ok',
  past_due: 'warn',
  grace_period: 'warn',
  suspended: 'bad',
  cancellation_scheduled: 'warn',
  cancelled: 'bad',
  reactivated: 'ok',
};

export function intervalLabel(interval: BillingInterval): string {
  return interval === 'year' ? 'Annual' : 'Monthly';
}
