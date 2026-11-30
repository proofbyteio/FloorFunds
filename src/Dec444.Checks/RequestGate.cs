// Admin API Run(): a request holds one pooled connection for its whole transaction and, still holding it, opens a second short one
// (denial audit row, location-partner lookup, role-name lookup). With every pooled connection held by a request waiting for its
// second, nothing can finish: each waits out the acquire timeout and returns 500 instead of 403, and the denial it was recording
// is never written. Run admits at most half the pool's size of requests at a time, so that cannot happen.
//
//   --request-gate-docs   source gates + mutants (no database needed)
//   --request-gate        same + live burst. Needs ADMIN_API_BASE (the API itself, started with a SMALL pool, e.g.
//                         "Maximum Pool Size=16"), ADMIN_API_POOL (that size) and PA_TOKEN (a Partner Admin bearer token:
//                         /api/roles is refused for it with a denial audit row). Sends 10 x pool concurrent requests and expects
//                         every one to be a 403. Against the default pool of 100 the burst is not big enough to prove anything.
using System.Net.Http.Headers;

namespace Dec444.Checks;

public static class RequestGate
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
        var api = ApiSource.Handlers(root);
        var roles = ApiSource.Roles(root);
        var options = File.ReadAllText(Path.Combine(root, "src", "Admin.Api", "AdminApiOptions.cs")).Replace("\r\n", "\n", StringComparison.Ordinal);

        var runStart = api.IndexOf("async Task<IResult> Run(HttpContext ctx", StringComparison.Ordinal);
        var runEnd = api.IndexOf("static AdminIdentity Wire(", StringComparison.Ordinal);
        var run = runStart >= 0 && runEnd > runStart ? api[runStart..runEnd] : "";
        Ok("run-body-found", run.Length > 0, $"runStart={runStart} runEnd={runEnd}");

        const string slotsLine = "static int RequestSlots(NpgsqlDataSource ds) => Math.Max(1, new NpgsqlConnectionStringBuilder(ds.ConnectionString).MaxPoolSize / 2);";
        const string waitLine = "if (!await requestGate.WaitAsync(RequestGateWait, ctx.RequestAborted))";
        Ok("gate-is-a-semaphore-sized-by-request-slots", api.Contains("readonly SemaphoreSlim requestGate = new(RequestSlots(db));", StringComparison.Ordinal));
        Ok("slots-are-half-the-pool", api.Contains(slotsLine, StringComparison.Ordinal));
        Ok("gate-is-taken-before-the-request-connection-is-opened",
            run.IndexOf(waitLine, StringComparison.Ordinal) is var w and >= 0
            && run.IndexOf("c = await db.OpenConnectionAsync(ctx.RequestAborted);", StringComparison.Ordinal) is var o and >= 0 && w < o, run.Length == 0 ? "no run body" : null);
        Ok("full-gate-answers-503-with-retry-after",
            run.Contains("Retry-After", StringComparison.OrdinalIgnoreCase) || run.Contains("Headers.RetryAfter", StringComparison.Ordinal));
        Ok("slot-is-held-only-if-taken", run.Contains("gated = true;", StringComparison.Ordinal) && run.Contains("if (gated) requestGate.Release();", StringComparison.Ordinal));
        var release = run.IndexOf("if (gated) requestGate.Release();", StringComparison.Ordinal);
        var dispose = run.IndexOf("if (c is not null) await c.DisposeAsync();", StringComparison.Ordinal);
        Ok("slot-is-released-after-the-connection-is-back-in-the-pool", dispose >= 0 && release > dispose, $"dispose={dispose} release={release}");

        Ok("options-refuse-a-pool-smaller-than-2",
            options.Contains("MaxPoolSize < 2", StringComparison.Ordinal) && options.Contains("Maximum Pool Size must be at least 2", StringComparison.Ordinal));

        // The "half the pool" arithmetic assumes a request holds AT MOST TWO connections. Today: Run's own plus four short-lived second
        // ones (WriteLevelDeniedAsync, LocationPartnerAsync, WriteDeniedAsync, ThrowNameTakenAsync), never nested. A new site needs a review.
        var opens = Count(api, "OpenConnectionAsync(") + Count(roles, "OpenConnectionAsync(");
        Ok("connection-open-sites-unchanged-at-5-so-a-request-needs-at-most-2", opens == 5,
            $"{opens} OpenConnectionAsync call sites in LoginConfigApi*.cs: if you added one, make sure it is not held while another second connection is open, then update this number and the comment above Run");

        // Mutants: drop the gate; let the whole pool in.
        var m1 = run.Replace(waitLine, "if (false)", StringComparison.Ordinal);
        Ok("mutant-no-gate-applied", m1 != run);
        Ok("mutant-no-gate-caught", !m1.Contains(waitLine, StringComparison.Ordinal));
        var m2 = api.Replace("MaxPoolSize / 2);", "MaxPoolSize);", StringComparison.Ordinal);
        Ok("mutant-whole-pool-applied", m2 != api);
        Ok("mutant-whole-pool-caught", !m2.Contains(slotsLine, StringComparison.Ordinal));

        Console.WriteLine($"request-gate-docs: pass={pass} fail={fail}");
        return fail == 0 ? 0 : 1;
    }

    public static async Task<int> RunLiveAsync()
    {
        var docs = RunDocs();
        var baseUrl = Environment.GetEnvironmentVariable("ADMIN_API_BASE") ?? "";
        var tok = (Environment.GetEnvironmentVariable("PA_TOKEN") ?? "").Trim();
        var poolText = Environment.GetEnvironmentVariable("ADMIN_API_POOL") ?? "";
        if (string.IsNullOrWhiteSpace(baseUrl) || tok.Length == 0 || !int.TryParse(poolText, out var pool) || pool < 2)
        {
            Console.WriteLine("SKIP request-gate-live: set ADMIN_API_BASE (an API started with a small pool), ADMIN_API_POOL and PA_TOKEN");
            return docs;
        }

        var pass = 0;
        var fail = 0;
        void Ok(string name, bool cond, string? detail = null)
        {
            if (cond) { pass++; Console.WriteLine($"PASS {name}"); }
            else { fail++; Console.WriteLine($"FAIL {name}{(detail is null ? "" : " :: " + detail)}"); }
        }

        var n = Math.Min(400, pool * 10);
        using var http = new HttpClient { BaseAddress = new Uri(baseUrl), Timeout = TimeSpan.FromSeconds(90) };
        var start = new TaskCompletionSource();
        var tasks = Enumerable.Range(0, n).Select(async _ =>
        {
            await start.Task;
            using var req = new HttpRequestMessage(HttpMethod.Get, "api/roles");
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tok);
            try { using var res = await http.SendAsync(req); return (int)res.StatusCode; }
            catch (Exception) { return -1; }
        }).ToArray();
        await Task.Delay(300);
        start.SetResult();
        var codes = await Task.WhenAll(tasks);
        var by = codes.GroupBy(c => c).OrderBy(g => g.Key).ToDictionary(g => g.Key, g => g.Count());
        Console.WriteLine($"  {n} concurrent denied requests, pool={pool}: " + string.Join(", ", by.Select(kv => $"{kv.Key} x{kv.Value}")));
        Ok("every-denied-request-is-a-403", by.Count == 1 && by.ContainsKey(403), string.Join(", ", by.Select(kv => $"{kv.Key} x{kv.Value}")));

        Console.WriteLine($"request-gate-live: pass={pass} fail={fail}");
        return fail == 0 && docs == 0 ? 0 : 1;
    }

    static int Count(string s, string needle) => (s.Length - s.Replace(needle, "", StringComparison.Ordinal).Length) / needle.Length;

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
