// DEC-461 / SA M1: roles-grid levels enforce location create via OrgCreateEdit.
// Docs mode: source gates. HTTP mode: SA lowers PA locations→1 → POST 403; restore → 201.
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Dec444.Checks;

public static class Dec461GridLevels
{
    public static int RunDocs()
    {
        var pass = 0;
        var fail = 0;
        void Ok(string name, bool cond, string? detail = null)
        {
            if (cond) { pass++; Console.WriteLine($"PASS {name}"); }
            else { fail++; Console.WriteLine($"FAIL {name}{(detail is null ? "" : " :: " + detail)}"); }
        }

        var resolver = File.ReadAllText(Path.Combine(RepoRoot(), "src", "Admin.Api", "AssignmentResolver.cs"));
        var api = File.ReadAllText(Path.Combine(RepoRoot(), "src", "Admin.Api", "LoginConfigApi.cs"));
        var mig = File.ReadAllText(Path.Combine(RepoRoot(), "src", "Auth.Data", "Migrations", "Dec461ScreenLevelForWire.sql"));

        Ok("resolver-reads-screen-level-for-wire",
            resolver.Contains("auth.screen_level_for_wire", StringComparison.Ordinal)
            && resolver.Contains("Level(levels, ScreenLevels.Locations) >= ScreenLevels.Edit", StringComparison.Ordinal));
        Ok("resolver-gates-pa-org-create-edit",
            Regex.IsMatch(resolver, @"partner_admin[\s\S]*?OrgCreateEdit|orgCreateEdit", RegexOptions.IgnoreCase));
        Ok("post-locations-requires-org-create-edit",
            api.Contains("!who.Grant.OrgCreateEdit", StringComparison.Ordinal)
            && api.Contains("public Task<IResult> PostAsync", StringComparison.Ordinal));
        Ok("migration-holds-role-gated-level-reader",
            mig.Contains("screen_level_for_wire", StringComparison.Ordinal)
            && mig.Contains("admin_assignment", StringComparison.Ordinal)
            && mig.Contains("actor_is_global", StringComparison.Ordinal));
        Ok("migration-does-not-grant-role-level-to-admin-api",
            !Regex.IsMatch(mig, @"GRANT EXECUTE ON FUNCTION auth\.role_level"));

        Console.WriteLine($"dec461-docs: pass={pass} fail={fail}");
        return fail == 0 ? 0 : 1;
    }

    /// <summary>
    /// Live M1 proof against a kit. Env: AUTH_CHECKS_DB, CONNECTION_STRING (owner),
    /// ADMIN_API_BASE (e.g. http://127.0.0.1:PORT), SA_TOKEN, PA_TOKEN, PA_PARTNER_ID,
    /// PA_CLIENT_ID (active client under that partner). Tokens are never printed.
    /// </summary>
    public static async Task<int> RunHttpAsync()
    {
        var docs = RunDocs();
        if (docs != 0) return docs;

        var baseUrl = Environment.GetEnvironmentVariable("ADMIN_API_BASE") ?? "";
        var saTok = Environment.GetEnvironmentVariable("SA_TOKEN") ?? "";
        var paTok = Environment.GetEnvironmentVariable("PA_TOKEN") ?? "";
        var partner = Environment.GetEnvironmentVariable("PA_PARTNER_ID") ?? "";
        var client = Environment.GetEnvironmentVariable("PA_CLIENT_ID") ?? "";
        if (baseUrl.Length == 0 || saTok.Length == 0 || paTok.Length == 0
            || partner.Length == 0 || client.Length == 0)
        {
            Console.WriteLine("SKIP dec461-http: set ADMIN_API_BASE, SA_TOKEN, PA_TOKEN, PA_PARTNER_ID, PA_CLIENT_ID");
            return 0;
        }

        using var http = new HttpClient { BaseAddress = new Uri(baseUrl.TrimEnd('/') + "/") };
        var pass = 0;
        var fail = 0;
        void Ok(string name, bool cond, string? detail = null)
        {
            if (cond) { pass++; Console.WriteLine($"PASS {name}"); }
            else { fail++; Console.WriteLine($"FAIL {name}{(detail is null ? "" : " :: " + detail)}"); }
        }

        // Load current PA permissions (version + levels).
        var (ver, levels) = await GetPerms(http, saTok, "partner_admin");
        Ok("sa-can-read-pa-permissions", ver > 0 && levels.Count > 0, $"version={ver}");

        // Lower locations to 1; keep other screens.
        var lowered = new Dictionary<string, int>(levels) { ["locations"] = 1 };
        var saveLow = await PutPerms(http, saTok, "partner_admin", ver, lowered, "DEC-461 M1 lower locations to view");
        Ok("sa-save-pa-locations-1", saveLow.Status == 200, $"status={saveLow.Status}");
        var ver2 = saveLow.Version > 0 ? saveLow.Version : ver + 1;

        var post403 = await PostLocation(http, paTok, partner, client, "DEC461 Lowered " + Guid.NewGuid().ToString("N")[..8]);
        Ok("pa-post-location-403-when-locations-1", post403 == 403, $"status={post403}");

        // Restore default locations=3.
        var restored = new Dictionary<string, int>(lowered) { ["locations"] = 3 };
        var saveHi = await PutPerms(http, saTok, "partner_admin", ver2, restored, "DEC-461 M1 restore locations to delete");
        Ok("sa-restore-pa-locations-3", saveHi.Status == 200, $"status={saveHi.Status}");

        var post201 = await PostLocation(http, paTok, partner, client, "DEC461 Restored " + Guid.NewGuid().ToString("N")[..8]);
        Ok("pa-post-location-201-when-locations-3", post201 == 201, $"status={post201}");

        Console.WriteLine($"dec461-http: pass={pass} fail={fail}");
        return fail == 0 ? 0 : 1;
    }

