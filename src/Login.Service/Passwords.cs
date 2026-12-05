using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Login.Service;

/// <summary>
/// Password hashing and the password rules. A password is stored as a PBKDF2-HMAC-SHA256 hash with
/// its own random salt; the iteration count is stored beside it so it can be raised later.
/// </summary>
public static class Passwords
{
    public const int Iterations = 600_000;
    public const int MinLength = 12, MaxLength = 128;

    /// <summary>The form a password is hashed in. Null when the text is not valid Unicode.</summary>
    public static string? Normalize(string password)
    {
        try { return password.Normalize(NormalizationForm.FormKC); }
        catch (ArgumentException) { return null; }
    }

    public static (byte[] Salt, byte[] Hash) Hash(string normalized, byte[]? salt = null, int iterations = Iterations)
    {
        salt ??= RandomNumberGenerator.GetBytes(16);
        return (salt, Rfc2898DeriveBytes.Pbkdf2(normalized, salt, iterations, HashAlgorithmName.SHA256, 32));
    }

    public static bool Verify(string password, byte[] salt, byte[] hash, int iterations)
    {
        var normalized = Normalize(password);
        if (normalized is null) return false;
        return CryptographicOperations.FixedTimeEquals(Hash(normalized, salt, iterations).Hash, hash);
    }

    // A sign-in for a name nobody has still does one hash against this, so it takes as long as a real one.
    static readonly (byte[] Salt, byte[] Hash) Dummy = Hash(Convert.ToHexString(RandomNumberGenerator.GetBytes(16)));
    public static void VerifyDummy(string password) => Verify(password, Dummy.Salt, Dummy.Hash, Iterations);

    /// <summary>The rules a chosen password breaks, in a fixed order. Empty when it is acceptable.</summary>
    public static List<string> Violations(string password, string username)
    {
        var broken = new List<string>();
        var normalized = Normalize(password);
        if (normalized is null) { broken.Add("not_text"); return broken; }
        var runes = normalized.EnumerateRunes().ToList();
        if (runes.Count < MinLength) broken.Add("min_length");
        if (runes.Count > MaxLength) broken.Add("max_length");
        bool letter = runes.Any(Rune.IsLetter);
        bool number = runes.Any(r => Rune.GetUnicodeCategory(r) == UnicodeCategory.DecimalDigitNumber);
        if (!(letter && number)) broken.Add("letters_and_numbers");
        var name = username.Trim().ToLowerInvariant();
        if (name.Length > 0 && normalized.ToLowerInvariant().Contains(name, StringComparison.Ordinal)) broken.Add("contains_username");
        return broken;
    }

    public static string Explain(string rule) => rule switch
    {
        "min_length" => $"Use at least {MinLength} characters.",
        "max_length" => $"Use no more than {MaxLength} characters.",
        "letters_and_numbers" => "Use both letters and numbers.",
        "contains_username" => "Do not include your user name.",
        "reused" => "Choose a password you have not used recently.",
        "mismatch" => "The two passwords do not match.",
        _ => "That password cannot be used.",
    };

    // No 0/O, 1/l/I: a temporary password is read aloud or copied by hand.
    const string Alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnpqrstuvwxyz23456789";

    /// <summary>A temporary password: four groups of five characters, always with a letter and a number.</summary>
    public static string NewTemporary()
    {
        while (true)
        {
            var chars = new char[20];
            for (var i = 0; i < chars.Length; i++) chars[i] = Alphabet[RandomNumberGenerator.GetInt32(Alphabet.Length)];
            var text = new string(chars);
            if (!text.Any(char.IsLetter) || !text.Any(char.IsDigit)) continue;
            return string.Join('-', Enumerable.Range(0, 4).Select(g => text.Substring(g * 5, 5)));
        }
    }
}
