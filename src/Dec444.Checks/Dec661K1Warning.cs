// DEC-450 / DEC-661: K1 EXISTS refusal hint must carry the DEC-630 WARNING byte for byte.
namespace Dec444.Checks;

public static class Dec661K1Warning
{
    public const string WarnExact = "WARNING: this permanently deletes the database and all its data.";

    public const string K1HintExact =
        "Refused: re-run with --force to update the kit's own objects (add --drop to recreate the DB). "
        + "WARNING: this permanently deletes the database and all its data. "
        + "Nothing was changed.";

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
        // Isolate the K1 EXISTS / --force refusal (not the DEC-608 rebuild_msg paths).
        var k1Idx = setup.IndexOf("add --drop to recreate the DB", StringComparison.Ordinal);
        Ok("dec661-k1-drop-mention-present", k1Idx >= 0);
        var slice = k1Idx >= 0
            ? setup.Substring(Math.Max(0, k1Idx - 120), Math.Min(280, setup.Length - Math.Max(0, k1Idx - 120)))
            : "";
        Ok("dec661-k1-hint-has-warning",
            slice.Contains(WarnExact, StringComparison.Ordinal)
            && slice.Contains("add --drop to recreate the DB", StringComparison.Ordinal));
        Ok("dec661-k1-hint-full-line",
            setup.Contains(K1HintExact, StringComparison.Ordinal));

        var mutant = setup.Replace(
            ". WARNING: this permanently deletes the database and all its data. Nothing was changed.",
            ". Nothing was changed.",
            StringComparison.Ordinal);
        Ok("dec661-mutant-applied", mutant != setup && !mutant.Contains(K1HintExact, StringComparison.Ordinal));
        Ok("dec661-mutant-caught", !mutant.Contains(K1HintExact, StringComparison.Ordinal));

        Console.WriteLine($"dec661-docs: pass={pass} fail={fail}");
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
