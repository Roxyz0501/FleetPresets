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

    // The provider owns these objects. Only detached copies cross the simulated call gates.
    private sealed class Client : IClient
    {
        public readonly List<ulong> Ids = [];
        public readonly JArray Rows = [];
        public readonly JObject Details = new();
        public string Reason = "";
        public int Guards, Registrations, OfflineCalls, DetailCalls, ShipWrites, RetainerWrites;
        public int BytesRead, BytesWritten;
        public int Writes => ShipWrites + RetainerWrites;
        public int Reads => Registrations + OfflineCalls + DetailCalls;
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

        public string Blocker(Kind kind) { Guards++; return Reason; }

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
            BytesRead = BytesWritten = 0;
        }

        public void Report(string operation) =>
            Console.WriteLine($"{operation}: guards {Guards}, reads {Registrations}+{OfflineCalls}+{DetailCalls} " +
                $"({BytesRead} B), writes {ShipWrites}+{RetainerWrites} ({BytesWritten} B)");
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

    public static int Run()
    {
        checks = 0;
        Console.WriteLine("Batch fixture. Counts are roster+offline+additional reads and character+retainer writes. " +
            "Bytes are compact UTF-8 JSON data payloads, excluding guards, routing arguments and call overhead.");
        ExampleAndUndo();
        Exclusions();
        Retainers();
        StaleAndFailures();
        Console.WriteLine($"Batch: {checks} checks.");
        return checks;
    }
}
