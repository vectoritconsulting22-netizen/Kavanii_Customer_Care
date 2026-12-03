# Kavanii Back Office

Kavanii's own internal app for running the business behind Kavanii. It will replace Zoho Billing (subscriptions on
Stripe) and Zoho Desk (support tickets). Only Kavanii staff use it, never practices. It has its own database and talks
to Kavanii (the practice management app) only through the APIs in [docs/api-contract.md](docs/api-contract.md).

What it does so far:

- Staff sign-in with a password and an authenticator app code (MFA is required for everyone).
- Roles (Admin, Billing, Support), staff management and an audit log.
- The service API Kavanii calls: `POST /connect/token`, `GET /api/v1/ping`, `GET /health`, and the billing calls in
  contract section 5.2.
- A typed client for Kavanii's service API, and a connection check on the Home page.
- **Billing on Stripe** (contract section 5): plans, accounts, Checkout, the Customer Portal, invoices, the Stripe
  webhook, a 15-minute pick-up of new practices from Kavanii, and an outbox that tells Kavanii each practice's status.
- **Support desk and live chat** (contract section 6): tickets raised in Kavanii, by chat or by email; an agent console
  with replies, internal notes, assignment, status and practice links; a live chat queue; email in and out; a Zoho Desk
  CSV import; and an outbox that tells Kavanii about replies (its bell and live chat).
- **Phase 1 (native, no Zoho):** an executive dashboard, Customers (Customer 360, the CRM), Trials, and plan
  configuration (price versions, add-ons and credit packs, promotions on Stripe coupons, policies, one-off discounts).
- Roles: Platform Owner, Admin, Billing, Support, Sales, Technical.
- A React web app: Home (dashboard), Customers, Trials, Subscriptions & billing, Support desk, Chats, Staff, Audit log.

## Layout

```
Kavanii.BackOffice.sln
dotnet-tools.json                 local dotnet-ef tool (dotnet tool restore)
docs/api-contract.md              Kavanii <-> Back Office contract (v3)
src/Kavanii.BackOffice.Api/       ASP.NET Core Web API (.NET 10, EF Core 10)
  Program.cs                      startup, middleware order, create-staff command
  Auth/                           sign-in, MFA enrol/verify, me, sign-out
  Staff/                          staff list/add/edit/reset MFA (Admin)
  Audit/                          audit log writer + GET /api/audit (Admin)
  ServiceApi/                     /connect/token, /api/v1/ping, /health
  Kavanii/                        KavaniiServiceClient + GET /api/connections/kavanii
  Billing/                        plans, accounts, Stripe gateway, webhook, Kavanii sync + outbox, staff endpoints
  Support/                        tickets, chat, email in/out, Zoho Desk import, agent hub, outbox to Kavanii
  Security/                       TOTP (RFC 6238), tokens, schemes and policies, keys
  Infrastructure/                 anti-forgery header, service-call audit, rate limits, security headers
  Cli/                            create-staff command
  Data/                           DbContext, entities, Postgres migrations (Data/Migrations)
  wwwroot/                        built web app (made by npm run build; git-ignored)
tests/Kavanii.BackOffice.Tests/   xUnit + WebApplicationFactory + SQLite
web/                              React + Vite + TypeScript
```

## Run it locally

Needs the .NET 10 SDK and Node 24. Local runs use SQLite, so no database server is needed.

