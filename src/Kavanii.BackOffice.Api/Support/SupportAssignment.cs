using Kavanii.BackOffice.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.Support;

/// <summary>What the assignment engine chose, and why. <see cref="StaffId"/> null = the Unassigned queue.</summary>
public sealed record AssignmentOutcome(Guid? StaffId, string? StaffName, string? Team, Guid? RuleId, string? RuleName,
    string Reason, string Candidates);

/// <summary>A Support or Admin staff member as the engine sees them.</summary>
public sealed record AgentLoad(Guid Id, string Name, string? Team, bool IsTeamLead, int Open, int? Max,
    DateTime? OnLeaveUntilUtc, IReadOnlySet<string> Skills, DateTime? LastAssignedUtc)
{
    public bool OnLeave(DateTime now) => OnLeaveUntilUtc is { } until && until > now;

    public bool AtLimit => Max is { } max && Open >= max;
}

/// <summary>
/// Automatic assignment. Active rules run top to bottom; a rule's conditions (severity, category, module, plan, source)
/// must all match; its action picks from a team or skill group (round robin, least workload, previous owner or the
/// team lead on duty), a named person, or the requester's previous owner. People on leave, not active or at their limit
/// are skipped; when no rule finds anyone the ticket stays in the Unassigned queue. Every decision is kept.
/// </summary>
public sealed class AssignmentEngine(BackOfficeDbContext db, DateTime now)
{
    /// <summary>Support and Admin staff with their workload (active tickets they own), team, skills and leave.</summary>
    public async Task<List<AgentLoad>> AgentsAsync(CancellationToken ct)
    {
        var staff = await db.StaffUsers.AsNoTracking()
            .Where(s => s.IsActive).Where(TicketOwners.Filter)
            .Select(s => new { s.Id, s.Name }).ToListAsync(ct);
        var ids = staff.Select(s => s.Id).ToList();
        var availability = await db.Set<StaffAvailability>().AsNoTracking().Where(a => ids.Contains(a.StaffId))
            .ToDictionaryAsync(a => a.StaffId, ct);
        var skills = (await db.Set<StaffSkill>().AsNoTracking().Where(k => ids.Contains(k.StaffId)).ToListAsync(ct))
            .GroupBy(k => k.StaffId).ToDictionary(g => g.Key, g => (IReadOnlySet<string>)g.Select(k => k.Skill).ToHashSet());
        var open = await db.SupportTickets.AsNoTracking()
            .Where(t => t.AssigneeId != null && TicketStatuses.Active.Contains(t.Status))
            .GroupBy(t => t.AssigneeId!.Value).Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Key, x => x.Count, ct);
        var last = await db.Set<AssignmentDecision>().AsNoTracking()
            .Where(d => d.ChosenStaffId != null)
            .GroupBy(d => d.ChosenStaffId!.Value).Select(g => new { g.Key, Last = g.Max(d => d.CreatedUtc) })
            .ToDictionaryAsync(x => x.Key, x => x.Last, ct);

