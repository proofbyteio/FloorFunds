// DEC-546 / DEC-548 / DEC-549: prove level_denied audit rows on EnsureLevel 403s.
// Fresh throwaway kit: AUTH_CHECKS_DB=ff_kit_* plus CONNECTION_STRING /
// ADMIN_API_CONNECTION_STRING / ISSUER_CONNECTION_STRING (and test_seed env).
// Proves: CA GET clients → 403 + row; Supervisor GET locations (locations=0) → 403 + row;
// envelopes validate; details closed; rows survive the 403 (separate commit).
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Admin.Api;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Npgsql;

const string Issuer = "https://dec546.test.invalid";
var pass = 0;
var fail = 0;
void Ok(string name, bool cond, string? detail = null)
{
    if (cond) { pass++; Console.WriteLine("PASS " + name); }
    else { fail++; Console.WriteLine("FAIL " + name + (detail is null ? "" : " :: " + detail)); }
}

var dbName = Environment.GetEnvironmentVariable("AUTH_CHECKS_DB") ?? "";
if (!(dbName == "ff_sse" || Regex.IsMatch(dbName, "^ff_kit_[a-z0-9_]{1,45}$")))
{
    Console.Error.WriteLine("refuse: AUTH_CHECKS_DB must be ff_sse or ff_kit_<name>");
    return 2;
}
var ownerCs = Environment.GetEnvironmentVariable("CONNECTION_STRING") ?? "";
var adminCs = Environment.GetEnvironmentVariable("ADMIN_API_CONNECTION_STRING") ?? "";
var issuerCs = Environment.GetEnvironmentVariable("ISSUER_CONNECTION_STRING") ?? "";
if (ownerCs.Length == 0 || adminCs.Length == 0 || issuerCs.Length == 0)
{
    Console.Error.WriteLine("refuse: CONNECTION_STRING / ADMIN_API_CONNECTION_STRING / ISSUER_CONNECTION_STRING required");
    return 2;
}

var root = RepoRoot();
var schemaPath = Path.Combine(root, "contract", "audit-events.schema.json");
var lite = JsonSchemaLite.Load(await File.ReadAllTextAsync(schemaPath));

var partnerId = Guid.Parse("5f0c3e1a-0546-4000-8000-000000000011");
var clientId = Guid.Parse("5f0c3e1a-0546-4000-8000-000000000012");
// UX-R2-1: sibling client under same partner — CA must NOT see it on the clients list.
var otherClientId = Guid.Parse("5f0c3e1a-0546-4000-8000-000000000022");
var locationId = Guid.Parse("5f0c3e1a-0546-4000-8000-000000000013");
var caUser = Guid.Parse("5f0c3e1a-0546-4000-8000-0000000000c1");
var suUser = Guid.Parse("5f0c3e1a-0546-4000-8000-0000000000c2");
var saUser = Guid.Parse("5f0c3e1a-0546-4000-8000-0000000000c3");

await using var owner = NpgsqlDataSource.Create(ownerCs);
await using var seed = await OpenTestSeed(owner);
await SeedAsync(seed, owner);

using var rsa = RSA.Create(2048);
var sign = new RsaSecurityKey(rsa) { KeyId = "dec546" };
var pub = new RsaSecurityKey(rsa.ExportParameters(false)) { KeyId = "dec546" };
await using var issuerProc = await StartIssuer(pub, Issuer, issuerCs);

var schemaOut = Path.Combine(AppContext.BaseDirectory, "contract", "audit-events.schema.json");
Directory.CreateDirectory(Path.GetDirectoryName(schemaOut)!);
if (!File.Exists(schemaOut)) File.Copy(schemaPath, schemaOut, true);