**API** (http://localhost:5080, Swagger at http://localhost:5080/swagger):

```bash
dotnet run --project src/Kavanii.BackOffice.Api
```

In Development it uses `backoffice.dev.db` (SQLite, created on first run) and fake signing keys from
`appsettings.Development.json`. Data Protection keys go to `src/Kavanii.BackOffice.Api/App_Data/keys`. All of these
are git-ignored.

**Web app** (http://localhost:5173), in a second terminal:

```bash
cd web
npm install
npm run dev
```

Vite sends `/api`, `/connect`, `/health` and the live hub `/hubs` to the API on port 5080 (change it with the
`BACKOFFICE_API` environment variable).

**Tests:**

```bash
dotnet test
```

## Create the first Admin

The password is read from the `BACKOFFICE_NEW_PASSWORD` environment variable (at least 12 characters), so it never
appears in the command or shell history. The command creates the person and exits. They set up MFA the first time they
sign in.

PowerShell:

```powershell
$env:BACKOFFICE_NEW_PASSWORD = Read-Host "Password"
dotnet run --project src/Kavanii.BackOffice.Api -- create-staff --email you@kavanii.com.au --name "Your Name" --role Admin
Remove-Item Env:BACKOFFICE_NEW_PASSWORD
```

bash:

```bash
read -rs BACKOFFICE_NEW_PASSWORD && export BACKOFFICE_NEW_PASSWORD
dotnet run --project src/Kavanii.BackOffice.Api -- create-staff --email you@kavanii.com.au --name "Your Name" --role Admin
unset BACKOFFICE_NEW_PASSWORD
```

Against another environment, set `ASPNETCORE_ENVIRONMENT` and the configuration below first; the command uses the same
database settings as the app. After that, Admins add everyone else on the **Staff** page. A new person gets a temporary
password, shown once, which works for 72 hours. They set up MFA at first sign-in and then must choose their own
password before anything else works. **New password** on the Staff page issues a fresh temporary password (for a
forgotten or expired one).

## How sign-in works

1. `POST /api/auth/sign-in {email, password}`. Wrong details: 401 "That email or password isn't right." The fifth
   failure in a row locks the account for 15 minutes (423). Right details: `{ step: "mfa" | "enrol", mfaToken }`. The
   `mfaToken` lasts 5 minutes and works only for that person and that step.
2. First time: `POST /api/auth/mfa/enrol/start` returns the secret and an `otpauth://` URI, which the web app shows as a
   QR code. `POST /api/auth/mfa/enrol/confirm {mfaToken, code}` finishes set-up.
   After that: `POST /api/auth/mfa {mfaToken, code}`.
3. A correct code sets the `kbo_session` cookie: HttpOnly, SameSite=Strict, Secure outside Development, holding an
   8-hour JWT. A wrong code counts as a failed sign-in. Each code works once: the same code again (or an older one) is
   refused, and the `mfaToken` stops working once a code has been accepted.
4. Signed in with a temporary password (`mustChangePassword: true` in the answer and in `GET /api/auth/me`): every other
   staff call answers 403 `{ code: "password_change_required" }` until `POST /api/auth/change-password
   {currentPassword, newPassword}` (at least 12 characters) succeeds; the web app shows the form by itself. Anyone can
   change their own password the same way from **Change password** under their name. A temporary password older than 72
   hours is refused at sign-in: "This temporary password has expired. Ask an Admin for a new one."

Every state-changing call under `/api` (except the service API `/api/v1`) must send `X-Requested-With: backoffice`.
Sign-out, a password change or reset, an MFA reset, or a change to someone's role or active status ends that person's
sessions straight away (through a security stamp in the cookie). A password change keeps the session it was made in.

## Configuration

Set these with environment variables (`Section__Key`, for example `ServiceApi__SigningKey`) or a secret store. Never
put real values in `appsettings*.json`.

| Key | What it is |
| --- | --- |
| `Database:Provider` | `Postgres` (production) or `Sqlite` (local runs and tests) |
| `ConnectionStrings:BackOffice` | Connection string for that provider |
| `Session:SigningKey` | HS256 key for the staff session cookie. At least 32 bytes. Must differ from the service key |
| `ServiceApi:SigningKey` | HS256 key for service access tokens (`iss` = `aud` = `kavanii-backoffice-service`). At least 32 bytes |
| `ServiceApi:Clients:<clientId>:SecretSha256` | Lower-case hex SHA-256 of that client's secret. The plain secret is held only by the caller |
| `ServiceApi:Clients:<clientId>:Scopes` | That client's scopes, separated by spaces |
| `DataProtection:KeysPath` | Folder for Data Protection keys (MFA tokens and stored MFA secrets). Relative paths are under the app folder. Default `App_Data/keys` |
| `DataProtection:CertificatePath` | Optional. A `.pfx` file (with its private key) that encrypts the Data Protection keys at rest. Relative paths are under the app folder. A missing or unreadable file stops the app starting. Not set outside Development = a startup warning |
| `DataProtection:CertificatePassword` | The `.pfx` file's password. Set it only as an environment variable (`DataProtection__CertificatePassword`) or from a secret store |
| `ForwardedHeaders:KnownNetworks` | Networks of the load balancer or proxy, as CIDRs separated by commas (for example `10.0.0.0/16`). Only these (and loopback) may set `X-Forwarded-For` / `-Proto` |
| `ForwardedHeaders:KnownProxies` | Single proxy IPs, separated by commas. With neither key set outside Development, the app logs a startup warning and forwarded headers are ignored. A bad entry stops the app starting |
| `RateLimiting:AuthPermitsPerMinute` | Calls per minute per IP to `/api/auth/*` and `/connect/token`. Default 10 |
| `RateLimiting:ServicePermitsPerMinute` | Calls per minute per IP to the service API `/api/v1/*` and the webhooks `/webhooks/*`, counted together. Default 300 |
| `Kavanii:BaseUrl` | Kavanii's address. The Back Office calls `{BaseUrl}/service/token` and `{BaseUrl}/service/v1/...` |
| `Kavanii:ClientId` | The Back Office's client id on Kavanii |
| `Kavanii:ClientSecret` | The Back Office's client secret on Kavanii |
| `Kavanii:ReturnUrls` | Where Stripe may send a practice back to, comma separated (for example `https://app.kavanii.com.au/settings`). A `returnUrl` from Kavanii must start with one of them. The first is also used for staff checkout links |
| `Stripe:SecretKey` | Stripe secret key, or a restricted key with the access listed under Billing below. Empty = billing actions answer 503 "Billing isn't connected to Stripe on this server." |
| `Stripe:WebhookSecret` | The signing secret of the webhook endpoint `https://<back office>/webhooks/stripe` |
| `Stripe:GstTaxRateId` | Optional. An existing Stripe tax rate for GST 10% exclusive. Empty = "Sync plans to Stripe" creates one and keeps its id in the database |
| `Stripe:PortalConfigurationId` | Optional. A Customer Portal configuration id. Empty = the Stripe account's default portal |
| `Billing:KavaniiSyncMinutes` | How often new practices are picked up from Kavanii. Default 15 |
| `Billing:OutboxSeconds` | How often queued status updates are sent to Kavanii. Default 30 |
| `Billing:BackgroundJobs` | `false` turns both background jobs off (tests do this). Default `true` |
| `Web:DevOrigin` | Development only: the Vite dev server origin allowed by CORS. Default `http://localhost:5173` |
| `Support:Hours` | When chat is offered, for example `Mon-Fri 08:00-18:00 Australia/Sydney` (the default). Days are a range or a list; `24:00` closes at midnight |
| `Support:ChatAiFirst` | `true` lets the automated assistant answer Kavanii chats first, from published knowledge base articles. Default `false`. Website chats always start with it |
| `Support:MaxChatsPerAgent` | Chats one agent can hold at once. Default 3 |
| `Support:ChatFirstReplySeconds` | First-reply target shown on waiting chats. Default 60 |
| `Support:ArticleBaseUrl` | Optional public address of help articles, for links the assistant sends |
| `Web:ChatOrigins` | Websites allowed to use the chat widget, comma separated (for example `https://kavanii.com.au`). Empty = none |
| `RateLimiting:PublicChatStartsPerMinute`, `RateLimiting:PublicChatPermitsPerMinute` | Website chat limits per IP. Defaults 10 and 120 |
| `PracticeAccess:TeamLeadEmails` | Support staff (by email, comma separated) who may approve a practice master email change or MFA reset, besides Admins and Platform Owners |
| `Support:OutboxSeconds` | How often queued ticket events and emails are retried. Default 10 (new ones go straight away) |
| `Support:BackgroundJobs` | `false` turns the support outbox loop off (tests do this). Default `true` |
| `Email:From` / `Email:FromName` | The desk's address and name on replies. Default `support@kavanii.com.au`, `Kavanii Support` |
| `Email:InboundKey` | Shared key the email provider sends in `X-Email-Key` to `POST /webhooks/email`. Empty = email in is off (503) |
| `Email:Mailbox:Address`, `:TenantId`, `:ClientId`, `:ClientSecret`, `:PollSeconds` | The Microsoft 365 support mailbox read through Microsoft Graph (see *Support mailbox* below). All four of the first settings are needed; checks every 60 seconds by default (at least 30). Can be saved on Growth settings |
| `Email:Smtp:Host`, `:Port`, `:Username`, `:Password`, `:EnableSsl` | SMTP for replies. Port 587 and SSL by default. Without a host (and always in Development and Testing) replies are only logged, never sent. No host outside Development and Testing = a startup warning |

The app won't start if either signing key is missing, shorter than 32 bytes, the same as the other one, or (outside
Development) the `DEV-ONLY` placeholder. Outside Development it starts but logs a warning ("Before go-live: …") for each
of: no forwarded-header proxies, no Data Protection certificate, no SMTP host.

Calls to `/api/v1/*` without a valid token aren't written to the audit log (only a warning in the server log, at most once
a minute per IP), and neither are repeated wrong webhook keys or signatures: only the first from an IP each minute is.

