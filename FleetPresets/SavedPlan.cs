using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace FleetPresets;

internal enum PlanKind { Route, Unlock, Venture }

// A voyage plan is a reference. An assigned venture plan is an independent
// copy. Saved venture plans with different names can legitimately share a GUID.
internal sealed record SavedPlan(PlanKind Kind, string Id, string Name, string Json, bool Pending = false)
{
    public uint[] Points => Kind == PlanKind.Route ? JObject.Parse(Json)["Points"]!.Values<uint>().ToArray() : [];
    public bool Enforced => Kind == PlanKind.Unlock && (bool)JObject.Parse(Json)["EnforcePlan"]!;

    public static SavedPlan CreateRoute(uint[] points, string name)
    {
        if (points.Length is < 1 or > 5 || points.Contains(0u) || points.Distinct().Count() != points.Length)
            throw new ArgumentException("Invalid voyage points.", nameof(points));
        var id = Guid.NewGuid().ToString();
        var plan = new JObject { ["GUID"] = id, ["Name"] = name, ["Points"] = new JArray(points) };
        return new(PlanKind.Route, id, name, plan.ToString(Formatting.None), Pending: true);
    }

    public bool MatchesRoute(SavedPlan other) => Kind == PlanKind.Route && other.Kind == Kind &&
        other.Id == Id && other.Name == Name && other.Points.SequenceEqual(Points);

    public static SavedPlan[] Parse(PlanKind kind, JArray source)
    {
        var rows = source.OfType<JObject>().ToArray();
        var ambiguous = rows.Select(row => Text(row["GUID"])).GroupBy(x => x, StringComparer.Ordinal)
            .Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet(StringComparer.Ordinal);
        var plans = new List<SavedPlan>();
        foreach (var row in rows)
        {
            var id = Text(row["GUID"]);
            // AutoRetainer excludes VenturePlan.GUID and PlannedVenture.GUID
            // from its serialized IPC contract. The copied content identifies it.
            if (kind != PlanKind.Venture &&
                (!Guid.TryParse(id, out var key) || key == Guid.Empty || ambiguous.Contains(id))) continue;
            if (row["Delete"]?.Type == JTokenType.Boolean && (bool)row["Delete"]!) continue;
            bool usable = kind switch
            {
                PlanKind.Route => row["Points"] is JArray { Count: >= 1 and <= 5 } points &&
                    points.All(Point) && points.Select(x => (uint)x).Distinct().Count() == points.Count,
                PlanKind.Unlock => row["ExcludedRoutes"] is JArray excluded && excluded.All(Point) &&
                    row["UnlockSubs"]?.Type == JTokenType.Boolean &&
                    row["EnforceDSSSinglePoint"]?.Type == JTokenType.Boolean &&
                    row["EnforcePlan"]?.Type == JTokenType.Boolean,
                PlanKind.Venture => ValidVenture(row),
                _ => false
            };
            if (!usable) continue;
            plans.Add(new(kind, id, Text(row["Name"]), row.ToString(Formatting.None)));
        }
        return plans.Distinct().ToArray();
    }

    private static bool Integer(JToken? value, uint min, uint max) =>
        value?.Type == JTokenType.Integer && uint.TryParse(value.ToString(), out var n) && n >= min && n <= max;

    private static bool Point(JToken token) => Integer(token, 1, uint.MaxValue);

    private static bool ValidVenture(JObject row) =>
        Integer(row["PlanCompleteBehavior"], 0, 3) && row["List"] is JArray { Count: > 0 } list &&
        list.All(v => v is JObject task && Integer(task["ID"], 1, uint.MaxValue) && Integer(task["Num"], 1, 9999));

    private static string Text(JToken? token) => token?.Type == JTokenType.String ? (string)token! : "";

    public static string Caption(string name) =>
        name.Replace('\r', ' ').Replace('\n', ' ').Replace('\t', ' ').Replace('#', '＃').Trim();

    public string Summary()
    {
        var plan = JObject.Parse(Json);
        if (Kind == PlanKind.Route) return string.Join(" > ", plan["Points"]!.Values<uint>());
        if (Kind == PlanKind.Unlock) return Id;
        var list = (JArray)plan["List"]!;
        return string.Join(", ", list.Take(5).Select(t => $"#{t["ID"]} x{t["Num"]}")) +
            (list.Count > 5 ? " ..." : "");
    }

    public static SavedPlan[] Read(IClient client, PlanKind kind) => Parse(kind, client.Plans(kind));

    // Only re-read catalogs that are actually referenced in the confirmed rows.
    public static bool StillAvailable(IClient client, Change[] changes)
    {
        var required = changes.Select(c => c.Required).OfType<SavedPlan>().Distinct();
        foreach (var group in required.GroupBy(p => p.Kind))
        {
            var rows = client.Plans(group.Key);
            var fresh = Parse(group.Key, rows).ToHashSet();
            foreach (var plan in group)
            {
                if (!plan.Pending)
                {
                    if (!fresh.Contains(plan)) return false;
                    continue;
                }
                // An external edit since preview must never result in a duplicate
                // or silently switch the user to a plan they did not confirm.
                var points = plan.Points;
                if (group.Key != PlanKind.Route ||
                    rows.OfType<JObject>().Any(r => Text(r["GUID"]) == plan.Id ||
                        string.Equals(Text(r["Name"]), plan.Name, StringComparison.OrdinalIgnoreCase)) ||
                    fresh.Any(p => p.Points.SequenceEqual(points))) return false;
            }
        }
        return true;
    }
}
