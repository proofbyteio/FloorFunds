// DEC-450 / DEC-639 / DEC-640: Supervisor blocked create-page GETs write level_denied.
namespace Dec444.Checks;

public static class Dec639SupervisorCreateAudit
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

        Ok("dec639-get-partner-audits-before-403",
            HasAuditBeforeForbidden(api, "GetOrgPartnerAsync", "ScreenLevels.Partners"));
        Ok("dec640-list-clients-audits-before-403",
            HasAuditBeforeForbidden(api, "ListOrgClientsAsync", "ScreenLevels.Clients"));

        // Mutant: restore bare MayManageLocations 403 (no audit).
        var mutant = api
            .Replace(
                """
                        if (!who.MayManageLocations)
                        {
                            await WriteLevelDeniedAsync(who, ScreenLevels.Partners, "view", ScreenLevels.View);
                            throw Err(403, "forbidden");
                        }
                """,
                """
                        if (!who.MayManageLocations) throw Err(403, "forbidden");
                """,
                StringComparison.Ordinal)
            .Replace(
                """
                        if (!who.MayManageLocations)
                        {
                            await WriteLevelDeniedAsync(who, ScreenLevels.Clients, "view", ScreenLevels.View);
                            throw Err(403, "forbidden");
                        }
                """,
                """
                        if (!who.MayManageLocations) throw Err(403, "forbidden");
                """,
                StringComparison.Ordinal);
        Ok("dec639-mutant-applied", mutant != api);
        Ok("dec639-mutant-caught",
            !HasAuditBeforeForbidden(mutant, "GetOrgPartnerAsync", "ScreenLevels.Partners")
            || !HasAuditBeforeForbidden(mutant, "ListOrgClientsAsync", "ScreenLevels.Clients"));

        Console.WriteLine($"dec639-docs: pass={pass} fail={fail}");
        return fail == 0 ? 0 : 1;
    }

    static bool HasAuditBeforeForbidden(string api, string method, string screenConst)
    {
        var idx = api.IndexOf($"public Task<IResult> {method}", StringComparison.Ordinal);
        if (idx < 0) return false;
        var slice = api.Substring(idx, Math.Min(1200, api.Length - idx));
        var audit = slice.IndexOf($"WriteLevelDeniedAsync(who, {screenConst}", StringComparison.Ordinal);
        var bare = slice.IndexOf("if (!who.MayManageLocations) throw Err(403, \"forbidden\");", StringComparison.Ordinal);
        if (audit < 0) return false;
        // Bare one-liner must not appear before the audit block in this method.
        if (bare >= 0 && bare < audit) return false;
        return slice.IndexOf("MayManageLocations", StringComparison.Ordinal) >= 0;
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
