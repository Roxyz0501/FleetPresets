namespace FleetPresets;

// A draft is scoped to one tab. Targets and undo live only in this game session.
internal sealed class Draft(Kind kind)
{
    public readonly Kind Kind = kind;
    public Rule[] Rules = Enumerable.Repeat(Rule.Keep, kind == Kind.Subs ? 4 : 10).ToArray();
    public readonly HashSet<Owner> Selected = [];
    public Entry[] Data = [];
    public Entry[] Display = [];
    public Owner[] Owners = [], Visible = [];
    public string Filter = "", Status = "";
    public int Applied, Attempted;
    public Change[]? Review;
    public Change[] Undo = [];
    public readonly HashSet<Target> Included = [];
    public bool Reverting;
    public bool Ready;

    public void Load(Entry[] entries)
    {
        Data = entries.Where(e => e.Target.Kind == Kind).ToArray();
        Owners = Data.Select(e => e.Target.Owner).Distinct().ToArray();
        Selected.IntersectWith(Owners);
        Search();
        Ready = true;
        Status = "";
        Applied = Attempted = 0;
        Cancel();
    }

    public void Search()
    {
        Visible = Filter.Length == 0 ? Owners :
            Owners.Where(o => o.Address.Contains(Filter.Trim(), StringComparison.OrdinalIgnoreCase)).ToArray();
        ShowSelection();
    }

    public void ShowSelection()
    {
        var shown = Visible.ToHashSet();
        Display = Data.Where(e => shown.Contains(e.Target.Owner) &&
            (Selected.Count == 0 || Selected.Contains(e.Target.Owner))).ToArray();
    }

    public void Preview(bool undo = false)
    {
        Reverting = undo;
        Status = "";
        Review = undo ? Undo : Rule.Preview(Data, Kind, Selected, Rules);
        Included.Clear();
        foreach (var change in Review)
            if (change.Editable) Included.Add(change.Target);
    }

    public void Cancel()
    {
        Included.Clear();
        Review = null;
        Reverting = false;
    }

    public void Submit(IClient client)
    {
        if (Review == null || !Ready) return;
        var selected = Review.Where(c => c.Editable && Included.Contains(c.Target)).ToArray();
        var reverting = Reverting;
        var result = Batch.Apply(client, selected);
        switch (result.Status)
        {
            case "Success":
            case "Partial":
                var previousUndo = Undo;
                if (result.Latest != null) Load(result.Latest);
                else { Ready = false; Cancel(); }
                Undo = reverting
                    ? previousUndo.Except(result.Verified).ToArray()
                    : result.Verified.Select(c => c.Reverse()).ToArray();
                Applied = result.Verified.Length;
                Attempted = selected.Length;
                // Do not leave a prior proposal armed after a submit.
                Array.Fill(Rules, Rule.Keep);
                break;
            case "Stale":
                Ready = false;
                Cancel();
                break;
        }
        Status = result.Status;
    }
}

internal sealed partial class Editor
{
    internal readonly Draft Subs = new(Kind.Subs);
    internal readonly Draft Retainers = new(Kind.Retainers);
    internal Kind? Focus;
    private Draft? requested;
    private bool refresh = true;
    public void Cancel()
    {
        Subs.Cancel();
        Retainers.Cancel();
        requested = null;
        formattedReview = null;
        labels = [];
    }

    public void Tick(IClient client)
    {
        if (refresh)
        {
            refresh = false;
            requested = null;
            try
            {
                var data = Snapshot.Read(client).Entries();
                Subs.Load(data);
                Retainers.Load(data);
            }
            catch (Exception)
            {
                Subs.Ready = Retainers.Ready = false;
                Subs.Status = Retainers.Status = "Missing";
                Cancel();
            }
        }
        else if (requested != null)
        {
            var draft = requested;
            requested = null;
            draft.Submit(client);
        }
    }
}