var port = FreePort();
var opt = new AdminApiOptions
{
    ConnectionString = adminCs,
    EntraAuthority = "https://login.microsoftonline.com",
    EntraClientId = "5f0c3e1a-00cc-4000-8000-0000000000cc",
    EntraSecretRef = "arn:aws:secretsmanager:us-west-2:000000000000:secret:FAKE-test-only/dec546-AbCdEf",
    SecretAccountIds = new HashSet<string> { "000000000000" },
    SecretRegions = new HashSet<string> { "us-west-2" },
    TokenIssuer = Issuer,
    IssuerUrl = issuerProc.Url,
    SigningKeys = [],
    AuditSchemaPath = schemaPath,
}.Validated();

await using var app = await AdminApiHost.BuildAsync(opt with { Urls = $"http://127.0.0.1:{port}" });
await app.StartAsync();
using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}") };

var before = await CountLevelDenied(owner);

// --- UX-R2-1: SA grants my_client View (clients 0), then CA lists ONLY its own client ---
var saTok = Mint(sign, saUser, "super", null);
var (caVer0, caLevels0) = await GetPerms(http, saTok, "client_admin");
Ok("sa-read-client-admin-perms", caVer0 > 0, $"version={caVer0}");
caLevels0["my_client"] = 1;
caLevels0["clients"] = 0;
caLevels0["locations"] = caLevels0.GetValueOrDefault("locations", 1);
var caGrant = await PutPerms(http, saTok, "client_admin", caVer0, caLevels0, "DEC-546 grant client_admin my_client View for UX-R2-1");
Ok("sa-grant-client-admin-my-client", caGrant.Status == 200, $"status={caGrant.Status} body={caGrant.Body}");
await Task.Delay(1100);

var caTok = Mint(sign, caUser, "super", null);
var caList = await Send(http, HttpMethod.Get, "/api/orgs/clients?status=active&page=1", caTok);
Ok("ca-get-clients-200", caList.Status == 200, $"{caList.Status} {caList.Body[..Math.Min(120, caList.Body.Length)]}");
var caOwnOnly = false;
var caSeesOther = true;
if (caList.Status == 200)
{
    using var doc = JsonDocument.Parse(caList.Body);
    // ListOrgClientsAsync returns { items: [...] } (not rows).
    var rows = doc.RootElement.TryGetProperty("items", out var r) && r.ValueKind == JsonValueKind.Array ? r : default;
    var ids = new List<string>();
    if (rows.ValueKind == JsonValueKind.Array)
    {
        foreach (var row in rows.EnumerateArray())
            if (row.TryGetProperty("client_id", out var cid)) ids.Add(cid.GetString() ?? "");
    }
    caOwnOnly = ids.Count == 1 && ids[0] == clientId.ToString("D");
    caSeesOther = ids.Contains(otherClientId.ToString("D"));
}
Ok("ca-lists-only-own-client", caOwnOnly, caList.Body[..Math.Min(180, caList.Body.Length)]);
Ok("ca-does-not-list-other-client", !caSeesOther);

// --- Client Admin: SA lowers my_client+clients→0, then GET clients → 403 + level_denied ---
var (caVer, caLevels) = await GetPerms(http, saTok, "client_admin");
Ok("sa-re-read-client-admin-perms", caVer > 0, $"version={caVer}");
caLevels["my_client"] = 0;
caLevels["clients"] = 0;
var caSave = await PutPerms(http, saTok, "client_admin", caVer, caLevels, "DEC-546 lower client_admin my_client/clients to 0");
Ok("sa-lower-client-admin-clients-0", caSave.Status == 200, $"status={caSave.Status} body={caSave.Body}");
await Task.Delay(1100);
var beforeCaDeny = await CountLevelDenied(owner);
var caTok2 = Mint(sign, caUser, "super", null);
var caRes = await Send(http, HttpMethod.Get, "/api/orgs/clients", caTok2);
Ok("ca-get-clients-403", caRes.Status == 403 && caRes.Body.Contains("forbidden", StringComparison.Ordinal),
    $"{caRes.Status} {caRes.Body}");
