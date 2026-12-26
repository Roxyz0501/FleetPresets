using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace FleetPresets;

internal sealed partial class Editor
{
    private static readonly Vector4 Teal = new(.42f, .9f, .83f, 1);
    private static readonly Vector4 Amber = new(1, .78f, .39f, 1);
    private static readonly string[] Toggles = ["Keep", "On", "Off"];
    private static readonly string[] Behaviors = ["Keep", "Finalize", "Redeploy", "Level", "Unlock", "Route"];
    private static readonly string[] Modes = ["Keep", "WhileLevel", "SpamOne", "Several"];
    private static readonly string[] Transfers = ["Keep", "Off", "Withdraw", "Deposit"];
    private string language = "en";
    private ImFontPtr names;
    private Change[]? formattedReview;
    private string reviewLanguage = "";
    private (string Target, string Before, string After, string FromPlan, string ToPlan)[] labels = [];
    private string T(string key) => Loc.Get(language, key);
    private string Yes(bool value) => T(value ? "On" : "Off");

    public void Draw(string code, bool showUnchanged, ImFontPtr gameFont)
    {
        language = code;
        names = gameFont;
        Tab(Subs, "Subs", showUnchanged);
        Tab(Retainers, "Retainers", showUnchanged);
        Focus = null;
    }

    private void Tab(Draft draft, string key, bool showUnchanged)
    {
        var flags = Focus == draft.Kind ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None;
        if (!ImGui.BeginTabItem(T(key) + "###" + key, flags)) return;
        try
        {
            ImGui.Spacing();
            if (draft.Review == null)
            {
                if (ImGui.Button(T("Refresh") + "###Refresh")) refresh = true;
                if (draft.Ready && draft.Undo.Length > 0)
                {
                    ImGui.SameLine();
                    if (ImGui.Button(T("Undo") + "###Undo")) draft.Preview(true);
                }
            }
            if (draft.Status != "")
            {
                var count = draft.Status is "Success" or "Partial" ? $"  {draft.Applied} / {draft.Attempted}" : "";
                ImGui.PushStyleColor(ImGuiCol.Text, draft.Status == "Success" ? Teal : Amber);
                ImGui.TextWrapped(T(draft.Status) + count);
                ImGui.PopStyleColor();
            }
            if (!draft.Ready) return;
            ImGui.Spacing();
            if (draft.Review != null) Review(draft, showUnchanged);
            else if (draft.Owners.Length == 0) ImGui.TextWrapped(T("NoRoster"));
            else Edit(draft);
        }
        finally { ImGui.EndTabItem(); }
    }

