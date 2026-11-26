// fix5.5 F4: rebuild hint must print a fixed --superuser-cmd placeholder, never the real value.
// Named checks + mutant on a /tmp copy of setup.sh only (never the real file).
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace Dec444.Checks;

public static class Dec608RebuildHint
{
    public const string Placeholder = "<your-superuser-command>";
    public const string Sentinel = "FF_F55_SENTINEL_NOT_A_SECRET_xyzzy";

    /// <summary>Returns fail count (0 = all named checks passed).</summary>
    public static async Task<(int Pass, int Fail)> RunCoreAsync()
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

        Ok("f4-hint-uses-placeholder",
            Regex.IsMatch(setup,
                @"dec608_rebuild_cmd\(\)\s*\{[^}]*'<your-superuser-command>'",
                RegexOptions.Singleline));
        Ok("f4-hint-does-not-echo-superuser-cmd-var",
            !HintEchoesSuperuserCmd(setup));

        // DEC-629 / DEC-630: rebuild suggestion must carry this WARNING exactly.
        const string WarnExact = "WARNING: this permanently deletes the database and all its data.";
        Ok("dec629-rebuild-msg-helper",
            setup.Contains("dec608_rebuild_msg()", StringComparison.Ordinal)
            && setup.Contains(WarnExact, StringComparison.Ordinal));
        Ok("dec629-refuse-paths-use-rebuild-msg",
            Regex.IsMatch(setup, @"\$\(dec608_rebuild_msg\)")
            && !Regex.IsMatch(setup,
                @"Nothing was changed\. Rebuild: \$\(dec608_rebuild_cmd\)"));

        var port = Environment.GetEnvironmentVariable("FF_DB_PORT") ?? "";
        var host = Environment.GetEnvironmentVariable("FF_DB_HOST") ?? "127.0.0.1";
        if (!Regex.IsMatch(port, "^[0-9]+$") || port is "5432" or "5611" or "5651" or "8068" or "8069")
        {
            Console.Error.WriteLine("refuse: set FF_DB_PORT to a throwaway port (not 5432/5611/5651/8068/8069)");
            return (pass, fail + 1);
        }

        var pw = Convert.ToHexString(RandomNumberGenerator.GetBytes(12)).ToLowerInvariant();
        var db = "ff_kit_f4hint";
        var first = await RunSetup(root, setupPath, db, host, port, pw,
            force: true, noMigrate: false, dropFirst: true,
            superuserCmd: $"sudo -u postgres psql -p {port}");
        Ok("f4-hint-fresh-rc0", first.Rc == 0, $"rc={first.Rc}");

        await DeleteNewestIdsAsync(db, port, 2);
        var refused = await RunSetup(root, setupPath, db, host, port, pw,
            force: true, noMigrate: true, dropFirst: false,
            superuserCmd: SentinelSuperuserCmd(port));
        Ok("f4-hint-refuse-nonzero", refused.Rc != 0, $"rc={refused.Rc}");
        Ok("f4-hint-has-placeholder-in-log",
            refused.Log.Contains(Placeholder, StringComparison.Ordinal),
            Tail(refused.Log, 400));
        Ok("f4-hint-sentinel-absent",
            !refused.Log.Contains(Sentinel, StringComparison.Ordinal),
            "sentinel leaked into setup stdout/stderr");
        Ok("dec629-warning-in-refuse-log",
            refused.Log.Contains(WarnExact, StringComparison.Ordinal),
            Tail(refused.Log, 400));

