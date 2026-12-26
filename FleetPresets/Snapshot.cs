using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace FleetPresets;

// Frame-local: keep only Entry values for display. An apply operation must
// obtain new provider objects, including any fields this plugin doesn't know.
internal sealed class Snapshot
{
    private readonly Dictionary<ulong, JObject> characters = [];
    private readonly Dictionary<Target, JObject> details = [];
    private readonly Dictionary<Target, Options?> values = [];

    public Entry[] Entries() => values.Select(p => new Entry(p.Key, p.Value)).ToArray();
    public bool Matches(Target target, Options? expected) =>
        expected != null && values.TryGetValue(target, out var current) && current == expected;

    public static Snapshot Read(IClient client, Kind? scope = null)
    {
        var result = new Snapshot();
        var allowed = client.Registered().Where(id => id != 0).GroupBy(id => id)
            .Where(g => g.Count() == 1).Select(g => g.Key).ToHashSet();
        if (allowed.Count == 0) return result;
        var rows = client.Offline().OfType<JObject>().Where(c => c["CID"]?.Type == JTokenType.Integer)
            .GroupBy(c => (ulong)c["CID"]!).Where(g => allowed.Contains(g.Key) && g.Count() == 1)
            .Select(g => g.First()).ToArray();
        // This bulk getter has no creation side effects, unlike GetAdditionalRetainerData.
        var additional = scope == Kind.Subs || rows.Length == 0 ? null : client.Additional();
        foreach (var row in rows)
        {
            var name = Text(row["Name"]);
            var world = Text(row["World"]);
            if (!Valid(name) || !Valid(world)) continue;
            var owner = new Owner((ulong)row["CID"]!, name + "@" + world);
            result.characters.Add(owner.Cid, row);
            if (scope != Kind.Retainers)
                result.AddSlots(owner, Kind.Subs, row, row["AdditionalSubmarineData"] as JObject);
            if (scope != Kind.Subs)
                result.AddSlots(owner, Kind.Retainers, row, additional);
        }
        return result;
    }

    private static string Text(JToken? token) => token?.Type == JTokenType.String ? (string)token! : "";
    private static bool Valid(string value) => value.Length is > 0 and <= 64 && value.Trim() == value &&
        !value.Equals("Unknown", StringComparison.OrdinalIgnoreCase) && !value.Any(char.IsControl);

    private void AddSlots(Owner owner, Kind kind, JObject row, JObject? map)
    {
        bool sub = kind == Kind.Subs;
        if (row[sub ? "OfflineSubmarineData" : "RetainerData"] is not JArray list) return;
        var names = list.Select(v => Text((v as JObject)?["Name"])).ToArray();
        var duplicates = names.GroupBy(x => x, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < Math.Min(sub ? 4 : 10, list.Count); i++)
        {
            // The number belongs to the original list, including disabled or invalid slots.
            var name = names[i];
            var identity = sub ? row["FCID"] : (list[i] as JObject)?["RetainerID"];
            var target = new Target(owner, kind, i + 1, Valid(name) ? name : "—",
                identity?.Type == JTokenType.Integer ? (ulong)identity : 0);
            values.Add(target, null);
            if (!Valid(name) || duplicates.Contains(name) || identity?.Type != JTokenType.Integer) continue;
            var key = sub ? name : $"#{owner.Cid:X16} {name}";
            if (map?[key] is not JObject item) continue;
            var settings = sub ? (Options?)ReadShip(item, row, name) : ReadRetainer(item);
            if (settings == null) continue;
            values[target] = settings;
            details.Add(target, item);
        }
    }

    private static Ship? ReadShip(JObject data, JObject row, string name)
    {
        if (data["VesselBehavior"]?.Type != JTokenType.Integer ||
            data["UnlockMode"]?.Type != JTokenType.Integer ||
            row["EnabledSubs"] is not JArray enabled || enabled.Any(n => n.Type != JTokenType.String) ||
            row["RetainerData"] is not JArray || row["OfflineAirshipData"] is not JArray ||
            row["AdditionalAirshipData"] is not JObject || row["UnlockedGatheringItems"] is not JArray ||
            row["ClassJobLevelArray"] is not JArray) return null;
        int behavior = (int)data["VesselBehavior"]!, mode = (int)data["UnlockMode"]!;
        if (behavior is < 0 or > 4 || mode is < 0 or > 2) return null;
        return new((Behavior)behavior, (Mode)mode, enabled.Any(n => Text(n) == name),
            Text(data["SelectedUnlockPlan"]), Text(data["SelectedPointPlan"]));
    }

    private static Retainer? ReadRetainer(JObject data)
    {
        if (data["WithdrawGil"]?.Type != JTokenType.Boolean || data["Deposit"]?.Type != JTokenType.Boolean ||
            data["WithdrawGilPercent"]?.Type != JTokenType.Integer ||
            data["EnablePlanner"]?.Type != JTokenType.Boolean || data["VenturePlanIndex"]?.Type != JTokenType.Integer ||
            data["VenturePlan"] is not JObject plan || plan["List"] is not JArray list) return null;
        int percent = (int)data["WithdrawGilPercent"]!;
        if (percent is < 1 or > 100) return null;
        bool hasPlan = list.Count != 0 && list.All(x => x is JObject task &&
            (long?)task["ID"] > 0 && (long?)task["Num"] > 0);
        return new((bool)data["EnablePlanner"]!, (uint)data["VenturePlanIndex"]!,
            (bool)data["WithdrawGil"]!, (bool)data["Deposit"]!, percent, hasPlan, plan.ToString(Formatting.None),
            Text(data["LinkedVenturePlan"]), Text(plan["Name"]));
    }

    public Action[] Prepare(IClient client, Change[] changes)
    {
        var actions = new List<Action>();
        var ships = new HashSet<ulong>();
        foreach (var change in changes)
        {
            var t = change.Target;
            var data = details[t];
            switch (change.After)
            {
                case Ship s:
                    var row = characters[t.Owner.Cid];
                    var enabled = (JArray)row["EnabledSubs"]!;
                    if (s.Active != ((Ship)change.Before!).Active)
                    {
                        if (s.Active) enabled.Add(t.Name);
                        else foreach (var token in enabled.Where(n => Text(n) == t.Name).ToArray()) token.Remove();
                    }
                    data["VesselBehavior"] = (int)s.Behavior;
                    data["UnlockMode"] = (int)s.Mode;
                    if (s.PointPlan != ((Ship)change.Before!).PointPlan) data["SelectedPointPlan"] = s.PointPlan;
                    if (s.UnlockPlan != ((Ship)change.Before!).UnlockPlan) data["SelectedUnlockPlan"] = s.UnlockPlan;
                    if (ships.Add(t.Owner.Cid)) actions.Add(() => client.WriteCharacter(row));
                    break;
                case Retainer r:
                    if (r.PlanSignature != ((Retainer)change.Before!).PlanSignature)
                        data["VenturePlan"] = JObject.Parse(r.PlanSignature);
                    data["EnablePlanner"] = r.Planner;
                    data["VenturePlanIndex"] = r.Position;
                    data["WithdrawGil"] = r.Gil;
                    data["Deposit"] = r.Deposit;
                    data["WithdrawGilPercent"] = r.Percent;
                    actions.Add(() => client.WriteRetainer(t.Owner.Cid, t.Name, data));
                    break;
                default:
                    throw new InvalidDataException("Unsupported change");
            }
        }
        return actions.ToArray();
    }
}
