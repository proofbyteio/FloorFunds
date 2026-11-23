// DEC-481: Release check load failure uses theme banner--error + Retry (re-runs load).
using System.Text.RegularExpressions;

namespace Dec444.Checks;

public static class Dec481ReleaseCheckRetry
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

        var ui = File.ReadAllText(Path.Combine(RepoRoot(), "ui", "admin-shell", "roles-grid.mjs"));
        var theme = File.ReadAllText(Path.Combine(RepoRoot(), "ui", "admin-shell", "theme.css"));

        Ok("uses-existing-banner-error",
            ui.Contains("banner banner--error", StringComparison.Ordinal)
            && theme.Contains(".banner--error", StringComparison.Ordinal));
        Ok("role-alert",
            Regex.IsMatch(ui, @"showReleaseCheck[\s\S]*?role:\s*""alert"""));
        Ok("retry-button-reloads",
            ui.Contains("text: \"Retry\"", StringComparison.Ordinal)
            && Regex.IsMatch(ui, @"onClick:\s*\(\)\s*=>\s*\{\s*void load\(\);"));
        Ok("loading-state-on-retry",
            Regex.IsMatch(ui, @"const load = async \(\) => \{[\s\S]*?Loading…"));
        Ok("no-plain-error-banner-only",
            !Regex.IsMatch(ui, @"showReleaseCheck[\s\S]*?className:\s*""error-banner""[\s\S]*?Could not load findings"));

        Console.WriteLine($"dec481-docs: pass={pass} fail={fail}");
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