        // Mutant on /tmp copy only: restore echoing $SUPERUSER_CMD. Named product
        // checks must fail against that copy; live refuse must leak the sentinel.
        var tmpSetup = await CopySetupToTmpAsync(root);
        try
        {
            var text = await File.ReadAllTextAsync(tmpSetup);
            var mutated = MutateRestoreEcho(text);
            Ok("f4-mutant-applied-in-tmp",
                mutated != text && HintEchoesSuperuserCmd(mutated));
            await File.WriteAllTextAsync(tmpSetup, mutated);

            // The named source checks fail on the mutant (that is the catch).
            Ok("f4-mutant-fails-placeholder-check",
                !Regex.IsMatch(mutated,
                    @"dec608_rebuild_cmd\(\)\s*\{[^}]*'<your-superuser-command>'",
                    RegexOptions.Singleline));
            Ok("f4-mutant-fails-no-echo-check",
                HintEchoesSuperuserCmd(mutated));

            var dbMut = "ff_kit_f4mut";
            var m1 = await RunSetup(root, tmpSetup, dbMut, host, port, pw,
                force: true, noMigrate: false, dropFirst: true,
                superuserCmd: SentinelSuperuserCmd(port));
            Ok("f4-mutant-fresh-rc0", m1.Rc == 0, $"rc={m1.Rc}");
            await DeleteNewestIdsAsync(dbMut, port, 2);
            var m2 = await RunSetup(root, tmpSetup, dbMut, host, port, pw,
                force: true, noMigrate: true, dropFirst: false,
                superuserCmd: SentinelSuperuserCmd(port));
            Ok("f4-mutant-leaks-sentinel",
                m2.Rc != 0 && m2.Log.Contains(Sentinel, StringComparison.Ordinal),
                $"rc={m2.Rc}; mutant must print real --superuser-cmd so product check is meaningful");

            var real = await File.ReadAllTextAsync(setupPath);
            Ok("f4-real-setup-still-placeholder",
                Regex.IsMatch(real,
                    @"dec608_rebuild_cmd\(\)\s*\{[^}]*'<your-superuser-command>'",
                    RegexOptions.Singleline)
                && !HintEchoesSuperuserCmd(real));
        }
        finally
        {
            try
            {
                var dir = Path.GetDirectoryName(tmpSetup)!;
                Directory.Delete(dir, recursive: true);
            }
            catch { /* best-effort */ }
        }

