// Admin API grant resolution: a Partner Admin, Client Admin or Location Admin's level on every screen is loaded in ONE statement.
// It used to be one auth.screen_level_for_wire call, and one database round trip, per screen (eight), on every request.
// Measured through a counting proxy between the API and Postgres: 15-16 round trips per request for those roles, 8-9 after.
//
//   --grant-levels-docs   source gates + mutant (no database needed)
using System.Text.RegularExpressions;

namespace Dec444.Checks;

public static class GrantLevelsOneQuery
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
        string Read(string f) => File.ReadAllText(Path.Combine(root, "src", "Admin.Api", f)).Replace("\r\n", "\n", StringComparison.Ordinal);
        var resolver = Read("AssignmentResolver.cs");
        var levels = Read("ScreenLevels.cs");

        var start = resolver.IndexOf("static async Task<Dictionary<string, int>> LoadLevelsAsync(", StringComparison.Ordinal);
        var load = start >= 0 ? resolver[start..] : "";
        Ok("load-levels-found", load.Length > 0);

        const string oneStatement = "SELECT t.screen, auth.screen_level_for_wire($1, t.screen) FROM unnest($2::text[]) AS t(screen)";
        Ok("levels-come-from-one-statement-over-all-screens", load.Contains(oneStatement, StringComparison.Ordinal));
        Ok("the-screen-list-is-the-constant-array-not-request-data",
            load.Contains("cmd.Parameters.Add(new() { Value = ScreenLevels.All });", StringComparison.Ordinal));
        Ok("no-per-screen-round-trip-left",
            !resolver.Contains("ScreenLevelAsync", StringComparison.Ordinal)
            && !Regex.IsMatch(load, @"foreach\s*\(\s*var\s+screen\s+in\s+ScreenLevels\.All\s*\)"));
        Ok("one-command-and-one-read-in-load-levels", Count(load, "new NpgsqlCommand(") == 1 && Count(load, "ExecuteReaderAsync(") == 1 && !load.Contains("ExecuteScalarAsync", StringComparison.Ordinal));
        Ok("the-hold-check-function-is-still-the-source-of-every-level", resolver.Contains("auth.screen_level_for_wire", StringComparison.Ordinal));
        Ok("pa-ca-and-supervisor-still-load-levels", Count(resolver, "await LoadLevelsAsync(connection, transaction, roleWire, ct)") == 3);
        Ok("super-admin-still-skips-the-level-lookup",
            resolver.IndexOf("return new AdminGrant(BuiltInRole.SuperAdmin", StringComparison.Ordinal) is var sa and >= 0
            && resolver.IndexOf("LoadLevelsAsync(connection", StringComparison.Ordinal) is var first and >= 0 && sa < first);
        Ok("a-null-level-still-means-no-access", load.Contains("reader.IsDBNull(1) ? 0", StringComparison.Ordinal));
        Ok("all-thirteen-screens-are-asked-for",
            Regex.IsMatch(levels, @"All\s*=\s*\[\s*Home,\s*Partners,\s*MyPartner,\s*Clients,\s*MyClient,\s*Locations,\s*Catalog,\s*SignInConfig,\s*LocationOptions,\s*Users,\s*Fees,\s*DynamicPricing,\s*Terminals,?\s*\]"));

        // Mutant: back to one call per screen.
        var m = resolver.Replace(oneStatement, "SELECT auth.screen_level_for_wire($1, $2)", StringComparison.Ordinal);
        Ok("mutant-per-screen-applied", m != resolver);
        Ok("mutant-per-screen-caught", !m.Contains(oneStatement, StringComparison.Ordinal));

        Console.WriteLine($"grant-levels-docs: pass={pass} fail={fail}");
        return fail == 0 ? 0 : 1;
    }

    static int Count(string s, string needle) => (s.Length - s.Replace(needle, "", StringComparison.Ordinal).Length) / needle.Length;

    static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "src", "Admin.Api")))
                return dir.FullName;
            dir = dir.Parent;
        }
        return Directory.GetCurrentDirectory();
    }
}
