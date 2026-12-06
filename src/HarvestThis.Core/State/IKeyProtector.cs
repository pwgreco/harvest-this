namespace HarvestThis.Core.State;

/// <summary>
/// Wraps the state database's data key. On Windows this is DPAPI (CurrentUser scope), implemented
/// in Tray, so only this Windows account on this machine can unwrap it.
/// </summary>
public interface IKeyProtector
{
    byte[] Protect(byte[] data);

    /// <summary>Throws <see cref="System.Security.Cryptography.CryptographicException"/> if the data can't be unwrapped.</summary>
    byte[] Unprotect(byte[] data);
}
