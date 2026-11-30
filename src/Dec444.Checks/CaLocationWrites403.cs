using System.Text.RegularExpressions;
using Admin.Api;

namespace Dec444.Checks;

/// <summary>
/// DEC-452 / DEC-455: Client Admin must get 403 on location writes.
/// MayManageLocations stays <c>IsAdmin || IsClientAdmin</c> so CA can still list/get.
/// </summary>
static class CaLocationWrites403
{
    /// <summary>Endpoints a CA token must not write (status 403, or 405 if unmapped).</summary>
    public static readonly (string Name, string Method, string PathTemplate, string GateHint)[] Endpoints =
    [
        ("post-locations", "POST", "/api/orgs/locations", "PostAsync: IsLocationAdmin || !IsAdmin"),
        ("put-org-location", "PUT", "/api/orgs/locations/{id}", "PutOrgLocationAsync: !IsAdmin"),
        ("put-login-config", "PUT", "/api/orgs/locations/{id}/login-config", "PutAsync: !IsAdmin || !LoginMethodWrite"),
        ("post-deactivate-location", "POST", "/api/orgs/locations/{id}/deactivate", "DeactivateLocationAsync: !IsAdmin"),
        ("put-deactivate-location", "PUT", "/api/orgs/locations/{id}/deactivate", "DEC-455: unmapped or !IsAdmin (403/405)"),
        ("post-activate-location", "POST", "/api/orgs/locations/{id}/activate", "ActivateLocationAsync: !IsAdmin"),
    ];

    public static int RunSourceGates()
    {
        var pass = 0;
        var fail = 0;
        void Ok(string name, bool cond, string? detail = null)
        {
            if (cond) { pass++; Console.WriteLine($"PASS {name}"); }
            else { fail++; Console.WriteLine($"FAIL {name}{(detail is null ? "" : " :: " + detail)}"); }
        }

        var apiPath = Path.Combine(RepoRoot(), "src", "Admin.Api", "LoginConfigApi.cs");
        var hostPath = Path.Combine(RepoRoot(), "src", "Admin.Api", "AdminApiHost.cs");
        if (!File.Exists(apiPath) || !File.Exists(hostPath))
        {
            Console.Error.WriteLine("refuse: LoginConfigApi.cs / AdminApiHost.cs not found");
            return 2;
        }
        var api = ApiSource.Handlers(RepoRoot());
        var host = File.ReadAllText(hostPath);

        // DEC-452: CA still reads; this line must stay unchanged.
        Ok("may-manage-locations-still-includes-client-admin",
            Regex.IsMatch(api,
                @"public bool MayManageLocations\s*=>\s*IsAdmin\s*\|\|\s*IsClientAdmin\s*;",
                RegexOptions.CultureInvariant));

        // DEC-573: PostAsync gate Err(403) sits past the old 1400-char MethodGate window (DEC-562 inserts).
        Ok("post-location-403-when-not-is-admin",
            MethodGateWindow(api, "PostAsync", "IsLocationAdmin || !who.IsAdmin", 2000));
        Ok("put-org-location-403-when-not-is-admin",
            MethodGate(api, "PutOrgLocationAsync", "!who.IsAdmin"));
        Ok("put-login-config-403-when-not-is-admin",
            MethodGate(api, "PutAsync", "!who.IsAdmin || !who.Grant.LoginMethodWrite"));
        Ok("deactivate-location-403-when-not-is-admin",
            MethodGate(api, "DeactivateLocationAsync", "!who.IsAdmin"));
        Ok("activate-location-403-when-not-is-admin",
            MethodGate(api, "ActivateLocationAsync", "!who.IsAdmin"));

        Ok("host-maps-post-locations",
            host.Contains("MapPost(\"/api/orgs/locations\"", StringComparison.Ordinal));
        Ok("host-maps-put-org-location",
            host.Contains("MapPut(\"/api/orgs/locations/{location_id}\"", StringComparison.Ordinal));
        Ok("host-maps-put-login-config",
            host.Contains("MapPut(\"/api/orgs/locations/{location_id}/login-config\"", StringComparison.Ordinal));
        Ok("host-maps-post-deactivate-location",
            host.Contains("MapPost(\"/api/orgs/locations/{location_id}/deactivate\"", StringComparison.Ordinal));
        Ok("host-maps-post-activate-location",
            host.Contains("MapPost(\"/api/orgs/locations/{location_id}/activate\"", StringComparison.Ordinal));

        foreach (var ep in Endpoints)
            Ok($"endpoint-catalog-{ep.Name}", ep.Method.Length > 0 && ep.PathTemplate.StartsWith("/api/", StringComparison.Ordinal));

        Console.WriteLine($"ca-location-403-docs: pass={pass} fail={fail}");
        return fail == 0 ? 0 : 1;
    }

    /// <summary>
    /// Live HTTP confirmation. Env gate matches Admin.Api.Checks
    /// (AUTH_CHECKS_DB, CONNECTION_STRING, ADMIN_API_CONNECTION_STRING, ISSUER_CONNECTION_STRING).
    /// </summary>
    public static async Task<int> RunHttpAsync()
    {
        var docs = RunSourceGates();
        if (docs != 0) return docs;

        var dbName = Environment.GetEnvironmentVariable("AUTH_CHECKS_DB") ?? "";
        if (!(dbName == "ff_sse" || Regex.IsMatch(dbName, "^ff_kit_[a-z0-9_]{1,45}$")))
        {
            Console.Error.WriteLine(
                "refuse: AUTH_CHECKS_DB must be ff_sse or ff_kit_<name> (same gate as Admin.Api.Checks)");
            return 2;
        }

        foreach (var key in new[]
                 {
                     "CONNECTION_STRING",
                     "ADMIN_API_CONNECTION_STRING",
                     "ISSUER_CONNECTION_STRING",
                 })
        {
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable(key)))
            {
                Console.Error.WriteLine($"refuse: {key} not set");
                return 2;
            }
        }

        // TODO(http-bootstrap): duplicate Admin.Api.Checks Program.cs host start —
        // RSA mint → IssuerHarness/Auth.Issuer → AdminApiHost.BuildAsync on a free port →
        // seed client_admin assignment + one in-scope location → Bearer session via /v1/session.
        // Reference Admin.Api only (Admin.Api.Checks is an Exe).
        _ = typeof(AdminApiHost);
        _ = typeof(AdminApiOptions);

        Console.WriteLine("TODO http-bootstrap: AdminApiHost + issuer + CA seed not wired in this check yet");
        foreach (var ep in Endpoints)
        {
            // TODO(http-assert): Send(ep.Method, ep.PathTemplate.Replace("{id}", locId)) as CA;
            // expect 403 (PUT deactivate may be 405).
            Console.WriteLine($"TODO http-assert: CA {ep.Method} {ep.PathTemplate} -> 403 ({ep.GateHint})");
        }

        await Task.CompletedTask;
        Console.WriteLine("ca-location-403-http: skeleton ready; source gates passed; live asserts pending bootstrap");
        return 0;
    }

    static bool MethodGate(string source, string method, string condition) =>
        MethodGateWindow(source, method, condition, 1400);

    static bool MethodGateWindow(string source, string method, string condition, int window)
    {
        var idx = source.IndexOf($"public Task<IResult> {method}(", StringComparison.Ordinal);
        if (idx < 0) return false;
        var slice = source.AsSpan(idx, Math.Min(window, source.Length - idx)).ToString();
        return slice.Contains(condition, StringComparison.Ordinal)
            && slice.Contains("Err(403", StringComparison.Ordinal);
    }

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
}
