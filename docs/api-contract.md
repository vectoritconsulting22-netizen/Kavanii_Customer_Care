# Kavanii ↔ Back Office API contract (v4)

The Kavanii Back Office runs Kavanii's own subscription billing (on Stripe) and support desk. It is a separate app with its
own database. Kavanii (the practice management app) and the Back Office talk to each other only through the APIs below.
Neither app reads the other's database.

- v1: authentication, health and a read-only practice summary (sections 1 to 4).
- v2: billing (section 5).
- v3: the support desk and live chat (section 6).
- v4: the subscription lifecycle, settings and trial credits (section 7; Platform Owner decisions D1, D2, D9, D13, 6 Dec 2026).

## 1. Authentication (both directions, same rules)

Each app issues tokens for calls **to itself** (OAuth 2.0 client credentials, RFC 6749 §4.4).

```
POST {app}/service/token            (Kavanii)
POST {app}/connect/token            (Back Office)
Content-Type: application/x-www-form-urlencoded

grant_type=client_credentials&client_id=<id>&client_secret=<secret>&scope=<space separated, optional>
```

200:

```json
{ "access_token": "<jwt>", "token_type": "Bearer", "expires_in": 900, "scope": "practices.read" }
```

400 `{ "error": "invalid_request" | "unsupported_grant_type" | "invalid_scope" }`, 401 `{ "error": "invalid_client" }`.

- Token: JWT, HS256, lifetime 15 minutes. Claims: `sub` = client id, `scope` (space separated), `iss`, `aud`.
  - Kavanii issues `iss` = `aud` = `kavanii-service`.
  - The Back Office issues `iss` = `aud` = `kavanii-backoffice-service`.
- Each app's signing key is its own (Kavanii: `ServiceApi:SigningKey`; Back Office: `ServiceApi:SigningKey`), at least 32
  bytes, never shared.
- Clients are configured on the receiving app as `ServiceApi:Clients:<clientId>:SecretSha256` (lower-case hex SHA-256 of
  the secret) and `ServiceApi:Clients:<clientId>:Scopes` (space separated). The plain secret is held only by the caller.
  Comparison is constant-time. No client configured = the token endpoint refuses everything.
- A requested scope the client doesn't hold → `invalid_scope`. No `scope` asked for → all the client's scopes.
- Calls: `Authorization: Bearer <access_token>`. Missing or bad token → 401; valid token without the scope → 403.
- The caller caches the token until 60 seconds before it expires.
- Every call is written to the receiving app's audit log: client id, method, path, status. Never bodies or secrets.
  (Back Office: calls without a valid token aren't written to the audit log, only to the server log, so a flood can't
  bury real entries.)
- HTTPS only outside a developer's machine.

## 2. Health

`GET {app}/health` — anonymous. 200 `{ "status": "ok" }` (Back Office adds `"database": "ok"`); 503 when not healthy.

## 3. Ping

`GET {kavanii}/service/v1/ping` and `GET {backoffice}/api/v1/ping` — any valid token.

```json
{ "service": "kavanii" | "backoffice", "clientId": "backoffice", "scopes": ["practices.read"], "time": "2026-11-30T10:00:00Z" }
```

## 4. Kavanii: practices (scope `practices.read`)

`GET {kavanii}/service/v1/practices?page=1&pageSize=100&search=` — every practice, for matching billing customers.

```json
{ "page": 1, "pageSize": 100, "total": 34,
  "items": [ { "practiceId": "guid", "name": "City Physio", "subscriptionId": "zoho id or null", "subscriptionStatus": "trial",
               "createdUtc": "2026-01-01T00:00:00Z" or null } ] }
```

`GET {kavanii}/service/v1/practices/{practiceId}/summary`

```json
{ "practiceId": "guid", "name": "City Physio", "abn": "12 345 678 901",
  "owners": [ { "name": "Ada Lovelace", "email": "ada@example.com" } ],
  "activePractitioners": 4, "activeStaff": 9, "locations": 2, "smsSentLast30Days": 812,
  "subscription": { "id": "zoho id or null", "status": "trial", "planCode": "KAV102", "places": 5,
                    "trialEndsAt": "2026-12-14T00:00:00Z" } }
```

