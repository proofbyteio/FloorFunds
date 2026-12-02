// Master tables (owner request 2026-12-01): access-control and storage gates, read from source.
// Four lists (transaction, check, card and ID types). Every admin role reads them; only a Super Admin
// writes them. Nothing is deleted: deactivate is the soft delete. A location's supported values are
// read with View on location_options and written by Super Admin and Partner Admin with Edit.
//
//   --master-tables-docs   source gates + mutants (no database needed)
using System.Text.RegularExpressions;

namespace Dec444.Checks;

public static class MasterTablesDocs
{
    static readonly string[] Kinds = ["transaction_type", "check_type", "card_type", "id_type"];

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
        var api = Read("src", "Admin.Api", "LoginConfigApi.MasterTables.cs");
        var nav = Read("src", "Admin.Api", "LoginConfigApi.Nav.cs");
        var host = Read("src", "Admin.Api", "AdminApiHost.cs");
        var sql = Read("src", "Auth.Data", "Migrations", "MasterTables.sql");
        var kit = Read("db", "kit", "definer-owner.sql");
        var script = Read("db", "migrations.sql");
        var csproj = Read("src", "Auth.Data", "Auth.Data.csproj");
        var shell = Read("ui", "admin-shell", "shell.js");
        var page = Read("ui", "admin-shell", "master-table.mjs");

        // ---- API: who reads, who writes ----
        var listGet = Slice(api, "public Task<IResult> GetMasterListAsync(", "\n    });");
        var post = Slice(api, "public Task<IResult> PostMasterValueAsync(", "\n    });");
        var put = Slice(api, "public Task<IResult> PutMasterValueAsync(", "\n    });");
        var active = Slice(api, "public Task<IResult> SetMasterValueActiveAsync(", "\n    });");
        var locGet = Slice(api, "public Task<IResult> GetLocationSupportedTypesAsync(", "\n    });");
        var locPut = Slice(api, "public Task<IResult> PutLocationSupportedTypesAsync(", "\n    });");
        Ok("handlers-found", new[] { listGet, post, put, active, locGet, locPut }.All(s => s.Length > 0));
        Ok("read-is-for-every-admin-role",
            Has(api, "static bool MayReadMasterTables(Caller who) => who.MayReadLocations;")
            && Has(listGet, "if (!MayReadMasterTables(who)) throw Err(403, \"forbidden\");"));
        Ok("every-list-write-is-super-admin-only-before-anything-else",
            new[] { post, put, active }.All(SuperFirst));
        Ok("list-name-is-one-of-four-before-the-database",
            Count(api, "(\"transaction-types\", \"transaction_type\", \"Transaction types\"),") == 1
            && Count(api, "(\"check-types\", \"check_type\", \"Check types\"),") == 1
            && Count(api, "(\"card-types\", \"card_type\", \"Card types\"),") == 1
            && Count(api, "(\"id-types\", \"id_type\", \"ID types\"),") == 1
            && Count(api, "var l = MasterListFromPath(list);") == 4
            && Has(api, "foreach (var l in MasterLists) if (l.Slug == slug) return l;\n        throw Err(404, \"not_found\");"));
        Ok("change-and-status-need-if-match", Has(put, "var expected = ExpectedVersion(ctx);") && Has(active, "var expected = ExpectedVersion(ctx);")
            && Has(api, "if (im.Count == 0) throw Err(428, \"precondition_required\");"));
        Ok("stale-version-is-409-and-duplicates-are-field-errors",
            Has(api, "throw Err(409, \"concurrency_conflict\", b => b[\"current_row_version\"] = version);")
            && Has(api, "case \"name_taken\": throw Validation([new(\"name\", \"A value with this name already exists.\")]);")
            && Has(api, "case \"code_taken\": throw Validation([new(\"code\", \"A value with this code already exists.\")]);"));
        Ok("writes-record-the-sign-in-name", Count(api, "cmd.Parameters.Add(TextOrNull(who.Id.UserName));") == 4);
        Ok("can-edit-is-super-admin", Count(api, "[\"can_edit\"] = who.IsSuper,") == 2);
        Ok("no-delete-endpoint", !Has(host, "app.MapDelete(") && !Regex.IsMatch(api, @"DELETE\s+FROM", RegexOptions.IgnoreCase));

