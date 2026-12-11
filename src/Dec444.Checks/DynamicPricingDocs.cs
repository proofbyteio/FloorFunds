// Dynamic pricing (owner request 2026-12-06): access-control, pricing and storage gates, read from source.
// A location has pricing rules that change the fee from Fee configuration for a time. Reading and testing a
// price need View on the dynamic_pricing row; adding and deactivating need Edit; deleting needs Delete. Only
// Super Admin, Partner Admin and Client Admin may hold more than View. A rule is added, never changed, and
// never removed: Delete marks the row. One rule applies at a time and the fee never passes its maximum.
//
//   --dynamic-pricing-docs   source gates + mutants (no database needed)
using System.Text.RegularExpressions;

namespace Dec444.Checks;

public static class DynamicPricingDocs
{
    const string WriteGateEdit = "var loc = await LocationForFeeWriteAsync(who, c, tx, id, ScreenLevels.DynamicPricing, ScreenLevels.Edit);";
    const string WriteGateState = "var loc = await LocationForFeeWriteAsync(who, c, tx, id, ScreenLevels.DynamicPricing, action == \"delete\" ? ScreenLevels.Delete : ScreenLevels.Edit);";
    const string ReadGate = "var loc = await LocationForFeeReadAsync(who, c, tx, id, ScreenLevels.DynamicPricing);";
    const string LiveOnly = "     AND r.is_active AND NOT r.is_deleted\n";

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
        var api = Read("src", "Admin.Api", "LoginConfigApi.DynamicPricing.cs");
        var fees = Read("src", "Admin.Api", "LoginConfigApi.FeeConfiguration.cs");
        var roles = Read("src", "Admin.Api", "LoginConfigApi.Roles.cs");
        var nav = Read("src", "Admin.Api", "LoginConfigApi.Nav.cs");
        var levels = Read("src", "Admin.Api", "ScreenLevels.cs");
        var host = Read("src", "Admin.Api", "AdminApiHost.cs");
        var sql = Read("src", "Auth.Data", "Migrations", "DynamicPricing.sql");
        var kit = Read("db", "kit", "definer-owner.sql");
        var script = Read("db", "migrations.sql");
        var csproj = Read("src", "Auth.Data", "Auth.Data.csproj");
        var shell = Read("ui", "admin-shell", "shell.js");
        var page = Read("ui", "admin-shell", "dynamic-pricing.mjs");
        var grid = Read("ui", "admin-shell", "roles-grid.mjs");

