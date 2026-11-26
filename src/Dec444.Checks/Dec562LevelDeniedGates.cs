// DEC-562: LoginMethodWrite / OrgCreateEdit gates also write level_denied (keep change_denied).
using System.Text.RegularExpressions;

namespace Dec444.Checks;

public static class Dec562LevelDeniedGates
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
        var api = File.ReadAllText(Path.Combine(root, "src", "Admin.Api", "LoginConfigApi.cs"));

        // PUT login-config gate (~LoginMethodWrite): level_denied then DenyAsync.
        Ok("put-login-config-writes-level-denied",
            Regex.IsMatch(api,
                @"LoginMethodWrite[\s\S]{0,200}?WriteLevelDeniedAsync\(\s*who,\s*ScreenLevels\.SignInConfig,\s*""edit"",\s*ScreenLevels\.Edit\)[\s\S]{0,200}?DenyAsync",
                RegexOptions.Multiline));

        // POST location OrgCreateEdit gate.
        Ok("post-location-orgcreateedit-writes-level-denied",
            Regex.IsMatch(api,
                @"OrgCreateEdit[\s\S]{0,200}?WriteLevelDeniedAsync\(\s*who,\s*ScreenLevels\.Locations,\s*""edit"",\s*ScreenLevels\.Edit\)[\s\S]{0,200}?DenyAsync"));

        // DEC-592: login_config on create LoginMethodWrite gate (before ParseLocationBodyAsync).
        // Window allows the DEC-576 partner-derive lines between the marker and WriteLevelDeniedAsync.
        Ok("post-location-login-config-writes-level-denied",
            Regex.IsMatch(api,
                @"DEC-592:[\s\S]{0,700}?WriteLevelDeniedAsync\(\s*who,\s*ScreenLevels\.SignInConfig,\s*""edit"",\s*ScreenLevels\.Edit\)[\s\S]{0,200}?DenyAsync"));

        // Still keeps DenyAsync / change_denied path.
        Ok("keeps-change-denied-denyasync",
            api.Contains("await DenyAsync(who, \"not_admin\"", StringComparison.Ordinal)
            && api.Contains("WriteLevelDeniedAsync", StringComparison.Ordinal));

        // DEC-639/640: Supervisor create-page partner/client GETs audit (no Program.cs change).
        if (Dec639SupervisorCreateAudit.RunDocs() != 0) fail++;

        Console.WriteLine($"dec562-docs: pass={pass} fail={fail}");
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
