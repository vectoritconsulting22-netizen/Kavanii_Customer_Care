// Types and calls for website forms (Forms tab) and the weekly growth report card (Automation tab).
import { api } from "../api";

const base = "/api/marketing";

export interface FormField {
  key: string;
  required: boolean;
}

export interface LeadForm {
  id: string;
  name: string;
  type: string;
  typeLabel: string;
  active: boolean;
  fields: FormField[];
  consentEmailText: string | null;
  consentSmsText: string | null;
  thanksMessage: string;
  redirectUrl: string | null;
  tag: string | null;
  campaignId: string | null;
  campaignName: string | null;
  captcha: boolean;
  submissions: number;
  lastSubmissionUtc: string | null;
  createdBy: string;
  createdUtc: string;
  updatedUtc: string;
}

export interface FormList {
  items: LeadForm[];
  types: { key: string; label: string }[];
  fields: { key: string; label: string }[];
  canManage: boolean;
  /** Whether the Cloudflare Turnstile keys are set, so a captcha can be turned on. */
  captchaReady: boolean;
}

export interface FormInput {
  name: string;
  type: string;
  active: boolean;
  fields: FormField[];
  consentEmailText: string;
  consentSmsText: string;
  thanksMessage: string;
  redirectUrl: string;
  tag: string;
  campaignId: string | null;
  captcha: boolean;
}

export interface FormDetail {
  form: LeadForm;
  embed: string;
  pageUrl: string;
}

export interface FormSubmissionRow {
  id: string;
  submittedUtc: string;
  leadId: string;
  pageUrl: string | null;
  emailConsent: boolean;
  smsConsent: boolean;
  practiceName: string | null;
  contactName: string | null;
  contactEmail: string | null;
}

export const getForms = () => api<FormList>(`${base}/forms`);
export const getForm = (id: string) => api<FormDetail>(`${base}/forms/${id}`);
export const getFormSubmissions = (id: string) =>
  api<{ items: FormSubmissionRow[]; total: number }>(
    `${base}/forms/${id}/submissions`,
  );
export const createForm = (input: FormInput) =>
  api<LeadForm>(`${base}/forms`, { method: "POST", body: input });
export const updateForm = (id: string, input: FormInput) =>
  api<LeadForm>(`${base}/forms/${id}`, { method: "PUT", body: input });

// ---------- Weekly growth report ----------

export interface WeeklyReportView {
  recipients: string;
  effectiveRecipients: string[];
  usingDefault: boolean;
  lastSentWeek: string | null;
  lastSentUtc: string | null;
  schedule: string;
  preview: { subject: string; text: string; weekFrom: string; weekTo: string };
  canManage: boolean;
}

export const getWeeklyReport = () =>
  api<WeeklyReportView>(`${base}/weekly-report`);
export const saveWeeklyReport = (recipients: string) =>
  api<WeeklyReportView>(`${base}/weekly-report`, {
    method: "PUT",
    body: { recipients },
  });
export const sendWeeklyReportTest = () =>
  api<{ sentTo: string; realEmail: boolean }>(`${base}/weekly-report/test`, {
    method: "POST",
  });