    private void Edit(Draft draft)
    {
        var height = Math.Max(250, ImGui.GetContentRegionAvail().Y - ImGui.GetFrameHeightWithSpacing() * 1.8f);
        var width = Math.Clamp(ImGui.GetContentRegionAvail().X * .30f, 252, 380);
        if (ImGui.BeginChild("##people", new Vector2(width, height), true))
        {
            ImGui.TextColored(Teal, T("Character") + $"   {draft.Selected.Count} / {draft.Owners.Length}");
            ImGui.SetNextItemWidth(-1);
            bool useNameFont = draft.Filter.Length > 0;
            if (useNameFont) ImGui.PushFont(names);
            bool edited = ImGui.InputTextWithHint("###Filter", T("Search"), ref draft.Filter, 80);
            if (useNameFont) ImGui.PopFont();
            if (edited) draft.Search();
            if (ImGui.IsItemHovered()) ImGui.SetTooltip(T("Search"));
            if (ImGui.Button(T(draft.Filter == "" ? "All" : "AllVisible") + "###All", new(-1, 0)))
            {
                draft.Selected.UnionWith(draft.Visible);
                draft.ShowSelection();
            }
            if (ImGui.Button(T("Clear") + "###Clear", new(-1, 0)))
            {
                draft.Selected.Clear();
                draft.ShowSelection();
            }
            ImGui.Separator();
            if (ImGui.BeginChild("##owners", new Vector2(0, 0), false, ImGuiWindowFlags.HorizontalScrollbar))
            {
                ImGui.PushFont(names);
                foreach (var owner in draft.Visible)
                {
                    bool selected = draft.Selected.Contains(owner);
                    if (ImGui.Checkbox($"{owner.Address}###{owner.Cid}", ref selected))
                    {
                        if (selected) draft.Selected.Add(owner);
                        else draft.Selected.Remove(owner);
                        draft.ShowSelection();
                    }
                }
                ImGui.PopFont();
            }
            ImGui.EndChild();
        }
        ImGui.EndChild();
        ImGui.SameLine();
        if (ImGui.BeginChild("##rules", new Vector2(0, height), true))
        {
            var sub = draft.Kind == Kind.Subs;
            ImGui.TextWrapped(T("OrderHint"));
            if (sub)
            {
                ImGui.Spacing();
                if (Primary(T("Example") + "###Example", new Vector2(-1, 33))) draft.Rules = Rule.Example();
            }
            else ImGui.TextWrapped(T("RetHint"));
            if (draft.CatalogError) ImGui.TextWrapped(T("PlanError"));
            else if (draft.Plans.Length == 0) ImGui.TextWrapped(T("EmptyPlans"));
            ImGui.Spacing();
            if (ImGui.Button(T("CopyAll") + "###Copy")) Array.Fill(draft.Rules, draft.Rules[0]);
            if (ImGui.GetContentRegionAvail().X > 0 &&
                ImGui.GetContentRegionAvail().X - ImGui.GetItemRectSize().X > ImGui.CalcTextSize(T("Reset")).X + 26)
                ImGui.SameLine();
            if (ImGui.Button(T("Reset") + "###Reset")) Array.Fill(draft.Rules, Rule.Keep);
            ImGui.Spacing();
            if (ImGui.BeginTable("##slotPlans", 5, ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH |
                ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.Resizable))
            {
                ImGui.TableSetupColumn(T("Slot"), ImGuiTableColumnFlags.WidthFixed, Math.Max(37, ImGui.CalcTextSize(T("Slot")).X));
                ImGui.TableSetupColumn(T(sub ? "VoyagePlans" : "Planner"), ImGuiTableColumnFlags.WidthStretch, sub ? 1.55f : 1.7f);
                ImGui.TableSetupColumn(T(sub ? "Behavior" : "UsePlan"), ImGuiTableColumnFlags.WidthStretch, sub ? 1.35f : .95f);
                ImGui.TableSetupColumn(T(sub ? "UnlockMode" : "Gil"), ImGuiTableColumnFlags.WidthStretch, 1.25f);
                ImGui.TableSetupColumn(T(sub ? "Activity" : "Percent"), ImGuiTableColumnFlags.WidthStretch, sub ? .8f : 1);
                ImGui.TableHeadersRow();
                for (int i = 0; i < draft.Rules.Length; ++i)
                {
                    ImGui.PushID(i);
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn();
                    ImGui.AlignTextToFramePadding();
                    ImGui.TextColored(draft.Rules[i] == Rule.Keep ? Vector4.One : Teal, (i + 1).ToString());
                    var r = draft.Rules[i];
                    var plan = ChoosePlan(draft, r.Plan);
                    var result = sub ? EditShip(r, plan) : EditRetainer(r, plan);
                    if (result != null) draft.Rules[i] = result;
                    ImGui.PopID();
                }
                ImGui.EndTable();
            }
            ImGui.Spacing();
            Current(draft);
        }
        ImGui.EndChild();
        ImGui.Spacing();
        bool enabled = draft.Selected.Count > 0 && draft.Rules.Any(r => r != Rule.Keep) && !refresh;
        ImGui.BeginDisabled(!enabled);
        if (Primary(T("Preview") + "###Preview", new Vector2(width, 32))) draft.Preview();
        ImGui.EndDisabled();
        ImGui.SameLine();
        ImGui.TextWrapped(T(draft.Selected.Count == 0 ? "SelectHint" : "IdleHint"));
    }

