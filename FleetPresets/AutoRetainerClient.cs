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
    string Blocker(Kind kind);
    void WriteCharacter(JObject data);
    void WriteRetainer(ulong cid, string name, JObject data);
}

internal sealed class AutoRetainerClient(IDalamudPluginInterface pi) : IClient
{
    private readonly ICallGateSubscriber<List<ulong>> ids =
        pi.GetIpcSubscriber<List<ulong>>("AutoRetainer.GetRegisteredCIDs");
    private readonly ICallGateSubscriber<JArray> offline =
        pi.GetIpcSubscriber<JArray>("AutoRetainer.GetConfig.OfflineData");
    private readonly ICallGateSubscriber<JObject> details =
        pi.GetIpcSubscriber<JObject>("AutoRetainer.GetConfig.AdditionalData");
    private readonly ICallGateSubscriber<JArray> routes =
        pi.GetIpcSubscriber<JArray>("AutoRetainer.GetConfig.SubmarinePointPlans");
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
}
