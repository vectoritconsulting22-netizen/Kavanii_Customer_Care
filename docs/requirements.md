# Kavanii Contact Centre: requirements

Sections 1 to 7 of "Requirements and Claude development prompt: Genesys-style CX platform" (5 November 2026, Saravanan Mohanasundaram). This is the source of truth for the build. Decisions on the assumptions and open questions are in [assumptions.md](assumptions.md).

## 1. Scope and assumptions

The product is a multi-tenant, cloud-hosted contact centre platform (working name Kavanii Contact Centre) covering the five capability areas Genesys lists on its site: AI automation, voice and inbound contact handling, digital engagement, workforce engagement, and customer journey management, plus an open API and integration layer (Genesys home page, read on 5 November 2026).

It is an original product with equivalent capabilities. It must not copy Genesys branding, UI designs, text, proprietary code or trademarks.

### In scope

- Inbound and outbound voice, IVR and automatic call distribution (ACD)
- Digital channels: web messaging, WhatsApp, SMS, email, social messaging
- AI virtual agent, agent copilot, knowledge base and a no-code AI configuration studio
- Unified agent desktop, supervisor console and admin console
- Quality management, conversation analytics, forecasting and scheduling
- Journey analytics, reporting dashboards and predictive web engagement
- Public REST API, webhooks, event stream and CRM connectors

### Out of scope for version 1

- Operating as a licensed telecommunications carrier (voice runs through a CPaaS or SIP trunk provider)
- On-premises deployment
- Native mobile apps for agents (the web app must be responsive instead)
- An app marketplace for third-party developers

### Assumptions to confirm

| # | Assumption | Why it matters |
|---|---|---|
| A1 | Full platform is the end goal, delivered in six phases; Phase 1 is a usable MVP | Sets the size of each Claude build session |
| A2 | Voice uses a CPaaS provider (for example Twilio or Telnyx) behind an adapter interface | Avoids building a media and carrier stack |
| A3 | AI features call Claude through the Anthropic API, with the model name set in configuration | Keeps AI vendor and model swappable |
| A4 | Hosting is in an Australian cloud region with data stored in Australia | Drives privacy, residency and latency requirements |
| A5 | Initial target is small and mid-size contact centres of 5 to 500 agents per tenant | Sets performance targets in section 6 |
| A6 | Stack is TypeScript end to end (React, Node.js, PostgreSQL) | Claude builds faster in one language across the codebase |

## 2. Users and roles

Six roles use the platform, and every permission is enforced on the server through role-based access control scoped to a tenant and its divisions.

| Role | Main goals | Key screens |
|---|---|---|
| Customer (end user) | Get an answer or outcome on any channel without repeating themselves | Web messenger widget, phone, WhatsApp, SMS, email |
| Agent | Handle interactions across channels with full customer context and AI help | Agent desktop, softphone, copilot panel, knowledge search |
| Supervisor | Monitor queues and agents live, coach, review quality, manage schedules | Live dashboards, monitor and barge, evaluations, schedules |
| Administrator | Configure users, queues, skills, flows, channels, integrations and security | Admin console, flow designer, AI studio, audit log |
| Analyst | Understand performance and customer journeys | Reports, journey analytics, data export |
| Developer | Extend and integrate the platform | API keys, OAuth clients, webhooks, API reference |

Permissions are granular (for example `routing:queue:edit`, `recording:view`, `quality:evaluation:score`) and are grouped into editable roles. A user can hold several roles, each limited to one or more divisions.

## 3. Functional requirements

There are 72 numbered requirements across ten modules. Priority uses MoSCoW: M = must have, S = should have, C = could have. The Phase column maps to section 7.

### 3.1 Platform, tenancy and administration

| ID | Requirement | Pri | Phase |
|---|---|---|---|
| PLT-01 | Multi-tenant organisations with strict data isolation; every record carries a tenant ID enforced at the database layer | M | 1 |
| PLT-02 | Divisions inside a tenant to separate business units, with objects (queues, flows, users) assigned to a division | S | 2 |
| PLT-03 | User management: invite, activate, deactivate, bulk CSV import, profile, skills and languages with proficiency 1 to 5 | M | 1 |
| PLT-04 | Authentication by email and password with MFA, plus SSO through SAML 2.0 and OpenID Connect | M | 1 |
| PLT-05 | Role-based access control with granular permissions and custom roles (section 2) | M | 1 |
| PLT-06 | Immutable audit log of every configuration change: who, what, when, before and after values | M | 1 |
| PLT-07 | Presence and status model: Available, Busy, Away, Break, Meal, Meeting, Training, Offline, plus tenant-defined secondary statuses | M | 1 |
| PLT-08 | Business hours, holiday calendars and emergency groups usable in any flow | M | 1 |

