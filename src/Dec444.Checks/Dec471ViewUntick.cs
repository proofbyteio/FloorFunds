// DEC-471: unticking View also clears Edit and Delete → level 0.
using System.Text.RegularExpressions;

namespace Dec444.Checks;

public static class Dec471ViewUntick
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

        Ok("view-untick-returns-zero",
            Regex.IsMatch(ui, @"// DEC-471: View off[\s\S]*?if \(col === 1\) return 0"));
        Ok("view-not-included-disabled",
            ui.Contains("included = col === 2 && on && cur > col", StringComparison.Ordinal)
            && ui.Contains("View stays enabled when Edit/Delete are on", StringComparison.Ordinal));
        Ok("tick-edit-still-implies-view",
            Regex.IsMatch(ui, @"turningOn\) return Math\.max\(cur, col\)"));
        Ok("untick-delete-leaves-edit-oq7",
            ui.Contains("untick Delete (3) → Edit (2)", StringComparison.Ordinal)
            || Regex.IsMatch(ui, @"if \(cur === col\) return col - 1"));

        Console.WriteLine($"dec471-docs: pass={pass} fail={fail}");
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
