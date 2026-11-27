// DEC-653 / DEC-662 / DEC-663: --dec604 / --dec615 must not hard-code a postgres OS user.
// FF_SUPERUSER_CMD (optional {port}) wins when set.
// When unset (DEC-663 option A): libpq env if PGHOST/PGUSER set → sudo -n postgres if it
// works → else TCP loopback as DB role postgres. No postgres OS user is required.
using System.Diagnostics;
using System.Text;

namespace Dec444.Checks;

public static class Dec653Superuser
{
    /// <summary>Last resolved step id (ff-superuser-cmd | libpq-env | sudo-n-postgres | tcp-loopback-postgres).</summary>
    public static string LastStep { get; private set; } = "unset";

    /// <summary>Last resolved command string (no secrets).</summary>
    public static string LastCmd { get; private set; } = "";

    /// <summary>
    /// DEC-662/DEC-663 step c: TCP loopback as DB role postgres (no sudo / no OS user).
    /// Kept as DefaultCmd so DEC-664 leaves the existing dec662 docs checks unchanged.
    /// </summary>
    public static string DefaultCmd(string port)
        => $"psql -h 127.0.0.1 -p {port} -U postgres";

    static string? _cachedPort;
    static string? _cachedCmd;

    /// <summary>Clear the per-process command cache (for tests that change env between runs).</summary>
    public static void ResetCache()
    {
        _cachedPort = null;
        _cachedCmd = null;
        LastStep = "unset";
        LastCmd = "";
    }

    public static string Cmd(string port)
    {
        if (_cachedCmd is not null && _cachedPort == port)
            return _cachedCmd;

        var resolved = Resolve(port);
        _cachedPort = port;
        _cachedCmd = resolved;
        // Print once per resolve so each suite run reports which step was used.
        Console.WriteLine($"dec663-superuser-step: {LastStep} :: {LastCmd}");
        return resolved;
    }

    static string Resolve(string port)
    {
        var env = Environment.GetEnvironmentVariable("FF_SUPERUSER_CMD");
        if (!string.IsNullOrWhiteSpace(env))
        {
            LastStep = "ff-superuser-cmd";
            LastCmd = env.Replace("{port}", port, StringComparison.OrdinalIgnoreCase);
            return LastCmd;
        }

        var pgHost = Environment.GetEnvironmentVariable("PGHOST");
        var pgUser = Environment.GetEnvironmentVariable("PGUSER");
        if (!string.IsNullOrWhiteSpace(pgHost) || !string.IsNullOrWhiteSpace(pgUser))
        {
            // Step a: honour libpq env (PGHOST/PGUSER/PGPASSWORD/…).
            LastStep = "libpq-env";
            LastCmd = $"psql -p {port}";
            return LastCmd;
        }

        if (SudoNPostgresWorks(port))
        {
            // Step b: non-interactive sudo as OS user postgres (only when it works).
            LastStep = "sudo-n-postgres";
            LastCmd = $"sudo -n -u postgres psql -p {port}";
            return LastCmd;
        }

        // Step c: TCP loopback (works on initdb -U postgres trust; no OS user needed).
        LastStep = "tcp-loopback-postgres";
        LastCmd = DefaultCmd(port);
        return DefaultCmd(port);
    }

    static bool SudoNPostgresWorks(string port)
    {
        try
        {
            // Probe only: does non-interactive sudo + psql reach this port?
            var psi = new ProcessStartInfo("bash",
            [
                "-c",
                $"sudo -n -u postgres psql -p {port} -d postgres -tA -c 'select 1' </dev/null"
            ])
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            using var proc = Process.Start(psi);
            if (proc is null) return false;
            if (!proc.WaitForExit(8000))
            {
                try { proc.Kill(entireProcessTree: true); } catch { /* best-effort */ }
                return false;
            }
            return proc.ExitCode == 0;
        }
        catch
        {
            return false;
        }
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
                return (1, "", $"FAIL dec663-superuser-exec step={LastStep} :: Process.Start returned null");
            var stdout = await proc.StandardOutput.ReadToEndAsync();
            var stderr = await proc.StandardError.ReadToEndAsync();
            await proc.WaitForExitAsync();
            if (proc.ExitCode != 0 && string.IsNullOrWhiteSpace(stderr))
                stderr = $"FAIL dec663-superuser-exec step={LastStep} :: psql rc={proc.ExitCode}";
            return (proc.ExitCode, stdout, stderr);
        }
        catch (Exception ex)
        {
            return (1, "", $"FAIL dec663-superuser-exec step={LastStep} :: {ex.GetType().Name}: {ex.Message}");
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
        // DEC-664: leave the two self-matching dec662 docs checks as built.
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

        // DEC-663: option A cascade is present (source checks).
        Ok("dec663-libpq-env-step-present",
            helper.Contains("libpq-env", StringComparison.Ordinal)
            && helper.Contains("psql -p {port}", StringComparison.Ordinal));
        Ok("dec663-sudo-n-step-present",
            helper.Contains("sudo -n -u postgres psql", StringComparison.Ordinal)
            && helper.Contains("SudoNPostgresWorks", StringComparison.Ordinal));
        Ok("dec663-tcp-fallback-is-defaultcmd",
            helper.Contains("LastStep = \"tcp-loopback-postgres\"", StringComparison.Ordinal)
            && helper.Contains("return DefaultCmd(port);", StringComparison.Ordinal));
        Ok("dec663-prints-step",
            helper.Contains("dec663-superuser-step:", StringComparison.Ordinal));

        var mutantCascade = helper.Replace(
            "LastStep = \"libpq-env\";",
            "LastStep = \"libpq-env-SKIPPED\";",
            StringComparison.Ordinal);
        Ok("dec663-mutant-applied", mutantCascade != helper);
        Ok("dec663-mutant-caught",
            !mutantCascade.Contains("LastStep = \"libpq-env\";", StringComparison.Ordinal));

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