### 3.2 Voice services

| ID | Requirement | Pri | Phase |
|---|---|---|---|
| VOI-01 | Browser softphone over WebRTC: answer, hold, mute, transfer (blind and consult), conference, DTMF, wrap-up | M | 1 |
| VOI-02 | Phone number management per tenant: buy new numbers or add the tenant's existing numbers (VOI-10 to VOI-13), and assign each number to a flow | M | 1 |
| VOI-03 | Bring your own carrier: each tenant can connect its own SIP trunk, with its own credentials, IP allow-list, codecs and failover route, and keep its numbers with its current carrier | M | 2 |
| VOI-04 | Call recording with dual-channel audio, encrypted storage, retention policies and consent announcement | M | 1 |
| VOI-05 | Secure pause and resume of recording during card payment capture | M | 2 |
| VOI-06 | Voicemail to queue and to user, with transcription | S | 2 |
| VOI-07 | Callback: customer keeps their place in queue and is called back when an agent is free | M | 2 |
| VOI-08 | Outbound campaigns with preview, progressive and predictive dialling, contact lists, do-not-call lists and calling-hour rules | S | 4 |
| VOI-09 | Real-time speech-to-text transcription of both call legs, available to copilot and analytics | M | 3 |
| VOI-10 | Tenant-owned number inventory: every number belongs to exactly one tenant, the tenant is resolved from the dialled number before any flow runs, and a number can never be assigned to two tenants | M | 1 |
| VOI-11 | Bring existing numbers without a new trunk: port-in request with authority document upload and status tracking, or forward the existing number to a platform number as a quick start | M | 2 |
| VOI-12 | Outbound caller ID: a tenant can present only numbers it owns or has verified by a code call; caller ID is set per queue, campaign and user; unverified numbers are blocked | M | 2 |
| VOI-13 | Tenant-owned messaging identities: each tenant registers its own WhatsApp Business number, SMS number or sender ID, with provider credentials stored encrypted per tenant | M | 3 |

A tenant can use its own number in three ways: port it to the platform (VOI-11), keep it with its carrier and connect a SIP trunk (VOI-03), or forward it to a platform number (VOI-11). Each tenant gets its own provider subaccount so numbers, usage and billing stay separate.

### 3.3 Routing and ACD

| ID | Requirement | Pri | Phase |
|---|---|---|---|
| RTG-01 | Queues with members, wrap-up codes, service-level target, alerting timeout and per-media settings | M | 1 |
| RTG-02 | Routing methods: longest idle, skills-based with relaxation over time, preferred agent, and bullseye expansion rings | M | 1 |
| RTG-03 | One routing engine for all media types (voice, message, email, callback) with a common interaction model | M | 1 |
| RTG-04 | Agent utilisation rules: how many concurrent interactions per media type, and which types can interrupt others | M | 2 |
| RTG-05 | Priority and ageing so that waiting interactions rise in priority over time | M | 1 |
| RTG-06 | In-queue handling: position and estimated wait announcements, music, overflow to another queue, offer callback | M | 2 |
| RTG-07 | AI predictive routing that scores agent and interaction pairs against a chosen KPI (for example handle time or resolution) | C | 6 |
| RTG-08 | Transfers between agents, queues and flows keep the full transcript, attributes and history | M | 1 |

### 3.4 Flow designer and IVR