404 `{ "error": "not_found" }` for an unknown practice. Patient data is never part of any response.

## 5. Billing (v2)

Decisions behind it: the five practitioner tiers are kept (1, 5, 8, 12, 15 practitioners; $40, $85, $130, $175, $265 a
month **excluding GST**); annual = 10 × monthly (2 months free); GST 10% is added on every invoice; card or BECS direct
debit; 14-day trial, no card. Practices still sign up through Kavanii's own sign-up page (a 14-day trial with one place);
the Back Office picks new practices up from `GET /service/v1/practices` every 15 minutes, so it never has to be public.

### 5.1 Kavanii: set a practice's subscription (scope `subscriptions.write`)

`PUT {kavanii}/service/v1/practices/{practiceId}/subscription`

```json
{ "status": "trial" | "active" | "past_due" | "cancelled" | "trial_expired",
  "planCode": "KAV102", "interval": "month" | "year", "places": 5,
  "trialEndsAt": "2026-12-14T00:00:00Z", "currentPeriodEnd": "2027-01-14T00:00:00Z", "cancelAtPeriodEnd": false }
```

200 `{ "practiceId": "guid", "status": "active", "places": 5, "provider": "backoffice" }`; 400 `{ "error": "invalid_request",
"message": "…" }` (unknown status, places under 1); 404 `not_found`.

- The first call marks the practice as billed by the Back Office (`Business.BillingProvider = "backoffice"`). From then on
  Kavanii ignores Zoho's subscription callback for that practice.
- Kavanii's existing access rules act on `status`: trial (until the trial end), active, past_due (7 days' grace, then
  paused), cancelled and trial_expired (paused). `places` becomes the practitioner limit.
- Idempotent: the same body twice changes nothing the second time.

### 5.2 Back Office: for Kavanii's Settings, Subscription (scopes `subscriptions.read` / `subscriptions.write`)

All amounts are in cents, AUD. 404 `{ "error": "not_found" }` when the Back Office doesn't know the practice.

`GET {backoffice}/api/v1/practices/{practiceId}/subscription` (read)

```json
{ "status": "trial", "planCode": "KAV102", "planName": "Up to 5 practitioners", "interval": "month", "places": 5,
  "trialEndsAt": "2026-12-14T00:00:00Z", "currentPeriodEnd": null, "cancelAtPeriodEnd": false,
  "nextPayment": { "dueAt": "2026-12-14T00:00:00Z", "amountExGst": 8500, "gst": 850, "amountIncGst": 9350 },
  "paymentMethod": { "type": "card" | "au_becs_debit" | null, "label": "Visa ending 4242" },
  "legacyPriceUntil": "2027-12-01T00:00:00Z",
  "plans": [ { "code": "KAV101", "name": "1 practitioner", "practitioners": 1, "monthlyExGst": 4000, "annualExGst": 40000 } ] }
```

`POST {backoffice}/api/v1/practices/{practiceId}/checkout` (write) `{ "planCode": "KAV105", "interval": "year", "returnUrl": "https://…" }`

- No Stripe subscription yet → 200 `{ "url": "<Stripe Checkout page>" }` (subscription mode, card or BECS direct debit).
- An existing subscription → the plan is changed in place, charged or credited pro rata → 200 `{ "url": null, "changed": true }`.
- `returnUrl` must start with one of `Kavanii:ReturnUrls` (comma separated); otherwise 400 `invalid_return_url`.

`POST {backoffice}/api/v1/practices/{practiceId}/portal` (write) `{ "returnUrl": "https://…" }` → 200 `{ "url": "<Stripe Customer
Portal>" }` to update the card or direct debit, see invoices, or cancel at the end of the period. 409 `{ "error": "no_customer" }`
before the practice has a Stripe customer.

`GET {backoffice}/api/v1/practices/{practiceId}/invoices` (read) → `{ "items": [ { "id": "in_…", "number": "KAV-0012",
"date": "…", "totalIncGst": 9350, "status": "paid" | "open" | "void" | "uncollectible", "pdfUrl": "<Stripe hosted PDF>" } ] }`
— only that practice's invoices, newest first, up to 24.

