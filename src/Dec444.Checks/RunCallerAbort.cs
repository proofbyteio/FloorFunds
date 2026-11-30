// Admin API Run(): a caller that goes away mid-request (reset, dropped connection, body Kestrel refuses) must not be logged as a
// server failure and must not cost every other request its database connection. It used to take the generic catch: an Error line,
// a 500 nobody receives, and NpgsqlConnection.ClearPool, which drops every idle connection in the pool.
//
//   --run-abort-docs   source gates + mutant (no database needed)
//   --run-abort        same + live: needs ADMIN_API_BASE (the Admin API itself, not the shell), SA_TOKEN, and ADMIN_API_LOG
//                      (path to the API's stdout log; ';' separates more than one). Drops 10 requests mid-body and expects no
//                      new "admin-api request failed" line, and the API still answering afterwards.
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;

namespace Dec444.Checks;

public static class RunCallerAbort
{
    const string UnconditionalClear = "if (c is not null) { try { NpgsqlConnection.ClearPool(c); } catch { } }";
    const string GuardedClear = "if (c is not null && ConnectionMaybeBroken(x)) { try { NpgsqlConnection.ClearPool(c); } catch { } }";

    public static int RunDocs()
    {
        var pass = 0;
        var fail = 0;
        void Ok(string name, bool cond, string? detail = null)
        {
            if (cond) { pass++; Console.WriteLine($"PASS {name}"); }
            else { fail++; Console.WriteLine($"FAIL {name}{(detail is null ? "" : " :: " + detail)}"); }
        }

        var api = ApiSource.Handlers(RepoRoot());
        var gone = api.IndexOf("catch (Exception x) when (CallerGone(x, ctx))", StringComparison.Ordinal);
        var generic = api.IndexOf("catch (Exception x)\n        {", StringComparison.Ordinal);

        Ok("caller-gone-catch-exists", gone >= 0);
        Ok("caller-gone-catch-comes-before-the-generic-catch", gone >= 0 && generic > gone, $"gone={gone} generic={generic}");
        Ok("caller-gone-catch-does-not-clear-the-pool",
            gone >= 0 && generic > gone && !api[gone..generic].Contains("ClearPool", StringComparison.Ordinal));
        Ok("caller-gone-covers-rejected-bodies", api.Contains("x is BadHttpRequestException", StringComparison.Ordinal));
        Ok("caller-gone-covers-cancelled-requests",
            api.Contains("ctx.RequestAborted.IsCancellationRequested", StringComparison.Ordinal)
            && api.Contains("x is OperationCanceledException", StringComparison.Ordinal));
        Ok("generic-catch-clears-the-pool-only-for-a-suspect-connection", api.Contains(GuardedClear, StringComparison.Ordinal));
        // Scoped to Run itself: SafeRollback legitimately clears the pool unconditionally (a failed rollback means a broken connection).
        var runStart = api.IndexOf("async Task<IResult> Run(HttpContext ctx", StringComparison.Ordinal);
        var runEnd = api.IndexOf("static AdminIdentity Wire(", StringComparison.Ordinal);
        var run = runStart >= 0 && runEnd > runStart ? api[runStart..runEnd] : "";
        Ok("run-body-found", run.Length > 0, $"runStart={runStart} runEnd={runEnd}");
        Ok("no-unconditional-clear-pool-in-run", run.Length > 0 && !run.Contains(UnconditionalClear, StringComparison.Ordinal));
        Ok("broken-connection-covers-io-and-npgsql-and-class-08-57P",
            api.Contains("NpgsqlException or IOException", StringComparison.Ordinal)
            && api.Contains("StartsWith(\"08\"", StringComparison.Ordinal)
            && api.Contains("StartsWith(\"57P\"", StringComparison.Ordinal));
        Ok("a-failed-rollback-still-clears-the-pool",
            api.Contains("catch { if (c is not null) { try { NpgsqlConnection.ClearPool(c); } catch { } } }", StringComparison.Ordinal));
        Ok("real-failures-still-log-an-error-and-return-500",
            api.Contains("log.LogError(\"admin-api request failed:", StringComparison.Ordinal)
            && generic > 0 && api.IndexOf("return Results.StatusCode(500);", generic, StringComparison.Ordinal) > generic);

        // Mutants: put the old unconditional clear back; remove the caller-gone catch.
        var m1 = run.Replace(GuardedClear, UnconditionalClear, StringComparison.Ordinal);
        Ok("mutant-unconditional-clear-applied", m1 != run);
        Ok("mutant-unconditional-clear-caught", m1.Contains(UnconditionalClear, StringComparison.Ordinal));
        var m2 = api.Replace("catch (Exception x) when (CallerGone(x, ctx))", "catch (Exception x) when (false)", StringComparison.Ordinal);
        Ok("mutant-no-caller-gone-catch-applied", m2 != api);
        Ok("mutant-no-caller-gone-catch-caught", !m2.Contains("when (CallerGone(x, ctx))", StringComparison.Ordinal));

        Console.WriteLine($"run-abort-docs: pass={pass} fail={fail}");
        return fail == 0 ? 0 : 1;
    }