        return staff.Select(s =>
        {
            availability.TryGetValue(s.Id, out var a);
            return new AgentLoad(s.Id, s.Name, a?.Team, a?.IsTeamLead ?? false, open.GetValueOrDefault(s.Id),
                a?.MaxOpenTickets, a?.OnLeaveUntilUtc, skills.GetValueOrDefault(s.Id) ?? new HashSet<string>(),
                last.TryGetValue(s.Id, out var l) ? l : null);
        }).OrderBy(a => a.Name).ToList();
    }

    /// <summary>
    /// Runs the rules for a ticket without saving anything. <paramref name="category"/> and <paramref name="severity"/>
    /// stand in for the ticket's own when it has none yet (the triage suggestion). <paramref name="exclude"/> is never
    /// chosen (the owner going on leave).
    /// </summary>
    public async Task<AssignmentOutcome> DecideAsync(SupportTicket t, CancellationToken ct, string? category = null,
        string? severity = null, Guid? exclude = null)
    {
        var rules = await db.Set<AssignmentRule>().AsNoTracking().Where(r => r.IsActive)
            .OrderBy(r => r.Order).ThenBy(r => r.Name).ToListAsync(ct);
        if (rules.Count == 0)
            return new AssignmentOutcome(null, null, null, null, null,
                "No assignment rules are turned on, so it waits in the Unassigned queue.", "");

        var agents = await AgentsAsync(ct);
        var plan = t.PracticeId is { } pid
            ? await db.BillingAccounts.AsNoTracking().Where(a => a.PracticeId == pid).Select(a => a.PlanCode).FirstOrDefaultAsync(ct)
            : null;
        var cat = t.DeskCategory ?? category;
        var sev = severity ?? t.Severity;
        var tried = new List<string>();

        foreach (var rule in rules)
        {
            if (!Matches(rule, t, cat, sev, plan)) continue;
            var (chosen, why, looked) = await PickAsync(rule, t, agents, exclude, ct);
            if (chosen is not null)
                return new AssignmentOutcome(chosen.Id, chosen.Name, rule.Team ?? chosen.Team, rule.Id, rule.Name,
                    $"Rule \"{rule.Name}\": {why}", Cut(looked, 2000));
            tried.Add($"\"{rule.Name}\" ({why})");
        }

        return new AssignmentOutcome(null, null, null, null, null,
            Cut(tried.Count == 0
                ? "No assignment rule matched, so it waits in the Unassigned queue."
                : "Matching rules found nobody available (" + string.Join("; ", tried) + "), so it waits in the Unassigned queue.", 500),
            "");
    }

    /// <summary>
    /// Load sharing when no rule found anyone: the available agent (not on leave, under their limit) with the fewest
    /// active tickets, then whoever had one longest ago. <paramref name="before"/> is why the rules didn't place it.
    /// </summary>
    public async Task<AssignmentOutcome> LeastBusyAsync(string before, CancellationToken ct)
    {
        var agents = await AgentsAsync(ct);
        var looked = Cut(Describe(agents, a => Why(a, null)), 2000);
        var chosen = agents.Where(a => Available(a, null))
            .OrderBy(a => a.Open).ThenBy(a => a.LastAssignedUtc ?? DateTime.MinValue).ThenBy(a => a.Name).FirstOrDefault();
        var rules = before.Replace(", so it waits in the Unassigned queue", "").TrimEnd('.');
        return chosen is null
            ? new AssignmentOutcome(null, null, null, null, null,
                Cut($"{rules}, and no agent is available, so it waits in the Unassigned queue.", 500), looked)
            : new AssignmentOutcome(chosen.Id, chosen.Name, chosen.Team, null, "Least busy agent",
                Cut($"{rules}, so it went to the least busy available agent: {chosen.Name} ({chosen.Open} open).", 500), looked);
    }

    private static bool Matches(AssignmentRule r,SupportTicket t, string? category, string severity, string? plan) =>
        (r.Severity is null || r.Severity == severity) &&
        (r.Category is null || r.Category == category) &&
        (r.Module is null || string.Equals(r.Module, t.Module, StringComparison.OrdinalIgnoreCase)) &&
        (r.PlanCode is null || string.Equals(r.PlanCode, plan, StringComparison.OrdinalIgnoreCase)) &&
        (r.Source is null || r.Source == t.Source);

    private string Why(AgentLoad a, Guid? exclude) =>
        a.Id == exclude ? "the current owner" :
        a.OnLeave(now) ? "on leave" :
        a.AtLimit ? $"at their limit of {a.Max}" : "";

    private bool Available(AgentLoad a, Guid? exclude) => Why(a, exclude).Length == 0;

    private static string Describe(IEnumerable<AgentLoad> pool, Func<AgentLoad, string> why) =>
        string.Join(", ", pool.Select(a =>
        {
            var reason = why(a);
            return $"{a.Name} ({a.Open} open{(reason.Length > 0 ? ", " + reason : "")})";
        }));

    private async Task<(AgentLoad? Chosen, string Why, string Looked)> PickAsync(AssignmentRule rule, SupportTicket t,
        List<AgentLoad> agents, Guid? exclude, CancellationToken ct)
    {
        if (rule.Action == AssignmentActions.Person)
        {
            var person = agents.FirstOrDefault(a => a.Id == rule.StaffId);
            if (person is null) return (null, "that person isn't an active Support or Admin staff member", "");
            var why = Why(person, exclude);
            return why.Length == 0
                ? (person, $"assigned to {person.Name}.", Describe([person], a => Why(a, exclude)))
                : (null, $"{person.Name} is {why}", Describe([person], a => Why(a, exclude)));
        }

        // The team and/or skill group (everyone when the rule names neither).
        var pool = agents.Where(a =>
            (rule.Team is null || string.Equals(a.Team, rule.Team, StringComparison.OrdinalIgnoreCase)) &&
            (rule.Skill is null || a.Skills.Contains(rule.Skill))).ToList();
        var group = rule.Team is null && rule.Skill is null ? "all agents"
            : string.Join(" with ", new[] { rule.Team is null ? null : $"team {rule.Team}", rule.Skill is null ? null : $"skill {rule.Skill}" }
                .Where(x => x is not null));
        var looked = Describe(pool, a => Why(a, exclude));

        if (rule.Action == AssignmentActions.PreviousOwner || rule.Method == AssignmentMethods.Ownership)
        {
            var previous = await PreviousOwnerAsync(t, ct);
            var owner = previous is null ? null : agents.FirstOrDefault(a => a.Id == previous);
            if (owner is not null && Available(owner, exclude))
                return (owner, $"back to {owner.Name}, who had the requester's last ticket.",
                    Describe([owner], a => Why(a, exclude)));
            if (rule.Action == AssignmentActions.PreviousOwner && rule.Team is null && rule.Skill is null)
                return (null, owner is null ? "the requester has no earlier owner" : $"{owner.Name} is {Why(owner, exclude)}", looked);
        }

        var available = pool.Where(a => Available(a, exclude)).ToList();
        if (rule.Method == AssignmentMethods.LeadOnDuty) available = available.Where(a => a.IsTeamLead).ToList();
        if (available.Count == 0)
            return (null, pool.Count == 0 ? $"nobody in {group}" : $"nobody in {group} is available", looked);

        AgentLoad chosen;
        string how;
        if (rule.Method == AssignmentMethods.RoundRobin)
        {
            chosen = available.OrderBy(a => a.LastAssignedUtc ?? DateTime.MinValue).ThenBy(a => a.Open).ThenBy(a => a.Name).First();
            how = $"next in turn in {group}";
        }
        else
        {
            chosen = available.OrderBy(a => a.Open).ThenBy(a => a.LastAssignedUtc ?? DateTime.MinValue).ThenBy(a => a.Name).First();
            how = rule.Method == AssignmentMethods.LeadOnDuty ? $"team lead on duty in {group}, least busy" : $"least busy in {group}";
        }
        return (chosen, $"{chosen.Name}, {how} ({chosen.Open} open).", looked);
    }

    /// <summary>The owner of the requester's most recent other ticket.</summary>
    private async Task<Guid?> PreviousOwnerAsync(SupportTicket t, CancellationToken ct)
    {
        var q = db.SupportTickets.AsNoTracking().Where(x => x.Id != t.Id && x.AssigneeId != null);
        if (t.KavaniiUserId is { } user) q = q.Where(x => x.KavaniiUserId == user);
        else if (t.RequesterEmail is { } email) q = q.Where(x => x.RequesterEmail == email);
        else return null;
        return await q.OrderByDescending(x => x.CreatedUtc).Select(x => x.AssigneeId).FirstOrDefaultAsync(ct);
    }

    /// <summary>Saves the decision and puts the ticket with the chosen person (or nobody). Doesn't save the ticket.</summary>
    public AssignmentDecision Record(SupportTicket t, AssignmentOutcome o, string kind)
    {
        var decision = new AssignmentDecision
        {
            TicketId = t.Id, Kind = kind, RuleId = o.RuleId, RuleName = o.RuleName, ChosenStaffId = o.StaffId,
            ChosenName = o.StaffName, Team = o.Team, Reason = Cut(o.Reason, 500), Candidates = o.Candidates.Length == 0 ? null : o.Candidates,
            CreatedUtc = now,
        };
        db.Set<AssignmentDecision>().Add(decision);
        return decision;
    }

    /// <summary>
    /// The team lead to escalate to: a lead of the ticket's team (or the owner's), else any lead, who isn't on leave.
    /// </summary>
    public async Task<AssignmentOutcome> TeamLeadAsync(SupportTicket t, CancellationToken ct)
    {
        var agents = await AgentsAsync(ct);
        var team = t.AssignedTeam ?? agents.FirstOrDefault(a => a.Id == t.AssigneeId)?.Team;
        var leads = agents.Where(a => a.IsTeamLead).ToList();
        var looked = Describe(leads, a => a.OnLeave(now) ? "on leave" : "");
        var lead = leads.Where(a => !a.OnLeave(now))
            .OrderBy(a => team is not null && string.Equals(a.Team, team, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ThenBy(a => a.Open).ThenBy(a => a.Name).FirstOrDefault();
        return lead is null
            ? new AssignmentOutcome(null, null, team, null, null,
                "Escalated, but no team lead is available, so the owner stays the same.", looked)
            : new AssignmentOutcome(lead.Id, lead.Name, lead.Team ?? team, null, null,
                $"Escalated to {lead.Name}, team lead{(lead.Team is null ? "" : " of " + lead.Team)} ({lead.Open} open).", looked);
    }

    private static string Cut(string value, int max) => value.Length <= max ? value : value[..(max - 1)] + "…";
}
