using HarvestThis.Core.Settings;

namespace HarvestThis.Core.Machine;

/// <summary>What the machine is doing that should hold decoys back (guardrail 7). Read by the Tray.</summary>
/// <param name="OnBattery">Running on battery power, not plugged in.</param>
/// <param name="Metered">The internet connection is metered (mobile data, a metered Wi-Fi, roaming or over its data limit).</param>
public sealed record MachineState(bool OnBattery, bool Metered)
{
    /// <summary>When the Tray can't tell, nothing is held.</summary>
    public static readonly MachineState Unknown = new(false, false);
}

/// <summary>Decides whether decoys wait for better conditions. Pure.</summary>
public static class MachinePolicy
{
    /// <summary>Why decoys are held right now ("on battery", "metered connection"), or null to run.</summary>
    public static string? HoldReason(MachineState state, AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(settings);
        return settings.PauseOnBattery && state.OnBattery ? "on battery"
            : settings.PauseOnMetered && state.Metered ? "metered connection"
            : null;
    }
}

/// <summary>
/// Decodes Windows' NLM_CONNECTION_COST flags (Network List Manager,
/// <c>INetworkCostManager::GetCost</c>), as Windows' own "metered connection" setting does.
/// </summary>
public static class ConnectionCost
{
    public const uint Unknown = 0x0;
    public const uint Unrestricted = 0x1;
    public const uint Fixed = 0x2;
    public const uint Variable = 0x4;
    public const uint OverDataLimit = 0x10000;
    public const uint Congested = 0x20000;
    public const uint Roaming = 0x40000;
    public const uint ApproachingDataLimit = 0x80000;

    /// <summary>Metered if the plan is fixed or pay-per-use, or the connection is roaming or over its limit. Congestion alone isn't.</summary>
    public static bool IsMetered(uint cost) => (cost & (Fixed | Variable | OverDataLimit | Roaming)) != 0;
}
