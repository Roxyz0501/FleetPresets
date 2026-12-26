namespace FleetPresets;

internal static class Languages
{
    public static string Resolve(string? saved, Func<string?> game, Func<string?> ui)
        => Normalize(saved) ?? Read(game) ?? Read(ui) ?? "en";

    private static string? Read(Func<string?> get)
    {
        try { return Normalize(get()); }
        catch (Exception) { return null; } // Service may be unavailable during startup.
    }

    public static string? Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var code = value.Trim().Replace('_', '-').ToLowerInvariant();
        // IClientState.ClientLanguage enum names and existing English/Japanese settings.
        switch (code)
        {
            case "japanese": return "ja";
            case "english": return "en";
            case "german": return "de";
            case "french": return "fr";
        }

        var parts = code.Split('-');
        if (parts.Any(part => part.Length == 0)) return null;
        if (parts[0] != "zh")
            return parts[0] is "ja" or "en" or "de" or "fr" or "ko" ? parts[0] : null;
        if (parts.Contains("hans")) return "zh-Hans";
        if (parts.Contains("hant")) return "zh-Hant";
        return parts.ElementAtOrDefault(1) switch
        {
            "cn" or "sg" => "zh-Hans",
            "tw" or "hk" or "mo" => "zh-Hant",
            _ => null
        };
    }
}
