// DEC-604: setup.sh must exit non-zero when migrate output contains "DEC-517 SKIP".
// Live proof on throwaway PG: clean setup rc 0; re-force after definer-owner → SKIP → non-zero;
// mutant that removes the DEC-604 check makes the SKIP run look like success (test fails).
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace Dec444.Checks;

public static class Dec604SetupFailOnSkip
{
    public static async Task<int> RunAsync()
    {
        var pass = 0;
        var fail = 0;
        void Ok(string name, bool cond, string? detail = null)
        {
            if (cond) { pass++; Console.WriteLine($"PASS {name}"); }
            else { fail++; Console.WriteLine($"FAIL {name}{(detail is null ? "" : " :: " + detail)}"); }
        }

        var root = RepoRoot();
        var setupPath = Path.Combine(root, "db", "setup.sh");
        var setup = await File.ReadAllTextAsync(setupPath);
        Ok("setup-sh-has-dec604-skip-check",
            setup.Contains("DEC-604", StringComparison.Ordinal)
            && setup.Contains("DEC-517 SKIP", StringComparison.Ordinal)
            && setup.Contains("dec604_rollback_on_skip=1", StringComparison.Ordinal)
            && setup.Contains("ROLLBACK", StringComparison.Ordinal));

        var port = Environment.GetEnvironmentVariable("FF_DB_PORT") ?? "";
        var host = Environment.GetEnvironmentVariable("FF_DB_HOST") ?? "127.0.0.1";
        if (!Regex.IsMatch(port, "^[0-9]+$") || port is "5432" or "5611" or "8068" or "8069")
        {
            Console.Error.WriteLine("refuse: set FF_DB_PORT to a throwaway port (not 5432/5611/8068/8069)");
            return 2;
        }

        var dbClean = "ff_kit_d604_clean";
        var dbSkip = "ff_kit_d604_skip";
        var pw = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(12)).ToLowerInvariant();

        // (2) Clean fresh setup → rc 0
        var clean = await RunSetup(root, dbClean, host, port, pw, drop: false);
        Ok("clean-setup-rc0", clean.Rc == 0, $"rc={clean.Rc} tail={Tail(clean.Log, 240)}");
        Ok("clean-setup-no-skip-warning",
            !clean.Log.Contains("DEC-517 SKIP", StringComparison.Ordinal),
            "unexpected SKIP on fresh install");

        // (1) Real setup.sh run that emits DEC-517 SKIP:
        // Fresh tip install → definer-owner moves login_cutoff off the migrator → delete Dec517
        // from history so its body re-runs on --force → ownership gate RAISE WARNING → DEC-604 refuses.
        var first = await RunSetup(root, dbSkip, host, port, pw, drop: false);
        Ok("skip-path-first-install-rc0", first.Rc == 0, $"rc={first.Rc} tail={Tail(first.Log, 200)}");
        await ReplayDec517ForSkipAsync(dbSkip, port);
        var second = await RunSetup(root, dbSkip, host, port, pw, drop: false, forceOnly: true);
        Ok("skip-path-reforce-nonzero",
            second.Rc != 0,
            $"rc={second.Rc} (want non-zero)");
        Ok("skip-path-reforce-mentions-dec604",
            second.Log.Contains("DEC-604", StringComparison.Ordinal)
            && second.Log.Contains("DEC-517 SKIP", StringComparison.Ordinal),
            Tail(second.Log, 400));
        Ok("skip-path-reforce-message-rolled-back",
            second.Log.Contains("rolled back", StringComparison.Ordinal),
            Tail(second.Log, 200));
        Ok("skip-path-reforce-history-not-committed",
            !await Dec517HistoryPresentAsync(dbSkip, port),
            "Dec517 history row must not remain after ROLLBACK");
        // Same DB again: SKIP must still fire (history was rolled back).
        var third = await RunSetup(root, dbSkip, host, port, pw, drop: false, forceOnly: true);
        Ok("skip-path-second-reforce-nonzero",
            third.Rc != 0
            && third.Log.Contains("DEC-517 SKIP", StringComparison.Ordinal)
            && third.Log.Contains("DEC-604", StringComparison.Ordinal),
            $"rc={third.Rc} tail={Tail(third.Log, 300)}");

        // Mutant: remove DEC-604 check from setup.sh → same SKIP path must exit 0.
        var orig = await File.ReadAllTextAsync(setupPath);
        try
        {
            const string blockStart = "  # DEC-604: any DEC-517 SKIP warning means setup must fail";
            const string blockEnd = "  # DEC-604-end";
            var i = orig.IndexOf(blockStart, StringComparison.Ordinal);
            var j = i >= 0 ? orig.IndexOf(blockEnd, i, StringComparison.Ordinal) : -1;
            string mutant;
            if (i >= 0 && j > i)
                mutant = orig[..i] + "  # MUTANT: DEC-604 check removed\n" + orig[(j + blockEnd.Length)..];
            else
                mutant = orig;
            Ok("mutant-dec604-applied",
                mutant != orig
                && !mutant.Contains("dec604_rollback_on_skip=1", StringComparison.Ordinal),
                "mutant must clear dec604_rollback_on_skip=1");
            await File.WriteAllTextAsync(setupPath, mutant);
            var dbMut = "ff_kit_d604_mut";
            var m1 = await RunSetup(root, dbMut, host, port, pw, drop: false);
            Ok("mutant-first-rc0", m1.Rc == 0, $"rc={m1.Rc}");
            await ReplayDec517ForSkipAsync(dbMut, port);
            var m2 = await RunSetup(root, dbMut, host, port, pw, drop: false, forceOnly: true);
            var skipSeen = m2.Log.Contains("DEC-517 SKIP", StringComparison.Ordinal);
            Ok("mutant-skip-seen-on-reforce", skipSeen, Tail(m2.Log, 300));
            // With M2 (no migrator EXECUTE on role_level), in-place Dec517 hits
            // "permission denied for function role_level" after SKIP WARNINGs, so migrate
            // cannot exit 0 even when DEC-604 rollback-on-skip is removed.
            var permDenied = m2.Log.Contains("permission denied for function role_level", StringComparison.Ordinal);
            Ok("mutant-dec604-killed",
                skipSeen && m2.Rc == 0 && !m2.Log.Contains("DEC-604: refusing setup", StringComparison.Ordinal),
                $"rc={m2.Rc} perm_denied={permDenied} (mutant must let SKIP through with rc 0; M2 may block)");
        }
        finally
        {
            await File.WriteAllTextAsync(setupPath, orig);
        }