    private void Current(Draft draft)
    {
        var height = Math.Max(130, ImGui.GetContentRegionAvail().Y);
        if (!ImGui.BeginTable("##current", 3, ImGuiTableFlags.Resizable | ImGuiTableFlags.RowBg |
            ImGuiTableFlags.ScrollY | ImGuiTableFlags.BordersInnerH, new Vector2(0, height))) return;
        try
        {
            ImGui.TableSetupScrollFreeze(0, 1);
            ImGui.TableSetupColumn(T("Character"), ImGuiTableColumnFlags.WidthStretch, 1.2f);
            ImGui.TableSetupColumn(T("Target"), ImGuiTableColumnFlags.WidthStretch, .8f);
            ImGui.TableSetupColumn(T("Current"), ImGuiTableColumnFlags.WidthStretch, 2f);
            ImGui.TableHeadersRow();
            var clipper = ImGui.ImGuiListClipper();
            try
            {
                clipper.Begin(draft.Display.Length);
                while (clipper.Step())
                    for (int i = clipper.DisplayStart; i < clipper.DisplayEnd; i++)
                    {
                        var e = draft.Display[i];
                        ImGui.TableNextRow();
                        ImGui.PushFont(names);
                        Line(e.Target.Owner.Address);
                        Line($"{e.Target.Slot}  {e.Target.Name}");
                        ImGui.PopFont();
                        var plan = draft.Assignment(e.Current);
                        if (plan.Length > 0)
                        {
                            ImGui.TableNextColumn();
                            ImGui.PushFont(names);
                            Inline(plan, ImGui.GetContentRegionAvail().X * .38f);
                            ImGui.PopFont();
                            ImGui.SameLine();
                            Inline(Describe(e.Current));
                        }
                        else Line(e.Current == null ? T("Unavailable") : Describe(e.Current));
                    }
            }
            finally { clipper.Destroy(); }
        }
        finally { ImGui.EndTable(); }
    }

    private static void Line(string text)
    {
        ImGui.TableNextColumn();
        Inline(text);
    }

    private static void Inline(string text, float? limit = null)
    {
        float available = limit ?? ImGui.GetContentRegionAvail().X;
        if (ImGui.CalcTextSize(text).X <= available)
        {
            ImGui.TextUnformatted(text);
            return;
        }
        int low = 0, high = text.Length;
        while (high - low > 1)
        {
            int middle = (low + high) / 2;
            if (ImGui.CalcTextSize(text[..middle] + "...").X > available) high = middle;
            else low = middle;
        }
        if (low > 0 && char.IsHighSurrogate(text[low - 1])) low--;
        ImGui.TextUnformatted(text[..low] + "...");
        if (ImGui.IsItemHovered())
        {
            ImGui.BeginTooltip();
            ImGui.TextUnformatted(text);
            ImGui.EndTooltip();
        }
    }

    private SavedPlan? ChoosePlan(Draft draft, SavedPlan? choice)
    {
        ImGui.TableNextColumn();
        ImGui.SetNextItemWidth(-1);
        var label = choice == null ? T("Keep") : draft.Label(choice);
        var uiFont = ImGui.GetFont();
        bool custom = choice != null;
        if (custom) ImGui.PushFont(names);
        bool show = ImGui.BeginCombo("##savedPlan", label, ImGuiComboFlags.HeightLarge);
        if (!show && choice != null && ImGui.IsItemHovered())
        {
            ImGui.BeginTooltip();
            ImGui.TextUnformatted(label);
            ImGui.TextUnformatted(draft.Summary(choice));
            ImGui.EndTooltip();
        }
        if (!show)
        {
            if (custom) ImGui.PopFont();
            return choice;
        }
        // Pop the preview font on the same window that pushed it.
        if (custom) ImGui.PushFont(uiFont);
        try
        {
            if (ImGui.Selectable(T("Keep") + "###Keep", choice == null)) choice = null;
            if (draft.Plans.Length == 0) ImGui.TextWrapped(T("EmptyPlans"));
            PlanKind? last = null;
            for (int i = 0; i < draft.Plans.Length; i++)
            {
                var plan = draft.Plans[i];
                if (last != plan.Kind)
                {
                    last = plan.Kind;
                    ImGui.Separator();
                    ImGui.TextColored(Teal, T(plan.Kind switch
                    {
                        PlanKind.Route => "Route", PlanKind.Unlock => "UnlockPlan", _ => "Planner"
                    }));
                }
                ImGui.PushFont(names);
                ImGui.PushID(i);
                if (ImGui.Selectable(draft.Label(plan), plan == choice)) choice = plan;
                if (ImGui.IsItemHovered())
                {
                    ImGui.BeginTooltip();
                    ImGui.TextUnformatted(draft.Label(plan));
                    ImGui.TextUnformatted(draft.Summary(plan));
                    ImGui.EndTooltip();
                }
                if (plan == choice) ImGui.SetItemDefaultFocus();
                ImGui.PopID();
                ImGui.PopFont();
            }
        }
        finally
        {
            if (custom) ImGui.PopFont();
            ImGui.EndCombo();
            if (custom) ImGui.PopFont();
        }
        return choice;
    }

