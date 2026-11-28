// DEC-604: setup.sh must exit non-zero when migrate output contains "DEC-517 SKIP".
// Live proof on throwaway PG: clean setup rc 0; synthetic SKIP via --migrations → non-zero + rollback;
// mutant that removes the DEC-604 check commits the probe (test fails if product does).
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace Dec444.Checks;

public static class Dec604SetupFailOnSkip
{
    public static async Task<int> RunAsync()
    {
        // DEC-653 docs + mutant (no Program.cs change).
        if (Dec653Superuser.RunDocs() != 0) return 1;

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

        // DEC-662: connection / setup failures must be FAIL lines, never an unhandled exception (rc 134).
        try
        {
            // (2) Clean fresh setup → rc 0
            var clean = await RunSetup(root, dbClean, host, port, pw, drop: false);
            Ok("clean-setup-rc0", clean.Rc == 0, $"rc={clean.Rc} tail={Tail(clean.Log, 240)}");
            Ok("clean-setup-no-skip-warning",
                !clean.Log.Contains("DEC-517 SKIP", StringComparison.Ordinal),
                "unexpected SKIP on fresh install");

            // (1) Product SKIP path via synthetic --migrations (N3): tip SQL + probe + WARNING.
            // DEC-608 refuses Dec517 history-delete (subset), so harness uses --migrations instead.
            var first = await RunSetup(root, dbSkip, host, port, pw, drop: false);
            Ok("skip-path-first-install-rc0", first.Rc == 0, $"rc={first.Rc} tail={Tail(first.Log, 200)}");
            var synth = WriteSyntheticSkipMigrations(root);
            try
            {
                var second = await RunSetup(root, dbSkip, host, port, pw, drop: false, forceOnly: true, migrationsPath: synth);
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
                Ok("skip-path-reforce-probe-absent",
                    !await ProbePresentAsync(dbSkip, port),
                    "ff_dec604_probe must not remain after ROLLBACK");
                // Same DB again: SKIP must still fire (probe was rolled back).
                var third = await RunSetup(root, dbSkip, host, port, pw, drop: false, forceOnly: true, migrationsPath: synth);
                Ok("skip-path-second-reforce-nonzero",
                    third.Rc != 0
                    && third.Log.Contains("DEC-517 SKIP", StringComparison.Ordinal)
                    && third.Log.Contains("DEC-604", StringComparison.Ordinal),
                    $"rc={third.Rc} tail={Tail(third.Log, 300)}");
                Ok("skip-path-second-probe-absent", !await ProbePresentAsync(dbSkip, port));

                // Mutant: remove DEC-604 check from setup.sh → same synthetic SKIP must exit 0 + commit probe.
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
                    var m2 = await RunSetup(root, dbMut, host, port, pw, drop: false, forceOnly: true, migrationsPath: synth);
                    var skipSeen = m2.Log.Contains("DEC-517 SKIP", StringComparison.Ordinal);
                    Ok("mutant-skip-seen-on-reforce", skipSeen, Tail(m2.Log, 300));
                    Ok("mutant-dec604-killed",
                        skipSeen && m2.Rc == 0 && !m2.Log.Contains("DEC-604: refusing setup", StringComparison.Ordinal),
                        $"rc={m2.Rc} (mutant must let SKIP through with rc 0)");
                    Ok("mutant-probe-committed",
                        await ProbePresentAsync(dbMut, port),
                        "mutant must COMMIT the harness probe");
                }
                finally
                {
                    await File.WriteAllTextAsync(setupPath, orig);
                }
            }
            finally
            {
                try { File.Delete(synth); } catch { /* best-effort */ }
            }
        }
        catch (Exception ex)
        {
            fail++;
            Console.WriteLine(
                $"FAIL dec663-superuser-connection step={Dec653Superuser.LastStep} :: {ex.GetType().Name}: {ex.Message}");
        }

        Console.WriteLine($"dec604: pass={pass} fail={fail}");
        return fail == 0 ? 0 : 1;
    }

    static string WriteSyntheticSkipMigrations(string root)
    {
        var tip = File.ReadAllText(Path.Combine(root, "db", "migrations.sql"));
        var path = Path.Combine(Path.GetTempPath(), $"ff-dec604-skip-{Guid.NewGuid():N}.sql");
        // Tip SQL (idempotent on equal history) + probe + live DEC-517 SKIP WARNING.
        File.WriteAllText(path, tip + """

CREATE TABLE IF NOT EXISTS public.ff_dec604_probe (id int PRIMARY KEY);
INSERT INTO public.ff_dec604_probe(id) VALUES (1) ON CONFLICT DO NOTHING;
DO $w$ BEGIN RAISE WARNING 'DEC-517 SKIP harness probe'; END $w$;
""");
        return path;
    }

    static async Task<(int Rc, string Log)> RunSetup(
        string root, string db, string host, string port, string pw, bool drop, bool forceOnly = false,
        string? migrationsPath = null)
    {
        // DEC-676: refuse before any setup.sh work if the superuser step reached another cluster.
        var (same, sameDetail) = await Dec653Superuser.EnsureSameServerAsync(port);
        if (!same)
            return (1, sameDetail);

        if (!forceOnly)
            await DropKitAsync(db, port);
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
        if (drop) psi.ArgumentList.Add("--drop");
        if (migrationsPath is not null)
        {
            psi.ArgumentList.Add("--migrations");
            psi.ArgumentList.Add(migrationsPath);
        }
        psi.ArgumentList.Add("--superuser-cmd");
        psi.ArgumentList.Add(Dec653Superuser.Cmd(port));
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

    /// <summary>
    /// N4: DROP DATABASE cannot share a multi-statement -c with prior commands that open
    /// an implicit transaction. Separate statements; fail loudly if any step fails.
    /// DEC-653: uses FF_SUPERUSER_CMD / Dec653Superuser (no hardcoded postgres OS user).
    /// </summary>
    static async Task DropKitAsync(string db, string port)
    {
        async Task Exec(string sql)
        {
            var (rc, stdout, stderr) = await Dec653Superuser.ExecSqlAsync(port, "postgres", sql);
            if (rc != 0)
                throw new InvalidOperationException(
                    $"DropKitAsync failed step={Dec653Superuser.LastStep} rc={rc} sql={sql} stderr={stderr} stdout={stdout}");
        }

        await Exec(
            $"SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname = '{db}' AND pid <> pg_backend_pid();");
        await Exec($"DROP DATABASE IF EXISTS {db};");
        foreach (var role in new[]
                 {
                     $"{db}_test_seed", $"{db}_issuer", $"{db}_login", $"{db}_admin_api", db,
                     $"{db}_auth_definer", $"{db}_catalog_definer", $"{db}_auth_owner",
                 })
        {
            await Exec($"DROP ROLE IF EXISTS {role};");
        }
    }

    static async Task<bool> ProbePresentAsync(string db, string port)
    {
        var sql = "SELECT to_regclass('public.ff_dec604_probe') IS NOT NULL";
        var (rc, stdout, _) = await Dec653Superuser.ExecSqlAsync(port, db, sql, tuplesOnly: true);
        if (rc != 0) return false;
        return stdout.Trim() is "t" or "true";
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
