using System.Text.RegularExpressions;

namespace Dec444.Checks;

/// <summary>DEC-450: scope v4 release checks (i)–(xi) that do not need §2b.</summary>
static class ReleaseChecks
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
        var host = File.ReadAllText(Path.Combine(root, "src", "Admin.Api", "AdminApiHost.cs"));
        var api = File.ReadAllText(Path.Combine(root, "src", "Admin.Api", "LoginConfigApi.cs"));
        var rolesApi = File.ReadAllText(Path.Combine(root, "src", "Admin.Api", "LoginConfigApi.Roles.cs"));
        var shell = File.ReadAllText(Path.Combine(root, "ui", "admin-shell", "shell.js"));
        var gridUi = File.ReadAllText(Path.Combine(root, "ui", "admin-shell", "roles-grid.mjs"));
        var permSql = File.ReadAllText(Path.Combine(root, "src", "Auth.Data", "Migrations", "Dec449RolePermission.sql"));
        var req064 = File.ReadAllText(Path.Combine(root, "src", "Admin.Api.Checks", "Req064Suite.cs"));
        var releaseMd = File.ReadAllText(Path.Combine(root, "src", "Dec444.Checks", "RELEASE-CHECKS.md"));

        // (xi) Req064Suite untouched — no assign/revoke API strings in host.
        Ok("xi-req064suite-present", req064.Contains("no-revoke-or-assign-api", StringComparison.Ordinal));
        Ok("xi-no-assign-route", !host.Contains("/api/assign", StringComparison.Ordinal));
        Ok("xi-no-revoke-route", !host.Contains("/api/revoke", StringComparison.Ordinal));
        Ok("xi-no-assign-roles-nav",
            !shell.Contains("#/assign-roles", StringComparison.Ordinal)
            && !Regex.IsMatch(shell, @"label:\s*""Assign roles""", RegexOptions.CultureInvariant)
            && !host.Contains("/api/assign", StringComparison.Ordinal));

        // (iv) Grid API + nav hard-wired SA only.
        Ok("iv-map-get-roles", host.Contains("MapGet(\"/api/roles\"", StringComparison.Ordinal));
        Ok("iv-map-put-permissions", host.Contains("MapPut(\"/api/roles/{role_id}/permissions\"", StringComparison.Ordinal));
        Ok("iv-map-release-check", host.Contains("MapGet(\"/api/roles/release-check\"", StringComparison.Ordinal));
        Ok("iv-list-roles-requires-super",
            Regex.IsMatch(rolesApi, @"ListRolesAsync[\s\S]*?if\s*\(\s*!who\.IsSuper\s*\)\s*throw\s+Err\(\s*403",
                RegexOptions.CultureInvariant));
        Ok("iv-put-permissions-requires-super",
            Regex.IsMatch(rolesApi, @"PutRolePermissionsAsync[\s\S]*?if\s*\(\s*!who\.IsSuper\s*\)\s*throw\s+Err\(\s*403",
                RegexOptions.CultureInvariant));
        Ok("iv-release-check-requires-super",
            Regex.IsMatch(rolesApi, @"ReleaseCheckAsync[\s\S]*?if\s*\(\s*!who\.IsSuper\s*\)\s*throw\s+Err\(\s*403",
                RegexOptions.CultureInvariant));
        Ok("iv-definer-require-sa",
            permSql.Contains("auth._require_sa_grid()", StringComparison.Ordinal)
            && permSql.Contains("actor_is_global()", StringComparison.Ordinal));
        Ok("iv-nav-roles-sa-only",
            Regex.IsMatch(api, @"if\s*\(\s*who\.IsSuper\s*\)[\s\S]*?screens\.Add\(\s*""roles""\s*\)",
                RegexOptions.CultureInvariant)
            && !Regex.IsMatch(api, @"IsPartnerAdmin[\s\S]{0,400}screens\.Add\(\s*""roles""\s*\)",
                RegexOptions.CultureInvariant));

        // (i) + DEC-452/456 exception list documented and CA location write gates intact.
        Ok("i-may-manage-locations-unchanged",
            Regex.IsMatch(api,
                @"public bool MayManageLocations\s*=>\s*IsAdmin\s*\|\|\s*IsClientAdmin\s*;",
                RegexOptions.CultureInvariant));
        Ok("i-exception-doc-dec452-456",
            releaseMd.Contains("DEC-452", StringComparison.Ordinal)
            && releaseMd.Contains("DEC-456", StringComparison.Ordinal)
            && releaseMd.Contains("Create location", StringComparison.Ordinal)
            && releaseMd.Contains("Activate location", StringComparison.Ordinal)
            && releaseMd.Contains("Deactivate location", StringComparison.Ordinal));
        Ok("i-ca-ui-readonly-marker",
            shell.Contains("DEC-452", StringComparison.Ordinal));

        // (iii) / (vii) / (x) save rules + audit.
        Ok("iii-vii-holds-role-refusal", permSql.Contains("holds_role", StringComparison.Ordinal));
        Ok("iii-vii-built-in-fixed", permSql.Contains("built_in_fixed", StringComparison.Ordinal));
        Ok("iii-vii-reason-10-500",
            permSql.Contains("char_length(p_reason) < 10", StringComparison.Ordinal)
            && permSql.Contains("char_length(p_reason) > 500", StringComparison.Ordinal));
        Ok("iii-vii-strength-support-dec431",
            permSql.Contains("'support'", StringComparison.Ordinal)
            && permSql.Contains("role_stronger_than", StringComparison.Ordinal));
        Ok("iii-vii-deactivate-children",
            permSql.Contains("role_breaks_deactivate_children", StringComparison.Ordinal));
        Ok("x-role-audit", permSql.Contains("auth._role_audit", StringComparison.Ordinal));
        Ok("iii-last-sa-guard-untouched",
            File.ReadAllText(Path.Combine(root, "db", "migrations.sql"))
                .Contains("auth._last_sa_guard", StringComparison.Ordinal));

        // (v) Sign-in rules page not shipped; existing MFA/fallback SA gates remain.
        Ok("v-no-signin-rules-page",
            !shell.Contains("#/signin-rules", StringComparison.Ordinal)
            && !host.Contains("/api/signin-rules", StringComparison.Ordinal));
        Ok("v-mfa-fallback-sa-gate-present",
            api.Contains("not_super_admin", StringComparison.Ordinal));

        // (viii) custom create seeds no permission rows (fail closed).
        Ok("viii-create-custom-no-seed-rows",
            Regex.IsMatch(permSql,
                @"create_custom_role[\s\S]*?INSERT INTO auth\.role[\s\S]*?_role_audit\('auth\.role\.created'",
                RegexOptions.CultureInvariant)
            && !Regex.IsMatch(permSql,
                @"create_custom_role[\s\S]*?INSERT INTO auth\.role_permission",
                RegexOptions.CultureInvariant));

        // (ix) DEC-438 no break-glass.
        Ok("ix-no-break-glass",
            !permSql.Contains("break_glass", StringComparison.OrdinalIgnoreCase)
            && !rolesApi.Contains("break_glass", StringComparison.OrdinalIgnoreCase)
            && !gridUi.Contains("break-glass", StringComparison.OrdinalIgnoreCase)
            && releaseMd.Contains("DEC-438", StringComparison.Ordinal));

        // (ii) perm_version bump on save (partial).
        Ok("ii-perm-version-bump-on-save",
            Regex.IsMatch(permSql,
                @"save_role_levels[\s\S]*?UPDATE auth\.admin_assignment[\s\S]*?version = version \+ 1",
                RegexOptions.CultureInvariant));

        // HOLD markers for (xii)–(xx).
        foreach (var id in new[] { "xii", "xiii", "xiv", "xv", "xvi", "xvii", "xviii", "xix", "xx" })
            Ok($"hold-dec454-{id}",
                releaseMd.Contains($"({id})", StringComparison.Ordinal)
                && releaseMd.Contains("HOLD(DEC-454)", StringComparison.Ordinal));

        // UI surfaces without Assign roles.
        Ok("ui-roles-nav", shell.Contains("need: \"roles\"", StringComparison.Ordinal));
        Ok("ui-release-check-nav", shell.Contains("need: \"release_check\"", StringComparison.Ordinal));
        Ok("ui-roles-grid-module", File.Exists(Path.Combine(root, "ui", "admin-shell", "roles-grid.mjs")));

        // Migrations present.
        Ok("mig-auth-role", File.Exists(Path.Combine(root, "src", "Auth.Data", "Migrations", "20261123130000_Dec449AuthRole.cs")));
        Ok("mig-auth-screen", File.Exists(Path.Combine(root, "src", "Auth.Data", "Migrations", "20261123131000_Dec449AuthScreen.cs")));
        Ok("mig-role-permission", File.Exists(Path.Combine(root, "src", "Auth.Data", "Migrations", "20261123132000_Dec449RolePermission.cs")));
        Ok("mig-assignment-fk", File.Exists(Path.Combine(root, "src", "Auth.Data", "Migrations", "20261123133000_Dec449AssignmentRoleFk.cs")));
        Ok("mig-sql-appended",
            File.ReadAllText(Path.Combine(root, "db", "migrations.sql"))
                .Contains("20261123133000_Dec449AssignmentRoleFk", StringComparison.Ordinal));

        var definerOwner = File.ReadAllText(Path.Combine(root, "db", "kit", "definer-owner.sql"));
        Ok("kit-definer-owns-list-roles",
            definerOwner.Contains("auth.list_roles()", StringComparison.Ordinal)
            && definerOwner.Contains("auth.save_role_levels(text, integer, jsonb, text)", StringComparison.Ordinal)
            && definerOwner.Contains("$dec449_own$", StringComparison.Ordinal));

        Console.WriteLine($"release-docs: pass={pass} fail={fail}");
        return fail == 0 ? 0 : 1;
    }

    static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "db", "migrations.sql")))
                return dir.FullName;
            dir = dir.Parent;
        }
        return Directory.GetCurrentDirectory();
    }
}