### 5.3 Stripe → Back Office

`POST {backoffice}/webhooks/stripe` (anonymous; `Stripe-Signature` checked with `Stripe:WebhookSecret`; each event id handled
once). Events: `checkout.session.completed`, `customer.subscription.created|updated|deleted`, `invoice.paid`,
`invoice.payment_failed`. After each, the Back Office sends the practice's status to Kavanii (5.1); if Kavanii can't be
reached, it retries from an outbox until it can.

## 6. Support desk and live chat (v3)

Decisions behind it: the desk's first release takes email in and gives Kavanii staff an agent console (phone comes later).
In Kavanii, help guides are suggested first
(Kavanii's own help, no Back Office call); "Talk to a person" starts a chat; with no agent available the message becomes a
ticket ("leave a message"). Every chat is saved as a ticket. Every signed-in Kavanii staff member can chat and raise
tickets and sees their own; the practice owner sees all the practice's tickets and chats. Live delivery to the person in
Kavanii uses Kavanii's SignalR, fed by the ticket-events call (6.4); polling `GET …/chats/{chatId}?after=` is the fallback.

The Back Office is Kavanii's only support desk: the Support Centre and "Talk to a person" always come here.

**No patient or clinical data goes to the Back Office.** Kavanii refuses text that looks like a Medicare or IHI number
before calling, and shows a warning not to attach patient information. Page context is a pattern (`/patients/edit/:id`),
never ids or query strings.

### 6.1 Common rules (Kavanii → Back Office)

Scopes: `tickets.write` for 6.2, `chat.write` for 6.3. A token without the scope → 403.

**The practice is always in the path** and comes from the signed-in person's Kavanii token, never from the browser. A
ticket or chat of another practice is `404 not_found`, exactly as if it didn't exist.

**The person** is sent on every call in two headers, set by Kavanii from the signed-in token:

```
X-Kavanii-User: <Kavanii user id, guid>
X-Kavanii-Owner: true | false        (true when the person holds the Owner role)
```

Missing or not a guid → `400 { "error": "invalid_request", "message": "X-Kavanii-User must be the Kavanii user id." }`.
Visibility: a ticket or chat is visible when its `raisedBy.userId` is that user, or when `X-Kavanii-Owner` is `true`.
A ticket that isn't visible is `404 not_found`. The Back Office trusts these headers only because the caller holds a
`tickets.write` / `chat.write` token, which only Kavanii's server has.

**Idempotency.** Calls that create something (`POST …/tickets`, `POST …/replies`, `POST …/chats`,
`POST …/chats/{chatId}/messages`) take an `Idempotency-Key` header (any string up to 100 characters; Kavanii uses a new
guid per user action and reuses it on a retry). The key is remembered per practice. The same key again from the **same
person** (`X-Kavanii-User`) returns the **same** resource with `200` (the first answer is `201`) and creates nothing. The
same key from another person of the practice → `409 idempotency_key_in_use`, and nothing of the first resource is shown.
Without the header the call still works but isn't protected against a retry.

**Errors** are JSON `{ "error": "<code>", "message": "<plain English, safe to show staff>" }`:

| Status | error | When |
| --- | --- | --- |
| 400 | `invalid_request` | a missing or bad field (the message says which) |
| 400 | `invalid_attachment` | not a PNG, JPG or PDF by its file signature, over 10 MB, or more than 3 files in one call |
| 404 | `not_found` | unknown item, another practice's item, or not visible to the person |
| 409 | `ticket_closed` | reply to a closed ticket (raise a new one) |
| 409 | `ticket_not_solved` | confirming or rating a ticket that isn't solved or closed (6.2) |
| 409 | `chat_ended` | message on an ended chat |
| 409 | `idempotency_key_in_use` | an `Idempotency-Key` another person of the practice already used |
| 429 | | more than `RateLimiting:ServicePermitsPerMinute` calls a minute from one IP |
| 413 | | body over 45 MB |

**Shapes.** Times are UTC ISO 8601 with `Z`. Ids are guids, except message ids, which are numbers that only go up
(`after=` uses them).

Ticket (a list item):

```json
{ "id": "guid", "number": "KAV-123", "subject": "Can't print invoices",
  "status": "open | pending | solved | closed",
  "source": "kavanii | chat | email | import",
  "category": "technical", "impact": "medium or null",
  "priority": "low | medium | high | urgent | null",
  "replyByUtc": "… or null",
  "raisedBy": { "userId": "guid or null", "name": "Ada Lovelace" },
  "mine": true,
  "chatId": "guid or null",
  "createdUtc": "…", "updatedUtc": "…" }
```

`priority` is set by the desk, not by the person raising the ticket: the AI reads a new ticket once, when it arrives, and
sets it (with the AI switched off, the keyword rules do); after that only an agent changes it. It's `null` until set.
`replyByUtc` is when support's first reply is due (the response target for the ticket's severity and the practice's
plan); it's `null` once support has replied, while the ticket is waiting on the customer, and when it isn't active.

