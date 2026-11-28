// DEC-615 / fix5.5 F3: DEC-608 history refusal runs even with --no-migrate (before any change).
// Mutants run against a /tmp copy of db/ only — never rewrite the real db/setup.sh.
// Covers older (ecd546e-like / db856a8-like), newer, and mixed; asserts DB state unchanged.
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace Dec444.Checks;

public static class Dec615NoMigrateHistoryRefuse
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

        Ok("setup-dec608-runs-when-drop-eq-0",
            setup.Contains("DEC-608 / F4 / DEC-615", StringComparison.Ordinal)
            || setup.Contains("DEC-615", StringComparison.Ordinal));
        Ok("setup-dec608-not-migrate-only-gate",
            Regex.IsMatch(setup, @"if\s*\[\[\s*""\$DROP""\s*-eq\s*0\s*\]\]")
            && !Regex.IsMatch(setup,
                @"if\s*\[\[\s*""\$MIGRATE""\s*-eq\s*1\s*&&\s*""\$DROP""\s*-eq\s*0\s*\]\]"));

        var port = Environment.GetEnvironmentVariable("FF_DB_PORT") ?? "";
        var host = Environment.GetEnvironmentVariable("FF_DB_HOST") ?? "127.0.0.1";
        if (!Regex.IsMatch(port, "^[0-9]+$") || port is "5432" or "5611" or "5651" or "8068" or "8069")
        {
            Console.Error.WriteLine("refuse: set FF_DB_PORT to a throwaway port (not 5432/5611/5651/8068/8069)");
            return 2;
        }

        var pw = Convert.ToHexString(RandomNumberGenerator.GetBytes(12)).ToLowerInvariant();

        // DEC-662: connection / setup failures must be FAIL lines, never an unhandled exception (rc 134).
        try
        {
            await CoverUnequalAsync(Ok, root, host, port, pw, "ff_kit_d615_e49", deleteNewest: 3, "older", "ecd546e-like");
            await CoverUnequalAsync(Ok, root, host, port, pw, "ff_kit_d615_e51", deleteNewest: 1, "older", "db856a8-like");
            await CoverNewerAsync(Ok, root, host, port, pw, "ff_kit_d615_new");
            await CoverMixedAsync(Ok, root, host, port, pw, "ff_kit_d615_mix");

            // Current tip history + --force --no-migrate → rc 0
            var dbCur = "ff_kit_d615_cur";
            var cur1 = await RunSetup(root, dbCur, host, port, pw, force: true, noMigrate: false, dropFirst: true);
            Ok("d615-current-fresh-rc0", cur1.Rc == 0, $"rc={cur1.Rc}");
            var cur2 = await RunSetup(root, dbCur, host, port, pw, force: true, noMigrate: true, dropFirst: false);
            Ok("d615-current-force-no-migrate-rc0",
                cur2.Rc == 0 && cur2.Log.Contains("equals tip", StringComparison.Ordinal),
                $"rc={cur2.Rc} tail={Tail(cur2.Log, 200)}");

            // --- Mutant on /tmp copy of db/ only (never touch real setup.sh) ---
            var tmpDb = await CopyDbFolderAsync(root);
            try
            {
                var tmpSetup = Path.Combine(tmpDb, "setup.sh");
                var origTmp = await File.ReadAllTextAsync(tmpSetup);
                const string needle = "if [[ \"$DROP\" -eq 0 ]]; then";
                const string mutantGate = "if [[ \"$MIGRATE\" -eq 1 && \"$DROP\" -eq 0 ]]; then";
                Ok("d615-mutant-gate-present-in-tmp", origTmp.Contains(needle, StringComparison.Ordinal));
                var mutant = origTmp.Replace(needle, mutantGate, StringComparison.Ordinal);
                Ok("d615-mutant-applied-in-tmp",
                    mutant != origTmp && mutant.Contains(mutantGate, StringComparison.Ordinal));
                await File.WriteAllTextAsync(tmpSetup, mutant);

                var dbMut = "ff_kit_d615_mut";
                var m1 = await RunSetupScript(tmpSetup, root, dbMut, host, port, pw, force: true, noMigrate: false, dropFirst: true);
                Ok("d615-mutant-fresh-rc0", m1.Rc == 0, $"rc={m1.Rc}");
                await DeleteNewestIdsAsync(dbMut, port, 3);
                var m2 = await RunSetupScript(tmpSetup, root, dbMut, host, port, pw, force: true, noMigrate: true, dropFirst: false);
                Ok("d615-mutant-escapes-no-migrate-refuse",
                    m2.Rc == 0,
                    $"rc={m2.Rc} (tmp mutant must skip DEC-608 under --no-migrate)");

                var real = await File.ReadAllTextAsync(setupPath);
                Ok("d615-real-setup-untouched",
                    real.Contains(needle, StringComparison.Ordinal)
                    && !real.Contains(mutantGate, StringComparison.Ordinal));
                var again = await RunSetup(root, "ff_kit_d615_e49", host, port, pw, force: true, noMigrate: true, dropFirst: false);
                Ok("d615-real-still-refuses-after-tmp-mutant",
                    again.Rc != 0 && again.Log.Contains("DEC-608", StringComparison.Ordinal),
                    $"rc={again.Rc}");
            }
            finally
            {
                try { Directory.Delete(tmpDb, recursive: true); } catch { /* best-effort */ }
            }

            // fix5.5 F4: rebuild-hint placeholder checks (Dec608RebuildHint.cs; /tmp mutant only).
            var (hPass, hFail) = await Dec608RebuildHint.RunCoreAsync();
            pass += hPass;
            fail += hFail;
        }
        catch (Exception ex)
        {
            fail++;
            Console.WriteLine(
                $"FAIL dec663-superuser-connection step={Dec653Superuser.LastStep} :: {ex.GetType().Name}: {ex.Message}");
        }

        // DEC-629/630: WARNING text on --force --drop rebuild hint (docs + mutant).
        if (Dec629RebuildWarning.RunDocs() != 0) fail++;
        // DEC-636: mixed-history refusal bracket wording.
        if (Dec636MixedHistoryBracket.RunDocs() != 0) fail++;
        // DEC-661: K1 EXISTS refusal also carries the WARNING (docs + mutant).
        if (Dec661K1Warning.RunDocs() != 0) fail++;
        // DEC-679: init-db.sh --reset WARNING (docs only; fail-only hook).
        if (Dec679InitDbResetWarning.RunDocs() != 0) fail++;
        // DEC-675 / DEC-676 live checks (fail-only; own pass counts; need env ports).
        if (await Dec675PasswordNoHang.RunAsync() != 0) fail++;
        if (await Dec676WrongClusterRefuse.RunAsync() != 0) fail++;

        Console.WriteLine($"dec615: pass={pass} fail={fail}");
        return fail == 0 ? 0 : 1;
    }

    static async Task CoverUnequalAsync(
        Action<string, bool, string?> Ok, string root, string host, string port, string pw,
        string db, int deleteNewest, string expectWord, string label)
    {
        var first = await RunSetup(root, db, host, port, pw, force: true, noMigrate: false, dropFirst: true);
        Ok($"d615-{label}-fresh-rc0", first.Rc == 0, $"rc={first.Rc}");
        await DeleteNewestIdsAsync(db, port, deleteNewest);
        var refusePw = Convert.ToHexString(RandomNumberGenerator.GetBytes(12)).ToLowerInvariant();
        var before = await FingerprintAsync(db, port);
        var refused = await RunSetup(root, db, host, port, refusePw, force: true, noMigrate: true, dropFirst: false);
        var after = await FingerprintAsync(db, port);
        Ok($"d615-{label}-force-no-migrate-nonzero",
            refused.Rc != 0, $"rc={refused.Rc}");
        Ok($"d615-{label}-mentions-{expectWord}",
            refused.Log.Contains("DEC-608", StringComparison.Ordinal)
            && refused.Log.Contains(expectWord, StringComparison.OrdinalIgnoreCase),
            Tail(refused.Log, 300));
        Ok($"d615-{label}-state-unchanged",
            before == after,
            before == after ? null : $"before={before} after={after}");
    }

    static async Task CoverNewerAsync(
        Action<string, bool, string?> Ok, string root, string host, string port, string pw, string db)
    {
        var first = await RunSetup(root, db, host, port, pw, force: true, noMigrate: false, dropFirst: true);
        Ok("d615-newer-fresh-rc0", first.Rc == 0, $"rc={first.Rc}");
        await ExecPsql(port, db, """
            INSERT INTO public."__EFMigrationsHistory" ("MigrationId","ProductVersion")
            VALUES ('20990101000000_FutureFake','9.0.0');
            """);
        var refusePw = Convert.ToHexString(RandomNumberGenerator.GetBytes(12)).ToLowerInvariant();
        var before = await FingerprintAsync(db, port);
        var refused = await RunSetup(root, db, host, port, refusePw, force: true, noMigrate: true, dropFirst: false);
        var after = await FingerprintAsync(db, port);
        Ok("d615-newer-force-no-migrate-nonzero", refused.Rc != 0, $"rc={refused.Rc}");
        Ok("d615-newer-message-downgrade",
            refused.Log.Contains("newer version", StringComparison.OrdinalIgnoreCase)
            && refused.Log.Contains("downgrade", StringComparison.OrdinalIgnoreCase)
            && !refused.Log.Contains("Upgrading in place", StringComparison.Ordinal)
            && !Regex.IsMatch(refused.Log, @"\bolder\b", RegexOptions.IgnoreCase),
            Tail(refused.Log, 300));
        Ok("d615-newer-state-unchanged", before == after,
            before == after ? null : $"before={before} after={after}");
    }

    static async Task CoverMixedAsync(
        Action<string, bool, string?> Ok, string root, string host, string port, string pw, string db)
    {
        var first = await RunSetup(root, db, host, port, pw, force: true, noMigrate: false, dropFirst: true);
        Ok("d615-mixed-fresh-rc0", first.Rc == 0, $"rc={first.Rc}");
        await DeleteNewestIdsAsync(db, port, 1);
        await ExecPsql(port, db, """
            INSERT INTO public."__EFMigrationsHistory" ("MigrationId","ProductVersion")
            VALUES ('20990101000000_FutureFake','9.0.0');
            """);
        var refusePw = Convert.ToHexString(RandomNumberGenerator.GetBytes(12)).ToLowerInvariant();
        var before = await FingerprintAsync(db, port);
        var refused = await RunSetup(root, db, host, port, refusePw, force: true, noMigrate: true, dropFirst: false);
        var after = await FingerprintAsync(db, port);
        Ok("d615-mixed-force-no-migrate-nonzero", refused.Rc != 0, $"rc={refused.Rc}");
        Ok("d615-mixed-mentions-mixed",
            refused.Log.Contains("mixed", StringComparison.OrdinalIgnoreCase)
            && refused.Log.Contains("DEC-608", StringComparison.Ordinal),
            Tail(refused.Log, 300));
        Ok("d615-mixed-state-unchanged", before == after,
            before == after ? null : $"before={before} after={after}");
    }

    static async Task<string> CopyDbFolderAsync(string root)
    {
        var src = Path.Combine(root, "db");
        var dest = Path.Combine(Path.GetTempPath(), $"ff-d615-db-{Guid.NewGuid():N}");
        CopyDir(src, dest);
        return dest;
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
        var (rc, _, stderr) = await Dec653Superuser.ExecSqlAsync(port, db, sql);
        if (rc != 0)
            throw new InvalidOperationException($"psql failed rc={rc}: {stderr}");
    }

    static async Task<string> FingerprintAsync(string db, string port)
    {
        var hist = await ScalarAsync(port, db,
            @"SELECT count(*)::text || ':' || coalesce(md5(string_agg(""MigrationId"", ',' ORDER BY 1)),'') FROM public.""__EFMigrationsHistory""");
        var schema = await ScalarAsync(port, db, """
            SELECT coalesce(md5(string_agg(obj, ',' ORDER BY 1)),'') FROM (
              SELECT n.nspname||'.'||c.relname||':'||c.relkind::text AS obj
              FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace
              WHERE n.nspname IN ('auth','catalog','public') AND c.relkind IN ('r','v','m','f','p')
            ) s
            """);
        var roles = await ScalarAsync(port, "postgres", $"""
            SELECT coalesce(md5(string_agg(x, ',' ORDER BY 1)),'') FROM (
              SELECT rolname||'|'||rolcanlogin::text||'|'||rolsuper::text||'|'||rolbypassrls::text
                     ||'|'||md5(coalesce(rolpassword,'')) AS x
              FROM pg_authid
              WHERE rolname = '{db}' OR rolname LIKE '{db}_%'
            ) s
            """);
        var grants = await ScalarAsync(port, db, """
            SELECT coalesce(md5(string_agg(g, ',' ORDER BY 1)),'') FROM (
              SELECT grantor||'|'||grantee||'|'||table_schema||'|'||table_name||'|'||privilege_type AS g
              FROM information_schema.role_table_grants
              WHERE table_schema IN ('auth','catalog','public')
            ) s
            """);
        // Row counts for a small fixed set (avoid query_to_xml over every table).
        var data = await ScalarAsync(port, db, """
            SELECT coalesce(md5(string_agg(t, ',' ORDER BY 1)),'') FROM (
              SELECT 'hist:'||(SELECT count(*)::text FROM public."__EFMigrationsHistory") AS t
              UNION ALL
              SELECT 'audit:'||CASE WHEN to_regclass('auth.audit_event') IS NULL THEN 'x'
                ELSE (SELECT count(*)::text FROM auth.audit_event) END
              UNION ALL
              SELECT 'partner:'||CASE WHEN to_regclass('auth.partner') IS NULL THEN 'x'
                ELSE (SELECT count(*)::text FROM auth.partner) END
              UNION ALL
              SELECT 'client:'||CASE WHEN to_regclass('auth.client') IS NULL THEN 'x'
                ELSE (SELECT count(*)::text FROM auth.client) END
            ) s
            """);
        return $"hist={hist};schema={schema};roles={roles};grants={grants};data={data}";
    }

    static async Task<string> ScalarAsync(string port, string db, string sql)
    {
        // Match pre-DEC-653 ScalarAsync: ignore psql rc (fingerprint probes may reference
        // relations that are absent; empty stdout is the prior contract).
        var (_, stdout, _) = await Dec653Superuser.ExecSqlAsync(port, db, sql, tuplesOnly: true);
        return stdout.Trim();
    }

    static Task<(int Rc, string Log)> RunSetup(
        string root, string db, string host, string port, string pw,
        bool force, bool noMigrate, bool dropFirst)
        => RunSetupScript(Path.Combine(root, "db", "setup.sh"), root, db, host, port, pw, force, noMigrate, dropFirst);

    static async Task<(int Rc, string Log)> RunSetupScript(
        string setupScript, string root, string db, string host, string port, string pw,
        bool force, bool noMigrate, bool dropFirst)
    {
        // DEC-676: refuse before any setup.sh work if the superuser step reached another cluster.
        var (same, sameDetail) = await Dec653Superuser.EnsureSameServerAsync(port);
        if (!same)
            return (1, sameDetail);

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
        psi.ArgumentList.Add(Dec653Superuser.Cmd(port));
        // Omit --admin-host so setup keeps the default local socket (empty argv is dropped
        // by some hosts and has hung a piped psql -f -).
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
            var (rc, _, stderr) = await Dec653Superuser.ExecSqlAsync(port, "postgres", sql);
            if (rc != 0)
                throw new InvalidOperationException(
                    $"DropKitAsync failed step={Dec653Superuser.LastStep} rc={rc} sql={sql} stderr={stderr}");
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
