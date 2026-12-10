using System.Security.Cryptography;
using System.Text;

namespace Api.Services;

public sealed class SecretValueProtector(string? encodedKey)
{
    private const string Prefix = "voltenc:v1:";
    private readonly byte[] key = DecodeKey(encodedKey);

    public bool IsProtected(string value) => value.StartsWith(Prefix, StringComparison.Ordinal);

    public string Protect(string value)
    {
        var nonce = RandomNumberGenerator.GetBytes(12);
        var plaintext = Encoding.UTF8.GetBytes(value);
        var ciphertext = new byte[plaintext.Length];
        var tag = new byte[16];
        using var aes = new AesGcm(key, tag.Length);
        aes.Encrypt(nonce, plaintext, ciphertext, tag);
        return Prefix + Convert.ToBase64String(nonce) + "." + Convert.ToBase64String(tag) + "." + Convert.ToBase64String(ciphertext);
    }

    public string Unprotect(string value)
    {
        if (!IsProtected(value)) return value;
        var parts = value[Prefix.Length..].Split('.');
        if (parts.Length != 3) throw new CryptographicException("Stored secret has an invalid encrypted format.");
        var nonce = Convert.FromBase64String(parts[0]);
        var tag = Convert.FromBase64String(parts[1]);
        var ciphertext = Convert.FromBase64String(parts[2]);
        var plaintext = new byte[ciphertext.Length];
        using var aes = new AesGcm(key, tag.Length);
        aes.Decrypt(nonce, ciphertext, tag, plaintext);
        return Encoding.UTF8.GetString(plaintext);
    }

    private static byte[] DecodeKey(string? encodedKey)
    {
        if (string.IsNullOrWhiteSpace(encodedKey))
            throw new InvalidOperationException("Set Secrets__EncryptionKey to a base64-encoded 256-bit key.");
        byte[] key;
        try { key = Convert.FromBase64String(encodedKey); }
        catch (FormatException exception) { throw new InvalidOperationException("Secrets__EncryptionKey must be valid base64.", exception); }
        if (key.Length != 32)
            throw new InvalidOperationException("Secrets__EncryptionKey must decode to exactly 32 bytes.");
        return key;
    }
}
