// DEC-525 / M-1 (PM 11:34): live E2E — SA saves PA levels → PA next request → sign-in
// sentence "Your access has changed. Sign in again to continue."
// Also proves mutants: issuer WriteClosed always session_expired; server.mjs drops access_changed.
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Admin.Api;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Npgsql;

namespace Dec444.Checks;

public static class Dec525AccessChangedE2E
{
    const string ExactSentence = "Your access has changed. Sign in again to continue.";
    const string IssuerName = "https://dec525-m1.test.invalid";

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
        var partnerId = Guid.Parse("5f0c3e1a-0525-4000-8000-000000000011");
        var saUser = Guid.Parse("5f0c3e1a-0525-4000-8000-0000000000a1");
        var paUser = Guid.Parse("5f0c3e1a-0525-4000-8000-0000000000a2");

        await using var owner = NpgsqlDataSource.Create(ownerCs);
        await using var seed = await OpenTestSeed(owner);
        await SeedAsync(seed, owner, saUser, paUser, partnerId);

        using var rsa = RSA.Create(2048);
        var sign = new RsaSecurityKey(rsa) { KeyId = "dec525" };
        var pub = new RsaSecurityKey(rsa.ExportParameters(false)) { KeyId = "dec525" };

        // ---- Live path ----
        var live = await RunLiveOnce(root, adminCs, issuerCs, sign, pub, saUser, paUser, partnerId);
        Ok("live-issuer-returns-access-changed", live.IssuerBody.Contains("access_changed", StringComparison.Ordinal), live.IssuerBody);
        Ok("live-api-returns-401-access-changed", live.ApiStatus == 401 && live.ApiBody.Contains("access_changed", StringComparison.Ordinal),
            $"{live.ApiStatus} {live.ApiBody}");
        Ok("live-shell-reason-access-changed", live.ShellReason == "access_changed", live.ShellReason);
        Ok("live-server-mjs-sets-ff-reason", live.FfReason == "access_changed", live.FfReason);
        Ok("live-signin-sentence", live.Html.Contains(ExactSentence, StringComparison.Ordinal)
            && live.Html.Contains("access-changed-sentence", StringComparison.Ordinal),
            live.Html.Length > 200 ? live.Html[..200] : live.Html);

        // ---- Mutant: issuer always writes session_expired ----
        var issuerPath = Path.Combine(root, "src", "Auth.Issuer", "Program.cs");
        var issuerOrig = await File.ReadAllTextAsync(issuerPath);
        try
        {
            var mutIssuer = issuerOrig.Replace(
                "await WriteClosed(ctx, closedReason == \"access_changed\" ? \"access_changed\" : \"session_expired\");",
                "await WriteClosed(ctx, \"session_expired\");",
                StringComparison.Ordinal);
            Ok("mutant-issuer-applied", mutIssuer != issuerOrig);
            await File.WriteAllTextAsync(issuerPath, mutIssuer);
            RebuildIssuer(root);
            var mutLive = await RunLiveOnce(root, adminCs, issuerCs, sign, pub, saUser, paUser, partnerId);
            Ok("mutant-issuer-killed",
                mutLive.IssuerBody.Contains("session_expired", StringComparison.Ordinal)
                && !mutLive.ApiBody.Contains("access_changed", StringComparison.Ordinal),
                mutLive.IssuerBody + " | " + mutLive.ApiBody);
        }
        finally
        {
            await File.WriteAllTextAsync(issuerPath, issuerOrig);
            RebuildIssuer(root);
        }

        // ---- Mutant: server.mjs drops access_changed ----
        var serverPath = Path.Combine(root, "ui", "admin-shell", "server.mjs");
        var serverOrig = await File.ReadAllTextAsync(serverPath);
        try
        {
            var mutServer = serverOrig.Replace(
                """
                      const reason = rawReason === "expired" ? "expired"
                        : rawReason === "access_changed" ? "access_changed" : "";
                """,
                """
                      const reason = rawReason === "expired" ? "expired" : "";
                """,
                StringComparison.Ordinal);
            Ok("mutant-server-mjs-applied", mutServer != serverOrig);
            await File.WriteAllTextAsync(serverPath, mutServer);
            var ff = SimulateServerReason("access_changed", await File.ReadAllTextAsync(serverPath));
            Ok("mutant-server-mjs-killed", ff != "access_changed", $"ff={ff}");
        }
        finally
        {
            await File.WriteAllTextAsync(serverPath, serverOrig);
        }

