// Roles API: a malformed, empty, undecodable, duplicate-key, too-deep or wrongly typed request body must be
// refused with a named 422, never an unhandled exception (500). A 500 also makes Run log an Error and clear
// the whole Npgsql pool, so one bad client request degrades every other request.
//
//   --roles-malformed-docs   source gates + mutant (no database needed)
//   --roles-malformed        same + HTTP cases when ADMIN_API_BASE and SA_TOKEN are set
using System.Net.Http.Headers;
using System.Text;

namespace Dec444.Checks;

public static class RolesMalformedBody
{
    const string Helper = "ParseObject(read.Bytes) ?? throw Err(422, \"invalid_json\")";

    public static int RunDocs()
    {
        var pass = 0;
        var fail = 0;
        void Ok(string name, bool cond, string? detail = null)
        {
            if (cond) { pass++; Console.WriteLine($"PASS {name}"); }
            else { fail++; Console.WriteLine($"FAIL {name}{(detail is null ? "" : " :: " + detail)}"); }
        }

        var roles = File.ReadAllText(Path.Combine(RepoRoot(), "src", "Admin.Api", "LoginConfigApi.Roles.cs"));

        int Count(string src, string needle) =>
            (src.Length - src.Replace(needle, "", StringComparison.Ordinal).Length) / needle.Length;

        // The shared helper is the only place a role body is read and parsed.
        Ok("helper-uses-guarded-parse-object", roles.Contains(Helper, StringComparison.Ordinal));
        Ok("helper-reads-body-once", Count(roles, "await ReadBodyAsync(ctx)") == 1, $"count={Count(roles, "await ReadBodyAsync(ctx)")}");
        Ok("four-handlers-use-helper", Count(roles, "await ReadRoleBodyAsync(ctx)") == 4, $"count={Count(roles, "await ReadRoleBodyAsync(ctx)")}");

        // Neither call may appear in a role handler: JsonDocument.Parse throws JsonException on bad JSON, and
        // JsonElement.TryGetInt32 throws InvalidOperationException (not false) on a non-number.
        Ok("no-direct-json-document-parse", !roles.Contains("JsonDocument.Parse(", StringComparison.Ordinal));
        Ok("no-unguarded-version-try-get-int32", !roles.Contains("verEl.TryGetInt32", StringComparison.Ordinal));
        Ok("version-read-through-guarded-helper", Count(roles, "TryRoleInt(root, \"version\"") == 3, $"count={Count(roles, "TryRoleInt(root, \"version\"")}");
        Ok("try-role-int-checks-value-kind-first",
            roles.Contains("el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out value)", StringComparison.Ordinal));

        // Mutant: the old behaviour (parse directly) must trip the gates above.
        var mutant = roles.Replace(Helper, "JsonDocument.Parse(read.Bytes!).RootElement", StringComparison.Ordinal);
        Ok("mutant-applied", mutant != roles);
        Ok("mutant-caught-by-helper-gate", !mutant.Contains(Helper, StringComparison.Ordinal));
        Ok("mutant-caught-by-no-parse-gate", mutant.Contains("JsonDocument.Parse(", StringComparison.Ordinal));

        Console.WriteLine($"roles-malformed-docs: pass={pass} fail={fail}");
        return fail == 0 ? 0 : 1;
    }

    public static async Task<int> RunHttpAsync()
    {
        var docs = RunDocs();
        var baseUrl = Environment.GetEnvironmentVariable("ADMIN_API_BASE") ?? "";
        var saTok = Environment.GetEnvironmentVariable("SA_TOKEN") ?? "";
        if (string.IsNullOrWhiteSpace(baseUrl) || string.IsNullOrWhiteSpace(saTok))
        {
            Console.WriteLine("SKIP roles-malformed-http: set ADMIN_API_BASE and SA_TOKEN");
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

        // Validation runs before any database write, so these never change a role, even a built-in one.
        var deep = string.Concat(Enumerable.Repeat("{\"a\":", 20)) + "1" + new string('}', 20);
        var cases = new (string Name, HttpMethod Method, string Path, string Body, string Error)[]
        {
            ("create-malformed-json",        HttpMethod.Post, "api/roles", "{bad", "invalid_json"),
            ("create-empty-body",            HttpMethod.Post, "api/roles", "", "invalid_json"),
            ("create-json-array",            HttpMethod.Post, "api/roles", "[]", "invalid_json"),
            ("create-unpaired-surrogate",    HttpMethod.Post, "api/roles", "{\"name\":\"\\ud83d\"}", "invalid_json"),
            ("create-nesting-too-deep",      HttpMethod.Post, "api/roles", deep, "invalid_json"),
            ("create-duplicate-keys",        HttpMethod.Post, "api/roles", "{\"name\":\"Dup One\",\"name\":\"Dup Two\"}", "invalid_json"),
            ("rename-version-is-string",     HttpMethod.Post, "api/roles/support/rename", "{\"version\":\"x\",\"name\":\"Zed Role\"}", "version_required"),
            ("rename-version-is-fraction",   HttpMethod.Post, "api/roles/support/rename", "{\"version\":1.5,\"name\":\"Zed Role\"}", "version_required"),
            ("rename-malformed-json",        HttpMethod.Post, "api/roles/support/rename", "{bad", "invalid_json"),
            ("active-version-is-string",     HttpMethod.Post, "api/roles/support/active", "{\"version\":\"x\",\"active\":false}", "version_required"),
            ("active-malformed-json",        HttpMethod.Post, "api/roles/support/active", "{bad", "invalid_json"),
            ("permissions-version-is-string", HttpMethod.Put, "api/roles/support/permissions", "{\"version\":\"1\",\"reason\":\"a valid reason\",\"levels\":{}}", "version_required"),
            ("permissions-malformed-json",   HttpMethod.Put,  "api/roles/support/permissions", "{bad", "invalid_json"),
            ("permissions-empty-body",       HttpMethod.Put,  "api/roles/support/permissions", "", "invalid_json"),
        };

        foreach (var c in cases)
        {
            var (status, body) = await SendRaw(http, saTok, c.Method, c.Path, c.Body);
            Ok($"{c.Name}-422-{c.Error}",
                status == 422 && body.Contains($"\"{c.Error}\"", StringComparison.Ordinal),
                $"status={status} body={body}");
        }

        // A request that used to take the 500 path also cleared the connection pool; the next request must be unaffected.
        using (var req = new HttpRequestMessage(HttpMethod.Get, "api/roles"))
        {
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", saTok);
            using var res = await http.SendAsync(req);
            Ok("roles-list-still-200-after-bad-bodies", (int)res.StatusCode == 200, $"status={(int)res.StatusCode}");
        }

        Console.WriteLine($"roles-malformed-http: pass={pass} fail={fail}");
        return fail == 0 && docs == 0 ? 0 : 1;
    }

    static async Task<(int Status, string Body)> SendRaw(HttpClient http, string tok, HttpMethod method, string path, string body)
    {
        using var req = new HttpRequestMessage(method, path);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tok);
        req.Content = new StringContent(body, Encoding.UTF8, "application/json");
        using var res = await http.SendAsync(req);
        return ((int)res.StatusCode, await res.Content.ReadAsStringAsync());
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
