namespace FleetPresets;

// A draft is scoped to one tab. Targets and undo live only in this game session.
internal sealed class Draft(Kind kind)
{
    public readonly Kind Kind = kind;
    public RouteBook Book = RouteBook.Empty;
    public bool Enforced { get; private set; }
    public Rule[] Rules = Enumerable.Repeat(Rule.Keep, kind == Kind.Subs ? 4 : 10).ToArray();
    private SavedPlan[] plans = [];
    private readonly Dictionary<SavedPlan, string> captions = [];
    private readonly Dictionary<SavedPlan, string> summaries = [];
    private readonly Dictionary<(PlanKind, string), string> vessels = [];
    private readonly Dictionary<string, string> ventures = [];
    public SavedPlan[] Plans
    {
        get => plans;
        set
        {
            plans = value;
            Enforced = plans.Any(p => p.Enforced);
            captions.Clear();
            summaries.Clear();
            vessels.Clear();
            ventures.Clear();
            var groups = plans.GroupBy(p => (p.Kind, SavedPlan.Caption(p.Name)));
            foreach (var group in groups)
            {
                int index = 0;
                foreach (var p in group)
                {
                    var label = group.Key.Item2;
                    if (label.Length == 0) label = Summary(p);
                    if (group.Count() > 1) label = $"[{++index}] {label}";
                    captions[p] = label;
                    if (p.Kind == PlanKind.Venture) ventures[p.Json] = label;
                    else vessels[(p.Kind, p.Id)] = WithRoute(label, p);
                }
            }
        }
    }

    public string Label(SavedPlan plan) => captions.GetValueOrDefault(plan) ?? SavedPlan.Caption(plan.Name);
    private string WithRoute(string label, SavedPlan plan) =>
        plan.Kind == PlanKind.Route && Book.Describe(plan.Points) is { } route && route != label
            ? $"{route} / {label}" : label;

