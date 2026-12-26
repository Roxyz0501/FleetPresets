namespace FleetPresets;

internal enum Kind { Subs, Retainers }
internal enum Behavior { Finalize, Redeploy, Level, Unlock, Route }
internal enum Mode { WhileLevel, SpamOne, Several }
internal enum Transfer { Off, Withdraw, Deposit }

internal sealed record Owner(ulong Cid, string Address);
internal sealed record Target(Owner Owner, Kind Kind, int Slot, string Name, ulong Identity);
internal abstract record Options;
internal sealed record Ship(Behavior Behavior, Mode Mode, bool Active, string UnlockPlan, string PointPlan) : Options;
internal sealed record Retainer(bool Planner, uint Position, bool Gil, bool Deposit, int Percent,
    bool HasPlan, string PlanSignature, string Link = "", string PlanName = "") : Options;

internal sealed record Entry(Target Target, Options? Current);
internal sealed record Change(Target Target, Options? Before, Options? After, string Issue = "",
    SavedPlan? Required = null, SavedPlan? Restore = null)
{
    public bool Editable => Issue == "" && Before != null && After != null && Before != After;
    public Change Reverse() => new(Target, After, Before, Required: Restore);
}

internal sealed record Rule(Behavior? Behavior = null, Mode? Mode = null, bool? Active = null,
    bool? Planner = null, Transfer? Gil = null, int? Percent = null, SavedPlan? Plan = null)
{
    public static readonly Rule Keep = new();

    public static Rule[] Example() =>
    [
        new(FleetPresets.Behavior.Unlock, FleetPresets.Mode.Several),
        new(FleetPresets.Behavior.Level), new(FleetPresets.Behavior.Level), new(FleetPresets.Behavior.Level)
    ];

    public Behavior? EffectiveBehavior => Plan?.Kind switch
    {
        PlanKind.Route => FleetPresets.Behavior.Route,
        PlanKind.Unlock => FleetPresets.Behavior.Unlock,
        _ => Behavior
    };

    public Change Propose(Entry entry, SavedPlan[]? catalog = null)
    {
        var target = entry.Target;
        switch (entry.Current)
        {
            case Ship s when target.Kind == Kind.Subs:
                if (Plan?.Kind == PlanKind.Venture || Plan == null && Behavior == FleetPresets.Behavior.Route)
                    return new(target, s, s, "ChoosePlan");
                var oldRoute = catalog?.FirstOrDefault(p =>
                    p.Kind == PlanKind.Route && s.Behavior == FleetPresets.Behavior.Route && p.Id == s.PointPlan ||
                    p.Kind == PlanKind.Unlock && s.Behavior == FleetPresets.Behavior.Unlock && p.Id == s.UnlockPlan);
                return new(target, s, s with
                {
                    Behavior = EffectiveBehavior ?? s.Behavior,
                    PointPlan = Plan?.Kind == PlanKind.Route ? Plan.Id : s.PointPlan,
                    UnlockPlan = Plan?.Kind == PlanKind.Unlock ? Plan.Id : s.UnlockPlan,
                    Mode = Mode ?? s.Mode,
                    Active = Active ?? s.Active
                }, Required: Plan, Restore: oldRoute);
            case Retainer r when target.Kind == Kind.Retainers:
                if (Plan != null && r.Link.Length > 0)
                    return new(target, r, r, "Linked");
                if (Plan != null && Plan.Kind != PlanKind.Venture || Plan == null && Planner == true && !r.HasPlan)
                    return new(target, r, r, "NoPlan");
                if (Percent is < 1 or > 100) throw new ArgumentOutOfRangeException(nameof(Percent));
                bool replacing = Plan != null && Plan.Json != r.PlanSignature;
                return new(target, r, r with
                {
                    Planner = Planner ?? r.Planner,
                    Position = replacing || Planner == true && !r.Planner ? 0 : r.Position,
                    HasPlan = Plan != null || r.HasPlan,
                    PlanSignature = Plan?.Json ?? r.PlanSignature,
                    PlanName = Plan?.Name ?? r.PlanName,
                    Gil = Gil == null ? r.Gil : Gil != Transfer.Off,
                    Deposit = Gil is Transfer.Deposit or Transfer.Withdraw ? Gil == Transfer.Deposit : r.Deposit,
                    Percent = Percent ?? r.Percent
                }, Required: Plan);
            default:
                return new(target, null, null, "Unavailable");
        }
    }

    public static Change[] Preview(IEnumerable<Entry> entries, Kind kind, ISet<Owner> selected, Rule[] rules,
        SavedPlan[]? catalog = null)
    {
        var changes = new List<Change>();
        foreach (var e in entries)
        {
            var t = e.Target;
            if (t.Kind != kind || !selected.Contains(t.Owner) || t.Slot < 1 || t.Slot > rules.Length) continue;
            var rule = rules[t.Slot - 1];
            if (rule != Keep) changes.Add(rule.Propose(e, catalog));
        }
        return changes.ToArray();
    }
}
