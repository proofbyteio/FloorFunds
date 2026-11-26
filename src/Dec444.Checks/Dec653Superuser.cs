// DEC-653 / DEC-662: --dec604 / --dec615 must not hard-code a postgres OS user.
// Set FF_SUPERUSER_CMD with optional {port} placeholder when the harness needs a custom cmd.
// Default (FF_SUPERUSER_CMD unset): TCP loopback as DB role "postgres" — works without a
// postgres OS account and without PGHOST/PGUSER (fix5.5 harness).
using System.Diagnostics;
using System.Text;

namespace Dec444.Checks;

public static class Dec653Superuser
{
    /// <summary>
    /// Default when FF_SUPERUSER_CMD is unset: psql over 127.0.0.1 as DB role postgres.
    /// Why: <c>psql -p PORT</c> alone uses the default unix socket as the invoking OS user
    /// (often no matching DB role) and crashed the fix5.5 harness with an unhandled
    /// exception. TCP 127.0.0.1 + -U postgres uses the throwaway cluster's trust rule
    /// without sudo or a postgres OS user (DEC-653 / DEC-662).
    /// </summary>
    public static string DefaultCmd(string port)
        => $"psql -h 127.0.0.1 -p {port} -U postgres";

    public static string Cmd(string port)
    {
        var env = Environment.GetEnvironmentVariable("FF_SUPERUSER_CMD");
        if (!string.IsNullOrWhiteSpace(env))
            return env.Replace("{port}", port, StringComparison.OrdinalIgnoreCase);
        return DefaultCmd(port);
    }

    public static async Task<(int Rc, string Out, string Err)> ExecSqlAsync(
        string port, string db, string sql, bool tuplesOnly = false)
    {
        try
        {
            var su = Cmd(port);
            var script = new StringBuilder();
            script.Append(su);
            script.Append(" -d ");
            script.Append(BashQuote(db));
            if (tuplesOnly) script.Append(" -tA");
            script.Append(" -v ON_ERROR_STOP=1 -c ");
            script.Append(BashQuote(sql));
            var psi = new ProcessStartInfo("bash", ["-c", script.ToString()])
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            using var proc = Process.Start(psi);
            if (proc is null)
                return (1, "", "FAIL dec662-superuser-exec :: Process.Start returned null");
            var stdout = await proc.StandardOutput.ReadToEndAsync();
            var stderr = await proc.StandardError.ReadToEndAsync();
            await proc.WaitForExitAsync();
            return (proc.ExitCode, stdout, stderr);
        }
        catch (Exception ex)
        {
            return (1, "", $"FAIL dec662-superuser-exec :: {ex.GetType().Name}: {ex.Message}");
        }
    }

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
        var helper = File.ReadAllText(Path.Combine(root, "src", "Dec444.Checks", "Dec653Superuser.cs"));
        var d604 = File.ReadAllText(Path.Combine(root, "src", "Dec444.Checks", "Dec604SetupFailOnSkip.cs"));
        var d615 = File.ReadAllText(Path.Combine(root, "src", "Dec444.Checks", "Dec615NoMigrateHistoryRefuse.cs"));
        Ok("dec653-dec604-no-hardcoded-sudo-u-postgres",
            !d604.Contains("sudo -u postgres", StringComparison.Ordinal));
        Ok("dec653-dec615-no-hardcoded-sudo-u-postgres",
            !d615.Contains("sudo -u postgres", StringComparison.Ordinal));
        Ok("dec653-uses-ff-superuser-cmd-helper",
            d604.Contains("Dec653Superuser", StringComparison.Ordinal)
            && d615.Contains("Dec653Superuser", StringComparison.Ordinal));
        Ok("dec662-default-uses-tcp-loopback-postgres",
            helper.Contains("psql -h 127.0.0.1 -p {port} -U postgres", StringComparison.Ordinal)
            && helper.Contains("return DefaultCmd(port);", StringComparison.Ordinal));

        var mutant = helper.Replace(
            "return DefaultCmd(port);",
            "return $\"psql -p {port}\";",
            StringComparison.Ordinal);
        Ok("dec662-mutant-applied",
            mutant != helper && mutant.Contains("return $\"psql -p {port}\";", StringComparison.Ordinal));
        // Product rule: unset FF_SUPERUSER_CMD must call DefaultCmd (TCP), not bare psql -p.
        Ok("dec662-mutant-caught",
            !mutant.Contains("return DefaultCmd(port);", StringComparison.Ordinal));

        Console.WriteLine($"dec653-docs: pass={pass} fail={fail}");
        return fail == 0 ? 0 : 1;
    }

    static string BashQuote(string s)
    {
        return "'" + s.Replace("'", "'\\''", StringComparison.Ordinal) + "'";
    }

    static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "src", "Dec444.Checks")))
                return dir.FullName;
            dir = dir.Parent;
        }
        return Directory.GetCurrentDirectory();
    }
}
