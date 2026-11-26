// DEC-503 / L-1: role-grid refusals write auth.admin.level_denied.
namespace Dec444.Checks;

public static class Dec503RolesGridAudit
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

        var roles = File.ReadAllText(Path.Combine(RepoRoot(), "src", "Admin.Api", "LoginConfigApi.Roles.cs"));

        Ok("ensure-super-admin-writes-level-denied",
            roles.Contains("EnsureSuperAdmin", StringComparison.Ordinal)
            && roles.Contains("WriteLevelDeniedAsync(who, RolesScreen", StringComparison.Ordinal));
        Ok("list-roles-uses-ensure-super-admin",
            roles.Contains("ListRolesAsync", StringComparison.Ordinal)
            && roles.IndexOf("EnsureSuperAdmin", StringComparison.Ordinal)
                < roles.IndexOf("list_roles", StringComparison.Ordinal));
        Ok("put-permissions-parses-bad-levels-400",
            roles.Contains("ParseRoleLevels", StringComparison.Ordinal)
            && roles.Contains("bad_levels", StringComparison.Ordinal));
        Ok("map-role-ex-no-pg-integer-echo",
            roles.Contains("throw Err(400, \"bad_levels\")", StringComparison.Ordinal)
            && !roles.Contains("invalid input syntax", StringComparison.Ordinal));

        // DEC-648..651: named 422 codes + UI exact strings (no Program.cs change).
        if (Dec648NamedRoleErrors.RunDocs() != 0) fail++;

        Console.WriteLine($"dec503-docs: pass={pass} fail={fail}");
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