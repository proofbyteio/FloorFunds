// DEC-472 / UX-4 / UX-5 / UX-17: roles-grid controls use shell theme classes.
using System.Text.RegularExpressions;

namespace Dec444.Checks;

public static class Dec472ThemeRestyle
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

        Ok("secondary-buttons-themed-classes",
            Regex.Matches(ui, @"className:\s*""button button--secondary btn-secondary""").Count >= 3
            && ui.Contains("text: \"New custom role\"", StringComparison.Ordinal)
            && ui.Contains("text: \"Rename\"", StringComparison.Ordinal)
            && ui.Contains("Deactivate", StringComparison.Ordinal)
            && ui.Contains("Activate", StringComparison.Ordinal));
        Ok("keeps-owner-button-labels",
            ui.Contains("New custom role", StringComparison.Ordinal)
            && !ui.Contains("+ New role", StringComparison.Ordinal)
            && !ui.Contains("Rename role", StringComparison.Ordinal));
        Ok("visible-reason-label-not-placeholder",
            ui.Contains("roles-grid-reason", StringComparison.Ordinal)
            && ui.Contains("text: \"Reason *\"", StringComparison.Ordinal)
            && !Regex.IsMatch(ui, @"roles-grid__reason[\s\S]{0,200}placeholder"));
        Ok("pill-tabs-css",
            css.Contains("DEC-472 / UX-5: Inter pill tabs", StringComparison.Ordinal)
            && Regex.IsMatch(css, @"\.roles-grid__tab\s*\{[\s\S]*?border-radius:\s*var\(--radius-button"));
        Ok("focus-visible-on-grid-controls",
            css.Contains(".roles-grid__tab:focus-visible", StringComparison.Ordinal)
            && css.Contains(".roles-grid__reason:focus-visible", StringComparison.Ordinal)
            && css.Contains(".roles-grid .button.button--secondary.btn-secondary:focus-visible", StringComparison.Ordinal));
        Ok("keeps-dec462-press-and-dec463-primary",
            css.Contains("DEC-462", StringComparison.Ordinal)
            && ui.Contains("btn-primary__press", StringComparison.Ordinal)
            && ui.Contains("Save changes", StringComparison.Ordinal));
        Ok("min-height-44",
            Regex.IsMatch(css, @"\.roles-grid\s*\{[\s\S]*?--control-height-button:\s*44px")
            && css.Contains("min-height: 44px", StringComparison.Ordinal));

        Console.WriteLine($"dec472-docs: pass={pass} fail={fail}");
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
