// DEC-612: pin EnsureSuperAdmin action/need_level mapping for the 7 role-screen call sites.
// Live: PA blocked call per site → 403 + exactly one level_denied with expected action/need_level.
// Source pin is a second layer. CreateRole action is "edit" pending owner ruling (easy to change).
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

namespace Dec444.Checks;

public static class Dec612RolesAuditMapping
{
    const string IssuerName = "https://dec612-map.test.invalid";

    // DEC-616: blocked Create audits action "create" at Edit need (2).
    const string CreateAction = "create";
    const int CreateNeed = 2;

    public static async Task<int> RunAsync()
    {
        var pass = 0;
        var fail = 0;
        void Ok(string name, bool cond, string? detail = null)
        {
            if (cond) { pass++; Console.WriteLine($"PASS {name}"); }
            else { fail++; Console.WriteLine($"FAIL {name}{(detail is null ? "" : " :: " + detail)}"); }
        }

        var root = RepoRoot();
        var rolesPath = Path.Combine(root, "src", "Admin.Api", "LoginConfigApi.Roles.cs");
        var roles = await File.ReadAllTextAsync(rolesPath);

        // Source pin (second layer): EnsureSuperAdmin need within ~300 chars of the method name
        // (bounded so Put cannot falsely match Create's Edit).
        bool SrcNeed(string method, string need) =>
            Regex.IsMatch(roles,
                method + @"[\s\S]{0,300}?EnsureSuperAdmin\(\s*who\s*,\s*ScreenLevels\." + need + @"\s*\)",
                RegexOptions.Singleline);

        Ok("src-list-roles-view", SrcNeed("ListRolesAsync", "View"));
        Ok("src-get-perms-view", SrcNeed("GetRolePermissionsAsync", "View"));
        Ok("src-put-perms-edit", SrcNeed("PutRolePermissionsAsync", "Edit"));
        Ok("src-create-edit-need",
            Regex.IsMatch(roles,
                @"CreateRoleAsync[\s\S]{0,300}?EnsureSuperAdmin\(\s*who\s*,\s*ScreenLevels\.Edit\b",
                RegexOptions.Singleline));
        Ok("src-create-action-create",
            Regex.IsMatch(roles,
                @"CreateRoleAsync[\s\S]{0,300}?EnsureSuperAdmin\(\s*who\s*,\s*ScreenLevels\.Edit\s*,\s*""create""\s*\)",
                RegexOptions.Singleline));
        Ok("src-rename-edit", SrcNeed("RenameRoleAsync", "Edit"));
        Ok("src-set-active-delete", SrcNeed("SetRoleActiveAsync", "Delete"));
        Ok("src-release-check-view", SrcNeed("ReleaseCheckAsync", "View"));

        var dbName = Environment.GetEnvironmentVariable("AUTH_CHECKS_DB") ?? "";
        if (!Regex.IsMatch(dbName, "^ff_kit_[a-z0-9_]{1,45}$"))
        {
            Console.Error.WriteLine("refuse: AUTH_CHECKS_DB must be ff_kit_*");
            return fail == 0 ? 2 : 1;
        }
        var ownerCs = Environment.GetEnvironmentVariable("CONNECTION_STRING") ?? "";
        var adminCs = Environment.GetEnvironmentVariable("ADMIN_API_CONNECTION_STRING") ?? "";
        var issuerCs = Environment.GetEnvironmentVariable("ISSUER_CONNECTION_STRING") ?? "";
        if (ownerCs.Length == 0 || adminCs.Length == 0 || issuerCs.Length == 0)
        {
            Console.Error.WriteLine("refuse: CONNECTION_STRING / ADMIN_API_CONNECTION_STRING / ISSUER_CONNECTION_STRING required");
            return fail == 0 ? 2 : 1;
        }

        var schemaPath = Path.Combine(root, "contract", "audit-events.schema.json");
        var lite = JsonSchemaLite.Load(await File.ReadAllTextAsync(schemaPath));

        var partnerId = Guid.Parse("5f0c3e1a-0612-4000-8000-000000000021");
        var clientId = Guid.Parse("5f0c3e1a-0612-4000-8000-000000000022");
        var locationId = Guid.Parse("5f0c3e1a-0612-4000-8000-000000000023");
        var saUser = Guid.Parse("5f0c3e1a-0612-4000-8000-0000000000c1");
        var paUser = Guid.Parse("5f0c3e1a-0612-4000-8000-0000000000c2");
        var caUser = Guid.Parse("5f0c3e1a-0612-4000-8000-0000000000c3");
        var laUser = Guid.Parse("5f0c3e1a-0612-4000-8000-0000000000c4");

        await using var owner = NpgsqlDataSource.Create(ownerCs);
        await SeedAsync(owner, await OpenTestSeed(owner), saUser, paUser, caUser, laUser, partnerId, clientId, locationId);

        using var rsa = RSA.Create(2048);
        var sign = new RsaSecurityKey(rsa) { KeyId = "dec612map" };
        var pub = new RsaSecurityKey(rsa.ExportParameters(false)) { KeyId = "dec612map" };
        await using var issuerProc = await StartIssuer(root, pub, IssuerName, issuerCs);

        var port = FreePort();
        var opt = new AdminApiOptions
        {
            ConnectionString = adminCs,
            EntraAuthority = "https://login.microsoftonline.com",
            EntraClientId = "5f0c3e1a-00cc-4000-8000-0000000000cc",
            EntraSecretRef = "arn:aws:secretsmanager:us-west-2:000000000000:secret:FAKE-test-only/dec612map-AbCdEf",
            SecretAccountIds = new HashSet<string> { "000000000000" },
            SecretRegions = new HashSet<string> { "us-west-2" },
            TokenIssuer = IssuerName,
            IssuerUrl = issuerProc.Url,
            SigningKeys = [],
            AuditSchemaPath = schemaPath,
            Urls = $"http://127.0.0.1:{port}",
        }.Validated();
        await using var app = await AdminApiHost.BuildAsync(opt);
        await app.StartAsync();
        using var http = new HttpClient { BaseAddress = new Uri(opt.Urls.TrimEnd('/') + "/") };

        var tok = Mint(sign, paUser, "partner", partnerId);
        var cases = new (string Name, HttpMethod Method, string Path, string? Body, string Action, int Need)[]
        {
            ("list", HttpMethod.Get, "api/roles", null, "view", 1),
            ("get-perms", HttpMethod.Get, "api/roles/partner_admin/permissions", null, "view", 1),
            ("put-perms", HttpMethod.Put, "api/roles/partner_admin/permissions",
                """{"version":1,"reason":"DEC-612 map put","levels":{"partners":1}}""", "edit", 2),
            ("create", HttpMethod.Post, "api/roles",
                """{"name":"dec612-map-role","reason":"DEC-612 map create"}""", CreateAction, CreateNeed),
            ("rename", HttpMethod.Post, "api/roles/partner_admin/rename",
                """{"version":1,"name":"nope","reason":"DEC-612 map rename"}""", "edit", 2),
            ("set-active", HttpMethod.Post, "api/roles/partner_admin/active",
                """{"version":1,"active":false,"reason":"DEC-612 map deactivate"}""", "delete", 3),
            ("release-check", HttpMethod.Get, "api/roles/release-check", null, "view", 1),
        };

        foreach (var c in cases)
        {
            var before = await CountLevelDenied(owner);
            var res = await Send(http, c.Method, c.Path, tok, c.Body);
            Ok($"live-{c.Name}-403", res.Status == 403 && res.Body.Contains("forbidden", StringComparison.Ordinal),
                $"{res.Status} {res.Body}");
            var after = await CountLevelDenied(owner);
            Ok($"live-{c.Name}-one-row", after == before + 1, $"before={before} after={after}");
            var ev = await LatestLevelDenied(owner, paUser);
            Ok($"live-{c.Name}-schema",
                ev is not null && lite.Validate(ev).Count == 0,
                ev is null ? "missing" : string.Join("; ", lite.Validate(ev)));
            Ok($"live-{c.Name}-action-need",
                (string?)ev?["details"]?["action"] == c.Action
                && (int?)ev?["details"]?["need_level"] == c.Need
                && (string?)ev?["details"]?["screen"] == "roles",
                $"got action={(string?)ev?["details"]?["action"]} need={(int?)ev?["details"]?["need_level"]} want {c.Action}/{c.Need}");
        }

        // DEC-616: blocked Create for PA, CA, LA → action create / need 2, schema-valid.
        var createActors = new (string Label, Guid User, string AdminType, Guid? Partner)[]
        {
            ("pa", paUser, "partner", partnerId),
            ("ca", caUser, "super", null),
            ("la", laUser, "super", null),
        };
        foreach (var a in createActors)
        {
            var cTok = Mint(sign, a.User, a.AdminType, a.Partner);
            var before = await CountLevelDenied(owner);
            var res = await Send(http, HttpMethod.Post, "api/roles", cTok,
                """{"name":"dec616-create-role","reason":"DEC-616 blocked create"}""");
            Ok($"{a.Label}-create-403", res.Status == 403 && res.Body.Contains("forbidden", StringComparison.Ordinal),
                $"{res.Status} {res.Body}");
            Ok($"{a.Label}-create-one-row", await CountLevelDenied(owner) == before + 1);
            var ev = await LatestLevelDenied(owner, a.User);
            Ok($"{a.Label}-create-schema",
                ev is not null && lite.Validate(ev).Count == 0,
                ev is null ? "missing" : string.Join("; ", lite.Validate(ev)));
            Ok($"{a.Label}-create-action-create-need-2",
                (string?)ev?["details"]?["action"] == "create"
                && (int?)ev?["details"]?["need_level"] == 2
                && (string?)ev?["details"]?["screen"] == "roles",
                $"got action={(string?)ev?["details"]?["action"]} need={(int?)ev?["details"]?["need_level"]}");
        }

        var saTok = Mint(sign, saUser, "super", null);
        var saList = await Send(http, HttpMethod.Get, "api/roles", saTok);
        Ok("sa-list-200", saList.Status == 200, $"{saList.Status}");

        await app.StopAsync();
        Console.WriteLine($"dec612: pass={pass} fail={fail}");
        return fail == 0 ? 0 : 1;
    }

