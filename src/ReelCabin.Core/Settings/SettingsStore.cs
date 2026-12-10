using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ReelCabin.Core.Settings;

/// <summary>The settings file exists but could not be read (another program holds it, or access is denied).</summary>
public sealed class SettingsUnreadableException(string message, Exception inner) : IOException(message, inner);

/// <summary>What <see cref="SettingsStore.TryLoad"/> found, for a caller that can't treat every failure as defaults.</summary>
public abstract record SettingsReadResult
{
    public sealed record Ok(AppSettings Settings) : SettingsReadResult;

    /// <summary>
    /// The file was there and could not be understood, so the settings are the defaults. Nothing reads it back, but a
    /// person can: it was moved aside to <paramref name="KeptAs"/>.
    /// </summary>
    public sealed record Corrupt(string KeptAs) : SettingsReadResult;

    public sealed record Missing : SettingsReadResult;

    /// <summary>The file exists but another program holds it or access is denied, so what it says is unknown.</summary>
    public sealed record Unreadable : SettingsReadResult;
}

/// <summary>
/// Reads and writes settings.json. <see cref="Load"/> yields default settings for a missing, corrupt or unreadable
/// file. Changes go through <see cref="Update"/>, which refuses to write over a file it could not read, so a
/// passing lock can't wipe the saved key. A corrupt file is moved aside as settings.json.bad before anything can
/// write over it, and <see cref="CorruptKept"/> says so.
/// </summary>
public sealed class SettingsStore(string path)
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly object _gate = new();

    public event Action<AppSettings>? Changed;

    /// <summary>
    /// A corrupt settings file was moved aside and the settings are the defaults now: the argument is where the file is
    /// kept. Raised on the thread that read the file, outside the lock.
    /// </summary>
    public event Action<string>? CorruptKept;

    public AppSettings Load()
    {
        string? kept;
        AppSettings settings;
        lock (_gate)
        {
            try
            {
                settings = Read(out kept);
            }
            catch (SettingsUnreadableException)
            {
                return new AppSettings();
            }
        }

        ReportKept(kept);
        return settings;
    }

    /// <summary>Like <see cref="Load"/>, for startup, where a file that can't be read must not pass for one that isn't there.</summary>
    public SettingsReadResult TryLoad()
    {
        string? kept;
        AppSettings settings;
        lock (_gate)
        {
            try
            {
                if (!File.Exists(path)) return new SettingsReadResult.Missing();

                settings = Read(out kept);
            }
            catch (SettingsUnreadableException)
            {
                return new SettingsReadResult.Unreadable();
            }
        }

        ReportKept(kept);
        return kept is null ? new SettingsReadResult.Ok(settings) : new SettingsReadResult.Corrupt(kept);
    }

    /// <summary>
    /// Reads the file, applies <paramref name="change"/> and saves the result, under one lock. A corrupt file counts
    /// as defaults once it is moved aside. A file that can't be read, or a corrupt one that can't be moved, throws
    /// <see cref="SettingsUnreadableException"/> and nothing is written.
    /// </summary>
    public void Update(Func<AppSettings, AppSettings> change)
    {
        AppSettings saved;
        string? kept;
        lock (_gate)
        {
            saved = change(Read(out kept));
            Write(saved);
        }

        ReportKept(kept);
        Changed?.Invoke(saved);
    }

    public void Save(AppSettings settings)
    {
        lock (_gate) Write(settings);

        Changed?.Invoke(settings);
    }

    private void ReportKept(string? kept)
    {
        if (kept is not null) CorruptKept?.Invoke(kept);
    }

    // Called with _gate held. kept is where a corrupt file went, or null.
    private AppSettings Read(out string? kept)
    {
        kept = null;
        try
        {
            if (!File.Exists(path)) return new AppSettings();

            try
            {
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path), Options) ?? new AppSettings();
            }
            catch (JsonException)
            {
                // Out of the way before the defaults can be saved over it: the keys in it can still be read by eye.
                kept = MoveAside();
                return new AppSettings();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new SettingsUnreadableException(ex.Message, ex);
        }
    }

    // settings.json.bad, or settings.json.2.bad and so on when earlier ones are still there.
    private string MoveAside()
    {
        var target = path + ".bad";
        for (var n = 2; File.Exists(target); n++) target = string.Create(CultureInfo.InvariantCulture, $"{path}.{n}.bad");

        File.Move(path, target);
        return target;
    }

    // Called with _gate held. Writes beside the target and swaps, so a crash never leaves a half-written file.
    private void Write(AppSettings settings)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(settings, Options));
        File.Move(temp, path, overwrite: true);
    }
}
