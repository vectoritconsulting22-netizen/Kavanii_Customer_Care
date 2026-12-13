-- Defect 84 data repair (Back Office, PostgreSQL). DO NOT run on a shared database without the owner's approval.
--
-- What went wrong: Kavanii's trial end was a last-day date ("to the end of that day"). The Kavanii sync and the
-- "Extend trial" date picker stored it as 00:00 UTC on that day (11 am in Sydney in summer), and sent that moment to
-- Kavanii as the exact end. Practices were paused on the morning of their last trial day.
--
-- What this does, in one transaction:
--   1. Saves the rows it will change in defect84_trial_end_backup (for rollback).
--   2. Moves each affected trial end from 00:00 UTC to midnight at the end of that day in Sydney.
--   3. A trial already marked trial_expired whose corrected end is still ahead becomes trial_extended (with a history row).
--   4. Queues the corrected state for Kavanii (replacing any undelivered update), so Kavanii opens the practice again.
--
-- Affected: trial statuses, or trial_expired in the last 30 days; no Stripe subscription; trial end exactly 00:00:00 UTC.
-- A trial end exactly at 00:00 UTC that was meant as an exact moment (rare: a website sign-up made at 00:00 UTC) gains
-- up to 13 hours, which is harmless.
--
-- Run step 0 first and check the list with the owner. Then run the rest. Finish with COMMIT (or ROLLBACK).

-- ---------- 0. Dry run: what would change ----------
SELECT a."Id", a."PracticeId", a."PracticeName", a."Status", a."TrialEndsUtc" AS old_end,
       (((a."TrialEndsUtc" AT TIME ZONE 'UTC')::date + 1)::timestamp AT TIME ZONE 'Australia/Sydney') AS new_end
FROM "BillingAccount" a
WHERE a."StripeSubscriptionId" IS NULL
  AND a."TrialEndsUtc" IS NOT NULL
  AND (a."TrialEndsUtc" AT TIME ZONE 'UTC')::time = time '00:00:00'
  AND (a."Status" IN ('pending_activation', 'trial', 'trial_extended')
       OR (a."Status" = 'trial_expired' AND a."TrialEndsUtc" >= now() - interval '30 days'))
ORDER BY a."TrialEndsUtc";

-- ---------- 1-4. The repair ----------
BEGIN;

CREATE TABLE IF NOT EXISTS defect84_trial_end_backup (
    "AccountId" uuid PRIMARY KEY,
    "PracticeId" uuid NOT NULL,
    "OldStatus" varchar(30) NOT NULL,
    "OldTrialEndsUtc" timestamp with time zone NOT NULL,
    "OldStatusChangedUtc" timestamp with time zone NULL,
    "RepairedUtc" timestamp with time zone NOT NULL DEFAULT now()
);

INSERT INTO defect84_trial_end_backup ("AccountId", "PracticeId", "OldStatus", "OldTrialEndsUtc", "OldStatusChangedUtc")
SELECT a."Id", a."PracticeId", a."Status", a."TrialEndsUtc", a."StatusChangedUtc"
FROM "BillingAccount" a
WHERE a."StripeSubscriptionId" IS NULL
  AND a."TrialEndsUtc" IS NOT NULL
  AND (a."TrialEndsUtc" AT TIME ZONE 'UTC')::time = time '00:00:00'
  AND (a."Status" IN ('pending_activation', 'trial', 'trial_extended')
       OR (a."Status" = 'trial_expired' AND a."TrialEndsUtc" >= now() - interval '30 days'))
ON CONFLICT ("AccountId") DO NOTHING;

-- 2. The corrected trial end.
UPDATE "BillingAccount" a
SET "TrialEndsUtc" = (((b."OldTrialEndsUtc" AT TIME ZONE 'UTC')::date + 1)::timestamp AT TIME ZONE 'Australia/Sydney'),
    "UpdatedUtc" = now()
