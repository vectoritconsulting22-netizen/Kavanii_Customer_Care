// Types and calls for the content calendar and "Make social posts" (/api/marketing/calendar, /studio/items/{id}/repurpose).
import { api } from "../api";

const base = "/api/marketing";

export type CalendarKind =
  | "content"
  | "blog-slot"
  | "campaign-start"
  | "campaign-end"
  | "ab-test"
  | "email";

export interface ContentCalendarEntry {
  key: string;
  kind: CalendarKind;
  title: string;
  channel: string | null;
  status: string;
  /** Sydney date, yyyy-MM-dd. */
  date: string;
  /** Sydney date and time, yyyy-MM-ddTHH:mm; null for all-day entries. */
  local: string | null;
  atUtc: string | null;
  link: string | null;
  campaignId: string | null;
  campaignName: string | null;
  itemId: string | null;
  canMove: boolean;
}

export interface ContentCalendar {
  from: string;
  to: string;
  timeZone: string;
  today: string;
  entries: ContentCalendarEntry[];
  campaigns: { id: string; name: string }[];
}

export const getContentCalendar = (
  from: string,
  to: string,
  channel: string,
  campaign: string,
) => {
  const q = new URLSearchParams({ from, to });
  if (channel) q.set("channel", channel);
  if (campaign) q.set("campaign", campaign);
  return api<ContentCalendar>(`${base}/calendar?${q}`);
};

export interface RepurposeOptions {
  canRepurpose: boolean;
  reason: string | null;
  articleUrl: string | null;
  aiAvailable: boolean;
  sourceCampaign: { id: string; name: string; channels: string[] };
  channels: { channel: string; label: string }[];
  campaigns: {
    id: string;
    name: string;
    channels: string[];
    contentMode: string | null;
  }[];
  existing: {
    id: string;
    channel: string;
    programId: string;
    status: string;
  }[];
}

export interface RepurposeResult {
  campaignId: string;
  campaignName: string;
  items: {
    id: string;
    channel: string;
    headline: string | null;
    copySource: string;
    status: string;
  }[];
  note: string | null;
  warning: string | null;
  link: string;
}

export const getRepurposeOptions = (id: string) =>
  api<RepurposeOptions>(`${base}/studio/items/${id}/repurpose-options`);
export const repurposeItem = (
  id: string,
  channels: string[],
  campaignId: string | null,
) =>
  api<RepurposeResult>(`${base}/studio/items/${id}/repurpose`, {
    method: "POST",
    body: { channels, campaignId },
  });