    static string Mint(RsaSecurityKey key, Guid user, string adminType, Guid? partner)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var claims = new Dictionary<string, object>
        {
            ["iss"] = IssuerName, ["aud"] = AdminApiOptions.Audience, ["sub"] = user.ToString("D"),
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

    static async Task<(int Status, string Body)> Send(
        HttpClient http, HttpMethod method, string path, string token, string? json = null)
    {
        using var req = new HttpRequestMessage(method, path);
        req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + token);
        if (json is not null)
            req.Content = new StringContent(json, Encoding.UTF8, "application/json");
        using var res = await http.SendAsync(req);
        return ((int)res.StatusCode, await res.Content.ReadAsStringAsync());
    }

    static async Task<long> CountLevelDenied(NpgsqlDataSource owner)
    {
        await using var c = await owner.OpenConnectionAsync();
        await using var cmd = new NpgsqlCommand(
            "SELECT count(*) FROM auth.audit_outbox WHERE event_type = 'auth.admin.level_denied'", c);
        return (long)(await cmd.ExecuteScalarAsync())!;
    }

    static async Task<JsonObject?> LatestLevelDenied(NpgsqlDataSource owner, Guid actor)
    {
        await using var c = await owner.OpenConnectionAsync();
        await using var cmd = new NpgsqlCommand("""
            SELECT envelope::text FROM auth.audit_outbox
             WHERE event_type = 'auth.admin.level_denied'
               AND envelope->'actor'->>'user_id' = $1
             ORDER BY occurred_at DESC NULLS LAST, event_id DESC
             LIMIT 1
            """, c);
        cmd.Parameters.Add(new() { Value = actor.ToString("D") });
        var raw = await cmd.ExecuteScalarAsync() as string;
        return raw is null ? null : JsonNode.Parse(raw) as JsonObject;
    }

