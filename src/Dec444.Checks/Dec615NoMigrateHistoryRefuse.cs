// DEC-615: DEC-608 history refusal must run even with --no-migrate (before any change).
// Live: older-history DB + --force --no-migrate → nonzero. Mutant that gates the check on
// MIGRATE=1 makes that path look like success → this check fails.
using System.Diagnostics;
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

        // Product must not gate the DEC-608 history block on MIGRATE=1 only.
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

        var pw = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(12)).ToLowerInvariant();
        var db = "ff_kit_d615_old";

        // Fresh tip install, then delete tip ids to simulate older history.
        var first = await RunSetup(root, db, host, port, pw, force: true, noMigrate: false, dropFirst: true);
        Ok("d615-fresh-rc0", first.Rc == 0, $"rc={first.Rc} tail={Tail(first.Log, 200)}");
        await DeleteNewestIdsAsync(db, port, 3);

        var refused = await RunSetup(root, db, host, port, pw, force: true, noMigrate: true, dropFirst: false);
        Ok("d615-force-no-migrate-older-nonzero",
            refused.Rc != 0,
            $"rc={refused.Rc} (want non-zero)");
        Ok("d615-force-no-migrate-mentions-dec608",
            refused.Log.Contains("DEC-608", StringComparison.Ordinal)
            && refused.Log.Contains("older", StringComparison.OrdinalIgnoreCase),
            Tail(refused.Log, 400));
        Ok("d615-force-no-migrate-nothing-changed-message",
            refused.Log.Contains("Nothing was changed", StringComparison.Ordinal),
            Tail(refused.Log, 200));

        // Mutant: restore MIGRATE=1 gate → --force --no-migrate on older must look like success.
        var orig = await File.ReadAllTextAsync(setupPath);
        try
        {
            const string needle = "if [[ \"$DROP\" -eq 0 ]]; then";
            const string mutantGate = "if [[ \"$MIGRATE\" -eq 1 && \"$DROP\" -eq 0 ]]; then";
            Ok("d615-mutant-gate-present", orig.Contains(needle, StringComparison.Ordinal));
            var mutant = orig.Replace(needle, mutantGate, StringComparison.Ordinal);
            Ok("d615-mutant-applied", mutant != orig && mutant.Contains(mutantGate, StringComparison.Ordinal));
            await File.WriteAllTextAsync(setupPath, mutant);

            var dbMut = "ff_kit_d615_mut";
            var m1 = await RunSetup(root, dbMut, host, port, pw, force: true, noMigrate: false, dropFirst: true);
            Ok("d615-mutant-fresh-rc0", m1.Rc == 0, $"rc={m1.Rc}");
            await DeleteNewestIdsAsync(dbMut, port, 3);
            var m2 = await RunSetup(root, dbMut, host, port, pw, force: true, noMigrate: true, dropFirst: false);
            // Mutant escapes refuse (rc 0). A product with this mutant fails the
            // d615-force-no-migrate-older-nonzero assertion above — that is the catch.
            Ok("d615-mutant-escapes-no-migrate-refuse",
                m2.Rc == 0,
                $"rc={m2.Rc} (mutant must skip DEC-608 under --no-migrate; product path would FAIL)");
        }
        finally
        {
            await File.WriteAllTextAsync(setupPath, orig);
        }

        // After restore, refuse still works.
        var again = await RunSetup(root, db, host, port, pw, force: true, noMigrate: true, dropFirst: false);
        Ok("d615-restored-still-refuses",
            again.Rc != 0 && again.Log.Contains("DEC-608", StringComparison.Ordinal),
            $"rc={again.Rc}");

        Console.WriteLine($"dec615: pass={pass} fail={fail}");
        return fail == 0 ? 0 : 1;
    }

    static async Task DeleteNewestIdsAsync(string db, string port, int n)
    {
        var sql = $"""
            DELETE FROM public."__EFMigrationsHistory"
             WHERE "MigrationId" IN (
               SELECT "MigrationId" FROM public."__EFMigrationsHistory"
               ORDER BY "MigrationId" DESC LIMIT {n});
            """;
        var psi = new ProcessStartInfo("sudo",
            ["-u", "postgres", "psql", "-p", port, "-d", db, "-v", "ON_ERROR_STOP=1", "-c", sql])
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        using var proc = Process.Start(psi)!;
        await proc.WaitForExitAsync();
        if (proc.ExitCode != 0)
            throw new InvalidOperationException("failed to delete history rows for DEC-615 older sim");
    }

    static async Task<(int Rc, string Log)> RunSetup(
        string root, string db, string host, string port, string pw,
        bool force, bool noMigrate, bool dropFirst)
    {
        if (dropFirst)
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
        if (force) psi.ArgumentList.Add("--force");
        if (noMigrate) psi.ArgumentList.Add("--no-migrate");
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
