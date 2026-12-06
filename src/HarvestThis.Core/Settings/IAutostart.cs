namespace HarvestThis.Core.Settings;

/// <summary>Start-with-Windows switch. The Tray implements it with the per-user Run key.</summary>
public interface IAutostart
{
    bool IsEnabled { get; }

    void SetEnabled(bool enabled);
}
