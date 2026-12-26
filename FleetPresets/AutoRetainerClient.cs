using System.Reflection;
using System.Runtime.Loader;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Newtonsoft.Json.Linq;

namespace FleetPresets;

// Different CLR types on the two sides of a Dalamud call gate give us detached
// JSON snapshots. Never pass partial DTOs to the two whole-record write actions.
internal interface IClient
{
    List<ulong> Registered();
    JArray Offline();
    JObject Additional();
    JArray Plans(PlanKind kind);
    bool AddRoutes(SavedPlan[] plans);
    string Blocker(Kind kind);
    void WriteCharacter(JObject data);
    void WriteRetainer(ulong cid, string name, JObject data);
}

internal sealed class AutoRetainerClient(IDalamudPluginInterface pi) : IClient
{
    private const string RouteChannel = "AutoRetainer.GetConfig.SubmarinePointPlans";
    private readonly ICallGateSubscriber<List<ulong>> ids =
        pi.GetIpcSubscriber<List<ulong>>("AutoRetainer.GetRegisteredCIDs");
    private readonly ICallGateSubscriber<JArray> offline =
        pi.GetIpcSubscriber<JArray>("AutoRetainer.GetConfig.OfflineData");
    private readonly ICallGateSubscriber<JObject> details =
        pi.GetIpcSubscriber<JObject>("AutoRetainer.GetConfig.AdditionalData");
    private readonly ICallGateSubscriber<JArray> routes =
        pi.GetIpcSubscriber<JArray>(RouteChannel);
    private readonly ICallGateSubscriber<JArray> unlocks =
        pi.GetIpcSubscriber<JArray>("AutoRetainer.GetConfig.SubmarineUnlockPlans");
    private readonly ICallGateSubscriber<JArray> ventures =
        pi.GetIpcSubscriber<JArray>("AutoRetainer.GetConfig.SavedPlans");
    private readonly ICallGateSubscriber<bool> busy =
        pi.GetIpcSubscriber<bool>("AutoRetainer.PluginState.IsBusy");
    private readonly ICallGateSubscriber<bool> multi =
        pi.GetIpcSubscriber<bool>("AutoRetainer.GetMultiModeEnabled");
    private readonly ICallGateSubscriber<JObject, object> writeCharacter =
        pi.GetIpcSubscriber<JObject, object>("AutoRetainer.WriteOfflineCharacterData");
    private readonly ICallGateSubscriber<ulong, string, JObject, object> writeRetainer =
        pi.GetIpcSubscriber<ulong, string, JObject, object>("AutoRetainer.WriteAdditionalRetainerData");

    public List<ulong> Registered() => ids.InvokeFunc();
    public JArray Offline() => offline.InvokeFunc();
    public JObject Additional() => details.InvokeFunc();
    public JArray Plans(PlanKind kind) => kind switch
    {
        PlanKind.Route => routes.InvokeFunc(),
        PlanKind.Unlock => unlocks.InvokeFunc(),
        PlanKind.Venture => ventures.InvokeFunc(),
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };
    public string Blocker(Kind kind)
    {
        if (!(kind == Kind.Subs ? writeCharacter.HasAction : writeRetainer.HasAction)) return "Missing";
        if (multi.InvokeFunc()) return "Multi";
        return busy.InvokeFunc() ? "Busy" : "";
    }
    public void WriteCharacter(JObject data) => writeCharacter.InvokeAction(data);
    public void WriteRetainer(ulong cid, string name, JObject data) => writeRetainer.InvokeAction(cid, name, data);

    // With AutoRetainer's own public API type the getter returns the list
    // itself. Other load contexts can have identically named DTOs, but
    // Dalamud returns a detached copy for those. Do not cache plugin types.
    public bool AddRoutes(SavedPlan[] plans)
    {
        if (plans.Length is < 1 or > 4 || plans.Any(p => !p.Pending || p.Kind != PlanKind.Route)) return false;
        var method = typeof(AutoRetainerClient).GetMethod(nameof(Append), BindingFlags.Static | BindingFlags.NonPublic)!;
        var candidates = AppDomain.CurrentDomain.GetAssemblies()
            .Where(a => a.GetName().Name == "AutoRetainerAPI")
            .OrderByDescending(a => AssemblyLoadContext.GetLoadContext(a)?.Assemblies
                .Any(plugin => plugin.GetName().Name == "AutoRetainer") == true);
        foreach (var assembly in candidates)
        {
            var dto = assembly.GetType("AutoRetainerAPI.Configuration.SubmarinePointPlan");
            if (dto == null) continue;
            if (method.MakeGenericMethod(dto).Invoke(null, [pi, plans]) is true) return true;
        }
        return false;
    }

    private static bool Append<T>(IDalamudPluginInterface plugin, SavedPlan[] plans) where T : class
    {
        var channel = plugin.GetIpcSubscriber<List<T>>(RouteChannel);
        var list = channel.InvokeFunc();
        if (list == null || !ReferenceEquals(list, channel.InvokeFunc())) return false;
        var items = new List<T>(plans.Length);
        foreach (var plan in plans)
        {
            var item = JObject.Parse(plan.Json).ToObject<T>();
            if (item == null) return false;
            var roundTrip = SavedPlan.Parse(PlanKind.Route, [JObject.FromObject(item)]);
            if (roundTrip.Length != 1 || !plan.MatchesRoute(roundTrip[0])) return false;
            items.Add(item);
        }
        list.AddRange(items);
        return true;
    }
}
