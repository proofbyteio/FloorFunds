// DEC-555: admin_api must not EXECUTE auth.role_level / auth.role_stronger_than.
// Docs: Dec517 REVOKE block + caller inventory. Live: has_function_privilege + SET ROLE.
using System.Text.RegularExpressions;
using Npgsql;

namespace Dec444.Checks;

public static class Dec555RevokeRoleLevel
{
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
        var sql517 = ApiSource.ReadLf(Path.Combine(root, "src", "Auth.Data", "Migrations", "Dec517SignoutConstraints.sql"));
        var sql449 = ApiSource.ReadLf(Path.Combine(root, "src", "Auth.Data", "Migrations", "Dec449RolePermission.sql"));
        var mig = ApiSource.ReadLf(Path.Combine(root, "db", "migrations.sql"));
        var definer = ApiSource.ReadLf(Path.Combine(root, "db", "kit", "definer-owner.sql"));

        Ok("dec517-has-revoke-role-level",
            Regex.IsMatch(sql517, @"REVOKE ALL ON FUNCTION auth\.role_level\(text, text\) FROM %I")
            && Regex.IsMatch(sql517, @"REVOKE ALL ON FUNCTION auth\.role_stronger_than\(text, text\) FROM %I")
            && sql517.Contains("to_regprocedure('auth.role_level(text, text)')", StringComparison.Ordinal)
            && sql517.Contains("to_regprocedure('auth.role_stronger_than(text, text)')", StringComparison.Ordinal));
        Ok("dec517-revoke-guarded-by-role-existence",
            Regex.IsMatch(sql517, @"DEC-555[\s\S]*?IF EXISTS \(SELECT 1 FROM pg_roles WHERE rolname = a\)"));
        Ok("dec449-block-untouched-still-grants",
            sql449.Contains("auth.role_level(text, text), auth.role_stronger_than(text, text)", StringComparison.Ordinal));
        Ok("migrations-sql-has-dec555-revoke",
            mig.Contains("20261124100000_Dec517SignoutConstraints", StringComparison.Ordinal)
            && mig.Contains("DEC-555", StringComparison.Ordinal)
            && Regex.IsMatch(mig, @"REVOKE ALL ON FUNCTION auth\.role_level\(text, text\) FROM %I"));
        Ok("definer-owner-still-revokes",
            definer.Contains("REVOKE ALL ON FUNCTION auth.role_level(text, text) FROM %I", StringComparison.Ordinal)
            && definer.Contains("REVOKE ALL ON FUNCTION auth.role_stronger_than(text, text) FROM %I", StringComparison.Ordinal));
        // Product C# only (Admin.Api / Auth.Data / Login.*); Checks may quote SQL.
        Ok("no-csharp-direct-role-level-call",
            !Directory.EnumerateFiles(Path.Combine(root, "src"), "*.cs", SearchOption.AllDirectories)
                .Where(p =>
                {
                    var norm = p.Replace('\\', '/');
                    return (norm.Contains("/Admin.Api/", StringComparison.Ordinal)
                            || norm.Contains("/Auth.Data/", StringComparison.Ordinal)
                            || norm.Contains("/Login.", StringComparison.Ordinal))
                        && !norm.Contains("/obj/", StringComparison.Ordinal)
                        && !norm.Contains("/bin/", StringComparison.Ordinal)
                        && !norm.Contains(".Checks/", StringComparison.Ordinal)
                        && !norm.Contains("/Migrations/", StringComparison.Ordinal);
                })
                .Any(p =>
                {
                    var t = ApiSource.ReadLf(p);
                    // Direct SQL invocation from C# — not DROP FUNCTION in EF Down().
                    return Regex.IsMatch(t, @"auth\.role_level\s*\(", RegexOptions.IgnoreCase)
                        || Regex.IsMatch(t, @"auth\.role_stronger_than\s*\(", RegexOptions.IgnoreCase);
                }));