## Connecting to Kavanii

Each app issues tokens for calls to itself, so there are two client registrations. Make a new random secret for each
one and keep the plain secret only on the calling side.

**Back Office calls Kavanii** (practice list and summary):

- On the **Back Office**: `Kavanii:BaseUrl`, `Kavanii:ClientId` (for example `backoffice`), `Kavanii:ClientSecret`.
- On **Kavanii**: `ServiceApi:Clients:backoffice:SecretSha256` = SHA-256 of that secret, and
  `ServiceApi:Clients:backoffice:Scopes` = `practices.read subscriptions.write tickets.notify` (the practice list,
  `PUT /service/v1/practices/{id}/subscription`, and `POST /service/v1/practices/{id}/ticket-events`).

**Kavanii calls the Back Office:**

- On the **Back Office**: `ServiceApi:Clients:kavanii:SecretSha256` and `ServiceApi:Clients:kavanii:Scopes` =
  `subscriptions.read subscriptions.write tickets.write chat.write` (Settings, Subscription; the Support Centre's
  tickets; Talk to a person). `ping` needs no scope.
- On **Kavanii**: the Back Office address, client id `kavanii` and the plain secret (`BackOffice:BaseUrl`,
  `BackOffice:ClientId`, `BackOffice:ClientSecret`), and `Support:Desk` = `backoffice` to move the Support Centre over
  (the default `zoho` keeps Zoho Desk).

With no clients configured, `/connect/token` refuses everything.

Make a secret and its hash in PowerShell:

```powershell
$bytes = New-Object byte[] 32; [Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($bytes)
$secret = [Convert]::ToBase64String($bytes)
$hash = -join ([Security.Cryptography.SHA256]::Create().ComputeHash([Text.Encoding]::UTF8.GetBytes($secret)) | ForEach-Object { $_.ToString("x2") })
```

Or in bash: `secret=$(openssl rand -base64 32); printf %s "$secret" | sha256sum`.

The Home page (Admins) shows whether Kavanii is set up and reachable. It calls `GET /api/connections/kavanii`, which
pings Kavanii.

## Roles

| Role | Can |
| --- | --- |
| Platform Owner | Everything an Admin can, plus prices, plan versions, add-ons, promotions and policies, and discounts over 20% |
| Admin | Staff, audit log, billing, support, customers and trials; not prices |
| Billing | Subscriptions and Stripe actions, draft promotions, discounts up to 20%; read-only support |
| Support | Support desk and chats; customers; read-only billing |
| Sales | Customers and trials; read-only billing |
| Technical | Technical workspace only (sanitised tickets, no customer records) |
| Marketing | Market research, leads, SEO, analytics, content and campaigns; read-only customers |

## Dashboard, Customers and Trials

