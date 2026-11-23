// DEC-479: create inactive partner/client + DEC-457 move refusal sentences (server + UI sync).
// Does not edit Dec476InactiveClientEdit / ClientLockOnEdit (EXISTING-TEST BREAK).
using System.Text.RegularExpressions;

namespace Dec444.Checks;

public static class Dec479LocationMessages
{
    public const string CreateInactivePartner =
        "Select a partner that's active. Inactive partners can't get new locations.";
    public const string CreateInactiveClient =
        "Select a client that's active. Inactive clients can't get new locations.";
    public const string EditInactiveClient =
        "This location's client is inactive, so the location can't be edited. Activate the client first.";
    public const string MoveRefusal =
        "A location's client can't be changed. Reload the page to see its current details.";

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
        var defaults = File.ReadAllText(Path.Combine(root, "ui", "admin-shell", "dec241-defaults.mjs"));
        var shell = File.ReadAllText(Path.Combine(root, "ui", "admin-shell", "shell.js"));

        Ok("server-create-inactive-partner", api.Contains(CreateInactivePartner, StringComparison.Ordinal));
        Ok("server-create-inactive-client",
            api.Contains(CreateInactiveClient, StringComparison.Ordinal)
            && Regex.IsMatch(api,
                @"excludeLocationId is null\s*\?\s*""Select a client that's active\. Inactive clients can't get new locations\.""\s*:\s*""This location's client is inactive"));
        Ok("server-edit-inactive-client-unchanged", api.Contains(EditInactiveClient, StringComparison.Ordinal));
        Ok("server-move-refusal",
            api.Contains(MoveRefusal, StringComparison.Ordinal)
            && !api.Contains("A location never moves to another client.", StringComparison.Ordinal));
        Ok("ui-create-inactive-partner",
            defaults.Contains(CreateInactivePartner, StringComparison.Ordinal)
            && shell.Contains("SELECT_AN_ACTIVE_PARTNER", StringComparison.Ordinal));
        Ok("ui-create-inactive-client",
            defaults.Contains($"export const SELECT_AN_ACTIVE_CLIENT =\n  \"{CreateInactiveClient}\";", StringComparison.Ordinal)
            || defaults.Contains($"\"{CreateInactiveClient}\"", StringComparison.Ordinal));
        Ok("ui-edit-inactive-client", defaults.Contains(EditInactiveClient, StringComparison.Ordinal));
        Ok("ui-move-refusal-constant",
            defaults.Contains("LOCATION_CLIENT_IMMUTABLE", StringComparison.Ordinal)
            && defaults.Contains(MoveRefusal, StringComparison.Ordinal));
        Ok("no-legacy-create-partner", !api.Contains("\"Select an active partner.\"", StringComparison.Ordinal));
        Ok("no-legacy-create-client", !api.Contains("\"Select an active client.\"", StringComparison.Ordinal));

        Console.WriteLine($"dec479-docs: pass={pass} fail={fail}");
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
