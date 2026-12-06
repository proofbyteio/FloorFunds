using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Login.Service;

/// <summary>
/// The key tokens are signed with. It lives in one PEM file that only this service reads, and it
/// stays the same across restarts so tokens and the published key set do not change under the
/// applications. The file is made on first start if it is not there.
/// </summary>
public sealed class SigningKey : IDisposable
{
    public RSA Rsa { get; }
    public string Kid { get; }
    public bool Created { get; }

    SigningKey(RSA rsa, bool created)
    {
        Rsa = rsa;
        Created = created;
        // The key id is taken from the public key, so the same key always has the same id.
        Kid = "login-" + Convert.ToHexStringLower(SHA256.HashData(rsa.ExportSubjectPublicKeyInfo()).AsSpan(0, 8));
    }

    public static SigningKey LoadOrCreate(string path)
    {
        var rsa = RSA.Create();
        if (File.Exists(path))
        {
            try { rsa.ImportFromPem(File.ReadAllText(path)); }
            catch (Exception e) when (e is ArgumentException or CryptographicException)
            {
                rsa.Dispose();
                throw new LoginConfigException("the file named by Login:SigningKeyPath is not an RSA private key in PEM form");
            }
            if (rsa.KeySize < 2048) { rsa.Dispose(); throw new LoginConfigException("the signing key must be RSA 2048 bits or more"); }
            return new SigningKey(rsa, false);
        }
        rsa.Dispose();
        rsa = RSA.Create(2048);
        var dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        // Owner read and write only. On Windows the folder's permissions decide who can read it.
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        using (var file = new FileStream(path, options))
        using (var writer = new StreamWriter(file, new UTF8Encoding(false)))
            writer.Write(rsa.ExportPkcs8PrivateKeyPem() + "\n");
        return new SigningKey(rsa, true);
    }

    /// <summary>The public half, in the form Auth.Issuer and other verifiers read.</summary>
    public byte[] Jwks()
    {
        var p = Rsa.ExportParameters(false);
        return JsonSerializer.SerializeToUtf8Bytes(new
        {
            keys = new[] { new { kty = "RSA", use = "sig", alg = "RS256", kid = Kid, n = Base64UrlEncoder.Encode(p.Modulus!), e = Base64UrlEncoder.Encode(p.Exponent!) } },
        });
    }

    public void Dispose() => Rsa.Dispose();
}

/// <summary>Makes the access token and the ID token. The claims are the ones Auth.Issuer checks.</summary>
public sealed class TokenMaker
{
    public const int IdLifetime = 300;
    readonly LoginOptions _opt;
    readonly SigningCredentials _cred;
    readonly JsonWebTokenHandler _handler = new() { SetDefaultTimesOnTokenCreation = false };

    public TokenMaker(LoginOptions opt, SigningKey key)
    {
        _opt = opt;
        _cred = new SigningCredentials(new RsaSecurityKey(key.Rsa) { KeyId = key.Kid }, SecurityAlgorithms.RsaSha256);
    }

    string Sign(Dictionary<string, object> claims, string type) =>
        _handler.CreateToken(new SecurityTokenDescriptor { Claims = claims, SigningCredentials = _cred, TokenType = type });

    public (string Token, long ExpiresIn) Access(LoginSession s, string scope, DateTimeOffset now)
    {
        long iat = now.ToUnixTimeSeconds();
        var claims = new Dictionary<string, object>
        {
            ["iss"] = _opt.Issuer,
            ["sub"] = s.UserId.ToString("D"),
            ["aud"] = LoginOptions.Audience,
            ["exp"] = iat + _opt.AccessTokenSeconds,
            ["iat"] = iat,
            // One token is one database session at the issuer, keyed by this id.
            ["jti"] = Guid.NewGuid().ToString("D"),
            ["scope"] = scope,
            ["client_id"] = _opt.ClientId,
            ["login_provider"] = "database",
            ["amr"] = s.Amr,
            ["auth_time"] = s.AuthTime.ToUnixTimeSeconds(),
            ["session_kind"] = "normal",
            // Says which kind of sign-in this was. What the person may do still comes from the database.
            ["admin_type"] = s.AdminType,
        };
        // Everyone but a Super Admin works under one partner; Auth.Issuer requires it for admin_type partner.
        if (s.PartnerId is { } partner) claims["partner_id"] = partner.ToString("D");
        if (s.Username is { Length: >= 1 and <= 256 } name && !name.Any(char.IsControl)) claims["preferred_username"] = name;
        return (Sign(claims, "at+jwt"), _opt.AccessTokenSeconds);
    }

    public string Id(LoginSession s, DateTimeOffset now, string? nonce)
    {
        long iat = now.ToUnixTimeSeconds();
        var claims = new Dictionary<string, object>
        {
            ["iss"] = _opt.Issuer, ["sub"] = s.UserId.ToString("D"), ["aud"] = _opt.ClientId, ["azp"] = _opt.ClientId,
            ["exp"] = iat + IdLifetime, ["iat"] = iat, ["auth_time"] = s.AuthTime.ToUnixTimeSeconds(), ["amr"] = s.Amr,
            ["session_kind"] = "normal",
        };
        if (nonce is not null) claims["nonce"] = nonce;
        return Sign(claims, "JWT");
    }
}

