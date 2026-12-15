using System.Text.RegularExpressions;
using Kavanii.BackOffice.Api.Billing;

namespace Kavanii.BackOffice.Api.Marketing;

/// <summary>What a branch or wait-until looks at for one person.</summary>
public sealed record JourneyFacts(DateTime Now, MarketingSubscriber Subscriber, Lead? Lead, BillingAccount? Account,
    Func<string, MarketingMessage?> EmailAt);

/// <summary>Plain rules for journeys, free of the database: graph checks, conditions and SMS hours.</summary>
public static partial class JourneyRules
{
    public const int MaxSteps = 40;
    public const int MaxWaitHours = 24 * 90;

    public static string Label(JourneyStep s) => !string.IsNullOrWhiteSpace(s.Label) ? s.Label! : s.Kind switch
    {
        JourneyStepKinds.Email => "Send email",
        JourneyStepKinds.Sms => "Send SMS",
        JourneyStepKinds.Task => "Staff task",
        JourneyStepKinds.Wait => "Wait",
        JourneyStepKinds.WaitUntil => "Wait until",
        JourneyStepKinds.Branch => "If / else",
        _ => "End",
    };

    public static bool ValidKey(string? key) => key is not null && KeyPattern().IsMatch(key);

    [GeneratedRegex("^[a-z0-9][a-z0-9-]{0,39}$")]
    private static partial Regex KeyPattern();

    /// <summary>
    /// Problems with the shape of the journey (empty list = fine): one start, no step pointing nowhere, every step
    /// reachable from the start, every path able to reach an end, and no loop that never waits.
    /// </summary>
    public static List<string> Validate(string? startKey, IReadOnlyList<JourneyStep> steps)
    {
        var errors = new List<string>();
        if (steps.Count == 0) return ["Add at least one step."];
        if (steps.Count > MaxSteps) return [$"A journey can have at most {MaxSteps} steps."];
        var byKey = new Dictionary<string, JourneyStep>();
        foreach (var s in steps)
        {
            if (!ValidKey(s.Key)) errors.Add($"Step id \"{s.Key}\" must be lower case letters, digits and dashes.");
            else if (!byKey.TryAdd(s.Key, s)) errors.Add($"Two steps share the id \"{s.Key}\".");
            if (!JourneyStepKinds.All.Contains(s.Kind)) errors.Add($"Step \"{s.Key}\" has an unknown type.");
        }
        if (errors.Count > 0) return errors;
        if (startKey is null || !byKey.ContainsKey(startKey))
            return ["Choose the first step."];

        foreach (var s in steps)
        {
            string Name() => $"Step \"{s.Key}\"";
            switch (s.Kind)
            {
                case JourneyStepKinds.Email or JourneyStepKinds.Sms:
                    if (s.ContentDraftId is null) errors.Add($"{Name()} needs {(s.Kind == "sms" ? "SMS" : "email")} content.");
                    NeedNext(s, errors);
                    break;
                case JourneyStepKinds.Task:
                    if (string.IsNullOrWhiteSpace(s.TaskTitle)) errors.Add($"{Name()} needs a task title.");
                    NeedNext(s, errors);
                    break;
                case JourneyStepKinds.Wait:
                    if (s.WaitHours is < 1 or > MaxWaitHours) errors.Add($"{Name()}: wait 1 hour to 90 days.");
                    NeedNext(s, errors);
                    break;
                case JourneyStepKinds.WaitUntil:
                    if (s.TimeoutHours is < 1 or > MaxWaitHours) errors.Add($"{Name()}: the timeout is 1 hour to 90 days.");
                    CheckCondition(s, byKey, errors);
                    NeedBoth(s, errors);
                    break;
                case JourneyStepKinds.Branch:
                    CheckCondition(s, byKey, errors);
                    NeedBoth(s, errors);
                    break;
            }
            foreach (var target in Targets(s))
                if (!byKey.ContainsKey(target)) errors.Add($"Step \"{s.Key}\" points to \"{target}\", which doesn't exist.");
        }
        if (errors.Count > 0) return errors;

        // Reachable from the start.
        var reach = Walk(startKey, byKey);
        foreach (var s in steps.Where(s => !reach.Contains(s.Key)))
            errors.Add($"Step \"{s.Key}\" can't be reached from the first step.");

        // Every reachable step can get to an end.
        var canEnd = new HashSet<string>(steps.Where(s => s.Kind == JourneyStepKinds.End).Select(s => s.Key));
        var changed = true;
        while (changed)
        {
            changed = false;
            foreach (var s in steps)
                if (!canEnd.Contains(s.Key) && Targets(s).Any(canEnd.Contains)) { canEnd.Add(s.Key); changed = true; }
        }
        foreach (var s in steps.Where(s => reach.Contains(s.Key) && !canEnd.Contains(s.Key)))
            errors.Add($"Step \"{s.Key}\" never reaches an end step.");

        // A loop must contain a wait, or one run would go round forever.
        var instant = steps.Where(s => s.Kind is not (JourneyStepKinds.Wait or JourneyStepKinds.WaitUntil)).Select(s => s.Key).ToHashSet();
        var state = new Dictionary<string, int>();
        bool Loops(string key)
        {
            state[key] = 1;
            foreach (var t in Targets(byKey[key]).Where(instant.Contains))
            {
                if (state.GetValueOrDefault(t) == 1) return true;
                if (state.GetValueOrDefault(t) == 0 && Loops(t)) return true;
            }
            state[key] = 2;
            return false;
        }
        if (instant.Any(k => state.GetValueOrDefault(k) == 0 && Loops(k)))
            errors.Add("There is a loop with no wait in it. Add a wait step inside the loop.");
        return errors;
    }

