using System.Text;
using FleetPresets;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

internal static class BatchTests
{
    private static int checks;
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException("Batch test failed: " + message);
        checks++;
    }

    private enum RouteProvider { Unavailable, Accept, Reject, Ignore }

    // The provider owns these objects. Only detached copies cross the simulated call gates.
    private sealed class Client : IClient
    {
        public readonly List<ulong> Ids = [];
        public readonly JArray Rows = [];
        public readonly JObject Details = new();
        public readonly JArray Routes = [], Unlocks = [], Ventures = [];
        public readonly List<PlanKind> PlanReads = [];
        public readonly List<SavedPlan[]> Additions = [];
        public RouteProvider RouteSupport;
        public string Reason = "";
        public int Guards, Registrations, OfflineCalls, DetailCalls, ShipWrites, RetainerWrites;
        public int BytesRead, BytesWritten;
        public int Writes => ShipWrites + RetainerWrites + Additions.Count;
        public int Reads => Registrations + OfflineCalls + DetailCalls + PlanReads.Count;
        public Func<int, bool>? AcceptWrite;
        public Action<int>? AfterWrite;
        public int FailOfflineAt;

        public Client(int count = 2)
        {
            for (int i = 1; i <= count; i++)
            {
                Ids.Add((ulong)i);
                var row = JObject.Parse("""
                    {
                      "Name":"Captain", "World":"World", "EnabledSubs":["Zulu","Beta"],
                      "OfflineAirshipData":[], "AdditionalAirshipData":{},
                      "UnlockedGatheringItems":[101], "ClassJobLevelArray":[5,9],
                      "OfflineSubmarineData":[{"Name":"Zulu"},{"Name":"Alpha"},{"Name":"Beta"},{"Name":"Gamma"}],
                      "AdditionalSubmarineData":{}, "RetainerData":[],
                      "FutureValue":{"Item":"Original"}
                    }
                    """);
                row["Name"] = "Captain" + i;
                row["CID"] = (ulong)i;
                row["FCID"] = (ulong)i + 100;
                foreach (var sub in row["OfflineSubmarineData"]!)
                {
                    row["AdditionalSubmarineData"]![(string)sub["Name"]!] = JObject.Parse("""
                        {"VesselBehavior":1,"UnlockMode":1,"SelectedUnlockPlan":"custom",
                         "SelectedPointPlan":"route","Extra":[1,2,3]}
                        """);
                }
                int slot = 0;
                foreach (var name in new[] { "Zed", "Ann", "Bob" })
                {
                    ((JArray)row["RetainerData"]!).Add(new JObject
                    {
                        ["Name"] = name, ["RetainerID"] = (ulong)(100 * i + ++slot)
                    });
                    Details[Key((ulong)i, name)] = JObject.Parse("""
                        {"EnablePlanner":false,"VenturePlanIndex":2,"WithdrawGil":false,"Deposit":true,
                         "WithdrawGilPercent":75,"VenturePlan":{"List":[{"ID":4,"Num":5}]},"Other":true}
                        """);
                }
                Rows.Add(row);
            }
        }

        private static string Key(ulong cid, string name) => $"#{cid:X16} {name}";
        public JObject Detail(ulong cid, string name) => (JObject)Details[Key(cid, name)]!;
        public JObject Row(int index = 0) => (JObject)Rows[index]!;
        public JObject Sub(string name = "Zulu", int index = 0) => (JObject)Row(index)["AdditionalSubmarineData"]![name]!;
        private static int Bytes(JToken data) => Encoding.UTF8.GetByteCount(data.ToString(Formatting.None));

        public List<ulong> Registered()
        {
            Registrations++;
            BytesRead += Bytes(new JArray(Ids));
            return [.. Ids];
        }

        public JArray Offline()
        {
            if (++OfflineCalls == FailOfflineAt) throw new IOException("Synthetic read failure");
            BytesRead += Bytes(Rows);
            return (JArray)Rows.DeepClone();
        }

        public JObject Additional()
        {
            DetailCalls++;
            BytesRead += Bytes(Details);
            return (JObject)Details.DeepClone();
        }

        public JArray Plans(PlanKind kind)
        {
            PlanReads.Add(kind);
            var data = kind switch
            {
                PlanKind.Route => Routes,
                PlanKind.Unlock => Unlocks,
                PlanKind.Venture => Ventures,
                _ => throw new InvalidOperationException()
            };
            BytesRead += Bytes(data);
            return (JArray)data.DeepClone();
        }

        public string Blocker(Kind kind) { Guards++; return Reason; }

        public bool AddRoutes(SavedPlan[] plans)
        {
            if (RouteSupport == RouteProvider.Unavailable) return false;
            Additions.Add([.. plans]);
            var payload = new JArray(plans.Select(p => JObject.Parse(p.Json)));
            BytesWritten += Bytes(payload);
            if (RouteSupport == RouteProvider.Reject) return false;
            if (RouteSupport == RouteProvider.Accept)
                foreach (var plan in payload) Routes.Add(plan.DeepClone());
            return true;
        }

        public void WriteCharacter(JObject data)
        {
            ShipWrites++;
            BytesWritten += Bytes(data);
            if (AcceptWrite?.Invoke(Writes) == false) return;
            Rows.Single(row => (ulong)row["CID"]! == (ulong)data["CID"]!).Replace(data.DeepClone());
            AfterWrite?.Invoke(Writes);
        }

        public void WriteRetainer(ulong cid, string name, JObject data)
        {
            RetainerWrites++;
            BytesWritten += Bytes(data);
            if (AcceptWrite?.Invoke(Writes) == false) return;
            Details[Key(cid, name)] = data.DeepClone();
            AfterWrite?.Invoke(Writes);
        }

        public void ResetCounts()
        {
            Guards = Registrations = OfflineCalls = DetailCalls = ShipWrites = RetainerWrites = 0;
            PlanReads.Clear();
            Additions.Clear();
            BytesRead = BytesWritten = 0;
        }

        public void Report(string operation) =>
            Console.WriteLine($"{operation}: guards {Guards}, reads {Registrations}+{OfflineCalls}+{DetailCalls}+{PlanReads.Count} " +
                $"({BytesRead} B), writes {ShipWrites}+{RetainerWrites}+{Additions.Count} ({BytesWritten} B)");
    }

    private static Change[] Preview(Entry[] entries, Kind kind, Rule[] rules) =>
        Rule.Preview(entries, kind, entries.Select(e => e.Target.Owner).ToHashSet(), rules);

    private static Change[] Ships(Client client) => Preview(Snapshot.Read(client, Kind.Subs).Entries(),
        Kind.Subs, Rule.Example()).Where(c => c.Editable).ToArray();

    private static void ExampleAndUndo()
    {
        var client = new Client();
        var entries = Snapshot.Read(client).Entries();
        Check(entries.Length == 14 && entries.All(e => e.Current != null), "two full rosters");
        Check(client is { Registrations: 1, OfflineCalls: 1, DetailCalls: 1, Writes: 0 }, "bulk initial read");
        client.Report("Two characters, four subs and three retainers each");
        client.ResetCounts();
        var oneOwner = Rule.Preview(entries, Kind.Subs, new HashSet<Owner> { new(2, "Captain2@World") }, Rule.Example());
        Check(oneOwner.Length == 4 && oneOwner.All(c => c.Target.Owner.Cid == 2), "owner selection");
        Check(oneOwner.Select(c => c.Target.Name).SequenceEqual(["Zulu", "Alpha", "Beta", "Gamma"]), "provider order");
        Check(oneOwner.Select(c => ((Ship)c.Before!).Active).SequenceEqual([true, false, true, false]), "disabled slots counted");
        var changes = Preview(entries, Kind.Subs, Rule.Example());
        Check(changes.Length == 8 && changes.All(c => c.Editable), "all owners selected");
        foreach (var change in changes)
        {
            var old = (Ship)change.Before!;
            Check(old.Behavior == Behavior.Redeploy && old.Mode == Mode.SpamOne, "previous ship values");
            var expected = change.Target.Slot == 1 ? old with { Behavior = Behavior.Unlock, Mode = Mode.Several }
                : old with { Behavior = Behavior.Level };
            Check(change.After == expected, "example priorities preserve unrelated choices");
        }

        for (int i = 0; i < 100; i++)
        {
            Check(Preview(entries, Kind.Subs, Rule.Example()).Length == 8, "repeat ship preview");
            Check(Preview(entries, Kind.Retainers, [new(Planner: true)]).Length == 2, "repeat retainer preview");
        }
        Check(client is { Guards: 0, Reads: 0, Writes: 0 }, "cached previews have no IPC");
        client.Report("100 cached previews on both tabs");
        client.Row()["FutureValue"]!["Item"] = "Updated after preview";
        client.Sub()["Extra"] = new JArray(8, 9);
        var before = client.Rows.DeepClone();
        var result = Batch.Apply(client, changes);
        Check(result.Status == "Success" && result.Verified.SequenceEqual(changes), "verified changes");
        Check(client is { Guards: 1, Registrations: 2, OfflineCalls: 2, DetailCalls: 0, ShipWrites: 2, RetainerWrites: 0 },
            "one write per affected ship owner and a scoped readback");
        client.Report("Eight ship changes");
        Check((string?)client.Row()["FutureValue"]!["Item"] == "Updated after preview" &&
            JToken.DeepEquals(client.Sub()["Extra"], new JArray(8, 9)), "fresh unrelated fields survive whole-record writes");
        Check(result.Latest?.Length == 8 && Preview(result.Latest, Kind.Subs, Rule.Example()).All(c => !c.Editable),
            "readback no-ops");
        client.ResetCounts();
        var empty = Batch.Apply(client, []);
        Check(empty.Status == "NoChanges" && client is { Guards: 0, Reads: 0, Writes: 0 }, "empty selection no calls");
        var undo = Batch.Apply(client, result.Verified.Select(c => c.Reverse()).ToArray());
        Check(undo.Status == "Success" && JToken.DeepEquals(client.Rows, before), "undo restores original data");
        Check(client.ShipWrites == 2, "undo groups per owner");

        var active = Preview(entries, Kind.Subs, [new(Active: false), new(Active: true), Rule.Keep]);
        Check(active.Length == 4 && active.All(c => c.Editable), "keep and out-of-scope slots omitted");
        Check(Batch.Apply(client, active.Take(2).ToArray()).Verified.Length == 2, "review can deselect rows");
        Check(JToken.DeepEquals(client.Row()["EnabledSubs"], new JArray("Beta", "Alpha")) &&
            JToken.DeepEquals(client.Row(1), before[1]), "only checked activation states changed");
        Check(client.ShipWrites == 3, "two edits coalesced into one write");
    }

    private static void Exclusions()
    {
        var client = new Client(6);
        client.Ids.Remove(2); // The bulk provider can expose characters absent from the registered set.
        client.Ids.AddRange([0, 3]);
        client.Rows.Add(client.Row(3).DeepClone());
        client.Row(4)["Name"] = "unkNown";
        client.Row(5)["World"] = " ";
        var available = Snapshot.Read(client).Entries();
        Check(available.Length == 7 && available.All(e => e.Target.Owner.Cid == 1),
            "blacklisted, duplicate registration, duplicate offline row and bad names excluded");
        client.Ids.Clear();
        client.Ids.Add(0);
        client.ResetCounts();
        Check(Snapshot.Read(client).Entries().Length == 0 && client.Reads == 1, "no eligible IDs skips bulk reads");

        var sparse = new Client(1);
        var list = (JArray)sparse.Row()["OfflineSubmarineData"]!;
        list[0] = JValue.CreateNull();
        sparse.Row()["AdditionalSubmarineData"]!["Alpha"] = JValue.CreateNull();
        list.RemoveAt(3);
        var changes = Preview(Snapshot.Read(sparse).Entries(), Kind.Subs, Rule.Example());
        Check(changes.Length == 3 && changes.Take(2).All(c => c.Issue == "Unavailable" && !c.Editable),
            "null slot, missing settings and absent fourth slot");
        Check(changes[2].Target.Slot == 3 && changes[2].Target.Name == "Beta" &&
            changes[2].After is Ship { Behavior: Behavior.Level }, "holes do not change slot numbers");
        Check(Batch.Apply(sparse, changes).Status == "Stale" && sparse.Writes == 0,
            "ineligible rows not submitted");
        Check(Batch.Apply(sparse, [changes[2]]).Status == "Success" && sparse.ShipWrites == 1, "valid row still editable");

        var duplicates = new Client(1);
        var row = duplicates.Row();
        row["OfflineSubmarineData"]![1]!["Name"] = "zulu";
        row["RetainerData"]![0]!["Name"] = "ANN";
        ((JArray)row["OfflineSubmarineData"]!).Add(new JObject { ["Name"] = "Extra" });
        for (int i = 4; i <= 11; i++)
            ((JArray)row["RetainerData"]!).Add(new JObject { ["Name"] = "Extra" + i, ["RetainerID"] = 100 + i });
        var limited = Snapshot.Read(duplicates).Entries();
        Check(limited.Count(e => e.Target.Kind == Kind.Subs) == 4 &&
            limited.Count(e => e.Target.Kind == Kind.Retainers) == 10, "four ships and ten retainers maximum");
        Check(limited.Where(e => e.Target.Slot <= 2).All(e => e.Current == null), "duplicate names case-insensitive");
        Check(limited.Where(e => e.Target.Slot == 3).All(e => e.Current != null), "unambiguous slots still visible");

        foreach (string field in new[] { "FCID", "EnabledSubs", "OfflineAirshipData", "AdditionalAirshipData",
                     "RetainerData", "UnlockedGatheringItems", "ClassJobLevelArray", "AdditionalSubmarineData" })
        {
            var incomplete = new Client(1);
            incomplete.Row().Remove(field);
            Check(Ships(incomplete).Length == 0, "incomplete whole-character record: " + field);
        }
        var unsupported = new Client(1);
        unsupported.Sub()["VesselBehavior"] = 5;
        unsupported.Sub("Alpha")["UnlockMode"] = -1;
        unsupported.Sub("Beta")["UnlockMode"] = "1";
        unsupported.Detail(1, "Zed")["WithdrawGilPercent"] = 0;
        unsupported.Detail(1, "Ann")["WithdrawGilPercent"] = 101;
        unsupported.Detail(1, "Bob").Remove("VenturePlan");
        var entries = Snapshot.Read(unsupported).Entries();
        Check(entries.Single(e => e.Current != null).Target.Name == "Gamma", "unsupported shapes and ranges excluded");
    }

    private static void Retainers()
    {
        var client = new Client();
        client.Detail(1, "Ann")["EnablePlanner"] = true;
        client.Detail(2, "Ann")["EnablePlanner"] = true;
        client.Detail(1, "Bob")["VenturePlan"]!["List"] = new JArray();
        client.Detail(2, "Bob")["VenturePlan"]!["List"]![0]!["Num"] = 0;
        var entries = Snapshot.Read(client, Kind.Retainers).Entries();
        Check(entries.Length == 6 && entries.All(e => e.Target.Kind == Kind.Retainers), "retainer-only scope");
        Rule[] rules = [new(Planner: true, Gil: Transfer.Withdraw, Percent: 1),
            new(Planner: true, Gil: Transfer.Deposit, Percent: 100), new(Planner: true, Gil: Transfer.Withdraw)];
        var proposals = Preview(entries, Kind.Retainers, rules);
        Check(proposals.Count(c => c is { Issue: "NoPlan", Editable: false } && c.After == c.Before) == 2,
            "invalid or empty plans block the entire requested row");
        var changes = proposals.Where(c => c.Editable).ToArray();
        Check(changes.Length == 4 && changes.All(c => c.Target.Slot == 1 ?
            c.After is Retainer { Planner: true, Position: 0, Gil: true, Deposit: false, Percent: 1 } :
            c.After is Retainer { Planner: true, Position: 2, Gil: true, Deposit: true, Percent: 100 }),
            "planner transition resets position once, existing plans keep progress");
        Check(new Rule(Gil: Transfer.Withdraw).Propose(entries[2]).Editable, "independent gil change without plan");
        foreach (int percent in new[] { 0, 101 })
        {
            bool rejected = false;
            try { new Rule(Percent: percent).Propose(entries[0]); }
            catch (ArgumentOutOfRangeException) { rejected = true; }
            Check(rejected, "percentage bound");
        }

        client.Detail(2, "Zed")["Other"] = false;
        var before = client.Details.DeepClone();
        client.ResetCounts();
        var result = Batch.Apply(client, changes);
        Check(result.Status == "Success" && result.Verified.Length == 4 && result.Latest?.Length == 6, "retainer write verified");
        Check(client is { Registrations: 2, OfflineCalls: 2, DetailCalls: 2, Guards: 1, RetainerWrites: 4, ShipWrites: 0 },
            "one write per changed retainer, two bulk passes");
        client.Report("Four retainer changes");
        Check((bool?)client.Detail(2, "Zed")["Other"] == false &&
            JToken.DeepEquals(client.Detail(1, "Bob"), before["#0000000000000001 Bob"]), "unrelated and skipped settings retained");
        var disable = new Rule(Planner: false, Gil: Transfer.Off).Propose(result.Latest!.First(e => e.Target.Name == "Ann"));
        Check(disable.After is Retainer { Planner: false, Gil: false, Deposit: true, Position: 2, Percent: 100 },
            "disabling retains inactive preferences");
        Check(Batch.Apply(client, result.Verified.Select(c => c.Reverse()).ToArray()).Status == "Success" &&
            JToken.DeepEquals(client.Details, before), "retainer undo restores progress and gil settings");
        client.Detail(2, "Ann")["VenturePlan"]!["List"]![0]!["ID"] = 9;
        client.ResetCounts();
        Check(Batch.Apply(client, changes).Status == "Stale" && client.Writes == 0, "changed plan signature invalidates preview");
        client.Detail(2, "Ann")["VenturePlan"]!["List"]![0]!["ID"] = 4;
        client.Row(1)["RetainerData"]![1]!["RetainerID"] = 99;
        Check(Batch.Apply(client, changes).Status == "Stale" && client.Writes == 0, "retainer identity change invalidates preview");
    }

    private static void StaleAndFailures()
    {
        var client = new Client();
        var changes = Ships(client);
        var retainer = Preview(Snapshot.Read(client).Entries(), Kind.Retainers, [new(Gil: Transfer.Withdraw)])[0];
        client.ResetCounts();
        Check(Batch.Apply(client, [changes[0], changes[0]]).Status == "Stale", "duplicate targets rejected");
        Check(Batch.Apply(client, [changes[0], retainer]).Status == "Stale", "mixed scopes rejected");
        Check(Batch.Apply(client, [changes[0] with { After = changes[0].Before }]).Status == "Stale",
            "unchanged submission rejected");
        Check(client is { Reads: 0, Writes: 0, Guards: 0 }, "invalid batches fail before provider calls");
        foreach (var reason in new[] { "Busy", "Multi", "Missing" })
        {
            client.Reason = reason;
            Check(Batch.Apply(client, changes).Status == reason && client is { Reads: 0, Writes: 0 },
                "provider blocker: " + reason);
        }

        Action<Client>[] mutations =
        [
            c => c.Ids.Remove(2),
            c => c.Row(1)["World"] = "Moved",
            c => c.Row(1)["FCID"] = 99,
            c => c.Row(1)["OfflineSubmarineData"]![2]!["Name"] = "Another",
            c => c.Row(1)["EnabledSubs"] = new JArray(),
            c => c.Sub("Zulu", 1)["SelectedUnlockPlan"] = "other",
            c => c.Sub("Gamma", 1)["VesselBehavior"] = 0,
        ];
        foreach (var mutate in mutations)
        {
            var stale = new Client();
            mutate(stale);
            var refusal = Batch.Apply(stale, changes);
            Check(refusal.Status == "Stale" && refusal.Verified.Length == 0 && stale is { Writes: 0, OfflineCalls: 1 },
                "stale target prevents writes even to earlier unaffected owners");
        }

        var silent = new Client { AcceptWrite = n => n == 1 };
        var accepted = Batch.Apply(silent, changes);
        Check(accepted.Status == "Partial" && accepted.Verified.SequenceEqual(changes.Take(4)) &&
            silent is { ShipWrites: 2, OfflineCalls: 2 }, "silent refusal confirmed by one readback");
        var undo = accepted.Verified.Select(c => c.Reverse()).ToArray();
        silent.AcceptWrite = null;
        silent.Sub()["UnlockMode"] = 0;
        Check(Batch.Apply(silent, undo).Status == "Stale" && silent.ShipWrites == 2,
            "undo cannot overwrite newer changes");
        var disagree = new Client();
        disagree.AfterWrite = n => { if (n == 2) disagree.Sub("Beta", 1)["VesselBehavior"] = 4; };
        var partial = Batch.Apply(disagree, changes);
        Check(partial.Status == "Partial" && partial.Verified.Length == 7 && !partial.Verified.Contains(changes[6]),
            "only matching slots verified after disagreement within a character");
        var crash = new Client { AfterWrite = _ => throw new IOException() };
        var uncertain = Batch.Apply(crash, changes);
        Check(uncertain.Status == "Partial" && uncertain.Verified.Length == 4 && crash is { Writes: 1, OfflineCalls: 2 },
            "post-commit transport failure stops batch without blind retry");
        var refused = new Client { AcceptWrite = _ => throw new IOException() };
        Check(Batch.Apply(refused, changes) is { Status: "Partial", Verified.Length: 0 } &&
            refused is { Writes: 1, OfflineCalls: 2 }, "pre-commit failure stops batch");
        var unavailable = new Client { FailOfflineAt = 1 };
        Check(Batch.Apply(unavailable, changes).Status == "Missing" && unavailable.Writes == 0, "initial read failure");
        var noReadback = new Client { FailOfflineAt = 2 };
        Check(Batch.Apply(noReadback, changes) is { Status: "Partial", Verified.Length: 0, Latest: null } &&
            noReadback is { Writes: 2, OfflineCalls: 2 }, "unverifiable outcome cannot be undone or retried automatically");
    }

    private static JObject Route(string name, params uint[] points) => new()
    {
        ["GUID"] = Guid.NewGuid().ToString(), ["Name"] = name, ["Points"] = new JArray(points)
    };

    private static JObject Unlock(string name) => new()
    {
        ["GUID"] = Guid.NewGuid().ToString(), ["Name"] = name, ["ExcludedRoutes"] = new JArray(2u, 5u),
        ["UnlockSubs"] = true, ["EnforceDSSSinglePoint"] = false, ["EnforcePlan"] = true
    };

    private static JObject Venture(string name, uint ventureId) => new()
    {
        ["Name"] = name,
        ["List"] = new JArray(new JObject { ["ID"] = ventureId, ["Num"] = 3 }),
        ["PlanCompleteBehavior"] = 2
    };

    private static Client PlanClient()
    {
        var client = new Client();
        client.Routes.Add(Route("East", 1, 2, 3, 4, 5));
        client.Routes.Add(Route("West", 9));
        client.Unlocks.Add(Unlock("Explore"));
        client.Ventures.Add(Venture("Gather", 4));
        client.Ventures.Add(Venture("Fish", 5));
        // Existing plan references can point to a plan outside the currently loaded catalogs.
        foreach (JObject row in client.Rows)
        {
            foreach (var item in ((JObject)row["AdditionalSubmarineData"]!).Properties().Select(p => p.Value))
            {
                item["SelectedUnlockPlan"] = Guid.NewGuid().ToString();
                item["SelectedPointPlan"] = Guid.NewGuid().ToString();
            }
        }
        return client;
    }

    private static Editor LoadPlans(Client client)
    {
        var editor = new Editor();
        editor.Tick(client);
        Check(editor.Subs.Ready && editor.Retainers.Ready, "initial manual load");
        foreach (var draft in new[] { editor.Subs, editor.Retainers })
            draft.Selected.UnionWith(draft.Owners);
        return editor;
    }

    private static void VoyagePlans()
    {
        var client = PlanClient();
        var editor = LoadPlans(client);
        Check(client is { Reads: 6, Writes: 0, Guards: 0 } && client.PlanReads.Distinct().Count() == 3 &&
            editor.Subs.Plans.Length == 3 && editor.Retainers.Plans.Length == 2, "three catalogs read once");
        client.Report("Initial load with five saved plans");
        var draft = editor.Subs;
        var explore = draft.Plans.Single(p => p.Name == "Explore");
        var east = draft.Plans.Single(p => p.Name == "East");
        var west = draft.Plans.Single(p => p.Name == "West");
        draft.Rules = [new(Plan: explore), new(Plan: east), new(Plan: west), new(Plan: east)];
        client.ResetCounts();
        for (int i = 0; i < 100; i++)
        {
            editor.Tick(client);
            draft.Preview();
            editor.Retainers.Preview();
        }
        Check(client is { Reads: 0, Writes: 0, Guards: 0 }, "repeated ticks and saved plan previews use cached catalogs");
        Check(draft.Included.Count == 8, "all voyage proposals eligible");
        foreach (var change in draft.Review!)
        {
            var old = (Ship)change.Before!;
            var expected = change.Target.Slot switch
            {
                1 => old with { Behavior = Behavior.Unlock, UnlockPlan = (string)client.Unlocks[0]["GUID"]! },
                3 => old with { Behavior = Behavior.Route, PointPlan = (string)client.Routes[1]["GUID"]! },
                _ => old with { Behavior = Behavior.Route, PointPlan = (string)client.Routes[0]["GUID"]! }
            };
            Check(change.After == expected, "correct plan by slot, preserving activation, unlock mode and other references");
        }
        draft.Included.RemoveWhere(t => t.Owner.Cid == 2 && t.Slot == 4);
        var before = client.Rows.DeepClone();
        var routes = client.Routes.DeepClone();
        var unlocks = client.Unlocks.DeepClone();
        draft.Submit(client);
        Check(draft is { Status: "Success", Applied: 7, Attempted: 7, Undo.Length: 7 }, "seven plan assignments confirmed");
        Check(client is { ShipWrites: 2, RetainerWrites: 0, Reads: 6 } &&
            client.PlanReads.ToHashSet().SetEquals([PlanKind.Unlock, PlanKind.Route]),
            "revalidate only the two selected catalogs once");
        client.Report("Seven ship plan assignments");
        Check(JToken.DeepEquals(client.Sub("Gamma", 1), before[1]!["AdditionalSubmarineData"]!["Gamma"]),
            "unchecked duplicate slot not changed");
        Check(JToken.DeepEquals(routes, client.Routes) && JToken.DeepEquals(unlocks, client.Unlocks), "ship catalogs untouched");
        Check(draft.Plans.Length == 3 && draft.Rules.All(r => r == Rule.Keep), "plans available without rearming after apply");
        client.ResetCounts();
        draft.Preview(undo: true);
        draft.Submit(client);
        Check(draft is { Status: "Success", Applied: 7, Undo.Length: 0 } && JToken.DeepEquals(before, client.Rows),
            "undo voyage plans restores references, behavior and activation");
        Check(client.PlanReads.Count == 0 && client.ShipWrites == 2, "undo from old values requires no catalog fetch");
    }

    private static void VenturePlans()
    {
        var client = PlanClient();
        var gather = client.Ventures[0];
        var fish = client.Ventures[1];
        gather["Future"] = new JObject { ["Nested"] = "keep" };
        client.Detail(1, "Ann")["EnablePlanner"] = true;
        client.Detail(1, "Zed")["VenturePlan"]!["List"] = new JArray();
        client.Detail(1, "Bob")["LinkedVenturePlan"] = "Do not replace";
        client.Detail(2, "Ann")["VenturePlan"] = fish.DeepClone();
        client.Detail(2, "Bob")["EnablePlanner"] = true;
        client.Detail(2, "Bob")["VenturePlan"] = gather.DeepClone();
        var draft = LoadPlans(client).Retainers;
        var first = draft.Plans.Single(p => p.Name == "Gather");
        var second = draft.Plans.Single(p => p.Name == "Fish");
        Check(first.Id == "" && second.Id == "" && first.Json != second.Json,
            "venture catalogs identify plans by content when IPC omits plan and task GUIDs");
        draft.Rules[0] = new(Plan: first, Planner: true);
        draft.Rules[1] = new(Plan: second, Planner: false);
        draft.Rules[2] = new(Plan: first, Planner: true);
        draft.Preview();
        var changes = draft.Review!;
        Check(changes.Length == 6 && draft.Included.Count == 3, "three venture edits, two identical and one linked");
        Check(!changes[2].Editable && changes[2].Issue.Length > 0, "linked venture excluded");
        Check(changes[0].After is Retainer { Planner: true, Position: 0, HasPlan: true }, "first venture on empty plan");
        Check(changes[1].After is Retainer { Planner: false, Position: 0 }, "switch plan with planner off");
        Check(!changes[4].Editable && !changes[5].Editable &&
            changes[4].After is Retainer { Position: 2 } && changes[5].After is Retainer { Position: 2 },
            "same plan leaves progress untouched");
        var ann = draft.Data.Single(e => e.Target.Owner.Cid == 2 && e.Target.Name == "Ann");
        Check(new Rule(Plan: second, Planner: true).Propose(ann).After is Retainer { Position: 0 },
            "enable existing plan restarts it");
        var bob = draft.Data.Single(e => e.Target.Owner.Cid == 2 && e.Target.Name == "Bob");
        Check(new Rule(Plan: second).Propose(bob).After is Retainer { Planner: true, Position: 0 },
            "switching plan can preserve enabled state");

        client.ResetCounts();
        client.Detail(1, "Zed")["Other"] = false;
        var before = client.Details.DeepClone();
        var source = client.Ventures.DeepClone();
        draft.Submit(client);
        Check(draft is { Status: "Success", Applied: 3, Attempted: 3, Undo.Length: 3 },
            "retainer plan writes verified per row");
        Check(client is { RetainerWrites: 3, ShipWrites: 0, Reads: 7 } &&
            client.PlanReads.SequenceEqual([PlanKind.Venture]), "single selected venture catalog validated");
        client.Report("Three retainer plan assignments");
        Check(JToken.DeepEquals(client.Detail(1, "Zed")["VenturePlan"], gather) &&
            JToken.DeepEquals(client.Detail(2, "Zed")["VenturePlan"], gather) &&
            JToken.DeepEquals(client.Detail(1, "Ann")["VenturePlan"], fish),
            "whole plan including task IDs and extension fields assigned by slot");
        Check((bool?)client.Detail(1, "Zed")["Other"] == false &&
            (int?)client.Detail(1, "Zed")["WithdrawGilPercent"] == 75 &&
            JToken.DeepEquals(before["#0000000000000001 Bob"], client.Detail(1, "Bob")),
            "fresh settings and linked entry unaffected");
        Check(JToken.DeepEquals(source, client.Ventures), "saved venture plan originals untouched");
        client.ResetCounts();
        draft.Preview(undo: true);
        draft.Submit(client);
        Check(draft.Status == "Success" && JToken.DeepEquals(before, client.Details) && client.PlanReads.Count == 0,
            "undo restores empty plans, active plans and indices without reading catalogs");
    }

    private static void StalePlans()
    {
        foreach (var kind in new[] { PlanKind.Route, PlanKind.Unlock, PlanKind.Venture })
        foreach (var delete in new[] { false, true })
        {
            var client = PlanClient();
            var editor = LoadPlans(client);
            var draft = kind == PlanKind.Venture ? editor.Retainers : editor.Subs;
            var items = kind switch
            {
                PlanKind.Route => client.Routes,
                PlanKind.Unlock => client.Unlocks,
                _ => client.Ventures
            };
            draft.Rules[0] = new(Plan: draft.Plans.Single(p => p.Name == (string)items[0]["Name"]!));
            draft.Preview();
            Check(draft.Included.Count == 2, "eligible before saved plan edit");
            if (delete) items.RemoveAt(0);
            else if (kind == PlanKind.Route) items[0]["Points"]![0] = 7;
            else if (kind == PlanKind.Unlock) items[0]["UnlockSubs"] = false;
            else items[0]["List"]![0]!["Num"] = 6;
            client.ResetCounts();
            draft.Submit(client);
            Check(draft.Status == "Stale" && client.Writes == 0 && client.PlanReads.SequenceEqual([kind]),
                "changed or deleted catalog item blocks all writes");
        }
        var linked = PlanClient();
        var retainers = LoadPlans(linked).Retainers;
        retainers.Rules[0] = new(Plan: retainers.Plans[0]);
        retainers.Preview();
        linked.Detail(2, "Zed")["LinkedVenturePlan"] = "New link";
        retainers.Submit(linked);
        Check(retainers.Status == "Stale" && linked.Writes == 0, "new venture link invalidates proposal");
    }


    private static void ParsePlans()
    {
        var routes = SavedPlan.Parse(PlanKind.Route, new JArray(Route("Same", 1), Route("Same", 2)));
        Check(routes.Length == 2 && routes[0].Id != routes[1].Id, "duplicate names preserve distinct voyage references");
        var route = Route("One", 3);
        var duplicate = Route("Two", 5);
        duplicate["GUID"] = route["GUID"];
        Check(SavedPlan.Parse(PlanKind.Route, new JArray(route, duplicate)).Length == 0,
            "duplicate route IDs are ambiguous");
        var unlock = Unlock("North");
        Check(SavedPlan.Parse(PlanKind.Unlock, new JArray(unlock, unlock.DeepClone())).Length == 0,
            "duplicate unlock IDs are ambiguous");
        var venture = Venture("Repeated", 4);
        var other = Venture("Other", 5);
        venture["GUID"] = Guid.NewGuid().ToString();
        venture["List"]![0]!["GUID"] = Guid.NewGuid().ToString();
        other["GUID"] = venture["GUID"];
        other["List"]![0]!["GUID"] = Guid.NewGuid().ToString();
        var sameName = other.DeepClone();
        sameName["Name"] = "Repeated";
        var parsed = SavedPlan.Parse(PlanKind.Venture, new JArray(venture, other, sameName, venture.DeepClone()));
        Check(parsed.Length == 3 && parsed.Select(p => p.Id).Distinct().Count() == 1 &&
            parsed.Select(p => p.Json).Distinct().Count() == 3, "distinct venture copies can share IDs or names");
        Check(SavedPlan.Caption("  A##B\nC ") == "A＃＃B C", "user names do not create ImGui IDs or additional lines");

        foreach (var kind in new[] { PlanKind.Unlock, PlanKind.Venture, PlanKind.Route })
        {
            var candidate = kind switch
            {
                PlanKind.Unlock => Unlock("Test"),
                PlanKind.Venture => Venture("Test", 1),
                _ => Route("Test", 1)
            };
            if (kind != PlanKind.Venture)
            {
                foreach (string id in new[] { "", "not-a-guid", Guid.Empty.ToString() })
                {
                    candidate["GUID"] = id;
                    Check(SavedPlan.Parse(kind, new JArray(candidate)).Length == 0, "exclude malformed catalog IDs");
                }
                candidate["GUID"] = Guid.NewGuid().ToString();
            }
            candidate["Delete"] = true;
            Check(SavedPlan.Parse(kind, new JArray(candidate)).Length == 0, "exclude plans marked for deletion");
        }
        foreach (var points in new[] { new JArray(), new JArray(0), new JArray(-1), new JArray("1"),
                     new JArray(1, 1), new JArray(1, 2, 3, 4, 5, 6) })
        {
            var bad = Route("Bad", 1);
            bad["Points"] = points;
            Check(SavedPlan.Parse(PlanKind.Route, new JArray(bad)).Length == 0, "malformed route excluded");
        }
        foreach (string key in new[] { "ExcludedRoutes", "UnlockSubs", "EnforceDSSSinglePoint", "EnforcePlan" })
        {
            var bad = Unlock("Bad");
            bad[key] = "unavailable";
            Check(SavedPlan.Parse(PlanKind.Unlock, new JArray(bad)).Length == 0, "malformed unlock excluded");
        }
        foreach (int behavior in new[] { -1, 0, 1, 2, 3, 4 })
        {
            var item = Venture("Test", 7);
            item["PlanCompleteBehavior"] = behavior;
            Check(SavedPlan.Parse(PlanKind.Venture, new JArray(item)).Length == (behavior is >= 0 and <= 3 ? 1 : 0),
                "venture completion behavior range");
        }
        foreach (var key in new[] { "ID", "Num" })
        foreach (var value in new JToken[] { 0, -1, "1", JValue.CreateNull() })
        {
            var item = Venture("Bad", 7);
            item["List"]![0]![key] = value;
            Check(SavedPlan.Parse(PlanKind.Venture, new JArray(item)).Length == 0, "invalid venture step excluded");
        }

        var empty = new Client(0);
        LoadPlans(empty);
        Check(empty.PlanReads.Count == 0, "skip catalogs without eligible owners");
        var test = PlanClient();
        var editor = LoadPlans(test);
        Check(!new Rule(Plan: editor.Retainers.Plans[0]).Propose(editor.Subs.Data[0]).Editable &&
            !new Rule(Plan: editor.Subs.Plans[0]).Propose(editor.Retainers.Data[0]).Editable &&
            !new Rule(Behavior: Behavior.Route).Propose(editor.Subs.Data[0]).Editable,
            "incompatible and missing route choices excluded");
        editor.Subs.Rules[0] = new(Plan: editor.Subs.Plans.Single(p => p.Name == "East"));
        test.Routes.RemoveAt(0);
        editor.Subs.ReadPlans(test);
        Check(editor.Subs.Status == "PlanRemoved" && editor.Subs.Rules[0] == Rule.Keep, "manual refresh disarms removed choice");
    }

    private static void UndoSavedRoute()
    {
        var client = PlanClient();
        client.Sub()["VesselBehavior"] = (int)Behavior.Route;
        client.Sub()["SelectedPointPlan"] = client.Routes[0]["GUID"];
        var draft = LoadPlans(client).Subs;
        draft.Rules[0] = new(Plan: draft.Plans.Single(p => p.Name == "Explore"));
        draft.Preview();
        draft.Submit(client);
        Check(draft.Status == "Success" && draft.Applied == 2, "replace an existing saved route");
        client.Routes.RemoveAt(0);
        client.ResetCounts();
        draft.Preview(undo: true);
        draft.Submit(client);
        Check(draft.Status == "Stale" && client.PlanReads.SequenceEqual([PlanKind.Route]) && client.Writes == 0,
            "undo cannot reactivate a deleted route");
    }

    private static void NextRoutes()
    {
        var created = SavedPlan.CreateRoute([15, 10], "OJ");
        Check(created is { Kind: PlanKind.Route, Pending: true } && created.Points.SequenceEqual([15u, 10u]) &&
            Guid.TryParse(created.Id, out var id) && id != Guid.Empty, "draft route has ordered points and a fresh ID");
        uint[][] invalid = [[], [0], [10, 10], [1, 2, 3, 4, 5, 6]];
        foreach (var points in invalid)
        {
            bool rejected = false;
            try { SavedPlan.CreateRoute(points, "Invalid"); }
            catch (ArgumentException) { rejected = true; }
            Check(rejected, "invalid ordered route rejected before submission");
        }

        var client = PlanClient();
        client.RouteSupport = RouteProvider.Accept;
        client.Routes.Add(Route("OJ", 2, 6));
        var original = (JArray)client.Routes.DeepClone();
        var draft = LoadPlans(client).Subs;
        client.ResetCounts();
        var oj = draft.ForRoute([15, 10], "OJ");
        draft.Rules[0] = new(Plan: oj);
        var repeated = draft.ForRoute([15, 10], "Second label");
        draft.Rules[1] = new(Plan: repeated);
        var jo = draft.ForRoute([10, 15], "JO");
        draft.Rules[2] = new(Plan: jo);
        draft.Rules[3] = new(Plan: draft.ForRoute([6, 8], "Unchecked"));
        Check(oj.Pending && oj.Name.Length > 0 && oj.Name != "OJ" && oj.Id != (string?)client.Routes[2]["GUID"],
            "existing name with different points is preserved and new label disambiguated");
        Check(repeated == oj && jo.Pending && jo.Id != oj.Id && jo.Points.SequenceEqual([10u, 15u]),
            "pending OJ reused across slots, reversed JO distinct");
        draft.Preview();
        Check(draft.Included.Count == 8 && client is { Reads: 0, Writes: 0, Guards: 0 },
            "planning and preview have no provider side effects");
        draft.Included.RemoveWhere(t => t.Slot == 4);
        var previous = client.Rows.DeepClone();
        draft.Submit(client);
        Check(draft is { Status: "Success", Applied: 6, Undo.Length: 6 } &&
            client is { ShipWrites: 2, RetainerWrites: 0, Additions.Count: 1 },
            "six assignments across two owners use one registration and two ship writes");
        var submitted = client.Additions.Single();
        Check(submitted.Length == 2 && submitted.All(p => p.Pending) &&
            submitted.Select(p => p.Id).ToHashSet().SetEquals([oj.Id, jo.Id]),
            "register each confirmed ordered route once and omit unchecked route");
        Check(client.Routes.Count == original.Count + 2 &&
            JToken.DeepEquals(original, new JArray(client.Routes.Take(original.Count))),
            "existing routes remain intact");
        for (int owner = 0; owner < 2; owner++)
        {
            foreach (string ship in new[] { "Zulu", "Alpha", "Beta" })
            {
                var expected = (JObject)previous[owner]!["AdditionalSubmarineData"]![ship]!.DeepClone();
                expected["VesselBehavior"] = (int)Behavior.Route;
                expected["SelectedPointPlan"] = ship == "Beta" ? jo.Id : oj.Id;
                Check(JToken.DeepEquals(client.Sub(ship, owner), expected), "next and repeat sets the ordered route only");
            }
            Check(JToken.DeepEquals(client.Sub("Gamma", owner), previous[owner]!["AdditionalSubmarineData"]!["Gamma"]) &&
                JToken.DeepEquals(client.Row(owner)["EnabledSubs"], previous[owner]!["EnabledSubs"]),
                "unselected slots and activity preserved");
        }
        client.Report("Create OJ and JO for six assignments");

        var saved = client.Routes.DeepClone();
        client.ResetCounts();
        draft.Preview(undo: true);
        draft.Submit(client);
        Check(draft is { Status: "Success", Applied: 6, Undo.Length: 0 } && JToken.DeepEquals(previous, client.Rows) &&
            JToken.DeepEquals(saved, client.Routes) && client.Additions.Count == 0,
            "undo restores ship settings without removing or registering routes");

        // Previously created plans must still work without support for creating more.
        client.RouteSupport = RouteProvider.Unavailable;
        var reuse = LoadPlans(client).Subs;
        var existing = reuse.ForRoute([15, 10], "Another label");
        Check(!existing.Pending && existing.Id == oj.Id, "reuse saved route by ordered points despite name mismatch");
        reuse.Rules[0] = new(Plan: existing);
        reuse.Rules[1] = new(Plan: reuse.ForRoute([15, 10], "OJ"));
        reuse.Rules[2] = new(Plan: reuse.ForRoute([4, 7], "Omitted"));
        reuse.Preview();
        reuse.Included.RemoveWhere(t => t.Slot == 3);
        client.ResetCounts();
        reuse.Submit(client);
        Check(reuse is { Status: "Success", Applied: 4 } && client.ShipWrites == 2 &&
            client.Additions.Count == 0 && JToken.DeepEquals(saved, client.Routes),
            "only existing routes selected, no registration required");
    }

    private static void NextRouteFailures()
    {
        static Draft Pending(Client client)
        {
            var draft = LoadPlans(client).Subs;
            draft.Rules[0] = new(Plan: draft.ForRoute([15, 10], "OJ"));
            draft.Rules[1] = new(Behavior: Behavior.Level);
            draft.Preview();
            client.ResetCounts();
            return draft;
        }

        foreach (var reason in new[] { "Busy", "Multi", "Catalog", "Name", "Ship" })
        {
            var client = PlanClient();
            client.RouteSupport = RouteProvider.Accept;
            var draft = Pending(client);
            if (reason == "Catalog") client.Routes.Add(Route("Added elsewhere", 15, 10));
            else if (reason == "Name") client.Routes.Add(Route(draft.Rules[0].Plan!.Name, 12, 6));
            else if (reason == "Ship") client.Sub("Alpha", 1)["VesselBehavior"] = (int)Behavior.Finalize;
            else client.Reason = reason;
            draft.Submit(client);
            var expected = reason is "Catalog" or "Name" or "Ship" ? "Stale" : reason;
            Check(draft.Status == expected && client.Writes == 0 && draft.Undo.Length == 0,
                "block registration and ship writes before any mutation: " + reason);
        }

        foreach (var provider in new[] { RouteProvider.Unavailable, RouteProvider.Reject, RouteProvider.Ignore })
        {
            var client = PlanClient();
            client.RouteSupport = provider;
            var draft = Pending(client);
            var before = client.Routes.DeepClone();
            draft.Submit(client);
            Check(draft.Status == "RouteFailed" && draft.Undo.Length == 0 &&
                client is { ShipWrites: 0, RetainerWrites: 0 } && JToken.DeepEquals(before, client.Routes),
                "registration failure also blocks unrelated changes: " + provider);
            Check(client.Additions.Count == (provider == RouteProvider.Unavailable ? 0 : 1),
                "registration never retried automatically");
        }

        var refreshed = PlanClient();
        var edit = Pending(refreshed);
        edit.Cancel();
        var pending = edit.Rules[0].Plan;
        edit.ReadPlans(refreshed);
        Check(edit.Rules[0].Plan == pending, "refresh preserves an unregistered proposal");
        refreshed.Routes.Add(Route("Saved while editing", 15, 10));
        edit.ReadPlans(refreshed);
        Check(edit.Rules[0].Plan is { Pending: false, Name: "Saved while editing" } &&
            refreshed.Writes == 0, "refresh reuses an identical route registered elsewhere");

        var none = PlanClient();
        none.RouteSupport = RouteProvider.Accept;
        var uncheckedDraft = Pending(none);
        uncheckedDraft.Included.Clear();
        uncheckedDraft.Submit(none);
        Check(none is { Reads: 0, Writes: 0, Guards: 0 }, "deselecting every row skips all provider calls");
    }

    public static int Run()
    {
        checks = 0;
        Console.WriteLine("Batch fixture. Counts are roster+offline+additional+catalog reads and character+retainer+registration writes. " +
            "Bytes are compact UTF-8 JSON data payloads, excluding guards, routing arguments and call overhead.");
        ExampleAndUndo();
        Exclusions();
        Retainers();
        StaleAndFailures();
        VoyagePlans();
        VenturePlans();
        StalePlans();
        ParsePlans();
        UndoSavedRoute();
        NextRoutes();
        NextRouteFailures();
        Console.WriteLine($"Batch: {checks} checks.");
        return checks;
    }
}
