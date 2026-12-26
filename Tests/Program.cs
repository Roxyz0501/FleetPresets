using FleetPresets;

internal static class Program
{
    public static int Main()
    {
        var checks = StorageTests.Run();
        checks += BatchTests.Run();
        checks += LocaleTests.Run();
        checks += UiTests.Run();
        Console.WriteLine($"{checks} checks passed.");
        return 0;
    }

    internal static Editor Demo(bool retainers, bool preview)
    {
        var demo = new Editor { Focus = retainers ? Kind.Retainers : Kind.Subs };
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
                data.Add(new(new(owner, Kind.Retainers, i + 1, names[i], (ulong)(i + 1)),
                    new Retainer(false, 1, false, false, 100, i != 2, "")));
            }
        }
        foreach (var d in new[] { demo.Subs, demo.Retainers })
        {
            d.Load(data.ToArray());
            d.Selected.UnionWith(owners);
        }
        demo.Subs.Rules = Rule.Example();
        demo.Retainers.Rules[0] = new(Planner: true);
        demo.Retainers.Rules[1] = new(Gil: Transfer.Withdraw, Percent: 40);
        demo.Retainers.Rules[2] = new(Planner: true);
        demo.Retainers.Rules[3] = new(Gil: Transfer.Deposit, Percent: 50);
        if (preview) (retainers ? demo.Retainers : demo.Subs).Preview();
        return demo;
    }
}