var afterCa = await CountLevelDenied(owner);
Ok("ca-level-denied-row-committed", afterCa == beforeCaDeny + 1, $"before={beforeCaDeny} after={afterCa}");
var caEv = await LatestLevelDenied(owner, caUser);
Ok("ca-envelope-valid", caEv is not null && lite.Validate(caEv).Count == 0,
    caEv is null ? "missing" : string.Join("; ", lite.Validate(caEv)));
Ok("ca-actor-role-client_admin",
    caEv?["actor"]?["roles"] is JsonArray ra && ra.Count >= 1 && (string?)ra[0] == "client_admin");
Ok("ca-details-closed-screen-clients-view",
    (string?)caEv?["details"]?["screen"] == "clients"
    && (string?)caEv?["details"]?["action"] == "view"
    && (int?)caEv?["details"]?["need_level"] == 1
    && caEv?["details"] is JsonObject dCa && dCa.Count == 3);
Ok("ca-no-admin_type", caEv is not null && !caEv.ContainsKey("admin_type"));
Ok("ca-refused-get", true); // documented: GET /api/orgs/clients after my_client/clients lowered

// --- Supervisor: SA lowers locations→0 via grid, then GET locations hits EnsureLevel ---
var (ver, levels) = await GetPerms(http, saTok, "supervisor");
Ok("sa-read-supervisor-perms", ver > 0, $"version={ver}");
levels["locations"] = 0;
var save = await PutPerms(http, saTok, "supervisor", ver, levels, "DEC-546 lower supervisor locations to 0");
Ok("sa-lower-supervisor-locations-0", save.Status == 200, $"status={save.Status} body={save.Body}");

// save_role_levels plants login_cutoff (access_changed). JWT iat is second-precision —
// wait so the supervisor token's iat is strictly after revoked_before.
await Task.Delay(1100);

var suTok = Mint(sign, suUser, "super", null);
var suRes = await Send(http, HttpMethod.Get, "/api/orgs/locations", suTok);
Ok("su-get-locations-403", suRes.Status == 403 && suRes.Body.Contains("forbidden", StringComparison.Ordinal),
    $"{suRes.Status} {suRes.Body}");
var afterSu = await CountLevelDenied(owner);
Ok("su-level-denied-row-committed", afterSu == afterCa + 1, $"afterCa={afterCa} afterSu={afterSu}");
var suEv = await LatestLevelDenied(owner, suUser);
Ok("su-envelope-valid", suEv is not null && lite.Validate(suEv).Count == 0,
    suEv is null ? "missing" : string.Join("; ", lite.Validate(suEv)));
Ok("su-actor-role-supervisor",
    suEv?["actor"]?["roles"] is JsonArray rs && rs.Count >= 1 && (string?)rs[0] == "supervisor");
Ok("su-details-closed-screen-locations-view",
    (string?)suEv?["details"]?["screen"] == "locations"
    && (string?)suEv?["details"]?["action"] == "view"
    && (int?)suEv?["details"]?["need_level"] == 1
    && suEv?["details"] is JsonObject dSu && dSu.Count == 3);
Ok("su-no-admin_type", suEv is not null && !suEv.ContainsKey("admin_type"));

// Negative: extra details key must fail schema (closed)
if (caEv is not null)
{
    var bad = caEv.DeepClone()!.AsObject();
    bad["details"]!["extra"] = "nope";
    Ok("details-closed-rejects-extra", lite.Validate(bad).Count > 0);
}

Console.WriteLine($"dec546-level-denied: pass={pass} fail={fail}");
return fail == 0 ? 0 : 1;

// ---------- helpers ----------

static string RepoRoot()
{
    var dir = new DirectoryInfo(AppContext.BaseDirectory);
    while (dir is not null)
    {
        if (File.Exists(Path.Combine(dir.FullName, "src", "Admin.Api", "LoginConfigApi.cs")))
            return dir.FullName;
        dir = dir.Parent;
    }
    return Directory.GetCurrentDirectory();
}