        // ---- API: a location's supported values ----
        Ok("location-read-needs-view-and-the-scope-rule",
            Has(locGet, "await EnsureLevel(who, ScreenLevels.LocationOptions, ScreenLevels.View);")
            && Has(locGet, "await LocationForOptionsAsync(who, c, tx, id);"));
        Ok("location-write-refuses-other-role-classes-first-and-audits-it", LocationPutRefusesFirst(locPut));
        Ok("location-write-needs-edit-and-scope-before-writing",
            Has(locPut, "await EnsureLevel(who, ScreenLevels.LocationOptions, ScreenLevels.Edit);")
            && Before(locPut, "await LocationForOptionsAsync(who, c, tx, id);", "auth.save_location_supported_types("));
        Ok("location-write-refuses-an-inactive-location-and-inactive-parents",
            Has(locPut, "if (loc.Status == \"inactive\") throw Err(409, \"org_inactive\");")
            && Has(locPut, "await EnsureLocationEditAncestorsActiveAsync(c, tx, loc.ClientId, loc.PartnerId);"));
        Ok("location-write-needs-all-four-lists",
            Has(api, "if (!o.TryGetProperty(l.Slug, out var a) || a.ValueKind != JsonValueKind.Array || a.GetArrayLength() > 500)"));

        // ---- routes and menu ----
        Ok("eight-routes-registered",
            Has(host, "app.MapGet(\"/api/master\",")
            && Has(host, "app.MapGet(\"/api/master/{list}\",")
            && Has(host, "app.MapPost(\"/api/master/{list}\",")
            && Has(host, "app.MapPut(\"/api/master/{list}/{value_id}\",")
            && Has(host, "app.MapPost(\"/api/master/{list}/{value_id}/activate\",")
            && Has(host, "app.MapPost(\"/api/master/{list}/{value_id}/deactivate\",")
            && Has(host, "app.MapGet(\"/api/orgs/locations/{location_id}/supported-types\",")
            && Has(host, "app.MapPut(\"/api/orgs/locations/{location_id}/supported-types\","));
        Ok("menu-key-for-admin-roles", Has(nav, "if (who.MayReadLocations) screens.Add(\"master_tables\");"));

