using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Login.Service;

/// <summary>
/// Authenticator codes (RFC 6238): HMAC-SHA1, 30-second steps, six digits. These are the defaults
/// every authenticator app on a phone uses (Google Authenticator, Microsoft Authenticator, Authy, 1Password).
/// </summary>
public static class Totp
{
    public const int SecretBytes = 20;
    public static long Step(DateTimeOffset now) => now.ToUnixTimeSeconds() / 30;

    public static string CodeAt(byte[] secret, long step)
    {
        var counter = BitConverter.GetBytes(step);
        if (BitConverter.IsLittleEndian) Array.Reverse(counter);
        var h = HMACSHA1.HashData(secret, counter);
        int o = h[^1] & 0x0f;
        int bin = ((h[o] & 0x7f) << 24) | (h[o + 1] << 16) | (h[o + 2] << 8) | h[o + 3];
        return (bin % 1_000_000).ToString("D6", CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// The step this code belongs to, or null. One step either side of now is accepted, for a phone
    /// clock that is a little off. Every candidate is compared, so timing says nothing about which matched.
    /// </summary>
    public static long? Match(byte[] secret, string code, DateTimeOffset now)
    {
        var digits = new string(code.Where(c => !char.IsWhiteSpace(c)).ToArray());
        if (digits.Length != 6 || !digits.All(char.IsAsciiDigit)) return null;
        var given = Encoding.ASCII.GetBytes(digits);
        long? matched = null;
        var current = Step(now);
        for (var s = current - 1; s <= current + 1; s++)
            if (CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(CodeAt(secret, s)), given)) matched ??= s;
        return matched;
    }

    const string Base32Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";

    /// <summary>RFC 4648 base32 without padding: the form an authenticator app takes a key in.</summary>
    public static string Base32(byte[] data)
    {
        var sb = new StringBuilder((data.Length * 8 + 4) / 5);
        int buffer = 0, bits = 0;
        foreach (var b in data)
        {
            buffer = (buffer << 8) | b;
            bits += 8;
            while (bits >= 5)
            {
                sb.Append(Base32Alphabet[(buffer >> (bits - 5)) & 31]);
                bits -= 5;
            }
        }
        if (bits > 0) sb.Append(Base32Alphabet[(buffer << (5 - bits)) & 31]);
        return sb.ToString();
    }

    /// <summary>The key in groups of four, for typing by hand.</summary>
    public static string Grouped(string base32) =>
        string.Join(' ', Enumerable.Range(0, (base32.Length + 3) / 4).Select(i => base32.Substring(i * 4, Math.Min(4, base32.Length - i * 4))));

    /// <summary>The otpauth link a QR code carries. The app shows "product (account)".</summary>
    public static string Uri(string product, string account, byte[] secret)
    {
        var name = string.IsNullOrWhiteSpace(product) ? "Sign-in" : product.Trim();
        var label = System.Uri.EscapeDataString(name + ":" + account);
        return $"otpauth://totp/{label}?secret={Base32(secret)}&issuer={System.Uri.EscapeDataString(name)}&algorithm=SHA1&digits=6&period=30";
    }
}

/// <summary>
/// Keeps authenticator secrets unreadable in the database: AES-256-GCM under a key only this service
/// holds. The user id is bound in, so a stored secret cannot be moved to another user's row.
/// Layout: version byte (1), 12-byte nonce, 16-byte tag, then the ciphertext.
/// </summary>
public sealed class SecretBox(byte[] key)
{
    public const int KeyBytes = 32;

    public byte[] Seal(byte[] secret, Guid user)
    {
        var nonce = RandomNumberGenerator.GetBytes(12);
        var cipher = new byte[secret.Length];
        var tag = new byte[16];
        using var aes = new AesGcm(key, 16);
        aes.Encrypt(nonce, secret, cipher, tag, user.ToByteArray(true));
        return [1, .. nonce, .. tag, .. cipher];
    }

    /// <summary>The secret, or null when the stored value was not made with this key for this user.</summary>
    public byte[]? Open(byte[] stored, Guid user)
    {
        if (stored.Length < 30 || stored[0] != 1) return null;
        var secret = new byte[stored.Length - 29];
        try
        {
            using var aes = new AesGcm(key, 16);
            aes.Decrypt(stored.AsSpan(1, 12), stored.AsSpan(29), stored.AsSpan(13, 16), secret, user.ToByteArray(true));
            return secret;
        }
        catch (CryptographicException) { return null; }
    }
}
