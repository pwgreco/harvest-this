using System.Security.Cryptography;
using HarvestThis.Core.State;

namespace HarvestThis.Tray;

/// <summary>Wraps the state.db data key with DPAPI, CurrentUser scope: only this Windows account can unwrap it.</summary>
internal sealed class DpapiKeyProtector : IKeyProtector
{
    private static readonly byte[] Entropy = "harvest-this state.db key v1"u8.ToArray();

    public byte[] Protect(byte[] data) => ProtectedData.Protect(data, Entropy, DataProtectionScope.CurrentUser);

    public byte[] Unprotect(byte[] data) => ProtectedData.Unprotect(data, Entropy, DataProtectionScope.CurrentUser);
}