- **Home** (`GET /api/dashboard`): MRR, ARR, trials, open tickets, failed payments, churn, trial conversion and an
  estimated GST figure, MRR by plan, and a "needs attention" list. Churn, conversion and GST are approximations and
  say so. Support staff get no money figures (the server leaves them out).
- **Customers** (`/api/customers`): one record per practice (the billing account, linked to the Kavanii tenant by the
  practice id), numbered `ORG-000100` upwards. Customer 360 shows the subscription, trial, tickets, business contacts
  (never patients), notes and a timeline across teams. `GET /api/customers/lookup?phone=` finds a customer by a
  contact's phone number for the contact centre; caller ID is never proof of identity.
- **Trials** (`/api/trials`): lanes Starting, Engaged, At risk and Ending in 7 days, with a rule-based likelihood to
  convert (weights in `Trials/TrialRules.cs`). A likely trial gets one sales task. Staff can extend a trial (reason
  required; an expired trial is reactivated and Kavanii is told), assign a rep and send a subscribe link (Stripe
  Checkout). Nobody is charged without choosing a plan in Checkout.
- **Plans** (Subscriptions & billing, Plans): price versions (a price change makes a new version; existing customers
  keep theirs until moved), add-ons and credit packs, promotions (Stripe Coupon plus Promotion Code; Billing drafts,
  a Platform Owner approves), policies (`Policy:TrialDays` and others in `BillingSetting`), and a one-off discount on a
  customer's billing page. A restricted Stripe key also needs write access to Promotion Codes.

## Billing

The Back Office runs every practice's subscription on Stripe (contract section 5). Prices exclude GST; GST 10% is
added on every invoice through a Stripe tax rate. Practices pay by card or BECS direct debit.

**Who can do what.** Billing staff and Admins can use every billing screen and action. Support can look at accounts
and plans but can't change anything. Every action asks for confirmation and is written to the audit log.

**Plans.** The five tiers (KAV101 1 practitioner $40, KAV102 up to 5 $85, KAV105 up to 8 $130, KAV106 up to 12 $175,
KAV107 up to 15 $265 a month ex GST; annual = 10 x monthly) are seeded in the database. **Billing, Plans, Sync plans
to Stripe** creates a Stripe Product per plan and a monthly and annual Price (with `plan_code` metadata). Stripe
prices can't be edited, so a changed amount makes a new Price and archives the old one; subscriptions already on the
old price keep it until their plan is changed. Editing a plan marks it "Needs syncing". Run the sync once before the
first checkout: Checkout answers 409 `plan_not_ready` until a plan has Stripe prices.

**Accounts.** Every 15 minutes a background job reads Kavanii's practice list and makes an account for each practice
it hasn't seen (status, plan and trial end from Kavanii). After that only the name is refreshed; Stripe and staff
actions own the status. Nothing is ever deleted. **Sync now** on the Accounts page runs it straight away.

**Telling Kavanii.** Whenever Stripe (or a staff action) changes an account's status, plan, places, trial or period,
the Back Office queues `PUT /service/v1/practices/{id}/subscription` (contract 5.1). A background sender delivers it,
waiting 30 seconds, 1 minute, 2 minutes and so on, up to an hour between failed tries, and never gives up. A newer
state replaces an undelivered older one. The account page shows "Kavanii updated at ..." or the last error.

**Checkout.** A practice still on its trial (more than 49 hours left) gets a Stripe trial to the same date, so its
first charge is when the Kavanii trial ends. A practice with a live subscription changes plan in place, charged or
credited pro rata.

**Stripe webhook.** In the Stripe dashboard add an endpoint `https://<back office>/webhooks/stripe` with the events
`checkout.session.completed`, `customer.subscription.created`, `customer.subscription.updated`,
`customer.subscription.deleted`, `invoice.paid` and `invoice.payment_failed`, and **API version `2023-10-16`** (the
version Stripe.net 43 reads; newer versions move fields the Back Office uses, such as the period end). Put its
signing secret in `Stripe:WebhookSecret`. Each event id is handled once. The endpoint is anonymous, isn't held to the
sign-in limit (only the generous per-IP `RateLimiting:ServicePermitsPerMinute`), and refuses bodies over 256 KB.

**Customer Portal.** In Stripe's Customer portal settings, allow updating the payment method (card and BECS direct
debit), viewing invoices and cancelling at the end of the period. Don't allow plan changes there; practices change
plan from Kavanii, which keeps places in step.

**Restricted key.** If you use a restricted key instead of the secret key it needs write access to Customers,
Checkout Sessions, Customer portal, Subscriptions, Products, Prices, Coupons and Tax Rates, and read access to
Invoices and Payment Methods.

