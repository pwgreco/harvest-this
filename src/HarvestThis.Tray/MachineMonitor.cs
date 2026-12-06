using System.Runtime.InteropServices;
using HarvestThis.Core.Machine;

namespace HarvestThis.Tray;

/// <summary>
/// Reads whether the PC is on battery and whether its connection is metered, for
/// <see cref="MachinePolicy"/>. The cost comes from Windows' Network List Manager (the same
/// source as the "metered connection" setting) through COM, so no WinRT or extra package is
/// needed. Anything that can't be read counts as "no" (fail open): if the Network List Manager
/// service is stopped, decoys run even on a metered link. Failing closed would stall the app for
/// good on machines where the cost can never be read.
/// Thread-safe (the COM class is free-threaded), and called off the UI thread since creating it
/// can block.
/// </summary>
internal static class MachineMonitor
{
    public static MachineState Read() => new(OnBattery(), Metered());

    private static bool OnBattery() => SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Offline;

    private static bool Metered()
    {
        object? manager = null;
        try
        {
            manager = new NetworkListManager();
            ((INetworkCostManager)manager).GetCost(out var cost, IntPtr.Zero); // null: the machine's internet connection
            return ConnectionCost.IsMetered(cost);
        }
#pragma warning disable CA1031 // COM can fail in many ways (service stopped, old Windows); unknown means "not metered"
        catch (Exception)
#pragma warning restore CA1031
        {
            return false;
        }
        finally
        {
            if (manager is not null && Marshal.IsComObject(manager))
            {
                Marshal.ReleaseComObject(manager);
            }
        }
    }

    [ComImport]
    [Guid("DCB00C01-570F-4A9B-8D69-199FDBA5723B")]
    private class NetworkListManager
    {
    }

    [ComImport]
    [Guid("DCB00008-570F-4A9B-8D69-199FDBA5723B")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface INetworkCostManager
    {
        void GetCost(out uint pCost, IntPtr pDestIPAddr);

        void GetDataPlanStatus(IntPtr pDataPlanStatus, IntPtr pDestIPAddr);

        void SetDestinationAddresses(uint length, IntPtr pDestIPAddrList, [MarshalAs(UnmanagedType.VariantBool)] bool bAppend);
    }
}
