// Master tables: transaction types, check types, card types and ID types, the per-location selection of
// each, and the definer functions the Admin API reads and writes them through.
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Auth.Data.Migrations
{
    [DbContext(typeof(AuthDbContext))]
    [Migration("20261202120000_MasterTables")]
    public partial class MasterTables : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(Read("MasterTables.sql"));

        protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(
            """
            DROP FUNCTION IF EXISTS auth.save_location_supported_types(uuid, bigint, jsonb, text);
            DROP FUNCTION IF EXISTS auth.get_location_supported_types(uuid);
            DROP FUNCTION IF EXISTS auth._location_supported_version(uuid);
            DROP FUNCTION IF EXISTS auth.set_master_value_active(text, uuid, bigint, boolean, text);
            DROP FUNCTION IF EXISTS auth.update_master_value(text, uuid, bigint, text, text, text, text);
            DROP FUNCTION IF EXISTS auth.add_master_value(text, text, text, text, text);
            DROP FUNCTION IF EXISTS auth.list_master_values(text);
            DROP FUNCTION IF EXISTS auth._master_table(text);
            DROP TABLE IF EXISTS auth.location_transaction_type;
            DROP TABLE IF EXISTS auth.location_check_type;
            DROP TABLE IF EXISTS auth.location_card_type;
            DROP TABLE IF EXISTS auth.location_id_type;
            DROP TABLE IF EXISTS auth.transaction_type;
            DROP TABLE IF EXISTS auth.check_type;
            DROP TABLE IF EXISTS auth.card_type;
            DROP TABLE IF EXISTS auth.id_type;
            """);

        static string Read(string name)
        {
            var full = "Auth.Data.Migrations." + name;
            using var stream = typeof(MasterTables).Assembly.GetManifestResourceStream(full)
                ?? throw new InvalidOperationException("missing embedded resource " + full);
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }
    }
}