/// <summary>One sign-in in progress, from the first page to the session. Held in memory only.</summary>
public sealed class SignInTx
{
    public required string Id { get; set; }
    public required DateTimeOffset Created { get; init; }
    /// <summary>The authorize request this sign-in answers, as its query string; the browser returns there.</summary>
    public required string AuthorizeQuery { get; init; }
    public string Reason { get; init; } = "";
    /// <summary>username, password, code, new-password or authenticator.</summary>
    public string Stage { get; set; } = "username";
    public string EnteredName { get; set; } = "";
    public Guid UserId { get; set; }
    public string Username { get; set; } = "";
    public string AdminType { get; set; } = "";
    public Guid? PartnerId { get; set; }
    /// <summary>False only for a location user whose locations do not require an authenticator.</summary>
    public bool UsesAuthenticator { get; set; } = true;
    public DateTimeOffset PasswordAt { get; set; }
    public bool NeedsPassword { get; set; }
    public bool NeedsAuthenticator { get; set; }
    /// <summary>The authenticator step is done, by a code or by setting one up.</summary>
    public bool CodeDone { get; set; }
    /// <summary>Why a new password is asked for: temporary or expired.</summary>
    public string PasswordWhy { get; set; } = "temporary";
    /// <summary>A new authenticator key shown to the user and not stored until a code from it is checked.</summary>
    public byte[]? PendingSecret { get; set; }
    /// <summary>"database", or "entra" once Microsoft has signed the person in.</summary>
    public string Provider { get; set; } = "database";
    /// <summary>What was sent to Microsoft with this sign-in, to check what comes back. Null until the person chooses Microsoft.</summary>
    public string? EntraState { get; set; }
    public string? EntraNonce { get; set; }
    public string? EntraVerifier { get; set; }

    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(30);
    /// <summary>After the password, the code has to follow within this time.</summary>
    public static readonly TimeSpan CodeWindow = TimeSpan.FromMinutes(5);
}

/// <summary>A signed-in person at the login service. It ends on sign-out, after 15 idle minutes, or after 12 hours.</summary>
public sealed class LoginSession
{
    public required string Sid { get; init; }
    public required Guid UserId { get; init; }
    public required string Username { get; init; }
    public required string AdminType { get; init; }
    public Guid? PartnerId { get; init; }
    public required DateTimeOffset AuthTime { get; init; }
    public DateTimeOffset LastSeen { get; set; }
    public bool Revoked { get; set; }
    /// <summary>How the person proved who they are: a password, and a code unless their locations do not require one.</summary>
    public string[] Amr { get; init; } = ["pwd", "otp", "mfa"];

    public static readonly TimeSpan Idle = TimeSpan.FromMinutes(15);
    public static readonly TimeSpan Cap = TimeSpan.FromHours(12);
    public bool Live(DateTimeOffset now) => !Revoked && now - LastSeen <= Idle && now - AuthTime <= Cap;
}

/// <summary>A one-use code the application exchanges for tokens, valid for a minute.</summary>
public sealed class CodeGrant
{
    public required string Challenge { get; init; }
    public string? Nonce { get; init; }
    public required string Scope { get; init; }
    public required string Sid { get; init; }
    public required DateTimeOffset IssuedAt { get; init; }
    public bool Used { get; set; }
    public static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(60);
}

/// <summary>
/// Sign-ins in progress, sessions and codes. In memory: a restart of the service signs everyone out
/// of the login service and they sign in again; nothing here is needed after that.
/// </summary>
public sealed class LoginStore
{
    public object Gate { get; } = new();
    public Dictionary<string, SignInTx> Tx { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, LoginSession> Sessions { get; } = new(StringComparer.Ordinal);
    /// <summary>Keyed by the SHA-256 of the code, so the code itself is never kept.</summary>
    public Dictionary<string, CodeGrant> Codes { get; } = new(StringComparer.Ordinal);
    DateTimeOffset _pruned = DateTimeOffset.MinValue;

    public static string NewHandle() => Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(32));
    public static string Hash(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    /// <summary>Drops what has expired. Call with the gate held.</summary>
    public void Prune(DateTimeOffset now)
    {
        if (now - _pruned < TimeSpan.FromMinutes(1)) return;
        _pruned = now;
        foreach (var k in Tx.Where(kv => now - kv.Value.Created > SignInTx.Lifetime).Select(kv => kv.Key).ToList()) Tx.Remove(k);
        foreach (var k in Sessions.Where(kv => !kv.Value.Live(now)).Select(kv => kv.Key).ToList()) Sessions.Remove(k);
        foreach (var k in Codes.Where(kv => now - kv.Value.IssuedAt > CodeGrant.Lifetime + TimeSpan.FromMinutes(1)).Select(kv => kv.Key).ToList()) Codes.Remove(k);
    }
}