        // ---- storage ----
        Ok("eight-tables-all-force-row-security",
            Kinds.All(k => Has(sql, $"CREATE TABLE IF NOT EXISTS auth.{k} (") && Has(sql, $"CREATE TABLE IF NOT EXISTS auth.location_{k} (")
                && Has(sql, $"ALTER TABLE auth.{k} FORCE ROW LEVEL SECURITY;") && Has(sql, $"ALTER TABLE auth.location_{k} FORCE ROW LEVEL SECURITY;")));
        Ok("created-and-updated-dates-on-every-table", Count(sql, "created_at") >= 8 && Count(sql, "updated_at") >= 8);
        Ok("names-and-codes-are-unique-ignoring-case",
            Kinds.All(k => Has(sql, $"CREATE UNIQUE INDEX IF NOT EXISTS {k}_name_uq ON auth.{k} (lower(name));")
                && Has(sql, $"CREATE UNIQUE INDEX IF NOT EXISTS {k}_code_uq ON auth.{k} (lower(code)) WHERE code IS NOT NULL;")));
        Ok("nothing-is-ever-deleted",
            !Regex.IsMatch(sql, @"\bDELETE\s+FROM\b") && !Regex.IsMatch(sql, @"GRANT[^;]*\bDELETE\b") && !Has(sql, "TRUNCATE")
            && !Regex.IsMatch(Slice(kit, "DO $master_tables_own$", "$master_tables_own$;"), @"GRANT[^;]*\bDELETE\b"));
        var fns = new[]
        {
            "auth._master_table(text)",
            "auth.list_master_values(text)",
            "auth.add_master_value(text, text, text, text, text)",
            "auth.update_master_value(text, uuid, bigint, text, text, text, text)",
            "auth.set_master_value_active(text, uuid, bigint, boolean, text)",
            "auth._location_supported_version(uuid)",
            "auth.get_location_supported_types(uuid)",
            "auth.save_location_supported_types(uuid, bigint, jsonb, text)",
        };
        Ok("eight-functions-seven-security-definer-with-pinned-search-path",
            Count(sql, "CREATE OR REPLACE FUNCTION auth.") == 8
            && Count(sql, "SECURITY DEFINER\n  SET search_path = pg_catalog, auth\n") == 7);
        Ok("every-function-is-revoked-from-public", fns.All(f => Has(sql, "REVOKE ALL ON FUNCTION " + f + " FROM PUBLIC;")));
        Ok("kit-moves-every-function-to-the-definer-role", fns.All(f => Has(kit, "'" + f + "'")));
        const string Granted = "'GRANT EXECUTE ON FUNCTION auth.list_master_values(text), auth.add_master_value(text, text, text, text, text), auth.update_master_value(text, uuid, bigint, text, text, text, text), auth.set_master_value_active(text, uuid, bigint, boolean, text), auth.get_location_supported_types(uuid), auth.save_location_supported_types(uuid, bigint, jsonb, text) TO %I'";
        Ok("admin-api-executes-only-the-six-public-functions", Has(sql, Granted) && Has(kit, Granted));
        Ok("admin-api-has-no-table-grants",
            Has(sql, "EXECUTE format('REVOKE ALL ON TABLE auth.%I, auth.%I FROM %I', k, 'location_' || k, a);")
            && Has(kit, "EXECUTE format('REVOKE ALL ON TABLE auth.%I FROM %I', t, api);")
            && !Regex.IsMatch(sql, @"GRANT (SELECT|INSERT|UPDATE)[^;]*TO %I', [^r\n]*\ba\)"));
        Ok("list-name-is-whitelisted-in-the-database-too",
            Kinds.All(k => Has(Slice(sql, "CREATE OR REPLACE FUNCTION auth._master_table(", "\n$fn$;"), $"WHEN '{k}' THEN '{k}'"))
            && Count(sql, "t text := auth._master_table(p_kind);") == 4 && !Regex.IsMatch(sql, @"auth\.%I[^;]*,\s*p_kind\b"));
        var writers = new[] { "auth.add_master_value(", "auth.update_master_value(", "auth.set_master_value_active(" }
            .Select(f => Slice(sql, "CREATE OR REPLACE FUNCTION " + f, "\n$fn$;")).ToArray();
        Ok("list-write-functions-are-super-admin-only",
            writers.All(w => Has(w, "IF v_actor IS NULL OR NOT auth.actor_is_global() THEN") && !Has(w, "actor_can_partner")));
        var save = Slice(sql, "CREATE OR REPLACE FUNCTION auth.save_location_supported_types(", "\n$fn$;");
        Ok("location-write-function-allows-only-super-admin-and-the-partners-admin",
            Has(save, "AND (auth.actor_is_global() OR auth.actor_can_partner(l.partner_id))")
            && !Has(save, "actor_can_client") && !Has(save, "actor_has_location"));
        Ok("location-write-function-checks-everything-before-writing",
            Before(save, "'error', 'inactive_value'", "UPDATE auth.") && Before(save, "'error', 'unknown_value'", "INSERT INTO auth."));
        Ok("location-read-function-uses-the-view-scope",
            Has(Slice(sql, "CREATE OR REPLACE FUNCTION auth.get_location_supported_types(", "\n$fn$;"), "IF NOT auth._actor_views_location(p_location) THEN"));
        Ok("starting-values-are-loaded",
            new[] { "'Check'", "'Credit'", "'Debit'", "'ATM'", "'Personal'", "'Payroll'", "'Visa'", "'Mastercard'", "'American Express'", "'UnionPay'",
                    "'Driver''s License'", "'State ID'", "'Passport'", "'Government ID'" }.All(v => Has(sql, v)));

