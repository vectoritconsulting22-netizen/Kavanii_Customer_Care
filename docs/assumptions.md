# Decisions and assumptions

## Decisions from the project owner (5 November 2026)

| Topic                      | Decision                                                                                                                               |
| -------------------------- | -------------------------------------------------------------------------------------------------------------------------------------- |
| Location and stack         | New TypeScript monorepo, `kavanii-contact-centre`, as specified (A6). `kavanii-support-callcentre` (.NET) stays separate and untouched |
| Goal                       | Commercial product sold to other contact centres, so the NFRs are real targets                                                         |
| Product name               | Kavanii Contact Centre, with `@kavanii/*` packages                                                                                     |
| Theme                      | Matches dev.kavanii.com.au. See [design/theme.md](design/theme.md)                                                                     |
| AI data residency (A4, A3) | Deferred. Must be settled before Phase 3                                                                                               |

## Still open

| #   | Question                                                                                                                                                                                          | Needed by           |
| --- | ------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- | ------------------- |
| Q1  | Can AI processing leave Australia? The direct Anthropic API route in A3 has not been checked against an Australia-only rule. The sibling project blocked all AI calls over this issue with OpenAI | Phase 3             |
| Q2  | Sign-off on NFR-01 to NFR-16, which the spec says each need sign-off before build                                                                                                                 | Before Phase 1 ends |
| Q3  | Which voice and messaging providers, and do accounts exist? The sibling project is set up for Twilio, which makes it the likely first adapter                                                     | First real call     |
| Q4  | Which CRM connector comes first? The sibling project uses Zoho Desk, while INT-03 lists Zoho CRM                                                                                                  | Phase 4             |
| Q5  | Should the full platform be built in order, or only one area first? Assumed full platform, in order (A1)                                                                                          | Now, if different   |

## Readings of ambiguous requirements

These were approved with [plans/phase-1-plan.md](plans/phase-1-plan.md) on 5 November 2026.

| #   | Requirement                                                                                    | Reading                                                                                                                                                               |
| --- | ---------------------------------------------------------------------------------------------- | --------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| R1  | PLT-08 says "usable in any flow", but flows arrive in Phase 2                                  | Phase 1 builds calendars, emergency groups and an open-or-closed evaluator, used by queues. The flow action arrives with FLW-02                                       |
| R2  | VOI-02 says "add existing numbers", but the mechanisms are VOI-03, 11 and 13 in Phases 2 and 3 | Phase 1 covers buying a number on the simulator, the inventory, and assignment. Until flows exist, a number is assigned to a queue through a placeholder default flow |
| R3  | "Every table has organisation_id"                                                              | Exceptions are the `organisation` table itself (keyed by its own ID) and the global permission catalogue, which holds no tenant data                                  |
| R4  | ANA-01 and the ClickHouse analytics store                                                      | Live figures come from Redis and PostgreSQL in Phase 1, using the MVP alternative in section 4.1. ClickHouse arrives with ANA-02                                      |
| R5  | Divisions are Phase 2 (PLT-02), but roles are "scoped to a tenant and its divisions"           | Phase 1 schema includes `division_id` with one default division per tenant, so Phase 2 needs no permission rework                                                     |
