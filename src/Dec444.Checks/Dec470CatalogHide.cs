// DEC-470: hide Catalog Edit/Delete in the roles grid until Catalog writes ship.
using System.Text.RegularExpressions;

namespace Dec444.Checks;

public static class Dec470CatalogHide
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

        Ok("hides-catalog-edit-delete",
            ui.Contains("catalogHideWrite", StringComparison.Ordinal)
            && ui.Contains("Not available yet (PROVISIONAL)", StringComparison.Ordinal)
            && Regex.IsMatch(ui, @"catalogHideWrite && col >= 2"));
        Ok("catalog-view-stays",
            !Regex.IsMatch(ui, @"catalogHideWrite && col >= 1")
            && ui.Contains("Catalog View only", StringComparison.Ordinal));
        Ok("save-preserves-catalog-2-or-3",
            Regex.IsMatch(ui, @"screen_key === ""catalog"" && Number\(s\.level\) >= 2")
            && Regex.IsMatch(ui, @"levels\.catalog = s\.level"));
        Ok("ui-only-no-migration",
            !File.Exists(Path.Combine(RepoRoot(), "src", "Auth.Data", "Migrations", "Dec470CatalogHide.sql")));

        Console.WriteLine($"dec470-docs: pass={pass} fail={fail}");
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
