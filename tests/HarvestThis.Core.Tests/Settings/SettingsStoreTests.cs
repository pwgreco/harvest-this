using HarvestThis.Core.Scheduling;
using HarvestThis.Core.Settings;

namespace HarvestThis.Core.Tests.Settings;

public sealed class SettingsStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "harvest-this-tests", Guid.NewGuid().ToString("N"));

    private string FilePath => Path.Combine(_dir, "sub", "settings.json");

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    private void WriteFile(string json)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, json);
    }

    [Fact]
    public void Missing_file_gives_defaults()
    {
        var result = new SettingsStore(FilePath).Load();
        Assert.Equal(SettingsLoadStatus.Missing, result.Status);
        Assert.False(result.IsFallback);
        Assert.True(result.CanSave);
        Assert.False(result.Settings.StartWithWindows);
        Assert.Equal(["search", "browse", "dns"], result.Settings.EnabledModules);
    }

    [Fact]
    public void Round_trips_and_creates_the_directory()
    {
        var store = new SettingsStore(FilePath);
        store.Save(new AppSettings
        {
            Intensity = Intensity.High,
            ActiveStartHour = 9,
            ActiveEndHour = 1,
            StartWithWindows = true,
            Paused = true,
            EnabledModules = ["search"],
        });

        var result = store.Load();
        Assert.Equal(SettingsLoadStatus.Ok, result.Status);
        var loaded = result.Settings;
        Assert.Equal(Intensity.High, loaded.Intensity);
        Assert.Equal((9, 1), (loaded.ActiveStartHour, loaded.ActiveEndHour));
        Assert.True(loaded.StartWithWindows);
        Assert.True(loaded.Paused);
        Assert.False(File.Exists(FilePath + ".tmp"));
        Assert.Contains("\"intensity\": \"High\"", File.ReadAllText(FilePath), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("")]
    [InlineData("""{ "paused": "true" }""")]
    public void Corrupt_file_is_set_aside_and_reported(string json)
    {
        WriteFile(json);
        var result = new SettingsStore(FilePath).Load();
        Assert.Equal(SettingsLoadStatus.Corrupt, result.Status);
        Assert.True(result.IsFallback);
        Assert.True(File.Exists(FilePath + ".bad"));
        Assert.False(File.Exists(FilePath));
    }

    [Fact]
    public void Newer_schema_is_left_alone_and_not_saveable()
    {
        WriteFile("""{ "schemaVersion": 99, "intensity": "Low" }""");
        var result = new SettingsStore(FilePath).Load();
        Assert.Equal(SettingsLoadStatus.Unreadable, result.Status);
        Assert.False(result.CanSave);
        Assert.True(File.Exists(FilePath));
    }

    [Fact]
    public void Out_of_range_and_unknown_values_are_sanitized_without_losing_the_rest()
    {
        WriteFile("""
            {
              // comments and trailing commas are tolerated
              "intensity": "Ludicrous",
              "ActiveStartHour": 9,
              "activeEndHour": -3,
              "enabledModules": [" Search ", "search", ""],
              "paused": true,
              "someFutureSetting": true,
            }
            """);

        var result = new SettingsStore(FilePath).Load();
        Assert.Equal(SettingsLoadStatus.Ok, result.Status);
        var loaded = result.Settings;
        Assert.Equal(Intensity.Medium, loaded.Intensity); // unknown name: fallback, not a corrupt file
        Assert.Equal(9, loaded.ActiveStartHour);           // property names are case-insensitive
        Assert.Equal(23, loaded.ActiveEndHour);
        Assert.True(loaded.Paused);
        Assert.Equal(["search"], loaded.EnabledModules);
    }

    [Theory]
    [InlineData("2", Intensity.High)]
    [InlineData("42", Intensity.Medium)]
    [InlineData("\"high\"", Intensity.High)]
    [InlineData("\"5\"", Intensity.Medium)]
    [InlineData("null", Intensity.Medium)]
    public void Intensity_parsing_is_lenient(string raw, Intensity expected)
    {
        WriteFile($$"""{ "intensity": {{raw}} }""");
        Assert.Equal(expected, new SettingsStore(FilePath).Load().Settings.Intensity);
    }

    [Fact]
    public void Older_settings_files_wait_on_battery_and_metered_connections()
    {
        WriteFile("""{ "intensity": "Low", "enabledModules": ["search"] }""");
        var settings = new SettingsStore(FilePath).Load().Settings;
        Assert.True(settings.PauseOnBattery);
        Assert.True(settings.PauseOnMetered);

        var store = new SettingsStore(FilePath);
        store.Save(settings with { PauseOnBattery = false });
        Assert.False(store.Load().Settings.PauseOnBattery);
        Assert.True(store.Load().Settings.PauseOnMetered);
    }

    [Fact]
    public void Null_modules_fall_back_to_defaults()
    {
        WriteFile("""{ "enabledModules": null }""");
        Assert.Equal(["search", "browse", "dns"], new SettingsStore(FilePath).Load().Settings.EnabledModules);
    }

    [Fact]
    public void Retired_ads_module_is_dropped_from_older_files()
    {
        WriteFile("""{ "enabledModules": ["search", "ads", "browse", "ADS"] }""");
        Assert.Equal(["search", "browse"], new SettingsStore(FilePath).Load().Settings.EnabledModules);
    }

    [Fact]
    public void Sanitized_is_idempotent()
    {
        var s = new AppSettings { ActiveStartHour = 50, EnabledModules = [" A ", "a"] }.Sanitized();
        Assert.Equal(s.ActiveStartHour, s.Sanitized().ActiveStartHour);
        Assert.Equal(s.EnabledModules, s.Sanitized().EnabledModules);
    }
}
