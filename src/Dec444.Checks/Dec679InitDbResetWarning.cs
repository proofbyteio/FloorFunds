// DEC-450 / DEC-679: init-db.sh --reset refusal carries the DEC-630 WARNING byte for byte.
namespace Dec444.Checks;

public static class Dec679InitDbResetWarning
{
    public const string WarnExact = "WARNING: this permanently deletes the database and all its data.";

    public const string LineExact =
        "Refused: database $DB_NAME already exists. Re-run with --reset to drop and recreate it "
        + "(kit-marked only via setup.sh --force --drop). "
        + "WARNING: this permanently deletes the database and all its data.";

    public static int RunDocs()
    {
        var pass = 0;
        var fail = 0;
        void Ok(string name, bool cond, string? detail = null)
        {
            if (cond) { pass++; Console.WriteLine($"PASS {name}"); }
            else { fail++; Console.WriteLine($"FAIL {name}{(detail is null ? "" : " :: " + detail)}"); }
        }

        var path = Path.Combine(RepoRoot(), "scripts", "local", "init-db.sh");
        var text = ApiSource.ReadLf(path);
        Ok("dec679-warning-exact", text.Contains(WarnExact, StringComparison.Ordinal));
        Ok("dec679-line-has-reset-and-warning",
            text.Contains("Re-run with --reset to drop and recreate it", StringComparison.Ordinal)
            && text.Contains(WarnExact, StringComparison.Ordinal));
        Ok("dec679-full-echo-line", text.Contains(LineExact, StringComparison.Ordinal));

        var mutant = text.Replace(
            ". WARNING: this permanently deletes the database and all its data.\"",
            ".\"",
            StringComparison.Ordinal);
        Ok("dec679-mutant-applied", mutant != text && !mutant.Contains(LineExact, StringComparison.Ordinal));
        Ok("dec679-mutant-caught", !mutant.Contains(LineExact, StringComparison.Ordinal));

        Console.WriteLine($"dec679-docs: pass={pass} fail={fail}");
        return fail == 0 ? 0 : 1;
    }

    static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "scripts", "local", "init-db.sh")))
                return dir.FullName;
            dir = dir.Parent;
        }
        return Directory.GetCurrentDirectory();
    }
}
