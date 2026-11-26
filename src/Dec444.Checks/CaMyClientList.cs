// F-PO-R2-4 / UX-R2-1: CA may GET /api/orgs/clients for own client via my_client without clients list level.
using System.Net.Http.Headers;
using System.Text.Json;

namespace Dec444.Checks;

public static class CaMyClientList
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

        var api = File.ReadAllText(Path.Combine(RepoRoot(), "src", "Admin.Api", "LoginConfigApi.cs"));

        Ok("list-clients-ca-my-client-fallback",
            api.Contains("ScreenLevels.MyClient", StringComparison.Ordinal)
            && api.Contains("ListOrgClientsAsync", StringComparison.Ordinal)
            && api.Contains("who.IsClientAdmin", StringComparison.Ordinal)
            && api.Contains("!who.Grant.Meets(ScreenLevels.Clients", StringComparison.Ordinal));

        Console.WriteLine($"ca-my-client-list-docs: pass={pass} fail={fail}");
        // DEC-627: wrong DEC-524 citation on ListOrgClients (hooked here; no Program.cs change).
        if (Dec627Comment.RunDocs() != 0) fail++;
        return fail == 0 ? 0 : 1;
    }

    /// <summary>Live: CA with my_client View but not clients View → GET list 200 with only assigned client.</summary>
    public static async Task<int> RunHttpAsync()
    {
        var docs = RunDocs();
        if (docs != 0) return docs;

        var baseUrl = Environment.GetEnvironmentVariable("ADMIN_API_BASE") ?? "";
        var caTok = Environment.GetEnvironmentVariable("CA_TOKEN") ?? "";
        if (baseUrl.Length == 0 || caTok.Length == 0)
        {
            Console.WriteLine("SKIP ca-my-client-http: set ADMIN_API_BASE and CA_TOKEN");
            return 0;
        }

        var pass = 0;
        var fail = 0;
        void Ok(string name, bool cond, string? detail = null)
        {
            if (cond) { pass++; Console.WriteLine($"PASS {name}"); }
            else { fail++; Console.WriteLine($"FAIL {name}{(detail is null ? "" : " :: " + detail)}"); }
        }

        using var http = new HttpClient { BaseAddress = new Uri(baseUrl.TrimEnd('/') + "/") };
        using var req = new HttpRequestMessage(HttpMethod.Get, "api/orgs/clients?status=active&page=1");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", caTok);
        using var res = await http.SendAsync(req);
        var body = await res.Content.ReadAsStringAsync();
        Ok("ca-clients-list-200", res.StatusCode == System.Net.HttpStatusCode.OK, $"status={(int)res.StatusCode}");
        var count = 0;
        if (res.IsSuccessStatusCode)
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("rows", out var rows) && rows.ValueKind == JsonValueKind.Array)
                count = rows.GetArrayLength();
        }
        Ok("ca-clients-list-scoped-nonempty", count >= 1 && count <= 10, $"rows={count}");

        Console.WriteLine($"ca-my-client-list-http: pass={pass} fail={fail}");
        return fail == 0 ? 0 : 1;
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