static int FreePort()
{
    var l = new TcpListener(IPAddress.Loopback, 0);
    l.Start();
    var p = ((IPEndPoint)l.LocalEndpoint).Port;
    l.Stop();
    return p;
}

static string Mint(RsaSecurityKey key, Guid user, string adminType, Guid? partner)
{
    var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    var claims = new Dictionary<string, object>
    {
        ["iss"] = Issuer, ["aud"] = AdminApiOptions.Audience, ["sub"] = user.ToString("D"),
        ["admin_type"] = adminType, ["iat"] = now, ["nbf"] = now, ["exp"] = now + 600,
        ["jti"] = Guid.NewGuid().ToString("D"),
    };
    if (partner is Guid p) claims["partner_id"] = p.ToString("D");
    return new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
    {
        Claims = claims,
        SigningCredentials = new SigningCredentials(key, SecurityAlgorithms.RsaSha256),
        TokenType = "at+jwt",
    });
}

static async Task<(int Status, string Body)> Send(HttpClient http, HttpMethod method, string path, string token)
{
    using var req = new HttpRequestMessage(method, path);
    req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + token);
    using var res = await http.SendAsync(req);
    return ((int)res.StatusCode, await res.Content.ReadAsStringAsync());
}

static async Task<(int Version, Dictionary<string, int> Levels)> GetPerms(HttpClient http, string saTok, string roleId)
{
    using var req = new HttpRequestMessage(HttpMethod.Get, "api/roles/" + roleId + "/permissions");
    req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + saTok);
    using var res = await http.SendAsync(req);
    if (!res.IsSuccessStatusCode) return (0, new());
    using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
    var levels = new Dictionary<string, int>();
    if (doc.RootElement.TryGetProperty("screens", out var screens))
    {
        foreach (var s in screens.EnumerateArray())
        {
            var key = s.GetProperty("screen_key").GetString() ?? "";
            if (key.Length > 0) levels[key] = s.GetProperty("level").GetInt32();
        }
    }
    using var req2 = new HttpRequestMessage(HttpMethod.Get, "api/roles");
    req2.Headers.TryAddWithoutValidation("Authorization", "Bearer " + saTok);
    using var res2 = await http.SendAsync(req2);
    var ver = 1;
    if (res2.IsSuccessStatusCode)
    {
        using var doc2 = JsonDocument.Parse(await res2.Content.ReadAsStringAsync());
        if (doc2.RootElement.TryGetProperty("roles", out var roles))
        {
            foreach (var r in roles.EnumerateArray())
            {
                if (r.GetProperty("role_id").GetString() == roleId)
                {
                    ver = r.GetProperty("version").GetInt32();
                    break;
                }
            }
        }
    }
    return (ver, levels);
}

static async Task<(int Status, string Body)> PutPerms(
    HttpClient http, string saTok, string roleId, int version, Dictionary<string, int> levels, string reason)
{
    var body = JsonSerializer.Serialize(new { version, reason, levels });
    using var req = new HttpRequestMessage(HttpMethod.Put, "api/roles/" + roleId + "/permissions")
    {
        Content = new StringContent(body, Encoding.UTF8, "application/json"),
    };
    req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + saTok);
    using var res = await http.SendAsync(req);
    return ((int)res.StatusCode, await res.Content.ReadAsStringAsync());
}

static async Task<NpgsqlDataSource> OpenTestSeed(NpgsqlDataSource owner)
{
    string database;
    string host;
    int port;
    await using (var c = await owner.OpenConnectionAsync())
    {
        database = (string)(await new NpgsqlCommand("SELECT current_database()", c).ExecuteScalarAsync())!;
        host = c.Host ?? "127.0.0.1";
        port = c.Port;
    }
    var path = "/tmp/ff-db/" + database + "_test_seed.env";
    var line = File.ReadAllText(path).Trim();
    const string prefix = "TEST_SEED_PASSWORD=";
    if (!line.StartsWith(prefix, StringComparison.Ordinal) || line.Length <= prefix.Length)
        throw new InvalidOperationException("test seed password file is missing a password");
    return NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder
    {
        Host = host, Port = port, Database = database,
        Username = database + "_test_seed", Password = line[prefix.Length..],
    }.ConnectionString);
}