        // ---- API: every handler goes through a gate on the dynamic_pricing row first ----
        string Handler(string name) => Slice(api, "public Task<IResult> " + name, "\n    });");
        var get = Handler("GetLocationPricingRulesAsync(");
        var add = Handler("AddLocationPricingRuleAsync(");
        var set = Handler("SetLocationPricingRuleStateAsync(");
        var test = Handler("TestLocationPriceAsync(");
        Ok("handlers-found", new[] { get, add, set, test }.All(h => h.Length > 0));
        Ok("reading-the-rules-needs-view-on-its-own-row", First(get) == ReadGate);
        Ok("testing-a-price-needs-view-and-writes-nothing",
            First(test) == ReadGate && !Has(test, "LocationForFeeWriteAsync") && Has(test, "SELECT auth.test_location_price($1, $2, $3, $4, $5, $6)::text"));
        Ok("adding-a-rule-needs-edit-before-the-body-is-read", First(add) == WriteGateEdit && Before(add, WriteGateEdit, "await ReadObjectBodyAsync(ctx, who);"));
        Ok("deactivate-needs-edit-and-delete-needs-delete", First(set) == WriteGateState);
        Ok("the-gates-are-the-fee-gates-with-this-screens-key",
            Has(fees, "string screen = ScreenLevels.Fees, int need = ScreenLevels.Edit)") && Has(fees, "string screen = ScreenLevels.Fees)")
            && Has(fees, "if (!FeeEditorClass(who))") && Has(fees, "static bool FeeEditorClass(Caller who) => who.IsAdmin || who.IsClientAdmin;")
            && Has(levels, "public const string DynamicPricing = \"dynamic_pricing\";"));
        Ok("can-edit-and-can-delete-are-read-from-this-screens-row", Has(api, "var view = LocationHeader(who, loc, ScreenLevels.DynamicPricing);"));
        Ok("state-change-needs-if-match-and-a-real-rule-id",
            Has(set, "var expected = ExpectedVersion(ctx);") && Has(set, "if (ParseId(rule) is not { } ruleId || ruleId == Guid.Empty) throw Err(404, \"not_found\");"));
        Ok("writes-record-the-sign-in-name", Count(api, "cmd.Parameters.Add(TextOrNull(who.Id.UserName));") == 2);
        Ok("a-refused-write-is-rolled-back-before-the-error", Count(api, "if (result[\"error\"] is not null) { await tx.RollbackAsync(); ThrowOnPricingRuleError(result,") == 2);
        Ok("overlap-and-unknown-choices-are-field-errors",
            Has(api, "case \"overlap\":") && Has(api, "RuleOverlapCopy + (other is null ? \".\" : \": \" + other + \".\")")
            && new[] { "unknown_type", "unknown_tier", "unknown_terminal", "past_date", "past_event" }.All(e => Has(api, "case \"" + e + "\": throw Validation([")));
        Ok("a-rule-that-lowers-is-stored-negative-within-limits",
            Has(api, "var limit = direction == \"lower\" ? 100m : 1000m;") && Has(api, "if (value is not null && direction == \"lower\") value = -value;")
            && Has(api, "if (kind is not (\"weekly\" or \"event\"))") && Has(api, "if (effect is not (\"percent\" or \"amount\" or \"fixed\"))"));
        Ok("weekly-times-are-one-day-and-events-end-after-they-start",
            Has(api, "if (start is not null && end is not null && end <= start)") && Has(api, "string.CompareOrdinal(endsAt, startsAt) <= 0")
            && Has(api, "day is >= 0 and <= 6"));
        Ok("no-hard-delete-in-the-api", !Has(host, "app.MapDelete(") && !Regex.IsMatch(api, @"DELETE\s+FROM", RegexOptions.IgnoreCase));

        // ---- routes: add, test, deactivate, delete. Nothing edits a rule. ----
        Ok("five-routes-registered",
            new[]
            {
                "app.MapGet(\"/api/orgs/locations/{location_id}/pricing-rules\",",
                "app.MapPost(\"/api/orgs/locations/{location_id}/pricing-rules\",",
                "app.MapPost(\"/api/orgs/locations/{location_id}/pricing-rules/test\",",
                "app.MapPost(\"/api/orgs/locations/{location_id}/pricing-rules/{rule_id}/deactivate\",",
                "app.MapPost(\"/api/orgs/locations/{location_id}/pricing-rules/{rule_id}/delete\",",
            }.All(r => Count(host, r) == 1) && Count(host, "/pricing-rules") == 5);
        Ok("no-route-edits-or-reactivates-a-rule",
            !Has(host, "/pricing-rules/{rule_id}\",") && !Has(host, "/pricing-rules/{rule_id}/activate") && !Has(host, "app.MapPut(\"/api/orgs/locations/{location_id}/pricing-rules"));

        // ---- who may hold more than View ----
        Ok("only-partner-admin-and-client-admin-may-hold-more-than-view",
            Has(sql, "screen_key NOT IN ('fees', 'dynamic_pricing') OR level <= 1 OR role_id IN ('partner_admin', 'client_admin'));")
            && Has(roles, "fees_edit_admin_roles_only"));
        Ok("the-screen-row-exists-with-three-levels-and-starts-from-fees",
            Has(sql, "('dynamic_pricing', 3, false, 69)") && Has(sql, "SELECT rp.role_id, 'dynamic_pricing', rp.level\n  FROM auth.role_permission rp\n WHERE rp.screen_key = 'fees'"));
        Ok("nav-offers-the-screen-only-with-view",
            Has(nav, "if (who.MayReadLocations && who.Grant.Meets(ScreenLevels.DynamicPricing, ScreenLevels.View)) screens.Add(\"dynamic_pricing\");"));

