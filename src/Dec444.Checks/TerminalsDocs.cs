// Terminals (owner request 2026-12-10): access-control and storage gates, read from source.
// A location has terminals: a name, an identifier used once across the whole system, a terminal type and
// a processor per service. Reading needs View on the terminals row; adding, changing, deactivating and
// activating need Edit. Only Super Admin, Partner Admin and Client Admin may hold Edit. Nothing is removed:
// a terminal is deactivated. Processors are a master list a Super Admin keeps, not selected per location.
//
//   --terminals-docs   source gates (no database needed)
using System.Text.RegularExpressions;

namespace Dec444.Checks;

public static class TerminalsDocs
{
    const string WriteGate = "var loc = await LocationForFeeWriteAsync(who, c, tx, id, ScreenLevels.Terminals, ScreenLevels.Edit);";
    const string ReadGate = "var loc = await LocationForFeeReadAsync(who, c, tx, id, ScreenLevels.Terminals);";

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
        static string Slice(string text, string start, string end) => FeeConfigurationDocs.Slice(text, start, end);
        static bool Before(string text, string first, string second) => FeeConfigurationDocs.Before(text, first, second);
        static string First(string handler) => FeeConfigurationDocs.FirstStatement(handler);

        var root = FeeConfigurationDocs.RepoRoot();
        string Read(params string[] parts) => ApiSource.ReadLf(Path.Combine([root, .. parts]));
        var api = Read("src", "Admin.Api", "LoginConfigApi.Terminals.cs");
        var master = Read("src", "Admin.Api", "LoginConfigApi.MasterTables.cs");
        var roles = Read("src", "Admin.Api", "LoginConfigApi.Roles.cs");
        var nav = Read("src", "Admin.Api", "LoginConfigApi.Nav.cs");
        var levels = Read("src", "Admin.Api", "ScreenLevels.cs");
        var host = Read("src", "Admin.Api", "AdminApiHost.cs");
        var sql = Read("src", "Auth.Data", "Migrations", "Terminals.sql");
        var migration = Read("src", "Auth.Data", "Migrations", "20261211120000_Terminals.cs");
        var kit = Read("db", "kit", "definer-owner.sql");
        var script = Read("db", "migrations.sql");
        var csproj = Read("src", "Auth.Data", "Auth.Data.csproj");
        var schema = Read("contract", "audit-events.schema.json");
        var shell = Read("ui", "admin-shell", "shell.js");
        var page = Read("ui", "admin-shell", "terminals.mjs");
        var lists = Read("ui", "admin-shell", "master-table.mjs");
        var grid = Read("ui", "admin-shell", "roles-grid.mjs");