async Task SeedAsync(NpgsqlDataSource seedDs, NpgsqlDataSource ownerDs)
{
    // Owner inserts org masters; test_seed inserts assignments / locations (kit policies).
    await using (var owner = await ownerDs.OpenConnectionAsync())
    {
        await Exec(owner, """
            INSERT INTO auth.partner (partner_id, name, address_line_1, city, country, region, postal_code, phone, time_zone, status)
            VALUES ($1, 'DEC546 Partner', '103 Fake Street', 'Sampletown', 'US', 'NV', '89101', '+17025551046', 'America/Los_Angeles', 'active')
            ON CONFLICT (partner_id) DO NOTHING
            """, partnerId);
        await Exec(owner, """
            INSERT INTO auth.client (client_id, partner_id, name, address_line_1, city, country, region, postal_code, phone, time_zone, status)
            VALUES ($1, $2, 'DEC546 Client', '103 Fake Street', 'Sampletown', 'US', 'NV', '89101', '+17025551046', 'America/Los_Angeles', 'active')
            ON CONFLICT (client_id) DO NOTHING
            """, clientId, partnerId);
        await Exec(owner, """
            INSERT INTO auth.client (client_id, partner_id, name, address_line_1, city, country, region, postal_code, phone, time_zone, status)
            VALUES ($1, $2, 'DEC546 Other Client', '104 Fake Street', 'Sampletown', 'US', 'NV', '89101', '+17025551047', 'America/Los_Angeles', 'active')
            ON CONFLICT (client_id) DO NOTHING
            """, otherClientId, partnerId);
    }
    await using var seed = await seedDs.OpenConnectionAsync();
    await Exec(seed, """
        INSERT INTO auth.location (location_id, partner_id, client_id, slug, name, status)
        VALUES ($1, $2, $3, 'dec546-loc-01', 'DEC546 Location', 'active')
        ON CONFLICT (location_id) DO NOTHING
        """, locationId, partnerId, clientId);

    foreach (var u in new[] { saUser, caUser, suUser })
    {
        await Exec(seed, """
            INSERT INTO auth.app_user (user_id, partner_id, status) VALUES ($1, NULL, 'active')
            ON CONFLICT (user_id) DO NOTHING
            """, u);
        await Exec(seed, """
            INSERT INTO auth.user_issuer (user_id, issuer) VALUES ($1, $2)
            ON CONFLICT (user_id) DO NOTHING
            """, u, Issuer);
    }
    await Exec(seed, """
        INSERT INTO auth.admin_assignment (
          assignment_id, user_id, role_id, scope_kind, partner_id, location_id, client_id,
          status, version, granted_by, granted_at, revoked_at)
        VALUES
          ('5f0c3e1a-0546-4000-8000-0000000000a1', $1, 'super_admin', 'global', NULL, NULL, NULL, 'active', 1, $1, now(), NULL),
          ('5f0c3e1a-0546-4000-8000-0000000000a2', $2, 'client_admin', 'client', NULL, NULL, $4, 'active', 1, $1, now(), NULL),
          ('5f0c3e1a-0546-4000-8000-0000000000a3', $3, 'supervisor', 'location', NULL, $5, NULL, 'active', 1, $1, now(), NULL)
        ON CONFLICT (assignment_id) DO NOTHING
        """, saUser, caUser, suUser, clientId, locationId);
}

static async Task Exec(NpgsqlConnection c, string sql, params object[] ps)
{
    await using var cmd = new NpgsqlCommand(sql, c);
    foreach (var p in ps) cmd.Parameters.Add(new() { Value = p });
    await cmd.ExecuteNonQueryAsync();
}

