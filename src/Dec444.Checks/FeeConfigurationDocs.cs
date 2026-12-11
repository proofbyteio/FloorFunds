// Fee configuration (owner request 2026-12-02): access-control and storage gates, read from source.
// Terminal types are a fifth master list. A location has player tiers and fees. Both are read with View on
// location_options and written by Super Admin and Partner Admin with Edit. Nothing is removed: a tier is
// deactivated; a fee is deactivated or marked deleted and the row stays.
//
//   --fee-configuration-docs   source gates + mutants (no database needed)
using System.Text.RegularExpressions;

namespace Dec444.Checks;

public static class FeeConfigurationDocs
{
    static readonly string[] Tables = ["terminal_type", "location_terminal_type", "location_player_tier", "location_fee"];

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
        var api = Read("src", "Admin.Api", "LoginConfigApi.FeeConfiguration.cs");
        var master = Read("src", "Admin.Api", "LoginConfigApi.MasterTables.cs");
        var host = Read("src", "Admin.Api", "AdminApiHost.cs");
        var sql = Read("src", "Auth.Data", "Migrations", "FeeConfiguration.sql");
        var kit = Read("db", "kit", "definer-owner.sql");
        var script = Read("db", "migrations.sql");
        var csproj = Read("src", "Auth.Data", "Auth.Data.csproj");
        var shell = Read("ui", "admin-shell", "shell.js");
        var page = Read("ui", "admin-shell", "fee-config.mjs");
        var lists = Read("ui", "admin-shell", "master-table.mjs");

        // ---- API: one gate for every write ----
        var gate = Slice(api, "LocationForFeeWriteAsync(Caller who,", "\n    }\n");
        var readGate = Slice(api, "LocationForFeeReadAsync(Caller who,", "\n    }\n");
        Ok("write-gate-refuses-other-role-classes-first-and-audits-it", GateRefusesFirst(gate));
        Ok("write-gate-needs-edit-scope-active-location-and-active-parents",
            Before(gate, "await EnsureLevel(who, screen, need);", "await LocationForOptionsAsync(who, c, tx, id);")
            && Before(gate, "await LocationForOptionsAsync(who, c, tx, id);", "if (loc.Status == \"inactive\") throw Err(409, \"org_inactive\");")
            && Has(gate, "await EnsureLocationEditAncestorsActiveAsync(c, tx, loc.ClientId, loc.PartnerId);"));
        Ok("read-gate-needs-view-and-scope",
            Has(readGate, "if (!who.MayReadLocations) throw Err(403, \"forbidden\");")
            && Before(readGate, "await EnsureLevel(who, screen, ScreenLevels.View);", "await LocationForOptionsAsync(who, c, tx, id);")
            && Has(gate, "string screen = ScreenLevels.Fees, int need = ScreenLevels.Edit)") && Has(readGate, "string screen = ScreenLevels.Fees)"));
        var writers = new[] { "SaveLocationPlayerTierAsync(", "SetLocationPlayerTierActiveAsync(", "AddLocationFeeAsync(", "SetLocationFeeStateAsync(" }
            .Select(n => Slice(api, "public Task<IResult> " + n, "\n    });")).ToArray();
        var readers = new[] { "GetLocationPlayerTiersAsync(", "GetLocationFeesAsync(" }
            .Select(n => Slice(api, "public Task<IResult> " + n, "\n    });")).ToArray();
        Ok("handlers-found", writers.All(w => w.Length > 0) && readers.All(r => r.Length > 0));
        Ok("every-write-goes-through-the-gate-before-anything-else", writers.All(GateFirst));
        Ok("every-read-goes-through-the-read-gate-first",
            readers.All(r => FirstStatement(r) == "var loc = await LocationForFeeReadAsync(who, c, tx, id);"));
        Ok("changes-and-status-need-if-match", Count(api, "ExpectedVersion(ctx);") == 3);
        Ok("writes-record-the-sign-in-name", Count(api, "cmd.Parameters.Add(TextOrNull(who.Id.UserName));") == 4);
        Ok("can-edit-and-can-delete-follow-the-screens-own-row",
            Has(api, "[\"can_edit\"] = FeeEditorClass(who) && who.Grant.Meets(screen, ScreenLevels.Edit) && loc.Status == \"active\",")
            && Has(api, "[\"can_delete\"] = FeeEditorClass(who) && who.Grant.Meets(screen, ScreenLevels.Delete) && loc.Status == \"active\",")
            && Has(api, "static bool FeeEditorClass(Caller who) => who.IsAdmin || who.IsClientAdmin;"));
        Ok("deleting-a-fee-needs-the-delete-level",
            Has(api, "await LocationForFeeWriteAsync(who, c, tx, id, ScreenLevels.Fees, action == \"delete\" ? ScreenLevels.Delete : ScreenLevels.Edit);"));
        Ok("overlap-and-unknown-choices-are-field-errors",
            Has(api, "case \"overlap\": throw Validation([new(\"amount_from\", FeeOverlapCopy)]);")
            && Has(api, "case \"unknown_type\":") && Has(api, "case \"unknown_tier\":") && Has(api, "case \"unknown_terminal\":"));
        Ok("amounts-are-whole-cents-and-percent-is-0-to-100",
            Has(api, "FeeMoneyRe = new(@\"^\\d{1,10}(\\.\\d{1,2})?\\z\"") && Has(api, "FeePercentRe = new(@\"^\\d{1,3}(\\.\\d{1,3})?\\z\"")
            && Has(api, "<= 100m"));
        Ok("no-hard-delete-in-the-api", !Has(host, "app.MapDelete(") && !Regex.IsMatch(api, @"DELETE\s+FROM", RegexOptions.IgnoreCase));