    public static IEnumerable<string> Targets(JourneyStep s) =>
        new[] { s.NextKey, s.YesKey, s.NoKey }.Where(k => !string.IsNullOrEmpty(k)).Select(k => k!);

    private static HashSet<string> Walk(string start, Dictionary<string, JourneyStep> byKey)
    {
        var seen = new HashSet<string>();
        var stack = new Stack<string>();
        stack.Push(start);
        while (stack.Count > 0)
        {
            var k = stack.Pop();
            if (!seen.Add(k) || !byKey.TryGetValue(k, out var s)) continue;
            foreach (var t in Targets(s)) stack.Push(t);
        }
        return seen;
    }

    private static void NeedNext(JourneyStep s, List<string> errors)
    {
        if (string.IsNullOrEmpty(s.NextKey)) errors.Add($"Step \"{s.Key}\" needs a next step.");
    }

    private static void NeedBoth(JourneyStep s, List<string> errors)
    {
        var what = s.Kind == JourneyStepKinds.WaitUntil ? ("condition met", "timed out") : ("yes", "no");
        if (string.IsNullOrEmpty(s.YesKey)) errors.Add($"Step \"{s.Key}\" needs a next step for {what.Item1}.");
        if (string.IsNullOrEmpty(s.NoKey)) errors.Add($"Step \"{s.Key}\" needs a next step for {what.Item2}.");
    }

    private static void CheckCondition(JourneyStep s, Dictionary<string, JourneyStep> byKey, List<string> errors)
    {
        var name = $"Step \"{s.Key}\"";
        switch (s.ConditionKind)
        {
            case JourneyConditions.Clicked or JourneyConditions.Opened:
                if (s.RefKey is null || !byKey.TryGetValue(s.RefKey, out var r) || r.Kind != JourneyStepKinds.Email)
                    errors.Add($"{name} must point at an email step in this journey.");
                break;
            case JourneyConditions.LeadStatus:
                if (s.ConditionValue is null || !LeadStatuses.All.Contains(s.ConditionValue)) errors.Add($"{name}: choose a lead status.");
                break;
            case JourneyConditions.OnboardingAtLeast:
                if (!int.TryParse(s.ConditionValue, out var p) || p is < 0 or > 100) errors.Add($"{name}: onboarding percent is 0 to 100.");
                break;
            case JourneyConditions.ActiveWithinDays:
                if (!int.TryParse(s.ConditionValue, out var d) || d is < 1 or > 365) errors.Add($"{name}: days is 1 to 365.");
                break;
            case JourneyConditions.HasTag:
                if (EngageRules.Tag(s.ConditionValue) is null) errors.Add($"{name}: enter a tag.");
                break;
            default:
                errors.Add($"{name} needs a condition.");
                break;
        }
    }

