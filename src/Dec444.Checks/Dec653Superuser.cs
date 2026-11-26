// DEC-653: --dec604 / --dec615 must not hard-code a postgres OS user.
// Set FF_SUPERUSER_CMD with optional {port} placeholder (e.g. "sudo -u postgres psql -p {port}"
// or plain "psql -p {port}" on hosts without a postgres OS account).
using System.Diagnostics;
using System.Text;

namespace Dec444.Checks;

public static class Dec653Superuser
{
    public static string Cmd(string port)
    {
        var env = Environment.GetEnvironmentVariable("FF_SUPERUSER_CMD");
        if (!string.IsNullOrWhiteSpace(env))
            return env.Replace("{port}", port, StringComparison.OrdinalIgnoreCase);
        // No OS-user hard-code: local psql on the throwaway port.
        return $"psql -p {port}";
    }

    public static async Task<(int Rc, string Out, string Err)> ExecSqlAsync(
        string port, string db, string sql, bool tuplesOnly = false)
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
        using var proc = Process.Start(psi)!;
        var stdout = await proc.StandardOutput.ReadToEndAsync();
        var stderr = await proc.StandardError.ReadToEndAsync();
        await proc.WaitForExitAsync();
        return (proc.ExitCode, stdout, stderr);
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
        var d604 = File.ReadAllText(Path.Combine(root, "src", "Dec444.Checks", "Dec604SetupFailOnSkip.cs"));
        var d615 = File.ReadAllText(Path.Combine(root, "src", "Dec444.Checks", "Dec615NoMigrateHistoryRefuse.cs"));
        Ok("dec653-dec604-no-hardcoded-sudo-u-postgres",
            !d604.Contains("sudo -u postgres", StringComparison.Ordinal));
        Ok("dec653-dec615-no-hardcoded-sudo-u-postgres",
            !d615.Contains("sudo -u postgres", StringComparison.Ordinal));
        Ok("dec653-uses-ff-superuser-cmd-helper",
            d604.Contains("Dec653Superuser", StringComparison.Ordinal)
            && d615.Contains("Dec653Superuser", StringComparison.Ordinal));

        var mutant = d604.Replace("Dec653Superuser.Cmd(port)", "\"sudo -u postgres psql -p \" + port", StringComparison.Ordinal);
        Ok("dec653-mutant-applied", mutant != d604 && mutant.Contains("sudo -u postgres", StringComparison.Ordinal));
        var mutantPassesProduct = !mutant.Contains("sudo -u postgres", StringComparison.Ordinal);
        Ok("dec653-mutant-caught", !mutantPassesProduct);

        Console.WriteLine($"dec653-docs: pass={pass} fail={fail}");
        return fail == 0 ? 0 : 1;
    }

    static string BashQuote(string s)
    {
        // Safe single-quote wrapping for bash -c.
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
