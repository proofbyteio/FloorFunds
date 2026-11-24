// DEC-517 / 519 / 522–530 / 516 / 539: sign-out, location FKs, assignment rules,
// whitespace role-name uniqueness, hold-check screen_level_for_wire.
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Auth.Data.Migrations
{
    [DbContext(typeof(AuthDbContext))]
    [Migration("20261124100000_Dec517SignoutConstraints")]
    public partial class Dec517SignoutConstraints : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(Read("Dec517SignoutConstraints.sql"));

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Prior bodies live in Req064Session.sql / Dec449RolePermission.sql; restoring them is out of scope.
        }

        static string Read(string name)
        {
            var full = "Auth.Data.Migrations." + name;
            using var stream = typeof(Dec517SignoutConstraints).Assembly.GetManifestResourceStream(full)
                ?? throw new InvalidOperationException("missing embedded resource " + full);
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }
    }
}
