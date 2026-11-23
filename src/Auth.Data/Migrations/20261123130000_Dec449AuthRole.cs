// DEC-449: auth.role + eight built-in seeds. Not an EF entity; snapshot unchanged.
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Auth.Data.Migrations
{
    [DbContext(typeof(AuthDbContext))]
    [Migration("20261123130000_Dec449AuthRole")]
    public partial class Dec449AuthRole : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(Read("Dec449AuthRole.sql"));

        protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(
            """
            DROP POLICY IF EXISTS role_definer ON auth.role;
            DROP POLICY IF EXISTS role_owner ON auth.role;
            DROP TABLE IF EXISTS auth.role;
            """);

        static string Read(string name)
        {
            var full = "Auth.Data.Migrations." + name;
            using var stream = typeof(Dec449AuthRole).Assembly.GetManifestResourceStream(full)
                ?? throw new InvalidOperationException("missing embedded resource " + full);
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }
    }
}
