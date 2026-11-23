// DEC-469: View/Edit/Delete checkbox columns map to the same integer levels.
using System.Text.RegularExpressions;

namespace Dec444.Checks;

public static class Dec469CheckboxColumns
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
        var css = File.ReadAllText(Path.Combine(RepoRoot(), "ui", "admin-shell", "shell.css"));

        Ok("has-view-edit-delete-columns",
            ui.Contains("PERM_COLS", StringComparison.Ordinal)
            && ui.Contains("name: \"View\"", StringComparison.Ordinal)
            && ui.Contains("name: \"Edit\"", StringComparison.Ordinal)
            && ui.Contains("name: \"Delete\"", StringComparison.Ordinal));
        Ok("maps-ticks-to-integer-level",
            ui.Contains("nextLevelFromTick", StringComparison.Ordinal)
            && Regex.IsMatch(ui, @"turningOn\) return Math\.max\(cur, col\)"));
        Ok("save-payload-still-levels-object",
            Regex.IsMatch(ui, @"JSON\.stringify\(\{\s*version,\s*reason:\s*why,\s*levels\s*\}\)"));
        Ok("included-lower-boxes-disabled",
            ui.Contains("included = on && cur > col", StringComparison.Ordinal)
            && ui.Contains("cb.disabled = readOnly || included || saLocked", StringComparison.Ordinal));
        Ok("open-point-no-untick-view-while-higher",
            ui.Contains("unticking View while Edit/Delete is ticked is NOT implemented", StringComparison.Ordinal)
            || ui.Contains("No untick-View-while-Edit path", StringComparison.Ordinal));
        Ok("a11y-44px-hit-and-aria-label",
            css.Contains("roles-grid__cb-hit", StringComparison.Ordinal)
            && css.Contains("width: 44px", StringComparison.Ordinal)
            && ui.Contains("aria-label", StringComparison.Ordinal));
        Ok("no-select-level-control",
            !Regex.IsMatch(ui, @"h\(\"select\"[\s\S]*?level"));

        Console.WriteLine($"dec469-docs: pass={pass} fail={fail}");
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
