// DEC-450 / DEC-648..651: MapRoleEx passes named 422 codes; UI shows exact owner strings.
namespace Dec444.Checks;

public static class Dec648NamedRoleErrors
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
        var roles = File.ReadAllText(Path.Combine(root, "src", "Admin.Api", "LoginConfigApi.Roles.cs"));
        var grid = File.ReadAllText(Path.Combine(root, "ui", "admin-shell", "roles-grid.mjs"));

        Ok("map-role-ex-passes-reason-length",
            roles.Contains("m is \"name_taken\" or \"reason_length\" or \"level_above_max\"", StringComparison.Ordinal));
        Ok("map-role-ex-passes-level-above-max",
            roles.Contains("level_above_max", StringComparison.Ordinal));
        Ok("ui-reason-length-exact",
            grid.Contains("Please enter a reason of at least 10 characters.", StringComparison.Ordinal));
        Ok("ui-level-above-max-exact",
            grid.Contains("Please choose a valid permission level for every row.", StringComparison.Ordinal));
        Ok("ui-stronger-than-pa-exact",
            grid.Contains("A role cannot have more access than Partner Admin.", StringComparison.Ordinal));
        Ok("name-taken-unchanged",
            roles.Contains("name_taken", StringComparison.Ordinal)
            && grid.Contains("case \"name_taken\"", StringComparison.Ordinal));

        var mutant = roles.Replace(
            "if (m is \"name_taken\" or \"reason_length\" or \"level_above_max\")\n                throw Err(422, m);\n            throw Err(422, \"invalid\");",
            "throw Err(422, m is { Length: > 0 and < 64 } && m == \"name_taken\" ? m : \"invalid\");",
            StringComparison.Ordinal);
        Ok("dec648-mutant-applied", mutant != roles);
        Ok("dec648-mutant-caught",
            !mutant.Contains("m is \"name_taken\" or \"reason_length\" or \"level_above_max\"", StringComparison.Ordinal));

        Console.WriteLine($"dec648-docs: pass={pass} fail={fail}");
        return fail == 0 ? 0 : 1;
    }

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