`mine` is true when `raisedBy.userId` is the `X-Kavanii-User`. Ticket detail is a Ticket plus
`"description"` (the first message's text), `"messages": [ Message ]` (oldest first; public messages only, never
internal notes) and `"canReply"` (false when closed).

Message:

```json
{ "id": 4182, "from": "customer | support | system", "author": "Ada Lovelace",
  "text": "…", "createdUtc": "…",
  "attachments": [ { "id": "guid", "fileName": "screen.png", "contentType": "image/png", "size": 48211 } ] }
```

Statuses: `open` (support has it), `pending` (support is waiting on the customer), `solved`, `closed` (final; replies are
refused). A customer reply to a `pending` or `solved` ticket reopens it (`open`).

The desk works with finer statuses of its own and only ever sends these four. Its mapping: New, Assigned, Acknowledged,
In progress, Pending technical team, Pending third party, Escalated and Reopened are `open`; Pending customer is
`pending`; Resolved and Customer confirmation are `solved`; Closed and Duplicate are `closed`. A `ticket.status` event
(6.4) is sent only when one of these four changes. A `solved` ticket the person doesn't answer or confirm within 7 days
becomes `closed` on its own (with a `ticket.status` event).

`number` is the ticket's reference as text: `KAV-{year}-{000000}` for tickets raised from December 2026 (a sequence per
year, for example `KAV-2026-000123`); tickets raised earlier keep `KAV-1001` and so on. Kavanii shows it as given and
shouldn't parse it.

Attachments in a request: `"attachments": [ { "fileName": "screen.png", "contentBase64": "…" } ]`, up to 3 per call, each
a PNG, JPG or PDF of up to 10 MB, checked by file signature (the name and stated type are not trusted). The Back Office
stores the file name made safe.

### 6.2 Tickets (scope `tickets.write`)

`POST {backoffice}/api/v1/practices/{practiceId}/tickets`

```json
{ "subject": "Can't print invoices",
  "description": "When I press Print…",
  "category": "technical", "impact": "medium",
  "name": "Ada Lovelace", "email": "ada@example.com",
  "practiceName": "City Physio",
  "route": "/invoices/:id", "module": "Billing", "appVersion": "2026.11", "browser": "…",
  "attachments": [] }
```

`subject` is required (up to 150 characters), `description` 10 to 8000. `category` and `impact` use Kavanii's lists
(SupportCategories, SupportImpacts) and are optional: from December 2026 Kavanii no longer asks staff how urgent a ticket
is, and sends `impact` only for a security ticket (`critical`). A blank `impact` is stored as none; an unknown one is
refused. The AI sets the priority when the ticket arrives; when it isn't sure, the ticket goes straight to the least busy
available agent, who sets it. `name` and `email` are the person's, for the agent and email replies.
→ `201` Ticket detail (`source` = `kavanii`). The same `Idempotency-Key` → `200` with the same ticket.

`GET {backoffice}/api/v1/practices/{practiceId}/tickets?status=active&page=1&pageSize=50`
→ `200 { "page": 1, "pageSize": 50, "total": 3, "items": [ Ticket ] }`, latest activity first. `status` is optional
(`open`, `pending`, `solved`, `closed`, or `active` = open or pending). Staff get their own; the owner gets every ticket of
the practice. `pageSize` is 1 to 200.