    public static async Task<int> RunLiveAsync()
    {
        var docs = RunDocs();
        var baseUrl = Environment.GetEnvironmentVariable("ADMIN_API_BASE") ?? "";
        var tok = (Environment.GetEnvironmentVariable("SA_TOKEN") ?? "").Trim();
        var logs = (Environment.GetEnvironmentVariable("ADMIN_API_LOG") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (string.IsNullOrWhiteSpace(baseUrl) || tok.Length == 0 || logs.Length == 0)
        {
            Console.WriteLine("SKIP run-abort-live: set ADMIN_API_BASE (the API itself), SA_TOKEN and ADMIN_API_LOG");
            return docs;
        }

        var pass = 0;
        var fail = 0;
        void Ok(string name, bool cond, string? detail = null)
        {
            if (cond) { pass++; Console.WriteLine($"PASS {name}"); }
            else { fail++; Console.WriteLine($"FAIL {name}{(detail is null ? "" : " :: " + detail)}"); }
        }

        var uri = new Uri(baseUrl);
        int FailedLines() => logs.Where(File.Exists).Sum(p => ReadShared(p).Count(l => l.Contains("admin-api request failed", StringComparison.Ordinal)));

        using var http = new HttpClient { BaseAddress = uri };
        async Task<int> ListRoles()
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, "api/roles");
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tok);
            using var res = await http.SendAsync(req);
            return (int)res.StatusCode;
        }

        Ok("api-answers-before", await ListRoles() == 200);
        var before = FailedLines();

        // Promise a 500-byte body, send 14 bytes, vanish. Half as a clean close, half as a hard reset.
        for (var i = 0; i < 10; i++)
        {
            using var tcp = new TcpClient();
            await tcp.ConnectAsync(uri.Host, uri.Port);
            var head = $"POST /api/roles HTTP/1.1\r\nHost: {uri.Authority}\r\nAuthorization: Bearer {tok}\r\nContent-Type: application/json\r\nContent-Length: 500\r\n\r\n{{\"name\":\"abort";
            await tcp.GetStream().WriteAsync(Encoding.ASCII.GetBytes(head));
            await Task.Delay(400);                                  // let the API open its session and start reading the body
            if (i % 2 == 1) tcp.Client.LingerState = new LingerOption(true, 0);   // hard reset instead of FIN
        }
        await Task.Delay(1500);

        var added = FailedLines() - before;
        Ok("dropped-requests-log-no-failure", added == 0, $"{added} new 'admin-api request failed' line(s)");
        Ok("api-still-answers-after", await ListRoles() == 200);

        Console.WriteLine($"run-abort-live: pass={pass} fail={fail}");
        return fail == 0 && docs == 0 ? 0 : 1;
    }

    // The API writes its log while we read it.
    static IEnumerable<string> ReadShared(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var sr = new StreamReader(fs);
        var lines = new List<string>();
        for (var l = sr.ReadLine(); l is not null; l = sr.ReadLine()) lines.Add(l);
        return lines;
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