        // ---- storage ----
        Ok("table-forces-row-security",
            Has(sql, "CREATE TABLE IF NOT EXISTS auth.location_pricing_rule (")
            && Has(sql, "ALTER TABLE auth.location_pricing_rule ENABLE ROW LEVEL SECURITY;") && Has(sql, "ALTER TABLE auth.location_pricing_rule FORCE ROW LEVEL SECURITY;"));
        var own = Slice(kit, "DO $dynamic_pricing_own$", "$dynamic_pricing_own$;");
        Ok("nothing-is-ever-deleted",
            !Regex.IsMatch(sql, @"\bDELETE\s+FROM\b") && !Regex.IsMatch(sql, @"GRANT[^;]*\bDELETE\b") && !Has(sql, "TRUNCATE")
            && own.Length > 0 && !Regex.IsMatch(own, @"GRANT[^;]*\bDELETE\b"));
        Ok("delete-is-a-flag", Has(sql, "is_deleted          boolean       NOT NULL DEFAULT false,") && Has(sql, "is_deleted = (p_action = 'delete'),"));
        Ok("rule-shape-is-also-a-table-constraint",
            Has(sql, "CONSTRAINT location_pricing_rule_kind CHECK (kind IN ('weekly', 'event')),")
            && Has(sql, "AND start_minute BETWEEN 0 AND 1439 AND end_minute BETWEEN 1 AND 1440 AND end_minute > start_minute")
            && Has(sql, "starts_at IS NOT NULL AND ends_at IS NOT NULL AND ends_at > starts_at")
            && Has(sql, "(effect = 'percent' AND effect_value BETWEEN -100 AND 1000 AND effect_value <> 0)")
            && Has(sql, "OR (effect = 'fixed' AND effect_value >= 0 AND effect_value = round(effect_value, 2))),"));
        var fns = new[]
        {
            "auth._actor_edits_location(uuid)",
            "auth._location_now(uuid)",
            "auth._location_pricing_rule_clash(uuid, text, uuid, uuid, uuid, smallint[], smallint, smallint, timestamp, timestamp)",
            "auth._location_pricing_rule_for(uuid, uuid, uuid, uuid, timestamp)",
            "auth._price_location_fee(uuid, uuid, uuid, uuid, numeric, timestamp)",
            "auth.quote_location_fee(uuid, uuid, uuid, uuid, numeric)",
            "auth.test_location_price(uuid, uuid, uuid, uuid, numeric, timestamp)",
            "auth.get_location_pricing_rules(uuid)",
            "auth.add_location_pricing_rule(uuid, jsonb, text)",
            "auth.set_location_pricing_rule_state(uuid, uuid, bigint, text, text)",
        };
        Ok("every-function-is-revoked-from-public", fns.All(f => Has(sql, "REVOKE ALL ON FUNCTION " + f + " FROM PUBLIC;")));
        Ok("kit-moves-every-function-to-the-definer-role", fns.All(f => Has(own, "'" + f + "'")) && Has(own, "EXECUTE format('ALTER FUNCTION %s OWNER TO %I', fn, r);"));
        Ok("every-security-definer-function-pins-its-search-path",
            Count(sql, "SECURITY DEFINER") == Count(sql, "SECURITY DEFINER\n  SET search_path = pg_catalog, auth\n") && Count(sql, "SECURITY DEFINER") == fns.Length);
        var granted = fns[5..];
        Ok("admin-api-executes-only-the-five-public-functions",
            Count(sql, "GRANT EXECUTE ON FUNCTION") == 1 && Count(own, "GRANT EXECUTE ON FUNCTION") == 1
            && Has(sql, "'GRANT EXECUTE ON FUNCTION " + string.Join(", ", granted) + " TO %I',")
            && granted.All(f => Has(Slice(own, "'GRANT EXECUTE ON FUNCTION", " TO %I', api);"), f))
            && fns[..5].All(f => !Has(Slice(own, "'GRANT EXECUTE ON FUNCTION", " TO %I', api);"), f)));
        Ok("admin-api-has-no-table-grants",
            Has(sql, "EXECUTE format('REVOKE ALL ON TABLE auth.location_pricing_rule FROM %I', a);")
            && Has(own, "EXECUTE format('REVOKE ALL ON TABLE auth.location_pricing_rule FROM %I', api);"));
        Ok("definer-role-may-read-add-and-change-but-not-delete",
            Has(sql, "EXECUTE format('GRANT SELECT, INSERT, UPDATE ON auth.location_pricing_rule TO %I', r);")
            && Has(own, "EXECUTE format('GRANT SELECT, INSERT, UPDATE ON auth.location_pricing_rule TO %I', r);")
            && !Has(sql, "_definer_delete") && !Has(own, "_definer_delete"));