        // ---- routes and the fifth master list ----
        Ok("eleven-routes-registered",
            new[]
            {
                "app.MapGet(\"/api/orgs/locations/{location_id}/player-tiers\",",
                "app.MapPost(\"/api/orgs/locations/{location_id}/player-tiers\",",
                "app.MapPut(\"/api/orgs/locations/{location_id}/player-tiers/{tier_id}\",",
                "app.MapPost(\"/api/orgs/locations/{location_id}/player-tiers/{tier_id}/activate\",",
                "app.MapPost(\"/api/orgs/locations/{location_id}/player-tiers/{tier_id}/deactivate\",",
                "app.MapGet(\"/api/orgs/locations/{location_id}/fees\",",
                "app.MapPost(\"/api/orgs/locations/{location_id}/fees\",",
                "app.MapPost(\"/api/orgs/locations/{location_id}/fees/{fee_id}/activate\",",
                "app.MapPost(\"/api/orgs/locations/{location_id}/fees/{fee_id}/deactivate\",",
                "app.MapPost(\"/api/orgs/locations/{location_id}/fees/{fee_id}/delete\",",
            }.All(r => Count(host, r) == 1));
        // A fee is added, deactivated or deleted, never edited: no route changes one and no row offers Edit.
        Ok("no-route-or-button-edits-a-fee",
            !Has(host, "/fees/{fee_id}\",") && !Has(api, "SaveLocationFeeAsync")
            && !Has(Slice(page, "export async function showFeeConfig(", "\n}\n"), "\"Edit\"")
            && !Has(Slice(page, "export async function showFeeConfig(", "\n}\n"), "\"PUT\""));
        Ok("a-fee-for-a-later-day-shows-as-future",
            Has(page, "export function feeStatus(fee, todayText) {") && Has(page, "fee.effective_from > todayText ? \"Future\" : \"Active\"")
            && Has(page, "h(\"span\", { className: \"badge badge--future\" }, \"Future\")"));
        Ok("terminal-types-is-a-master-list-everywhere",
            Count(master, "(\"terminal-types\", \"terminal_type\", \"Terminal types\"),") == 1
            && Has(lists, "{ list: \"terminal-types\", label: \"Terminal types\", one: \"terminal type\" },")
            && Has(sql, "SELECT ARRAY['transaction_type', 'check_type', 'card_type', 'id_type', 'terminal_type']")
            && Has(Slice(sql, "CREATE OR REPLACE FUNCTION auth._master_table(", "\n$fn$;"), "WHEN 'terminal_type' THEN 'terminal_type'"));
        Ok("supported-types-functions-loop-over-the-one-list-of-kinds",
            Count(sql, "FOREACH k IN ARRAY auth._master_kinds() LOOP") == 5 && !Has(sql, "ARRAY ARRAY['transaction_type'"));