`GET {backoffice}/api/v1/practices/{practiceId}/tickets/{ticketId}` → `200` Ticket detail, or `404 not_found`.

`POST {backoffice}/api/v1/practices/{practiceId}/tickets/{ticketId}/replies`
`{ "text": "Here's a screenshot.", "name": "Ada Lovelace", "attachments": [] }` (text 1 to 8000)
→ `201` Ticket detail. Reopens a `pending` or `solved` ticket; a `closed` one → `409 ticket_closed`. The person who
raised it or the owner may reply (anyone else gets `404`).

`GET {backoffice}/api/v1/practices/{practiceId}/tickets/{ticketId}/attachments/{attachmentId}` → `200` the file, with its
`Content-Type` and `Content-Disposition: attachment`. Only attachments on public messages of a visible ticket; anything
else is `404`.

`POST {backoffice}/api/v1/practices/{practiceId}/tickets/{ticketId}/confirm` (no body; added in v3.1, optional for
Kavanii) → `200` Ticket detail with `status` = `closed`: the person says a `solved` ticket is fixed. Already `closed` →
`200`, nothing changes. `open` or `pending` → `409 ticket_not_solved`. The person who raised it or the owner may confirm.

`POST {backoffice}/api/v1/practices/{practiceId}/tickets/{ticketId}/rating` `{ "score": 4, "comment": "Quick and clear." }`
(added in v3.1, optional for Kavanii) → `200` Ticket detail. Customer satisfaction for a `solved` or `closed` ticket:
`score` is a whole number 1 to 5 (else `400 invalid_request`), `comment` is optional, up to 1000 characters. A later
rating replaces the earlier one. `open` or `pending` → `409 ticket_not_solved`.

### 6.3 Chat (scope `chat.write`)

`GET {backoffice}/api/v1/chat/availability`

```json
{ "available": true,
  "agentsOnline": 2,
  "withinHours": true,
  "hours": { "timeZone": "Australia/Sydney", "days": "Mon-Fri", "opens": "08:00", "closes": "18:00",
             "text": "Monday to Friday, 8 am to 6 pm (Sydney time)" },
  "nextOpenUtc": null }
```

`available` = within support hours (`Support:Hours`, default Mon to Fri 08:00 to 18:00 Australia/Sydney) and at least one
agent online. An agent is online when a Support or Admin staff member has set themselves Available and their console has
checked in within the last 2 minutes. `nextOpenUtc` is the next opening time when outside hours, else null. No person
headers are needed for this call.

`POST {backoffice}/api/v1/practices/{practiceId}/chats`

```json
{ "text": "How do I add a second location?",
  "name": "Ada Lovelace", "email": "ada@example.com", "practiceName": "City Physio",
  "route": "/settings/locations", "module": "Settings",
  "leaveMessage": false }
```

`text` (1 to 2000) is the first message. `leaveMessage: true` means the person chose "leave a message".
→ `201 { "mode": "chat | ticket", "chat": Chat or null, "ticket": Ticket detail }`:

- An agent is available and `leaveMessage` isn't true → `mode` = `chat`: a chat in `waiting` plus its ticket
  (`source` = `chat`). Agents see it in their queue.
- Otherwise → `mode` = `ticket`, `chat` = null: the message is saved as a ticket (`source` = `chat`) and support replies
  later, by email and in Kavanii.

Chat:

```json
{ "chatId": "guid", "ticketId": "guid", "number": "KAV-124",
  "state": "waiting | active | ended",
  "agentName": "Sam or null",
  "startedUtc": "…", "endedUtc": null,
  "raisedBy": { "userId": "guid", "name": "Ada Lovelace" },
  "messages": [ Message ] }
```

`GET {backoffice}/api/v1/practices/{practiceId}/chats/{chatId}?after=4182` → `200` Chat whose `messages` are only those
with an id greater than `after` (all of them without it). This is the polling fallback: Kavanii polls every few seconds
while it has no live connection.

`POST {backoffice}/api/v1/practices/{practiceId}/chats/{chatId}/messages` `{ "text": "…", "name": "Ada Lovelace" }`
(text 1 to 2000) → `201` Message. An ended chat → `409 chat_ended` (the person can reply on the ticket instead).

