using System.Text.Json;
using Roxyz0501.Dalamud.CommonUi;

namespace FleetPresets;

internal static class Loc
{
    // Additional glyphs used by the shared dependency table.
    public const string InfoGlyphs = "ÉÖäéü。きくけしすせたでなにはまみるをんイグプラン・件体作使依信入内再別利刷功効南単可启啟基報安導已开必态息情態所打指插操新无未本案機法済無状狀独獨理用确確立管能装裝要訊認认資赖重開需須가관그기내능니다단독동됨러로리미별보본불비사상설성수습안업없열용으은음인작정치태플필합확활";
    // Keep the resource columns in the canonical seven-language order.
    internal static readonly string[] Codes = ["ja", "en", "de", "fr", "ko", "zh-Hans", "zh-Hant"];
    internal static readonly IReadOnlyDictionary<string, string[]> Messages = Load();

    private static Dictionary<string, string[]> Load()
    {
        using var stream = typeof(Loc).Assembly.GetManifestResourceStream("FleetPresets.Locales.json")
            ?? throw new InvalidDataException("Missing Fleet Presets language resources.");
        return JsonSerializer.Deserialize<Dictionary<string, string[]>>(stream)
            ?? throw new InvalidDataException("Empty Fleet Presets language resources.");
    }

    public static string FontText => string.Concat(Messages.Values.SelectMany(row => row))
        + string.Concat(StandardPluginTabs.Languages.Select(lang => lang.SelfName))
        + string.Concat(Codes.Select(StandardPluginInfo.Title));

    public static InfoText SharedText(string key) => new(Get("en", key), Get("ja", key),
        Get("de", key), Get("fr", key), Get("ko", key), Get("zh-Hans", key), Get("zh-Hant", key));

    public static string Get(string? code, string key)
    {
        if (!Messages.TryGetValue(key, out var translations)) return key;
        int index = Array.IndexOf(Codes, code);
        if ((uint)index < translations.Length && !string.IsNullOrWhiteSpace(translations[index]))
            return translations[index];
        return translations.Length > 1 && !string.IsNullOrWhiteSpace(translations[1]) ? translations[1] : key;
    }
}
