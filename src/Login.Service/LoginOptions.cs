using System.Net;
using System.Security.Cryptography;

namespace Login.Service;

public sealed class LoginConfigException(string message) : Exception(message);

/// <summary>
/// Everything the login service is told at start. Read once; nothing here changes while it runs.
/// A missing or unsafe value stops the service with a message that names the setting and never its value.
/// </summary>
public sealed record LoginOptions
{
    /// <summary>The public address tokens are issued under, for example https://example.com/login.</summary>
    public required string Issuer { get; init; }
    /// <summary>The path part of the issuer ("/login"), which every page and endpoint sits under.</summary>
    public required string IssuerPath { get; init; }
    public required bool SecureCookies { get; init; }
    public required string BindHost { get; init; }
    /// <summary>Pages and the authorize endpoint: what a browser reaches.</summary>
    public required int FrontPort { get; init; }
    /// <summary>The token endpoint: what the application's server reaches, never a browser.</summary>
    public required int BackPort { get; init; }
    public required string ConnectionString { get; init; }
    public required byte[] DataKey { get; init; }
    public required string SigningKeyPath { get; init; }
    public string? JwksPath { get; init; }
    public required string ClientId { get; init; }
    public required byte[] ClientSecretHash { get; init; }
    public required string RedirectUri { get; init; }
    /// <summary>Where the browser goes after sign-out, and when a sign-in page is opened with nothing to sign in to.</summary>
    public required string StartUri { get; init; }
    public required int LockoutThreshold { get; init; }
    public required int LockoutMinutes { get; init; }
    public required int AccessTokenSeconds { get; init; }
    public required string ProductName { get; init; }
    public required string UiDir { get; init; }
    public string? IssuerUrl { get; init; }
    /// <summary>Microsoft's sign-in address. Changed only to point at a stand-in when testing.</summary>
    public required string EntraAuthority { get; init; }
    /// <summary>The app registration's Application (client) ID. Null turns Microsoft sign-in off.</summary>
    public string? EntraClientId { get; init; }
    public string? EntraClientSecret { get; init; }
    public bool EntraEnabled => EntraClientId is not null;
    public string? IssuerCallerSecret { get; init; }

    public const string Audience = "backoffice-api";
    public const string ApiScope = "backoffice_api";