        // ---- database functions: who, and what is checked before a write ----
        string Fn(string name) => Slice(sql, "CREATE OR REPLACE FUNCTION " + name, "\n$fn$;");
        var addFn = Fn("auth.add_location_pricing_rule(");
        var setFn = Fn("auth.set_location_pricing_rule_state(");
        Ok("write-functions-check-the-editor-rule-first",
            EditorFirst(addFn, "PERFORM pg_advisory_xact_lock(") && EditorFirst(setFn, "FOR UPDATE"));
        var edits = Fn("auth._actor_edits_location(");
        Ok("editor-rule-is-super-admin-the-partners-admin-or-the-clients-admin",
            Has(edits, "OR auth.actor_can_partner(l.partner_id)") && Has(edits, "OR (l.client_id IS NOT NULL AND auth.actor_can_client(l.client_id))))")
            && !Has(edits, "actor_has_location"));
        Ok("read-and-price-functions-use-the-view-scope",
            new[] { "auth.get_location_pricing_rules(", "auth.test_location_price(", "auth.quote_location_fee(" }
                .All(f => Before(Fn(f), "IF NOT auth._actor_views_location(p_location) THEN", "RAISE EXCEPTION 'forbidden'")));
        Ok("add-checks-everything-under-the-lock-before-writing",
            Before(addFn, "PERFORM pg_advisory_xact_lock(hashtextextended('location_pricing_rule:' || p_location::text, 0));", "auth._location_pricing_rule_clash(")
            && new[] { "unknown_type", "unknown_tier", "unknown_terminal", "past_date", "past_event", "overlap" }
                .All(e => Before(addFn, "'error', '" + e + "'", "INSERT INTO auth.location_pricing_rule")));
        Ok("a-rule-is-never-updated-except-to-switch-it-off-or-mark-it-deleted",
            Count(sql, "UPDATE auth.location_pricing_rule") == 1 && Has(setFn, "UPDATE auth.location_pricing_rule")
            && Has(setFn, "SET is_active = CASE p_action WHEN 'deactivate' THEN false ELSE is_active END,")
            && Has(setFn, "IF p_action IS NULL OR p_action NOT IN ('deactivate', 'delete') THEN") && !Has(setFn, "is_active = true"));
        Ok("state-change-locks-the-row-and-checks-the-version",
            Before(setFn, "AND NOT is_deleted FOR UPDATE;", "IF r.row_version <> p_expected THEN") && Before(setFn, "'error', 'stale'", "UPDATE auth.location_pricing_rule"));
        Ok("deleted-rules-are-never-read", Has(Fn("auth.get_location_pricing_rules("), "WHERE r.location_id = p_location AND NOT r.is_deleted;"));

