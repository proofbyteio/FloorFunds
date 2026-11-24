// DEC-605: non-SA role-grid calls return 403 and write schema-valid level_denied with screen "roles".
// Live: PA / CA / LA each GET + PUT role permissions → 403 + exactly one new level_denied row.
// Mutant: remove "roles" from the schema enum → validation must fail the test.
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

public static class Dec605RolesLevelDenied
{
    const string IssuerName = "https://dec605-roles.test.invalid";

    public static async Task<int> RunAsync()
    {
        var pass = 0;
        var fail = 0;
        void Ok(string name, bool cond, string? detail = null)
        {
            if (cond) { pass++; Console.WriteLine($"PASS {name}"); }
            else { fail++; Console.WriteLine($"FAIL {name}{(detail is null ? "" : " :: " + detail)}"); }
        }

        var dbName = Environment.GetEnvironmentVariable("AUTH_CHECKS_DB") ?? "";
        if (!Regex.IsMatch(dbName, "^ff_kit_[a-z0-9_]{1,45}$"))
        {
            Console.Error.WriteLine("refuse: AUTH_CHECKS_DB must be ff_kit_*");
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
        var schemaText = await File.ReadAllTextAsync(schemaPath);
        Ok("schema-allows-roles-target-id",
            Regex.IsMatch(schemaText, @"target[\s\S]{0,400}?""id"":\s*\{\s*""enum"":\s*\[[^\]]*""roles"""));
        Ok("schema-allows-roles-details-screen",
            Regex.IsMatch(schemaText, @"details[\s\S]{0,500}?""screen"":\s*\{\s*""enum"":\s*\[[^\]]*""roles"""));

        var lite = JsonSchemaLite.Load(schemaText);

        var partnerId = Guid.Parse("5f0c3e1a-0605-4000-8000-000000000011");
        var clientId = Guid.Parse("5f0c3e1a-0605-4000-8000-000000000012");
        var locationId = Guid.Parse("5f0c3e1a-0605-4000-8000-000000000013");
        var saUser = Guid.Parse("5f0c3e1a-0605-4000-8000-0000000000a1");
        var paUser = Guid.Parse("5f0c3e1a-0605-4000-8000-0000000000a2");
        var caUser = Guid.Parse("5f0c3e1a-0605-4000-8000-0000000000a3");
        var laUser = Guid.Parse("5f0c3e1a-0605-4000-8000-0000000000a4");

        await using var owner = NpgsqlDataSource.Create(ownerCs);
        await using var seed = await OpenTestSeed(owner);
        await SeedAsync(seed, owner, saUser, paUser, caUser, laUser, partnerId, clientId, locationId);

        using var rsa = RSA.Create(2048);
        var sign = new RsaSecurityKey(rsa) { KeyId = "dec605" };
        var pub = new RsaSecurityKey(rsa.ExportParameters(false)) { KeyId = "dec605" };
        await using var issuerProc = await StartIssuer(root, pub, IssuerName, issuerCs);

        var port = FreePort();
        var opt = new AdminApiOptions
        {
            ConnectionString = adminCs,
            EntraAuthority = "https://login.microsoftonline.com",
            EntraClientId = "5f0c3e1a-00cc-4000-8000-0000000000cc",
            EntraSecretRef = "arn:aws:secretsmanager:us-west-2:000000000000:secret:FAKE-test-only/dec605-AbCdEf",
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

        var actors = new (string Label, Guid User, string AdminType, Guid? Partner, string RoleClaim)[]
        {
            ("pa", paUser, "partner", partnerId, "partner_admin"),
            ("ca", caUser, "super", null, "client_admin"),
            ("la", laUser, "super", null, "supervisor"),
        };

        foreach (var a in actors)
        {
            var tok = Mint(sign, a.User, a.AdminType, a.Partner);
            // Read
            var before = await CountLevelDenied(owner);
            var get = await Send(http, HttpMethod.Get, "api/roles", tok);
            Ok($"{a.Label}-get-roles-403", get.Status == 403 && get.Body.Contains("forbidden", StringComparison.Ordinal),
                $"{get.Status} {get.Body}");
            var afterGet = await CountLevelDenied(owner);
            Ok($"{a.Label}-get-one-level-denied", afterGet == before + 1, $"before={before} after={afterGet}");
            var evGet = await LatestLevelDenied(owner, a.User);
            Ok($"{a.Label}-get-schema-valid",
                evGet is not null && lite.Validate(evGet).Count == 0,
                evGet is null ? "missing" : string.Join("; ", lite.Validate(evGet)));
            Ok($"{a.Label}-get-screen-roles",
                (string?)evGet?["details"]?["screen"] == "roles"
                && (string?)evGet?["target"]?["id"] == "roles");
            Ok($"{a.Label}-get-actor-role",
                evGet?["actor"]?["roles"] is JsonArray ra
                && ra.Any(x => (string?)x == a.RoleClaim));

            // Write
            before = await CountLevelDenied(owner);
            var put = await Send(http, HttpMethod.Put, "api/roles/partner_admin/permissions", tok,
                """{"version":1,"reason":"DEC-605 non-SA write","levels":{"partners":1}}""");
            Ok($"{a.Label}-put-perms-403", put.Status == 403 && put.Body.Contains("forbidden", StringComparison.Ordinal),
                $"{put.Status} {put.Body}");
            var afterPut = await CountLevelDenied(owner);
            Ok($"{a.Label}-put-one-level-denied", afterPut == before + 1, $"before={before} after={afterPut}");
            var evPut = await LatestLevelDenied(owner, a.User);
            Ok($"{a.Label}-put-schema-valid",
                evPut is not null && lite.Validate(evPut).Count == 0,
                evPut is null ? "missing" : string.Join("; ", lite.Validate(evPut)));
            Ok($"{a.Label}-put-screen-roles",
                (string?)evPut?["details"]?["screen"] == "roles");
        }

        // Mutant: strip "roles" from both enums → latest event must fail schema validation.
        var mutantSchema = schemaText
            .Replace(", \"roles\"]", "]", StringComparison.Ordinal)
            .Replace(", \"roles\" ]", "]", StringComparison.Ordinal);
        // Also handle without space variants from our edit
        mutantSchema = Regex.Replace(mutantSchema,
            @"""sign_in_config"",\s*""roles""",
            "\"sign_in_config\"");
        Ok("mutant-roles-removed-from-schema",
            !mutantSchema.Contains("\"roles\"", StringComparison.Ordinal)
            || mutantSchema.IndexOf("\"roles\"", StringComparison.Ordinal)
                == mutantSchema.IndexOf("\"roles\": { \"type\": \"array\"", StringComparison.Ordinal));
        // Stronger: enums no longer list roles as screen/id value
        Ok("mutant-enums-lack-roles-value",
            !Regex.IsMatch(mutantSchema, @"enum"":\s*\[[^\]]*""roles""[^\]]*\]\s*\}\s*,\s*""action"""));
        var mutantLite = JsonSchemaLite.Load(mutantSchema);
        var sample = await LatestLevelDenied(owner, paUser);
        Ok("mutant-schema-rejects-roles-event",
            sample is not null && mutantLite.Validate(sample).Count > 0,
            sample is null ? "missing sample" : string.Join("; ", mutantLite.Validate(sample)));

        await app.StopAsync();
        Console.WriteLine($"dec605: pass={pass} fail={fail}");
        return fail == 0 ? 0 : 1;
    }

    static async Task SeedAsync(
        NpgsqlDataSource seedDs, NpgsqlDataSource ownerDs,
        Guid sa, Guid pa, Guid ca, Guid la, Guid partnerId, Guid clientId, Guid locationId)
    {
        await using (var owner = await ownerDs.OpenConnectionAsync())
        {
            await Exec(owner, """
                INSERT INTO auth.partner (partner_id, name, address_line_1, city, country, region, postal_code, phone, time_zone, status)
                VALUES ($1, 'DEC605 Partner', '1 Fake St', 'Sampletown', 'US', 'NV', '89101', '+17025551046', 'America/Los_Angeles', 'active')
                ON CONFLICT (partner_id) DO NOTHING
                """, partnerId);
            await Exec(owner, """
                INSERT INTO auth.client (client_id, partner_id, name, address_line_1, city, country, region, postal_code, phone, time_zone, status)
                VALUES ($1, $2, 'DEC605 Client', '2 Fake St', 'Sampletown', 'US', 'NV', '89101', '+17025551047', 'America/Los_Angeles', 'active')
                ON CONFLICT (client_id) DO NOTHING
                """, clientId, partnerId);
        }
        await using var seed = await seedDs.OpenConnectionAsync();
        await Exec(seed, """
            INSERT INTO auth.location (location_id, partner_id, client_id, slug, name, status)
            VALUES ($1, $2, $3, 'dec605-loc', 'DEC605 Loc', 'active')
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
                ON CONFLICT (user_id) DO NOTHING
                """, u, IssuerName);
        }
        await Exec(seed, """
            INSERT INTO auth.admin_assignment (
              assignment_id, user_id, role_id, scope_kind, partner_id, location_id, client_id,
              status, version, granted_by, granted_at, revoked_at)
            VALUES
              ('5f0c3e1a-0605-4000-8000-0000000000b1', $1, 'super_admin', 'global', NULL, NULL, NULL, 'active', 1, $1, now(), NULL),
              ('5f0c3e1a-0605-4000-8000-0000000000b2', $2, 'partner_admin', 'partner', $5, NULL, NULL, 'active', 1, $1, now(), NULL),
              ('5f0c3e1a-0605-4000-8000-0000000000b3', $3, 'client_admin', 'client', NULL, NULL, $6, 'active', 1, $1, now(), NULL),
              ('5f0c3e1a-0605-4000-8000-0000000000b4', $4, 'supervisor', 'location', NULL, $7, NULL, 'active', 1, $1, now(), NULL)
            ON CONFLICT (assignment_id) DO NOTHING
            """, sa, pa, ca, la, partnerId, clientId, locationId);
    }

    static async Task Exec(NpgsqlConnection c, string sql, params object[] ps)
    {
        await using var cmd = new NpgsqlCommand(sql, c);
        foreach (var p in ps) cmd.Parameters.Add(new() { Value = p });
        await cmd.ExecuteNonQueryAsync();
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
        if (raw is null) return null;
        return JsonNode.Parse(raw) as JsonObject;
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
        if (!line.StartsWith(prefix, StringComparison.Ordinal) || line.Length <= prefix.Length)
            throw new InvalidOperationException("test seed password file is missing a password");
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
            dll = Path.Combine(root, "src", "Auth.Issuer", "bin", "Debug", "net10.0", "Auth.Issuer.dll");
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
        var jwks = Path.Combine(Path.GetTempPath(), $"dec605-jwks-{Guid.NewGuid():N}.json");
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