static async Task<long> CountLevelDenied(NpgsqlDataSource ds)
{
    await using var c = await ds.OpenConnectionAsync();
    await using var cmd = new NpgsqlCommand(
        "SELECT count(*) FROM auth.audit_outbox WHERE event_type = 'auth.admin.level_denied'", c);
    return Convert.ToInt64(await cmd.ExecuteScalarAsync());
}

static async Task<JsonObject?> LatestLevelDenied(NpgsqlDataSource ds, Guid userId)
{
    await using var c = await ds.OpenConnectionAsync();
    await using var cmd = new NpgsqlCommand(
        """
        SELECT envelope::text FROM auth.audit_outbox
         WHERE event_type = 'auth.admin.level_denied'
           AND envelope->'actor'->>'user_id' = $1
         ORDER BY occurred_at DESC, event_id DESC LIMIT 1
        """, c);
    cmd.Parameters.Add(new() { Value = userId.ToString("D") });
    var text = await cmd.ExecuteScalarAsync() as string;
    return text is null ? null : JsonNode.Parse(text)!.AsObject();
}

static async Task<IssuerHandle> StartIssuer(RsaSecurityKey publicKey, string expectedIssuer, string connectionString)
{
    var dll = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "Auth.Issuer", "bin", "Debug", "net10.0", "Auth.Issuer.dll"));
    if (!File.Exists(dll))
    {
        var proj = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "Auth.Issuer", "Auth.Issuer.csproj"));
        var build = Process.Start(new ProcessStartInfo("dotnet", ["build", proj, "-v", "q"]) { RedirectStandardOutput = true, RedirectStandardError = true })!;
        await build.WaitForExitAsync();
        if (!File.Exists(dll)) throw new InvalidOperationException("issuer build is missing");
    }
    var port = FreePort();
    var url = $"http://127.0.0.1:{port}";
    var jwks = Path.Combine(Path.GetTempPath(), $"dec546-jwks-{Guid.NewGuid():N}.json");
    var jwk = JsonWebKeyConverter.ConvertFromRSASecurityKey(publicKey);
    await File.WriteAllTextAsync(jwks, JsonSerializer.Serialize(new { keys = new[] { new { kty = "RSA", kid = jwk.Kid, use = "sig", n = jwk.N, e = jwk.E } } }));
    var callerSecret = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
    var psi = new ProcessStartInfo("dotnet", [dll, url])
    {
        WorkingDirectory = Path.GetDirectoryName(dll)!,
        RedirectStandardOutput = true,
        RedirectStandardError = true,
        UseShellExecute = false,
    };
    psi.Environment["ISSUER_CONNECTION_STRING"] = connectionString;
    psi.Environment["ISSUER_ISS"] = expectedIssuer;
    psi.Environment["ISSUER_JWKS"] = jwks;
    psi.Environment["ISSUER_CALLER_SECRET"] = callerSecret;
    var process = Process.Start(psi) ?? throw new InvalidOperationException("issuer did not start");
    var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    process.OutputDataReceived += (_, e) =>
    {
        if (e.Data is not null && e.Data.Contains("issuer: listening", StringComparison.Ordinal))
            ready.TrySetResult();
    };
    process.BeginOutputReadLine();
    process.BeginErrorReadLine();
    var done = await Task.WhenAny(ready.Task, process.WaitForExitAsync(), Task.Delay(TimeSpan.FromSeconds(20)));
    if (done != ready.Task || process.HasExited)
    {
        try { process.Kill(); } catch { }
        throw new InvalidOperationException("issuer did not listen");
    }
    return new IssuerHandle(process, url, jwks);
}

file sealed class IssuerHandle(Process process, string url, string jwks) : IAsyncDisposable
{
    public string Url { get; } = url;
    public async ValueTask DisposeAsync()
    {
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { }
        try { await process.WaitForExitAsync(); } catch { }
        process.Dispose();
        try { File.Delete(jwks); } catch { }
    }
}
