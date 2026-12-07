// Types for the money screens (Phase 2): invoices, payments and refunds, unpaid invoices, approvals, disputes, export.

export interface MoneySettings {
  approvalThresholdCents: number;
  aiCreditCents: number;
  smsCreditCents: number;
  reminderDays: number[];
  accountCodeSubscription: string;
  accountCodeCredits: string;
  accountCodeOneOff: string;
  message?: string | null;
}

export interface BillingInvoice {
  id: string;
  rowId: number | null;
  accountId: string;
  practiceName: string;
  number: string | null;
  source: 'stripe' | 'zoho';
  kind: string;
  kindLabel: string;
  status: string;
  amountExGst: number;
  gst: number;
  totalIncGst: number;
  amountPaid: number;
  amountRemaining: number;
  date: string;
  dueDate: string | null;
  paidUtc: string | null;
  url: string | null;
  refunded: number;
  refundable: number;
  reducible: number;
  disputed: boolean;
}

export interface InvoicePage {
  page: number;
  pageSize: number;
  total: number;
  items: BillingInvoice[];
}

export interface Refund {
  id: number;
  accountId: string;
  practiceName: string;
  invoiceNumber: string | null;
  amountCents: number;
  status: string;
  reason: string | null;
  createdUtc: string;
  stripeRefundId: string;
  moneyRequestId: number | null;
}

export interface CreditNote {
  id: number;
  accountId: string;
  practiceName: string;
  number: string | null;
  invoiceNumber: string | null;
  amountCents: number;
  mode: string;
  status: string;
  reason: string | null;
  createdUtc: string;
  source: string;
  moneyRequestId: number | null;
}

export interface Payment {
  date: string;
  accountId: string;
  practiceName: string;
  source: string;
  invoiceNumber: string | null;
  amountCents: number;
  method: string | null;
  reference: string | null;
}

export interface Dispute {
  id: number;
  accountId: string | null;
  practiceName: string | null;
  invoiceNumber: string | null;
  amountCents: number;
  reason: string;
  status: string;
  statusLabel: string;
  open: boolean;
  evidenceDueUtc: string | null;
  outcome: string | null;
  createdUtc: string;
  closedUtc: string | null;
  stripeUrl: string;
}

export type Bucket = 'current' | '1-30' | '31-60' | '61-90' | '90+';
export const buckets: Bucket[] = ['current', '1-30', '31-60', '61-90', '90+'];
export const bucketLabels: Record<Bucket, string> = {
  current: 'Not yet due',
  '1-30': '1 to 30 days late',
  '31-60': '31 to 60 days late',
  '61-90': '61 to 90 days late',
  '90+': 'Over 90 days late',
};

export interface OutstandingRow {
  id: string;
  rowId: number | null;
  accountId: string;
  practiceName: string;
  orgNumber: string | null;
  source: string;
  number: string | null;
  kind: string;
  amountRemaining: number;
  total: number;
  dueOn: string;
  daysOverdue: number;
  bucket: Bucket;
  attempts: number;
  nextRetryUtc: string | null;
  lastReminderUtc: string | null;
  disputed: boolean;
  url: string | null;
  accountStatus: string;
  accountStatusLabel: string;
}

export interface Outstanding {
  items: OutstandingRow[];
  bucketCents: Record<Bucket, number>;
  bucketCounts: Record<Bucket, number>;
  totalCents: number;
  reminderDays: number[];
  stripeConnected: boolean;
}

export interface Reminder {
  id: number;
  kind: string;
  step: number | null;
  sentTo: string | null;
  outcome: string;
  error: string | null;
  sentByName: string | null;
  sentUtc: string;
  invoiceNumber: string | null;
}

export type MoneyKind = 'refund' | 'credit_note' | 'one_off_charge' | 'credit_adjustment' | 'discount';
export type MoneyStatus = 'pending_approval' | 'approved' | 'done' | 'failed' | 'rejected' | 'cancelled';

export interface MoneyRequest {
  id: number;
  accountId: string;
  practiceName: string;
  kind: MoneyKind;
  kindLabel: string;
  summary: string;
  amountCents: number;
  reason: string;
  status: MoneyStatus;
  statusLabel: string;
  needsApproval: boolean;
  requestedByName: string;
  requestedUtc: string;
  decidedByName: string | null;
  decidedUtc: string | null;
  rejectReason: string | null;
  outcome: string | null;
  attempts: number;
  mine: boolean;
  canApprove: boolean;
  canCancel: boolean;
  canRetry: boolean;
}

export interface MoneyResult {
  ok: boolean;
  pending: boolean;
  message: string;
  request: MoneyRequest | null;
}

export interface AccountMoney {
  invoices: BillingInvoice[];
  refunds: Refund[];
  creditNotes: CreditNote[];
  disputes: Dispute[];
  requests: MoneyRequest[];
  reminders: Reminder[];
  settings: MoneySettings;
  openDisputes: number;
  outstandingCents: number;
  stripeConnected: boolean;
  kavaniiConnected: boolean;
  lastRefreshedUtc: string | null;
}

export interface MoneyOverview {
  pendingApprovals: number;
  myPending: number;
  waitingForMe: number;
  failed: number;
  openDisputes: number;
  outstandingCents: number;
  overdueInvoices: number;
}

export const statusTones: Record<MoneyStatus, 'ok' | 'warn' | 'bad' | 'neutral'> = {
  pending_approval: 'warn',
  approved: 'neutral',
  done: 'ok',
  failed: 'bad',
  rejected: 'neutral',
  cancelled: 'neutral',
};

export const exportKinds: { id: string; label: string; help: string }[] = [
  { id: 'invoices', label: 'Invoices', help: 'Every Stripe and Zoho invoice dated in the range, with GST.' },
  { id: 'payments', label: 'Payments', help: 'Money received in the range, from Stripe and Zoho.' },
  { id: 'refunds', label: 'Refunds', help: 'Money paid back in the range.' },
  { id: 'credit-notes', label: 'Credit notes', help: 'Credit notes made in the range.' },
  { id: 'xero', label: 'Xero sales invoices', help: 'Ready for Xero’s sales invoice import. Choose “Tax exclusive” when importing.' },
  { id: 'transactions', label: 'All transactions', help: 'Invoices, payments, refunds and credit notes in one list, by date.' },
];