        // ---- API: every handler goes through a gate on the terminals row first ----
        string Handler(string name) => Slice(api, "public Task<IResult> " + name, "\n    });");
        var get = Handler("GetLocationTerminalsAsync(");
        var save = Handler("SaveLocationTerminalAsync(");
        var set = Handler("SetLocationTerminalActiveAsync(");
        Ok("handlers-found", new[] { get, save, set }.All(h => h.Length > 0));
        Ok("reading-terminals-needs-view-on-its-own-row", First(get) == ReadGate && !Has(get, "LocationForFeeWriteAsync"));
        Ok("saving-needs-edit-before-the-body-is-read", First(save) == WriteGate && Before(save, WriteGate, "await ReadObjectBodyAsync(ctx, who);"));
        Ok("activate-and-deactivate-need-edit", First(set) == WriteGate);
        Ok("the-gates-are-the-fee-gates-with-this-screens-key",
            Has(levels, "public const string Terminals = \"terminals\";") && Has(levels, "Users, Fees, DynamicPricing, Terminals,"));
        Ok("can-edit-is-read-from-this-screens-row-and-no-delete-is-offered",
            Has(api, "var view = LocationHeader(who, loc, ScreenLevels.Terminals);") && Has(api, "view.Remove(\"can_delete\");"));
        Ok("a-change-needs-if-match-and-a-real-terminal-id",
            Has(save, "expected = ExpectedVersion(ctx);") && Has(save, "if (ParseId(terminal) is not { } g || g == Guid.Empty) throw Err(404, \"not_found\");")
            && Has(set, "var expected = ExpectedVersion(ctx);") && Has(set, "if (ParseId(terminal) is not { } terminalId || terminalId == Guid.Empty) throw Err(404, \"not_found\");"));
        Ok("writes-record-the-sign-in-name", Count(api, "cmd.Parameters.Add(TextOrNull(who.Id.UserName));") == 2);
        Ok("a-refused-write-is-rolled-back-before-the-error", Count(api, "if (result[\"error\"] is not null) { await tx.RollbackAsync(); ThrowOnTerminalError(result); }") == 2);
        Ok("taken-names-identifiers-and-unknown-choices-are-field-errors",
            new[] { "name_taken", "identifier_taken", "unknown_terminal_type" }.All(e => Has(api, "case \"" + e + "\": throw Validation(["))
            && Has(api, "case \"unknown_processor\":") && Has(api, "TerminalIdentifierTakenCopy"));
        Ok("the-identifier-has-one-shape-on-both-sides",
            Has(api, "new(@\"^[A-Za-z0-9][A-Za-z0-9_-]{0,39}\\z\"") && Has(page, "const IDENTIFIER_RE = /^[A-Za-z0-9][A-Za-z0-9_-]{0,39}$/;")
            && Has(sql, "CONSTRAINT terminal_identifier_format CHECK (terminal_identifier ~ '^[A-Za-z0-9][A-Za-z0-9_-]{0,39}$'),"));
        Ok("an-id-needs-its-processor-on-every-side",
            Has(api, "else if (t.Length > 0 && processor is null && !processorRefused)") && Has(page, "else if (value && !processor)")
            && Has(sql, "CONSTRAINT terminal_ids_need_processor CHECK ("));
        Ok("four-services-credit-debit-check-atm",
            Has(api, "(\"credit\", \"credit\", [\"tid\", \"mid\"]),") && Has(api, "(\"atm\", \"ATM\", [\"tid\"]),")
            && new[] { "credit", "debit", "check", "atm" }.All(s => Has(sql, s + "_processor_id") && Has(page, "prefix: \"" + s + "\"")));
        Ok("no-hard-delete-in-the-api", !Has(host, "app.MapDelete(") && !Regex.IsMatch(api, @"DELETE\s+FROM", RegexOptions.IgnoreCase));

        // ---- routes: read, add, change, activate, deactivate. Nothing deletes a terminal. ----
        Ok("five-routes-registered",
            new[]
            {
                "app.MapGet(\"/api/orgs/locations/{location_id}/terminals\",",
                "app.MapPost(\"/api/orgs/locations/{location_id}/terminals\",",
                "app.MapPut(\"/api/orgs/locations/{location_id}/terminals/{terminal_id}\",",
                "app.MapPost(\"/api/orgs/locations/{location_id}/terminals/{terminal_id}/activate\",",
                "app.MapPost(\"/api/orgs/locations/{location_id}/terminals/{terminal_id}/deactivate\",",
            }.All(r => Count(host, r) == 1) && Count(host, "/terminals") == 5);

        // ---- who may hold Edit ----
        Ok("only-partner-admin-and-client-admin-may-hold-more-than-view",
            Has(sql, "screen_key NOT IN ('fees', 'dynamic_pricing', 'terminals') OR level <= 1 OR role_id IN ('partner_admin', 'client_admin'));")
            && Has(roles, "foreach (var key in new[] { ScreenLevels.Fees, ScreenLevels.DynamicPricing, ScreenLevels.Terminals })")
            && Has(roles, "fees_edit_admin_roles_only"));
        Ok("the-screen-row-has-two-levels-and-admins-start-with-edit",
            Has(sql, "('terminals', 2, false, 70)")
            && Has(sql, "SELECT rp.role_id, 'terminals', CASE WHEN rp.role_id IN ('partner_admin', 'client_admin') THEN 2 ELSE 1 END"));
        Ok("nav-offers-the-screen-only-with-view",
            Has(nav, "if (who.MayReadLocations && who.Grant.Meets(ScreenLevels.Terminals, ScreenLevels.View)) screens.Add(\"terminals\");"));
        Ok("audit-schema-knows-the-screen", Count(schema, "\"fees\", \"dynamic_pricing\", \"terminals\", \"roles\"]") == 2);

