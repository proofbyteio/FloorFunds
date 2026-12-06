using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Login.Service;

/// <summary>Who Microsoft says signed in: the tenant, the account's id inside it, and its sign-in name.</summary>
public sealed record EntraIdentity(Guid TenantId, Guid ObjectId, string Account);

/// <summary>
/// Sign-in with Microsoft Entra, for people whose locations use it. The browser is sent to
/// Microsoft, comes back with a one-use code, and this service exchanges the code for an ID token
/// over its own connection. Passwords and the second step are Microsoft's; nothing of them is seen here.
///
/// One app registration serves every tenant (the "organizations" endpoint). Which tenants may sign
/// in is decided afterwards by the database: only an account a location's admin created, in the
/// tenant that location names.
/// </summary>
public sealed class EntraClient(LoginOptions opt, IHttpClientFactory http, TimeProvider clock)
{
    // Signing keys per tenant, kept for an hour. A handful of tenants at most.
    readonly ConcurrentDictionary<Guid, (DateTimeOffset At, IList<SecurityKey> Keys)> _keys = new();
    readonly JsonWebTokenHandler _handler = new() { MapInboundClaims = false };

    public string RedirectUri => opt.Issuer + "/signin/microsoft/callback";

    /// <summary>Where the browser goes to sign in with Microsoft.</summary>
    public string AuthorizeUrl(string state, string nonce, string challenge) =>
        opt.EntraAuthority + "/organizations/oauth2/v2.0/authorize"
        + "?client_id=" + Uri.EscapeDataString(opt.EntraClientId!)
        + "&response_type=code&response_mode=query"
        + "&redirect_uri=" + Uri.EscapeDataString(RedirectUri)
        + "&scope=" + Uri.EscapeDataString("openid profile")
        + "&state=" + Uri.EscapeDataString(state)
        + "&nonce=" + Uri.EscapeDataString(nonce)
        + "&code_challenge=" + Uri.EscapeDataString(challenge) + "&code_challenge_method=S256"
        + "&prompt=select_account";

    /// <summary>
    /// Exchanges the code and checks the ID token. Null when Microsoft refuses the code or the token
    /// is not one this service asked for. Throws HttpRequestException or TaskCanceledException when
    /// Microsoft cannot be reached.
    /// </summary>
    public async Task<EntraIdentity?> RedeemAsync(string code, string verifier, string nonce, CancellationToken ct)
    {
        using var client = http.CreateClient();
        client.Timeout = TimeSpan.FromSeconds(10);
        using var msg = new HttpRequestMessage(HttpMethod.Post, opt.EntraAuthority + "/organizations/oauth2/v2.0/token")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["client_id"] = opt.EntraClientId!,
                ["client_secret"] = opt.EntraClientSecret!,
                ["grant_type"] = "authorization_code",
                ["code"] = code,
                ["redirect_uri"] = RedirectUri,
                ["code_verifier"] = verifier,
            }),
        };
        msg.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        using var res = await client.SendAsync(msg, ct);
        if (!res.IsSuccessStatusCode) return null;
        string? idToken;
        try
        {
            using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct));
            idToken = doc.RootElement.TryGetProperty("id_token", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null;
        }
        catch (JsonException) { return null; }
        if (string.IsNullOrEmpty(idToken) || idToken.Length > 16 * 1024) return null;

        // The tenant is read first, unverified, only to know whose keys and issuer to check against.
        JsonWebToken raw;
        try { raw = _handler.ReadJsonWebToken(idToken); }
        catch (Exception e) when (e is ArgumentException or SecurityTokenException) { return null; }
        if (!raw.TryGetPayloadValue<string>("tid", out var tidText) || !Guid.TryParseExact(tidText, "D", out var tid)) return null;

        var keys = await KeysAsync(client, tid, ct);
        if (keys is null) return null;
        var result = await _handler.ValidateTokenAsync(idToken, new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = opt.EntraAuthority + "/" + tid.ToString("D") + "/v2.0",
            ValidateAudience = true,
            ValidAudience = opt.EntraClientId,
            ValidateLifetime = true,
            RequireExpirationTime = true,
            RequireSignedTokens = true,
            ValidateIssuerSigningKey = true,
            IssuerSigningKeys = keys,
            ValidAlgorithms = ["RS256"],
            ClockSkew = TimeSpan.FromMinutes(2),
            LifetimeValidator = (nbf, exp, _, _) =>
            {
                var now = clock.GetUtcNow().UtcDateTime;
                return exp is not null && now < exp.Value.AddMinutes(2) && (nbf is null || now >= nbf.Value.AddMinutes(-2));
            },
        });
        if (!result.IsValid) return null;
        var token = (JsonWebToken)result.SecurityToken;
        if (!token.TryGetPayloadValue<string>("nonce", out var gotNonce) || gotNonce != nonce) return null;
        if (!token.TryGetPayloadValue<string>("oid", out var oidText) || !Guid.TryParseExact(oidText, "D", out var oid)) return null;
        // The sign-in name. It is only used to find the person the first time; after that the id decides.
        if (!token.TryGetPayloadValue<string>("preferred_username", out var account) || string.IsNullOrWhiteSpace(account) || account.Length > 254) return null;
        return new EntraIdentity(tid, oid, account.Trim());
    }

    async Task<IList<SecurityKey>?> KeysAsync(HttpClient client, Guid tid, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        if (_keys.TryGetValue(tid, out var hit) && now - hit.At < TimeSpan.FromHours(1)) return hit.Keys;
        using var res = await client.GetAsync(opt.EntraAuthority + "/" + tid.ToString("D") + "/discovery/v2.0/keys", ct);
        if (!res.IsSuccessStatusCode) return null;
        JsonWebKeySet set;
        try { set = new JsonWebKeySet(await res.Content.ReadAsStringAsync(ct)); }
        catch (ArgumentException) { return null; }
        var keys = set.GetSigningKeys();
        if (keys.Count == 0) return null;
        if (_keys.Count > 64) _keys.Clear();
        _keys[tid] = (now, keys);
        return keys;
    }
}
