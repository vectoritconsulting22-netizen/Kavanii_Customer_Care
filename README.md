# Kavanii Contact Centre

A multi-tenant, AI-powered omnichannel contact centre platform. The scope is in [docs/requirements.md](docs/requirements.md).

**Status:** Phase 1, module M0 (scaffold). There are no calls, messages, sign-in or routing yet. [docs/traceability.md](docs/traceability.md) shows the status of every requirement.

## Repository

| Path                 | Contents                                              |
| -------------------- | ----------------------------------------------------- |
| `apps/api`           | NestJS API                                            |
| `apps/web`           | Staff web app                                         |
| `apps/messenger`     | Embeddable messenger widget                           |
| `packages/shared`    | Design tokens and shared types                        |
| `packages/providers` | Third-party interfaces, simulators and contract tests |
| `e2e`                | Playwright end-to-end and accessibility tests         |
| `infra`              | Docker Compose and database roles                     |
| `docs`               | Requirements, plan, decisions, theme and traceability |

## Run the tests

You need Node 24 and pnpm (`corepack enable pnpm`). Docker isn't needed, because tests start their own PostgreSQL.

```bash
pnpm install
pnpm --filter @kavanii/e2e exec playwright install chromium
pnpm build
pnpm verify
```

## Run the apps

Without Docker, the web app and widget still run, and `/ready` reports the missing services as down.

```bash
cp .env.example .env
pnpm build
pnpm dev
```

| App                        | Address                                                   |
| -------------------------- | --------------------------------------------------------- |
| Staff web app              | http://localhost:5180                                     |
| Messenger demo page        | http://localhost:5181                                     |
| API liveness and readiness | http://localhost:3000/health, http://localhost:3000/ready |

`pnpm dev` runs the compiled API, so rebuild it after changing API code, or run `pnpm --filter @kavanii/api exec tsc -p tsconfig.build.json --watch` in a second terminal.

## Run the full stack

This needs Docker Desktop. On Windows on ARM, use its ARM build, which needs WSL2.

```bash
cp .env.example .env
docker compose --env-file .env -f infra/docker-compose.yml up -d --wait
pnpm --filter @kavanii/api db:migrate
pnpm dev
```

http://localhost:3000/ready should then report every service as up.

| Service                 | Address               |
| ----------------------- | --------------------- |
| PostgreSQL              | localhost:5432        |
| Redis                   | localhost:6379        |
| NATS                    | localhost:4222        |
| Object storage          | http://localhost:9000 |
| Keycloak                | http://localhost:8081 |
| Mailpit (catches email) | http://localhost:8025 |

To undo the newest migration, run `pnpm --filter @kavanii/api db:rollback`.

## Working on it

[CLAUDE.md](CLAUDE.md) holds the engineering rules, and [docs/adr](docs/adr) records the decisions behind them.

Simulator results show that our own logic works, not that a real vendor behaves the same way. Treat anything tested only on simulators as unproven against real calls.