    /// <summary>True when the person meets the condition now. Missing data (no trial account, never active) is "no".</summary>
    public static bool Evaluate(JourneyStep s, JourneyFacts f) => s.ConditionKind switch
    {
        JourneyConditions.Clicked => s.RefKey is not null && f.EmailAt(s.RefKey) is { Clicks: > 0 },
        JourneyConditions.Opened => s.RefKey is not null && f.EmailAt(s.RefKey) is { Opens: > 0 } or { Clicks: > 0 },
        JourneyConditions.LeadStatus => f.Lead?.Status == s.ConditionValue,
        JourneyConditions.OnboardingAtLeast => int.TryParse(s.ConditionValue, out var p) && f.Account?.OnboardingPercent is { } have && have >= p,
        JourneyConditions.ActiveWithinDays => int.TryParse(s.ConditionValue, out var d) && f.Account?.LastActiveUtc is { } seen &&
                                              seen >= f.Now.AddDays(-d),
        JourneyConditions.HasTag => EngageRules.Tag(s.ConditionValue) is { } tag && f.Subscriber.Tags.Contains("," + tag + ","),
        _ => false,
    };

    public static string Describe(JourneyStep s) => s.ConditionKind switch
    {
        JourneyConditions.Clicked => $"clicked a link in \"{s.RefKey}\"",
        JourneyConditions.Opened => $"opened \"{s.RefKey}\"",
        JourneyConditions.LeadStatus => $"lead status is {s.ConditionValue}",
        JourneyConditions.OnboardingAtLeast => $"onboarding is {s.ConditionValue}% or more",
        JourneyConditions.ActiveWithinDays => $"active in Kavanii in the last {s.ConditionValue} days",
        JourneyConditions.HasTag => $"has tag {s.ConditionValue}",
        _ => "condition",
    };

    // ---------- SMS hours ----------

    public const int SmsOpensHour = 8;
    public const int SmsClosesHour = 20;

    private static readonly TimeZoneInfo Sydney = Support.SupportHours.FindZone("Australia/Sydney") ?? TimeZoneInfo.Utc;

    /// <summary>SMS go out 8am to 8pm Sydney time only.</summary>
    public static bool SmsHoursOpen(DateTime utc)
    {
        var local = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), Sydney);
        return local.Hour is >= SmsOpensHour and < SmsClosesHour;
    }

    /// <summary>The next 8am in Sydney (today's if it is before 8am).</summary>
    public static DateTime NextSmsWindow(DateTime utc)
    {
        var local = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), Sydney);
        var day = local.Hour < SmsOpensHour ? local.Date : local.Date.AddDays(1);
        var open = DateTime.SpecifyKind(day.AddHours(SmsOpensHour), DateTimeKind.Unspecified);
        return TimeZoneInfo.ConvertTimeToUtc(open, Sydney);
    }

    /// <summary>Why someone leaves a journey, or null: unsubscribed, no consent, do not contact, or (optionally) a customer.</summary>
    public static string? ExitReason(MarketingSubscriber? s, Lead? lead, BillingAccount? account, bool emailSuppressed, bool exitOnCustomer)
    {
        if (s is null) return "Removed from the list";
        if (emailSuppressed) return "Unsubscribed";
        if (EngageRules.CannotMessage(s, "email", false) is { } reason) return reason;
        if (lead?.Status == LeadStatuses.DoNotContact) return "Lead marked do not contact";
        if (account?.Status == BillingStatuses.Cancelled) return "Account cancelled";
        if (exitOnCustomer && (BillingStatuses.IsPaying(account?.Status) || lead?.Status == LeadStatuses.Won)) return "Became a customer";
        return null;
    }
}