    private Rule? EditShip(Rule r, SavedPlan? plan)
    {
        var expected = plan?.Kind switch
        {
            PlanKind.Route => Behavior.Route, PlanKind.Unlock => Behavior.Unlock, _ => r.Behavior
        };
        int b = Choose("##behavior", Behaviors, (int?)expected + 1 ?? 0);
        int m = Choose("##mode", Modes, (int?)r.Mode + 1 ?? 0);
        bool? active = Toggle("##active", r.Active);
        Behavior? behavior = b == 0 ? null : (Behavior)(b - 1);
        Mode? mode = m == 0 ? null : (Mode)(m - 1);
        if (expected != behavior) plan = null;
        if (plan != null) behavior = null;
        return behavior == r.Behavior && mode == r.Mode && active == r.Active && r.Plan == plan
            ? null : new(behavior, mode, active, Plan: plan);
    }

    private Rule? EditRetainer(Rule r, SavedPlan? plan)
    {
        bool? planner = Toggle("##planner", plan == r.Plan ? r.Planner : plan == null ? null : r.Planner ?? true);
        int g = Choose("##gil", Transfers, (int?)r.Gil + 1 ?? 0);
        Transfer? gil = g == 0 ? null : (Transfer)(g - 1);
        ImGui.TableNextColumn();
        int pct = r.Percent ?? 0;
        ImGui.SetNextItemWidth(-1);
        if (ImGui.BeginCombo("##percent", pct == 0 ? T("Keep") : $"{pct}%"))
        {
            if (ImGui.Selectable(T("Keep") + "###Keep", pct == 0)) pct = 0;
            for (int i = 1; i <= 100; i++)
            {
                if (ImGui.Selectable($"{i}%", pct == i)) pct = i;
                if (i == pct) ImGui.SetItemDefaultFocus();
            }
            ImGui.EndCombo();
        }
        int? percent = pct == 0 ? null : pct;
        return (planner, gil, percent, plan) == (r.Planner, r.Gil, r.Percent, r.Plan) ? null :
            new(Planner: planner, Gil: gil, Percent: percent, Plan: plan);
    }

    private bool? Toggle(string id, bool? current) =>
        Choose(id, Toggles, current == null ? 0 : current == true ? 1 : 2) switch { 1 => true, 2 => false, _ => null };

    private int Choose(string id, string[] keys, int index)
    {
        ImGui.TableNextColumn();
        ImGui.SetNextItemWidth(-1);
        var label = T(keys[index]);
        if (ImGui.BeginCombo(id, label))
        {
            for (int i = 0; i < keys.Length; i++)
                if (ImGui.Selectable(T(keys[i]) + "###" + keys[i], i == index)) index = i;
            ImGui.EndCombo();
        }
        else if (ImGui.IsItemHovered()) ImGui.SetTooltip(label);
        return index;
    }

