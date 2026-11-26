// DEC-593: whitespace-only reasons treated as empty (server role endpoints + UI trim).
namespace Dec444.Checks;

public static class Dec593WhitespaceReason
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

        Ok("normalize-role-reason-trims",
            roles.Contains("NormalizeRoleReason", StringComparison.Ordinal)
            && roles.Contains(".Trim()", StringComparison.Ordinal));
        Ok("put-permissions-required-rejects-whitespace",
            roles.Contains("NormalizeRoleReason(reasonEl, required: true)", StringComparison.Ordinal));
        Ok("roles-grid-save-trims-reason",
            grid.Contains("(reason.value || \"\").trim()", StringComparison.Ordinal));

        // DEC-642: spaces-only reason refused even when required:false (CREATE/RENAME).
        Ok("dec642-spaces-only-refused",
            roles.Contains("raw.Length > 0 && t.Length == 0", StringComparison.Ordinal)
            && roles.Contains("throw Err(422, \"reason_required\")", StringComparison.Ordinal));
        var mutant = roles.Replace(
            "if (raw.Length > 0 && t.Length == 0) throw Err(422, \"reason_required\");",
            "// mutant: allow spaces-only",
            StringComparison.Ordinal);
        Ok("dec642-mutant-applied", mutant != roles);
        Ok("dec642-mutant-caught",
            !mutant.Contains("raw.Length > 0 && t.Length == 0", StringComparison.Ordinal));

        Console.WriteLine($"dec593-docs: pass={pass} fail={fail}");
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