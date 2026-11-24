// DEC-576: POST location login_config LoginMethodWrite gate → 403 + level_denied + change_denied.
using System.Text.RegularExpressions;

namespace Dec444.Checks;

public static class Dec576LoginConfigOnCreateGate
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

        // DEC-592: LoginMethodWrite gate is before ParseLocationBodyAsync (see Dec592LoginConfigGateOrder).
        Ok("gate-present",
            api.Contains("DEC-592", StringComparison.Ordinal)
            && api.Contains("LoginMethodWrite gate before ParseLocationBodyAsync", StringComparison.Ordinal));
        var m = Regex.Match(api,
            @"DEC-592:[\s\S]*?if \(o\.TryGetProperty\(""login_config""[\s\S]*?throw Err\(403, ""forbidden""\)",
            RegexOptions.CultureInvariant);
        var body = m.Success ? m.Value : "";

        Ok("writes-level-denied-own-tx",
            body.Contains("WriteLevelDeniedAsync(who, ScreenLevels.SignInConfig, \"edit\", ScreenLevels.Edit)", StringComparison.Ordinal));
        // DEC-576: change_denied partner from BodyPartner OR PartnerIdFromClientBodyAsync (client_id-only bodies).
        Ok("writes-change-denied-denyasync",
            body.Contains("DenyAsync(who, \"not_admin\"", StringComparison.Ordinal)
            && body.Contains("PartnerIdFromClientBodyAsync", StringComparison.Ordinal)
            && body.Contains("denyPartner", StringComparison.Ordinal));
        Ok("attempted-fields-are-login-config-fields",
            body.Contains("LoginConfigValidator.AttemptedFields", StringComparison.Ordinal));
        Ok("returns-403-forbidden",
            body.Contains("throw Err(403, \"forbidden\")", StringComparison.Ordinal));

        // Same dual-audit pattern as the PUT :790 gate.
        Ok("put-gate-still-dual-audit",
            Regex.IsMatch(api,
                @"if \(!who\.IsAdmin \|\| !who\.Grant\.LoginMethodWrite\)\s*\{\s*await WriteLevelDeniedAsync[\s\S]*?DenyAsync[\s\S]*?throw Err\(403, ""forbidden""\)"));

        Console.WriteLine($"dec576-docs: pass={pass} fail={fail}");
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
