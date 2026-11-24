// DEC-476: location EDIT under inactive client uses a distinct field sentence;
// create uses the DEC-479 inactive-client create sentence (DEC-514).
using System.Text.RegularExpressions;

namespace Dec444.Checks;

public static class Dec476InactiveClientEdit
{
    public const string EditMsg =
        "This location's client is inactive, so the location can't be edited. Activate the client first.";
    // DEC-514 / DEC-479 create sentence (was "Select an active client.").
    public const string CreateMsg =
        "Select a client that's active. Inactive clients can't get new locations.";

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

        // Create arm = DEC-479 create sentence (DEC-514); edit arm = DEC-476 edit sentence.
        Ok("server-edit-sentence",
            api.Contains(EditMsg, StringComparison.Ordinal)
            && Regex.IsMatch(api, @"excludeLocationId is null\s*\?\s*""Select a client that's active\. Inactive clients can't get new locations\.""\s*:\s*""This location's client is inactive"));
        Ok("server-create-sentence-unchanged",
            api.Contains($"\"{CreateMsg}\"", StringComparison.Ordinal)
            && Regex.IsMatch(api, @"excludeLocationId is null\s*\?\s*""Select a client that's active\. Inactive clients can't get new locations\."""));
        Ok("ui-constant",
            defaults.Contains("LOCATION_EDIT_INACTIVE_CLIENT", StringComparison.Ordinal)
            && defaults.Contains(EditMsg, StringComparison.Ordinal)
            && defaults.Contains($"export const SELECT_AN_ACTIVE_CLIENT = \"{CreateMsg}\";", StringComparison.Ordinal));
        Ok("ui-edit-path-uses-new",
            shell.Contains("LOCATION_EDIT_INACTIVE_CLIENT", StringComparison.Ordinal)
            && Regex.IsMatch(shell, @"editClientInactive[\s\S]{0,200}LOCATION_EDIT_INACTIVE_CLIENT")
            && Regex.IsMatch(shell, @"editing && editClientInactive[\s\S]{0,120}LOCATION_EDIT_INACTIVE_CLIENT"));
        // Create path must still reference the old constant somewhere for partner/client create flows
        // that use SELECT_AN_ACTIVE_CLIENT, or at least the constant remains exported unused-OK.
        Ok("create-constant-still-exported",
            defaults.Contains("SELECT_AN_ACTIVE_CLIENT", StringComparison.Ordinal));

        Console.WriteLine($"dec476-docs: pass={pass} fail={fail}");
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