`POST {backoffice}/api/v1/practices/{practiceId}/chats/{chatId}/end` → `200` Chat with `state` = `ended`. Ending an
ended chat changes nothing (still `200`). The ticket stays for support to finish.

### 6.4 Back Office → Kavanii: ticket events (scope `tickets.notify`)

`POST {kavanii}/service/v1/practices/{practiceId}/ticket-events`

```json
{ "eventId": "guid",
  "type": "ticket.replied | ticket.status | chat.accepted | chat.message | chat.ended",
  "userId": "guid",
  "ticketId": "guid", "number": "KAV-123", "status": "pending",
  "chatId": "guid or null",
  "agentName": "Sam or null",
  "message": "Message or null",
  "occurredUtc": "…" }
```

`eventId` is unique per event. `userId` is the Kavanii person to tell (who raised the ticket). `message` is set for
`chat.message` and `ticket.replied`.

→ `200 { "received": true, "duplicate": false }`. `400 invalid_request` for a bad body or unknown type; `404 not_found`
for an unknown practice, or a `userId` that isn't an active member of that practice. A 4xx is final: the Back Office
doesn't send that event again.

What Kavanii does:

- Sends a SignalR message `SupportEvent` (the body above) to that person's own browser sessions only.
- `ticket.replied` and `ticket.status` also add a bell item for that person ("Kavanii support replied to your ticket",
  "Ticket KAV-123 is now: Awaiting your reply"), linking to `/support/tickets/{ticketId}`. The bell text never carries the
  subject or message text. Chat messages don't ring the bell; the person is in the chat.
- Idempotent on `eventId`: the same event again → `200` with `duplicate: true`, and no second bell item.

The Back Office sends events from an outbox: a failure (Kavanii down, 5xx, timeout) waits 5 seconds, then 10, 20 and so
on up to 10 minutes between tries, and gives up after 2 days.

### 6.5 Email in (provider → Back Office)

`POST {backoffice}/webhooks/email`, header `X-Email-Key: <Email:InboundKey>` (compared in constant time), JSON from the
email provider's inbound parse (any provider that can post JSON, or a small adapter):

```json
{ "from": "ada@example.com", "fromName": "Ada Lovelace", "to": "support@kavanii.com.au",
  "subject": "Re: [KAV-123] Can't print invoices", "text": "…", "html": "…",
  "messageId": "<abc@mail.example>", "inReplyTo": "<kav-123-…@kavanii.com.au>",
  "attachments": [ { "fileName": "a.png", "contentType": "image/png", "contentBase64": "…" } ],
  "authenticated": true }
```

`html`, `inReplyTo`, `attachments` and `authenticated` are optional. `authenticated` is the email provider's verdict that
the `from` address passed SPF, DKIM or DMARC (true only when it did; missing = `false`). → `200 { "ticketId": "guid",
"number": "KAV-123", "threaded": true, "duplicate": false }`. A wrong or missing key → `401`. A body over 45 MB → `413`.
Calls to `/webhooks/*` share the per-IP limit of the service API (`RateLimiting:ServicePermitsPerMinute`, default 300 a
minute) → `429`.

- Threading: the ticket's reference in square brackets in the subject (`[KAV-2026-000123]`, or `[KAV-1001]` for older
  tickets), else `inReplyTo` matching a message the desk sent or received, **and** the sender
  (`from`) is the ticket's requester or has already emailed onto that ticket. Anyone else gets a new ticket. A reply to a
  closed ticket starts a new ticket that mentions the old number.
- An unknown sender still gets a ticket, not linked to a practice; an agent links it. A new ticket is linked to a practice
  on its own only when `authenticated` is `true` and the sender's earlier tickets are all linked to that same practice.
- Only the HTML's first 200 KB is read when there's no `text`.
- The same `messageId` twice → `duplicate: true`, nothing added. Only PNG, JPG and PDF attachments up to 10 MB are kept;
  the ticket notes how many were left out.

Agent replies go out by email to the requester's address with the subject `[<reference>] <subject>`, through the outbox.

