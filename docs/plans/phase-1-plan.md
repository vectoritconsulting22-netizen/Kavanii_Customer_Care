# Phase 1 build plan: Core MVP

**Status:** approved 5 November 2026. M0 built.

**Finish line:** an inbound call and a web message each route to the right skilled agent, are answered, transferred, wrapped up, and appear on the dashboard and in the API. Tenant A cannot read tenant B's data in any test.

## Modules, in order

| #   | Module                                                           | Requirements                         |
| --- | ---------------------------------------------------------------- | ------------------------------------ |
| M0  | Scaffold: monorepo, Docker Compose, CI, simulators, theme tokens | Enables NFR-07, 12, 13, 16           |
| M1  | Identity and tenancy                                             | PLT-01, 03, 04, 05, 06               |
| M2  | Presence, business hours                                         | PLT-07, PLT-08                       |
| M3  | Queues and skills routing                                        | RTG-01, 02, 03, 05                   |
| M4  | Interaction service, state machine, transfers                    | RTG-08, plus section 5 state machine |
| M5  | Web messenger                                                    | DIG-01                               |
| M6  | Softphone, numbers, recording on the voice simulator             | VOI-01, 02, 04, 10                   |
| M7  | Agent desktop                                                    | AGT-01, 03, 06                       |
| M8  | Live dashboard                                                   | ANA-01                               |
| M9  | Public API and OpenAPI completion                                | INT-01                               |
| M10 | Seed data, demo script, acceptance tests, phase review           | Section 7 definition of done         |

## First module for approval: M0

- **Requirements:** none directly. Sets up what NFR-07, 12, 13 and 16 need.
- **Files:**
  - Root: `package.json`, `pnpm-workspace.yaml`, `turbo.json`, base TypeScript and lint config, `README.md`, `.gitignore`, `.env.example`.
  - Apps: `apps/api` (NestJS with a health check, structured logs and correlation IDs), `apps/web` (themed shell with light and dark modes), `apps/messenger` (Preact shell with a size budget check).
  - Packages: `packages/shared` (design tokens, error shape), `packages/providers` (the five interfaces, simulators and contract test suites).
  - Infrastructure: `infra/docker-compose.yml` (PostgreSQL with pgvector, Redis, NATS JetStream, RustFS, Keycloak, Mailpit), `.github/workflows/ci.yml`.
  - Docs: `docs/traceability.md` and ADRs for pinned versions, tenant context and migrations.
- **Database:** an empty baseline migration, plus separate migration and application roles.
- **Endpoints:** `GET /health`, `GET /ready`.
- **Tests:** provider contract suites against the simulators, a token contrast test, a widget size budget test, a Playwright smoke test with an accessibility scan.
- **Note:** the spec's `packages/` list names only `shared`. Provider code in its own package is my addition, and it can move into `apps/api` if you prefer.

## Schema by module

Every table has `organisation_id` and a row-level security policy, except as noted in `docs/assumptions.md` (R3).

| Module | Tables                                                                                                                                                                   |
| ------ | ------------------------------------------------------------------------------------------------------------------------------------------------------------------------ |
| M1     | `organisation`, `division`, `app_user`, `role`, `role_permission`, `user_role`, `permission` (global), `skill`, `language`, `user_skill`, `user_language`, `audit_event` |
| M2     | `presence_definition`, `presence_event`, `business_hours`, `holiday_calendar`, `emergency_group`                                                                         |
| M3     | `queue`, `queue_member`, `queue_media_settings`, `wrapup_code`, `queue_wrapup_code`                                                                                      |
| M4     | `interaction`, `participant`, `segment`, `interaction_event`                                                                                                             |
| M5     | `message`, `message_attachment`, `messenger_deployment`                                                                                                                  |
| M6     | `phone_number` (globally unique number), `provider_subaccount`, `recording`                                                                                              |
| M7     | `canned_library`, `canned_response`                                                                                                                                      |
| M9     | `api_client`, `idempotency_key`                                                                                                                                          |

## Endpoints by module

All sit under `/api/v1`, using the section 5 conventions.

| Module | Resource groups                                                                                               |
| ------ | ------------------------------------------------------------------------------------------------------------- |
| M1     | `/users`, `/users/import`, `/roles`, `/permissions`, `/routing/skills`, `/languages`, `/audit`                |
| M2     | `/users/{id}/presence`, `/presence/definitions`, `/business-hours`, `/holiday-calendars`, `/emergency-groups` |
| M3     | `/routing/queues`, `/routing/queues/{id}/members`, `/routing/wrapup-codes`                                    |
| M4     | `/interactions`, plus `/interactions/{id}/` `answer`, `hold`, `transfer`, `wrapup` and `disconnect`           |
| M5     | `/conversations/messages`, `/messenger/deployments`, a public guest session endpoint, and a WebSocket         |
| M6     | `/telephony/numbers`, `/recordings`, and provider webhooks                                                    |
| M7     | `/canned-responses`                                                                                           |
| M8     | `/analytics/query`, and a live WebSocket feed                                                                 |
| M9     | `/oauth-clients`, and the published OpenAPI document                                                          |