    public static LoginOptions Read(IConfiguration cfg, Func<string, string?> env)
    {
        string Need(string key) => cfg[key] is { Length: > 0 } v ? v : throw new LoginConfigException($"config {key} is required");

        var issuer = Need("Login:Issuer");
        if (!Uri.TryCreate(issuer, UriKind.Absolute, out var iu) || iu.Scheme is not ("https" or "http")
            || iu.Query.Length > 0 || iu.Fragment.Length > 0 || iu.UserInfo.Length > 0 || issuer.EndsWith('/'))
            throw new LoginConfigException("config Login:Issuer must be an absolute http(s) address with no query, fragment or trailing slash");
        bool loopbackIssuer = iu.Host == "localhost" || (IPAddress.TryParse(iu.Host, out var ip) && IPAddress.IsLoopback(ip));
        if (iu.Scheme == "http" && !loopbackIssuer)
            throw new LoginConfigException("config Login:Issuer must be https unless it is a loopback address");

        var bindHost = cfg["Login:BindHost"] is { Length: > 0 } bh ? bh : "127.0.0.1";
        if (!IPAddress.TryParse(bindHost, out _)) throw new LoginConfigException("config Login:BindHost must be an IP address");
        int front = Port(cfg["Login:FrontPort"], 18480, "Login:FrontPort");
        int back = Port(cfg["Login:BackPort"], front + 1, "Login:BackPort");
        if (front == back) throw new LoginConfigException("config Login:FrontPort and Login:BackPort must differ");

        var cs = env("LOGIN_CONNECTION_STRING");
        if (string.IsNullOrEmpty(cs)) throw new LoginConfigException("LOGIN_CONNECTION_STRING is not set");

        byte[] dataKey;
        try { dataKey = Convert.FromBase64String(env("LOGIN_DATA_KEY") ?? ""); }
        catch (FormatException) { dataKey = []; }
        if (dataKey.Length != SecretBox.KeyBytes) throw new LoginConfigException("LOGIN_DATA_KEY must be 32 random bytes in base64");

        var secretPath = Need("Login:ClientSecretPath");
        string secret;
        try { secret = File.ReadAllText(secretPath).Trim(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new LoginConfigException("the file named by Login:ClientSecretPath cannot be read"); }
        if (secret.Length < 32) throw new LoginConfigException("the client secret in Login:ClientSecretPath must be at least 32 characters");

        var redirect = Need("Login:RedirectUri");
        var start = Need("Login:StartUri");
        foreach (var (key, value) in new[] { ("Login:RedirectUri", redirect), ("Login:StartUri", start) })
            if (!Uri.TryCreate(value, UriKind.Absolute, out var u) || u.Scheme is not ("https" or "http") || u.Fragment.Length > 0
                || (u.Scheme == "http" && !(u.Host == "localhost" || (IPAddress.TryParse(u.Host, out var uip) && IPAddress.IsLoopback(uip)))))
                throw new LoginConfigException($"config {key} must be an absolute https address (http only on loopback)");

        // Microsoft sign-in is on when an app registration is named; then its secret is needed too.
        var entraAuthority = (cfg["Login:Entra:Authority"] is { Length: > 0 } ea ? ea : "https://login.microsoftonline.com").TrimEnd('/');
        if (!Uri.TryCreate(entraAuthority, UriKind.Absolute, out var eu) || eu.Query.Length > 0 || eu.Fragment.Length > 0 || eu.UserInfo.Length > 0
            || !(eu.Scheme == "https" || (eu.Scheme == "http" && (eu.Host == "localhost" || (IPAddress.TryParse(eu.Host, out var eip) && IPAddress.IsLoopback(eip))))))
            throw new LoginConfigException("config Login:Entra:Authority must be an absolute https address (http only on loopback)");
        string? entraClientId = cfg["Login:Entra:ClientId"] is { Length: > 0 } ec ? ec : null;
        string? entraSecret = null;
        if (entraClientId is not null)
        {
            if (!Guid.TryParseExact(entraClientId, "D", out _)) throw new LoginConfigException("config Login:Entra:ClientId must be the Application (client) ID, a GUID");
            var entraSecretPath = Need("Login:Entra:ClientSecretPath");
            try { entraSecret = File.ReadAllText(entraSecretPath).Trim(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new LoginConfigException("the file named by Login:Entra:ClientSecretPath cannot be read"); }
            if (entraSecret.Length < 8) throw new LoginConfigException("the file named by Login:Entra:ClientSecretPath holds no client secret");
        }

        return new LoginOptions
        {
            Issuer = issuer,
            IssuerPath = iu.AbsolutePath.TrimEnd('/'),
            SecureCookies = iu.Scheme == "https",
            BindHost = bindHost,
            FrontPort = front,
            BackPort = back,
            ConnectionString = cs,
            DataKey = dataKey,
            SigningKeyPath = Need("Login:SigningKeyPath"),
            JwksPath = cfg["Login:JwksPath"] is { Length: > 0 } jp ? jp : null,
            ClientId = cfg["Login:ClientId"] is { Length: > 0 } id ? id : "admin_shell",
            ClientSecretHash = SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(secret)),
            RedirectUri = redirect,
            StartUri = start,
            LockoutThreshold = Range(cfg["Login:LockoutThreshold"], 5, 3, 10, "Login:LockoutThreshold"),
            LockoutMinutes = Range(cfg["Login:LockoutMinutes"], 30, 30, 1440, "Login:LockoutMinutes"),
            AccessTokenSeconds = Range(cfg["Login:AccessTokenSeconds"], 3600, 300, 3600, "Login:AccessTokenSeconds"),
            ProductName = (cfg["Branding:ProductName"] ?? "").Trim(),
            UiDir = cfg["Login:UiDir"] is { Length: > 0 } ui ? ui : Path.Combine(AppContext.BaseDirectory, "ui"),
            EntraAuthority = entraAuthority,
            EntraClientId = entraClientId,
            EntraClientSecret = entraSecret,
            IssuerUrl = env("LOGIN_ISSUER_URL") is { Length: > 0 } url ? url : null,
            IssuerCallerSecret = env("LOGIN_ISSUER_CALLER_SECRET") is { Length: > 0 } sec ? sec : null,
        };
    }

    static int Port(string? text, int fallback, string key)
    {
        if (string.IsNullOrEmpty(text)) return fallback;
        return int.TryParse(text, out var p) && p is > 1024 and < 65536 ? p : throw new LoginConfigException($"config {key} must be a port above 1024");
    }

    static int Range(string? text, int fallback, int min, int max, string key)
    {
        if (string.IsNullOrEmpty(text)) return fallback;
        return int.TryParse(text, out var v) && v >= min && v <= max ? v : throw new LoginConfigException($"config {key} must be between {min} and {max}");
    }

    /// <summary>Records print every member by default; this one holds a connection string and keys.</summary>
    public override string ToString() => $"LoginOptions(issuer={Issuer})";
}
