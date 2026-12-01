# Kavanii ↔ Back Office: practice access (practice master password reset)

To be merged into `docs/api-contract.md` as a new section. Same authentication rules as contract section 1.

A practice's owner (the **practice master**, the Kavanii user who signed the practice up) is locked out. A Back Office
support executive verifies the caller and asks Kavanii to email a one-time reset link. **Support never sees, sets or
reads a password.** Kavanii:

- sends the link **only to the user's registered email address** (after an approved email change, the new registered
  address; the old address is told about the change);
- alerts the owner by **email and SMS** that a reset was requested from Kavanii Support;
- **never returns the link, a token or a password** in any answer, and never puts them in logs.

The Back Office does the caller checks (name on the account, the last 3 digits of the ABN, and a 6-digit code it emails
to the registered address), a second approver for an email change, an MFA reset or a risk flag, and the audit trail.

## Scope

`access.reset` (new) on the `backoffice` client, for all three calls below. Add it on Kavanii:

```
ServiceApi:Clients:backoffice:Scopes = practices.read subscriptions.write tickets.notify access.reset
```

`practices.read` is still needed for the practice summary (the ABN check uses its `abn`). A token without
`access.reset` → `403`.

## 1. Owners: `GET {kavanii}/service/v1/practices/{practiceId}/owners`

```json
{ "practiceId": "guid",
  "owners": [ { "userId": "guid", "name": "Ada Lovelace", "email": "ada@example.com", "isMaster": true,
                "mfaEnabled": true, "lastLoginUtc": "2026-11-30T22:10:00Z" or null,
                "failedLoginsToday": 4, "locked": false } ] }
```

- Exactly one owner has `isMaster: true` (none only if the practice has no master yet).
- `failedLoginsToday`: failed sign-ins for that user since midnight, practice local time. The Back Office flags 3 or more
  and asks for team lead approval.
- `locked`: Kavanii has locked sign-in for that user (too many failures).
- No password hash, MFA secret, recovery code or session data. No patient data.
- `404 { "error": "not_found" }` for an unknown practice.

## 2. Send a reset link: `POST {kavanii}/service/v1/practices/{practiceId}/users/{userId}/password-reset`

```json
{ "requestId": "guid", "signOutAllSessions": true, "resetMfa": false,
  "requestedBy": "Sam Support", "ticketRef": "ticket guid or call reference, or null",
  "newEmail": "ada@newpractice.com.au" or null }
```

`200`:

```json
{ "requestId": "guid", "linkExpiresUtc": "2026-12-01T03:00:00Z", "duplicate": false }
```

- Kavanii makes a single-use link (suggested lifetime 60 minutes) and emails it to the user's registered address. A new
  link makes any earlier unused link for that user stop working.
- `signOutAllSessions`: end every session and refresh token for the user now.
- `resetMfa`: remove the user's MFA so they enrol again after choosing a password. The Back Office only sends `true`
  after a second staff member approved it.
- `newEmail` (optional): change the registered email first (approved in the Back Office by a second staff member), send
  the link to the new address and tell the old address. Kavanii validates it (`400` if invalid or used by another user).
- `requestedBy` and `ticketRef` go in Kavanii's own audit and in the alert to the owner ("Kavanii Support (Sam) sent a
  password reset link"). No other staff data.
- Kavanii alerts the owner by **email and SMS** (to the mobile on their Kavanii profile, if any), whatever the options.
- **Idempotent by `requestId`.** The same `requestId` again → the same answer with `"duplicate": true`; no second email,
  SMS or link. A `requestId` already used for another user → `409 { "error": "conflict" }`.
- **Never** returns the link, its token or any password.

Errors: `400 { "error": "invalid_request", "message": "..." }` (bad `newEmail`, user isn't an owner of the practice),
`403` (missing `access.reset`), `404 { "error": "not_found" }` (practice or user), `409` (see above),
`429` (more than 5 resets for the user in an hour), `5xx` (try again later; the Back Office retries with the same
`requestId`).

## 3. Revoke: `POST {kavanii}/service/v1/practices/{practiceId}/users/{userId}/password-reset/{requestId}/revoke`

Body `{ "requestId": "guid" }`. `200 { "revoked": true }`. The link stops working at once. Idempotent: revoking an already
revoked, used or expired link also answers `200` (`revoked: true`). Unknown `requestId` for that user → `404`.
Kavanii tells the owner by email that the link was cancelled.

## Back Office side (for reference, staff only)

`/api/practice-access` (Support, Admin, Platform Owner): `GET accounts/{accountId}`, `POST requests`, `GET requests/{id}`,
`POST requests/{id}/checks | send-code | verify-code | reset | approve | retry | resend | revoke`.

- Email code: 6 digits, stored only as an HMAC hash, 10 minutes, 3 wrong tries lock the request.
- Approval by a team lead (`PracticeAccess:TeamLeadEmails`), Admin or Platform Owner who isn't the requester for an email
  change, an MFA reset, a call from a number not on the customer's contacts, or 3+ failed sign-ins today.
- Resend makes a new request id (revoking the earlier link) while the checks are under 30 minutes old.
- Every step is audited against `ORG-xxxxxx (<account id>)` so it shows on the Customer 360 timeline: who, when, ticket,
  call, checks passed. Never codes, links or full email addresses.
