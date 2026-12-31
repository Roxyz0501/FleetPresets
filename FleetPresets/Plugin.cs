using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.Command;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using Roxyz0501.Dalamud.CommonUi;

namespace FleetPresets;

public sealed class Plugin : IDalamudPlugin
{
    private const string Command = "/fleetpresets";
    private readonly IDalamudPluginInterface pi;
    private readonly ICommandManager commands;
    private readonly IFramework framework;
    private readonly IClientState client;
    private readonly IChatGui chat;
    private readonly IPluginLog log;
    private readonly SettingsStore settings;
    private readonly LocalizedFonts fonts;
    private readonly StandardPluginInfo info;
    private readonly StandardPluginCommands commandsTab = CreateCommands();
    private readonly CommandInfo commandInfo;
    private readonly AutoRetainerClient api;
    private readonly Lazy<RouteBook> routes;
    private readonly CancellationTokenRegistration shutdown, unloading;
    private readonly object lifecycle = new();
    private Editor editor = new();
    private bool open, disposed;
    private volatile bool stopping;
    private int drawErrors;
    private string notice = "";
    private string Code => settings.Value.Language;
    private string T(string key) => Loc.Get(Code, key);

    public Plugin(IDalamudPluginInterface pi, ICommandManager commands, IFramework framework,
        IClientState client, IChatGui chat, IGameLifecycle lifetime, IPluginLog log, IDataManager data)
    {
        this.pi = pi;
        this.commands = commands;
        this.framework = framework;
        this.client = client;
        this.chat = chat;
        this.log = log;
        api = new(pi);
        routes = new(() =>
        {
            try { return RouteBook.Load(data); }
            catch (Exception ex)
            {
                log.Warning("Fleet Presets route data unavailable ({Kind})", ex.GetType().Name);
                return RouteBook.Empty;
            }
        });
        settings = new SettingsStore(pi.ConfigFile.FullName, () => client.ClientLanguage.ToString(),
            () => pi.UiLanguage, (key, ex) => log.Warning("Fleet Presets {Status} ({Kind})", key, ex?.GetType().Name ?? key));
        fonts = new(pi.UiBuilder.FontAtlas, [Loc.InfoGlyphs, .. Loc.Codes.Select(commandsTab.GetFontText)]);
        info = new StandardPluginInfo(new PluginDependency("AutoRetainer", "AutoRetainer", true,
            Loc.SharedText("ArPurpose")));
        commandInfo = new CommandInfo(OnCommand) { HelpMessage = T("Command") };
        if (!commands.AddHandler(Command, commandInfo))
        {
            fonts.Dispose();
            settings.Dispose();
            throw new InvalidOperationException("Fleet Presets command already registered.");
        }
        framework.Update += Update;
        client.Logout += Logout;
        pi.UiBuilder.Draw += Draw;
        pi.UiBuilder.OpenMainUi += Open;
        pi.UiBuilder.OpenConfigUi += Open;
        shutdown = lifetime.GameShuttingDownToken.Register(Shutdown);
        unloading = lifetime.DalamudUnloadingToken.Register(Shutdown);
    }

    internal static StandardPluginCommands CreateCommands() =>
        new(new PluginCommand(Command, Loc.SharedText("Command")));

    private void OnCommand(string command, string args)
    {
        if (open) Close();
        else Open();
    }

    private void Open()
    {
        editor.Subs.Book = routes.Value;
        drawErrors = 0;
        open = true;
    }

    private void Close()
    {
        open = false;
        editor.Cancel();
    }

    private void Logout(int type, int code)
    {
        Close();
        editor = new();
        settings.Flush();
    }

    private void Update(IFramework _)
    {
        if (stopping) return;
        settings.Tick();
        if (notice != settings.Notice)
        {
            notice = settings.Notice;
            if (notice != "") chat.Print(T(notice), "Fleet Presets");
        }
        if (open) editor.Tick(api);
    }

    private void Draw()
    {
        if (!open || stopping) return;
        try
        {
            var gameFont = ImGui.GetFont();
            using var font = fonts.Push(Code);
            ImGui.SetNextWindowSize(new(1000, 690), ImGuiCond.FirstUseEver);
            ImGui.SetNextWindowSizeConstraints(new(840, 585), new(float.MaxValue));
            var visible = ImGui.Begin("Fleet Presets###FleetPresets", ref open);
            try
            {
                if (visible && ImGui.BeginTabBar("###FleetPresetsTabs"))
                {
                    try
                    {
                        editor.Draw(Code, settings.Value.ShowUnchanged, gameFont);
                        StandardPluginTabs.DrawStandardTrailingTabs(
                            T("Settings"), "Settings", DrawSettings,
                            T("Language"), DrawLanguage, T("Support"), DrawSupport,
                            StandardPluginInfo.Title(Code), DrawInfo,
                            commandsLabel: StandardPluginCommands.Title(Code), drawCommands: DrawCommands);
                    }
                    finally { ImGui.EndTabBar(); }
                }
            }
            finally { ImGui.End(); }
            if (!open) Close();
            drawErrors = 0;
        }
        catch (Exception ex)
        {
            if (++drawErrors == 1) log.Warning("Fleet Presets draw failed ({Kind})", ex.GetType().Name);
            if (drawErrors < 3) return;
            Close();
            chat.Print(T("DrawError"), "Fleet Presets");
        }
    }

    private void DrawSettings()
    {
        bool show = settings.Value.ShowUnchanged;
        ImGui.BeginDisabled(settings.IsReadOnly);
        if (ImGui.Checkbox(T("ShowUnchanged") + "###Unchanged", ref show))
            settings.Value = settings.Value with { ShowUnchanged = show };
        ImGui.EndDisabled();
        ImGui.Spacing();
        ImGui.TextWrapped(T("IdleHint"));
        if (settings.Notice == "") return;
        ImGui.Separator();
        ImGui.TextWrapped(T(settings.Notice));
        if (settings.Notice is "ConfigLoadFailed" or "ConfigSaveFailed" or "ConfigSaveStopped" &&
            ImGui.Button(T("Retry") + "###Retry"))
        {
            settings.Retry();
            commandInfo.HelpMessage = T("Command");
        }
    }

    private void DrawLanguage()
    {
        ImGui.BeginDisabled(settings.IsReadOnly);
        var next = StandardPluginTabs.DrawLanguageSelector(T("Language"), T("LanguageHelp"), Code);
        ImGui.EndDisabled();
        if (next == null) return;
        settings.Value = settings.Value with { Language = next };
        commandInfo.HelpMessage = T("Command");
    }

    private void DrawSupport() => StandardPluginTabs.DrawSupportContent(
        T("SupportHeading"), T("SupportBody"), T("Recipient"), T("SupportButton"));
    private void DrawInfo() => info.Draw(pi, Code);
    private void DrawCommands() => commandsTab.Draw(Code);

    private void Shutdown()
    {
        lock (lifecycle)
        {
            if (stopping) return;
            stopping = true;
            framework.Update -= Update;
            client.Logout -= Logout;
            pi.UiBuilder.Draw -= Draw;
            pi.UiBuilder.OpenMainUi -= Open;
            pi.UiBuilder.OpenConfigUi -= Open;
            commands.RemoveHandler(Command);
            settings.Dispose();
        }
    }

    public void Dispose()
    {
        if (disposed) return;
        shutdown.Dispose();
        unloading.Dispose();
        Shutdown();
        fonts.Dispose();
        disposed = true;
    }
}