        Console.WriteLine($"dec608-rebuild-hint: pass={pass} fail={fail}");
        return (pass, fail);
    }

    public static async Task<int> RunAsync()
    {
        var (_, fail) = await RunCoreAsync();
        return fail == 0 ? 0 : 1;
    }

    // Synthetic marker inside --superuser-cmd (never a real secret). Uses -v so psql stays valid.
    static string SentinelSuperuserCmd(string port)
        => $"sudo -u postgres psql -p {port} -v ff_f55_sentinel={Sentinel}";

    static bool HintEchoesSuperuserCmd(string setup)
    {
        var m = Regex.Match(setup, @"dec608_rebuild_cmd\(\)\s*\{([\s\S]*?)\n\}", RegexOptions.Multiline);
        if (!m.Success) return true; // missing function = fail closed
        return m.Groups[1].Value.Contains("$SUPERUSER_CMD", StringComparison.Ordinal);
    }

    static string MutateRestoreEcho(string setup)
    {
        // Restore the pre-F4 form that printf's the real --superuser-cmd value.
        var mutated = setup.Replace(
            "'<your-superuser-command>'",
            "'$SUPERUSER_CMD'",
            StringComparison.Ordinal);
        if (mutated == setup)
        {
            mutated = Regex.Replace(setup,
                @"(dec608_rebuild_cmd\(\)\s*\{[\s\S]*?printf 'db/setup\.sh --host %s --port %s --superuser-cmd %s --db %s --role %s --force --drop' \\\s*\n\s*""\$HOST"" ""\$PORT"" )\S+( ""\$DB"" ""\$ROLE"")",
                "$1\"'$SUPERUSER_CMD'\"$2");
        }
        return mutated;
    }

    static async Task<string> CopySetupToTmpAsync(string root)
    {
        var srcDb = Path.Combine(root, "db");
        var dest = Path.Combine(Path.GetTempPath(), $"ff-f4-db-{Guid.NewGuid():N}");
        CopyDir(srcDb, dest);
        return Path.Combine(dest, "setup.sh");
    }

    static void CopyDir(string src, string dest)
    {
        Directory.CreateDirectory(dest);
        foreach (var file in Directory.GetFiles(src))
            File.Copy(file, Path.Combine(dest, Path.GetFileName(file)), overwrite: true);
        foreach (var dir in Directory.GetDirectories(src))
            CopyDir(dir, Path.Combine(dest, Path.GetFileName(dir)));
    }

    static async Task DeleteNewestIdsAsync(string db, string port, int n)
    {
        await ExecPsql(port, db, $"""
            DELETE FROM public."__EFMigrationsHistory"
             WHERE "MigrationId" IN (
               SELECT "MigrationId" FROM public."__EFMigrationsHistory"
               ORDER BY "MigrationId" DESC LIMIT {n});
            """);
    }

    static async Task ExecPsql(string port, string db, string sql)
    {
        var psi = new ProcessStartInfo("sudo",
            ["-u", "postgres", "psql", "-p", port, "-d", db, "-v", "ON_ERROR_STOP=1", "-c", sql])
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        using var proc = Process.Start(psi)!;
        var stderr = await proc.StandardError.ReadToEndAsync();
        await proc.WaitForExitAsync();
        if (proc.ExitCode != 0)
            throw new InvalidOperationException($"psql failed rc={proc.ExitCode}: {stderr}");
    }

    static async Task<(int Rc, string Log)> RunSetup(
        string root, string setupScript, string db, string host, string port, string pw,
        bool force, bool noMigrate, bool dropFirst, string superuserCmd)
    {
        if (dropFirst)
            await DropKitAsync(db, port);
        var psi = new ProcessStartInfo("bash", [])
        {
            WorkingDirectory = root,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        psi.ArgumentList.Add(setupScript);
        psi.ArgumentList.Add("--db"); psi.ArgumentList.Add(db);
        psi.ArgumentList.Add("--role"); psi.ArgumentList.Add(db);
        psi.ArgumentList.Add("--host"); psi.ArgumentList.Add(host);
        psi.ArgumentList.Add("--port"); psi.ArgumentList.Add(port);
        if (force) psi.ArgumentList.Add("--force");
        if (noMigrate) psi.ArgumentList.Add("--no-migrate");
        psi.ArgumentList.Add("--superuser-cmd");
        psi.ArgumentList.Add(superuserCmd);
        psi.Environment["FF_DB_PASSWORD"] = pw;
        psi.Environment["FF_ADMIN_API_PASSWORD"] = pw + "a";
        psi.Environment["FF_LOGIN_PASSWORD"] = pw + "b";
        psi.Environment["FF_ISSUER_PASSWORD"] = pw + "c";
        using var proc = Process.Start(psi)!;
        proc.StandardInput.Close();
        var stdoutTask = proc.StandardOutput.ReadToEndAsync();
        var stderrTask = proc.StandardError.ReadToEndAsync();
        await proc.WaitForExitAsync();
        return (proc.ExitCode, await stdoutTask + await stderrTask);
    }

    static async Task DropKitAsync(string db, string port)
    {
        async Task Exec(string sql)
        {
            var psi = new ProcessStartInfo("sudo",
                ["-u", "postgres", "psql", "-p", port, "-d", "postgres", "-v", "ON_ERROR_STOP=1", "-c", sql])
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            using var proc = Process.Start(psi)!;
            var stderr = await proc.StandardError.ReadToEndAsync();
            await proc.WaitForExitAsync();
            if (proc.ExitCode != 0)
                throw new InvalidOperationException($"DropKitAsync failed rc={proc.ExitCode} sql={sql} stderr={stderr}");
        }
        await Exec(
            $"SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname = '{db}' AND pid <> pg_backend_pid();");
        await Exec($"DROP DATABASE IF EXISTS {db};");
        foreach (var role in new[]
                 {
                     $"{db}_test_seed", $"{db}_issuer", $"{db}_login", $"{db}_admin_api", db,
                     $"{db}_auth_definer", $"{db}_catalog_definer", $"{db}_auth_owner",
                 })
            await Exec($"DROP ROLE IF EXISTS {role};");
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