    static async Task SeedAsync(
        NpgsqlDataSource ownerDs, NpgsqlDataSource seedDs,
        Guid sa, Guid pa, Guid ca, Guid la, Guid partnerId, Guid clientId, Guid locationId)
    {
        await using (var owner = await ownerDs.OpenConnectionAsync())
        {
            await Exec(owner, """
                INSERT INTO auth.partner (partner_id, name, address_line_1, city, country, region, postal_code, phone, time_zone, status)
                VALUES ($1, 'DEC612Map Partner', '1 Fake St', 'Sampletown', 'US', 'NV', '89101', '+17025551046', 'America/Los_Angeles', 'active')
                ON CONFLICT (partner_id) DO NOTHING
                """, partnerId);
            await Exec(owner, """
                INSERT INTO auth.client (client_id, partner_id, name, address_line_1, city, country, region, postal_code, phone, time_zone, status)
                VALUES ($1, $2, 'DEC612Map Client', '2 Fake St', 'Sampletown', 'US', 'NV', '89101', '+17025551047', 'America/Los_Angeles', 'active')
                ON CONFLICT (client_id) DO NOTHING
                """, clientId, partnerId);
        }
        await using var seed = await seedDs.OpenConnectionAsync();
        await Exec(seed, """
            INSERT INTO auth.location (location_id, partner_id, client_id, slug, name, status)
            VALUES ($1, $2, $3, 'dec612map-loc', 'DEC612Map Loc', 'active')
            ON CONFLICT (location_id) DO NOTHING
            """, locationId, partnerId, clientId);
        foreach (var u in new[] { sa, pa, ca, la })
        {
            await Exec(seed, """
                INSERT INTO auth.app_user (user_id, partner_id, status) VALUES ($1, NULL, 'active')
                ON CONFLICT (user_id) DO NOTHING
                """, u);
            await Exec(seed, """
                INSERT INTO auth.user_issuer (user_id, issuer) VALUES ($1, $2)
                ON CONFLICT DO NOTHING
                """, u, IssuerName);
        }
        await Exec(seed, """
            INSERT INTO auth.admin_assignment (
              assignment_id, user_id, role_id, scope_kind, partner_id, location_id, client_id,
              status, version, granted_by, granted_at, revoked_at)
            VALUES
              ('5f0c3e1a-0612-4000-8000-0000000000d1', $1, 'super_admin', 'global', NULL, NULL, NULL, 'active', 1, $1, now(), NULL),
              ('5f0c3e1a-0612-4000-8000-0000000000d2', $2, 'partner_admin', 'partner', $5, NULL, NULL, 'active', 1, $1, now(), NULL),
              ('5f0c3e1a-0612-4000-8000-0000000000d3', $3, 'client_admin', 'client', NULL, NULL, $6, 'active', 1, $1, now(), NULL),
              ('5f0c3e1a-0612-4000-8000-0000000000d4', $4, 'supervisor', 'location', NULL, $7, NULL, 'active', 1, $1, now(), NULL)
            ON CONFLICT (assignment_id) DO NOTHING
            """, sa, pa, ca, la, partnerId, clientId, locationId);
    }

