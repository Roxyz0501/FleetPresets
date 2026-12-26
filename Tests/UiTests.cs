using System.Numerics;
using System.Reflection;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.ManagedFontAtlas;
using FleetPresets;
using Roxyz0501.Dalamud.CommonUi;

internal static unsafe class UiTests
{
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
        try
        {
            var io = ImGui.GetIO();
            io.IniFilename = null;
            io.DeltaTime = 1f / 60;
            io.ConfigInputTrickleEventQueue = false;
            var atlas = DispatchProxy.Create<IFontAtlas, FontProxy>();
            using var fonts = new LocalizedFonts(atlas, [Loc.InfoGlyphs]);
            io.Fonts.Build();
            Check(FontProxy.Faces.Count == 4, "CJK face count");
            var glyphs = (Loc.FontText + Loc.InfoGlyphs).Distinct().Where(c => !char.IsControl(c)).ToArray();
            foreach (var font in FontProxy.Faces)
                foreach (var c in glyphs)
                    Check(font.FindGlyphNoFallback(c) != null, $"missing glyph U+{(int)c:X4}");
            var textures = Renderer.ReadTextures();

            Vector2[] tabCenters = new Vector2[2];
            int visibleTab = -1;
            float tabOverflow = 0, contentOverflow = 0;
            void Frame(Editor editor, string code, bool showUnchanged)
            {
                string T(string key) => Loc.Get(code, key);
                ImGui.NewFrame();
                ImGui.SetNextWindowPos(Vector2.Zero);
                ImGui.SetNextWindowSize(io.DisplaySize);
                var gameFont = ImGui.GetFont();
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
                            StandardPluginInfo.Title(code), () => ImGui.TextUnformatted(T("ArPurpose")));
                        var bar = ImGui.GetCurrentContext().CurrentTabBar;
                        visibleTab = -1;
                        for (int i = 0; i < 2; i++)
                        {
                            var tab = bar.Tabs[i];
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

            void Click(Editor editor, Vector2 point)
            {
                void Draw() => Frame(editor, "ja", false);
                io.AddMousePosEvent(point.X, point.Y);
                Draw();
                io.AddMouseButtonEvent(0, true);
                Draw();
                io.AddMouseButtonEvent(0, false);
                Draw();
                Draw();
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
        }
        finally
        {
            ImGui.DestroyContext(context);
            FontProxy.Release();
        }
        return checks;
    }
}
