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
        var mig = ApiSource.ReadLf(Path.Combine(root, "db", "migrations.sql"));
        var setup = ApiSource.ReadLf(Path.Combine(root, "db", "setup.sh"));

        // DEC-604 leaves the shipped Dec517 STOP.md citation in place; assert SKIP text + setup refuse.
        Ok("dec517-skip-warnings-still-in-migrations",
            mig.Contains("RAISE WARNING 'DEC-517 SKIP", StringComparison.Ordinal));
        Ok("setup-sh-fails-on-dec517-skip",
            setup.Contains("DEC-604", StringComparison.Ordinal)
            && setup.Contains("DEC-517 SKIP", StringComparison.Ordinal)
            && setup.Contains("dec604_rollback_on_skip=1", StringComparison.Ordinal)
            && setup.Contains("refusing setup", StringComparison.Ordinal)
            && setup.Contains("ROLLBACK", StringComparison.Ordinal),
            "setup.sh must roll back and refuse when migrate log contains DEC-517 SKIP");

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
