// Types and calls for Journeys: branching email, SMS and task flows in Email, SMS & reviews.
import { api } from "../api";

const base = "/api/marketing/engage/journeys";

export type JourneyStatus = "draft" | "active" | "paused";
export type StepKind =
  "email" | "sms" | "task" | "wait" | "wait-until" | "branch" | "end";
export type TriggerKind = "tag" | "lead-status" | "trial-state";
export type ConditionKind =
  | "clicked"
  | "opened"
  | "lead-status"
  | "onboarding-at-least"
  | "active-within-days"
  | "has-tag";

export const stepKinds: { value: StepKind; label: string }[] = [
  { value: "email", label: "Send email" },
  { value: "sms", label: "Send SMS" },
  { value: "task", label: "Create a task for the owner" },
  { value: "wait", label: "Wait" },
  { value: "wait-until", label: "Wait until something happens" },
  { value: "branch", label: "If / else" },
  { value: "end", label: "End" },
];

export const conditionKinds: { value: ConditionKind; label: string }[] = [
  { value: "clicked", label: "Clicked a link in an email" },
  { value: "opened", label: "Opened an email" },
  { value: "lead-status", label: "Lead status is" },
  { value: "onboarding-at-least", label: "Onboarding is at least (%)" },
  { value: "active-within-days", label: "Used Kavanii in the last (days)" },
  { value: "has-tag", label: "Has the tag" },
];

export const triggerKinds: { value: TriggerKind; label: string }[] = [
  { value: "trial-state", label: "A practice reaches a trial stage" },
  { value: "lead-status", label: "A lead reaches a status" },
  { value: "tag", label: "Someone has a tag" },
];

export interface JourneySummary {
  id: string;
  name: string;
  status: JourneyStatus;
  triggerKind: TriggerKind;
  triggerValue: string;
  trigger: string;
  campaignId: string | null;
  campaignName: string | null;
  exitOnCustomer: boolean;
  startKey: string;
  version: number;
  templateKey: string | null;
  stepCount: number;
  locked: boolean;
  updatedUtc: string;
  enrolled: { active: number; completed: number; stopped: number };
}

export interface JourneyStepDto {
  key: string;
  kind: StepKind;
  label: string;
  contentDraftId: string | null;
  contentTitle: string | null;
  contentStatus: string | null;
  ready: boolean | null;
  waitHours: number;
  timeoutHours: number;
  conditionKind: ConditionKind | null;
  conditionValue: string | null;
  refKey: string | null;
  taskTitle: string | null;
  nextKey: string | null;
  yesKey: string | null;
  noKey: string | null;
  condition: string | null;
  passed: number;
  waiting: number;
  sent: number;
  opened: number;
  clicked: number;
}

export interface JourneyPerson {
  id: string;
  subscriberId: string;
  name: string | null;
  status: "active" | "completed" | "stopped";
  exitReason: string | null;
  note: string | null;
  currentKey: string;
  nextRunUtc: string;
  enrolledUtc: string;
  path: { stepKey: string; outcome: string; atUtc: string }[];
}

export interface JourneyDetail {
  journey: JourneySummary;
  problems: string[];
  steps: JourneyStepDto[];
  enrolments: JourneyPerson[];
}

export interface JourneyStepInput {
  key: string;
  kind: StepKind;
  label?: string | null;
  contentDraftId?: string | null;
  waitHours?: number;
  timeoutHours?: number;
  conditionKind?: string | null;
  conditionValue?: string | null;
  refKey?: string | null;
  taskTitle?: string | null;
  nextKey?: string | null;
  yesKey?: string | null;
  noKey?: string | null;
}

export interface JourneyInput {
  name: string;
  triggerKind: TriggerKind;
  triggerValue: string;
  campaignId?: string | null;
  exitOnCustomer: boolean;
  startKey: string;
  steps: JourneyStepInput[];
}

export interface JourneyTemplate {
  key: string;
  name: string;
  description: string;
  triggerKind: TriggerKind;
  triggerValue: string;
}

export const getJourneys = () =>
  api<{ items: JourneySummary[] }>(base).then((r) => r.items);
export const getJourneyTemplates = () =>
  api<{ items: JourneyTemplate[] }>(`${base}/templates`).then((r) => r.items);
export const getJourney = (id: string) => api<JourneyDetail>(`${base}/${id}`);
export const createJourney = (input: JourneyInput) =>
  api<JourneySummary>(base, { method: "POST", body: input });
export const updateJourney = (id: string, input: JourneyInput) =>
  api<JourneySummary>(`${base}/${id}`, { method: "PUT", body: input });
export const createJourneyFromTemplate = (key: string) =>
  api<JourneyDetail>(`${base}/templates/${key}`, { method: "POST" });
export const journeyAction = (
  id: string,
  action: "activate" | "pause" | "copy",
) => api<JourneySummary>(`${base}/${id}/${action}`, { method: "POST" });
export const removeFromJourney = (id: string, enrolmentId: string) =>
  api<unknown>(`${base}/${id}/enrolments/${enrolmentId}/remove`, {
    method: "POST",
  });
