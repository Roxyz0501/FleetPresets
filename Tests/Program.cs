using FleetPresets;
using Newtonsoft.Json.Linq;

internal static class Program
{
    public static int Main()
    {
        var checks = StorageTests.Run();
        checks += BatchTests.Run();
        checks += RouteBookTests.Run();
        checks += LocaleTests.Run();
        checks += UiTests.Run();
        Console.WriteLine($"{checks} checks passed.");
        return 0;
    }

    internal static Editor Demo(bool retainers, bool preview)
    {
        var demo = new Editor { Focus = retainers ? Kind.Retainers : Kind.Subs };
        var routes = SavedPlan.Parse(PlanKind.Route, JArray.Parse("""
            [
              {"GUID":"7461a250-9184-4978-9176-442c394ee1ad","Name":"Reef","Points":[1,2]},
              {"GUID":"028f73aa-f089-4046-9941-b430bb18044d","Name":"Trench","Points":[3,4]}
            ]
            """));
        var unlocks = SavedPlan.Parse(PlanKind.Unlock, JArray.Parse("""
            [
              {"GUID":"c498c83b-01b5-4561-82fc-a36b58f20b04","Name":"Discovery","ExcludedRoutes":[3],
               "UnlockSubs":true,"EnforceDSSSinglePoint":false,"EnforcePlan":false}
            ]
            """));
        // Both venture GUID fields are non-serialized in the provider.
        var ventures = SavedPlan.Parse(PlanKind.Venture, JArray.Parse("""
            [
              {"Name":"Hunt","List":[{"ID":1,"Num":3}],"PlanCompleteBehavior":0},
              {"Name":"Quick","List":[{"ID":395,"Num":1}],"PlanCompleteBehavior":3}
            ]
            """));
        Owner[] owners = [new(1, "Aster Vale@Anima"), new(2, "River Dawn@Carbuncle"), new(3, "Airi Bell@Shinryu")];
        string[] ships = ["Orion", "Cetus", "Vela", "Hydra"];
        string[] names = ["Olive", "Aqua", "Mica", "Star"];
        var data = new List<Entry>();
        foreach (var owner in owners)
        {
            for (int i = 0; i < (owner.Cid == 3 ? 2 : 4); i++)
            {
                data.Add(new(new(owner, Kind.Subs, i + 1, ships[i], owner.Cid),
                    new Ship(i == 3 ? Behavior.Level : Behavior.Redeploy, Mode.WhileLevel, i != 2, "", "")));
                var prior = i == 2 ? null : ventures[i == 0 ? 1 : 0];
                data.Add(new(new(owner, Kind.Retainers, i + 1, names[i], (ulong)(i + 1)),
                    new Retainer(false, 0, false, false, 100, prior != null,
                        prior?.Json ?? "", PlanName: prior?.Name ?? "")));
            }
        }
        foreach (var d in new[] { demo.Subs, demo.Retainers })
        {
            d.Load(data.ToArray());
            d.Selected.UnionWith(owners);
            d.ShowSelection();
        }
        demo.Subs.Book = new([(1, "溺没海", 15, "O"), (1, "溺没海", 10, "J"),
            (1, "溺没海", 1, "A"), (1, "溺没海", 2, "B"), (2, "Sea II", 46, "O"), (2, "Sea II", 41, "J")]);
        demo.Subs.Plans = [.. routes, .. unlocks];
        demo.Retainers.Plans = ventures;
        demo.Subs.Rules =
        [
            new(Mode: Mode.Several, Plan: unlocks[0]),
            new(Behavior.Level),
            new(Plan: routes[0]),
            new(Plan: routes[1])
        ];
        demo.Retainers.Rules[0] = new(Planner: true, Plan: ventures[0]);
        demo.Retainers.Rules[1] = new(Planner: true, Gil: Transfer.Withdraw, Percent: 40, Plan: ventures[1]);
        demo.Retainers.Rules[2] = new(Planner: true);
        demo.Retainers.Rules[3] = new(Gil: Transfer.Deposit, Percent: 50);
        if (preview) (retainers ? demo.Retainers : demo.Subs).Preview();
        return demo;
    }
}
