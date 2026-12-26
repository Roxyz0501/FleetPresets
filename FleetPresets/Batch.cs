namespace FleetPresets;

internal sealed record Outcome(string Status, Change[] Verified, Entry[]? Latest = null, SavedPlan[]? Routes = null);

internal static class Batch
{
    // All calls run synchronously on the framework thread. AutoRetainer's write
    // actions do not return a result, so only a matching readback counts.
    public static Outcome Apply(IClient client, Change[] changes)
    {
        if (changes.Length == 0) return new("NoChanges", []);
        var kind = changes[0].Target.Kind;
        if (changes.Any(c => !c.Editable || c.Target.Kind != kind) ||
            changes.Select(c => c.Target).Distinct().Count() != changes.Length)
            return new("Stale", []);

        Action[] writes;
        try
        {
            var blocker = client.Blocker(kind);
            if (blocker != "") return new(blocker, []);
            if (!SavedPlan.StillAvailable(client, changes)) return new("Stale", []);
            var fresh = Snapshot.Read(client, kind);
            if (changes.Any(c => !fresh.Matches(c.Target, c.Before))) return new("Stale", []);
            writes = fresh.Prepare(client, changes);
        }
        catch (Exception) { return new("Missing", []); }

        SavedPlan[]? routes = null;
        var additions = changes.Select(c => c.Required).OfType<SavedPlan>().Where(p => p.Pending).Distinct().ToArray();
        if (additions.Length > 0)
        {
            // Register once, after all preflight checks, and verify through
            // the ordinary detached IPC snapshot before assigning any GUID.
            try
            {
                if (kind != Kind.Subs || !client.AddRoutes(additions)) return new("RouteFailed", []);
                routes = SavedPlan.Read(client, PlanKind.Route);
                if (additions.Any(plan => !routes.Any(plan.MatchesRoute))) return new("RouteFailed", []);
            }
            catch (Exception) { return new("RouteFailed", []); }
        }

        try
        {
            foreach (var write in writes) write();
        }
        catch (Exception)
        {
            // Do not replay the action, even if the transport failed mid-call.
            // Verify once below to recover the confirmed subset for undo.
        }
        try
        {
            var final = Snapshot.Read(client, kind);
            var verified = changes.Where(c => final.Matches(c.Target, c.After)).ToArray();
            return new(verified.Length == changes.Length ? "Success" : "Partial", verified, final.Entries(), routes);
        }
        catch (Exception) { return new("Partial", []); }
    }
}