| ID | Requirement | Pri | Phase |
|---|---|---|---|
| FLW-01 | Visual drag-and-drop flow designer for inbound call, in-queue, inbound message, inbound email, bot and outbound flows | M | 2 |
| FLW-02 | Actions: play prompt, collect input (DTMF and speech), menu, decision, switch, set variable, loop, data lookup, transfer, disconnect | M | 2 |
| FLW-03 | Data actions that call external REST APIs with mapped inputs, outputs, timeouts and failure paths | M | 2 |
| FLW-04 | Text-to-speech and uploaded audio prompts, per language | M | 2 |
| FLW-05 | Versioning: draft, validate, publish, roll back, and compare versions | M | 2 |
| FLW-06 | Reusable sub-flows and a test harness that simulates an interaction through a flow | S | 3 |
| FLW-07 | Flows stored as JSON so they can be exported, imported and promoted between environments | S | 3 |

### 3.5 Digital channels

| ID | Requirement | Pri | Phase |
|---|---|---|---|
| DIG-01 | Embeddable web messenger: asynchronous, persistent history, attachments, rich cards, quick replies, typing indicators, configurable branding | M | 1 |
| DIG-02 | WhatsApp Business messaging, including approved template messages for outbound | M | 3 |
| DIG-03 | SMS inbound and outbound | M | 3 |
| DIG-04 | Email: inbound through hosted address or forwarding, threading, canned responses, attachments, auto-reply | M | 3 |
| DIG-05 | Social messaging: Facebook Messenger and Instagram direct messages | S | 4 |
| DIG-06 | Open messaging API so any third-party channel can be connected by webhook | S | 4 |
| DIG-07 | Co-browse and screen share started from a live web messaging session | C | 6 |
| DIG-08 | Authenticated web messaging that passes a signed customer identity from the host website | S | 3 |

### 3.6 Agent desktop and customer profile

| ID | Requirement | Pri | Phase |
|---|---|---|---|
| AGT-01 | Single-page agent workspace: interaction list, active conversation, customer profile, history, knowledge, copilot, scripts and wrap-up in one view | M | 1 |
| AGT-02 | Unified customer profile that merges identities (phone, email, messenger ID, WhatsApp) into one contact with a full interaction timeline | M | 2 |
| AGT-03 | Canned responses with variables, organised in libraries by queue | M | 1 |
| AGT-04 | Agent scripts: guided pages with fields and actions, shown by queue or flow | S | 3 |
| AGT-05 | Agent-to-agent and agent-to-supervisor internal chat, and a raise-hand request for help | S | 2 |
| AGT-06 | Keyboard shortcuts, screen-reader support and desktop notifications for every alerting interaction | M | 1 |

### 3.7 AI automation

| ID | Requirement | Pri | Phase |
|---|---|---|---|
| AI-01 | Virtual agent for voice and digital that understands intent, asks follow-up questions, and completes tasks by calling approved tools (data actions) | M | 3 |
| AI-02 | Guardrails: each virtual agent has a written goal, allowed tools, forbidden topics, an escalation policy and a maximum number of turns; every tool call is logged | M | 3 |
| AI-03 | Warm handover to a human with a generated summary, detected intent, collected data and sentiment | M | 3 |
| AI-04 | Knowledge base: articles with categories, labels, versions, feedback, and import from URL, PDF and DOCX; semantic search with cited answers | M | 3 |
| AI-05 | Agent copilot: live suggested replies, surfaced knowledge articles, next-best action, auto-summary and suggested wrap-up code at the end of each interaction | M | 3 |
| AI-06 | Supervisor and admin copilot: natural-language questions over reporting data and guided configuration | C | 6 |
| AI-07 | AI studio: no-code screen to create and test virtual agents, prompts, tools and guardrails, with versioning and a sandbox conversation tester | S | 4 |
| AI-08 | AI governance: per-tenant toggle for each AI feature, redaction of personal data before model calls, usage metering, and a visible label whenever a customer is talking to AI | M | 3 |

### 3.8 Workforce engagement

| ID | Requirement | Pri | Phase |
|---|---|---|---|
| WEM-01 | Quality management: evaluation forms with weighted questions and critical items, manual scoring, calibration and agent acknowledgement | M | 4 |
| WEM-02 | AI-assisted scoring that pre-fills evaluation answers from the transcript with evidence quotes, for human review | S | 5 |
| WEM-03 | Conversation intelligence: transcription, sentiment, topic and phrase detection, silence and overtalk measures on 100% of interactions | M | 4 |
| WEM-04 | Live monitoring: listen, whisper, barge and take over for voice; view and join for digital | M | 2 |
| WEM-05 | Forecasting of volume and handle time per queue and interval from history, and schedule generation against shift rules | S | 5 |
| WEM-06 | Schedule management: shifts, time-off requests, shift trades, adherence tracking in real time | S | 5 |
| WEM-07 | Performance scorecards, coaching sessions, learning assignments and optional gamification leaderboards | C | 6 |

