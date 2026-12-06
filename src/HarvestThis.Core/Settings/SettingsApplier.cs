namespace HarvestThis.Core.Settings;

/// <summary>Applies <see cref="AppSettings"/> to a running engine and the autostart switch.</summary>
public static class SettingsApplier
{
    /// <summary>
    /// Applies <paramref name="settings"/>. Pausing happens first, so no request slips out while the
    /// other values change. Resuming happens last. Autostart is synced last, and it is always
    /// written because a stale entry (old exe path) must be repaired or removed. Pass a null
    /// <paramref name="autostart"/> to leave it untouched.
    /// </summary>
    public static void Apply(AppSettings settings, NoiseEngine engine, IAutostart? autostart)
    {
        var s = settings.Sanitized();
        if (s.Paused)
        {
            engine.IsPaused = true;
        }

        engine.Intensity = s.Intensity;
        engine.SetActiveHours(s.ActiveStartHour, s.ActiveEndHour);
        engine.SetEnabledSources(s.EnabledModules);
        if (!s.Paused)
        {
            engine.IsPaused = false;
        }

        autostart?.SetEnabled(s.StartWithWindows);
    }
}