**Legacy prices.** Existing Zoho customers keep their price for 12 months after the cut-over. **Apply a legacy price**
on an account makes a Stripe coupon (dollars or percent off, for 12 months), puts it on the subscription (or on the
next Checkout if there isn't one yet) and records `LegacyPriceUntil`. The Zoho import itself comes later.

## Support desk

The Back Office runs Kavanii's support desk and live chat (contract section 6), replacing Zoho Desk. Kavanii switches over
with one setting on Kavanii, `Support:Desk` = `backoffice`; until then nothing changes there.

**Who can do what.** Support staff and Admins can use every support screen and action. Billing staff can look at
tickets and chats but can't change anything (billing questions arrive here too). Only Admins can import from Zoho
Desk. Every action is written to the audit log (never the words of a reply or note).

**Tickets.** Numbered `KAV-1001` upwards. Statuses: Open, Waiting on customer (`pending`), Solved and Closed (final: the
customer can't reply). They come from Kavanii (Raise a ticket, or a chat), by email, or from the Zoho import. On a
ticket, agents reply to the customer or add an internal note (staff only, never sent), assign it, change the status and
link an email ticket to a practice (from the practices Billing already knows); **Show the practice in Kavanii** reads
Kavanii's practice summary. A public reply goes to the person in Kavanii (their bell and My support tickets) and by email
to the requester; a customer reply reopens a waiting or solved ticket.

**The ticket screen** is laid out like Zoho Desk: the ticket list on the left, **Ticket properties** in the middle and the
conversation on the right.

- **Properties.** Contact (name, email, phone), owner, status, closed time, tags, product name, channel, secondary
  contacts (CCs), priority (None, Low, Medium, High, Urgent) and classification. Owner, status, priority, classification,
  tags and CCs save as soon as you change them; **Edit** changes the subject and contact details.
- **Reply, Reply all, Internal note.** Reply all also emails the ticket's CCs.
- **Tabs.** Conversations (newest first), Resolution (how it was fixed, staff only), Time entry (log time by hand, or
  with the timer at the top that starts when the ticket opens), Attachments and History (from the audit log).
- **Apply macro** puts a saved reply into the reply box, and can set the status. Macros are kept under Support desk,
  Macros, and can use `{{requester.firstName}}`, `{{requester.name}}`, `{{ticket.number}}`, `{{ticket.subject}}` and
  `{{agent.name}}`. **Reopen ticket** appears on solved and closed tickets.
- The queue filters by priority as well. People can remove only their own time entries; Admins can remove anyone's.

A local SQLite database made before these fields existed won't pick them up (SQLite uses `EnsureCreated`). Delete
`backoffice.dev.db` and run again, or add the columns by hand. PostgreSQL gets them through the `TicketProperties`
migration.

**Chats.** In Kavanii, help guides come first; **Talk to a person** starts a chat when an agent is available, otherwise
the person leaves a message, which becomes a ticket. Every chat is a ticket. On **Chats**, agents set themselves
Available or Away, take a waiting chat, answer and end it. "Available" counts only Support and Admin staff who are set
to Available and whose Back Office has checked in within 2 minutes (it checks in every minute while open), within
`Support:Hours`. The pages update live through `/hubs/support` (SignalR, signed in by the session cookie) and also poll,
so nothing depends on the live connection.

**Telling Kavanii.** Replies, status changes and chat messages are queued as ticket events
(`POST /service/v1/practices/{id}/ticket-events`, scope `tickets.notify`) and emails. The sender runs straight away
and then every 10 seconds; a failure waits 5 s, 10 s, 20 s and so on up to 10 minutes, and gives up after 2 days. A
4xx from Kavanii is final. Without the Kavanii connection, events wait untried.

**Email in.** Point the email provider's inbound parse (or a small adapter) at `POST https://<back office>/webhooks/email`
with the JSON in contract 6.5 and the header `X-Email-Key: <Email:InboundKey>`. Replies thread by `[KAV-n]` in the
subject or by In-Reply-To, but only when the sender is the ticket's requester or has already emailed onto it; anyone else
gets a new ticket. Unknown senders still get a ticket. A new ticket is linked to the sender's practice on its own only
when the adapter sends `"authenticated": true` (the provider's SPF/DKIM/DMARC result for the sender); otherwise an
agent links it. Only the first 200 KB of an HTML-only email is read. Only PNG, JPG and PDF attachments up to 10 MB are kept.
Replies go out through SMTP (`Email:Smtp:*`); without it, or in Development and tests, they are only logged.

**Support mailbox (Microsoft 365).** Email to the support address (for example `contactsupport@kavanii.com.au`)
becomes a ticket without any other service: the Back Office reads the mailbox through Microsoft Graph every minute and
puts each new message through the same path as `/webhooks/email` (threading, Message-ID repeats, attachments, the 
practice link only when Microsoft 365 reports `dmarc=pass` for the sender's domain). Set it up once:

1. Microsoft Entra admin centre, App registrations, New registration (single tenant, no redirect URI).
2. API permissions: Microsoft Graph, *Application* permission `Mail.Read`; Grant admin consent.
3. Certificates & secrets: New client secret; copy the *Value*. Diary its expiry.
4. Limit the app to the support mailbox only (Exchange Online `New-ApplicationAccessPolicy -AccessRight
   RestrictAccess` with a mail-enabled security group holding the mailbox, or RBAC for Applications).
5. Growth settings, *Support mailbox (Microsoft 365)*: the mailbox address, tenant ID, client ID and secret, then *Test
   connection*.

Only mail that arrives after the first check becomes tickets (older mail stays in the inbox). Auto-replies
(`Auto-Submitted`), bounces, bulk or list mail and the desk's own mail are skipped. Mail is left in the inbox untouched
(the app only reads it). Support replies carry `Reply-To: <mailbox>` so customers' answers come back to it. The card on
Growth settings shows when it last checked, the counts, or why it's failing (each new failure is audited once).

**Sending replies through Microsoft 365.** Turn on *Send replies through this mailbox* on the same card
(`Email:Mailbox:SendMail`) and support replies, automatic answers and other customer emails go from the mailbox through
Graph (`/users/<mailbox>/sendMail`, MIME so the desk's Message-ID, In-Reply-To and References keep replies threaded),
with a copy in Sent Items. It replaces SMTP basic auth, which Microsoft is retiring. Add the *Application* permission
`Mail.Send` (admin consent) first; *Test connection* then also sends a test email from the mailbox to itself. It
applies straight away (no restart); turning it off goes back to SMTP. A refused send (for example no `Mail.Send`) is
retried by the outbox with backoff and the reason kept on the outbox row. Marketing email still uses SMTP.

**Zoho Desk import.** Support desk, Import from Zoho Desk (Admin): upload Zoho Desk's ticket export (CSV). **Check the
file** shows what would happen (rows, columns used, skipped rows, the first 25 tickets) without saving. **Import**
creates the tickets with their Zoho number kept as `zoho:<number>`; the same file again creates nothing new. Dates are
read as Sydney time, day before month. A practice id in a column whose name has "practice" in it (Kavanii's "Practice
Ref" field) links the ticket. Nobody is emailed or told in Kavanii about imported tickets.

## Service desk, technical workspace, knowledge base and chat (Phase 2)

- **Statuses:** New, Assigned, Acknowledged, In Progress, Pending Customer, Pending Technical Team, Pending Third Party,
  Resolved, Customer Confirmation, Closed, Reopened, Escalated and Duplicate. Kavanii still sees only open, pending,
  solved and closed (`TicketStatuses.ForKavanii`). A resolved ticket the customer doesn't confirm closes itself after
  7 days. Existing tickets were moved to the new statuses once, at start-up.
- **Numbers:** new tickets are `KAV-2026-000001` (a sequence per Sydney year); older ones keep `KAV-1001`.
- **SLA:** targets by severity (S1 15 min / 4 h around the clock, down to S4), paused while waiting on the customer or a
  third party. Support desk, SLA targets changes them.
- **Assignment:** rules run top to bottom on every new ticket (skill and workload, round-robin, previous owner, lead
  on duty), skipping people on leave or at their limit; the decision is kept on the ticket's History. Support, Technical,
  Admin and Platform Owner staff can own tickets. Admin tabs: Assignment rules, Team, SLA targets, Categories.
- **Automatic first look** (`TicketAutoReview`, `Support:AutoReview:Enabled`, on by default): every new ticket raised in
  Kavanii or by email is looked at by the AI assistant (`Ai:Features:ticket-answer`, Australian-hosted AI only) within
  seconds. A simple how-to question (severity S3 or S4) that a published, AI-usable article fully answers gets an
  answer from "Kavanii's assistant (automated)" by email and in Kavanii, and waits in Customer Confirmation (closes
  after 7 days; a reply reopens it for a person). Anything else (faults, urgent, patient details, billing or account
  changes, a request for a person, nothing in the knowledge base, or AI unavailable) goes to a person: the assignment
  rules, else the least busy available agent. The customer is told "Your ticket … has been assigned to {first name} …,
  who will get back to you as soon as possible", and staff see why on the ticket. Chats, calls and imports aren't
  included.
- **Suggested triage** (category, severity, priority, owner) is rule-based for now (`ITicketTriage`); staff accept or change it.
- **Tech workspace** (`/api/technical`): views for developers and technical support. Technical staff see sanitised
  tickets only (no customer names, emails, phones or practice details; patient details stripped) and record
  reproduction steps, root cause and permanent fix. They never write to customers.
- **Knowledge base** (`/api/knowledge`): versioned articles with review and approval (authors can't approve their own,
  except Platform Owners), known issues by module, links to Kavanii's existing help, and drafts from resolved tickets
  (`IKnowledgeDrafter`; a template for now, names and contact details removed). Only published articles are used by
  the chat assistant.
- **Chat:** the Chats screen shows waiting, mine and with-the-assistant chats, the customer card, articles, saved
  replies and callbacks. Website chat: include
  `<script src="https://<back office>/widget/chat-widget.js" data-api="https://<back office>" defer></script>` on the
  site and set `Web:ChatOrigins`. Visitors get an automated assistant first (it says so and hands over to a person);
  Medicare-like numbers are masked.
- **Practice master password reset** (Customer 360, Contacts): support checks the caller (name, ABN digits and a code
  emailed to the owner), then Kavanii emails a one-time reset link. Support never sees or sets a password. Email changes
  and MFA resets need a second approver. Needs the Kavanii endpoints in
  [docs/contract-practice-access.md](docs/contract-practice-access.md) (scope `access.reset`).

## Contact centre, marketing and AI (Phases 3 to 5)

Each integration shows **Not connected** with the settings it needs until they're added; the rest of the app works
without them.

**Contact centre** (`/api/calls`, Twilio, page *Contact centre*). Inbound support calls are matched to a customer by
the caller's number (shown as *not verified*: caller ID never proves identity), queued for agents' browser softphones
(Twilio Voice JS SDK), sent to voicemail or a callback out of hours, and turned into tickets with the reference sent by
SMS. Sales call customers, trials and leads from the Call buttons. Recording and transcription are off unless enabled.
With `ContactCentre:AiFirst` and an AI provider, an AI phone agent answers first: it says it's an AI, answers only from
published knowledge base articles, and hands over to a person when unsure. Outbound AI calling
(`ContactCentre:AiOutboundEnabled`) is off and refuses without recorded consent, for Do Not Call numbers, and outside
the permitted calling hours.
In Twilio: point the TwiML App's voice URL at `https://<back office>/webhooks/twilio/client`, the support number's voice
URL at `/webhooks/twilio/voice` and its status callback at `/webhooks/twilio/status`. Every webhook checks
`X-Twilio-Signature`. Settings: `Twilio:AccountSid`, `AuthToken`, `ApiKeySid`, `ApiKeySecret`, `TwimlAppSid`,
`SupportNumber`, `SalesNumber`, `PublicBaseUrl`, `RecordCalls`, `Transcribe`; `ContactCentre:Hours`,
`QueueMaxWaitSeconds`, `AiMaxTurns`, `PublicHolidays`.

**Marketing** (`/api/marketing`, page *Marketing*). Market research with Google Places (practices that are already
customers are flagged), leads with scoring, a shortlist and consent records, competitors, Search Console and keyword
positions, GA4, Google Ads (read only), AI search visibility checks, AI-drafted content with approval, and campaigns
with an audience preview. Nothing is sent: campaigns check consent, Do Not Contact, sender identification and an
unsubscribe link (Spam Act) and record what would go. Settings: `Google:PlacesApiKey`, `Google:ServiceAccountJson` (or
`Google:OAuthClientId`/`OAuthClientSecret`/`OAuthRefreshToken`), `Google:SearchConsoleSite`, `Google:Ga4PropertyId`,
`Google:Ga4TrialEvent`; `GoogleAds:DeveloperToken`, `CustomerId`, `LoginCustomerId`, `ClientId`, `ClientSecret`,
`RefreshToken`; `Marketing:SenderName`, `SenderContact`, `PublicBaseUrl`.

**AI** (`/api/ai`, `/api/insights`, page *Ask & insights*). Claude through the official Anthropic SDK, default model
`claude-opus-5-5` (`Ai:Model`). Customer-sensitive features (ticket triage, the chat and phone assistants, knowledge
drafts, insights explanations, call summaries) go **only** to Amazon Bedrock in Sydney (`Ai:Bedrock:Enabled`,
`Ai:Bedrock:Region` = `ap-southeast-2`); without it they stay off, never falling back overseas. Other features use
`Ai:DefaultProvider` (`Ai:Anthropic:ApiKey`). Personal details are removed before sending; usage is logged without the
text, with monthly token budgets (`Ai:MonthlyTokenBudget`, per feature `Ai:MonthlyTokenBudgets:<purpose>`), and each
feature can be switched off (`Ai:Features:<purpose>`). Check in AWS that the model is offered in Sydney before relying
on it. *Ask Kavanii Back Office* answers from fixed read-only lookups (never raw queries) within the asker's role.
Insights also has customer health and retention risk, a revenue forecast with editable assumptions, and follow-up
drafts that staff send themselves.

**Growth AI (OpenAI).** The Growth features (campaign drafting, studio copy, SEO and content drafts, competitor and
visibility notes, campaign graphics) use OpenAI when `Ai:OpenAI:ApiKey` is set (`Ai:OpenAI:Model`, default `gpt-5`;
`Ai:OpenAI:ImageModel`, default `gpt-image-1`; `Ai:OpenAI:BaseUrl`). `Ai:Growth:Provider` changes who powers Growth and
`Ai:Providers:<purpose>` pins any one feature. Until OpenAI is set up, Growth uses the normal routing. OpenAI never
receives customer-sensitive requests, and lead scoring, lead handover and review replies (people's details) aren't
Growth features. *Create with AI* drafts a whole campaign (brief, channels, graphic idea and plan) from a goal; it's saved
as a draft that a person reviews, submits and approves. Each campaign's content mode decides how content is made:
**Fully AI** (AI copy and graphic), **Your graphics, AI copy** (choose a media-library image), or **Fully manual** (no
AI). On Vercel set `Ai__OpenAI__ApiKey`.

**Growth settings** (*Growth → Growth settings*, `/api/marketing/settings`). Admins and Platform Owners enter OpenAI,
website (GitHub), Twilio, SMTP, Google, Google Ads and sender details in the app instead of server variables. Values are
encrypted with Data Protection (table `StoredSetting`), override the server's own settings, apply straight away (other
servers pick them up within a minute, `Settings:RefreshSeconds`), and secrets are never sent back to the browser. Only
the listed settings can be saved here; the audit log records which were changed, never the values. OpenAI, GitHub and
Twilio have a *Test connection* button. Adding or removing the SMTP server takes effect after a restart. Keep
`DataProtection:CertificateBase64` set in production so the saved secrets aren't readable from the database alone.

**Website and blog publishing (GitHub).** With `Website:GitHub:Token` (a fine-grained token for the website repository:
Contents and Pull requests read/write) and `Website:GitHub:Repository` (owner/name), approved blog posts and landing
pages (Content tab) and approved SEO articles and landing pages (Campaign Studio, when queued or at their scheduled time)
are written to the repository as Markdown with front matter (`content/blog`, `content/pages`, graphics in
`public/images/marketing`; all configurable). `Website:GitHub:Mode` = `commit` (straight to the branch; the site's
deploy picks it up) or `pull-request` (someone merges it). `Website:AutoPublish` = `true` publishes on approval without
anyone pressing Publish. Failures are kept on the item with a *Publish again* button. The website must render Markdown
files from those folders.

**Nightly jobs** run at about 2 am Sydney time (marketing upkeep, customer health); `Jobs:Nightly` = `false` turns
them off.

## Switching to PostgreSQL

Set `Database:Provider` = `Postgres` and `ConnectionStrings:BackOffice` to an Npgsql connection string, for example
`Host=...;Database=kavanii_backoffice;Username=...;Password=...;SSL Mode=Require`. At startup the app applies EF Core
migrations from `Data/Migrations`. SQLite uses `EnsureCreated` instead and ignores migrations.

After changing the model, add a migration (it's generated for PostgreSQL and doesn't connect to a database):

```bash
dotnet tool restore
dotnet ef migrations add <Name> --project src/Kavanii.BackOffice.Api --output-dir Data/Migrations
```

## Production build (one deployable)

```bash
cd web && npm ci && npm run build      # writes the web app into src/Kavanii.BackOffice.Api/wwwroot
cd .. && dotnet publish src/Kavanii.BackOffice.Api -c Release -o publish
```

The API serves the web app from `wwwroot` on the same origin, so production has no CORS. HSTS is on outside
Development. Errors come back as ProblemDetails with no stack traces, and Swagger is only available in Development.

Before go-live:

- **Behind a load balancer**, set `ForwardedHeaders:KnownNetworks` (or `ForwardedHeaders:KnownProxies`) so the rate
  limiter and the audit log see the caller's real IP. Until then every caller shares the proxy's IP, and one office
  shares one limit.
- **Data Protection keys** are stored in a plain folder unless `DataProtection:CertificatePath` is set (otherwise the
  "No XML encryptor configured" warning at startup). In production, put them on persistent storage that every instance
  shares, and set the certificate so they're encrypted at rest. Keep the certificate: without it the keys can't be read,
  and if the keys are lost, everyone has to set up MFA again.

**Upgrading a database.** PostgreSQL gets the new staff columns (`MustChangePassword`, `TemporaryPasswordExpiresUtc`,
`LastTotpStep`) and `SupportMessage.FromEmail` through the `SecurityHardening` migration. A local SQLite
`backoffice.dev.db` made before them won't pick them up (SQLite uses `EnsureCreated`): delete it and run again.

## Deploy on Vercel (Container runtime, Sydney)

Vercel runs the whole Back Office (API and screens) as one container from [Dockerfile.vercel](Dockerfile.vercel).
[vercel.json](vercel.json) pins it to `syd1`. Vercel's Container runtime is in beta.

1. **Postgres in Sydney.** Add a Postgres database from the Vercel Marketplace (for example Neon or Supabase) in the
   Sydney region (`ap-southeast-2`), or bring your own. The API applies migrations itself when it starts.
2. **Import the repo** in Vercel with the Root Directory set to the repo root. `Dockerfile.vercel` selects the Container
   preset.
3. **Environment variables** (Production):

   | Variable | Value |
   |---|---|
   | `PORT` | `8080` |
   | `Session__SigningKey` | a random 64-character hex string (`openssl rand -hex 32`) |
   | `ServiceApi__SigningKey` | another random 64-character hex string |
   | `DataProtection__CertificateBase64` | the base64 of a `.pfx` with a private key (recommended) |
   | `DataProtection__CertificatePassword` | the `.pfx` password |

   The database needs no variable of its own: connect the Neon database to the project with the custom prefix
   `BACKOFFICE`, and the API builds its connection from `BACKOFFICE_PGHOST_UNPOOLED`, `BACKOFFICE_PGDATABASE`,
   `BACKOFFICE_PGUSER` and `BACKOFFICE_PGPASSWORD` (the image sets `Database__EnvPrefix=BACKOFFICE`). A
   `ConnectionStrings__BackOffice` variable, if set, wins.

   The image already sets `ASPNETCORE_ENVIRONMENT=Production`, `Database__Provider=Postgres` and
   `DataProtection__Store=Database`, so the keys that protect MFA secrets live in the `DataProtectionKeys` table rather
   than on the container's disk, which doesn't last. Keep the certificate safe: without it those keys can't be read and
   everyone has to set up MFA again. Add the other settings (SMTP, Stripe, Twilio, `Marketing__PublicBaseUrl` and so on)
   the same way, using `__` for each `:`.
4. **First Admin.** Add `Bootstrap__AdminEmail`, `Bootstrap__AdminPassword` (at least 12 characters) and optionally
   `Bootstrap__AdminName` to the Vercel variables and redeploy. While there are no staff at all, startup creates that
   person as an Admin. The password is temporary: after MFA set-up they must choose a new one, and it stops working after
   72 hours. Once they've signed in, delete the three variables. (`create-staff` from your machine also works if you
   have the database's connection string.)

What's different on Vercel:

- **Instances stop when idle** (after about 5 minutes with no traffic), and more than one can run at once. The
  background jobs (billing sync, support SLAs, nightly jobs, email sequences) only run while an instance is up.
- **Requests are limited** to 4.5 MB bodies and 300 seconds (800 on Pro). Large media uploads won't fit.
- **Live updates** fall back to polling if Vercel doesn't hold the SignalR connection open.
- **Caller IPs:** Vercel's proxy addresses aren't fixed, so `ForwardedHeaders` can't list them. Rate limits and the audit
  log see the proxy's address.

Test the image locally with `docker build -f Dockerfile.vercel -t kavanii-backoffice .` and run it with `PORT=8080` and
the variables above.