### 3.9 Analytics, reporting and journey management

| ID | Requirement | Pri | Phase |
|---|---|---|---|
| ANA-01 | Real-time dashboards for queues, agents and flows: waiting, longest wait, service level, abandon rate, handle time, occupancy, refreshed at least every 3 seconds | M | 1 |
| ANA-02 | Historical reporting with interval, daily and custom ranges, filters, saved views, scheduled export to CSV and email | M | 2 |
| ANA-03 | Journey analytics: visualise the paths customers take across channels and flows, with conversion and drop-off per step | S | 5 |
| ANA-04 | Predictive web engagement: track website behaviour, define segments and outcomes, and trigger a proactive message or content offer | C | 6 |

### 3.10 APIs and integrations

| ID | Requirement | Pri | Phase |
|---|---|---|---|
| INT-01 | Public REST API covering every admin and runtime function, with OAuth 2.0 clients, scopes, rate limits and an OpenAPI 3.1 specification | M | 1 |
| INT-02 | Webhooks and a WebSocket notification service with topic subscriptions for interaction, presence and queue events | M | 2 |
| INT-03 | CRM connectors with screen pop, click-to-dial and activity logging: Salesforce, Zoho CRM, ServiceNow and Microsoft Dynamics, built on one connector framework | S | 4 |

## 4. Architecture and technology

The platform is a modular monolith at first: one deployable backend with clear module boundaries that can be split into services later. All media types share one interaction model and one routing engine.

Customer channels and staff apps both enter through the edge layer. Core services own the interaction lifecycle, call AI services when a flow or agent needs them, and write state and events to the data layer.

> The source document's six-layer architecture diagram was an image and did not come through in the pasted text. Add it here if it is needed.

### 4.1 Technologies used

The stack is TypeScript end to end, with open-source components and every external vendor behind an interface so it can be swapped. Versions are pinned to the latest stable release at project start and recorded in `docs/adr/`.

#### Frontend

| Area | Technology | Used for | Alternative |
|---|---|---|---|
| Language | TypeScript (strict mode) | All web apps and shared types | None |
| Framework and build | React with Vite | Agent desktop, supervisor console, admin console, AI studio | Next.js |
| Styling and components | Tailwind CSS with Radix UI primitives | Accessible, themeable UI with light and dark modes | Material UI |
| Server state | TanStack Query | API caching, pagination, optimistic updates | RTK Query |
| Client state | Zustand | Softphone, presence and active-interaction state | Redux Toolkit |
| Real-time client | Native WebSocket with a typed topic client | Live interaction, presence and queue events | Socket.IO |
| Flow designer canvas | React Flow | Drag-and-drop IVR, routing and bot flows (FLW-01) | Custom SVG canvas |
| Charts | Apache ECharts | Dashboards, reports, journey views | Recharts |
| Messenger widget | Preact, bundled as a single script | Embeddable web messenger under 100 KB (NFR-06) | Lit web component |

#### Backend and data

| Area | Technology | Used for | Alternative |
|---|---|---|---|
| Runtime and framework | Node.js with NestJS | Modular monolith API and workers | Fastify; Go for the routing engine if latency demands |
| API | REST with OpenAPI 3.1, generated typed client | Public and internal API (INT-01) | GraphQL for the UI only |
| Authentication | OAuth 2.0, OpenID Connect and SAML 2.0 through Keycloak | Login, MFA, SSO, API clients (PLT-04) | Auth0, Amazon Cognito |
| Database | PostgreSQL with row-level security | System of record and tenant isolation (PLT-01) | None for the MVP |
| Data access | Prisma, with the tenant context set per transaction | Schema, migrations, typed queries | Drizzle ORM |
| Vector search | pgvector extension | Knowledge embeddings and semantic search (AI-04) | OpenSearch vectors |
| Cache and live state | Redis | Presence, queue state, routing locks, WebSocket fan-out | Valkey |
| Event bus | NATS JetStream | Interaction events, webhooks, analytics feed | Apache Kafka |
| Background jobs | BullMQ on Redis | Exports, transcription, scheduled reports, campaigns | Temporal |
| Analytics store | ClickHouse | Interval aggregates and conversation detail records | PostgreSQL partitions for the MVP |
| Object storage | S3-compatible storage with server-side encryption | Recordings, attachments, exports | Azure Blob Storage |

