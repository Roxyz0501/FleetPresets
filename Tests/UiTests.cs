using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.ManagedFontAtlas;
using FleetPresets;
using Roxyz0501.Dalamud.CommonUi;

internal static unsafe class UiTests
{
    // This test context keeps both text capture and copy-button writes local.
    private static readonly List<string> Clipboard = [];

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void CaptureText(void* userData, byte* value) =>
        Clipboard.Add(Marshal.PtrToStringUTF8((nint)value) ?? "");

    public static int Run()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "FleetPresets", "FleetPresets.csproj")))
            root = root.Parent;
        if (root == null) throw new InvalidOperationException("Unable to find source directory.");
        string output = Directory.CreateDirectory(Path.Combine(root.FullName, "test-output")).FullName;
        int checks = 0;
        void Check(bool value, string name)
        {
            if (!value) throw new InvalidOperationException("UI test failed: " + name);
            checks++;
        }

        var context = ImGui.CreateContext();
        var extraAtlas = ImGui.ImFontAtlas();
        try
        {
            var io = ImGui.GetIO();
            io.IniFilename = null;
            io.GetClipboardTextFn = null;
            io.SetClipboardTextFn = (delegate* unmanaged[Cdecl]<void*, byte*, void>)&CaptureText;
            io.ClipboardUserData = null;
            io.DeltaTime = 1f / 60;
            io.ConfigInputTrickleEventQueue = false;
            var atlas = DispatchProxy.Create<IFontAtlas, FontProxy>();
            // Simulate the game font used to display sheet and character names.
            const string gameGlyphs = "溺没海";
            var commands = Plugin.CreateCommands();
            var commandGlyphs = string.Concat(Loc.Codes.Select(commands.GetFontText));
            using var fonts = new LocalizedFonts(atlas, [Loc.InfoGlyphs, gameGlyphs, commandGlyphs]);
            io.Fonts.Build();
            Check(FontProxy.Faces.Count == 4, "CJK face count");
            var glyphs = (Loc.FontText + Loc.InfoGlyphs + gameGlyphs + commandGlyphs)
                .Distinct().Where(c => !char.IsControl(c)).ToArray();
            foreach (var font in FontProxy.Faces)
                foreach (var c in glyphs)
                    Check(font.FindGlyphNoFallback(c) != null, $"missing glyph U+{(int)c:X4}");
            var textures = Renderer.ReadTextures();
            var gameFont = FontProxy.Faces[0];

            Vector2[] tabCenters = new Vector2[7];
            string[] tabNames = new string[tabCenters.Length];
            int visibleTab = -1;
            float tabOverflow = 0, contentOverflow = 0;
            void Frame(Editor editor, string code, bool showUnchanged, bool captureCommands = false)
            {
                string T(string key) => Loc.Get(code, key);
                ImGui.NewFrame();
                ImGui.SetNextWindowPos(Vector2.Zero);
                ImGui.SetNextWindowSize(io.DisplaySize);
                using (fonts.Push(code))
                {
                    ImGui.Begin("Fleet Presets", ImGuiWindowFlags.NoSavedSettings);
                    if (ImGui.BeginTabBar("Fleet"))
                    {
                        editor.Draw(code, showUnchanged, gameFont);
                        StandardPluginTabs.DrawStandardTrailingTabs(
                            T("Settings"), "Settings", () => ImGui.TextUnformatted(T("ShowUnchanged")),
                            T("Language"), () => StandardPluginTabs.DrawLanguageSelector(
                                T("Language"), T("LanguageHelp"), code),
                            T("Support"), () => StandardPluginTabs.DrawSupportContent(T("SupportHeading"),
                                T("SupportBody"), T("Recipient"), T("SupportButton")),
                            StandardPluginInfo.Title(code), () => ImGui.TextUnformatted(T("ArPurpose")),
                            commandsLabel: StandardPluginCommands.Title(code), drawCommands: () =>
                            {
                                if (captureCommands) ImGui.LogToClipboard();
                                commands.Draw(code);
                                if (captureCommands) ImGui.LogFinish();
                            });
                        var bar = ImGui.GetCurrentContext().CurrentTabBar;
                        visibleTab = -1;
                        if (captureCommands) Check(bar.Tabs.Size == tabCenters.Length, "tab count " + code);
                        for (int i = 0; i < Math.Min(bar.Tabs.Size, tabCenters.Length); i++)
                        {
                            var tab = bar.Tabs[i];
                            if (captureCommands)
                            {
                                var buf = bar.TabsNames.Buf;
                                Check((uint)tab.NameOffset < (uint)buf.Size, "tab name " + i);
                                tabNames[i] = Marshal.PtrToStringUTF8((nint)(buf.Data + tab.NameOffset))!;
                            }
                            if (bar.VisibleTabId == tab.ID) visibleTab = i;
                            tabCenters[i] = new(bar.BarRect.Min.X + tab.Offset + tab.Width / 2,
                                (bar.BarRect.Min.Y + bar.BarRect.Max.Y) / 2);
                        }
                        tabOverflow = bar.WidthAllTabsIdeal - (bar.BarRect.Max.X - bar.BarRect.Min.X);
                        ImGui.EndTabBar();
                    }
                    contentOverflow = ImGui.GetScrollMaxX();
                    ImGui.End();
                }
                ImGui.Render();
            }

            static Editor Demo(bool retainers, bool preview)
            {
                var demo = Program.Demo(retainers, preview);
                // These in-memory rows replace the initial framework refresh.
                typeof(Editor).GetField("refresh", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(demo, false);
                return demo;
            }

            void Click(Editor editor, Vector2 point, string code = "ja")
            {
                void Draw() => Frame(editor, code, false);
                io.AddMousePosEvent(point.X, point.Y);
                Draw();
                io.AddMouseButtonEvent(0, true);
                Draw();
                io.AddMouseButtonEvent(0, false);
                Draw();
                Draw();
            }

            static Vector2 PlanCell(int slot)
            {
                var state = ImGui.GetCurrentContext();
                for (int i = 0; i < state.Tables.Buf.Size; i++)
                {
                    var table = state.Tables.Buf[i];
                    if (table.LastFrameActive != state.FrameCount || table.ColumnsCount != 5 ||
                        table.CurrentRow < slot || table.Columns.Data == null) continue;
                    var plan = table.Columns.Data[1];
                    float rowHeight = table.RowPosY2 - table.RowPosY1;
                    return new((plan.WorkMinX + plan.WorkMaxX) / 2,
                        table.RowPosY2 - (table.CurrentRow - slot + .5f) * rowHeight);
                }
                throw new InvalidOperationException("No plan table on screen.");
            }

            // Locate the fixture name in the actual popup. Section headings and the
            // number of choices may change without shifting a click to a different plan.
            Vector2 PlanChoice(string name)
            {
                var stack = ImGui.GetCurrentContext().OpenPopupStack;
                if (stack.Size == 0 || stack[stack.Size - 1].Window == null)
                    throw new InvalidOperationException("No plan selector open for " + name);
                var vertices = stack[stack.Size - 1].Window->DrawList->VtxBuffer;
                for (int i = 0; i + 4 * name.Length <= vertices.Size; i++)
                {
                    int n = 0;
                    for (; n < name.Length; n++)
                    {
                        var glyph = gameFont.FindGlyphNoFallback(name[n]);
                        if (glyph == null || vertices[i + 4 * n].Uv != new Vector2(glyph->U0, glyph->V0)) break;
                    }
                    if (n == name.Length) return (vertices[i].Pos + vertices[i + 2].Pos) / 2;
                }
                throw new InvalidOperationException("No visible plan named " + name);
            }

            void ChoosePlan(Editor editor, Draft draft, int slot, string name)
            {
                var before = draft.Rules.ToArray();
                var chosen = draft.Plans.Single(p => p.Name == name);
                Click(editor, PlanCell(slot));
                Frame(editor, "ja", false);
                if (slot == 1)
                    Renderer.Snapshot(Path.Combine(output, $"ja-{draft.Kind.ToString().ToLowerInvariant()}-choices.png"), textures);
                Click(editor, PlanChoice(name));
                Check(ImGui.GetCurrentContext().FontStack.Size == 0, "font balance after choosing " + name);
                Check(draft.Rules[slot - 1].Plan == chosen, $"plan {name} in slot {slot}");
                Check(before.Where((_, i) => i != slot - 1).SequenceEqual(draft.Rules.Where((_, i) => i != slot - 1)),
                    "preserve other slots after choosing " + name);
            }

            void CheckLayout(string name)
            {
                Check(tabOverflow <= 1, "truncated tab strip " + name);
                Check(contentOverflow <= 1, "window wider than available area " + name);
                var state = ImGui.GetCurrentContext();
                for (int i = 0; i < state.Windows.Size; i++)
                {
                    var window = state.Windows[i];
                    if (!window.Active || window.Hidden || window.ChildId == 0) continue;
                    Check(window.ScrollMax.X <= 1 || window.ScrollbarX,
                        $"child horizontal overflow {window.ScrollMax.X} px in {name}");
                }
                var tables = state.Tables.Buf;
                for (int i = 0; i < tables.Size; i++)
                {
                    var table = tables[i];
                    if (table.LastFrameActive != state.FrameCount || table.Columns.Data == null) continue;
                    for (int j = 0; j < table.ColumnsCount; j++)
                    {
                        var col = table.Columns.Data[j];
                        if (col.IsEnabled == 0 || col.IsVisibleX == 0) continue;
                        float extent = Math.Max(col.ContentMaxXFrozen, col.ContentMaxXUnfrozen);
                        float excess = Math.Max(extent, col.ContentMaxXHeadersIdeal) - col.MaxX;
                        Check(excess <= 1, $"table {i} column {j} extends {excess} px beyond cell in {name}");
                    }
                }
            }

            var faces = new[] { 0, 0, 0, 0, 1, 2, 3 };
            Check(Loc.Codes.Select(LocalizedFonts.Face).SequenceEqual(faces), "locale face selection");
            foreach (var size in new Vector2[] { new(1000, 690), new(840, 585) })
            {
                io.DisplaySize = size;
                foreach (bool retainers in new[] { false, true })
                foreach (bool preview in new[] { false, true })
                {
                    var editor = Demo(retainers, preview);
                    foreach (var code in Loc.Codes)
                    {
                        string name = $"{code}-{(retainers ? "retainers" : "subs")}-{(preview ? "preview" : "edit")}";
                        if (size.X < 1000) name += "-small";
                        // Let ImGui finish tab transitions, column measurement and scrollbar allocation.
                        for (int i = 0; i < 4; i++) Frame(editor, code, preview);
                        Check(ImGui.GetDrawData().TotalVtxCount > 200, "native draw " + name);
                        Check(visibleTab == (retainers ? 1 : 0), "active tab " + name);
                        if (size.X == 1000 || code is "ja" or "de" or "fr")
                            Renderer.Snapshot(Path.Combine(output, name + ".png"), textures);
                        CheckLayout(name);
                    }
                }
            }
            io.DisplaySize = new(1000, 690);
            var next = Demo(false, false);
            var ships = next.Subs;
            Array.Fill(ships.Rules, Rule.Keep);
            ships.Rules[0] = new(Behavior.Level, Mode.Several, Active: true);
            for (int i = 0; i < 4; i++) Frame(next, "ja", false);
            Click(next, new(940, 371));
            var firstPlan = ships.Rules[0].Plan;
            Check(firstPlan is { Pending: true, Name: "OJ" } && firstPlan.Points.SequenceEqual([15u, 10u]) &&
                ships.Rules[0] is { EffectiveBehavior: Behavior.Route, Active: true, Mode: Mode.Several } &&
                ships.Rules.Skip(1).All(rule => rule == Rule.Keep), "next OJ in one slot only");
            Click(next, new(360, 373));
            Click(next, PlanChoice("全枠"));
            Click(next, new(940, 371));
            Check(ships.Rules.All(r => r.Plan == firstPlan) && ships.Rules[1].Active == null,
                "all slots share one plan, other settings unchanged");
            Renderer.Snapshot(Path.Combine(output, "ja-next-route.png"), textures);
            Click(next, new(100, 660));
            Check(ships.Review is { Length: 10 } && ships.Review.All(c => c.Required == firstPlan &&
                ships.Assignment(c.After, c.Required).Contains("溺没海  O > J")), "OJ visible on all ten preview rows");
            Renderer.Snapshot(Path.Combine(output, "ja-next-preview.png"), textures);
            foreach (var code in Loc.Codes)
            {
                for (int i = 0; i < 4; i++) Frame(next, code, false);
                CheckLayout(code + " new route");
            }
            ships.Cancel();
            Click(next, new(510, 371));
            Click(next, PlanChoice("Sea"));
            Click(next, new(940, 371));
            Check(ships.Rules.All(r => r.Plan!.Points.SequenceEqual([46u, 41u])), "same code on another map");
            Click(next, new(505, 371));
            Click(next, PlanChoice("溺没海"));
            void TypeRoute(string text)
            {
                Click(next, new(718, 370));
                io.AddKeyEvent(ImGuiKey.ModCtrl, true);
                io.AddKeyEvent(ImGuiKey.A, true);
                Frame(next, "ja", false);
                io.AddKeyEvent(ImGuiKey.A, false);
                io.AddKeyEvent(ImGuiKey.ModCtrl, false);
                Frame(next, "ja", false);
                foreach (char c in text) io.AddInputCharacter(c);
                Frame(next, "ja", false);
                Click(next, new(940, 371));
            }
            var prior = ships.Rules.ToArray();
            TypeRoute("OO");
            Check(prior.SequenceEqual(ships.Rules), "invalid typed route cannot overwrite the draft");
            TypeRoute("jo");
            Check(ships.Rules.All(r => r.Plan!.Points.SequenceEqual([10u, 15u])), "type a reverse route");
            TypeRoute("a-b");
            Check(ships.Rules.All(r => r.Plan == ships.Plans[0]), "typed input selects a matching saved route");

            var navigation = Demo(false, false);
            Array.Fill(navigation.Subs.Rules, Rule.Keep);
            for (int i = 0; i < 4; i++) Frame(navigation, "ja", false);
            Click(navigation, tabCenters[1]);
            Check(visibleTab == 1, "switch to retainers");
            Click(navigation, tabCenters[0]);
            Check(visibleTab == 0, "switch to submarines");
            Click(navigation, new(500, 145));
            Check(navigation.Subs.Rules.SequenceEqual(Rule.Example()), "apply preset to draft");
            Click(navigation, new(100, 660));
            var draft = navigation.Subs;
            Check(draft.Review?.Length > 0 && draft.Included.Count > 0, "open preview");
            var first = draft.Review!.First(c => c.Editable).Target;
            Click(navigation, new(20, 168));
            Check(!draft.Included.Contains(first), "exclude first change");
            Click(navigation, new(70, 646));
            Check(draft.Review == null && draft.Rules.SequenceEqual(Rule.Example()), "cancel preserves draft");
            ChoosePlan(navigation, draft, 1, "Discovery");
            ChoosePlan(navigation, draft, 3, "Reef");
            // Re-open an already populated field with a distinct font texture for plan names.
            gameFont = extraAtlas.AddFontDefault();
            extraAtlas.Build();
            extraAtlas.SetTexID(0, new ImTextureID((ulong)textures.Count + 1));
            ChoosePlan(navigation, draft, 3, "Trench");
            gameFont = FontProxy.Faces[0];
            Check(draft.Rules[0].EffectiveBehavior == Behavior.Unlock &&
                draft.Rules[2].EffectiveBehavior == Behavior.Route, "plan selection changes voyage behavior");
            Click(navigation, new(100, 660));
            Check(draft.Review is { Length: 10 } && draft.Review.All(change =>
                change.After is Ship ship && change.Target.Slot switch
                {
                    1 => ship.Behavior == Behavior.Unlock && ship.UnlockPlan == draft.Rules[0].Plan!.Id,
                    3 => ship.Behavior == Behavior.Route && ship.PointPlan == draft.Rules[2].Plan!.Id,
                    _ => ship.Behavior == Behavior.Level
                }), "voyage choices across three characters");
            Click(navigation, tabCenters[1]);
            var retainersDraft = navigation.Retainers;
            Array.Fill(retainersDraft.Rules, Rule.Keep);
            for (int i = 0; i < 3; i++) Frame(navigation, "ja", false);
            ChoosePlan(navigation, retainersDraft, 1, "Hunt");
            ChoosePlan(navigation, retainersDraft, 2, "Quick");
            Click(navigation, new(100, 660));
            Check(retainersDraft.Review is { Length: 6 } && retainersDraft.Review.All(change =>
                change.After is Retainer { Planner: true, Position: 0 } r &&
                change.Editable && r.PlanName == (change.Target.Slot == 1 ? "Hunt" : "Quick")), "per-slot plans in preview");

            Vector2 CopyButton()
            {
                var state = ImGui.GetCurrentContext();
                for (int i = 0; i < state.Tables.Buf.Size; i++)
                {
                    var table = state.Tables.Buf[i];
                    if (table.LastFrameActive != state.FrameCount || table.Columns.Data == null) continue;
                    Check(table.ColumnsCount == 3, "no subcommand columns");
                    Check(table.CurrentRow == 1, "one command after the header");
                    var copy = table.Columns.Data[2];
                    return new(copy.WorkMinX + 10, (table.RowPosY1 + table.RowPosY2) / 2);
                }
                throw new InvalidOperationException("Missing commands table.");
            }

            Click(navigation, tabCenters[2]);
            Check(visibleTab == 2, "switch to settings");
            Click(navigation, tabCenters[3]);
            foreach (var size in new Vector2[] { new(1000, 690), new(840, 585) })
            foreach (var code in Loc.Codes)
            {
                io.DisplaySize = size;
                io.AddMousePosEvent(0, 0);
                Clipboard.Clear();
                for (int i = 0; i < 4; i++) Frame(navigation, code, false);
                Check(Clipboard.Count == 0, "viewing commands does not copy " + code);
                Frame(navigation, code, false, captureCommands: true);
                Check(visibleTab == 3, "command tab keeps focus " + code);
                Check(tabNames.Skip(2).SequenceEqual(new[]
                {
                    Loc.Get(code, "Settings") + "###Settings",
                    StandardPluginCommands.Title(code) + "###PluginCommandReference",
                    StandardPluginInfo.Title(code) + "###DependencyInfo",
                    Loc.Get(code, "Language") + "###LanguageSettings",
                    Loc.Get(code, "Support") + "###Support"
                }), "localized tab order and IDs " + code);
                Check(Clipboard.Count == 1 && Clipboard[0].Contains("/fleetpresets") && Clipboard[0].Contains(Loc.Get(code, "Command")),
                    "rendered command description " + code);
                CheckLayout(code + " commands");
                if (size.X == 1000) Renderer.Snapshot(Path.Combine(output, code + "-commands.png"), textures);
                Clipboard.Clear();
                Click(navigation, CopyButton(), code);
                Check(Clipboard is ["/fleetpresets"] && visibleTab == 3, "copy exact slash command once " + code);
            }
        }
        finally
        {
            ImGui.DestroyContext(context);
            extraAtlas.Destroy();
            FontProxy.Release();
        }
        return checks;
    }
}