        Console.WriteLine($"dec555-docs: pass={pass} fail={fail}");
        return fail == 0 ? 0 : 1;
    }

    public static async Task<int> RunSqlAsync()
    {
        var docs = RunDocs();
        var ownerCs = Environment.GetEnvironmentVariable("CONNECTION_STRING") ?? "";
        var db = Environment.GetEnvironmentVariable("AUTH_CHECKS_DB") ?? "";
        if (ownerCs.Length == 0 || db.Length == 0)
        {
            Console.WriteLine("SKIP dec555-sql: set AUTH_CHECKS_DB and CONNECTION_STRING");
            return docs;
        }

        var pass = 0;
        var fail = 0;
        void Ok(string name, bool cond, string? detail = null)
        {
            if (cond) { pass++; Console.WriteLine($"PASS {name}"); }
            else { fail++; Console.WriteLine($"FAIL {name}{(detail is null ? "" : " :: " + detail)}"); }
        }

        var api = db + "_admin_api";
        await using var c = new NpgsqlConnection(ownerCs);
        await c.OpenAsync();

        await using (var cmd = new NpgsqlCommand(
            "SELECT has_function_privilege($1, 'auth.role_level(text, text)', 'EXECUTE'), " +
            "has_function_privilege($1, 'auth.role_stronger_than(text, text)', 'EXECUTE')", c))
        {
            cmd.Parameters.Add(new() { Value = api });
            await using var r = await cmd.ExecuteReaderAsync();
            await r.ReadAsync();
            Ok("has_function_privilege-role_level-false", r.GetBoolean(0) == false, r.GetBoolean(0).ToString());
            Ok("has_function_privilege-role_stronger-false", r.GetBoolean(1) == false, r.GetBoolean(1).ToString());
        }

        // Connect as admin_api (owner cannot SET ROLE onto it). Direct call → 42501.
        var adminCs = Environment.GetEnvironmentVariable("ADMIN_API_CONNECTION_STRING") ?? "";
        var denied = false;
        var sqlState = "";
        if (adminCs.Length == 0)
            Ok("admin_api-role_level-42501", false, "ADMIN_API_CONNECTION_STRING unset");
        else
        {
            try
            {
                await using var ac = new NpgsqlConnection(adminCs);
                await ac.OpenAsync();
                await using var call = new NpgsqlCommand("SELECT auth.role_level('super_admin','home')", ac);
                await call.ExecuteScalarAsync();
            }
            catch (PostgresException ex)
            {
                denied = ex.SqlState == "42501";
                sqlState = ex.SqlState;
            }
            Ok("admin_api-role_level-42501", denied, $"sqlstate={sqlState}");
        }

        // Definer callers remain SECURITY DEFINER (owner may inspect catalogs).
        await using (var own = new NpgsqlCommand(
            "SELECT count(*)::int FROM pg_proc p JOIN pg_namespace n ON n.oid = p.pronamespace " +
            "WHERE n.nspname='auth' AND p.prosecdef AND p.proname = ANY($1)", c))
        {
            own.Parameters.Add(new()
            {
                Value = new[] { "get_role_permissions", "save_role_levels", "screen_level_for_wire" },
            });
            var n = (int)(await own.ExecuteScalarAsync() ?? 0);
            Ok("definer-callers-are-security-definer", n >= 3, $"prosecdef_count={n}");
        }

        // EXECUTE still granted on those definer entry points to admin_api.
        await using (var g = new NpgsqlCommand(
            "SELECT has_function_privilege($1, 'auth.get_role_permissions(text)', 'EXECUTE'), " +
            "has_function_privilege($1, 'auth.save_role_levels(text, integer, jsonb, text)', 'EXECUTE'), " +
            "has_function_privilege($1, 'auth.screen_level_for_wire(text, text)', 'EXECUTE')", c))
        {
            g.Parameters.Add(new() { Value = api });
            await using var r = await g.ExecuteReaderAsync();
            await r.ReadAsync();
            Ok("admin_api-still-execute-definer-callers",
                r.GetBoolean(0) && r.GetBoolean(1) && r.GetBoolean(2),
                $"get={r.GetBoolean(0)} save={r.GetBoolean(1)} wire={r.GetBoolean(2)}");
        }

        Console.WriteLine($"dec555-sql: pass={pass} fail={fail}");
        return docs != 0 || fail != 0 ? 1 : 0;
    }

    static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "src", "Auth.Data")))
                return dir.FullName;
            dir = dir.Parent;
        }
        return Directory.GetCurrentDirectory();
    }
}