    private static bool Primary(string text, Vector2 size)
    {
        ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(.06f, .39f, .4f, 1));
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new Vector4(.09f, .51f, .47f, 1));
        ImGui.PushStyleColor(ImGuiCol.ButtonActive, new Vector4(.04f, .30f, .32f, 1));
        bool clicked = ImGui.Button(text, size);
        ImGui.PopStyleColor(3);
        return clicked;
    }

    private void Review(Draft draft, bool showUnchanged)
    {
        if (draft.Reverting) ImGui.TextColored(Amber, T("UndoReview"));
        ImGui.TextWrapped(T("ReviewHint"));
        var rows = draft.Review!;
        if (formattedReview != rows || reviewLanguage != language)
        {
            labels = rows.Select(c =>
            {
                bool modeChanged = c.Before is Ship a && c.After is Ship b && a.Mode != b.Mode;
                bool revised = c.Before is Retainer old && c.After is Retainer next &&
                    old.PlanName == next.PlanName && old.PlanSignature != next.PlanSignature;
                return ($"{c.Target.Slot}  {c.Target.Name}",
                    Describe(c.Before, modeChanged && c.After is not Ship { Behavior: Behavior.Unlock }),
                    c.Issue != "" ? T(c.Issue) : Describe(c.After, modeChanged) + (revised ? " / " + T("Revised") : ""),
                    draft.Assignment(c.Before), c.Issue != "" ? "" : draft.Assignment(c.After));
            }).ToArray();
            formattedReview = rows;
            reviewLanguage = language;
        }
        ImGui.TextColored(Teal, $"{T("Selected")}  {draft.Included.Count}    {T("Changed")}  {rows.Count(c => c.Editable)}    " +
            $"{T("Skipped")}  {rows.Count(c => c.Issue != "")}    {T("Keep")}  {rows.Count(c => !c.Editable && c.Issue == "")}");
        if (ImGui.Button(T("All") + "###All"))
            foreach (var c in rows) { if (c.Editable) draft.Included.Add(c.Target); }
        ImGui.SameLine();
        if (ImGui.Button(T("Clear") + "###Clear")) draft.Included.Clear();
        if (!rows.Any(c => c.Editable))
        {
            ImGui.SameLine();
            ImGui.TextWrapped(T("NoChanges"));
        }
        float height = Math.Max(130, ImGui.GetContentRegionAvail().Y - ImGui.GetFrameHeightWithSpacing() * 2.9f);
        if (ImGui.BeginTable("##changes", 5, ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollY |
            ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.Resizable, new Vector2(0, height)))
        {
            ImGui.TableSetupScrollFreeze(0, 1);
            ImGui.TableSetupColumn("", ImGuiTableColumnFlags.WidthFixed, ImGui.GetFrameHeight());
            ImGui.TableSetupColumn(T("Character"), ImGuiTableColumnFlags.WidthStretch, 1.1f);
            ImGui.TableSetupColumn(T("Target"), ImGuiTableColumnFlags.WidthStretch, .86f);
            ImGui.TableSetupColumn(T("Before"), ImGuiTableColumnFlags.WidthStretch, 1.3f);
            ImGui.TableSetupColumn(T("After"), ImGuiTableColumnFlags.WidthStretch, 1.3f);
            ImGui.TableHeadersRow();
            for (int i = 0; i < rows.Length; i++)
            {
                var c = rows[i];
                if (!showUnchanged && !c.Editable && c.Issue == "") continue;
                bool selected = draft.Included.Contains(c.Target);
                ImGui.PushID(i);
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                if (c.Editable && ImGui.Checkbox("##include", ref selected))
                {
                    if (selected) draft.Included.Add(c.Target);
                    else draft.Included.Remove(c.Target);
                }
                ImGui.PushFont(names);
                Cell(c.Target.Owner.Address);
                Cell(labels[i].Target);
                ImGui.PopFont();
                Cell(labels[i].Before);
                PlanLine(labels[i].FromPlan);
                ImGui.PushStyleColor(ImGuiCol.Text, c.Issue != "" ? Amber : selected ? Teal : Vector4.One);
                Cell(labels[i].After);
                PlanLine(labels[i].ToPlan);
                ImGui.PopStyleColor();
                ImGui.PopID();
            }
            ImGui.EndTable();
        }
        ImGui.TextWrapped(T("IdleHint"));
        if (ImGui.Button(T("Back") + "###Back", new(130, 32))) draft.Cancel();
        ImGui.SameLine();
        ImGui.BeginDisabled(draft.Included.Count == 0 || requested != null);
        if (Primary(T("Apply") + "###Apply", new(235, 32))) requested = draft;
        ImGui.EndDisabled();
    }

    private static void Cell(string text)
    {
        ImGui.TableNextColumn();
        ImGui.PushTextWrapPos(0);
        ImGui.TextUnformatted(text);
        ImGui.PopTextWrapPos();
    }

    private void PlanLine(string text)
    {
        if (text.Length == 0) return;
        ImGui.PushFont(names);
        ImGui.PushTextWrapPos(0);
        ImGui.TextUnformatted(text);
        ImGui.PopTextWrapPos();
        ImGui.PopFont();
    }

    private string Describe(Options? options, bool showMode = false) => options switch
    {
        Ship s => T(s.Behavior.ToString()) + (showMode || s.Behavior == Behavior.Unlock ? $" / {T(s.Mode.ToString())}" : "") +
            $" / {T("Activity")} {Yes(s.Active)}",
        Retainer r => $"{T("Planner")} {Yes(r.Planner)} / {T("Gil")} " +
            $"{T(!r.Gil ? "Off" : r.Deposit ? "Deposit" : "Withdraw")} {r.Percent}%",
        _ => "-"
    };
}