## 7. Subscription lifecycle, settings and trial credits (v4)

Decisions: D1 (11 statuses, kept apart from app access), D2 (14-day trial, about $20 of AI credits, set in the Back Office),
D9 (one Stripe customer per practice, owned by the Back Office), D13 (unused trials kept 30 days, never erased automatically).

### 7.1 Statuses

The Back Office decides the status; Kavanii decides what the practice can do with it. Kavanii still accepts the v2 words.

| Status | Meaning | Kavanii access |
| --- | --- | --- |
| `pending_activation` | Signed up, owner hasn't confirmed their email | Trial |
| `trial` | Trial active | Trial (until `trialEndsAt`, then Suspended) |
| `trial_extended` | Trial lengthened by staff | Trial (until `trialEndsAt`, then Suspended) |
| `trial_expired` | Trial ended without a plan | Suspended |
| `active` | Paid up | Active |
| `past_due` | Payment overdue (Stripe is retrying) | Grace |
| `grace_period` | Retries done; last days to pay | Grace (until `graceEndsAt`, then Suspended) |
| `suspended` | Unpaid after grace | Suspended |
| `cancellation_scheduled` | Ends at `currentPeriodEnd` | Active |
| `cancelled` | Ended | Suspended |
| `reactivated` | Paying again after suspension or cancellation (for 30 days) | Active |

Kavanii access states: **Active**, **Trial** (no Medicare/DVA claims), **Grace** (everything works, banner), **Suspended**
(the owner can sign in, see billing, pay and export records; other staff can read patient records but change nothing),
**Blocked** (only for a practice closed by the Platform Owner or blocked for a security reason; nobody works).

### 7.2 Set a practice's subscription (5.1, extended)

`PUT {kavanii}/service/v1/practices/{practiceId}/subscription` adds:

```json
{ "status": "grace_period", "graceEndsAt": "2026-12-20T00:00:00Z", "stripeCustomerId": "cus_123" }
```

- Kavanii now stores `interval`, `currentPeriodEnd`, `cancelAtPeriodEnd`, `graceEndsAt` and `stripeCustomerId` (the owner's
  Subscription page shows the renewal date; Kavanii's credit purchases use the same Stripe customer).
- `graceEndsAt` missing: Kavanii counts its own grace days from when it first saw `past_due`/`grace_period`.

### 7.3 Kavanii: subscription settings (scope `subscriptions.write`)

`PUT {kavanii}/service/v1/settings/subscription`

```json
{ "trialDays": 14, "graceDays": 7, "trialAiCredits": 1000, "unusedTrialRetentionDays": 30 }
```

200 with the stored values. Ranges: trialDays 1–90, graceDays 0–60, trialAiCredits 0–100000, unusedTrialRetentionDays 7–365.
`GET` the same address returns them. The Back Office sends them whenever staff change a policy, and once a day.

- `trialDays`: the trial a self-signed-up practice gets.
- `graceDays`: used when `graceEndsAt` isn't sent.
- `trialAiCredits`: AI credits added to a new practice's AI wallet once, at sign-up (1,000 credits ≈ $20 at the $10 for 500 pack price).
- `unusedTrialRetentionDays`: how long a closed, unused trial is kept before the Platform Owner may approve its erasure.

### 7.4 Kavanii: add trial credits (scope `subscriptions.write`)

`POST {kavanii}/service/v1/practices/{practiceId}/credits/grant`

```json
{ "credits": 500, "reason": "Trial extension for onboarding", "reference": "bo-grant-7f3c…" }
```

200 `{ "practiceId": "guid", "credits": 500, "balance": 1500, "duplicate": false }`. Only while the practice is on a trial
status (`pending_activation`, `trial`, `trial_extended`); otherwise 409 `not_on_trial`. 1–10000 credits. The same `reference`
twice adds them once (`duplicate: true`). Recorded in the credit ledger as a promotional grant.

### 7.5 Practice summary (4, extended)

`GET {kavanii}/service/v1/practices/{id}/summary` adds `"ownerActivated": true` (the owner has confirmed their email) and
`"everPaid": true` (the practice has ever been on a paid status).