        // ---- which rule applies, and the price ----
        var clash = Fn("auth._location_pricing_rule_clash(");
        Ok("clash-is-same-kind-same-group-live-rules-whose-times-meet",
            Has(clash, LiveOnly) && Has(clash, "AND r.kind = p_kind")
            && Has(clash, "AND r.transaction_type_id IS NOT DISTINCT FROM p_type") && Has(clash, "AND r.tier_id IS NOT DISTINCT FROM p_tier")
            && Has(clash, "AND r.terminal_type_id IS NOT DISTINCT FROM p_terminal")
            && Has(clash, "WHEN 'weekly' THEN r.days && p_days AND r.start_minute < p_end AND p_start < r.end_minute")
            && Has(clash, "ELSE r.starts_at < p_ends AND p_starts < r.ends_at"));
        var pick = Fn("auth._location_pricing_rule_for(");
        Ok("pick-skips-inactive-deleted-and-future-rules", PickIsLive(pick));
        Ok("pick-window-includes-its-start-and-excludes-its-end",
            Has(pick, ">= r.start_minute") && Has(pick, "< r.end_minute") && Has(pick, "ELSE r.starts_at <= p_at AND p_at < r.ends_at")
            && Has(pick, "extract(dow FROM p_at)::smallint = ANY (r.days)"));
        Ok("pick-order-is-event-then-tier-terminal-type-then-newest",
            Has(pick, "ORDER BY (r.kind = 'event') DESC, (r.tier_id IS NOT NULL) DESC, (r.terminal_type_id IS NOT NULL) DESC,\n            (r.transaction_type_id IS NOT NULL) DESC, r.created_at DESC, r.rule_id\n   LIMIT 1"));
        var price = Fn("auth._price_location_fee(");
        Ok("no-fee-means-no-price-whatever-the-rule", Before(price, "IF q ? 'error' THEN\n    RETURN q;", "auth._location_pricing_rule_for("));
        Ok("rules-apply-only-when-the-location-has-dynamic-pricing-on",
            Before(price, "SELECT o.enable_dynamic_pricing INTO v_on FROM auth.location_options o WHERE o.location_id = p_location;", "IF NOT coalesce(v_on, false) THEN\n    RETURN q;")
            && Before(price, "IF NOT coalesce(v_on, false) THEN\n    RETURN q;", "auth._location_pricing_rule_for("));
        Ok("price-is-never-below-zero-and-never-above-the-fees-maximum", PriceIsCapped(price));
        Ok("price-keeps-the-fee-before-the-rule", Has(price, "jsonb_build_object('table_fee', v_table,") && Has(price, "'fee', v_fee::numeric(12,2), 'rule_id', r.rule_id,"));
        Ok("times-are-on-the-locations-own-clock",
            Has(Fn("auth._location_now("), "now() AT TIME ZONE coalesce(") && Has(Fn("auth._location_now("), "WHERE z.name = l.time_zone), 'UTC')")
            && Has(Fn("auth.quote_location_fee("), "auth._location_now(p_location));")
            && Has(Fn("auth.test_location_price("), "coalesce(p_at, auth._location_now(p_location)));")
            && Has(addFn, "v_local timestamp := auth._location_now(p_location);") && Has(sql, "starts_at           timestamp     NULL,"));

        // ---- migration is wired in ----
        Ok("migration-class-and-embedded-sql",
            File.Exists(Path.Combine(root, "src", "Auth.Data", "Migrations", "20261210120000_DynamicPricing.cs"))
            && Has(csproj, "<EmbeddedResource Include=\"Migrations\\DynamicPricing.sql\" />"));
        Ok("migrations-script-carries-it-after-user-admin",
            Count(script, "'20261210120000_DynamicPricing'") == 3
            && Before(script, "'20261209120000_UserAdmin', '10.0.14');", "'20261210120000_DynamicPricing'")
            && FeeConfigurationDocs.ScriptCarries(script, sql, "20261210120000_DynamicPricing"));

