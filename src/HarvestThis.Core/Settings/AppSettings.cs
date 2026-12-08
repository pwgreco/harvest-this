using HarvestThis.Core.Scheduling;

namespace HarvestThis.Core.Settings;

/// <summary>
/// Non-sensitive user settings, stored as JSON in %APPDATA%\harvest-this\settings.json.
/// Nothing sensitive (demographics, ad profiles, activity) may ever be added here; that goes in
/// the encrypted state.db (docs/ROADMAP.md, Decisions).
/// </summary>
public sealed record AppSettings
{
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; init; } = CurrentSchemaVersion;

    public Intensity Intensity { get; init; } = Intensity.Medium;

    public int ActiveStartHour { get; init; } = 7;

    public int ActiveEndHour { get; init; } = 23;

    /// <summary>Names of enabled noise modules (<see cref="Sources.INoiseSource.Name"/>).</summary>
    public IReadOnlyList<string> EnabledModules { get; init; } = ["search", "browse", "dns"];

    /// <summary>Module names that no longer exist ("ads", ad page views, removed), dropped from older settings files.</summary>
    internal static readonly string[] RetiredModules = ["ads"];

    public bool StartWithWindows { get; init; }

    public bool Paused { get; init; }

    /// <summary>Hold decoys while running on battery (guardrail 7). Missing from older settings files: on.</summary>
    public bool PauseOnBattery { get; init; } = true;

    /// <summary>Hold decoys on a metered connection (guardrail 7). Missing from older settings files: on.</summary>
    public bool PauseOnMetered { get; init; } = true;

    /// <summary>Returns a copy with out-of-range values replaced by defaults.</summary>
    public AppSettings Sanitized()
    {
        var defaults = new AppSettings();
        return this with
        {
            SchemaVersion = CurrentSchemaVersion, // the loader refuses newer versions before we get here
            Intensity = Enum.IsDefined(Intensity) ? Intensity : defaults.Intensity,
            ActiveStartHour = ActiveStartHour is >= 0 and <= 23 ? ActiveStartHour : defaults.ActiveStartHour,
            ActiveEndHour = ActiveEndHour is >= 0 and <= 23 ? ActiveEndHour : defaults.ActiveEndHour,
            EnabledModules = (EnabledModules ?? defaults.EnabledModules)
                .Where(m => !string.IsNullOrWhiteSpace(m))
                .Select(m => m.Trim().ToLowerInvariant())
                .Where(m => !RetiredModules.Contains(m))
                .Distinct()
                .ToList(),
        };
    }
}
