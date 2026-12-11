// Location Options screen (design doc v1.4 section 11): access-control and storage gates, read from source.
// DEC-720: Super Admin and Partner Admin edit; Client Admin and Supervisor view. Edit is refused for every
// other role in three places (API role class, CHECK on auth.role_permission, the write function's scope).
//
//   --location-options-docs   source gates + mutants (no database needed)
using System.Text.RegularExpressions;

namespace Dec444.Checks;

public static class LocationOptionsDocs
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
        static bool Has(string text, string needle) => text.Contains(needle, StringComparison.Ordinal);
        static int Count(string text, string needle) => Regex.Matches(text, Regex.Escape(needle)).Count;

        var root = RepoRoot();
        string Read(params string[] parts) => ApiSource.ReadLf(Path.Combine([root, .. parts]));
        var levels = Read("src", "Admin.Api", "ScreenLevels.cs");
        var api = Read("src", "Admin.Api", "LoginConfigApi.LocationOptions.cs");
        var roles = Read("src", "Admin.Api", "LoginConfigApi.Roles.cs");
        var nav = Read("src", "Admin.Api", "LoginConfigApi.Nav.cs");
        var host = Read("src", "Admin.Api", "AdminApiHost.cs");
        var sql = Read("src", "Auth.Data", "Migrations", "LocationOptions.sql");
        // contract 8.16 (v1.1): the follow-up migration that records the sign-in user name on each change.
        var sql2 = Read("src", "Auth.Data", "Migrations", "LocationOptionsActorName.sql");
        var claims = Read("contract", "claims.schema.json");
        var auth = Read("src", "Admin.Api", "AdminAuth.cs");
        var issuer = Read("src", "Auth.Issuer", "Program.cs");
        var standin = Read("src", "Login.StandIn", "Tokens.cs");
        var gate = Read("src", "Catalog.ScratchAuth", "FrozenAdminTokenGate.cs");
        var kit = Read("db", "kit", "definer-owner.sql");
        var script = Read("db", "migrations.sql");
        var csproj = Read("src", "Auth.Data", "Auth.Data.csproj");
        var schema = Read("contract", "audit-events.schema.json");
        var grid = Read("ui", "admin-shell", "roles-grid.mjs");
        var shell = Read("ui", "admin-shell", "shell.js");
        var detail = Read("ui", "admin-shell", "org-detail.mjs");
        var page = Read("ui", "admin-shell", "location-options.mjs");

        // ---- screen key ----
        Ok("screen-key-constant", Has(levels, "public const string LocationOptions = \"location_options\";"));
        Ok("screen-key-is-loaded-with-the-grant", Regex.IsMatch(levels, @"All\s*=\s*\[[^\]]*\bLocationOptions\b[^\]]*\]"));
        Ok("screen-row-max-level-is-edit", Has(sql, "('location_options', 2, false, 65)"));
        Ok("starting-levels-pa-edit-ca-and-supervisor-view",
            Has(sql, "('partner_admin', 'location_options', 2)")
            && Has(sql, "('client_admin',  'location_options', 1)")
            && Has(sql, "('supervisor',    'location_options', 1)"));
        Ok("audit-schema-knows-the-screen", Count(schema, "\"sign_in_config\", \"location_options\", \"users\", \"fees\", \"dynamic_pricing\", \"terminals\", \"roles\"]") == 2);

        // ---- DEC-720: Edit is Super Admin and Partner Admin only ----
        Ok("db-check-refuses-edit-for-other-roles",
            Has(sql, "ADD CONSTRAINT role_permission_location_options_edit CHECK (")
            && Has(sql, "screen_key <> 'location_options' OR level <= 1 OR role_id = 'partner_admin'"));
        Ok("roles-api-names-the-refusal",
            Has(roles, "roleId != \"partner_admin\"") && Has(roles, "throw Err(422, \"location_options_edit_pa_only\");"));
        Ok("grid-does-not-offer-edit-to-other-roles",
            Has(grid, "const editPaOnly = s.screen_key === \"location_options\" && selected !== \"partner_admin\" && selected !== \"super_admin\";")
            && Has(grid, "if (editPaOnly && col === 2)")
            && Has(grid, "if (catalogHideWrite || editPaOnly || feesViewOnly) next = Math.min(1, Math.max(0, next));"));

        var put = Slice(api, "public Task<IResult> PutLocationOptionsAsync(", "\n    });");
        var get = Slice(api, "public Task<IResult> GetLocationOptionsAsync(", "\n    });");
        var changes = Slice(api, "public Task<IResult> LocationOptionsChangesAsync(", "\n    });");
        Ok("handlers-found", put.Length > 0 && get.Length > 0 && changes.Length > 0);
        Ok("put-refuses-non-admin-role-class-and-audits-it-before-reading-the-body", PutRefusesFirst(put));
        Ok("put-needs-edit-level", Has(put, "await EnsureLevel(who, ScreenLevels.LocationOptions, ScreenLevels.Edit);"));
        Ok("put-checks-scope-before-writing", Before(put, "await LocationForOptionsAsync(who, c, tx, id);", "auth.save_location_options("));
        Ok("put-needs-if-match", Has(put, "throw Err(428, \"precondition_required\");") && Has(put, "PrbIfMatchRe"));
        Ok("put-stale-version-is-409", Has(put, "throw Err(409, \"concurrency_conflict\""));
        Ok("put-refuses-an-inactive-location-and-inactive-parents",
            Has(put, "if (loc.Status == \"inactive\") throw Err(409, \"org_inactive\");")
            && Has(put, "await EnsureLocationEditAncestorsActiveAsync(c, tx, loc.ClientId, loc.PartnerId);"));
        Ok("get-needs-view-level", Has(get, "await EnsureLevel(who, ScreenLevels.LocationOptions, ScreenLevels.View);"));
        Ok("history-needs-view-level", Has(changes, "await EnsureLevel(who, ScreenLevels.LocationOptions, ScreenLevels.View);"));
        Ok("every-handler-uses-the-location-scope-rule", Count(api, "await LocationForOptionsAsync(who, c, tx, id);") == 3);
        Ok("scope-rule-covers-pa-ca-and-supervisor",
            Has(api, "who.IsPartnerAdmin && !who.Grant.AssignedPartners.Contains(row.PartnerId)")
            && Has(api, "who.IsClientAdmin && (row.ClientId is null || !who.Grant.AssignedClients.Contains(row.ClientId.Value))")
            && Has(api, "who.IsLocationAdmin && !who.Grant.AssignedLocations.Contains(row.Id)"));
        Ok("can-edit-needs-role-class-and-level",
            Has(api, "static bool MayEditLocationOptions(Caller who) => who.IsAdmin && who.Grant.Meets(ScreenLevels.LocationOptions, ScreenLevels.Edit);"));
        Ok("three-routes-registered",
            Has(host, "app.MapGet(\"/api/orgs/locations/{location_id}/options\"")
            && Has(host, "app.MapPut(\"/api/orgs/locations/{location_id}/options\"")
            && Has(host, "app.MapGet(\"/api/orgs/locations/{location_id}/options/changes\""));
        Ok("nav-key-needs-view", Has(nav, "who.Grant.Meets(ScreenLevels.LocationOptions, ScreenLevels.View))\n            screens.Add(\"location_options\");"));

        // ---- storage: definer functions only ----
        var fns = new[]
        {
            "auth._actor_views_location(uuid)",
            "auth._location_options_state(uuid)",
            "auth.get_location_options(uuid)",
            "auth.save_location_options(uuid, bigint, text, integer, text, integer, integer, integer, jsonb, integer)",
            "auth.list_location_options_changes(uuid)",
        };
        Ok("five-functions-all-security-definer-with-pinned-search-path",
            Count(sql, "CREATE OR REPLACE FUNCTION auth.") == 5
            && Count(sql, "SECURITY DEFINER\n  SET search_path = pg_catalog, auth\n") == 5);
        Ok("every-function-is-revoked-from-public", fns.All(f => Has(sql, "REVOKE ALL ON FUNCTION " + f + " FROM PUBLIC;")));
        // The write function gained an eleventh argument (the name) in the follow-up migration; the kit names that one.
        const string Save11 = "auth.save_location_options(uuid, bigint, text, integer, text, integer, integer, integer, jsonb, integer, text)";
        Ok("kit-moves-every-function-to-the-definer-role",
            fns.All(f => Has(kit, "'" + (f.StartsWith("auth.save_location_options(", StringComparison.Ordinal) ? Save11 : f) + "'"))
            && !Has(kit, "jsonb, integer)'"));
        Ok("admin-api-has-no-table-grants",
            Has(sql, "'REVOKE ALL ON TABLE auth.location_options, auth.location_options_change FROM %I', a")
            && Has(kit, "'REVOKE ALL ON TABLE auth.location_options, auth.location_options_change FROM %I', api")
            && !Regex.IsMatch(sql, @"GRANT (SELECT|INSERT|UPDATE|DELETE)[^;]*auth\.location_options[^;]*TO %I', a\b"));
        Ok("admin-api-executes-only-the-three-public-functions",
            Has(sql, "'GRANT EXECUTE ON FUNCTION auth.get_location_options(uuid), auth.save_location_options(uuid, bigint, text, integer, text, integer, integer, integer, jsonb, integer), auth.list_location_options_changes(uuid) TO %I'"));
        Ok("both-tables-force-row-security",
            Has(sql, "ALTER TABLE auth.location_options FORCE ROW LEVEL SECURITY;")
            && Has(sql, "ALTER TABLE auth.location_options_change FORCE ROW LEVEL SECURITY;"));
        Ok("history-is-append-only", !Regex.IsMatch(sql, @"(UPDATE|DELETE)[^;\n]*ON auth\.location_options_change") && !Has(sql, "UPDATE auth.location_options_change"));
        var save = Slice(sql, "CREATE OR REPLACE FUNCTION auth.save_location_options(", "\n$fn$;");
        Ok("write-function-allows-only-super-admin-and-the-partners-admin",
            Has(save, "AND (auth.actor_is_global() OR auth.actor_can_partner(l.partner_id))")
            && !Has(save, "actor_can_client") && !Has(save, "actor_has_location"));
        Ok("write-function-records-every-change", Count(save, "INSERT INTO auth.location_options_change") == 2);
        Ok("read-functions-use-the-view-scope", Count(sql, "IF NOT auth._actor_views_location(p_location) THEN") == 2);

        // ---- owner rules as CHECK constraints (design doc 11.4) ----
        Ok("db-defaults", Has(sql, "beginning_receipt_number      integer     NOT NULL DEFAULT 1,")
            && Has(sql, "mtl_threshold_amount          integer     NOT NULL DEFAULT 2999,")
            && Has(sql, "customer_age_limit            smallint    NOT NULL DEFAULT 18,")
            && Has(sql, "maximum_transaction_amount    integer     NOT NULL DEFAULT 50000,")
            && Has(sql, "gaming_day_start              text        NOT NULL,")
            && Count(sql, "boolean     NOT NULL DEFAULT false,") == 11);
        Ok("db-ranges", Has(sql, "CHECK (beginning_receipt_number BETWEEN 1 AND 9999)")
            && Has(sql, "CHECK (gaming_day_start ~ '^([01][0-9]|2[0-3]):[0-5][0-9]$')")
            && Has(sql, "CHECK (mtl_threshold_amount BETWEEN 1 AND 99999)")
            && Has(sql, "CHECK (customer_age_limit BETWEEN 18 AND 99)")
            && Has(sql, "CHECK (refund_hours IS NULL OR refund_hours BETWEEN 1 AND 99)")
            && Has(sql, "CHECK (maximum_transaction_amount BETWEEN 1 AND 999999)"));
        Ok("no-credentials-column-yet", !Has(sql, "player_validation_credentials") && !Has(api, "credentials\"]"));

        // ---- migration is wired in ----
        Ok("migration-class-and-embedded-sql",
            File.Exists(Path.Combine(root, "src", "Auth.Data", "Migrations", "20261130120000_LocationOptions.cs"))
            && Has(csproj, "<EmbeddedResource Include=\"Migrations\\LocationOptions.sql\" />"));
        Ok("migrations-script-carries-both-in-order",
            Count(script, "'20261130120000_LocationOptions'") == 3 && Count(script, "'20261201120000_LocationOptionsActorName'") == 3
            && Has(script, "VALUES ('20261201120000_LocationOptionsActorName', '10.0.14');\n    END IF;\nEND $EF$;\nCOMMIT;")
            && Before(script, "'20261130120000_LocationOptions'", "'20261201120000_LocationOptionsActorName'"));
        Ok("migrations-script-matches-the-migration-sql",
            ScriptCarries(script, sql, "20261130120000_LocationOptions") && ScriptCarries(script, sql2, "20261201120000_LocationOptionsActorName"));

        // ---- contract 8.16 (v1.1): "Changed by" shows the sign-in user name ----
        var adminClaims = Slice(claims, "\"access_token_admin\": {", "\"session_kind\": {");
        Ok("name-migration-class-and-embedded-sql",
            File.Exists(Path.Combine(root, "src", "Auth.Data", "Migrations", "20261201120000_LocationOptionsActorName.cs"))
            && Has(csproj, "<EmbeddedResource Include=\"Migrations\\LocationOptionsActorName.sql\" />"));
        Ok("name-claim-is-optional-bounded-and-admin-only",
            Count(claims, "\"preferred_username\"") == 1 && Has(adminClaims, "\"preferred_username\": {")
            && Has(adminClaims, "\"type\": \"string\", \"minLength\": 1, \"maxLength\": 256,")
            && Has(adminClaims, "\"required\": [\"admin_type\"],"));
        Ok("stand-in-adds-the-name-to-admin-tokens-only",
            Has(standin, "if (cl.ContainsKey(\"admin_type\") && AdminUserName(s.Username) is { } name) cl[\"preferred_username\"] = name;")
            && Count(standin, "\"preferred_username\"") == 1);
        Ok("token-gate-accepts-the-claim-and-checks-its-shape",
            Has(gate, "\"preferred_username\",") && Has(gate, "if (!OptionalUserName(payload.RootElement))\n            return false;"));
        Ok("issuer-passes-the-name-on-and-never-rejects-on-it",
            Has(issuer, "[\"user_name\"] = accepted.UserName,")
            && !Has(Slice(issuer, "string? userName = null;", "return new Accepted("), "return null"));
        Ok("api-identity-carries-the-name",
            Has(auth, "string Issuer = \"\", string? UserName = null);") && Has(auth, "new AdminIdentity(userId, adminType, partner, iss, userName)"));
        Ok("name-is-never-used-for-access",
            !Regex.IsMatch(Read("src", "Admin.Api", "LoginConfigApi.Plumbing.cs") + Read("src", "Admin.Api", "LoginConfigApi.cs"), @"\.UserName\b"));
        Ok("put-sends-the-name-as-the-eleventh-argument",
            Has(put, "auth.save_location_options($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11)")
            && Has(put, "up.Parameters.Add(new() { Value = (object?)who.Id.UserName ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.Text });"));
        Ok("history-returns-the-name", Has(changes, "[\"actor_name\"] = r.IsDBNull(8) ? null : r.GetString(8),"));
        Ok("name-column-is-nullable-and-bounded",
            Has(sql2, "ALTER TABLE auth.location_options_change ADD COLUMN IF NOT EXISTS actor_name text NULL;")
            && Has(sql2, "CHECK (actor_name IS NULL OR (char_length(actor_name) BETWEEN 1 AND 256 AND actor_name !~ '[[:cntrl:]]'));"));
        Ok("ten-argument-write-is-dropped-not-overloaded",
            Has(sql2, "DROP FUNCTION IF EXISTS auth.save_location_options(uuid, bigint, text, integer, text, integer, integer, integer, jsonb, integer);"));
        var save2 = Slice(sql2, "CREATE OR REPLACE FUNCTION auth.save_location_options(", "\n$fn$;");
        Ok("new-write-keeps-the-super-admin-and-partner-admin-rule",
            Has(save2, "AND (auth.actor_is_global() OR auth.actor_can_partner(l.partner_id))")
            && !Has(save2, "actor_can_client") && !Has(save2, "actor_has_location")
            && Has(save2, "v_actor uuid := auth._request_user();"));
        Ok("new-write-differs-from-the-old-only-by-the-name", SameButForName(save, save2));
        Ok("new-write-records-the-name-on-both-change-rows",
            Count(save2, "INSERT INTO auth.location_options_change (change_id, location_id, at, actor_user_id, actor_name,") == 2
            && Count(save2, "v_actor, v_name, '") == 2);
        Ok("new-functions-are-definers-revoked-from-public-and-granted-to-the-api",
            Count(sql2, "SECURITY DEFINER\n  SET search_path = pg_catalog, auth\n") == 2
            && Has(sql2, "REVOKE ALL ON FUNCTION " + Save11 + " FROM PUBLIC;")
            && Has(sql2, "REVOKE ALL ON FUNCTION auth.list_location_options_changes(uuid) FROM PUBLIC;")
            && Has(sql2, "'GRANT EXECUTE ON FUNCTION " + Save11 + ", auth.list_location_options_changes(uuid) TO %I'"));
        Ok("history-stays-append-only",
            !Has(sql2, "UPDATE auth.location_options_change") && !Regex.IsMatch(sql2, @"GRANT[^;]*(UPDATE|DELETE)[^;]*location_options_change"));
        Ok("page-shows-the-name-and-falls-back-to-the-id", Has(page, "h(\"td\", {}, ch.actor_name || ch.actor_user_id || \"\"),"));

        // ---- shell ----
        Ok("shell-route", Has(shell, "(?:/(edit|options|supported-types|player-tiers|fees|pricing|terminals))?)?$\"") && Has(shell, "if (r.view === \"options\")")
            && Has(shell, "return kind === \"locations\" ? { nav: kind, view: \"options\", entity, kind, id: m[3] } : { nav: \"\", view: \"denied\" };"));
        Ok("submenu-links-it-only-with-the-nav-key", Has(shell, "{ id: \"options\", label: \"Location options\", need: \"location_options\", href: (id) => `#/locations/${id}/options`, views: [\"options\"] },")
    && Has(shell, "if (sub.need && !grant.includes(sub.need)) continue;") && !Has(detail, "/options"));
        Ok("page-follows-the-servers-can-edit", Has(page, "const canEdit = state.can_edit === true;") && Has(page, "if (res.status === 403) return denied();"));
        Ok("page-sends-if-match", Has(page, "\"if-match\": '\"' + String(state.row_version ?? 0) + '\"'"));

        // ---- mutants ----
        var m1 = put.Replace("        if (!who.IsAdmin)\n", "        if (false)\n", StringComparison.Ordinal);
        Ok("mutant-role-class-check-removed-applied", m1 != put);
        Ok("mutant-role-class-check-removed-caught", !PutRefusesFirst(m1));
        var m2 = put.Replace("        var loc = await LocationForOptionsAsync(who, c, tx, id);\n", "", StringComparison.Ordinal);
        Ok("mutant-scope-check-removed-caught", m2 != put && !Before(m2, "await LocationForOptionsAsync(who, c, tx, id);", "auth.save_location_options("));

        Console.WriteLine($"location-options-docs: pass={pass} fail={fail}");
        return fail == 0 ? 0 : 1;
    }

    /// <summary>The role-class refusal, with its audit row, comes before the body is read and before any other answer.</summary>
    static bool PutRefusesFirst(string put)
    {
        var gate = put.IndexOf("if (!who.IsAdmin)", StringComparison.Ordinal);
        var audit = put.IndexOf("await WriteLevelDeniedAsync(who, ScreenLevels.LocationOptions, \"edit\", ScreenLevels.Edit);", StringComparison.Ordinal);
        var deny = put.IndexOf("throw Err(403, \"forbidden\");", StringComparison.Ordinal);
        var body = put.IndexOf("ReadBodyAsync(ctx)", StringComparison.Ordinal);
        return gate >= 0 && audit > gate && deny > audit && body > deny;
    }

    static bool Before(string text, string first, string second)
    {
        var a = text.IndexOf(first, StringComparison.Ordinal);
        var b = text.IndexOf(second, StringComparison.Ordinal);
        return a >= 0 && b > a;
    }

    static string Slice(string text, string start, string end)
    {
        var a = text.IndexOf(start, StringComparison.Ordinal);
        if (a < 0) return "";
        var b = text.IndexOf(end, a, StringComparison.Ordinal);
        return b < 0 ? "" : text[a..(b + end.Length)];
    }

    /// <summary>db/migrations.sql holds the migration SQL line for line (the generator indents each line by four spaces).</summary>
    /// <summary>The eleven-argument write is the ten-argument one plus the name: nothing else moved.</summary>
    static bool SameButForName(string before, string after)
    {
        var undone = after
            .Replace("  p_maximum_transaction_amount integer,\n  p_actor_name text\n", "  p_maximum_transaction_amount integer\n", StringComparison.Ordinal)
            .Replace("  v_new bigint;\n  -- contract 8.16: the sign-in user name, display only. NULL when the token carried none.\n  v_name text := nullif(btrim(p_actor_name), '');\n", "  v_new bigint;\n", StringComparison.Ordinal)
            .Replace("at, actor_user_id, actor_name, change_kind,", "at, actor_user_id, change_kind,", StringComparison.Ordinal)
            .Replace("v_actor, v_name, '", "v_actor, '", StringComparison.Ordinal);
        return before.Length > 0 && undone == before && after != before;
    }

    static bool ScriptCarries(string script, string sql, string migration)
    {
        var at = script.IndexOf("WHERE \"MigrationId\" = '" + migration + "') THEN\n", StringComparison.Ordinal);
        if (at < 0) return false;
        var block = script[at..];
        string Flat(string s) => string.Join("\n", s.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0));
        return Flat(block).Contains(Flat(sql), StringComparison.Ordinal);
    }

    static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, ".git")) && !File.Exists(Path.Combine(dir.FullName, ".git")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("repo root not found");
    }
}
