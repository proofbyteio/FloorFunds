// DEC-566 / DEC-604: DEC-517 SKIP warnings must make setup.sh fail (not merely be "expected").
using System.Text.RegularExpressions;

namespace Dec444.Checks;

public static class Dec517SkipWarnings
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
        var dec517 = File.ReadAllText(Path.Combine(root, "src", "Auth.Data", "Migrations", "Dec517SignoutConstraints.sql"));
        var mig = File.ReadAllText(Path.Combine(root, "db", "migrations.sql"));
        var setup = File.ReadAllText(Path.Combine(root, "db", "setup.sh"));

        Ok("dec517-header-no-stop-md",
            !dec517.Contains("outputs/dec517/STOP.md", StringComparison.Ordinal));
        Ok("dec517-skip-warnings-still-in-migrations",
            mig.Contains("RAISE WARNING 'DEC-517 SKIP", StringComparison.Ordinal));
        // DEC-604: setup must refuse when migrate output contains the SKIP warning.
        Ok("setup-sh-fails-on-dec517-skip",
            setup.Contains("DEC-604", StringComparison.Ordinal)
            && setup.Contains("DEC-517 SKIP", StringComparison.Ordinal)
            && Regex.IsMatch(setup, @"grep\s+-F\s+-q\s+'DEC-517 SKIP'")
            && setup.Contains("refusing setup", StringComparison.Ordinal)
            && Regex.IsMatch(setup, @"MIGRATE_RC=4"),
            "setup.sh must exit non-zero when migrate log contains DEC-517 SKIP");

        Console.WriteLine($"dec517-skip-docs: pass={pass} fail={fail}");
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