#### Communications

| Area | Technology | Used for | Alternative |
|---|---|---|---|
| Voice | CPaaS programmable voice behind `VoiceProvider` | Tenant-owned numbers in per-tenant subaccounts, inbound and outbound calls, recording (A2) | SIP trunks through a session border controller (VOI-03) |
| Browser calling | WebRTC with the provider's browser SDK | Agent softphone (VOI-01) | SIP.js with a self-hosted media server |
| WhatsApp, SMS and social | Provider messaging APIs behind `MessagingProvider` | Digital channels (DIG-02, 03, 05) | Direct Meta Cloud API |
| Web messaging | First-party WebSocket service | Web messenger (DIG-01) | None |
| Email | Inbound webhook and outbound API from an email delivery provider | Email channel (DIG-04) | IMAP and SMTP connector |

#### AI and speech

| Area | Technology | Used for | Alternative |
|---|---|---|---|
| Language model | Claude through the Anthropic API behind `ModelGateway` | Virtual agent, copilot, summaries, AI scoring, topic and sentiment analysis (A3) | Any model with tool use, by configuration |
| Tool calling | Model tool use mapped to platform data actions | Virtual agent tasks with an allow-list (AI-01, AI-02) | None |
| Embeddings | Embedding model behind `ModelGateway` | Knowledge indexing and retrieval | Vendor of choice |
| Speech to text | Streaming speech recognition behind `SpeechToText` | Live transcription for voice bot, copilot and analytics (VOI-09) | Vendor of choice |
| Text to speech | Neural voices behind `TextToSpeech` | IVR prompts and voice virtual agent (FLW-04) | Vendor of choice |
| Redaction | Rule-based and model-based personal-data detection | Masking before model calls and in transcripts (AI-08) | Microsoft Presidio |

#### DevOps, quality and observability

| Area | Technology | Used for | Alternative |
|---|---|---|---|
| Monorepo | pnpm workspaces with Turborepo | Shared packages, cached builds | Nx |
| Containers | Docker; Docker Compose for local development | Reproducible environments with provider simulators | Podman |
| Orchestration | Kubernetes on a managed service in an Australian region | Scaling and zero-downtime deploys (NFR-01, NFR-05) | Managed container service |
| Infrastructure as code | Terraform | Cloud resources per environment | Pulumi |
| CI/CD | GitHub Actions | Lint, type-check, tests, scans, deploy | GitLab CI |
| Unit and integration tests | Vitest and Supertest | Logic and API tests (NFR-16) | Jest |
| End-to-end tests | Playwright | Acceptance criteria in section 7 | Cypress |
| Load tests | k6 | Routing and messaging throughput (NFR-02) | Artillery |
| Security scanning | Dependency audit, static analysis and container scanning in CI | NFR-07 | Vendor of choice |
| Observability | OpenTelemetry, Prometheus, Grafana and Loki | Traces, metrics, logs per interaction (NFR-13) | Datadog |
| Secrets | Cloud secrets manager | Keys, provider credentials, per-tenant encryption keys | HashiCorp Vault |

## 5. Data model and APIs

The central entity is the Interaction: one customer contact on any channel, made of participants and segments, routed through queues and flows.