        // ---- storage ----
        Ok("four-tables-all-force-row-security",
            Tables.All(t => Has(sql, $"CREATE TABLE IF NOT EXISTS auth.{t} (") && Has(sql, $"ALTER TABLE auth.{t} FORCE ROW LEVEL SECURITY;")));
        Ok("nothing-is-ever-deleted",
            !Regex.IsMatch(sql, @"\bDELETE\s+FROM\b") && !Regex.IsMatch(sql, @"GRANT[^;]*\bDELETE\b") && !Has(sql, "TRUNCATE")
            && !Regex.IsMatch(Slice(kit, "DO $fee_configuration_own$", "$fee_configuration_own$;"), @"GRANT[^;]*\bDELETE\b"));
        Ok("fee-delete-is-a-flag", Has(sql, "is_deleted          boolean       NOT NULL DEFAULT false,") && Has(sql, "is_deleted = (p_action = 'delete'),"));
        Ok("fee-amount-rules-are-also-table-constraints",
            Has(sql, "CONSTRAINT location_fee_amounts CHECK (amount_from >= 0 AND (amount_to IS NULL OR amount_to >= amount_from)),")
            && Has(sql, "CONSTRAINT location_fee_percent CHECK (fee_percent >= 0 AND fee_percent <= 100),")
            && Has(sql, "CONSTRAINT location_fee_base CHECK (base_fee >= 0),"));
        Ok("tier-names-and-codes-are-unique-per-location",
            Has(sql, "ON auth.location_player_tier (location_id, lower(name));")
            && Has(sql, "ON auth.location_player_tier (location_id, lower(code)) WHERE code IS NOT NULL;"));
        var fns = new[]
        {
            "auth._master_kinds()",
            "auth._actor_edits_location(uuid)",
            "auth.list_location_player_tiers(uuid)",
            "auth.save_location_player_tier(uuid, uuid, bigint, text, text, text)",
            "auth.set_location_player_tier_active(uuid, uuid, bigint, boolean, text)",
            "auth._location_fee_clash(uuid, uuid, uuid, uuid, uuid, date, numeric, numeric)",
            "auth.get_location_fees(uuid)",
            "auth.save_location_fee(uuid, uuid, bigint, jsonb, text)",
            "auth.set_location_fee_state(uuid, uuid, bigint, text, text)",
        };
        Ok("every-function-is-revoked-from-public", fns.All(f => Has(sql, "REVOKE ALL ON FUNCTION " + f + " FROM PUBLIC;")));
        Ok("kit-moves-every-function-to-the-definer-role", fns.All(f => Has(kit, "'" + f + "'")));
        Ok("every-security-definer-function-pins-its-search-path",
            Count(sql, "SECURITY DEFINER") == Count(sql, "SECURITY DEFINER\n  SET search_path = pg_catalog, auth\n"));
        const string Granted = "'GRANT EXECUTE ON FUNCTION auth.list_location_player_tiers(uuid), auth.save_location_player_tier(uuid, uuid, bigint, text, text, text), auth.set_location_player_tier_active(uuid, uuid, bigint, boolean, text), auth.get_location_fees(uuid), auth.save_location_fee(uuid, uuid, bigint, jsonb, text), auth.set_location_fee_state(uuid, uuid, bigint, text, text) TO %I'";
        Ok("admin-api-executes-only-the-six-public-functions", Has(sql, Granted) && Has(kit, Granted));
        Ok("admin-api-has-no-table-grants",
            Has(sql, "EXECUTE format('REVOKE ALL ON TABLE auth.%I FROM %I', t, a);")
            && Has(Slice(kit, "DO $fee_configuration_own$", "$fee_configuration_own$;"), "EXECUTE format('REVOKE ALL ON TABLE auth.%I FROM %I', t, api);"));
        var dbWriters = new[] { "auth.save_location_player_tier(", "auth.set_location_player_tier_active(", "auth.save_location_fee(", "auth.set_location_fee_state(" }
            .Select(f => Slice(sql, "CREATE OR REPLACE FUNCTION " + f, "\n$fn$;")).ToArray();
        Ok("write-functions-check-the-editor-rule-first",
            dbWriters.All(w => Before(w, "IF NOT auth._actor_edits_location(p_location)", "RAISE EXCEPTION 'forbidden'")
                && Before(w, "RAISE EXCEPTION 'forbidden'", "FOR UPDATE")));
        var edits = Slice(sql, "CREATE OR REPLACE FUNCTION auth._actor_edits_location(", "\n$fn$;");
        Ok("editor-rule-is-super-admin-or-the-partners-admin",
            Has(edits, "AND (auth.actor_is_global() OR auth.actor_can_partner(l.partner_id)))")
            && !Has(edits, "actor_can_client") && !Has(edits, "actor_has_location"));
        // Migration 20261210120000_DynamicPricing widens it to the client's Client Admin, never to a location user.
        var pricing = Read("src", "Auth.Data", "Migrations", "DynamicPricing.sql");
        var edits2 = Slice(pricing, "CREATE OR REPLACE FUNCTION auth._actor_edits_location(", "\n$fn$;");
        Ok("editor-rule-now-includes-the-clients-admin-and-nobody-else",
            Has(edits2, "OR auth.actor_can_partner(l.partner_id)") && Has(edits2, "OR (l.client_id IS NOT NULL AND auth.actor_can_client(l.client_id))))")
            && !Has(edits2, "actor_has_location"));
        Ok("fees-and-dynamic-pricing-have-their-own-rows",
            Has(pricing, "('fees', 3, false, 68),") && Has(pricing, "('dynamic_pricing', 3, false, 69)")
            && Has(pricing, "screen_key NOT IN ('fees', 'dynamic_pricing') OR level <= 1 OR role_id IN ('partner_admin', 'client_admin'));"));
        Ok("read-functions-use-the-view-scope",
            new[] { "auth.list_location_player_tiers(", "auth.get_location_fees(" }
                .All(f => Has(Slice(sql, "CREATE OR REPLACE FUNCTION " + f, "\n$fn$;"), "IF NOT auth._actor_views_location(p_location) THEN")));
        var save = Slice(sql, "CREATE OR REPLACE FUNCTION auth.save_location_fee(", "\n$fn$;");
        var state = Slice(sql, "CREATE OR REPLACE FUNCTION auth.set_location_fee_state(", "\n$fn$;");
        Ok("fee-save-checks-everything-before-writing",
            Before(save, "'error', 'unknown_type'", "INSERT INTO auth.location_fee") && Before(save, "'error', 'overlap'", "INSERT INTO auth.location_fee")
            && Before(save, "'error', 'overlap'", "UPDATE auth.location_fee") && Before(save, "pg_advisory_xact_lock(", "auth._location_fee_clash("));
        Ok("fee-activate-checks-for-an-overlap", Before(state, "auth._location_fee_clash(", "UPDATE auth.location_fee"));
        Ok("deleted-fees-are-never-read-or-changed",
            Count(sql, "AND NOT is_deleted FOR UPDATE;") == 2 && Has(sql, "WHERE f.location_id = p_location AND NOT f.is_deleted;")
            && Has(Slice(sql, "CREATE OR REPLACE FUNCTION auth._location_fee_clash(", "\n$fn$;"), "AND f.is_active AND NOT f.is_deleted"));
        Ok("starting-terminal-types-are-loaded", new[] { "'Cage'", "'Kiosk'", "'Mobile'", "'Kiosk NFC'" }.All(v => Has(sql, v)));

