// Fees and Dynamic pricing get their own rows in Roles & permissions (screen keys fees and
// dynamic_pricing: View / Edit / Delete), the client's Client Admin may change a location's tiers and
// fees when given the level, and pricing rules are added on top of the fee table:
// auth.location_pricing_rule with auth.get_location_pricing_rules, auth.add_location_pricing_rule,
// auth.set_location_pricing_rule_state and auth.test_location_price. auth.quote_location_fee now
// applies the rule in effect. Down puts the earlier quote and edit rule back and removes the rest.
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Auth.Data.Migrations
{
    [DbContext(typeof(AuthDbContext))]
    [Migration("20261210120000_DynamicPricing")]
    public partial class DynamicPricing : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(Read("DynamicPricing.sql"));

        protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(
            """
            CREATE OR REPLACE FUNCTION auth.quote_location_fee(
              p_location uuid, p_transaction_type uuid, p_tier uuid, p_terminal_type uuid, p_amount numeric
            ) RETURNS jsonb
              LANGUAGE plpgsql
              STABLE
              SECURITY DEFINER
              SET search_path = pg_catalog, auth
            AS $fn$
            BEGIN
              IF NOT auth._actor_views_location(p_location) THEN
                RAISE EXCEPTION 'forbidden' USING ERRCODE = '42501';
              END IF;
              RETURN auth._quote_location_fee(p_location, p_transaction_type, p_tier, p_terminal_type, p_amount, auth._location_today(p_location));
            END
            $fn$;
            CREATE OR REPLACE FUNCTION auth._actor_edits_location(p_location uuid) RETURNS boolean
              LANGUAGE sql
              STABLE
              SECURITY DEFINER
              SET search_path = pg_catalog, auth
            AS $fn$
              SELECT auth._request_user() IS NOT NULL AND EXISTS (
                SELECT 1 FROM auth.location l
                 WHERE l.location_id = p_location
                   AND (auth.actor_is_global() OR auth.actor_can_partner(l.partner_id)))
            $fn$;
            DROP FUNCTION IF EXISTS auth.set_location_pricing_rule_state(uuid, uuid, bigint, text, text);
            DROP FUNCTION IF EXISTS auth.add_location_pricing_rule(uuid, jsonb, text);
            DROP FUNCTION IF EXISTS auth.get_location_pricing_rules(uuid);
            DROP FUNCTION IF EXISTS auth.test_location_price(uuid, uuid, uuid, uuid, numeric, timestamp);
            DROP FUNCTION IF EXISTS auth._price_location_fee(uuid, uuid, uuid, uuid, numeric, timestamp);
            DROP FUNCTION IF EXISTS auth._location_pricing_rule_for(uuid, uuid, uuid, uuid, timestamp);
            DROP FUNCTION IF EXISTS auth._location_pricing_rule_clash(uuid, text, uuid, uuid, uuid, smallint[], smallint, smallint, timestamp, timestamp);
            DROP FUNCTION IF EXISTS auth._location_now(uuid);
            DROP TABLE IF EXISTS auth.location_pricing_rule;
            ALTER TABLE auth.role_permission DROP CONSTRAINT IF EXISTS role_permission_fees_edit_roles;
            DELETE FROM auth.role_permission WHERE screen_key IN ('fees', 'dynamic_pricing');
            DELETE FROM auth.screen WHERE screen_key IN ('fees', 'dynamic_pricing');
            """);

        static string Read(string name)
        {
            var full = "Auth.Data.Migrations." + name;
            using var stream = typeof(DynamicPricing).Assembly.GetManifestResourceStream(full)
                ?? throw new InvalidOperationException("missing embedded resource " + full);
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }
    }
}
