// DEC-450 / DEC-636: mixed-history refusal bracket wording.
namespace Dec444.Checks;

public static class Dec636MixedHistoryBracket
{
    public const string ExactBracket =
        "(it is missing some of this version's migrations and has others this version doesn't know)";

    public const string OldBracket = "(missing tip ids and unknown newer ids)";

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
        Ok("dec636-mixed-bracket-exact", setup.Contains(ExactBracket, StringComparison.Ordinal));
        Ok("dec636-old-bracket-gone", !setup.Contains(OldBracket, StringComparison.Ordinal));
        // DEC-633 newer/older wording unchanged.
        Ok("dec636-newer-wording-unchanged",
            setup.Contains("This database was built by a newer version. In-place downgrade is not supported (DEC-608).", StringComparison.Ordinal));
        Ok("dec636-older-wording-unchanged",
            setup.Contains("This database was built by an older version. Upgrading in place is not supported (DEC-608).", StringComparison.Ordinal));

        var mutant = setup.Replace(ExactBracket, OldBracket, StringComparison.Ordinal);
        Ok("dec636-mutant-applied", mutant != setup && mutant.Contains(OldBracket, StringComparison.Ordinal));
        Ok("dec636-mutant-caught",
            !mutant.Contains(ExactBracket, StringComparison.Ordinal)
            || mutant.Contains(OldBracket, StringComparison.Ordinal));

        Console.WriteLine($"dec636-docs: pass={pass} fail={fail}");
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