    public SavedPlan ForRoute(uint[] points, string name)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var plan in Plans.Concat(Rules.Select(r => r.Plan).OfType<SavedPlan>()))
        {
            if (plan.Kind != PlanKind.Route) continue;
            if (plan.Points.SequenceEqual(points)) return plan;
            names.Add(plan.Name);
        }
        var unique = name;
        for (int n = 2; names.Contains(unique); n++) unique = $"{name} ({n})";
        return SavedPlan.CreateRoute(points, unique);
    }

    public string Summary(SavedPlan plan)
    {
        if (plan.Pending) return Book.Describe(plan.Points) ?? plan.Summary();
        if (!summaries.TryGetValue(plan, out var text)) summaries[plan] = text =
            plan.Kind == PlanKind.Route ? Book.Describe(plan.Points) ?? plan.Summary() : plan.Summary();
        return text;
    }

    public string Assignment(Options? options, SavedPlan? requested = null) => options switch
    {
        Ship { Behavior: Behavior.Route } when requested is { Pending: true } => WithRoute(Label(requested), requested),
        Ship { Behavior: Behavior.Route } s => vessels.GetValueOrDefault((PlanKind.Route, s.PointPlan)) ?? s.PointPlan,
        Ship { Behavior: Behavior.Unlock } s when s.UnlockPlan != Guid.Empty.ToString() =>
            vessels.GetValueOrDefault((PlanKind.Unlock, s.UnlockPlan)) ?? s.UnlockPlan,
        Retainer { HasPlan: true } r => ventures.GetValueOrDefault(r.PlanSignature) ?? SavedPlan.Caption(r.PlanName),
        _ => ""
    };
    public bool CatalogError;
    public readonly HashSet<Owner> Selected = [];
    public Entry[] Data = [];
    public Entry[] Display = [];
    public Owner[] Owners = [], Visible = [];
    public string Filter = "", Status = "";
    public int Applied, Attempted;
    public Change[]? Review;
    public Change[] Undo = [];
    public readonly HashSet<Target> Included = [];
    public bool Reverting;
    public bool Ready;

    public void ReadPlans(IClient client)
    {
        CatalogError = false;
        var available = new List<SavedPlan>();
        void LoadKind(PlanKind type)
        {
            try { available.AddRange(SavedPlan.Read(client, type)); }
            catch (Exception) { CatalogError = true; }
        }
        if (Owners.Length > 0)
        {
            if (Kind == Kind.Subs)
            {
                LoadKind(PlanKind.Route);
                LoadKind(PlanKind.Unlock);
            }
            else LoadKind(PlanKind.Venture);
        }
        Plans = available.ToArray();
        for (int i = 0; i < Rules.Length; i++)
        {
            if (Rules[i].Plan is not { } choice || available.Contains(choice)) continue;
            if (choice.Pending && !CatalogError)
            {
                var points = choice.Points;
                var existing = available.FirstOrDefault(p => p.Kind == PlanKind.Route && p.Points.SequenceEqual(points));
                if (existing != null)
                {
                    Rules[i] = Rules[i] with { Plan = existing };
                    continue;
                }
                if (!available.Any(p => p.Kind == PlanKind.Route &&
                    (p.Id == choice.Id || string.Equals(p.Name, choice.Name, StringComparison.OrdinalIgnoreCase)))) continue;
            }
            Rules[i] = Rule.Keep;
            Status = "PlanRemoved";
        }
    }

    public void Load(Entry[] entries)
    {
        Data = entries.Where(e => e.Target.Kind == Kind).ToArray();
        Owners = Data.Select(e => e.Target.Owner).Distinct().ToArray();
        Selected.IntersectWith(Owners);
        Search();
        Ready = true;
        Status = "";
        Applied = Attempted = 0;
        Cancel();
    }

    public void Search()
    {
        Visible = Filter.Length == 0 ? Owners :
            Owners.Where(o => o.Address.Contains(Filter.Trim(), StringComparison.OrdinalIgnoreCase)).ToArray();
        ShowSelection();
    }

    public void ShowSelection()
    {
        var shown = Visible.ToHashSet();
        Display = Data.Where(e => shown.Contains(e.Target.Owner) &&
            (Selected.Count == 0 || Selected.Contains(e.Target.Owner))).ToArray();
    }

    public void Preview(bool undo = false)
    {
        Reverting = undo;
        Status = "";
        Review = undo ? Undo : Rule.Preview(Data, Kind, Selected, Rules, Plans);
        Included.Clear();
        foreach (var change in Review)
            if (change.Editable) Included.Add(change.Target);
    }

    public void Cancel()
    {
        Included.Clear();
        Review = null;
        Reverting = false;
    }

    public void Submit(IClient client)
    {
        if (Review == null || !Ready) return;
        var selected = Review.Where(c => c.Editable && Included.Contains(c.Target)).ToArray();
        var reverting = Reverting;
        var result = Batch.Apply(client, selected);
        switch (result.Status)
        {
            case "Success":
            case "Partial":
                var previousUndo = Undo;
                if (result.Routes != null)
                    Plans = [.. result.Routes, .. Plans.Where(p => p.Kind != PlanKind.Route)];
                if (result.Latest != null) Load(result.Latest);
                else { Ready = false; Cancel(); }
                Undo = reverting
                    ? previousUndo.Except(result.Verified).ToArray()
                    : result.Verified.Select(c => c.Reverse()).ToArray();
                Applied = result.Verified.Length;
                Attempted = selected.Length;
                // Do not leave a prior proposal armed after a submit.
                Array.Fill(Rules, Rule.Keep);
                break;
            case "Stale":
            case "RouteFailed":
                Ready = false;
                Cancel();
                break;
        }
        Status = result.Status;
    }
}

internal sealed partial class Editor
{
    internal readonly Draft Subs = new(Kind.Subs);
    internal readonly Draft Retainers = new(Kind.Retainers);
    internal Kind? Focus;
    private Draft? requested;
    private bool refresh = true;
    public void Cancel()
    {
        Subs.Cancel();
        Retainers.Cancel();
        requested = null;
        formattedReview = null;
        labels = [];
    }

    public void Tick(IClient client)
    {
        if (refresh)
        {
            refresh = false;
            requested = null;
            try
            {
                var data = Snapshot.Read(client).Entries();
                Subs.Load(data);
                Retainers.Load(data);
                Subs.ReadPlans(client);
                Retainers.ReadPlans(client);
            }
            catch (Exception)
            {
                Subs.Ready = Retainers.Ready = false;
                Subs.Status = Retainers.Status = "Missing";
                Cancel();
            }
        }
        else if (requested != null)
        {
            var draft = requested;
            requested = null;
            draft.Submit(client);
        }
    }
}
