// DEC-450 / DEC-676: refuse when the superuser step reached a different cluster than
// FF_DB_HOST:port (SA K6 fake-sudo / K7 PGHOST diversion). Cluster B must gain 0 DBs / 0 roles.
// Method: compare pg_control_system().system_identifier (unique per initdb). Same port on
// two unix-only clusters (listen_addresses='') reproduces SA's same-port diversion.
namespace Dec444.Checks;

public static class Dec676WrongClusterRefuse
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

        var helper = await File.ReadAllTextAsync(
            Path.Combine(RepoRoot(), "src", "Dec444.Checks", "Dec653Superuser.cs"));
        Ok("dec676-source-has-ensure", helper.Contains("EnsureSameServerAsync", StringComparison.Ordinal));
        Ok("dec676-source-uses-system-identifier",
            helper.Contains("system_identifier", StringComparison.Ordinal));

        // Same port, two socket dirs (unix-only clusters).
        var port = Environment.GetEnvironmentVariable("FF_DEC676_PORT") ?? "";
        var sockA = Environment.GetEnvironmentVariable("FF_DEC676_SOCK_A") ?? "";
        var sockB = Environment.GetEnvironmentVariable("FF_DEC676_SOCK_B") ?? "";
        if (!IsPort(port) || string.IsNullOrWhiteSpace(sockA) || string.IsNullOrWhiteSpace(sockB))
        {
            Console.WriteLine("dec676: skip live (set FF_DEC676_PORT, FF_DEC676_SOCK_A, FF_DEC676_SOCK_B)");
            Console.WriteLine($"dec676: pass={pass} fail={fail}");
            return fail == 0 ? 0 : 1;
        }

        var beforeB = CountViaPsql(sockB, port);
        Ok("dec676-cluster-b-baseline-readable", beforeB.Dbs >= 0 && beforeB.Roles >= 0, beforeB.ToString());

        // --- K7: PGHOST → B, target FF_DB_HOST → A, same port ---
        Dec653Superuser.ResetCache();
        Environment.SetEnvironmentVariable("FF_SUPERUSER_CMD", null);
        Environment.SetEnvironmentVariable("PGHOST", sockB);
        Environment.SetEnvironmentVariable("PGUSER", "postgres");
        Environment.SetEnvironmentVariable("FF_DB_HOST", sockA);
        Environment.SetEnvironmentVariable("FF_DB_PORT", port);
        var (k7Ok, k7Detail) = await Dec653Superuser.EnsureSameServerAsync(port);
        Ok("dec676-k7-refuses", !k7Ok && k7Detail.Contains("server did not match", StringComparison.Ordinal),
            k7Detail);
        Ok("dec676-k7-names-step", k7Detail.Contains("step=libpq-env", StringComparison.Ordinal), k7Detail);
        var afterK7 = CountViaPsql(sockB, port);
        Ok("dec676-k7-cluster-b-unchanged",
            afterK7.Dbs == beforeB.Dbs && afterK7.Roles == beforeB.Roles,
            $"before={beforeB} after={afterK7}");

        // --- K6: FF_SUPERUSER_CMD → B, target → A ---
        Dec653Superuser.ResetCache();
        Environment.SetEnvironmentVariable("PGHOST", null);
        Environment.SetEnvironmentVariable("PGUSER", null);
        Environment.SetEnvironmentVariable("FF_SUPERUSER_CMD",
            $"psql -h {sockB} -p {port} -U postgres");
        Environment.SetEnvironmentVariable("FF_DB_HOST", sockA);
        Environment.SetEnvironmentVariable("FF_DB_PORT", port);
        var (k6Ok, k6Detail) = await Dec653Superuser.EnsureSameServerAsync(port);
        Ok("dec676-k6-refuses", !k6Ok && k6Detail.Contains("server did not match", StringComparison.Ordinal),
            k6Detail);
        Ok("dec676-k6-names-step", k6Detail.Contains("step=ff-superuser-cmd", StringComparison.Ordinal), k6Detail);
        var afterK6 = CountViaPsql(sockB, port);
        Ok("dec676-k6-cluster-b-unchanged",
            afterK6.Dbs == beforeB.Dbs && afterK6.Roles == beforeB.Roles,
            $"before={beforeB} after={afterK6}");

        // Also prove a full --dec604-style DropKit/setup is refused: ExecSqlAsync returns FAIL.
        Dec653Superuser.ResetCache();
        Environment.SetEnvironmentVariable("FF_SUPERUSER_CMD",
            $"psql -h {sockB} -p {port} -U postgres");
        Environment.SetEnvironmentVariable("FF_DB_HOST", sockA);
        var (execRc, _, execErr) = await Dec653Superuser.ExecSqlAsync(port, "postgres",
            "CREATE DATABASE ff_kit_d604_should_not_exist");
        Ok("dec676-k6-exec-refuses-create",
            execRc != 0 && execErr.Contains("server did not match", StringComparison.Ordinal),
            Trim(execErr));
        var afterExec = CountViaPsql(sockB, port);
        Ok("dec676-k6-exec-cluster-b-still-unchanged",
            afterExec.Dbs == beforeB.Dbs && afterExec.Roles == beforeB.Roles,
            $"before={beforeB} after={afterExec}");

        // --- Same-cluster control ---
        Dec653Superuser.ResetCache();
        Environment.SetEnvironmentVariable("FF_SUPERUSER_CMD", null);
        Environment.SetEnvironmentVariable("PGHOST", sockA);
        Environment.SetEnvironmentVariable("PGUSER", "postgres");
        Environment.SetEnvironmentVariable("FF_DB_HOST", sockA);
        Environment.SetEnvironmentVariable("FF_DB_PORT", port);
        var (okSame, sameDetail) = await Dec653Superuser.EnsureSameServerAsync(port);
        Ok("dec676-same-cluster-allows", okSame, sameDetail);

        Environment.SetEnvironmentVariable("FF_SUPERUSER_CMD", null);
        Environment.SetEnvironmentVariable("PGHOST", null);
        Environment.SetEnvironmentVariable("PGUSER", null);

        Console.WriteLine($"dec676: pass={pass} fail={fail}");
        return fail == 0 ? 0 : 1;
    }

    static (int Dbs, int Roles) CountViaPsql(string host, string port)
    {
        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo("bash",
            [
                "-c",
                $"psql -h {Q(host)} -p {port} -U postgres -w -d postgres -tA -c " +
                "\"SELECT (SELECT count(*) FROM pg_database WHERE datname LIKE 'ff_kit_d604%')," +
                "(SELECT count(*) FROM pg_roles WHERE rolname LIKE 'ff_kit_d604%')\" </dev/null"
            ])
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            using var proc = System.Diagnostics.Process.Start(psi)!;
            var stdout = proc.StandardOutput.ReadToEnd();
            proc.WaitForExit(8000);
            var parts = stdout.Trim().Split('|', StringSplitOptions.TrimEntries);
            if (parts.Length >= 2
                && int.TryParse(parts[0], out var d)
                && int.TryParse(parts[1], out var r))
                return (d, r);
            return (-1, -1);
        }
        catch
        {
            return (-1, -1);
        }
    }

    static string Trim(string s)
    {
        var one = s.Replace('\n', ' ').Trim();
        return one.Length > 160 ? one[..160] + "…" : one;
    }

    static string Q(string s) => "'" + s.Replace("'", "'\\''", StringComparison.Ordinal) + "'";
    static bool IsPort(string p) =>
        System.Text.RegularExpressions.Regex.IsMatch(p, "^[0-9]+$")
        && p is not ("5432" or "5611" or "8068" or "8069");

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
