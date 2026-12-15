using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Trials;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.Marketing;

public sealed record JourneyTemplateInfo(string Key, string Name, string Description, string TriggerKind, string TriggerValue);

/// <summary>
/// Starter journeys for trials. Making one creates a draft journey and draft email and SMS content (not approved, not
/// active): someone reads and approves the wording, then starts it. Nothing is sent until then.
/// </summary>
public static class JourneyTemplates
{
    public const string Activation = "trial-activation";
    public const string Expiring = "trial-expiring";

    public static readonly JourneyTemplateInfo[] All =
    [
        new(Activation, "Trial: activation",
            "Welcome email, then a check on setup progress: a text and a task for the owner if they're behind, tips if not. Later, a conversion email if they're active, or a check-in call task if not.",
            JourneyTriggers.TrialState, TrialStates.Started),
        new(Expiring, "Trial: expiring",
            "A heads-up email when the trial is about to end. If they don't click, an owner call task or a reminder depending on whether they've been active.",
            JourneyTriggers.TrialState, TrialStates.Ending),
    ];

    private sealed record Piece(string Key, string Type, string Title, string Body);

    public static async Task<Journey?> CreateAsync(BackOfficeDbContext db, string key, string by, DateTime now, CancellationToken ct)
    {
        var info = All.FirstOrDefault(t => t.Key == key);
        if (info is null) return null;
        var journey = new Journey
        {
            Name = info.Name, Status = SequenceStatuses.Draft, TriggerKind = info.TriggerKind, TriggerValue = info.TriggerValue,
            TemplateKey = key, CreatedBy = by, CreatedUtc = now, UpdatedUtc = now,
        };
        var (steps, pieces) = key == Activation ? ActivationSteps() : ExpiringSteps();
        var drafts = new Dictionary<string, ContentDraft>();
        foreach (var p in pieces)
        {
            var d = new ContentDraft
            {
                Type = p.Type, Title = p.Title, Body = p.Body, Status = ContentStatuses.Draft, OwnerId = Guid.Empty, OwnerName = by,
                Brief = $"Written for the \"{info.Name}\" journey. Check it and the links, then send it for approval.",
                CreatedUtc = now, UpdatedUtc = now,
            };
            drafts[p.Key] = d;
            db.Set<ContentDraft>().Add(d);
        }
        foreach (var s in steps)
        {
            s.JourneyId = journey.Id;
            if (s.Label is { } l && drafts.TryGetValue(l, out var d)) { s.ContentDraftId = d.Id; s.Label = d.Title; }
            db.Set<JourneyStep>().Add(s);
        }
        journey.StartKey = steps[0].Key;
        db.Set<Journey>().Add(journey);
        await db.SaveChangesAsync(ct);
        return journey;
    }

    private static JourneyStep Email(string key, string piece, string next) => new() { Key = key, Kind = JourneyStepKinds.Email, Label = piece, NextKey = next };
    private static JourneyStep Sms(string key, string piece, string next) => new() { Key = key, Kind = JourneyStepKinds.Sms, Label = piece, NextKey = next };
    private static JourneyStep Task(string key, string title, string next) => new() { Key = key, Kind = JourneyStepKinds.Task, TaskTitle = title, NextKey = next };
    private static JourneyStep Wait(string key, int hours, string next) => new() { Key = key, Kind = JourneyStepKinds.Wait, WaitHours = hours, NextKey = next };
    private static JourneyStep End(string key) => new() { Key = key, Kind = JourneyStepKinds.End };
    private static JourneyStep Branch(string key, string cond, string? value, string yes, string no, string? refKey = null) =>
        new() { Key = key, Kind = JourneyStepKinds.Branch, ConditionKind = cond, ConditionValue = value, RefKey = refKey, YesKey = yes, NoKey = no };

    private static (List<JourneyStep>, Piece[]) ActivationSteps() =>
    ([
        Email("welcome", "welcome", "wait-2-days"),
        Wait("wait-2-days", 48, "check-setup"),
        Branch("check-setup", JourneyConditions.OnboardingAtLeast, "30", "tips", "nudge-sms"),
        Sms("nudge-sms", "nudge", "owner-task"),
        Task("owner-task", "Help {practice} finish setting up their trial", "wait-5-days"),
        Email("tips", "tips", "wait-5-days"),
        Wait("wait-5-days", 120, "check-active"),
        Branch("check-active", JourneyConditions.ActiveWithinDays, "3", "convert", "call-task"),
        Email("convert", "convert", "done"),
        Task("call-task", "Check in by phone with {practice}: they haven't used Kavanii lately", "done"),
        End("done"),
    ],
    [
        new("welcome", ContentTypes.Email, "Welcome to your Kavanii trial, {{name}}",
            "# Welcome to Kavanii\n\nHi {{name}},\n\nThanks for starting a trial for {{practice}}. The quickest way to get value is to finish setup: add your team, your services and your opening hours.\n\nIf you get stuck, reply to this email and we'll help.\n\nThe Kavanii team"),
        new("nudge", ContentTypes.Sms, "Setup nudge",
            "Hi {{name}}, your Kavanii trial is waiting. Setup only takes a few minutes and we're happy to help. Reply here or call us."),
        new("tips", ContentTypes.Email, "Three quick tips for {{practice}}",
            "# Make the most of your trial\n\nHi {{name}},\n\nYou're off to a good start. Three things worth trying this week:\n\n- Book a few test appointments\n- Send a reminder to yourself\n- Invite a colleague\n\nReply any time if you'd like a hand."),
        new("convert", ContentTypes.Email, "Ready to keep going, {{name}}?",
            "# Keep Kavanii for {{practice}}\n\nHi {{name}},\n\nIt looks like Kavanii is working well for you. When you're ready, [choose a plan](https://kavanii.com.au/pricing) and keep everything you've set up.\n\nWe're here if you have questions."),
    ]);

    private static (List<JourneyStep>, Piece[]) ExpiringSteps() =>
    ([
        Email("ending", "ending", "wait-for-click"),
        new JourneyStep
        {
            Key = "wait-for-click", Kind = JourneyStepKinds.WaitUntil, ConditionKind = JourneyConditions.Clicked, RefKey = "ending",
            TimeoutHours = 48, YesKey = "done", NoKey = "check-active",
        },
        Branch("check-active", JourneyConditions.ActiveWithinDays, "3", "reminder", "call-task"),
        Email("reminder", "reminder", "done"),
        Task("call-task", "Call {practice} before their trial ends", "done"),
        End("done"),
    ],
    [
        new("ending", ContentTypes.Email, "Your Kavanii trial ends soon, {{name}}",
            "# Your trial ends soon\n\nHi {{name}},\n\nYour Kavanii trial for {{practice}} is nearly over. To keep your setup and your data, [choose a plan](https://kavanii.com.au/pricing) before it ends.\n\nNot sure which plan fits? Reply and we'll help."),
        new("reminder", ContentTypes.Email, "Last chance to keep your Kavanii setup",
            "# A quick reminder\n\nHi {{name}},\n\nYour trial for {{practice}} is about to finish. [Choose a plan](https://kavanii.com.au/pricing) to keep going, or reply if you need more time."),
    ]);
}
