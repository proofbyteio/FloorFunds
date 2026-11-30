// DEC-468 / DEC-373 / DEC-378: reason optional for rename, create, deactivate-empty.
// Docs: migration + UI gates. HTTP: live 2xx/422/403 proofs when ADMIN_API_BASE + SA_TOKEN set.
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Npgsql;

namespace Dec444.Checks;

public static class Dec468OptionalReasons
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

        var mig = ApiSource.ReadLf(Path.Combine(RepoRoot(), "src", "Auth.Data", "Migrations", "Dec468OptionalReasons.sql"));
        var ui = ApiSource.ReadLf(Path.Combine(RepoRoot(), "ui", "admin-shell", "roles-grid.mjs"));
        var migrationsSql = ApiSource.ReadLf(Path.Combine(RepoRoot(), "db", "migrations.sql"));

        Ok("migration-id-present",
            File.Exists(Path.Combine(RepoRoot(), "src", "Auth.Data", "Migrations", "20261123220000_Dec468OptionalReasons.cs")));
        Ok("migrations-sql-append-only-id",
            migrationsSql.Contains("20261123220000_Dec468OptionalReasons", StringComparison.Ordinal));
        Ok("create-allows-empty-reason",
            Regex.IsMatch(mig, @"create_custom_role[\s\S]*?char_length\(btrim\(p_reason\)\)\s*>\s*0[\s\S]*?_validate_reason"));
        Ok("rename-allows-empty-reason",
            Regex.IsMatch(mig, @"rename_role[\s\S]*?char_length\(btrim\(p_reason\)\)\s*>\s*0[\s\S]*?_validate_reason"));
        Ok("activate-still-requires-reason",
            Regex.IsMatch(mig, @"IF p_active THEN\s+PERFORM auth\._validate_reason\(p_reason\);"));
        Ok("deactivate-empty-skips-empty-reason",
            Regex.IsMatch(mig, @"ELSIF p_reason IS NOT NULL AND char_length\(btrim\(p_reason\)\) > 0 THEN\s+PERFORM auth\._validate_reason"));
        Ok("ui-rename-create-no-reason-field",
            ui.Contains("DEC-468: rename needs no reason", StringComparison.Ordinal)
            && ui.Contains("name-only dialog; create needs no reason", StringComparison.Ordinal)
            && ui.Contains("body: JSON.stringify({ version, name: next, reason: \"\" })", StringComparison.Ordinal)
            && ui.Contains("body: JSON.stringify({ name, reason: \"\" })", StringComparison.Ordinal));
        Ok("ui-activate-still-prompts-reason",
            ui.Contains("askReason: turningOn", StringComparison.Ordinal)
            && (ui.Contains("Activate still collects a 10–500 reason", StringComparison.Ordinal)
                || ui.Contains("Activate still collects a 10-500 reason", StringComparison.Ordinal)));
        Ok("dec449-blocks-untouched",
            !ApiSource.ReadLf(Path.Combine(RepoRoot(), "src", "Auth.Data", "Migrations", "Dec449RolePermission.sql"))
                .Contains("DEC-468", StringComparison.Ordinal));

        Console.WriteLine($"dec468-docs: pass={pass} fail={fail}");
        return fail == 0 ? 0 : 1;
    }

    public static async Task<int> RunHttpAsync()
    {
        var docs = RunDocs();
        if (docs != 0) return docs;

        var baseUrl = Environment.GetEnvironmentVariable("ADMIN_API_BASE") ?? "";
        var saTok = Environment.GetEnvironmentVariable("SA_TOKEN") ?? "";
        var ownerCs = Environment.GetEnvironmentVariable("CONNECTION_STRING") ?? "";
        if (baseUrl.Length == 0 || saTok.Length == 0)
        {
            Console.WriteLine("SKIP dec468-http: set ADMIN_API_BASE, SA_TOKEN");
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

        var stamp = Guid.NewGuid().ToString("N")[..8];
        var createName = "Dec468 Empty " + stamp;
        var create = await PostJson(http, saTok, "api/roles", new { name = createName, reason = "" });
        Ok("create-empty-reason-2xx", create.Status is >= 200 and < 300, $"status={create.Status} body={create.Body}");
        var roleId = create.Json?.TryGetProperty("role_id", out var rid) == true ? rid.GetString() ?? "" : "";
        Ok("create-returns-role-id", roleId.Length > 0, roleId);

        var auditCreate = await CountAudit(ownerCs, "auth.role.created", roleId);
        Ok("create-audit-row", auditCreate > 0, $"count={auditCreate}");

        var list = await GetRoles(http, saTok);
        var createdIdx = list.FindIndex(r => r.Id == roleId);
        Ok("created-role-listed", createdIdx >= 0, roleId);
        var ver = createdIdx >= 0 ? list[createdIdx].Version : 1;

        var rename = await PostJson(http, saTok, "api/roles/" + Uri.EscapeDataString(roleId) + "/rename",
            new { version = ver, name = createName + " Renamed", reason = "" });
        Ok("rename-empty-reason-2xx", rename.Status == 200, $"status={rename.Status} body={rename.Body}");
        ver = rename.Json?.TryGetProperty("version", out var rv) == true ? rv.GetInt32() : ver + 1;
        var auditRename = await CountAudit(ownerCs, "auth.role.renamed", roleId);
        Ok("rename-audit-row", auditRename > 0, $"count={auditRename}");

        var deact = await PostJson(http, saTok, "api/roles/" + Uri.EscapeDataString(roleId) + "/active",
            new { version = ver, active = false, reason = "" });
        Ok("deactivate-empty-no-reason-2xx", deact.Status == 200, $"status={deact.Status} body={deact.Body}");
        ver = deact.Json?.TryGetProperty("version", out var dv) == true ? dv.GetInt32() : ver + 1;
        var auditDeact = await CountAudit(ownerCs, "auth.role.deactivated", roleId);
        Ok("deactivate-empty-audit-row", auditDeact > 0, $"count={auditDeact}");

        var actRefuse = await PostJson(http, saTok, "api/roles/" + Uri.EscapeDataString(roleId) + "/active",
            new { version = ver, active = true, reason = "" });
        Ok("activate-empty-reason-refused",
            actRefuse.Status == 422 && actRefuse.Body.Contains("reason_length", StringComparison.Ordinal),
            $"status={actRefuse.Status} body={actRefuse.Body}");

        // Reactivate with a valid reason so we can leave a clean role; then probe holders path on a held role.
        var actOk = await PostJson(http, saTok, "api/roles/" + Uri.EscapeDataString(roleId) + "/active",
            new { version = ver, active = true, reason = "DEC-468 activate after empty-reason refuse" });
        Ok("activate-with-reason-ok", actOk.Status == 200, $"status={actOk.Status}");

        var paIdx = list.FindIndex(r => r.Id == "partner_admin");
        if (paIdx >= 0)
        {
            var deactHolders = await PostJson(http, saTok, "api/roles/partner_admin/active",
                new { version = list[paIdx].Version, active = false, reason = "" });
            Ok("deactivate-with-holders-has_holders",
                deactHolders.Status == 403 && deactHolders.Body.Contains("has_holders", StringComparison.Ordinal),
                $"status={deactHolders.Status} body={deactHolders.Body}");
        }
        else Ok("deactivate-with-holders-has_holders", false, "partner_admin missing");

        var saveLevels = await PostJson(http, saTok, "api/roles/partner_admin/permissions",
            new { version = paIdx >= 0 ? list[paIdx].Version : 1, reason = "", levels = new { locations = 3 } });
        Ok("save-levels-empty-reason-refused",
            saveLevels.Status == 422 && saveLevels.Body.Contains("reason_length", StringComparison.Ordinal),
            $"status={saveLevels.Status} body={saveLevels.Body}");

        Console.WriteLine($"dec468-http: pass={pass} fail={fail}");
        return fail == 0 ? 0 : 1;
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
        {
            var id = r.GetProperty("role_id").GetString() ?? "";
            var ver = r.GetProperty("version").GetInt32();
            list.Add((id, ver));
        }
        return list;
    }

    static async Task<int> CountAudit(string ownerCs, string eventType, string roleId)
    {
        if (string.IsNullOrEmpty(ownerCs) || string.IsNullOrEmpty(roleId)) return -1;
        await using var c = new NpgsqlConnection(ownerCs);
        await c.OpenAsync();
        await using var cmd = new NpgsqlCommand(
            @"SELECT count(*) FROM auth.audit_outbox
               WHERE event_type = $1
                 AND envelope->'details'->>'role_id' = $2", c);
        // envelope shape uses resource/details — match either common paths
        cmd.CommandText =
            @"SELECT count(*) FROM auth.audit_outbox
               WHERE event_type = $1
                 AND (
                   envelope->>'resource_id' = $2
                   OR envelope->'details'->>'role_id' = $2
                   OR envelope::text LIKE '%' || $2 || '%'
                 )";
        cmd.Parameters.AddWithValue(eventType);
        cmd.Parameters.AddWithValue(roleId);
        return Convert.ToInt32(await cmd.ExecuteScalarAsync());
    }

    static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "FloorFunds.sln"))
                || Directory.Exists(Path.Combine(dir.FullName, "src", "Auth.Data")))
                return dir.FullName;
            dir = dir.Parent;
        }
        return Directory.GetCurrentDirectory();
    }
}