| Entity | Key fields | Relationships |
|---|---|---|
| Organisation | id, name, region, plan, feature flags | Has many divisions, users, queues |
| Division | id, name | Scopes users, queues, flows |
| User | id, email, name, status, presence, roles, skills, languages | Member of queues; participant in interactions |
| Role / Permission | id, name, permission strings | Assigned to users per division |
| Queue | id, name, media settings, routing method, SLA target, wrap-up codes | Has members; receives interactions |
| Skill / Language | id, name | Linked to users with proficiency 1 to 5 |
| Flow / FlowVersion | id, type, JSON definition, version, state | Bound to numbers, addresses, queues |
| Interaction | id, media type, direction, state, priority, attributes, start and end time | Has participants, segments, recordings, transcript |
| Participant | id, purpose (customer, agent, flow, bot), address | Belongs to an interaction; has segments |
| Segment | id, type (alert, interact, hold, wrap-up), start, end, wrap-up code | Belongs to a participant |
| Message | id, direction, body, attachments, timestamps | Belongs to a digital interaction |
| Contact | id, names, identifiers (phones, emails, channel IDs), custom fields | Linked to interactions; merged identities |
| Recording / Transcript | id, storage key, duration, redaction state, utterances | Belongs to an interaction |
| KnowledgeArticle | id, title, body, labels, version, embedding | Belongs to a knowledge base |
| VirtualAgent | id, goal, tools, guardrails, prompt version | Used by flows |
| EvaluationForm / Evaluation | id, questions, weights, scores, evidence | Evaluation links agent and interaction |
| Schedule / Shift / Forecast | id, period, intervals, values | Linked to users and queues |
| AuditEvent | id, actor, action, entity, before, after, time | Per organisation, append-only |
| PhoneNumber / ChannelAddress | number or address, channel, source (purchased, ported, SIP trunk, forwarded), verification status, provider subaccount | Belongs to exactly one organisation; bound to a flow; usable as caller ID once verified |

Interaction state machine: `created → in_flow → queued → alerting → connected ⇄ held → wrap_up → closed`, with `abandoned`, `transferred` and `callback_scheduled` as side paths. Every transition emits an event.

### Public API conventions

- Base path `/api/v1`, JSON, cursor pagination, ISO 8601 UTC timestamps, idempotency keys on POST
- OAuth 2.0: authorisation code with PKCE for apps, client credentials for servers, scopes that mirror permissions
- Standard error body: `code`, `message`, `details`, `correlationId`
- Rate limit of 300 requests per minute per client by default, returned in response headers
- Resource groups: `/users`, `/routing/queues`, `/routing/skills`, `/flows`, `/interactions`, `/conversations/messages`, `/telephony/numbers`, `/recordings`, `/knowledge`, `/ai/agents`, `/quality/evaluations`, `/wfm/schedules`, `/analytics/query`, `/webhooks`, `/audit`

Event topics (WebSocket and webhook): `interaction.created`, `interaction.state_changed`, `interaction.message_received`, `interaction.closed`, `user.presence_changed`, `queue.stats_updated`, `recording.available`, `transcript.available`, `evaluation.released`.

## 6. Non-functional requirements

These targets are proposed defaults for a 5 to 500 agent tenant (assumption A5) and each needs sign-off before build.

| ID | Area | Requirement |
|---|---|---|
| NFR-01 | Availability | 99.95% monthly for call handling and routing; 99.9% for admin and reporting; no single point of failure across two availability zones |
| NFR-02 | Routing latency | Routing decision in under 200 ms at the 95th percentile; agent alert delivered within 500 ms of the decision |
| NFR-03 | Voice quality | Mean opinion score of 4.0 or higher; softphone reconnects automatically within 5 seconds of a network drop |
| NFR-04 | AI latency | Copilot suggestion within 2 seconds of a customer turn; voice virtual agent first audio within 1.2 seconds of end of speech |
| NFR-05 | Scale | 500 concurrent agents and 2,000 concurrent interactions per tenant; 50 tenants per cluster; horizontal scaling without downtime |
| NFR-06 | UI performance | Agent desktop interactive in under 3 seconds on a standard laptop; messenger widget under 100 KB gzipped |
| NFR-07 | Security | TLS 1.2 or higher in transit, AES-256 at rest, per-tenant encryption keys for recordings, OWASP ASVS Level 2, secrets in a vault, dependency and static scanning in CI |
| NFR-08 | Privacy | Australian Privacy Act and Australian Privacy Principles; GDPR-style export and deletion per contact; configurable retention per data type; data stored in Australia (A4) |
| NFR-09 | Payments | No card data stored or transcribed; pause and resume recording (VOI-05) so the platform stays out of PCI DSS scope where possible |
| NFR-10 | Recording consent | Configurable consent announcement before recording, and per-queue recording rules, to meet Australian call-recording laws |
| NFR-11 | AI safety | No customer data used for model training; personal data redacted before model calls where a feature allows; human review path for AI-scored evaluations; prompt-injection tests in CI |
| NFR-12 | Accessibility | WCAG 2.2 Level AA for all staff apps and the messenger widget |
| NFR-13 | Observability | Structured logs, metrics and distributed traces with a correlation ID per interaction; per-tenant health dashboard and public status page |
| NFR-14 | Recovery | Recovery point of 15 minutes and recovery time of 1 hour; daily backups tested monthly |
| NFR-15 | Localisation | UI strings externalised; English at launch; time zones per user and per queue |
| NFR-16 | Quality of code | TypeScript strict mode, 80% unit-test coverage on core modules, contract tests for every provider adapter, end-to-end tests for each acceptance criterion in section 7 |