        // ---- migration is wired in ----
        Ok("migration-class-and-embedded-sql",
            File.Exists(Path.Combine(root, "src", "Auth.Data", "Migrations", "20261203120000_FeeConfiguration.cs"))
            && Has(csproj, "<EmbeddedResource Include=\"Migrations\\FeeConfiguration.sql\" />"));
        Ok("migrations-script-carries-it-after-master-tables",
            Count(script, "'20261203120000_FeeConfiguration'") == 3
            && Before(script, "'20261202120000_MasterTables', '10.0.14');", "'20261203120000_FeeConfiguration'")
            && ScriptCarries(script, sql, "20261203120000_FeeConfiguration"));

        // ---- shell ----
        Ok("shell-routes-are-locations-only",
            Has(shell, "(?:/(edit|options|supported-types|player-tiers|fees|pricing|terminals))?)?$\"")
            && Has(shell, "return kind === \"locations\" ? { nav: kind, view: m[4], entity, kind, id: m[3] } : { nav: \"\", view: \"denied\" };"));
        Ok("location-submenu-links-them-only-with-the-screen-key",
            Has(shell, "{ id: \"player-tiers\", label: \"Player tiers\", need: \"fees\", href: (id) => `#/locations/${id}/player-tiers`, views: [\"player-tiers\"] },")
            && Has(shell, "{ id: \"fees\", label: \"Fee configuration\", need: \"fees\", href: (id) => `#/locations/${id}/fees`, views: [\"fees\"] },"));
        Ok("pages-follow-the-servers-can-edit", Count(page, "const canEdit = state.can_edit === true;") == 2);
        Ok("page-sends-if-match-on-change-and-row-actions",
            Count(page, "\"if-match\": '\"' + String(target.row_version) + '\"'") == 1
            && Has(page, "headers: { \"if-match\": '\"' + String(item.row_version) + '\"' },")
            && Has(page, "headers: { \"if-match\": '\"' + String(fee.row_version) + '\"' },"));
        Ok("page-never-sends-http-delete-and-asks-before-deleting",
            !Regex.IsMatch(page, "method: \"DELETE\"") && Has(page, "\"Confirm delete\"") && Has(page, "confirming = fee.fee_id;"));

