// Terminals: a location's terminals (auth.terminal) with auth.get_location_terminals,
// auth.save_location_terminal and auth.set_location_terminal_active, the Processors master list
// (auth.processor, read and written through the master list functions), and the Terminals row in
// Roles & permissions (screen key terminals: View / Edit). Down removes them and puts the earlier
// master list names and role rule back.
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Auth.Data.Migrations
{
    [DbContext(typeof(AuthDbContext))]
    [Migration("20261211120000_Terminals")]
    public partial class Terminals : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(Read("Terminals.sql"));

        protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(
            """
            DROP FUNCTION IF EXISTS auth.set_location_terminal_active(uuid, uuid, bigint, boolean, text);
            DROP FUNCTION IF EXISTS auth.save_location_terminal(uuid, uuid, bigint, jsonb, text);
            DROP FUNCTION IF EXISTS auth.get_location_terminals(uuid);
            DROP TABLE IF EXISTS auth.terminal;
            CREATE OR REPLACE FUNCTION auth._master_table(p_kind text) RETURNS text
              LANGUAGE sql
              IMMUTABLE
              SET search_path = pg_catalog
            AS $fn$
              SELECT CASE p_kind
                WHEN 'transaction_type' THEN 'transaction_type'
                WHEN 'check_type' THEN 'check_type'
                WHEN 'card_type' THEN 'card_type'
                WHEN 'id_type' THEN 'id_type'
                WHEN 'terminal_type' THEN 'terminal_type'
              END
            $fn$;
            DROP TABLE IF EXISTS auth.processor;
            DELETE FROM auth.role_permission WHERE screen_key = 'terminals';
            DELETE FROM auth.screen WHERE screen_key = 'terminals';
            ALTER TABLE auth.role_permission DROP CONSTRAINT IF EXISTS role_permission_fees_edit_roles;
            ALTER TABLE auth.role_permission
              ADD CONSTRAINT role_permission_fees_edit_roles CHECK (
                screen_key NOT IN ('fees', 'dynamic_pricing') OR level <= 1 OR role_id IN ('partner_admin', 'client_admin'));
            """);

        static string Read(string name)
        {
            var full = "Auth.Data.Migrations." + name;
            using var stream = typeof(Terminals).Assembly.GetManifestResourceStream(full)
                ?? throw new InvalidOperationException("missing embedded resource " + full);
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }
    }
}