## 7. Build phases and acceptance criteria

The build runs in six phases, and each phase ends with a working, demonstrable product. A phase is complete only when its acceptance tests pass as automated end-to-end tests.

| Phase | Delivers | Requirements | Acceptance criteria |
|---|---|---|---|
| 1. Core MVP | Tenancy, users, roles, presence, queues, skills routing, softphone, web messenger, agent desktop, live dashboard, public API | PLT-01, 03 to 08; VOI-01, 02, 04, 10; RTG-01 to 03, 05, 08; DIG-01; AGT-01, 03, 06; ANA-01; INT-01 | An inbound call and a web message each route to the right skilled agent, are answered, transferred, wrapped up and appear on the dashboard and in the API. Tenant A cannot read tenant B data in any test. |
| 2. Flows and supervision | Flow designer, IVR, callbacks, voicemail, in-queue handling, utilisation, customer profile, monitoring, historical reports, webhooks | PLT-02; VOI-03, 05 to 07, 11, 12; RTG-04, 06; FLW-01 to 05; AGT-02, 05; WEM-04; ANA-02; INT-02 | An admin builds and publishes a menu flow with a data lookup without code. A caller requests a callback and receives it in order. A supervisor listens, whispers and barges. Recording pauses during payment. Two tenants each add their own number by port, SIP trunk or forwarding; calls reach only the owning tenant, and an unverified caller ID is rejected. |
| 3. Digital and AI | WhatsApp, SMS, email, authenticated messaging, virtual agent, knowledge, copilot, transcription, AI governance, scripts | VOI-09, 13; FLW-06, 07; DIG-02 to 04, 08; AGT-04; AI-01 to 05, 08 | A virtual agent resolves a scripted set of 20 test conversations at 80% or better, and hands over the rest with a correct summary. Copilot cites a knowledge article for each suggested answer. No forbidden tool is called in the injection test suite. |
| 4. Outbound and quality | Campaign dialler, social channels, open messaging, AI studio, evaluations, conversation intelligence, CRM connectors | VOI-08; DIG-05, 06; AI-07; WEM-01, 03; INT-03 | A progressive campaign honours do-not-call and calling hours. An evaluation is scored, released and acknowledged. Sentiment and topics appear on every transcript. A CRM record pops on answer. |
| 5. Workforce and journeys | Forecasting, scheduling, adherence, AI-assisted scoring, journey analytics | WEM-02, 05, 06; ANA-03 | A four-week forecast is generated from history and a schedule meets shift rules. AI pre-scores an evaluation with evidence quotes. A journey view shows drop-off per step. |
| 6. Optimisation | Predictive routing, predictive web engagement, co-browse, scorecards and gamification, admin copilot | RTG-07; DIG-07; AI-06; WEM-07; ANA-04 | Predictive routing runs as an A/B test against standard routing with a reported KPI difference. A web visitor in a defined segment receives a proactive offer. |

### Definition of done for every phase

- [ ] All listed requirements implemented and traced to tests by requirement ID
- [ ] Unit, contract and end-to-end tests pass in CI; coverage target met (NFR-16)
- [ ] OpenAPI specification and API reference updated
- [ ] Database migrations are reversible and tested
- [ ] Security scan clean; no secrets in the repository
- [ ] Accessibility check passes on every new screen (NFR-12)
- [ ] README, architecture decision records and a runbook updated
- [ ] Demo script and seed data let a new person run the phase demo locally in under 15 minutes