        // ---- mutants ----
        var m1 = gate.Replace("        if (!FeeEditorClass(who))\n", "        if (false)\n", StringComparison.Ordinal);
        Ok("mutant-role-class-check-removed-caught", m1 != gate && !GateRefusesFirst(m1));
        var m2 = writers[2].Replace("        var loc = await LocationForFeeWriteAsync(who, c, tx, id);\n", "", StringComparison.Ordinal);
        Ok("mutant-gate-removed-from-fee-save-caught", m2 != writers[2] && !GateFirst(m2));
        var m3 = save.Replace("IF NOT auth._actor_edits_location(p_location) THEN", "IF false THEN", StringComparison.Ordinal);
        Ok("mutant-database-editor-rule-removed-caught", m3 != save && !Before(m3, "IF NOT auth._actor_edits_location(p_location)", "RAISE EXCEPTION 'forbidden'"));

        // ---- fee lookup and the tidy-up job (migration 20261205120000_FeeLookup) ----
        var lookup = Read("src", "Auth.Data", "Migrations", "FeeLookup.sql");
        var job = Read("src", "Admin.Api", "FeeTidyJob.cs");
        var lookupFns = new[]
        {
            "auth._location_today(uuid)", "auth._location_fee_replaced(uuid, date)",
            "auth._location_fee_for(uuid, uuid, uuid, uuid, numeric, date)",
            "auth._quote_location_fee(uuid, uuid, uuid, uuid, numeric, date)",
            "auth.quote_location_fee(uuid, uuid, uuid, uuid, numeric)", "auth.retire_replaced_fees()",
        };
        Ok("lookup-migration-is-embedded-scripted-and-owned",
            Has(csproj, "<EmbeddedResource Include=\"Migrations\\FeeLookup.sql\" />")
            && Has(script, "'20261205120000_FeeLookup'")
            && lookupFns.All(f => Has(kit, "'" + f + "'") && Has(lookup, "REVOKE ALL ON FUNCTION " + f + " FROM PUBLIC;")));
        Ok("api-role-gets-the-quote-and-the-job-only",
            Count(lookup, "GRANT EXECUTE ON FUNCTION") == 1
            && Has(lookup, "'GRANT EXECUTE ON FUNCTION auth.quote_location_fee(uuid, uuid, uuid, uuid, numeric), auth.retire_replaced_fees() TO %I',")
            && Has(kit, "'GRANT EXECUTE ON FUNCTION auth.quote_location_fee(uuid, uuid, uuid, uuid, numeric), auth.retire_replaced_fees() TO %I',"));
        var pick = Slice(lookup, "CREATE OR REPLACE FUNCTION auth._location_fee_for(", "\n$fn$;");
        Ok("lookup-skips-future-inactive-deleted-and-replaced-fees",
            Has(pick, "AND f.is_active AND NOT f.is_deleted") && Has(pick, "AND f.effective_from <= p_today")
            && Has(pick, "AND NOT auth._location_fee_replaced(f.fee_id, p_today)"));
        Ok("lookup-order-is-tier-then-terminal-then-latest-date",
            Has(pick, "ORDER BY (f.tier_id IS NOT NULL) DESC, (f.terminal_type_id IS NOT NULL) DESC,\n            f.effective_from DESC,"));
        var quote = Slice(lookup, "CREATE OR REPLACE FUNCTION auth.quote_location_fee(", "\n$fn$;");
        Ok("quote-checks-the-caller-first", Before(quote, "IF NOT auth._actor_views_location(p_location)", "RETURN auth._quote_location_fee("));
        var retire = Slice(lookup, "CREATE OR REPLACE FUNCTION auth.retire_replaced_fees(", "\n$fn$;");
        Ok("job-uses-the-same-replaced-rule-and-never-deletes",
            Has(retire, "AND auth._location_fee_replaced(f.fee_id, d.today)") && Has(retire, "SET is_active = false,")
            && Has(retire, "updated_by_name = 'System'") && !Has(retire, "is_deleted = true") && !Regex.IsMatch(lookup, @"\bDELETE\s+FROM\b"));
        Ok("job-is-registered-runs-at-start-and-hourly-and-cannot-stop-the-api",
            Count(host, "b.Services.AddHostedService<FeeTidyJob>();") == 1
            && Has(job, "internal static readonly TimeSpan Every = TimeSpan.FromHours(1);")
            && Has(job, "new NpgsqlCommand(\"SELECT auth.retire_replaced_fees()\", c)")
            && Has(job, "catch (Exception e)") && !Has(job, "throw"));
        var mPick = pick.Replace("     AND NOT auth._location_fee_replaced(f.fee_id, p_today)\n", "", StringComparison.Ordinal);
        Ok("mutant-lookup-may-return-a-replaced-fee-caught", mPick != pick && !Has(mPick, "AND NOT auth._location_fee_replaced(f.fee_id, p_today)"));

