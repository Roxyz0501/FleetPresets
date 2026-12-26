using System.Text.Json;
using FleetPresets;

internal static class StorageTests
{
    public static int Run()
    {
        var checks = 0;
        void Check(bool ok, string name)
        {
            if (!ok) throw new InvalidOperationException("Storage test failed: " + name);
            checks++;
        }

        (string? Source, string? Expected)[] cases =
        [
            ("Japanese","ja"), ("English","en"), ("German","de"), ("French","fr"),
            ("JA_jp","ja"), ("en-us","en"), (" de_DE ","de"), ("fr-fr","fr"), ("ko-KR","ko"),
            ("zh_CN","zh-Hans"), ("zh-SG","zh-Hans"), ("zh-tw","zh-Hant"), ("zh-hk","zh-Hant"),
            ("zh_MO","zh-Hant"), ("zh_HaNs_TW","zh-Hans"), ("zh-HANT-cn","zh-Hant"),
            (null,null), ("",null), ("auto",null), ("zh",null), ("zh-ZZ",null), ("ru",null),
        ];
        foreach (var pair in cases)
            Check(Languages.Normalize(pair.Source) == pair.Expected, "normalize " + pair.Source);
        int reads = 0;
        string Fail() { reads++; throw new InvalidOperationException(); }
        Check(Languages.Resolve("ko", Fail, Fail) == "ko" && reads == 0, "saved value short-circuits services");
        Check(Languages.Resolve(null, () => "Japanese", Fail) == "ja" && reads == 0, "game before UI");
        Check(Languages.Resolve("auto", Fail, () => "zh-TW") == "zh-Hant" && reads == 1, "UI fallback");
        Check(Languages.Resolve("zh", () => "99", () => "de") == "de", "unsupported game");
        Check(Languages.Resolve(null, Fail, Fail) == "en" && reads == 3, "English fallback");

        var root = Path.Combine(AppContext.BaseDirectory, "storage-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var path = Path.Combine(root, "config.json");
        string[] Backups() => Directory.GetFiles(root, "config.json.bak.*").OrderDescending(StringComparer.Ordinal).ToArray();
        static Preferences Read(string file) => JsonSerializer.Deserialize<Preferences>(File.ReadAllBytes(file))!;
        static string Game() => "Japanese";
        static string Ui() => "en";

        long now = 0;
        Action? duringWrite = null;
        using var store = new SettingsStore(path, Game, Ui, clock: () => now, beforeCommit: () => duringWrite?.Invoke());
        Check(store.Value == new Preferences("ja") && !File.Exists(path), "defaults and deferred initial language");
        store.Value = new("Auto", true);
        Check(store.Value.Language == "ja", "auto selection rejected");
        for (var i = 0; i < 101; i++) store.Value = new("fr", i % 2 == 0);
        now = 59_999;
        store.Tick();
        Check(store.Attempts == 0 && store.Value == new Preferences("fr", true), "immediate UI, no eager writes");
        now++;
        store.Tick();
        Check(store.Writes == 1 && Read(path) == new Preferences("fr", true), "101 edits coalesced after 60 seconds");
        var firstBytes = new FileInfo(path).Length;
        Check(store.LogicalBytes == firstBytes, "first write logical bytes");
        store.Value = new("de");
        store.Value = new("fr", true);
        for (var i = 0; i < 4; i++) { now += 60_000; store.Tick(); }
        Check(store.Attempts == 1 && Backups().Length == 0, "reverted edit and idle periods");

        store.Value = new("en", true);
        store.Flush();
        store.Flush();
        Check(store.Writes == 2 && Read(path).Language == "en", "logout flush coalescing");
        duringWrite = () =>
        {
            store.Value = new("ko", true);
            store.Flush();
        };
        store.Value = new("de", true);
        store.Flush();
        duringWrite = null;
        Check(store.Writes == 3 && Read(path).Language == "de" && store.Value.Language == "ko", "edit during save");
        Parallel.For(0, 16, _ => store.Flush());
        Check(store.Writes == 4 && Read(path).Language == "ko", "single writer and pending edit preserved");
        store.Value = new("fr", true);
        store.Flush();
        store.Value = new("ja", true);
        store.Dispose();
        Check(store.Writes == 6 && Read(path).Language == "ja", "shutdown flush");
        store.Value = new("en");
        now += 60_000;
        store.Tick();
        store.Retry();
        store.Flush();
        store.Dispose();
        Check(store.Writes == 6 && store.Value.Language == "ja", "nothing accepted after shutdown");
        Check(Backups().Select(file => Read(file).Language).SequenceEqual(["fr", "ko", "de"]), "three prior commits");
        Check(store.LogicalBytes == firstBytes * 6, "logical bytes for equal-size commits");
        using (var restart = new SettingsStore(path, Fail, Fail))
            Check(restart.Writes == 0 && restart.Value == new Preferences("ja", true) && reads == 3, "valid primary wins");

        File.WriteAllText(path, "{");
        File.WriteAllText(Backups()[0], """{"Version":1,"ShowUnchanged":2}""");
        using var recovered = new SettingsStore(path, Game, Ui);
        Check(recovered.Notice == "ConfigRecovered" && recovered.Writes == 1 && Read(path).Language == "ko",
            "restore newest valid generation");
        Check(File.ReadAllText(Directory.GetFiles(root, "config.json.corrupt.*").Single()) == "{" &&
            Backups().Length == 3, "damaged primary quarantined, no rotation on recovery");
        var notices = new List<string>();
        bool fault = true;
        using var blocked = new SettingsStore(path, Game, Ui, (key, _) => notices.Add(key), () => now, () =>
        {
            if (fault) File.WriteAllText(Directory.GetFiles(root, "config.json.tmp.*").Single(), "broken");
        });
        var prior = Backups();
        blocked.Value = new("fr", true);
        for (var i = 0; i < 10; i++) { now += 60_000; blocked.Tick(); }
        Check(blocked.Attempts == 3 && blocked.Writes == 0 && blocked.Notice == "ConfigSaveStopped", "bounded failures");
        Check(notices.SequenceEqual(["ConfigSaveFailed", "ConfigSaveStopped"]), "deduplicated notices");
        Check(Read(path).Language == "ko" && prior.SequenceEqual(Backups()) &&
            !Directory.EnumerateFiles(root, "*.tmp.*").Any(), "no rotation on invalid stage");
        fault = false;
        blocked.Retry();
        Check(blocked.Writes == 1 && blocked.Notice == "" && Read(path).Language == "fr", "manual retry");
        using (var locked = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            using var retry = new SettingsStore(path, Game, Ui);
            retry.Value = new("zh-Hant");
            retry.Flush();
            Check(retry.IsReadOnly && retry.Notice == "ConfigLoadFailed" && retry.Attempts == 0, "load error protects file");
            locked.Dispose();
            retry.Retry();
            Check(!retry.IsReadOnly && retry.Value.Language == "fr" && retry.Writes == 0, "retry locked file");
        }

        const string newer = """{"Version":2}""";
        File.WriteAllText(path, newer);
        using var future = new SettingsStore(path, Game, Ui);
        future.Value = new("fr");
        future.Retry();
        future.Dispose();
        Check(future.Notice == "ConfigUnsupported" && future.Writes == 0 && File.ReadAllText(path) == newer,
            "future version protected even with valid older backups");
        var other = Path.Combine(root, "other.json");
        File.WriteAllText(other, """{"Version":1,"Language":7,"ShowUnchanged":true}""");
        using (var language = new SettingsStore(other, Game, Ui))
            Check(language.Value == new Preferences("ja", true), "bad language does not erase settings");
        Check(Read(other) == new Preferences("ja", true), "language repair persisted");
        foreach (var code in new[] { "ja", "en", "de", "fr", "ko", "zh-Hans", "zh-Hant" })
        {
            using (var manual = new SettingsStore(other, Game, Ui)) manual.Value = new(code, true);
            using var reload = new SettingsStore(other, Fail, Fail);
            Check(reload.Value.Language == code && reads == 3, "manual selection persists: " + code);
        }
        var damagedPath = Path.Combine(root, "broken.json");
        File.WriteAllText(damagedPath, "[]");
        using var damaged = new SettingsStore(damagedPath, Game, Ui);
        Check(damaged.Notice == "ConfigDamaged" && damaged.Value == new Preferences("ja"), "no usable backup");
        Console.WriteLine($"Configuration: {checks} checks. Idle 0 writes, 101 edits -> 1 commit / {firstBytes} bytes. " +
            $"Normal sequence {store.Writes} commits / {store.LogicalBytes} logical bytes. " +
            $"Recovery {recovered.Writes} / {recovered.LogicalBytes}. Faults and retry {blocked.Attempts} attempts / " +
            $"{blocked.Writes} commits / {blocked.LogicalBytes} logical staged bytes.");
        return checks;
    }
}
