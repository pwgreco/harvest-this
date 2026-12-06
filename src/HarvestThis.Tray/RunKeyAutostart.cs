using HarvestThis.Core.Settings;
using Microsoft.Win32;

namespace HarvestThis.Tray;

/// <summary>Start with Windows via HKCU\...\Run: per-user, no admin rights (docs/ROADMAP.md, Decisions).</summary>
internal sealed class RunKeyAutostart : IAutostart
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "harvest-this";

    private static string Command => $"\"{Environment.ProcessPath ?? Application.ExecutablePath}\"";

    /// <summary>True if any harvest-this entry exists, even one pointing at an old exe path.</summary>
    public bool IsEnabled
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(ValueName) is string;
        }
    }

    /// <summary>Writes the entry for the current exe path, or deletes any entry (stale or not).</summary>

    public void SetEnabled(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey, writable: true);
        if (enabled)
        {
            key.SetValue(ValueName, Command, RegistryValueKind.String);
        }
        else
        {
            key.DeleteValue(ValueName, throwOnMissingValue: false);
        }
    }
}
