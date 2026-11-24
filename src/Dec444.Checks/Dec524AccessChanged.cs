// DEC-524/525 (M-1): API 401 access_changed + sign-in sentence.
using System.Text.RegularExpressions;

namespace Dec444.Checks;

public static class Dec524AccessChanged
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
        var auth = File.ReadAllText(Path.Combine(root, "src", "Admin.Api", "AdminAuth.cs"));
        var shell = File.ReadAllText(Path.Combine(root, "ui", "admin-shell", "shell.js"));
        var handoff = File.ReadAllText(Path.Combine(root, "src", "Login.StandIn", "Handoff.cs"));
        var server = File.ReadAllText(Path.Combine(root, "ui", "admin-shell", "server.mjs"));
        var issuer = File.ReadAllText(Path.Combine(root, "src", "Auth.Issuer", "Program.cs"));

        Ok("is-access-changed-helper",
            api.Contains("IsAccessChanged", StringComparison.Ordinal)
            && api.Contains("access_changed", StringComparison.Ordinal));
        Ok("returns-401-access-changed-body",
            api.Contains("AccessChangedBody", StringComparison.Ordinal)
            && api.Contains("access_changed", StringComparison.Ordinal)
            && api.Contains("AccessChanged(ctx)", StringComparison.Ordinal));
        // Must be the catch immediately after BeginRequestAsync — not a distant IsAccessChanged helper.
        Ok("begin-request-catch-before-closed-session",
            Regex.IsMatch(api,
                @"await BeginRequestAsync\(c, tx, issued\.SessionToken\);\s*\}\s*catch \(PostgresException ex\) when \(IsAccessChanged\(ex\)\)",
                RegexOptions.CultureInvariant));
        Ok("admin-auth-issuer-access-changed",
            auth.Contains("AccessChangedException", StringComparison.Ordinal)
            && auth.Contains("access_changed", StringComparison.Ordinal));
        Ok("shell-signin-reason-access-changed",
            shell.Contains("access_changed", StringComparison.Ordinal)
            && shell.Contains("reason=access_changed", StringComparison.Ordinal));
        Ok("handoff-access-changed-sentence",
            handoff.Contains("Your access has changed. Sign in again to continue.", StringComparison.Ordinal)
            && handoff.Contains("access_changed", StringComparison.Ordinal));
        Ok("server-mjs-passes-access-changed",
            Regex.IsMatch(server,
                @"rawReason\s*===\s*""access_changed""\s*\?\s*""access_changed""",
                RegexOptions.CultureInvariant)
            && server.Contains("ff_reason", StringComparison.Ordinal)
            && server.Contains("""q.set("ff_reason", "access_changed")""", StringComparison.Ordinal));
        Ok("issuer-writes-access-changed",
            issuer.Contains("access_changed", StringComparison.Ordinal)
            && (issuer.Contains("login_cutoff_reason", StringComparison.Ordinal)
                || issuer.Contains("WriteClosed", StringComparison.Ordinal)));

        Console.WriteLine($"dec524-docs: pass={pass} fail={fail}");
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
