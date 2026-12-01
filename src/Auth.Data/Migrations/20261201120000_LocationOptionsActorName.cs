// Location Options change history: store the sign-in user name beside the user id (contract 8.16, v1.1).
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Auth.Data.Migrations
{
    [DbContext(typeof(AuthDbContext))]
    [Migration("20261201120000_LocationOptionsActorName")]
    public partial class LocationOptionsActorName : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(Read("LocationOptionsActorName.sql"));

        // Down leaves the write function absent: re-apply 20261130120000_LocationOptions to get the ten-argument one back.
        protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(
            """
            DROP FUNCTION IF EXISTS auth.list_location_options_changes(uuid);
            DROP FUNCTION IF EXISTS auth.save_location_options(uuid, bigint, text, integer, text, integer, integer, integer, jsonb, integer, text);
            ALTER TABLE auth.location_options_change DROP CONSTRAINT IF EXISTS location_options_change_actor_name;
            ALTER TABLE auth.location_options_change DROP COLUMN IF EXISTS actor_name;
            """);

        static string Read(string name)
        {
            var full = "Auth.Data.Migrations." + name;
            using var stream = typeof(LocationOptionsActorName).Assembly.GetManifestResourceStream(full)
                ?? throw new InvalidOperationException("missing embedded resource " + full);
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }
    }
}