        // ---- migration is wired in ----
        Ok("migration-class-and-embedded-sql",
            File.Exists(Path.Combine(root, "src", "Auth.Data", "Migrations", "20261202120000_MasterTables.cs"))
            && Has(csproj, "<EmbeddedResource Include=\"Migrations\\MasterTables.sql\" />"));
        Ok("migrations-script-carries-it-after-location-options",
            Count(script, "'20261202120000_MasterTables'") == 3
            && Before(script, "'20261201120000_LocationOptionsActorName'", "'20261202120000_MasterTables'")
            && ScriptCarries(script, sql, "20261202120000_MasterTables"));

        // ---- shell ----
        Ok("shell-menu-and-routes",
            Has(shell, "{ id: \"master\", label: \"Master tables\", need: \"master_tables\", href: MASTER_DEFAULT_HASH },")
            && Has(shell, "if (!grant.includes(\"master_tables\")) return denied();")
            && Has(shell, "return MASTER_LISTS.some((l) => l.list === list) ? { nav: \"master\", view: \"master\", list } : { nav: \"\", view: \"denied\" };")
            && Has(shell, "return kind === \"locations\" ? { nav: kind, view: \"supported-types\", entity, kind, id: m[3] } : { nav: \"\", view: \"denied\" };"));
        Ok("location-submenu-links-it-only-with-the-screen-key",
            Has(shell, "{ id: \"supported-types\", label: \"Supported types\", need: \"location_options\", href: (id) => `#/locations/${id}/supported-types`, views: [\"supported-types\"] },"));
        Ok("pages-follow-the-servers-can-edit", Count(page, "const canEdit = state.can_edit === true;") == 2 && Count(page, "if (res.status === 403) return denied();") == 3);
        Ok("page-sends-if-match-on-change-status-and-selection",
            Has(page, "\"if-match\": '\"' + String(target.row_version) + '\"'")
            && Has(page, "headers: { \"if-match\": '\"' + String(item.row_version) + '\"' },")
            && Has(page, "\"if-match\": '\"' + String(state.row_version ?? 0) + '\"'"));
        Ok("page-has-no-delete", !Regex.IsMatch(page, "method: \"DELETE\""));

        // ---- mutants ----
        var m1 = post.Replace("        if (!who.IsSuper) throw Err(403, \"forbidden\");\n", "", StringComparison.Ordinal);
        Ok("mutant-super-admin-check-removed-caught", m1 != post && !SuperFirst(m1));
        var m2 = locPut.Replace("        if (!who.IsAdmin)\n", "        if (false)\n", StringComparison.Ordinal);
        Ok("mutant-role-class-check-removed-caught", m2 != locPut && !LocationPutRefusesFirst(m2));
        var m3 = locPut.Replace("        var loc = await LocationForOptionsAsync(who, c, tx, id);\n", "", StringComparison.Ordinal);
        Ok("mutant-scope-check-removed-caught", m3 != locPut && !Before(m3, "await LocationForOptionsAsync(who, c, tx, id);", "auth.save_location_supported_types("));

        Console.WriteLine($"master-tables-docs: pass={pass} fail={fail}");
        return fail == 0 ? 0 : 1;
    }

    /// <summary>The Super Admin check is the first statement: before the list name, the header, the body and the database.</summary>
    static bool SuperFirst(string handler)
    {
        var open = handler.IndexOf("=>\n    {\n", StringComparison.Ordinal);
        if (open < 0) return false;
        var body = handler[(open + "=>\n    {\n".Length)..].TrimStart('\n');
        // Comment lines may sit above it.
        var lines = body.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith("//", StringComparison.Ordinal));
        return lines.FirstOrDefault() == "if (!who.IsSuper) throw Err(403, \"forbidden\");";
    }

    /// <summary>The role-class refusal, with its audit row, comes before the body is read and before any other answer.</summary>
    static bool LocationPutRefusesFirst(string put)
    {
        var gate = put.IndexOf("if (!who.IsAdmin)", StringComparison.Ordinal);
        var audit = put.IndexOf("await WriteLevelDeniedAsync(who, ScreenLevels.LocationOptions, \"edit\", ScreenLevels.Edit);", StringComparison.Ordinal);
        var deny = put.IndexOf("throw Err(403, \"forbidden\");", StringComparison.Ordinal);
        var body = put.IndexOf("ReadObjectBodyAsync(ctx, who)", StringComparison.Ordinal);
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
