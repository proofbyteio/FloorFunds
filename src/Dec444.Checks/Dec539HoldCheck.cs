// DEC-539 / DEC-540 / DEC-543: screen_level_for_wire hold-check for everyone (no SA shortcut).
using System.Text.RegularExpressions;

namespace Dec444.Checks;

public static class Dec539HoldCheck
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
        var sql461 = ApiSource.ReadLf(Path.Combine(root, "src", "Auth.Data", "Migrations", "Dec461ScreenLevelForWire.sql"));
        var resolver = ApiSource.ReadLf(Path.Combine(root, "src", "Admin.Api", "AssignmentResolver.cs"));
        var mig = ApiSource.ReadLf(Path.Combine(root, "db", "migrations.sql"));
        var setup = ApiSource.ReadLf(Path.Combine(root, "db", "setup.sh"));

        Ok("dec461-untouched-keeps-global-shortcut",
            sql461.Contains("actor_is_global()", StringComparison.Ordinal)
            && sql461.Contains("IF NOT auth.actor_is_global() AND NOT EXISTS", StringComparison.Ordinal));
        Ok("dec517-wire-no-global-shortcut",
            Regex.IsMatch(sql517,
                @"CREATE OR REPLACE FUNCTION auth\.screen_level_for_wire[\s\S]*?DEC-539[\s\S]*?IF NOT EXISTS \(\s*SELECT 1 FROM auth\.admin_assignment",
                RegexOptions.IgnoreCase)
            && !Regex.IsMatch(sql517,
                @"screen_level_for_wire[\s\S]*?IF NOT auth\.actor_is_global\(\)"));
        Ok("dec517-wire-security-definer-search-path",
            Regex.IsMatch(sql517,
                @"screen_level_for_wire[\s\S]*?SECURITY DEFINER[\s\S]*?SET search_path = pg_catalog, auth"));
        Ok("resolver-notes-hold-check",
            resolver.Contains("DEC-539", StringComparison.Ordinal)
            && resolver.Contains("hold-check", StringComparison.Ordinal)
            && resolver.Contains("no SA any-role shortcut", StringComparison.Ordinal));
        Ok("migrations-sql-has-dec539-body",
            mig.Contains("DEC-539: hold-check applies to every actor", StringComparison.Ordinal));
        Ok("reclaim-includes-screen-level-for-wire",
            setup.Contains("'auth.screen_level_for_wire(text, text)'", StringComparison.Ordinal));

        Console.WriteLine($"dec539-docs: pass={pass} fail={fail}");
        return fail == 0 ? 0 : 1;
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
