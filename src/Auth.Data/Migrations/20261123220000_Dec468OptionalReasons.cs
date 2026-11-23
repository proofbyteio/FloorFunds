// DEC-468: optional reason for rename / create / deactivate-empty (DEC-373/378).
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Auth.Data.Migrations
{
    [DbContext(typeof(AuthDbContext))]
    [Migration("20261123220000_Dec468OptionalReasons")]
    public partial class Dec468OptionalReasons : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(Read("Dec468OptionalReasons.sql"));

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Prior bodies live in Dec449RolePermission.sql; restoring them is out of scope.
        }

        static string Read(string name)
        {
            var full = "Auth.Data.Migrations." + name;
            using var stream = typeof(Dec468OptionalReasons).Assembly.GetManifestResourceStream(full)
                ?? throw new InvalidOperationException("missing embedded resource " + full);
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }
    }
}