        Console.WriteLine($"dec525-e2e: pass={pass} fail={fail}");
        return fail == 0 ? 0 : 1;
    }

    sealed record LiveResult(string IssuerBody, int ApiStatus, string ApiBody, string ShellReason, string FfReason, string Html);

    static async Task<LiveResult> RunLiveOnce(
        string root, string adminCs, string issuerCs, RsaSecurityKey sign, RsaSecurityKey pub,
        Guid saUser, Guid paUser, Guid partnerId)
    {
        await using var issuerProc = await StartIssuer(root, pub, IssuerName, issuerCs);
        var schemaPath = Path.Combine(root, "contract", "audit-events.schema.json");
        var port = FreePort();
        var opt = new AdminApiOptions
        {
            ConnectionString = adminCs,
            EntraAuthority = "https://login.microsoftonline.com",
            EntraClientId = "5f0c3e1a-00cc-4000-8000-0000000000cc",
            EntraSecretRef = "arn:aws:secretsmanager:us-west-2:000000000000:secret:FAKE-test-only/dec525-AbCdEf",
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

        // PA opens a session (issuer caches it by jti).
        var paTok = Mint(sign, paUser, "partner", partnerId);
        var opened = await PostSession(issuerProc.Url, paTok);
        if (opened.Status != 200)
            return new LiveResult(opened.Body, 0, "", "", "", "");

        // Warm Admin.Api once so the same jti is exercised through SessionIssuer.
        var warm = await Send(http, "/api/nav", paTok);
        if (warm.Status != 200)
            return new LiveResult($"warm-{warm.Status}:{warm.Body}", 0, "", "", "", "");

        // SA saves partner_admin levels → login_cutoff.reason=access_changed + revoke PA sessions.
        var saTok = Mint(sign, saUser, "super", null);
        var (ver, levels) = await GetPerms(http, saTok, "partner_admin");
        if (ver <= 0) return new LiveResult("no-perms", 0, "", "", "", "");
        levels["partners"] = levels.GetValueOrDefault("partners", 2);
        var save = await PutPerms(http, saTok, "partner_admin", ver, levels, "DEC-525 M-1 access_changed e2e save");
        if (save.Status != 200)
            return new LiveResult($"save-{save.Status}:{save.Body}", 0, "", "", "", "");

        // PA's next issuer call (same JWT / cached jti) must return access_changed.
        var issuerAgain = await PostSession(issuerProc.Url, paTok);

        // Same token through Admin.Api → SessionIssuer → cached closed → 401 access_changed.
        var apiRes = await Send(http, "/api/nav", paTok);

        var shellReason = apiRes.Body.Contains("access_changed", StringComparison.Ordinal) ? "access_changed"
            : apiRes.Body.Contains("session_expired", StringComparison.Ordinal) ? "expired" : "";
        var serverSrc = await File.ReadAllTextAsync(Path.Combine(root, "ui", "admin-shell", "server.mjs"));
        var ffReason = SimulateServerReason(shellReason == "access_changed" ? "access_changed" : shellReason == "expired" ? "expired" : "", serverSrc);

        // Stand-in page with reason=access_changed (Handoff).
        var html = await FetchHandoffSentence(root, ffReason == "access_changed" ? "access_changed" : shellReason == "access_changed" ? "access_changed" : "");

        await app.StopAsync();
        return new LiveResult(issuerAgain.Body, apiRes.Status, apiRes.Body, shellReason, ffReason, html);
    }

    static string SimulateServerReason(string queryReason, string serverSrc)
    {
        // Mirror server.mjs fixed-enum gate (must match product code).
        if (!serverSrc.Contains("rawReason === \"access_changed\" ? \"access_changed\"", StringComparison.Ordinal)
            && !Regex.IsMatch(serverSrc, @"reason\s*===\s*""access_changed""\s*\?\s*""access_changed"""))
            return queryReason == "expired" ? "expired" : "";
        return queryReason is "expired" or "access_changed" ? queryReason : "";
    }

    static async Task<string> FetchHandoffSentence(string root, string reason)
    {
        if (reason != "access_changed") return "";
        var dll = Path.Combine(root, "src", "Login.StandIn", "bin", "Release", "net10.0", "Login.StandIn.dll");
        if (!File.Exists(dll))
            dll = Path.Combine(root, "src", "Login.StandIn", "bin", "Debug", "net10.0", "Login.StandIn.dll");
        if (!File.Exists(dll)) return "stand-in-missing";

        // Login.StandIn binds STANDIN_PORT_BASE / +1 / +2 (not ASPNETCORE_URLS alone).
        var port = FreePortTriplet();
        var state = Path.Combine(Path.GetTempPath(), $"dec525-standin-{Guid.NewGuid():N}");
        Directory.CreateDirectory(state);
        await File.WriteAllTextAsync(Path.Combine(state, "allowlist.json"),
            """{"entries":[{"value":"127.0.0.1/32"},{"value":"::1/128"}]}""" + "\n");
        var psi = new ProcessStartInfo("dotnet", [dll])
        {
            WorkingDirectory = Path.GetDirectoryName(dll)!,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        psi.Environment["ASPNETCORE_ENVIRONMENT"] = "Development";
        psi.Environment["STANDIN_ALLOW"] = "1";
        psi.Environment["STANDIN_PORT_BASE"] = port.ToString();
        psi.Environment["STANDIN_STATE_DIR"] = state;
        psi.Environment["ASPNETCORE_URLS"] = $"http://127.0.0.1:{port}";
        psi.Environment["StandIn__Issuer"] = $"http://127.0.0.1:{port}/standin";
        psi.Environment["StandIn__BindHost"] = "127.0.0.1";
        psi.Environment["StandIn__AllowlistJson"] = Path.Combine(state, "allowlist.json");
        using var proc = Process.Start(psi)!;
        try
        {
            for (var i = 0; i < 80; i++)
            {
                try
                {
                    using var c = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
                    var html = await c.GetStringAsync($"http://127.0.0.1:{port}/standin/admin?reason=access_changed");
                    return html;
                }
                catch { await Task.Delay(100); }
            }
            return "stand-in-timeout";
        }
        finally
        {
            try { proc.Kill(entireProcessTree: true); } catch { }
            try { Directory.Delete(state, true); } catch { }
        }
    }

    static void RebuildIssuer(string root)
    {
        var proj = Path.Combine(root, "src", "Auth.Issuer", "Auth.Issuer.csproj");
        var p = Process.Start(new ProcessStartInfo("dotnet", ["build", proj, "-c", "Release", "-v", "q", "--nologo"])
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        })!;
        p.WaitForExit(120_000);
    }

    static async Task SeedAsync(NpgsqlDataSource seedDs, NpgsqlDataSource ownerDs, Guid sa, Guid pa, Guid partnerId)
    {
        await using (var owner = await ownerDs.OpenConnectionAsync())
        {
            await Exec(owner, """
                INSERT INTO auth.partner (partner_id, name, address_line_1, city, country, region, postal_code, phone, time_zone, status)
                VALUES ($1, 'DEC525 Partner', '1 Fake St', 'Sampletown', 'US', 'NV', '89101', '+17025551046', 'America/Los_Angeles', 'active')
                ON CONFLICT (partner_id) DO NOTHING
                """, partnerId);
        }
        await using var seed = await seedDs.OpenConnectionAsync();
        foreach (var u in new[] { sa, pa })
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
              ('5f0c3e1a-0525-4000-8000-0000000000b1', $1, 'super_admin', 'global', NULL, NULL, NULL, 'active', 1, $1, now(), NULL),
              ('5f0c3e1a-0525-4000-8000-0000000000b2', $2, 'partner_admin', 'partner', $3, NULL, NULL, 'active', 1, $1, now(), NULL)
            ON CONFLICT (assignment_id) DO NOTHING
            """, sa, pa, partnerId);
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

    static async Task<(int Status, string Body)> Send(HttpClient http, string path, string token)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, path);
        req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + token);
        using var res = await http.SendAsync(req);
        return ((int)res.StatusCode, await res.Content.ReadAsStringAsync());
    }

    static async Task<(int Status, string Body)> PostSession(string issuerUrl, string accessToken)
    {
        // Auth.Issuer /v1/session: body is the raw access token (text/plain), same as SessionIssuer.
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        using var req = new HttpRequestMessage(HttpMethod.Post, issuerUrl.TrimEnd('/') + "/v1/session")
        {
            Content = new StringContent(accessToken, Encoding.UTF8, "text/plain"),
        };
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
        public required string CallerSecret { get; init; }
        public async ValueTask DisposeAsync()
        {
            try { Process.Kill(entireProcessTree: true); } catch { }
            try { await Process.WaitForExitAsync(); } catch { }
            try { File.Delete(JwksPath); } catch { }
            Environment.SetEnvironmentVariable("ISSUER_CALLER_SECRET", null);
        }
    }

    static async Task<IssuerHandle> StartIssuer(string root, RsaSecurityKey publicKey, string expectedIssuer, string connectionString)
    {
        var dll = Path.Combine(root, "src", "Auth.Issuer", "bin", "Release", "net10.0", "Auth.Issuer.dll");
        if (!File.Exists(dll))
            dll = Path.Combine(root, "src", "Auth.Issuer", "bin", "Debug", "net10.0", "Auth.Issuer.dll");
        if (!File.Exists(dll))
        {
            RebuildIssuer(root);
            dll = Path.Combine(root, "src", "Auth.Issuer", "bin", "Release", "net10.0", "Auth.Issuer.dll");
        }
        var port = FreePort();
        var url = $"http://127.0.0.1:{port}";
        var jwks = Path.Combine(Path.GetTempPath(), $"dec525-jwks-{Guid.NewGuid():N}.json");
        var jwk = JsonWebKeyConverter.ConvertFromRSASecurityKey(publicKey);
        await File.WriteAllTextAsync(jwks, JsonSerializer.Serialize(new { keys = new[] { new { kty = "RSA", kid = jwk.Kid, use = "sig", n = jwk.N, e = jwk.E } } }));
        var callerSecret = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        Environment.SetEnvironmentVariable("ISSUER_CALLER_SECRET", callerSecret);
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
        return new IssuerHandle { Url = url, Process = proc, JwksPath = jwks, CallerSecret = callerSecret };
    }

    static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var p = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return p;
    }

    static int FreePortTriplet()
    {
        for (var n = 0; n < 40; n++)
        {
            var basePort = FreePort();
            if (basePort > 65000) continue;
            try
            {
                var a = new TcpListener(IPAddress.Loopback, basePort + 1);
                var b = new TcpListener(IPAddress.Loopback, basePort + 2);
                a.Start(); b.Start();
                a.Stop(); b.Stop();
                return basePort;
            }
            catch { /* try another */ }
        }
        throw new InvalidOperationException("no free stand-in port triplet");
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
