// DEC-551: Supervisor (Location Admin) may GET the four address lookups.
// Docs/source always. HTTP when AUTH_CHECKS_DB + ADMIN_API_BASE + role tokens set.
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Dec444.Checks;

public static class Dec551SupervisorLookups
{
    static readonly string[] LookupGets =
    [
        "api/lookups/countries",
        "api/lookups/regions?country=US",
        "api/lookups/time-zones?country=US",
        "api/lookups/postal-rule?country=US",
    ];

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
        // STOP if an existing test asserts Supervisor 403 on lookups.
        var stopHits = FindSupervisorLookup403Asserts(root);
        if (stopHits.Count > 0)
        {
            Directory.CreateDirectory(Path.Combine(root, "outputs", "dec551"));
            await File.WriteAllTextAsync(
                Path.Combine(root, "outputs", "dec551", "STOP.md"),
                "# DEC-551 STOP\n\nExisting tests assert Supervisor/Location Admin 403 on lookups:\n\n"
                + string.Join("\n", stopHits.Select(h => "- " + h)) + "\n");
            Console.WriteLine("STOP dec551: existing Supervisor lookup 403 asserts — see outputs/dec551/STOP.md");
            return 2;
        }
        Ok("no-existing-supervisor-lookup-403-asserts", true);

        var api = File.ReadAllText(Path.Combine(root, "src", "Admin.Api", "LoginConfigApi.cs"));
        var host = File.ReadAllText(Path.Combine(root, "src", "Admin.Api", "AdminApiHost.cs"));
        var detail = File.ReadAllText(Path.Combine(root, "ui", "admin-shell", "org-detail.mjs"));

        Ok("may-read-locations-includes-location-admin",
            Regex.IsMatch(api,
                @"public bool MayReadLocations\s*=>\s*IsAdmin\s*\|\|\s*IsClientAdmin\s*\|\|\s*IsLocationAdmin\s*;",
                RegexOptions.CultureInvariant));
        Ok("lookup-countries-uses-may-read",
            HandlerGate(api, "LookupCountriesAsync", "MayReadLocations"));
        Ok("lookup-regions-uses-may-read",
            HandlerGate(api, "LookupRegionsAsync", "MayReadLocations"));
        Ok("lookup-time-zones-uses-may-read",
            HandlerGate(api, "LookupTimeZonesAsync", "MayReadLocations"));
        Ok("lookup-postal-rule-uses-may-read",
            HandlerGate(api, "LookupPostalRuleAsync", "MayReadLocations"));
        Ok("host-maps-four-lookup-gets-only",
            host.Contains("MapGet(\"/api/lookups/countries\"", StringComparison.Ordinal)
            && host.Contains("MapGet(\"/api/lookups/regions\"", StringComparison.Ordinal)
            && host.Contains("MapGet(\"/api/lookups/time-zones\"", StringComparison.Ordinal)
            && host.Contains("MapGet(\"/api/lookups/postal-rule\"", StringComparison.Ordinal)
            && !host.Contains("MapPost(\"/api/lookups/", StringComparison.Ordinal));
        Ok("ui-org-detail-already-calls-lookups",
            detail.Contains("/api/lookups/countries", StringComparison.Ordinal)
            && detail.Contains("/api/lookups/regions", StringComparison.Ordinal)
            && detail.Contains("/api/lookups/time-zones", StringComparison.Ordinal));
        Ok("ui-no-change-needed-note", true, "org-detail.mjs already calls lookups");

        // Supervisor still cannot write locations (POST/PUT remain gated).
        Ok("post-location-still-blocks-location-admin",
            SliceContains(api, "PostAsync", "IsLocationAdmin")
            && SliceContains(api, "PostAsync", "Err(403"));
        Ok("put-location-still-blocks-non-admin",
            SliceContains(api, "PutOrgLocationAsync", "!who.IsAdmin")
            && SliceContains(api, "PutOrgLocationAsync", "Err(403"));