        // ---- storage ----
        Ok("both-tables-force-row-security",
            new[] { "processor", "terminal" }.All(t =>
                Has(sql, "CREATE TABLE IF NOT EXISTS auth." + t + " (")
                && Has(sql, "ALTER TABLE auth." + t + " ENABLE ROW LEVEL SECURITY;") && Has(sql, "ALTER TABLE auth." + t + " FORCE ROW LEVEL SECURITY;")));
        var own = Slice(kit, "DO $terminals_own$", "$terminals_own$;");
        Ok("nothing-is-ever-deleted",
            !Regex.IsMatch(sql, @"\bDELETE\s+FROM\b") && !Regex.IsMatch(sql, @"GRANT[^;]*\bDELETE\b") && !Has(sql, "TRUNCATE") && !Has(sql, "is_deleted")
            && own.Length > 0 && !Regex.IsMatch(own, @"GRANT[^;]*\bDELETE\b"));
        Ok("the-identifier-is-unique-across-every-location",
            Has(sql, "CREATE UNIQUE INDEX IF NOT EXISTS terminal_identifier_uq ON auth.terminal (lower(terminal_identifier));")
            && Has(sql, "WHERE lower(terminal_identifier) = lower(v_ident) AND terminal_id <> v_id) THEN\n    RETURN jsonb_build_object('error', 'identifier_taken');"));
        Ok("the-name-is-unique-in-its-location",
            Has(sql, "CREATE UNIQUE INDEX IF NOT EXISTS terminal_location_name_uq ON auth.terminal (location_id, lower(name));"));
        Ok("a-terminal-belongs-to-a-location-and-repeats-no-partner-or-client",
            Has(sql, "CONSTRAINT terminal_location_fk FOREIGN KEY (location_id) REFERENCES auth.location (location_id) ON DELETE RESTRICT,")
            && !Has(Slice(sql, "CREATE TABLE IF NOT EXISTS auth.terminal (", ");\n"), "partner_id") && !Has(Slice(sql, "CREATE TABLE IF NOT EXISTS auth.terminal (", ");\n"), "client_id"));
        Ok("a-new-type-must-be-supported-and-a-new-processor-active",
            Has(sql, "IF r.terminal_type_id IS DISTINCT FROM v_type AND NOT EXISTS (")
            && Has(sql, "JOIN auth.location_terminal_type s ON s.value_id = m.value_id AND s.location_id = p_location AND s.is_selected\n     WHERE m.value_id = v_type AND m.is_active) THEN")
            && Has(sql, "IF v_new IS NOT NULL AND v_new IS DISTINCT FROM v_old AND NOT EXISTS ("));
        Ok("a-terminal-of-another-location-is-not-found",
            Has(sql, "SELECT * INTO r FROM auth.terminal WHERE terminal_id = p_terminal AND location_id = p_location FOR UPDATE;")
            && Has(sql, "WHERE terminal_id = p_terminal AND location_id = p_location FOR UPDATE;\n  IF v_ver IS NULL THEN"));
        Ok("reads-check-view-scope-and-writes-check-edit-scope",
            Count(sql, "IF NOT auth._actor_views_location(p_location) THEN") == 1 && Count(sql, "IF NOT auth._actor_edits_location(p_location)") == 2);
        var fns = new[]
        {
            "auth._master_table(text)",
            "auth.get_location_terminals(uuid)",
            "auth.save_location_terminal(uuid, uuid, bigint, jsonb, text)",
            "auth.set_location_terminal_active(uuid, uuid, bigint, boolean, text)",
        };
        Ok("every-function-is-revoked-from-public", fns.All(f => Has(sql, "REVOKE ALL ON FUNCTION " + f + " FROM PUBLIC;")));
        Ok("kit-moves-every-function-to-the-definer-role", fns.All(f => Has(own, "'" + f + "'")) && Has(own, "EXECUTE format('ALTER FUNCTION %s OWNER TO %I', fn, r);"));
        Ok("every-security-definer-function-pins-its-search-path",
            Count(sql, "SECURITY DEFINER") == Count(sql, "SECURITY DEFINER\n  SET search_path = pg_catalog, auth\n") && Count(sql, "SECURITY DEFINER") == 3);
        Ok("admin-api-executes-the-three-functions-and-holds-no-table-grant",
            Count(sql, "GRANT EXECUTE ON FUNCTION") == 1 && Count(own, "GRANT EXECUTE ON FUNCTION") == 1
            && fns[1..].All(f => Has(Slice(sql, "'GRANT EXECUTE ON FUNCTION", " TO %I',"), f) && Has(Slice(own, "'GRANT EXECUTE ON FUNCTION", " TO %I', api);"), f))
            && Has(sql, "EXECUTE format('REVOKE ALL ON TABLE auth.processor, auth.terminal FROM %I', a);")
            && Has(own, "EXECUTE format('REVOKE ALL ON TABLE auth.processor, auth.terminal FROM %I', api);"));
        Ok("migration-is-registered-and-in-the-script",
            Has(csproj, "<EmbeddedResource Include=\"Migrations\\Terminals.sql\" />") && Has(migration, "[Migration(\"20261211120000_Terminals\")]")
            && Count(script, "'20261211120000_Terminals'") == 3 && FeeConfigurationDocs.ScriptCarries(script, sql, "20261211120000_Terminals"));
        Ok("down-removes-what-up-added",
            Has(migration, "DROP TABLE IF EXISTS auth.terminal;") && Has(migration, "DROP TABLE IF EXISTS auth.processor;")
            && Has(migration, "DELETE FROM auth.screen WHERE screen_key = 'terminals';")
            && Has(migration, "screen_key NOT IN ('fees', 'dynamic_pricing') OR level <= 1"));

