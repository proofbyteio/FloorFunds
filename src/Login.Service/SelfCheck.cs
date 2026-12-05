using System.Text;

namespace Login.Service;

/// <summary>
/// Checks the parts that must agree with the outside world (authenticator apps, QR readers) against
/// published answers, and the parts that must agree with themselves. Run with --self-check; exit 0 is all pass.
/// </summary>
public static class SelfCheck
{
    public static int Run()
    {
        int failed = 0;
        void Check(string name, bool ok) { Console.WriteLine((ok ? "PASS " : "FAIL ") + name); if (!ok) failed++; }

        // RFC 6238 appendix B, SHA-1 rows, cut to six digits. The secret is the ASCII text below.
        var rfcSecret = Encoding.ASCII.GetBytes("12345678901234567890");
        foreach (var (time, code) in new[] { (59L, "287082"), (1111111109L, "081804"), (1111111111L, "050471"), (1234567890L, "005924"), (2000000000L, "279037"), (20000000000L, "353130") })
            Check($"totp rfc6238 t={time}", Totp.CodeAt(rfcSecret, time / 30) == code);
        var at = DateTimeOffset.FromUnixTimeSeconds(1111111111);
        Check("totp accepts the current code", Totp.Match(rfcSecret, "050471", at) == 1111111111 / 30);
        Check("totp accepts the code one step back", Totp.Match(rfcSecret, "081804", at) == 1111111109 / 30);
        Check("totp accepts a code typed with a space", Totp.Match(rfcSecret, "050 471", at) is not null);
        Check("totp refuses an old code", Totp.Match(rfcSecret, "287082", at) is null);
        Check("totp refuses five digits", Totp.Match(rfcSecret, "05047", at) is null);
        Check("totp refuses letters", Totp.Match(rfcSecret, "05047a", at) is null);

        // RFC 4648 section 10, without the padding.
        foreach (var (text, b32) in new[] { ("", ""), ("f", "MY"), ("fo", "MZXQ"), ("foo", "MZXW6"), ("foob", "MZXW6YQ"), ("fooba", "MZXW6YTB"), ("foobar", "MZXW6YTBOI") })
            Check($"base32 rfc4648 '{text}'", Totp.Base32(Encoding.ASCII.GetBytes(text)) == b32);
        Check("base32 of the rfc6238 secret", Totp.Base32(rfcSecret) == "GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ");
        Check("otpauth link", Totp.Uri("Floor Funds", "ada", rfcSecret)
            == "otpauth://totp/Floor%20Funds%3Aada?secret=GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ&issuer=Floor%20Funds&algorithm=SHA1&digits=6&period=30");

        // Passwords.
        var (salt, hash) = Passwords.Hash("correct horse 12");
        Check("password verifies", Passwords.Verify("correct horse 12", salt, hash, Passwords.Iterations));
        Check("wrong password does not verify", !Passwords.Verify("correct horse 13", salt, hash, Passwords.Iterations));
        Check("rule: too short", Passwords.Violations("abc123", "ada").Contains("min_length"));
        Check("rule: letters and numbers", Passwords.Violations("onlyletterslong", "ada").Contains("letters_and_numbers"));
        Check("rule: contains user name", Passwords.Violations("xxADAxx1234567", "ada").Contains("contains_username"));
        Check("rule: a good password passes", Passwords.Violations("blue kettle 4471", "ada").Count == 0);
        var temporary = Passwords.NewTemporary();
        Check("temporary password passes the rules", temporary.Length == 23 && Passwords.Violations(temporary, "ada").Count == 0);
        Check("temporary passwords differ", temporary != Passwords.NewTemporary());

        // Authenticator secrets at rest.
        var box = new SecretBox(Enumerable.Range(0, 32).Select(i => (byte)i).ToArray());
        var user = Guid.Parse("5f0c3e1a-0068-4000-8000-0000000000a1");
        var sealedSecret = box.Seal(rfcSecret, user);
        Check("sealed secret opens", box.Open(sealedSecret, user) is { } opened && opened.SequenceEqual(rfcSecret));
        Check("sealed secret is not the secret", !sealedSecret.AsSpan().IndexOf(rfcSecret).Equals(13) && sealedSecret.Length == 49);
        Check("sealed secret does not open for another user", box.Open(sealedSecret, Guid.NewGuid()) is null);
        Check("sealed secret does not open with another key", new SecretBox(new byte[32]).Open(sealedSecret, user) is null);
        sealedSecret[^1] ^= 1;
        Check("changed sealed secret does not open", box.Open(sealedSecret, user) is null);

        // User names.
        Check("user name is lower-cased", Flow.NormalizeName("  Ada.Lovelace ") == "ada.lovelace");
        Check("user name refuses two characters", Flow.NormalizeName("ab") is null);
        Check("user name refuses a space", Flow.NormalizeName("ada lovelace") is null);

        // QR: sizes, and the fixed patterns every reader looks for.
        Check("qr capacities (level M)", new[] { 14, 26, 42, 62, 84, 106, 122, 152, 180, 213 }.Select((c, i) => QrCode.Capacity(i + 1) == c).All(x => x));
        var qr = QrCode.Encode(Totp.Uri("FloorFunds", "ada", rfcSecret));
        Check("qr size matches its version", qr.Size == qr.Version * 4 + 17 && qr.Version is >= 6 and <= 8);
        bool Finder(int r, int c) => Enumerable.Range(0, 7).All(i => qr.IsDark(r, c + i) && qr.IsDark(r + 6, c + i) && qr.IsDark(r + i, c) && qr.IsDark(r + i, c + 6))
            && Enumerable.Range(1, 5).All(i => !qr.IsDark(r + 1, c + i) && !qr.IsDark(r + 5, c + i)) && Enumerable.Range(2, 3).All(i => Enumerable.Range(2, 3).All(j => qr.IsDark(r + i, c + j)));
        Check("qr finder patterns", Finder(0, 0) && Finder(0, qr.Size - 7) && Finder(qr.Size - 7, 0));
        Check("qr timing pattern", Enumerable.Range(8, qr.Size - 16).All(i => qr.IsDark(6, i) == (i % 2 == 0) && qr.IsDark(i, 6) == (i % 2 == 0)));
        Check("qr dark module", qr.IsDark(qr.Size - 8, 8));
        Check("qr svg has no inline style", qr.ToSvg(220, "x") is var svg && svg.StartsWith("<svg ") && !svg.Contains("style="));

        Console.WriteLine(failed == 0 ? "self-check: all pass" : $"self-check: {failed} failed");
        return failed == 0 ? 0 : 1;
    }
}
