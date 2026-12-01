// Location Options screen: screen key location_options, starting levels, auth.location_options,
// auth.location_options_change, and the definer read / write / history functions.
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Auth.Data.Migrations
{
    [DbContext(typeof(AuthDbContext))]
    [Migration("20261130120000_LocationOptions")]
    public partial class LocationOptions : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(Read("LocationOptions.sql"));

        protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(
            """
            DROP FUNCTION IF EXISTS auth.list_location_options_changes(uuid);
            DROP FUNCTION IF EXISTS auth.save_location_options(uuid, bigint, text, integer, text, integer, integer, integer, jsonb, integer);
            DROP FUNCTION IF EXISTS auth.get_location_options(uuid);
            DROP FUNCTION IF EXISTS auth._location_options_state(uuid);
            DROP FUNCTION IF EXISTS auth._actor_views_location(uuid);
            DROP TABLE IF EXISTS auth.location_options_change;
            DROP TABLE IF EXISTS auth.location_options;
            ALTER TABLE auth.role_permission DROP CONSTRAINT IF EXISTS role_permission_location_options_edit;
            DELETE FROM auth.role_permission WHERE screen_key = 'location_options';
            DELETE FROM auth.screen WHERE screen_key = 'location_options';
            """);

        static string Read(string name)
        {
            var full = "Auth.Data.Migrations." + name;
            using var stream = typeof(LocationOptions).Assembly.GetManifestResourceStream(full)
                ?? throw new InvalidOperationException("missing embedded resource " + full);
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }
    }
}
