// UX-R2-2: PA create forms may list partners via my_partner when partners list level is missing.
using System.Net.Http.Headers;
using System.Text.Json;

namespace Dec444.Checks;

public static class PaPartnerListCreateForms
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

        Ok("list-partners-pa-my-partner-fallback",
            api.Contains("ListOrgPartnersAsync", StringComparison.Ordinal)
            && api.Contains("ScreenLevels.MyPartner", StringComparison.Ordinal)
            && api.Contains("who.IsPartnerAdmin", StringComparison.Ordinal));

        Console.WriteLine($"pa-partner-list-docs: pass={pass} fail={fail}");
        return fail == 0 ? 0 : 1;
    }

    public static async Task<int> RunHttpAsync()
    {
        var docs = RunDocs();
        if (docs != 0) return docs;

        var baseUrl = Environment.GetEnvironmentVariable("ADMIN_API_BASE") ?? "";
        var paTok = Environment.GetEnvironmentVariable("PA_TOKEN") ?? "";
        if (baseUrl.Length == 0 || paTok.Length == 0)
        {
            Console.WriteLine("SKIP pa-partner-list-http: set ADMIN_API_BASE and PA_TOKEN");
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
        using var req = new HttpRequestMessage(HttpMethod.Get, "api/orgs/partners?status=active&page=1");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", paTok);
        using var res = await http.SendAsync(req);
        var body = await res.Content.ReadAsStringAsync();
        Ok("pa-partners-list-200", res.StatusCode == System.Net.HttpStatusCode.OK, $"status={(int)res.StatusCode}");
        var expectedPartner = Environment.GetEnvironmentVariable("PA_PARTNER_ID") ?? "";
        var count = 0;
        string? onlyId = null;
        if (res.IsSuccessStatusCode)
        {
            using var doc = JsonDocument.Parse(body);
            // ListOrgPartnersAsync returns { items: [...] } (not rows).
            if (doc.RootElement.TryGetProperty("items", out var rows) && rows.ValueKind == JsonValueKind.Array)
            {
                count = rows.GetArrayLength();
                if (count == 1 && rows[0].TryGetProperty("partner_id", out var pid))
                    onlyId = pid.GetString();
            }
        }
        // UX-R2-2: exactly the PA's own partner (not <= 5, which a full seed list would also pass).
        Ok("pa-partners-list-scoped",
            count == 1
            && expectedPartner.Length > 0
            && string.Equals(onlyId, expectedPartner, StringComparison.Ordinal),
            $"rows={count} id={onlyId} expected={expectedPartner}");

        Console.WriteLine($"pa-partner-list-http: pass={pass} fail={fail}");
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