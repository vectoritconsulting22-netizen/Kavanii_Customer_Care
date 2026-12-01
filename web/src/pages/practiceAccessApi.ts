// Types for practice master password reset (support): /api/practice-access.
// Support never sees, sets or reads a password. Codes and links never come back from the API.

export type ResetState = 'verifying' | 'ready' | 'needs-approval' | 'sent' | 'revoked' | 'failed' | 'locked';

export type ResetCheck = 'name' | 'abn-last3' | 'email-code';

export type ResetRisk = 'unknown-caller' | 'failed-logins';

export interface MasterUser {
  name: string;
  emailMasked: string;
  mfaEnabled: boolean;
  lastLoginUtc: string | null;
  failedLoginsToday: number;
  locked: boolean;
}

export interface PasswordReset {
  id: string;
  accountId: string;
  practiceId: string;
  ownerName: string;
  targetEmailMasked: string;
  mfaEnabled: boolean;
  lastLoginUtc: string | null;
  failedLoginsToday: number;
  ticketId: string | null;
  callRef: string | null;
  requestedById: string;
  requestedByName: string;
  state: ResetState;
  checksPassed: ResetCheck[];
  /** The checks can be reused (resend) until this time. */
  checksValidUntilUtc: string | null;
  codeSent: boolean;
  codeExpiresUtc: string | null;
  codeTriesLeft: number;
  riskFlags: ResetRisk[];
  suggestTeamLeadApproval: boolean;
  approvalReasons: string[];
  reason: string | null;
  signOutAllSessions: boolean;
  resetMfa: boolean;
  newEmailMasked: string | null;
  approvedByName: string | null;
  approvedUtc: string | null;
  /** True for a team lead, Admin or Platform Owner who didn't make the request, while it waits for approval. */
  canApprove: boolean;
  linkSentUtc: string | null;
  linkExpiresUtc: string | null;
  /** Kavanii alerts the owner by email and SMS when it sends the link. */
  ownerAlerted: boolean;
  kavaniiRequestId: string | null;
  resendOfId: string | null;
  replacedById: string | null;
  canResend: boolean;
  error: string | null;
  createdUtc: string;
  updatedUtc: string;
}

export interface PracticeAccessOverview {
  accountId: string;
  orgNumberText: string;
  practiceName: string;
  master: MasterUser | null;
  kavaniiError: string | null;
  canApprove: boolean;
  requests: PasswordReset[];
}

export interface StartResetInput {
  accountId: string;
  ticketId?: string | null;
  callRef?: string | null;
  callerPhone?: string | null;
}

export interface SendResetInput {
  reason: string;
  signOutAllSessions: boolean;
  resetMfa: boolean;
  emailChanged: boolean;
  newEmail: string | null;
}

export const stateLabels: Record<ResetState, string> = {
  verifying: 'Verifying caller',
  ready: 'Ready to send',
  'needs-approval': 'Waiting for team lead approval',
  sent: 'Link sent',
  revoked: 'Revoked',
  failed: 'Failed',
  locked: 'Locked (3 wrong codes)',
};

export const riskLabels: Record<ResetRisk, string> = {
  'unknown-caller': "Call from a number that isn't on the customer's contacts",
  'failed-logins': 'Kavanii reports 3 or more failed sign-ins today',
};

/** The request still being worked on, if any. */
export function activeRequest(requests: PasswordReset[]): PasswordReset | null {
  return requests.find((r) => r.state !== 'revoked' && r.state !== 'locked' && r.replacedById === null) ?? null;
}