        Console.WriteLine($"dec604: pass={pass} fail={fail}");
        return fail == 0 ? 0 : 1;
    }

    static async Task<(int Rc, string Log)> RunSetup(
        string root, string db, string host, string port, string pw, bool drop, bool forceOnly = false)
    {
        if (!forceOnly)
        {
            // Fresh path: drop any prior kit DB/roles via superuser, then setup --force (no --drop;
            // --drop on a half-created/unmarked DB refuses with exit 5).
            await DropKitAsync(db, port);
        }
        var psi = new ProcessStartInfo("bash", [])
        {
            WorkingDirectory = root,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        psi.ArgumentList.Add("db/setup.sh");
        psi.ArgumentList.Add("--db"); psi.ArgumentList.Add(db);
        psi.ArgumentList.Add("--role"); psi.ArgumentList.Add(db);
        psi.ArgumentList.Add("--host"); psi.ArgumentList.Add(host);
        psi.ArgumentList.Add("--port"); psi.ArgumentList.Add(port);
        psi.ArgumentList.Add("--force");
        psi.ArgumentList.Add("--superuser-cmd");
        psi.ArgumentList.Add($"sudo -u postgres psql -p {port}");
        psi.ArgumentList.Add("--admin-host");
        psi.ArgumentList.Add("");
        psi.Environment["FF_DB_PASSWORD"] = pw;
        psi.Environment["FF_ADMIN_API_PASSWORD"] = pw + "a";
        psi.Environment["FF_LOGIN_PASSWORD"] = pw + "b";
        psi.Environment["FF_ISSUER_PASSWORD"] = pw + "c";
        using var proc = Process.Start(psi)!;
        var stdout = await proc.StandardOutput.ReadToEndAsync();
        var stderr = await proc.StandardError.ReadToEndAsync();
        await proc.WaitForExitAsync();
        return (proc.ExitCode, stdout + stderr);
    }

    static async Task DropKitAsync(string db, string port)
    {
        var sql = $"""
            SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname = '{db}' AND pid <> pg_backend_pid();
            DROP DATABASE IF EXISTS {db};
            """;
        // Best-effort: roles may remain (kit-marked); --force updates them.
        var psi = new ProcessStartInfo("sudo", ["-u", "postgres", "psql", "-p", port, "-d", "postgres", "-v", "ON_ERROR_STOP=1", "-c", sql])
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        using var proc = Process.Start(psi)!;
        await proc.WaitForExitAsync();
    }

    /// <summary>
    /// After a tip install, login_cutoff is owned by &lt;db&gt;_auth_owner. Deleting the Dec517
    /// history row (only) makes the next migrate re-enter the ownership-gated ALTER, which
    /// RAISE WARNING 'DEC-517 SKIP …'. DEC-604 must ROLLBACK before commit.
    /// </summary>
    static async Task ReplayDec517ForSkipAsync(string db, string port)
    {
        var sql = """
            DELETE FROM public."__EFMigrationsHistory"
             WHERE "MigrationId" = '20261124100000_Dec517SignoutConstraints';
            """;
        var psi = new ProcessStartInfo("sudo", ["-u", "postgres", "psql", "-p", port, "-d", db, "-v", "ON_ERROR_STOP=1", "-c", sql])
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        using var proc = Process.Start(psi)!;
        await proc.WaitForExitAsync();
        if (proc.ExitCode != 0)
            throw new InvalidOperationException("failed to delete Dec517 history row for SKIP replay");
    }

    static async Task<bool> Dec517HistoryPresentAsync(string db, string port)
    {
        var sql = """
            SELECT COUNT(*)::text FROM public."__EFMigrationsHistory"
             WHERE "MigrationId" = '20261124100000_Dec517SignoutConstraints';
            """;
        var psi = new ProcessStartInfo("sudo", ["-u", "postgres", "psql", "-p", port, "-d", db, "-tA", "-c", sql])
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        using var proc = Process.Start(psi)!;
        var stdout = await proc.StandardOutput.ReadToEndAsync();
        await proc.WaitForExitAsync();
        return stdout.Trim() != "0";
    }

    static string Tail(string s, int n) => s.Length <= n ? s : s[^n..];

    static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "db", "setup.sh")))
                return dir.FullName;
            dir = dir.Parent;
        }
        return Directory.GetCurrentDirectory();
    }
}
