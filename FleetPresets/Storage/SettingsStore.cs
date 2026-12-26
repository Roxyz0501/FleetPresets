using System.Globalization;
using System.Text.Json;

namespace FleetPresets;

// Persist only plugin preferences. AutoRetainer data and pending changes stay out of this file.
internal sealed record Preferences(string Language, bool ShowUnchanged = false)
{
    public int Version => 1;
}

internal sealed class SettingsStore : IDisposable
{
    private enum State { Missing, Damaged, Unsupported, Valid }
    private const int Interval = 60_000;
    private readonly object gate = new();
    private readonly string path;
    private readonly Func<string?> game, ui;
    private readonly Func<long> clock;
    private readonly Action<string, Exception?>? report;
    private readonly Action? beforeCommit;
    private long nextCheck;
    private Preferences value = new("en");
    private Preferences? saved;
    private bool disposed, writing;
    private int failures;

    public string Notice { get; private set; } = "";
    public bool IsReadOnly => Notice is "ConfigUnsupported" or "ConfigLoadFailed";
    public Preferences Value
    {
        get => value;
        set
        {
            lock (gate)
            {
                if (disposed || IsReadOnly || Languages.Normalize(value.Language) is not { } code) return;
                this.value = code == value.Language ? value : value with { Language = code };
            }
        }
    }

    internal int Attempts { get; private set; }
    internal int Writes { get; private set; }
    internal long LogicalBytes { get; private set; }

    public SettingsStore(string path, Func<string?> game, Func<string?> ui,
        Action<string, Exception?>? report = null, Func<long>? clock = null, Action? beforeCommit = null)
    {
        this.path = Path.GetFullPath(path);
        this.game = game;
        this.ui = ui;
        this.report = report;
        this.clock = clock ?? (() => Environment.TickCount64);
        this.beforeCommit = beforeCommit;
        nextCheck = this.clock() + Interval;
        Load();
    }

    private void Notify(string key, Exception? ex = null)
    {
        Notice = key;
        report?.Invoke(key, ex);
    }

    private static State Read(string file, out Preferences settings)
    {
        settings = new("");
        try
        {
            using var input = File.OpenRead(file);
            if (input.Length > 16 * 1024) return State.Damaged;
            using var doc = JsonDocument.Parse(input, new JsonDocumentOptions { AllowDuplicateProperties = false });
            var json = doc.RootElement;
            var version = json.GetProperty("Version").GetInt32();
            if (version > 1) return State.Unsupported;
            if (version != 1) return State.Damaged;
            var language = json.TryGetProperty("Language", out var lang) && lang.ValueKind == JsonValueKind.String
                ? lang.GetString() : null;
            settings = new(language ?? "", json.GetProperty("ShowUnchanged").GetBoolean());
            return State.Valid;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return State.Missing; }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException or KeyNotFoundException)
        { return State.Damaged; }
    }

    private string[] Backups()
    {
        var prefix = path + ".bak.";
        try
        {
            return Directory.GetFiles(Path.GetDirectoryName(path)!, Path.GetFileName(prefix) + "*")
                .Where(f => f.Length == prefix.Length + 19 && long.TryParse(f.AsSpan(prefix.Length),
                    NumberStyles.None, CultureInfo.InvariantCulture, out _))
                .OrderDescending(StringComparer.Ordinal).ToArray();
        }
        catch (DirectoryNotFoundException) { return []; }
    }

    private void Load()
    {
        try
        {
            var state = Read(path, out var primary);
            if (state == State.Valid)
            {
                saved = primary;
                value = primary with { Language = Languages.Resolve(primary.Language, game, ui) };
                return;
            }
            if (state == State.Unsupported)
            {
                value = new(Languages.Resolve(null, game, ui));
                Notify("ConfigUnsupported");
                return;
            }
            foreach (var backup in Backups())
            {
                if (Read(backup, out var previous) != State.Valid) continue;
                value = previous with { Language = Languages.Resolve(previous.Language, game, ui) };
                Notify("ConfigRecovered");
                Flush();
                return;
            }
            value = new(Languages.Resolve(null, game, ui));
            if (state == State.Damaged) Notify("ConfigDamaged");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A locked or inaccessible file must never be replaced with defaults.
            value = new(Languages.Resolve(null, game, ui));
            Notify("ConfigLoadFailed", ex);
        }
    }

    public void Tick()
    {
        var now = clock();
        if (now < Volatile.Read(ref nextCheck)) return;
        lock (gate)
        {
            if (disposed || now < nextCheck) return;
            Volatile.Write(ref nextCheck, now + Interval);
            Flush();
        }
    }

    public void Retry()
    {
        lock (gate)
        {
            if (disposed || writing || Notice == "ConfigUnsupported") return;
            failures = 0;
            if (Notice == "ConfigLoadFailed")
            {
                Notice = "";
                Load();
            }
            else Flush();
        }
    }

    public void Flush()
    {
        lock (gate)
        {
            if (disposed || writing || IsReadOnly || failures >= 3) return;
            var snapshot = value;
            if (snapshot != saved)
            {
                writing = true;
                try
                {
                    Attempts++;
                    Commit(snapshot);
                    saved = snapshot; // A later edit remains distinct even if made during the commit.
                    Writes++;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    failures++;
                    if (failures == 1) Notify("ConfigSaveFailed", ex);
                    if (failures == 3) Notify("ConfigSaveStopped", ex);
                    return;
                }
                finally { writing = false; }
            }
            failures = 0;
            if (Notice is "ConfigSaveFailed" or "ConfigSaveStopped") Notice = "";
        }
    }

    private void Commit(Preferences snapshot)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp." + Guid.NewGuid().ToString("N");
        try
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(snapshot);
            using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                output.Write(bytes);
                LogicalBytes += bytes.Length;
                output.Flush(true);
            }
            beforeCommit?.Invoke();
            if (Read(temp, out var staged) != State.Valid || staged != snapshot)
                throw new IOException("Preference verification failed.");

            var current = Read(path, out var existing);
            if (current == State.Missing) File.Move(temp, path);
            else if (current == State.Damaged)
                File.Replace(temp, path, path + ".corrupt." + Guid.NewGuid().ToString("N"));
            else if (current == State.Unsupported || (saved == null && existing != snapshot))
                throw new IOException("Another configuration was found during save.");
            else if (existing != snapshot)
            {
                var backups = Backups();
                var last = backups.Length == 0 ? 0 : long.Parse(backups[0].AsSpan(path.Length + 5), CultureInfo.InvariantCulture);
                if (last == long.MaxValue) throw new IOException("Backup sequence exhausted.");
                var id = Math.Max(last + 1, DateTime.UtcNow.Ticks).ToString("D19", CultureInfo.InvariantCulture);
                File.Replace(temp, path, path + ".bak." + id);
                // Remove only surplus valid generations after a successful atomic replacement.
                int retained = 1;
                foreach (var file in backups)
                {
                    try { if (Read(file, out _) == State.Valid && ++retained > 3) File.Delete(file); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* Next save retries cleanup. */ }
                }
            }
        }
        finally
        {
            try { File.Delete(temp); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            Flush();
            disposed = true;
        }
    }
}
