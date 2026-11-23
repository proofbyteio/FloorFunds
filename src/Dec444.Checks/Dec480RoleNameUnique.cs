// DEC-480: case-insensitive role name uniqueness (advisory lock, no schema change).
// Wording is a single template shared with UI (RoleNameTakenCopy / role-name-taken.mjs).
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Admin.Api;

namespace Dec444.Checks;

public static class Dec480RoleNameUnique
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

        var root = RepoRoot();
        var sql = File.ReadAllText(Path.Combine(root, "src", "Auth.Data", "Migrations", "Dec480RoleNameUnique.sql"));
        var mig = File.ReadAllText(Path.Combine(root, "db", "migrations.sql"));
        var apiRoles = File.ReadAllText(Path.Combine(root, "src", "Admin.Api", "LoginConfigApi.Roles.cs"));
        var copyCs = File.ReadAllText(Path.Combine(root, "src", "Admin.Api", "RoleNameTakenCopy.cs"));
        var copyJs = File.ReadAllText(Path.Combine(root, "ui", "admin-shell", "role-name-taken.mjs"));
        var grid = File.ReadAllText(Path.Combine(root, "ui", "admin-shell", "roles-grid.mjs"));

        Ok("migration-advisory-lock",
            sql.Contains("pg_advisory_xact_lock(87201480, 480)", StringComparison.Ordinal)
            && sql.Contains("name_taken", StringComparison.Ordinal)
            && !sql.Contains("CREATE UNIQUE INDEX", StringComparison.Ordinal)
            && !sql.Contains("ADD CONSTRAINT", StringComparison.Ordinal));
        Ok("migration-in-script",
            mig.Contains("20261123230000_Dec480RoleNameUnique", StringComparison.Ordinal)
            && mig.Contains("pg_advisory_xact_lock(87201480, 480)", StringComparison.Ordinal));
        Ok("api-maps-name-taken",
            apiRoles.Contains("name_taken", StringComparison.Ordinal)
            && apiRoles.Contains("RoleNameTakenCopy.Format", StringComparison.Ordinal)
            && apiRoles.Contains("existing_name", StringComparison.Ordinal));
        // Runtime Template must appear in the JS module (JS uses the same characters).
        Ok("single-template-cs-js-match",
            copyJs.Contains("ROLE_NAME_TAKEN_TEMPLATE", StringComparison.Ordinal)
            && copyJs.Contains(RoleNameTakenCopy.Template, StringComparison.Ordinal)
            && copyCs.Contains("public const string Template", StringComparison.Ordinal)
            && RoleNameTakenCopy.Format("Example role A").Contains("Example role A", StringComparison.Ordinal));
        Ok("ui-precheck-and-hint",
            grid.Contains("roleNameTakenMessage", StringComparison.Ordinal)
            && grid.Contains("existingRoles", StringComparison.Ordinal)
            && grid.Contains("Must be different from every other role name, ignoring capitals.", StringComparison.Ordinal)
            && !Regex.IsMatch(grid, @"Must be different from every other role name, ignoring capitals\. \(PROVISIONAL\)"));
        Ok("no-unique-index-schema",
            !Regex.IsMatch(sql, @"CREATE\s+UNIQUE\s+INDEX", RegexOptions.IgnoreCase));

        Console.WriteLine($"dec480-docs: pass={pass} fail={fail}");
        return fail == 0 ? 0 : 1;
    }

    public static async Task<int> RunHttpAsync()
    {
        var docs = RunDocs();
        var baseUrl = Environment.GetEnvironmentVariable("ADMIN_API_BASE") ?? "";
        var saTok = Environment.GetEnvironmentVariable("SA_TOKEN") ?? "";
        if (string.IsNullOrWhiteSpace(baseUrl) || string.IsNullOrWhiteSpace(saTok))
        {
            Console.WriteLine("SKIP dec480-http: set ADMIN_API_BASE and SA_TOKEN");
            return docs;
        }

        var pass = 0;
        var fail = 0;
        void Ok(string name, bool cond, string? detail = null)
        {
            if (cond) { pass++; Console.WriteLine($"PASS {name}"); }
            else { fail++; Console.WriteLine($"FAIL {name}{(detail is null ? "" : " :: " + detail)}"); }
        }

        using var http = new HttpClient { BaseAddress = new Uri(baseUrl.TrimEnd('/') + "/") };
        // Create with lowercase built-in name → 422 name_taken, existing_name = Super Admin
        var create = await PostJson(http, saTok, "api/roles", new { name = "super admin", reason = "" });
        Ok("create-super-admin-lowercase-422",
            create.Status == 422 && create.Body.Contains("name_taken", StringComparison.Ordinal)
            && create.Body.Contains("Super Admin", StringComparison.Ordinal),
            $"status={create.Status} body={create.Body}");
        if (create.Json?.TryGetProperty("message", out var msg) == true)
            Ok("create-message-uses-template",
                msg.GetString() == RoleNameTakenCopy.Format("Super Admin"),
                msg.GetString());
        else
            Ok("create-message-uses-template", false, "no message field");

        // Create a unique custom role, then rename to Partner Admin casing variant
        var uniq = "Dec480 Unique " + Guid.NewGuid().ToString("N")[..8];
        var created = await PostJson(http, saTok, "api/roles", new { name = uniq, reason = "" });
        Ok("create-unique-201", created.Status == 201, $"status={created.Status}");
        var roleId = created.Json?.TryGetProperty("role_id", out var idEl) == true ? idEl.GetString() ?? "" : "";
        var list = await GetRoles(http, saTok);
        var ver = list.FirstOrDefault(r => r.Id == roleId).Version;
        if (ver == 0) ver = 1;
        var rename = await PostJson(http, saTok, "api/roles/" + Uri.EscapeDataString(roleId) + "/rename",
            new { version = ver, name = "partner admin", reason = "" });
        Ok("rename-partner-admin-lowercase-422",
            rename.Status == 422 && rename.Body.Contains("name_taken", StringComparison.Ordinal)
            && rename.Body.Contains("Partner Admin", StringComparison.Ordinal),
            $"status={rename.Status} body={rename.Body}");

        Console.WriteLine($"dec480-http: pass={pass} fail={fail}");
        return fail == 0 && docs == 0 ? 0 : 1;
    }

    static async Task<(int Status, string Body, JsonElement? Json)> PostJson(HttpClient http, string tok, string path, object body)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, path);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tok);
        req.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
        using var res = await http.SendAsync(req);
        var text = await res.Content.ReadAsStringAsync();
        JsonElement? el = null;
        try { el = JsonDocument.Parse(text).RootElement.Clone(); } catch { /* non-json */ }
        return ((int)res.StatusCode, text, el);
    }

    static async Task<List<(string Id, int Version)>> GetRoles(HttpClient http, string tok)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, "api/roles");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tok);
        using var res = await http.SendAsync(req);
        var list = new List<(string, int)>();
        if (!res.IsSuccessStatusCode) return list;
        using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
        if (!doc.RootElement.TryGetProperty("roles", out var roles)) return list;
        foreach (var r in roles.EnumerateArray())
            list.Add((r.GetProperty("role_id").GetString() ?? "", r.GetProperty("version").GetInt32()));
        return list;
    }

    static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "src", "Auth.Data")))
                return dir.FullName;
            dir = dir.Parent;
        }
        return Directory.GetCurrentDirectory();
    }
}