        // ---- shell and page ----
        Ok("shell-route-is-locations-only-and-linked-with-its-own-key",
            Has(shell, "(?:/(edit|options|supported-types|player-tiers|fees|pricing|terminals))?)?$\"")
            && Has(shell, "{ id: \"pricing\", label: \"Dynamic pricing\", need: \"dynamic_pricing\", href: (id) => `#/locations/${id}/pricing`, views: [\"pricing\"] },"));
        Ok("roles-grid-names-the-row", Has(grid, "Dynamic pricing") && Has(grid, "\"Partner Admin and Client Admin only\""));
        var screen = Slice(page, "export async function showDynamicPricing(", "\n}\n");
        Ok("page-follows-the-servers-can-edit-and-can-delete",
            Has(screen, "const canEdit = state.can_edit === true;") && Has(screen, "const canDelete = state.can_delete === true;")
            && Has(screen, "if (canEdit) {\n    form = h(\"form\",") && Before(screen, "if (canDelete) {", "\"Delete\");"));
        Ok("page-offers-no-edit-and-sends-if-match-on-row-actions",
            !Has(screen, "\"Edit\"") && !Has(screen, "\"PUT\"") && !Has(screen, "\"Activate\"")
            && Has(screen, "headers: { \"if-match\": '\"' + String(rule.row_version) + '\"' },"));
        Ok("page-never-sends-http-delete-and-asks-before-deleting",
            !Regex.IsMatch(page, "method: \"DELETE\"") && Has(screen, "\"Confirm delete\"") && Has(screen, "confirming = rule.rule_id;"));
        Ok("page-says-when-dynamic-pricing-is-off", Has(screen, "if (state.dynamic_pricing !== true) {") && Has(screen, "\"Go to Location options\""));
        var week = Slice(page, "  function drawWeek() {", "\n  }\n");
        Ok("week-view-shows-live-rules-only-and-fetches-nothing",
            week.Length > 0 && !Has(week, "api(") && Has(week, "weekBlocks(state.rules, weekStart)")
            && Has(Slice(page, "export function weekBlocks(", "\n}\n"), "if (rule?.is_active !== true) continue;")
            && Has(Slice(page, "export function weekBlocks(", "\n}\n"), "rule.effective_from > date) continue;"));

        // ---- mutants ----
        var m1 = add.Replace("        " + WriteGateEdit + "\n", "", StringComparison.Ordinal);
        Ok("mutant-gate-removed-from-add-caught", m1 != add && First(m1) != WriteGateEdit);
        var m2 = set.Replace("action == \"delete\" ? ScreenLevels.Delete : ScreenLevels.Edit", "ScreenLevels.Edit", StringComparison.Ordinal);
        Ok("mutant-delete-allowed-with-edit-caught", m2 != set && First(m2) != WriteGateState);
        var m3 = addFn.Replace("IF NOT auth._actor_edits_location(p_location) THEN", "IF false THEN", StringComparison.Ordinal);
        Ok("mutant-database-editor-rule-removed-caught", m3 != addFn && !EditorFirst(m3, "PERFORM pg_advisory_xact_lock("));
        var m4 = pick.Replace(LiveOnly, "", StringComparison.Ordinal);
        Ok("mutant-pick-may-return-a-deleted-rule-caught", m4 != pick && !PickIsLive(m4));
        var m5 = price.Replace("  IF v_max IS NOT NULL AND v_fee > v_max THEN\n    v_fee := v_max;\n  END IF;\n", "", StringComparison.Ordinal);
        Ok("mutant-price-may-pass-the-maximum-caught", m5 != price && !PriceIsCapped(m5));

        Console.WriteLine($"dynamic-pricing-docs: pass={pass} fail={fail}");
        return fail == 0 ? 0 : 1;
    }

    /// <summary>The editor rule and its refusal come before the first lock or write.</summary>
    static bool EditorFirst(string fn, string firstWork) =>
        FeeConfigurationDocs.Before(fn, "IF NOT auth._actor_edits_location(p_location) THEN", "RAISE EXCEPTION 'forbidden' USING ERRCODE = '42501';")
        && FeeConfigurationDocs.Before(fn, "RAISE EXCEPTION 'forbidden' USING ERRCODE = '42501';", firstWork);

    static bool PickIsLive(string pick) =>
        pick.Contains(LiveOnly, StringComparison.Ordinal) && pick.Contains("AND r.effective_from <= p_at::date", StringComparison.Ordinal);

    static bool PriceIsCapped(string price) =>
        FeeConfigurationDocs.Before(price, "v_fee := greatest(round(v_fee, 2), 0);", "IF v_max IS NOT NULL AND v_fee > v_max THEN\n    v_fee := v_max;")
        && price.Contains("v_max := (q ->> 'max_fee')::numeric;", StringComparison.Ordinal);
}
