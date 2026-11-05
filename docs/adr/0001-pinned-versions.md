# ADR 0001: Pinned versions

**Status:** accepted, 5 November 2026

The spec pins the latest stable release at project start. Exact versions are in each `package.json` and `pnpm-lock.yaml`. These are deliberately not the newest available.

| Package        | Pinned  | Newest   | Why                                                                                                      |
| -------------- | ------- | -------- | -------------------------------------------------------------------------------------------------------- |
| TypeScript     | 6.0.3   | 7.0.2    | `typescript-eslint` 8.72 supports below 6.1                                                              |
| ESLint         | 9.39.5  | 10.14.0  | `eslint-plugin-jsx-a11y` 6.10 supports up to 9                                                           |
| Prisma         | 7.10.1  | 8.0.0-rc | 7.10.1 is the newest stable release. The registry's `latest` tag currently points to a release candidate |
| NestJS         | 12.3.2  | 12.3.3   | Release-age policy, below                                                                                |
| Vite           | 8.3.5   | 8.3.6    | Release-age policy                                                                                       |
| TanStack Query | 5.105.3 | 5.106.0  | Release-age policy                                                                                       |

## Release-age policy

pnpm's default policy rejects packages published in the last 24 hours, which reduces exposure to compromised releases. Pin a version that has passed it. If pnpm adds `minimumReleaseAgeExclude` to `pnpm-workspace.yaml`, remove it and pin an older version.

Only the packages listed under `allowBuilds` in `pnpm-workspace.yaml` may run install scripts.

## Pre-release dependency

`embedded-postgres` publishes only beta versions. It is used for tests only and never ships. PostgreSQL 18 binaries are the same major version as the Compose image.

## Windows on ARM

`embedded-postgres` refuses to load on Windows on ARM, so the test harness starts the package's x64 binaries directly on that platform, under emulation. CI runs on Linux x64 through the library.

## Revisit

Move to TypeScript 7 and ESLint 10 when the plugins support them.