    static async Task Exec(NpgsqlConnection c, string sql, params object[] ps)
    {
        await using var cmd = new NpgsqlCommand(sql, c);
        foreach (var p in ps) cmd.Parameters.Add(new() { Value = p });
        await cmd.ExecuteNonQueryAsync();
    }

    static async Task<NpgsqlDataSource> OpenTestSeed(NpgsqlDataSource owner)
    {
        string database; string host; int port;
        await using (var c = await owner.OpenConnectionAsync())
        {
            database = (string)(await new NpgsqlCommand("SELECT current_database()", c).ExecuteScalarAsync())!;
            host = c.Host ?? "127.0.0.1";
            port = c.Port;
        }
        var path = "/tmp/ff-db/" + database + "_test_seed.env";
        var line = File.ReadAllText(path).Trim();
        const string prefix = "TEST_SEED_PASSWORD=";
        return NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder
        {
            Host = host, Port = port, Database = database,
            Username = database + "_test_seed", Password = line[prefix.Length..],
        }.ConnectionString);
    }

    sealed class IssuerHandle : IAsyncDisposable
    {
        public required string Url { get; init; }
        public required Process Process { get; init; }
        public required string JwksPath { get; init; }
        public async ValueTask DisposeAsync()
        {
            try { Process.Kill(entireProcessTree: true); } catch { }
            try { await Process.WaitForExitAsync(); } catch { }
            try { File.Delete(JwksPath); } catch { }
        }
    }

    static async Task<IssuerHandle> StartIssuer(string root, RsaSecurityKey publicKey, string expectedIssuer, string connectionString)
    {
        var dll = Path.Combine(root, "src", "Auth.Issuer", "bin", "Release", "net10.0", "Auth.Issuer.dll");
        if (!File.Exists(dll))
        {
            var p = Process.Start(new ProcessStartInfo("dotnet",
                ["build", Path.Combine(root, "src", "Auth.Issuer", "Auth.Issuer.csproj"), "-c", "Release", "-v", "q", "--nologo"])
            { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false })!;
            p.WaitForExit(120_000);
            dll = Path.Combine(root, "src", "Auth.Issuer", "bin", "Release", "net10.0", "Auth.Issuer.dll");
        }
        var port = FreePort();
        var url = $"http://127.0.0.1:{port}";
        var jwks = Path.Combine(Path.GetTempPath(), $"dec612map-jwks-{Guid.NewGuid():N}.json");
        var jwk = JsonWebKeyConverter.ConvertFromRSASecurityKey(publicKey);
        await File.WriteAllTextAsync(jwks, JsonSerializer.Serialize(new { keys = new[] { new { kty = "RSA", kid = jwk.Kid, use = "sig", n = jwk.N, e = jwk.E } } }));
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
        psi.Environment["ISSUER_CALLER_SECRET"] = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        var proc = Process.Start(psi) ?? throw new InvalidOperationException("issuer did not start");
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        proc.OutputDataReceived += (_, e) =>
        {
            if (e.Data is not null && e.Data.Contains("issuer: listening", StringComparison.Ordinal))
                ready.TrySetResult();
        };
        proc.BeginOutputReadLine();
        proc.BeginErrorReadLine();
        var done = await Task.WhenAny(ready.Task, proc.WaitForExitAsync(), Task.Delay(TimeSpan.FromSeconds(20)));
        if (done != ready.Task || proc.HasExited)
        {
            try { proc.Kill(); } catch { }
            throw new InvalidOperationException("issuer did not listen");
        }
        return new IssuerHandle { Url = url, Process = proc, JwksPath = jwks };
    }

    static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var p = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return p;
    }

    static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "src", "Admin.Api")))
                return dir.FullName;
            dir = dir.Parent;
        }
        return Directory.GetCurrentDirectory();
    }
}