FROM defect84_trial_end_backup b
WHERE b."AccountId" = a."Id" AND a."TrialEndsUtc" = b."OldTrialEndsUtc";

-- 3. Ended too early and still inside the corrected trial: back on a trial, recorded in the history.
INSERT INTO "SubscriptionChange" ("AccountId", "Field", "OldValue", "NewValue", "ChangedBy", "ChangedByName", "Reason", "ChangedUtc")
SELECT a."Id", 'status', 'trial_expired', 'trial_extended', 'system', 'Defect 84 repair',
       'Trial end corrected to the end of its last day in Sydney; the trial had ended early.', now()
FROM "BillingAccount" a
JOIN defect84_trial_end_backup b ON b."AccountId" = a."Id"
WHERE a."Status" = 'trial_expired' AND a."TrialEndsUtc" > now();

UPDATE "BillingAccount" a
SET "Status" = 'trial_extended', "StatusChangedUtc" = now(), "UpdatedUtc" = now()
FROM defect84_trial_end_backup b
WHERE b."AccountId" = a."Id" AND a."Status" = 'trial_expired' AND a."TrialEndsUtc" > now();

-- 4. Tell Kavanii (the same body BillingService.PayloadFor builds; graceEndsAt only in grace_period, so null here).
WITH payload AS (
    SELECT a."PracticeId",
           json_build_object(
               'status', a."Status",
               'planCode', a."PlanCode",
               'interval', a."Interval",
               'places', GREATEST(1, a."Places"),
               'trialEndsAt', to_char(a."TrialEndsUtc" AT TIME ZONE 'UTC', 'YYYY-MM-DD"T"HH24:MI:SS"Z"'),
               'currentPeriodEnd', CASE WHEN a."CurrentPeriodEndUtc" IS NULL THEN NULL
                                        ELSE to_char(a."CurrentPeriodEndUtc" AT TIME ZONE 'UTC', 'YYYY-MM-DD"T"HH24:MI:SS"Z"') END,
               'cancelAtPeriodEnd', a."CancelAtPeriodEnd",
               'graceEndsAt', NULL,
               'stripeCustomerId', a."StripeCustomerId",
               'paymentSetUp', false
           )::text AS body
    FROM "BillingAccount" a
    JOIN defect84_trial_end_backup b ON b."AccountId" = a."Id"
),
replaced AS (
    UPDATE "KavaniiOutbox" o
    SET "PayloadJson" = p.body, "NextAttemptUtc" = now()
    FROM payload p
    WHERE o."PracticeId" = p."PracticeId" AND o."SentUtc" IS NULL
    RETURNING o."PracticeId"
)
INSERT INTO "KavaniiOutbox" ("PracticeId", "PayloadJson", "Attempts", "NextAttemptUtc", "CreatedUtc")
SELECT p."PracticeId", p.body, 0, now(), now()
FROM payload p
WHERE p."PracticeId" NOT IN (SELECT "PracticeId" FROM replaced);

-- Check, then COMMIT; (or ROLLBACK;)
SELECT b."PracticeId", b."OldStatus", a."Status", b."OldTrialEndsUtc", a."TrialEndsUtc"
FROM defect84_trial_end_backup b JOIN "BillingAccount" a ON a."Id" = b."AccountId";
-- COMMIT;

-- ---------- Rollback (after a COMMIT) ----------
-- BEGIN;
-- UPDATE "BillingAccount" a SET "Status" = b."OldStatus", "TrialEndsUtc" = b."OldTrialEndsUtc",
--        "StatusChangedUtc" = b."OldStatusChangedUtc", "UpdatedUtc" = now()
-- FROM defect84_trial_end_backup b WHERE b."AccountId" = a."Id";
-- (Then queue each practice again from the Back Office, e.g. "Refresh from Kavanii" / a status change, so Kavanii matches.)
-- DROP TABLE defect84_trial_end_backup;
-- COMMIT;
