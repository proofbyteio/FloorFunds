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
            api.Contains("DEC-592: LoginMethodWrite gate before ParseLocationBodyAsync", StringComparison.Ordinal));

        // Tight order: the create-path ParseLocationBodyAsync (excludeLocationId: null) must
        // appear AFTER the DEC-592 gate marker. Moving the parse above the gate fails this.
        const string gateMarker = "DEC-592: LoginMethodWrite gate before ParseLocationBodyAsync";
        const string createParse = "var parsed = await ParseLocationBodyAsync(c, tx, who, o, excludeLocationId: null)";
        var gateIdx = api.IndexOf(gateMarker, StringComparison.Ordinal);
        var parseIdx = api.IndexOf(createParse, StringComparison.Ordinal);
        Ok("gate-before-parse-location-body",
            gateIdx >= 0 && parseIdx > gateIdx,
            $"gate={gateIdx} parse={parseIdx}");

        // Gate block between marker and create parse must write dual audit.
        var gateBlock = gateIdx >= 0 && parseIdx > gateIdx
            ? api.Substring(gateIdx, parseIdx - gateIdx)
            : "";
        Ok("deny-uses-body-partner-or-client",
            gateBlock.Contains("LoginConfigValidator.BodyPartner(o)", StringComparison.Ordinal)
            || gateBlock.Contains("PartnerIdFromClientBodyAsync", StringComparison.Ordinal));
        Ok("gate-writes-level-denied-and-deny",
            gateBlock.Contains("WriteLevelDeniedAsync", StringComparison.Ordinal)
            && gateBlock.Contains("DenyAsync", StringComparison.Ordinal)
            && gateBlock.Contains("throw Err(403, \"forbidden\")", StringComparison.Ordinal));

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
