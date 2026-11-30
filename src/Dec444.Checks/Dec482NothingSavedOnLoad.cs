// DEC-482: CA/LA permission page — "Nothing was saved" only after a failed save, never on load.
using System.Text.RegularExpressions;

namespace Dec444.Checks;

public static class Dec482NothingSavedOnLoad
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
        var page = ApiSource.ReadLf(Path.Combine(root, "ui", "orgs", "js", "llc-page.mjs"));
        var copy = ApiSource.ReadLf(Path.Combine(root, "ui", "orgs", "js", "error-copy.mjs"));

        Ok("load-forbidden-copy-no-nothing-saved",
            copy.Contains("load_forbidden:", StringComparison.Ordinal)
            && Regex.IsMatch(copy, @"load_forbidden:\s*\{[\s\S]*?text:\s*""Ask a Super Admin")
            && !Regex.IsMatch(copy, @"load_forbidden:\s*\{[\s\S]*?Nothing was saved"));
        Ok("save-forbidden-still-has-nothing-saved",
            Regex.IsMatch(copy, @"forbidden:\s*\{[^}]*Nothing was saved"));
        Ok("showReadError-uses-load-copy",
            page.Contains("load_forbidden", StringComparison.Ordinal)
            && page.Contains("DEC-482", StringComparison.Ordinal)
            && Regex.IsMatch(page, @"showReadError[\s\S]*?load_forbidden"));

        Console.WriteLine($"dec482-docs: pass={pass} fail={fail}");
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
