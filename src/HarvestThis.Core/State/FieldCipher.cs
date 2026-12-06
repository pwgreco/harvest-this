using System.Security.Cryptography;
using System.Text;

namespace HarvestThis.Core.State;

/// <summary>
/// AES-256-GCM for individual database fields. Layout: version (1 byte) | nonce (12) | tag (16) |
/// ciphertext. The <c>context</c> (table, column, row key) is authenticated as associated data, so a
/// value copied into another row or column fails to decrypt.
/// </summary>
public sealed class FieldCipher : IDisposable
{
    public const int KeySize = 32;
    private const byte Version = 1;
    private const int NonceSize = 12;
    private const int TagSize = 16;

    private readonly AesGcm _aes;

    public FieldCipher(byte[] key)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (key.Length != KeySize)
        {
            throw new ArgumentException($"Key must be {KeySize} bytes.", nameof(key));
        }

        _aes = new AesGcm(key, TagSize);
    }

    public static byte[] NewKey() => RandomNumberGenerator.GetBytes(KeySize);

    public byte[] Encrypt(string plaintext, string context)
    {
        var data = Encoding.UTF8.GetBytes(plaintext);
        var output = new byte[1 + NonceSize + TagSize + data.Length];
        output[0] = Version;
        var nonce = output.AsSpan(1, NonceSize);
        RandomNumberGenerator.Fill(nonce);
        _aes.Encrypt(nonce, data, output.AsSpan(1 + NonceSize + TagSize), output.AsSpan(1 + NonceSize, TagSize), Encoding.UTF8.GetBytes(context));
        CryptographicOperations.ZeroMemory(data);
        return output;
    }

    /// <summary>Throws <see cref="CryptographicException"/> if the value was tampered with or belongs elsewhere.</summary>
    public string Decrypt(byte[] value, string context)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (value.Length < 1 + NonceSize + TagSize || value[0] != Version)
        {
            throw new CryptographicException("Unknown encrypted field format.");
        }

        var plain = new byte[value.Length - 1 - NonceSize - TagSize];
        _aes.Decrypt(
            value.AsSpan(1, NonceSize),
            value.AsSpan(1 + NonceSize + TagSize),
            value.AsSpan(1 + NonceSize, TagSize),
            plain,
            Encoding.UTF8.GetBytes(context));
        var text = Encoding.UTF8.GetString(plain);
        CryptographicOperations.ZeroMemory(plain);
        return text;
    }

    public void Dispose() => _aes.Dispose();
}
