// Fee configuration: terminal types (a fifth master list), player tiers per location, fees per location,
// and the definer functions the Admin API reads and writes them through.
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Auth.Data.Migrations
{
    [DbContext(typeof(AuthDbContext))]
    [Migration("20261203120000_FeeConfiguration")]
    public partial class FeeConfiguration : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(Read("FeeConfiguration.sql"));

        // The four-list versions of the supported-types functions are not restored here: going back past
        // this migration also means re-running 20261202120000_MasterTables, which defines them.
        protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(
            """
            DROP FUNCTION IF EXISTS auth.set_location_fee_state(uuid, uuid, bigint, text, text);
            DROP FUNCTION IF EXISTS auth.save_location_fee(uuid, uuid, bigint, jsonb, text);
            DROP FUNCTION IF EXISTS auth.get_location_fees(uuid);
            DROP FUNCTION IF EXISTS auth._location_fee_clash(uuid, uuid, uuid, uuid, uuid, date, numeric, numeric);
            DROP FUNCTION IF EXISTS auth.set_location_player_tier_active(uuid, uuid, bigint, boolean, text);
            DROP FUNCTION IF EXISTS auth.save_location_player_tier(uuid, uuid, bigint, text, text, text);
            DROP FUNCTION IF EXISTS auth.list_location_player_tiers(uuid);
            DROP FUNCTION IF EXISTS auth._actor_edits_location(uuid);
            DROP TABLE IF EXISTS auth.location_fee;
            DROP TABLE IF EXISTS auth.location_player_tier;
            DROP TABLE IF EXISTS auth.location_terminal_type;
            DROP TABLE IF EXISTS auth.terminal_type;
            """);

        static string Read(string name)
        {
            var full = "Auth.Data.Migrations." + name;
            using var stream = typeof(FeeConfiguration).Assembly.GetManifestResourceStream(full)
                ?? throw new InvalidOperationException("missing embedded resource " + full);
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }
    }
}