## Screens

| Module | Screens                                          |
| ------ | ------------------------------------------------ |
| M1     | Sign-in, users, user detail, roles, audit log    |
| M2     | Presence control, business hours and calendars   |
| M3     | Queues, skills                                   |
| M5     | Messenger widget, widget branding settings       |
| M6     | Softphone panel, phone numbers, recording player |
| M7     | Agent desktop, canned responses                  |
| M8     | Live queue and agent dashboards                  |
| M9     | API clients                                      |

## Test plan

- **Tenant isolation:** a test over every tenant table that proves cross-tenant reads and writes fail, and that fails when a new table has no policy.
- **Permissions:** a test that fails if any endpoint lacks a permission check.
- **State machine:** every allowed and forbidden transition, and an event on each.
- **Routing:** unit tests per method, plus a k6 script against NFR-02.
- **Providers:** the same contract suite runs against each simulator now and each real adapter later.
- **Acceptance:** Playwright tests for the call path, the message path and tenant isolation, named by requirement ID.
- **Accessibility:** automated scans on every screen, plus keyboard-only tests of the agent desktop. Automated scans don't prove full WCAG conformance, so screen-reader checks stay manual.

## Gaps and conflicts found in the spec

| #   | Finding                                                                                                                                  | Proposal                                                                                                                                                                                     |
| --- | ---------------------------------------------------------------------------------------------------------------------------------------- | -------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| 1   | The starter prompt (8.3) leaves out **PLT-08** and **RTG-08**, though section 7 includes both                                            | Build them in M2 and M4                                                                                                                                                                      |
| 2   | The definition of done requires reversible migrations, but **Prisma Migrate has no built-in down migrations**                            | Keep Prisma, with a hand-written, CI-tested `down.sql` per migration. Row-level security policies are raw SQL anyway. Drizzle is the spec's alternative, but it doesn't solve this by itself |
| 3   | The starter prompt's Compose list leaves out **Keycloak**, which PLT-04 needs                                                            | Include it                                                                                                                                                                                   |
| 4   | Multi-tenant Keycloak has a design choice not covered by the spec: one realm per tenant or one shared realm. Per-tenant SSO affects this | Decide in an ADR during M1. I expect to recommend one realm per tenant, subject to checking how it behaves at 50 tenants                                                                     |
| 5   | PLT-08 and VOI-02 depend on later phases                                                                                                 | See R1 and R2 in `docs/assumptions.md`                                                                                                                                                       |
| 6   | The spec's "original visual identity" is now the Kavanii theme                                                                           | `CLAUDE.md` is updated. The rule against copying other vendors stays                                                                                                                         |

## Risks

| Risk                                               | Effect                                                                                                                                   | Response                                                                                                |
| -------------------------------------------------- | ---------------------------------------------------------------------------------------------------------------------------------------- | ------------------------------------------------------------------------------------------------------- |
| **Simulator results aren't proof of real calling** | Phase 1 can pass with no real call made. NFR-03 voice quality can't be measured, and the softphone's real provider SDK stays unexercised | Label the Phase 1 demo as simulated. Add one real-provider adapter and a live test once Q3 is answered  |
| Docker isn't installed here                        | The Compose stack can't run locally                                                                                                      | Tests use real PostgreSQL binaries, and CI runs the stack. See prerequisites                            |
| Row-level security with connection pooling         | A tenant setting that leaks between pooled connections would break isolation                                                             | Use `SET LOCAL` inside transactions only, and a non-owner role without `BYPASSRLS`, with tests for both |
| Routing latency on Node.js (NFR-02)                | The target may be missed at 2,000 interactions                                                                                           | Load test in M3, with the spec's Go fallback behind the routing interface                               |
| Phase 1 size                                       | Eleven modules, including SSO, softphone and widget, is a large phase                                                                    | Each module ends in a demo, so you can reprioritise at any point                                        |
| Commercial obligations                             | Selling this involves contracts, privacy terms and security assurance that code alone doesn't provide                                    | Treat NFR sign-off (Q2) and an external penetration test as pre-launch gates                            |

## Prerequisites on this machine

| Tool           | Status                                              | Needed for                                               |
| -------------- | --------------------------------------------------- | -------------------------------------------------------- |
| Docker Desktop | **Missing**                                         | PostgreSQL, Redis, NATS, MinIO, Keycloak, and most tests |
| pnpm           | Installed through Corepack into the user npm folder | Done                                                     |
| GitHub remote  | `vectoritconsulting22-netizen/kavanii_call_Center`  | CI                                                       |
| Git identity   | Set for this repo                                   | Done                                                     |
