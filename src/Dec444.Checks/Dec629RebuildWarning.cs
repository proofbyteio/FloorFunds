// DEC-450 / DEC-629 / DEC-630: docs + mutant for rebuild WARNING text.
using System.Text.RegularExpressions;

namespace Dec444.Checks;

public static class Dec629RebuildWarning
{
    public const string WarnExact = "WARNING: this permanently deletes the database and all its data.";

    public static int RunDocs()
    {
        var pass = 0;
        var fail = 0;
        void Ok(string name, bool cond, string? detail = null)
        {
            if (cond) { pass++; Console.WriteLine($"PASS {name}"); }
            else { fail++; Console.WriteLine($"FAIL {name}{(detail is null ? "" : " :: " + detail)}"); }
        }

        var setup = File.ReadAllText(Path.Combine(RepoRoot(), "db", "setup.sh"));
        Ok("dec629-warning-exact-in-setup", setup.Contains(WarnExact, StringComparison.Ordinal));
        Ok("dec629-rebuild-msg-wraps-cmd",
            Regex.IsMatch(setup,
                @"dec608_rebuild_msg\(\)\s*\{[^}]*WARNING: this permanently deletes the database and all its data\.",
                RegexOptions.Singleline));

        // Mutant: drop the WARNING from rebuild_msg only (K1 may still carry DEC-661 WARNING).
        var mutant = Regex.Replace(setup,
            @"dec608_rebuild_msg\(\)\s*\{[\s\S]*?\n\}",
            "dec608_rebuild_msg() {\n  printf 'Rebuild: %s' \"$(dec608_rebuild_cmd)\"\n}");
        static bool RebuildMsgHasWarning(string text) =>
            Regex.IsMatch(text,
                @"dec608_rebuild_msg\(\)\s*\{[^}]*WARNING: this permanently deletes the database and all its data\.",
                RegexOptions.Singleline);
        Ok("dec629-mutant-applied", mutant != setup && !RebuildMsgHasWarning(mutant));
        Ok("dec629-mutant-caught", !RebuildMsgHasWarning(mutant));

        Console.WriteLine($"dec629-docs: pass={pass} fail={fail}");
        return fail == 0 ? 0 : 1;
    }

    static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "db", "setup.sh")))
                return dir.FullName;
            dir = dir.Parent;
        }
        return Directory.GetCurrentDirectory();
    }
}