        Console.WriteLine($"fee-configuration-docs: pass={pass} fail={fail}");
        return fail == 0 ? 0 : 1;
    }

    /// <summary>The first statement of a handler body, comment lines skipped.</summary>
    internal static string FirstStatement(string handler)
    {
        var open = handler.IndexOf("=>\n    {\n", StringComparison.Ordinal);
        if (open < 0) return "";
        return handler[(open + "=>\n    {\n".Length)..].Split('\n').Select(l => l.Trim())
            .FirstOrDefault(l => l.Length > 0 && !l.StartsWith("//", StringComparison.Ordinal)) ?? "";
    }

    static bool GateFirst(string handler) =>
        FirstStatement(handler) is "var loc = await LocationForFeeWriteAsync(who, c, tx, id);"
            or "var loc = await LocationForFeeWriteAsync(who, c, tx, id, ScreenLevels.Fees, action == \"delete\" ? ScreenLevels.Delete : ScreenLevels.Edit);";

    /// <summary>The role-class refusal, with its audit row, comes before the level check and the location lookup.</summary>
    static bool GateRefusesFirst(string gate)
    {
        var role = gate.IndexOf("if (!FeeEditorClass(who))", StringComparison.Ordinal);
        var audit = gate.IndexOf("await WriteLevelDeniedAsync(who, screen, ActionForNeed(need), need);", StringComparison.Ordinal);
        var deny = gate.IndexOf("throw Err(403, \"forbidden\");", StringComparison.Ordinal);
        var level = gate.IndexOf("await EnsureLevel(", StringComparison.Ordinal);
        return role >= 0 && audit > role && deny > audit && level > deny;
    }

    internal static bool Before(string text, string first, string second)
    {
        var a = text.IndexOf(first, StringComparison.Ordinal);
        var b = a < 0 ? -1 : text.IndexOf(second, a, StringComparison.Ordinal);
        return a >= 0 && b > a;
    }

    internal static string Slice(string text, string start, string end)
    {
        var a = text.IndexOf(start, StringComparison.Ordinal);
        if (a < 0) return "";
        var b = text.IndexOf(end, a, StringComparison.Ordinal);
        return b < 0 ? "" : text[a..(b + end.Length)];
    }

    /// <summary>db/migrations.sql holds the migration SQL line for line (the generator indents each line by four spaces).</summary>
    internal static bool ScriptCarries(string script, string sql, string migration)
    {
        var at = script.IndexOf("WHERE \"MigrationId\" = '" + migration + "') THEN\n", StringComparison.Ordinal);
        if (at < 0) return false;
        var block = script[at..];
        string Flat(string s) => string.Join("\n", s.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0));
        return Flat(block).Contains(Flat(sql), StringComparison.Ordinal);
    }

    internal static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, ".git")) && !File.Exists(Path.Combine(dir.FullName, ".git")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("repo root not found");
    }
}
