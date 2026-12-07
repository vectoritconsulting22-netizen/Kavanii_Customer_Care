# Back Office load test

A small load-test runner for the Back Office API. k6 and NBomber aren't installed, so it's a plain .NET console app:
`tests/Kavanii.BackOffice.LoadTests`.

It never calls a real server. It starts the Back Office **in the same process** (ASP.NET Core TestServer, the same
host the tests use) on a throw-away **SQLite** file, with synthetic practices only. Stripe and Kavanii are not called:
the Stripe webhook is signed locally with a test-only secret, and Kavanii is a stub.

## What it measures

Each scenario runs for a fixed time with a fixed number of parallel callers, after 20 warm-up calls that aren't counted.

| Scenario | What it does |
|---|---|
| Staff sign-in (password step) | `POST /api/auth/sign-in` with a real password hash check. The MFA step isn't repeated (a code can only be used once). |
| Dashboard | `GET /api/dashboard` as an Admin. |
| Revenue summary | `GET /api/revenue/summary?compare=previous` (12 months plus the 12 before, cohorts, NRR/GRR/LTV). |
| Retention list | `GET /api/retention/` (scores already worked out). |
| Stripe webhook, signed | `POST /webhooks/stripe` with an `invoice.paid` event signed like Stripe signs it (`t=...,v1=HMAC-SHA256`), checked by the real Stripe.net gateway. Each event has a new id. |
| Service API subscription | `GET /api/v1/practices/{id}/subscription` with a service token, as Kavanii calls it. |

## How to run it

From the repository folder:

```
dotnet build tests/Kavanii.BackOffice.LoadTests
dotnet run --no-build --project tests/Kavanii.BackOffice.LoadTests -- --seconds 10 --concurrency 16 --accounts 300
```

Options (all optional): `--seconds` per scenario (default 10), `--concurrency` parallel callers (default 16),
`--accounts` synthetic practices to seed (default 300). For steadier numbers build with `-c Release` and run on a quiet
machine. It prints a Markdown table you can paste below.

## Results

Run on 7 December 2026: Debug build, 12 logical CPUs, .NET 10.0.14, 16 parallel callers, 10 seconds per scenario, 300
accounts (213 paying). The machine was busy with other builds and test runs at the time, so treat these as a rough
floor, not a benchmark.

| Scenario | Requests | Requests/sec | p50 ms | p95 ms | p99 ms | Errors |
|---|---:|---:|---:|---:|---:|---:|
| Staff sign-in (password step) | 532 | 46.4 | 211.3 | 792.4 | 1997.9 | 0 |
| Dashboard (GET /api/dashboard) | 238 | 23.1 | 637.4 | 1298.5 | 1509.1 | 0 |
| Revenue summary (GET /api/revenue/summary) | 125 | 10.7 | 1335.4 | 3254.3 | 4109.8 | 0 |
| Retention list (GET /api/retention/) | 147 | 14.0 | 1001.7 | 2216.9 | 3265.6 | 0 |
| Stripe webhook, signed (POST /webhooks/stripe) | 223 | 19.4 | 195.5 | 3715.5 | 5436.6 | 0 |
| Service API subscription (GET /api/v1/practices/{id}/subscription) | 477 | 45.2 | 59.8 | 1341.4 | 8692.7 | 0 |

## Reading the numbers

- SQLite allows one writer at a time, so the webhook (which writes) queues behind itself; Postgres in production
  doesn't have that limit. The long p99 tails come from that and from the busy machine.
- The revenue summary and retention list are the heaviest reads: each call reads the stored monthly figures plus all
  accounts for the trial cohorts. They are staff pages used by a handful of people, so this is fine today; if it
  becomes slow, cache the summary per range for a few minutes.
- No requests failed in any scenario.
