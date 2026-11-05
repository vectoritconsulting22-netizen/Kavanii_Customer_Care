# Requirement traceability

Status of every requirement. The master prompt requires this to stay current, and "Done" means implemented with passing tests.

| ID     | Phase | Status                                                | Code                                                      | Tests                                       |
| ------ | ----- | ----------------------------------------------------- | --------------------------------------------------------- | ------------------------------------------- |
| PLT-01 | 1     | Partial: roles and grants only. No tenant tables yet  | `infra/postgres/roles.sql`, `apps/api/prisma/migrations/` | `apps/api/test/database.test.ts`            |
| PLT-02 | 2     | Not started                                           |                                                           |                                             |
| PLT-03 | 1     | Not started                                           |                                                           |                                             |
| PLT-04 | 1     | Not started                                           |                                                           |                                             |
| PLT-05 | 1     | Not started                                           |                                                           |                                             |
| PLT-06 | 1     | Not started                                           |                                                           |                                             |
| PLT-07 | 1     | Not started                                           |                                                           |                                             |
| PLT-08 | 1     | Not started                                           |                                                           |                                             |
| VOI-01 | 1     | Not started                                           |                                                           |                                             |
| VOI-02 | 1     | Not started                                           |                                                           |                                             |
| VOI-03 | 2     | Not started                                           |                                                           |                                             |
| VOI-04 | 1     | Not started                                           |                                                           |                                             |
| VOI-05 | 2     | Not started                                           |                                                           |                                             |
| VOI-06 | 2     | Not started                                           |                                                           |                                             |
| VOI-07 | 2     | Not started                                           |                                                           |                                             |
| VOI-08 | 4     | Not started                                           |                                                           |                                             |
| VOI-09 | 3     | Not started                                           |                                                           |                                             |
| VOI-10 | 1     | Partial: provider contract only. No inventory yet     | `packages/providers/src/`                                 | `packages/providers/src/contracts/index.ts` |
| VOI-11 | 2     | Not started                                           |                                                           |                                             |
| VOI-12 | 2     | Not started                                           |                                                           |                                             |
| VOI-13 | 3     | Not started                                           |                                                           |                                             |
| RTG-01 | 1     | Not started                                           |                                                           |                                             |
| RTG-02 | 1     | Not started                                           |                                                           |                                             |
| RTG-03 | 1     | Not started                                           |                                                           |                                             |
| RTG-04 | 2     | Not started                                           |                                                           |                                             |
| RTG-05 | 1     | Not started                                           |                                                           |                                             |
| RTG-06 | 2     | Not started                                           |                                                           |                                             |
| RTG-07 | 6     | Not started                                           |                                                           |                                             |
| RTG-08 | 1     | Not started                                           |                                                           |                                             |
| FLW-01 | 2     | Not started                                           |                                                           |                                             |
| FLW-02 | 2     | Not started                                           |                                                           |                                             |
| FLW-03 | 2     | Not started                                           |                                                           |                                             |
| FLW-04 | 2     | Not started                                           |                                                           |                                             |
| FLW-05 | 2     | Not started                                           |                                                           |                                             |
| FLW-06 | 3     | Not started                                           |                                                           |                                             |
| FLW-07 | 3     | Not started                                           |                                                           |                                             |
| DIG-01 | 1     | Not started                                           |                                                           |                                             |
| DIG-02 | 3     | Not started                                           |                                                           |                                             |
| DIG-03 | 3     | Not started                                           |                                                           |                                             |
| DIG-04 | 3     | Not started                                           |                                                           |                                             |
| DIG-05 | 4     | Not started                                           |                                                           |                                             |
| DIG-06 | 4     | Not started                                           |                                                           |                                             |
| DIG-07 | 6     | Not started                                           |                                                           |                                             |
| DIG-08 | 3     | Not started                                           |                                                           |                                             |
| AGT-01 | 1     | Not started                                           |                                                           |                                             |
| AGT-02 | 2     | Not started                                           |                                                           |                                             |
| AGT-03 | 1     | Not started                                           |                                                           |                                             |
| AGT-04 | 3     | Not started                                           |                                                           |                                             |
| AGT-05 | 2     | Not started                                           |                                                           |                                             |
| AGT-06 | 1     | Not started                                           |                                                           |                                             |
| AI-01  | 3     | Not started                                           |                                                           |                                             |
| AI-02  | 3     | Not started                                           |                                                           |                                             |
| AI-03  | 3     | Not started                                           |                                                           |                                             |
| AI-04  | 3     | Not started                                           |                                                           |                                             |
| AI-05  | 3     | Not started                                           |                                                           |                                             |
| AI-06  | 6     | Not started                                           |                                                           |                                             |
| AI-07  | 4     | Not started                                           |                                                           |                                             |
| AI-08  | 3     | Not started                                           |                                                           |                                             |
| WEM-01 | 4     | Not started                                           |                                                           |                                             |
| WEM-02 | 5     | Not started                                           |                                                           |                                             |
| WEM-03 | 4     | Not started                                           |                                                           |                                             |
| WEM-04 | 2     | Not started                                           |                                                           |                                             |
| WEM-05 | 5     | Not started                                           |                                                           |                                             |
| WEM-06 | 5     | Not started                                           |                                                           |                                             |
| WEM-07 | 6     | Not started                                           |                                                           |                                             |
| ANA-01 | 1     | Not started                                           |                                                           |                                             |
| ANA-02 | 2     | Not started                                           |                                                           |                                             |
| ANA-03 | 5     | Not started                                           |                                                           |                                             |
| ANA-04 | 6     | Not started                                           |                                                           |                                             |
| INT-01 | 1     | Partial: error format only. No resource endpoints yet | `apps/api/src/http/`                                      | `apps/api/test/http.test.ts`                |
| INT-02 | 2     | Not started                                           |                                                           |                                             |
| INT-03 | 4     | Not started                                           |                                                           |                                             |

## Foundations for non-functional requirements (M0)

These are foundations only. None of these NFRs is met yet.

| NFR    | In place                                                                                                                                              | Tests                                                           |
| ------ | ----------------------------------------------------------------------------------------------------------------------------------------------------- | --------------------------------------------------------------- |
| NFR-01 | Separate liveness and readiness endpoints. Availability itself is untested                                                                            | `apps/api/test/http.test.ts`, `apps/api/test/database.test.ts`  |
| NFR-06 | Widget size budget. Desktop load time is not measured yet                                                                                             | `apps/messenger/test/size-budget.test.ts`                       |
| NFR-07 | Security headers, safe error bodies, separate database roles, dependency, secret and static scans in CI. Container scanning waits for the first image | `apps/api/test/http.test.ts`, `.github/workflows/ci.yml`        |
| NFR-12 | Token contrast tests, automated scans and keyboard tests on the shell                                                                                 | `packages/shared/src/tokens.test.ts`, `e2e/tests/smoke.spec.ts` |
| NFR-13 | Structured logs and correlation IDs. Metrics, traces and dashboards are not in place                                                                  | `apps/api/test/http.test.ts`                                    |
| NFR-15 | UI strings kept outside components                                                                                                                    | None                                                            |
| NFR-16 | TypeScript strict mode, provider contract suites. Coverage reporting is not set up yet                                                                | `packages/providers/src/simulators.test.ts`                     |
