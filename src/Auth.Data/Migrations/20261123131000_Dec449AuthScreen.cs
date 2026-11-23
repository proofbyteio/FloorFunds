// DEC-449: auth.screen + DEC-371 screen catalog. Roles & permissions is not a row (DEC-390).
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Auth.Data.Migrations
{
    [DbContext(typeof(AuthDbContext))]
    [Migration("20261123131000_Dec449AuthScreen")]
    public partial class Dec449AuthScreen : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(Read("Dec449AuthScreen.sql"));

        protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(
            """
            DROP POLICY IF EXISTS screen_definer ON auth.screen;
            DROP POLICY IF EXISTS screen_owner ON auth.screen;
            DROP TABLE IF EXISTS auth.screen;
            """);

        static string Read(string name)
        {
            var full = "Auth.Data.Migrations." + name;
            using var stream = typeof(Dec449AuthScreen).Assembly.GetManifestResourceStream(full)
                ?? throw new InvalidOperationException("missing embedded resource " + full);
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }
    }
}
