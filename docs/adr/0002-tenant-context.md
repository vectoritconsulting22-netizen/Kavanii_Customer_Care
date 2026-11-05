# ADR 0002: Tenant context and row-level security

**Status:** accepted, 5 November 2026. The roles exist now, and the rest is implemented in M1.

PLT-01 requires isolation enforced at the database layer, including when application code has a bug.

## Decision

- The API connects as `kavanii_app`: not a superuser, not a table owner, and without `BYPASSRLS`. Table owners skip row-level security by default, so the application must never own tables.
- `kavanii_migrator` owns the schema and runs migrations. The API never holds its credentials.
- Every tenant table has `organisation_id`, with row-level security enabled and forced, and a policy comparing it to `current_setting('app.organisation_id')`.
- Each request's queries run inside a transaction that starts with `SELECT set_config('app.organisation_id', $1, true)`. The `true` limits the setting to that transaction, so it can't leak to the next user of a pooled connection.
- With no tenant set, policies match no rows, so a missing context fails closed.

## Tests

- **In place:** the role can't bypass row-level security or change the schema.
- **Added in M1:** cross-tenant reads and writes fail, a missing context returns nothing, the setting doesn't leak across pooled connections, and a new tenant table without a policy fails the suite.

## Consequences

Every query needs a transaction, which adds a small cost. Work that spans tenants, such as resolving the tenant from a dialled number (VOI-10), needs a narrow, audited path and will get its own ADR in M6.
