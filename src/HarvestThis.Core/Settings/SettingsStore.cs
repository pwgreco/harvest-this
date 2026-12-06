using System.Text.Json;
using System.Text.Json.Serialization;
using HarvestThis.Core.Scheduling;

namespace HarvestThis.Core.Settings;

public enum SettingsLoadStatus
{
    /// <summary>Loaded from the file.</summary>
    Ok,

    /// <summary>No file yet (first run): defaults.</summary>
    Missing,

    /// <summary>The file was unparseable and was set aside as settings.json.bad; defaults returned.</summary>
    Corrupt,

    /// <summary>The file couldn't be read (locked, denied) or is from a newer version; defaults returned and it must not be overwritten.</summary>
    Unreadable,
}

public sealed record SettingsLoadResult(AppSettings Settings, SettingsLoadStatus Status)
{
    /// <summary>True when the result is a fallback, not the user's real choices.</summary>
    public bool IsFallback => Status is SettingsLoadStatus.Corrupt or SettingsLoadStatus.Unreadable;

    /// <summary>False when saving would overwrite a file we couldn't read.</summary>
    public bool CanSave => Status != SettingsLoadStatus.Unreadable;
}

/// <summary>
/// Loads and saves <see cref="AppSettings"/> as JSON. Never throws on a bad file. A missing file
/// gives defaults. A corrupt one is set aside as settings.json.bad. An unreadable or newer-version
/// file is left alone and reported, so the caller can avoid overwriting it. Writes are durable and
/// atomic: flushed to disk, then the temp file replaces the original.
/// </summary>
public sealed class SettingsStore(string path)
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Converters = { new LenientEnumConverter<Intensity>(Intensity.Medium) },
        AllowTrailingCommas = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
    };

    public string Path { get; } = path;

    /// <summary>The default location: %APPDATA%\harvest-this\settings.json.</summary>
    public static string DefaultPath() => System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "harvest-this", "settings.json");

    public SettingsLoadResult Load()
    {
        if (!File.Exists(Path))
        {
            return new SettingsLoadResult(new AppSettings(), SettingsLoadStatus.Missing);
        }

        string text;
        try
        {
            text = File.ReadAllText(Path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new SettingsLoadResult(new AppSettings(), SettingsLoadStatus.Unreadable);
        }

        try
        {
            var settings = JsonSerializer.Deserialize<AppSettings>(text, Json) ?? new AppSettings();
            if (settings.SchemaVersion > AppSettings.CurrentSchemaVersion)
            {
                return new SettingsLoadResult(new AppSettings(), SettingsLoadStatus.Unreadable);
            }

            return new SettingsLoadResult(settings.Sanitized(), SettingsLoadStatus.Ok);
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or ArgumentException)
        {
            SetAside();
            return new SettingsLoadResult(new AppSettings(), SettingsLoadStatus.Corrupt);
        }
    }

    public void Save(AppSettings settings)
    {
        var dir = System.IO.Path.GetDirectoryName(Path);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var temp = Path + ".tmp";
        var bytes = JsonSerializer.SerializeToUtf8Bytes(settings.Sanitized(), Json);
        using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            stream.Write(bytes);
            stream.Flush(flushToDisk: true); // so a power cut can't leave an empty file after the rename
        }

        for (var attempt = 1; ; attempt++)
        {
            try
            {
                File.Move(temp, Path, overwrite: true);
                return;
            }
            catch (IOException) when (attempt < 3)
            {
                Thread.Sleep(100 * attempt); // antivirus or backup tools briefly holding the file
            }
        }
    }

    private void SetAside()
    {
        try
        {
            File.Move(Path, Path + ".bad", overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best effort only.
        }
    }

    /// <summary>Enum as a string; unknown names or numbers read as a fallback instead of failing the file.</summary>
    private sealed class LenientEnumConverter<T>(T fallback) : JsonConverter<T>
        where T : struct, Enum
    {
        public override T Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.String &&
                Enum.TryParse<T>(reader.GetString(), ignoreCase: true, out var parsed) &&
                Enum.IsDefined(parsed) &&
                !int.TryParse(reader.GetString(), out _))
            {
                return parsed;
            }

            if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out var number))
            {
                var value = (T)Enum.ToObject(typeof(T), number);
                return Enum.IsDefined(value) ? value : fallback;
            }

            reader.Skip();
            return fallback;
        }

        public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options) =>
            writer.WriteStringValue(value.ToString());
    }
}
