using System.Text.Json;
using FleetPresets;
using Roxyz0501.Dalamud.CommonUi;

internal static class LocaleTests
{
    public static int Run()
    {
        int checks = 0;
        void Check(bool ok, string description)
        {
            if (!ok) throw new InvalidOperationException("Localization: " + description);
            checks++;
        }

        Check(Loc.Codes.SequenceEqual(StandardPluginTabs.Languages.Select(l => l.Code)), "language order");
        using var raw = typeof(Loc).Assembly.GetManifestResourceStream("FleetPresets.Locales.json")!;
        using var json = JsonDocument.Parse(raw);
        Check(json.RootElement.EnumerateObject().Count() == Loc.Messages.Count, "duplicate keys");
        const string required = """
            Settings Language LanguageHelp Support SupportHeading SupportBody Recipient SupportButton
            ConfigSaveStopped ConfigRecovered ConfigDamaged ConfigSaveFailed ConfigUnsupported ConfigLoadFailed
            Clear Retry Refresh Search All Busy Multi Missing DrawError NoRoster Command ArPurpose Current
            Subs Retainers Example Keep On Off Slot Activity Behavior UnlockMode Finalize Redeploy Level Unlock Route
            WhileLevel SpamOne Several Planner Gil Withdraw Deposit Percent Reset CopyAll Character Target
            Before After Preview Apply Back ShowUnchanged NoChanges ReviewHint OrderHint RetHint Success
            Partial Stale Unavailable NoPlan SelectHint Changed Skipped Undo UndoReview IdleHint Selected AllVisible
            VoyagePlans UsePlan UnlockPlan ChoosePlan Linked PlanError PlanRemoved EmptyPlans Revised
            NextRoute ToSlot EverySlot RouteHelp InvalidRoute NewRoutes NewPlan RouteFailed NoMaps ForcedUnlock
            """;
        foreach (var key in required.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            Check(Loc.Messages.ContainsKey(key), key);
        foreach (var (key, row) in Loc.Messages)
        {
            Check(row.Length == 7, key);
            for (int i = 0; i < row.Length; i++)
            {
                var text = row[i];
                Check(!string.IsNullOrWhiteSpace(text) && !text.Contains('�') && !text.Contains("##") &&
                    !text.Contains('{') && !text.Contains('}'), key + " " + i);
                Check(Loc.Get(Loc.Codes[i], key) == text, "switch " + key);
            }
            Check(Loc.Get("xx", key) == row[1], "fallback " + key);
        }
        Check(Loc.Get("ja", "UnknownKey") == "UnknownKey", "diagnostic key");
        Console.WriteLine($"Localization: {checks} checks, {Loc.Messages.Count} keys.");
        return checks;
    }
}
