// Types for the Customers (native CRM) API: /api/customers.
import type { BillingInterval, BillingStatus } from '../api';

export interface StaffRef {
  id: string;
  name: string;
}

export interface CustomerRow {
  id: string;
  practiceId: string;
  orgNumber: number | null;
  orgNumberText: string;
  name: string;
  specialty: string | null;
  planCode: string | null;
  planName: string | null;
  status: BillingStatus;
  accountManagerId: string | null;
  accountManagerName: string | null;
  openTickets: number;
}

export interface CustomerPage {
  items: CustomerRow[];
  total: number;
  page: number;
  pageSize: number;
  /** How many of each status match the other filters. */
  statusCounts?: Record<BillingStatus, number>;
}

export type ContactRole = 'owner' | 'practice-manager' | 'billing' | 'other';

export interface CustomerOptions {
  managers: StaffRef[];
  specialties: string[];
  contactRoles: { value: ContactRole; label: string }[];
}

export interface Contact {
  id: string;
  name: string;
  email: string | null;
  phone: string | null;
  role: ContactRole;
  roleLabel: string;
  isPrimary: boolean;
  notes: string | null;
  createdUtc: string;
  updatedUtc: string;
  isArchived: boolean;
}

export interface ContactInput {
  name: string;
  email: string;
  phone: string;
  role: ContactRole;
  isPrimary: boolean;
  notes: string;
}

export interface Note {
  id: string;
  staffId: string;
  staffName: string;
  text: string;
  createdUtc: string;
}

export interface SubscriptionSummary {
  status: BillingStatus;
  planCode: string | null;
  planName: string | null;
  interval: BillingInterval;
  places: number;
  priceExGstCents: number;
  currentPeriodEndUtc: string | null;
  cancelAtPeriodEnd: boolean;
  paymentMethodLabel: string | null;
  hasStripeSubscription: boolean;
  billingLink: string;
}

export interface TrialSummary {
  status: BillingStatus;
  onTrial: boolean;
  trialStartedUtc: string | null;
  trialEndsUtc: string | null;
  daysLeft: number | null;
  salesRep: StaffRef | null;
  onboardingPercent: number | null;
  lastActiveUtc: string | null;
}

export interface TicketBrief {
  id: string;
  number: string;
  subject: string;
  status: string;
  createdUtc: string;
  updatedUtc: string;
  link: string;
}

export interface SupportSummary {
  openTickets: number;
  totalTickets: number;
  lastTicket: TicketBrief | null;
  recent: TicketBrief[];
  link: string;
}

export type TimelineKind = 'ticket' | 'billing' | 'note' | 'contact' | 'profile' | 'activity';

export interface TimelineItem {
  kind: TimelineKind;
  whenUtc: string;
  title: string;
  detail: string | null;
  by: string | null;
  link: string | null;
}

export interface CustomerDetail {
  id: string;
  practiceId: string;
  orgNumber: number | null;
  orgNumberText: string;
  name: string;
  specialty: string | null;
  locations: number | null;
  status: BillingStatus;
  planCode: string | null;
  planName: string | null;
  interval: BillingInterval;
  places: number;
  customerSinceUtc: string;
  accountManager: StaffRef | null;
  salesRep: StaffRef | null;
  owner: Contact | null;
  primaryContact: Contact | null;
  contacts: Contact[];
  subscription: SubscriptionSummary;
  trial: TrialSummary;
  support: SupportSummary;
  timeline: TimelineItem[];
}

export interface ProfileInput {
  specialty: string | null;
  locations: number | null;
  accountManagerId: string | null;
}

export interface LookupMatch {
  id: string;
  orgNumber: number | null;
  orgNumberText: string;
  name: string;
  planCode: string | null;
  planName: string | null;
  status: BillingStatus;
  openTickets: number;
  contactName: string;
  contactRole: string;
}

export const timelineKindLabels: Record<TimelineKind, string> = {
  ticket: 'Ticket',
  billing: 'Billing',
  note: 'Note',
  contact: 'Contact',
  profile: 'Profile',
  activity: 'Activity',
};

/** Same limit as the server. */
export const maxNoteLength = 4000;