    static async Task<(int Version, Dictionary<string, int> Levels)> GetPerms(HttpClient http, string saTok, string roleId)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, "api/roles/" + roleId + "/permissions");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", saTok);
        using var res = await http.SendAsync(req);
        if (!res.IsSuccessStatusCode) return (0, new());
        using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
        var levels = new Dictionary<string, int>();
        if (doc.RootElement.TryGetProperty("screens", out var screens))
        {
            foreach (var s in screens.EnumerateArray())
            {
                var key = s.GetProperty("screen_key").GetString() ?? "";
                var level = s.GetProperty("level").GetInt32();
                if (key.Length > 0) levels[key] = level;
            }
        }
        // version comes from list_roles; fetch list
        using var req2 = new HttpRequestMessage(HttpMethod.Get, "api/roles");
        req2.Headers.Authorization = new AuthenticationHeaderValue("Bearer", saTok);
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

    static async Task<(int Status, int Version)> PutPerms(
        HttpClient http, string saTok, string roleId, int version, Dictionary<string, int> levels, string reason)
    {
        var body = JsonSerializer.Serialize(new { version, reason, levels });
        using var req = new HttpRequestMessage(HttpMethod.Put, "api/roles/" + roleId + "/permissions")
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", saTok);
        using var res = await http.SendAsync(req);
        var next = 0;
        if (res.IsSuccessStatusCode)
        {
            using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
            if (doc.RootElement.TryGetProperty("version", out var v)) next = v.GetInt32();
        }
        return ((int)res.StatusCode, next);
    }

    static async Task<int> PostLocation(HttpClient http, string paTok, string partnerId, string clientId, string name)
    {
        var body = JsonSerializer.Serialize(new
        {
            partner_id = partnerId,
            client_id = clientId,
            name,
            address = new
            {
                address_line_1 = "100 Demo St",
                city = "San Francisco",
                region = "CA",
                postal_code = "94102",
                country = "US",
                phone = "+14155550100",
                time_zone = "America/Los_Angeles",
            },
        });
        using var req = new HttpRequestMessage(HttpMethod.Post, "api/orgs/locations")
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", paTok);
        using var res = await http.SendAsync(req);
        return (int)res.StatusCode;
    }

    static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "FloorFunds.sln"))
                || Directory.Exists(Path.Combine(dir.FullName, "src", "Admin.Api")))
                return dir.FullName;
            dir = dir.Parent;
        }
        return Directory.GetCurrentDirectory();
    }
}
