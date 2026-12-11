// Types and calls for the Chats screen (/api/support/chats and friends).
import { api, type Availability, type ChatState, type TicketDetail } from '../api';
import type { KbArticle } from './knowledgeApi';

/** Where the chat started: inside Kavanii (a signed-in practice user) or on the website (an anonymous visitor). */
export type ChatSource = 'kavanii' | 'website';

/** Who has the chat: Kavanii's automated assistant, or a person. */
export type ChatHandler = 'ai' | 'person';

export const chatSourceLabels: Record<ChatSource, string> = {
  kavanii: 'In Kavanii',
  website: 'Website visitor',
};

export interface ChatQueueRow {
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
  source: ChatSource;
  handler: ChatHandler;
  handoverReason: string | null;
  /** When it started waiting for a person (the hand-over, or the start). */
  queuedUtc: string;
  firstReplyDueUtc: string;
  firstReplyUtc: string | null;
  offeredToId: string | null;
  offeredToName: string | null;
  /** Linked to a customer (always true for chats from Kavanii). */
  verified: boolean;
  csatScore: number | null;
  /** The latest message from the customer or support (for the new-message sound). */
  lastMessageId?: number | null;
  lastFromCustomer?: boolean;
}

export interface ChatQueue {
  items: ChatQueueRow[];
  availability: Availability;
  maxChatsPerAgent: number;
  myActive: number;
  firstReplySeconds: number;
}

export interface ChatCustomer {
  accountId: string;
  practiceId: string;
  name: string;
  orgNumber: string | null;
  planCode: string | null;
  planName: string | null;
  status: string;
}

export interface ChatCallback {
  id: string;
  ticketId: string;
  name: string;
  phone: string;
  preferredTime: string | null;
  note: string | null;
  requestedBy: string;
  assigneeId: string | null;
  createdUtc: string;
  doneUtc: string | null;
  doneBy: string | null;
}

export interface ChatContext {
  chatId: string;
  ticketId: string;
  number: string;
  state: ChatState;
  source: ChatSource;
  handler: ChatHandler;
  handoverReason: string | null;
  customer: ChatCustomer | null;
  visitor: { name: string | null; email: string | null; verified: boolean };
  openTickets: { id: string; number: string; subject: string; status: string }[];
  module: string | null;
  suggestion: { articleId: string; articleTitle: string; draft: string } | null;
  callbacks: ChatCallback[];
  sla: { queuedUtc: string; dueUtc: string; firstReplyUtc: string | null; seconds: number; withAssistant: boolean };
  csat: { score: number | null; comment: string | null; how: string };
  articleBaseUrl: string | null;
}

export interface CallbackInput {
  name: string | null;
  phone: string;
  preferredTime: string | null;
  note: string | null;
}

export const chatsApi = {
  queue: () => api<ChatQueue>('/api/support/chats'),
  context: (id: string) => api<ChatContext>(`/api/support/chats/${id}/context`),
  ticket: (ticketId: string) => api<TicketDetail>(`/api/support/tickets/${ticketId}`),
  accept: (id: string) => api<TicketDetail>(`/api/support/chats/${id}/accept`, { method: 'POST' }),
  send: (id: string, text: string) => api<TicketDetail>(`/api/support/chats/${id}/messages`, { method: 'POST', body: { text } }),
  end: (id: string) => api<TicketDetail>(`/api/support/chats/${id}/end`, { method: 'POST' }),
  transfer: (id: string, staffId: string, note: string | null) =>
    api<TicketDetail>(`/api/support/chats/${id}/transfer`, { method: 'POST', body: { staffId, note } }),
  attach: (id: string, text: string, attachments: { fileName: string; contentBase64: string }[]) =>
    api<TicketDetail>(`/api/support/chats/${id}/attachments`, { method: 'POST', body: { text, attachments } }),
  callback: (ticketId: string, body: CallbackInput) =>
    api<ChatCallback>(`/api/support/tickets/${ticketId}/callbacks`, { method: 'POST', body }),
  callbackDone: (id: string) => api<ChatCallback>(`/api/support/callbacks/${id}/done`, { method: 'POST' }),
  linkPractice: (ticketId: string, practiceId: string) =>
    api<TicketDetail>(`/api/support/tickets/${ticketId}/practice`, { method: 'POST', body: { practiceId } }),
  practices: (search: string) =>
    api<{ items: { practiceId: string; name: string }[] }>(`/api/support/practices?search=${encodeURIComponent(search)}`),
  knownIssues: (module: string | null) =>
    api<{ items: KbArticle[] }>(`/api/knowledge/known-issues?module=${encodeURIComponent(module ?? '')}`),
  articles: (search: string) => {
    const params = new URLSearchParams({ search, status: 'published', pageSize: '10', page: '1' });
    return api<{ items: KbArticle[] }>(`/api/knowledge?${params}`);
  },
};

/** The link to put in a chat for an article: its Kavanii help guide, else the published knowledge base address. */
export function articleLink(a: Pick<KbArticle, 'externalHelpUrl' | 'slug'>, baseUrl: string | null): string | null {
  if (a.externalHelpUrl) return a.externalHelpUrl;
  return baseUrl ? `${baseUrl.replace(/\/+$/, '')}/${a.slug}` : null;
}

/** "45 s", "3 min", "1 h 5 min". */
export function formatWait(ms: number): string {
  const s = Math.max(0, Math.floor(ms / 1000));
  if (s < 60) return `${s} s`;
  const m = Math.floor(s / 60);
  if (m < 60) return `${m} min`;
  const h = Math.floor(m / 60);
  return m % 60 === 0 ? `${h} h` : `${h} h ${m % 60} min`;
}

/** Reads a file as base64 (without the data: prefix). */
export function readBase64(file: File): Promise<string> {
  return new Promise((resolve, reject) => {
    const reader = new FileReader();
    reader.onload = () => {
      const result = String(reader.result ?? '');
      resolve(result.slice(result.indexOf(',') + 1));
    };
    reader.onerror = () => reject(new Error("That file couldn't be read."));
    reader.readAsDataURL(file);
  });
}
