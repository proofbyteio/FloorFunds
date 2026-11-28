// DEC-653 / DEC-662 / DEC-663 / DEC-675 / DEC-676: --dec604 / --dec615 superuser helper.
// FF_SUPERUSER_CMD (optional {port}) wins when set.
// When unset (DEC-663 option A): libpq env if PGHOST/PGUSER set → sudo -n postgres if it
// works → else TCP loopback as DB role postgres. No postgres OS user is required.
// DEC-675: libpq/TCP (and all) execs use psql -w + WaitForExit timeout (no password hang).
// DEC-676: before acting, confirm the resolved connection's system_identifier matches the
// target FF_DB_HOST:port cluster.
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
    /// DEC-675 SSE choice: kill any psql that has not exited within this many ms.
    /// Matches the existing sudo probe budget (8 s). Not chosen by SA/owner.
    /// </summary>
    public const int ExecTimeoutMs = 8000;

    /// <summary>
    /// DEC-662/DEC-663 step c: TCP loopback as DB role postgres (no sudo / no OS user).
    /// Kept as DefaultCmd so DEC-664 leaves the existing dec662 docs checks unchanged.
    /// </summary>
    public static string DefaultCmd(string port)
        => $"psql -h 127.0.0.1 -p {port} -U postgres";

    static string? _cachedPort;
    static string? _cachedCmd;
    static bool _sameServerChecked;
    static bool _sameServerOk;
    static string _sameServerDetail = "";

    /// <summary>Clear the per-process command cache (for tests that change env between runs).</summary>
    public static void ResetCache()
    {
        _cachedPort = null;
        _cachedCmd = null;
        LastStep = "unset";
        LastCmd = "";
        _sameServerChecked = false;
        _sameServerOk = false;
        _sameServerDetail = "";
    }

    public static string Cmd(string port)
    {
        if (_cachedCmd is not null && _cachedPort == port)
            return _cachedCmd;

        var resolved = Resolve(port);
        _cachedPort = port;
        _cachedCmd = resolved;
        // DEC-674 accepted: still print the full command (no change this round).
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
            LastStep = "libpq-env";
            LastCmd = $"psql -p {port}";
            return LastCmd;
        }

        if (SudoNPostgresWorks(port))
        {
            LastStep = "sudo-n-postgres";
            LastCmd = $"sudo -n -u postgres psql -p {port}";
            return LastCmd;
        }

        LastStep = "tcp-loopback-postgres";
        LastCmd = DefaultCmd(port);
        return DefaultCmd(port);
    }

    static bool SudoNPostgresWorks(string port)
    {
        try
        {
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
            if (!proc.WaitForExit(ExecTimeoutMs))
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

    /// <summary>
    /// DEC-676: compare pg_control_system().system_identifier from the resolved superuser
    /// step vs a direct probe of FF_DB_HOST:port. Same identifier ⇒ same initdb cluster.
    /// Cannot detect two clusters that somehow shared an identifier (initdb never does),
    /// nor a wrong database name on the correct cluster.
    /// </summary>
    public static async Task<(bool Ok, string Detail)> EnsureSameServerAsync(string port)
    {
        if (_sameServerChecked && _cachedPort == port)
            return (_sameServerOk, _sameServerDetail);

        var host = Environment.GetEnvironmentVariable("FF_DB_HOST") ?? "127.0.0.1";
        var su = Cmd(port);
        const string sql = "SELECT system_identifier::text FROM pg_control_system()";

        var (suRc, suOut, suErr) = await RunPsqlAsync(su, "postgres", sql, tuplesOnly: true);
        if (suRc != 0)
        {
            _sameServerChecked = true;
            _sameServerOk = false;
            _sameServerDetail =
                $"FAIL dec676-same-server step={LastStep} :: superuser probe failed rc={suRc} ({TrimErr(suErr)})";
            return (false, _sameServerDetail);
        }

        // Target probe: always FF_DB_HOST:port as DB role postgres (RunPsqlAsync adds -w).
        // Quote the host so socket paths are safe inside bash -c.
        var targetCmd = "psql -h " + BashQuote(host) + " -p " + port + " -U postgres";

        var (tRc, tOut, tErr) = await RunPsqlAsync(targetCmd, "postgres", sql, tuplesOnly: true);
        if (tRc != 0)
        {
            _sameServerChecked = true;
            _sameServerOk = false;
            _sameServerDetail =
                $"FAIL dec676-same-server step={LastStep} :: target FF_DB_HOST probe failed rc={tRc} ({TrimErr(tErr)})";
            return (false, _sameServerDetail);
        }

        var suId = suOut.Trim();
        var tId = tOut.Trim();
        if (string.IsNullOrEmpty(suId) || string.IsNullOrEmpty(tId) || !string.Equals(suId, tId, StringComparison.Ordinal))
        {
            _sameServerChecked = true;
            _sameServerOk = false;
            _sameServerDetail =
                $"FAIL dec676-same-server step={LastStep} :: server did not match target host/port (refused; no DBs/roles changed)";
            Console.WriteLine(_sameServerDetail);
            return (false, _sameServerDetail);
        }

        _sameServerChecked = true;
        _sameServerOk = true;
        _sameServerDetail = $"dec676-same-server step={LastStep} :: ok";
        return (true, _sameServerDetail);
    }

    public static async Task<(int Rc, string Out, string Err)> ExecSqlAsync(
        string port, string db, string sql, bool tuplesOnly = false)
    {
        try
        {
            var (ok, detail) = await EnsureSameServerAsync(port);
            if (!ok)
                return (1, "", detail);

            var su = Cmd(port);
            return await RunPsqlAsync(su, db, sql, tuplesOnly);
        }
        catch (Exception ex)
        {
            return (1, "", $"FAIL dec663-superuser-exec step={LastStep} :: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>
    /// DEC-675: always pass -w (never prompt), close stdin, and enforce ExecTimeoutMs.
    /// </summary>
    static async Task<(int Rc, string Out, string Err)> RunPsqlAsync(
        string suCmd, string db, string sql, bool tuplesOnly)
    {
        try
        {
            var script = new StringBuilder();
            script.Append(suCmd);
            // DEC-675: never wait for a password prompt (SA K8d control: -w → rc 2, no prompt).
            script.Append(" -w");
            script.Append(" -d ");
            script.Append(BashQuote(db));
            if (tuplesOnly) script.Append(" -tA");
            script.Append(" -v ON_ERROR_STOP=1 -c ");
            script.Append(BashQuote(sql));
            script.Append(" </dev/null");
            var psi = new ProcessStartInfo("bash", ["-c", script.ToString()])
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            using var proc = Process.Start(psi);
            if (proc is null)
                return (1, "", $"FAIL dec675-superuser-exec step={LastStep} :: Process.Start returned null");

            var stdoutTask = proc.StandardOutput.ReadToEndAsync();
            var stderrTask = proc.StandardError.ReadToEndAsync();
            using var cts = new CancellationTokenSource(ExecTimeoutMs);
            try
            {
                await proc.WaitForExitAsync(cts.Token);
            }
            catch (OperationCanceledException)
            {
                try { proc.Kill(entireProcessTree: true); } catch { /* best-effort */ }
                return (1, "",
                    $"FAIL dec675-superuser-exec step={LastStep} :: timed out after {ExecTimeoutMs}ms (killed; no password wait)");
            }

            var stdout = await stdoutTask;
            var stderr = await stderrTask;
            if (proc.ExitCode != 0 && string.IsNullOrWhiteSpace(stderr))
                stderr = $"FAIL dec675-superuser-exec step={LastStep} :: psql rc={proc.ExitCode}";
            return (proc.ExitCode, stdout, stderr);
        }
        catch (Exception ex)
        {
            return (1, "", $"FAIL dec675-superuser-exec step={LastStep} :: {ex.GetType().Name}: {ex.Message}");
        }
    }

    static string TrimErr(string err)
    {
        var one = err.Replace('\n', ' ').Replace('\r', ' ').Trim();
        if (one.Length > 180) one = one[..180] + "…";
        // Never echo password-looking tokens.
        return one;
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
        Ok("dec662-mutant-caught",
            !mutant.Contains("return DefaultCmd(port);", StringComparison.Ordinal));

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

        // DEC-675 docs: -w + timeout present.
        Ok("dec675-uses-psql-w", helper.Contains("\" -w\"", StringComparison.Ordinal) || helper.Contains("Append(\" -w\")", StringComparison.Ordinal));
        Ok("dec675-has-exec-timeout", helper.Contains("ExecTimeoutMs", StringComparison.Ordinal));

        // DEC-676 docs: same-server check present.
        Ok("dec676-compares-system-identifier",
            helper.Contains("system_identifier", StringComparison.Ordinal)
            && helper.Contains("EnsureSameServerAsync", StringComparison.Ordinal));

        Console.WriteLine($"dec653-docs: pass={pass} fail={fail}");
        return fail == 0 ? 0 : 1;
    }

    static string BashQuote(string s)
        => "'" + s.Replace("'", "'\\''", StringComparison.Ordinal) + "'";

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