        var httpRc = await RunHttpIfConfiguredAsync(Ok);
        Console.WriteLine($"dec551: pass={pass} fail={fail} http_extra_rc={httpRc}");
        return fail == 0 && httpRc == 0 ? 0 : 1;
    }

    static async Task<int> RunHttpIfConfiguredAsync(Action<string, bool, string?> Ok)
    {
        var db = Environment.GetEnvironmentVariable("AUTH_CHECKS_DB") ?? "";
        var baseUrl = Environment.GetEnvironmentVariable("ADMIN_API_BASE") ?? "";
        var sa = Environment.GetEnvironmentVariable("SA_TOKEN") ?? "";
        var pa = Environment.GetEnvironmentVariable("PA_TOKEN") ?? "";
        var ca = Environment.GetEnvironmentVariable("CA_TOKEN") ?? "";
        var la = Environment.GetEnvironmentVariable("LA_TOKEN") ?? ""; // Supervisor / Location Admin
        if (!(db == "ff_sse" || Regex.IsMatch(db, "^ff_kit_[a-z0-9_]{1,45}$"))
            || baseUrl.Length == 0 || sa.Length == 0 || la.Length == 0)
        {
            Console.WriteLine(
                "SKIP dec551-http: set AUTH_CHECKS_DB, ADMIN_API_BASE, SA_TOKEN, LA_TOKEN"
                + " (optional PA_TOKEN, CA_TOKEN)");
            return 0;
        }

        using var http = new HttpClient { BaseAddress = new Uri(baseUrl.TrimEnd('/') + "/") };

        foreach (var path in LookupGets)
        {
            var r = await Get(http, la, path);
            Ok($"http-supervisor-get-{Short(path)}-200",
                r.Status == 200, $"status={r.Status} body={Clip(r.Body)}");
        }

        // Supervisor 403 on location PATCH (PUT) and POST.
        var post = await Send(http, la, HttpMethod.Post, "api/orgs/locations",
            """{"client_id":"00000000-0000-4000-8000-000000000001","name":"x","address":{}}""");
        Ok("http-supervisor-post-location-403",
            post.Status == 403, $"status={post.Status}");

        var put = await Send(http, la, HttpMethod.Put,
            "api/orgs/locations/00000000-0000-4000-8000-000000000001",
            """{"client_id":"00000000-0000-4000-8000-000000000001","name":"x","address":{}}""");
        Ok("http-supervisor-put-location-403",
            put.Status == 403, $"status={put.Status}");

        // POST /api/lookups/countries not accepted.
        var postLookup = await Send(http, sa, HttpMethod.Post, "api/lookups/countries", "{}");
        Ok("http-post-lookups-countries-404-or-405",
            postLookup.Status is 404 or 405, $"status={postLookup.Status}");

        // SA / PA / CA still 200 on lookups when tokens provided.
        foreach (var (role, tok) in new (string, string)[]
                 {
                     ("sa", sa),
                     ("pa", pa),
                     ("ca", ca),
                 })
        {
            if (tok.Length == 0)
            {
                Console.WriteLine($"SKIP http-{role}-lookups: token not set");
                continue;
            }
            foreach (var path in LookupGets)
            {
                var r = await Get(http, tok, path);
                Ok($"http-{role}-get-{Short(path)}-200",
                    r.Status == 200, $"status={r.Status}");
            }
        }

        return 0;
    }

    static bool HandlerGate(string source, string method, string gate)
    {
        var idx = source.IndexOf($"public Task<IResult> {method}(", StringComparison.Ordinal);
        if (idx < 0) return false;
        var slice = source.AsSpan(idx, Math.Min(900, source.Length - idx)).ToString();
        return slice.Contains(gate, StringComparison.Ordinal)
            && slice.Contains("Err(403", StringComparison.Ordinal)
            && !slice.Contains("MayManageLocations", StringComparison.Ordinal);
    }

    static bool SliceContains(string source, string method, string needle)
    {
        var idx = source.IndexOf($"public Task<IResult> {method}(", StringComparison.Ordinal);
        if (idx < 0) return false;
        var slice = source.AsSpan(idx, Math.Min(1600, source.Length - idx)).ToString();
        return slice.Contains(needle, StringComparison.Ordinal);
    }

    static List<string> FindSupervisorLookup403Asserts(string root)
    {
        var hits = new List<string>();
        // Tests only — skip product LoginConfigApi (comment + gate would false-positive).
        var dirs = new[]
        {
            Path.Combine(root, "src", "Dec444.Checks"),
            Path.Combine(root, "src", "Admin.Api.Checks"),
            Path.Combine(root, "src", "Auth.Data.Checks"),
            Path.Combine(root, "ui", "admin-shell"),
            Path.Combine(root, "ui", "orgs", "tests"),
        };
        foreach (var dir in dirs)
        {
            if (!Directory.Exists(dir)) continue;
            foreach (var file in Directory.EnumerateFiles(dir, "*.*", SearchOption.AllDirectories))
            {
                if (file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                    || file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
                    continue;
                var name = Path.GetFileName(file);
                var isTest = name.Contains("test", StringComparison.OrdinalIgnoreCase)
                    || name.Contains("Check", StringComparison.Ordinal)
                    || name.EndsWith(".mjs", StringComparison.Ordinal)
                    || file.Contains("Checks", StringComparison.Ordinal);
                if (!isTest) continue;
                if (!file.EndsWith(".cs", StringComparison.Ordinal)
                    && !file.EndsWith(".mjs", StringComparison.Ordinal)
                    && !file.EndsWith(".js", StringComparison.Ordinal))
                    continue;
                if (file.EndsWith("Dec551SupervisorLookups.cs", StringComparison.Ordinal)) continue;
                string text;
                try { text = File.ReadAllText(file); }
                catch { continue; }
                var hasLookup = text.Contains("/api/lookups/", StringComparison.Ordinal)
                    || text.Contains("LookupCountries", StringComparison.Ordinal)
                    || text.Contains("lookups/countries", StringComparison.Ordinal);
                if (!hasLookup) continue;
                // Expect-style: Supervisor/LA gets 403 on lookups (pre-DEC-551).
                if (Regex.IsMatch(text,
                        @"(Supervisor|LocationAdmin|location_admin|LA_TOKEN|LA\b)[\s\S]{0,500}(lookup)[\s\S]{0,200}(==\s*403|Status\s*==\s*403|status\s*==\s*403|->\s*403|expect.*403)",
                        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)
                    || Regex.IsMatch(text,
                        @"(lookup)[\s\S]{0,200}(==\s*403|Status\s*==\s*403|->\s*403)[\s\S]{0,200}(Supervisor|LocationAdmin|MayManageLocations)",
                        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase))
                {
                    hits.Add(Path.GetRelativePath(root, file));
                }
            }
        }
        return hits;
    }

    static async Task<(int Status, string Body)> Get(HttpClient http, string tok, string path)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, path);
        req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + tok);
        using var res = await http.SendAsync(req);
        return ((int)res.StatusCode, await res.Content.ReadAsStringAsync());
    }

    static async Task<(int Status, string Body)> Send(
        HttpClient http, string tok, HttpMethod method, string path, string body)
    {
        using var req = new HttpRequestMessage(method, path)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        };
        req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + tok);
        using var res = await http.SendAsync(req);
        return ((int)res.StatusCode, await res.Content.ReadAsStringAsync());
    }

    static string Short(string path)
    {
        var p = path.Split('?', 2)[0];
        var i = p.LastIndexOf('/');
        return i >= 0 ? p[(i + 1)..] : p;
    }

    static string Clip(string s) => s.Length <= 200 ? s : s[..200] + "…";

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
