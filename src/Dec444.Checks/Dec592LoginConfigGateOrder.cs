// DEC-592: location create LoginMethodWrite gate runs before ParseLocationBodyAsync.
using System.Text.RegularExpressions;

namespace Dec444.Checks;

public static class Dec592LoginConfigGateOrder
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

        var api = File.ReadAllText(Path.Combine(RepoRoot(), "src", "Admin.Api", "LoginConfigApi.cs"));

        Ok("dec592-comment",
            api.Contains("DEC-592", StringComparison.Ordinal));
        var gate = Regex.Match(api,
            @"DEC-592:[\s\S]*?if \(o\.TryGetProperty\(""login_config""[\s\S]*?throw Err\(403, ""forbidden""\)\s*;\s*\}\s*[\s\S]*?ParseLocationBodyAsync",
            RegexOptions.CultureInvariant);
        Ok("gate-before-parse-location-body", gate.Success);
        Ok("deny-uses-body-partner-not-parsed",
            gate.Success && gate.Value.Contains("LoginConfigValidator.BodyPartner(o)", StringComparison.Ordinal));
        Ok("gate-writes-level-denied-and-deny",
            gate.Success
            && gate.Value.Contains("WriteLevelDeniedAsync", StringComparison.Ordinal)
            && gate.Value.Contains("DenyAsync", StringComparison.Ordinal));

        Console.WriteLine($"dec592-docs: pass={pass} fail={fail}");
        return fail == 0 ? 0 : 1;
    }

    static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "src", "Admin.Api")))
                return dir.FullName;
            dir = dir.Parent;
        }
        return Directory.GetCurrentDirectory();
    }
}