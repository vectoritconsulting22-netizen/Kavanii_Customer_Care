# ADR 0003: Reversible migrations

**Status:** accepted, 5 November 2026

The definition of done requires reversible, tested migrations. Prisma Migrate has no rollback command.

## Decision

- Keep Prisma Migrate for applying migrations (`pnpm --filter @kavanii/api db:migrate`).
- Each migration folder also has a hand-written `down.sql`.
- `apps/api/scripts/migrate-down.mjs` (`db:rollback`) runs the newest migration's `down.sql` and removes its history row, in one transaction.
- Row-level security policies are raw SQL in the migrations, because Prisma's schema doesn't express them.
- A test fails if any migration has no `down.sql`, and a test applies, rolls back and reapplies.

## Consequences

- `down.sql` is written by hand, so it can be wrong. The rollback test must check real effects, not only that the script ran. In M0 it checks whether the application role can read a newly created table.
- As tables arrive, each migration's rollback needs a matching check. A rollback that drops a table also destroys its data, so production rollback needs a backup first.

## Local testing without Docker

Tests start real PostgreSQL binaries rather than a container, so row-level security is tested on a machine without Docker. CI separately brings up the full Compose stack.