        // ---- processors: a master list, not a per-location selection ----
        Ok("processors-are-a-master-list-read-through-the-master-functions",
            Has(sql, "    WHEN 'processor' THEN 'processor'\n") && Has(master, "ProcessorList = (\"processors\", \"processor\", \"Processors\");")
            && Has(master, "if (slug == ProcessorList.Slug) return ProcessorList;") && Has(master, "MasterLists.Append(ProcessorList)"));
        Ok("processors-are-not-selected-per-location",
            !Has(sql, "FUNCTION auth._master_kinds") && !Has(sql, "location_processor")
            && !Has(Slice(master, "MasterLists =", "];"), "processor") && Has(lists, "{ list: \"processors\", label: \"Processors\", one: \"processor\" },"));

        // ---- shell ----
        Ok("shell-route-and-submenu",
            Has(shell, "(?:/(edit|options|supported-types|player-tiers|fees|pricing|terminals))?)?$\"")
            && Has(shell, "{ id: \"terminals\", label: \"Terminals\", need: \"terminals\", href: (id) => `#/locations/${id}/terminals`, views: [\"terminals\"] },")
            && Has(shell, "if (r.view === \"terminals\") {\n    return showTerminals({ main, api, id: r.id, denied, setCrumbs, setViewOnlyChrome });"));
        Ok("page-hides-the-form-and-actions-without-edit",
            Has(page, "const canEdit = state.can_edit === true;") && Has(page, "if (canEdit) main.append(form, bar);") && Has(page, "if (canEdit) {\n        const td = h(\"td\", { className: \"mt-actions\" });"));
        Ok("page-offers-edit-and-deactivate-and-never-delete",
            Has(page, "\"Edit\");") && Has(page, "item.is_active ? \"Deactivate\" : \"Activate\"") && !Regex.IsMatch(page, @"""Delete|method: ""DELETE""", RegexOptions.IgnoreCase));
        Ok("page-sends-the-row-version-on-every-change", Count(page, "\"if-match\": '\"' + String(") == 2);
        Ok("roles-grid-names-the-row-and-keeps-other-roles-to-view",
            Has(grid, "    terminals: \"Terminals\",\n") && Has(grid, "s.screen_key === \"dynamic_pricing\" || s.screen_key === \"terminals\")"));

        Console.WriteLine($"\nterminals docs: pass={pass} fail={fail}");
        return fail == 0 ? 0 : 1;
    }
}
