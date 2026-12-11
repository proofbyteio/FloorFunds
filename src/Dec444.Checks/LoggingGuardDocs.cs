// The Admin API's startup guard against statement logging (AdminApiHost.RefuseStatementLogging).
// The session token is the parameter of auth.begin_request. PostgreSQL writes a statement's parameters to the
// server log in four situations; the guard refuses to start in each. This calls the guard itself with the text
// current_setting returns, and reads the source to see that the host asks the server for all six settings.
//
//   --logging-guard-docs   the guard's rule + source gates (no database needed)
using Admin.Api;

namespace Dec444.Checks;

public static class LoggingGuardDocs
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
        // statement, min duration, parameter length, parameter length on error, sample duration, sample rate
        static string Why(string st, string dur, string len, string onErr = "0", string sample = "-1", string rate = "1")
        {
            try { AdminApiHost.RefuseStatementLogging(st, dur, len, onErr, sample, rate); return ""; }
            catch (InvalidOperationException x) { return x.Message; }
        }
        static bool Refused(string why) => why.StartsWith("startup guard: ", StringComparison.Ordinal) && why.Contains("session token", StringComparison.Ordinal);

        // ---- allowed ----
        Ok("postgres-defaults-are-allowed", Why("none", "-1", "-1") == "");
        Ok("logging-changes-only-is-allowed", Why("ddl", "-1", "-1") == "" && Why("mod", "-1", "-1") == "");
        Ok("slow-statement-logging-without-parameters-is-allowed",
            Why("none", "0", "0") == "" && Why("none", "250ms", "0") == "" && Why("none", "1s", "0") == "" && Why("none", "-1", "0", "0", "100ms", "0.5") == "");
        Ok("sampling-switched-off-by-its-rate-is-allowed", Why("none", "-1", "-1", "0", "100ms", "0") == "");

        // ---- refused ----
        Ok("log-statement-all-is-refused-whatever-else", Refused(Why("all", "-1", "0")) && Refused(Why("ALL", "-1", "0")) && Refused(Why(" all ", "-1", "0")));
        Ok("every-statement-with-parameters-is-refused",
            Why("none", "0", "-1") == "startup guard: log_min_duration_statement=0 with parameter logging records the session token" && Refused(Why("none", "0", "1kB")));
        Ok("any-slow-statement-threshold-with-parameters-is-refused",
            new[] { "1ms", "250ms", "1s", "10s", "1min" }.All(d => Refused(Why("none", d, "-1")) && Refused(Why("none", d, "64"))));
        Ok("sampled-slow-statements-with-parameters-are-refused",
            Refused(Why("none", "-1", "-1", "0", "0", "1")) && Refused(Why("none", "-1", "-1", "0", "100ms", "0.01")) && Refused(Why("none", "-1", "512", "0", "1s", "1")));
        Ok("an-unreadable-sample-rate-is-treated-as-on", Refused(Why("none", "-1", "-1", "0", "100ms", "?")));
        Ok("parameters-on-error-are-refused", Refused(Why("none", "-1", "0", "-1")) && Refused(Why("none", "-1", "0", "1kB")) && Refused(Why("ddl", "-1", "-1", "64")));
        Ok("each-refusal-says-what-to-change",
            Why("none", "1s", "-1").EndsWith("set log_parameter_max_length=0", StringComparison.Ordinal)
            && Why("none", "-1", "-1", "0", "1s", "1").EndsWith("set log_parameter_max_length=0", StringComparison.Ordinal)
            && Why("none", "-1", "0", "-1").EndsWith("set it to 0", StringComparison.Ordinal));

        // ---- the host asks the server for every setting and passes them in order ----
        var host = ApiSource.ReadLf(Path.Combine(FeeConfigurationDocs.RepoRoot(), "src", "Admin.Api", "AdminApiHost.cs"));
        var guard = FeeConfigurationDocs.Slice(host, "public static async Task GuardRoleAsync(", "\n    }\n");
        var settings = new[] { "log_statement", "log_min_duration_statement", "log_parameter_max_length", "log_parameter_max_length_on_error", "log_min_duration_sample", "log_statement_sample_rate" };
        var at = settings.Select(s => guard.IndexOf("current_setting('" + s + "')", StringComparison.Ordinal)).ToArray();
        Ok("host-reads-all-six-settings-in-order", at.All(i => i >= 0) && at.Zip(at.Skip(1)).All(p => p.First < p.Second));
        Ok("host-passes-all-six-to-the-guard",
            guard.Contains("RefuseStatementLogging(r.GetString(5), r.GetString(6), r.GetString(7), r.GetString(8), r.GetString(9), r.GetString(10));", StringComparison.Ordinal));
        Ok("guard-runs-before-the-host-serves",
            FeeConfigurationDocs.Before(host, "await GuardRoleAsync(", "app.Map") || FeeConfigurationDocs.Before(host, "GuardRoleAsync(ds)", "return app;"));

        Console.WriteLine($"logging-guard-docs: pass={pass} fail={fail}");
        return fail == 0 ? 0 : 1;
    }
}
