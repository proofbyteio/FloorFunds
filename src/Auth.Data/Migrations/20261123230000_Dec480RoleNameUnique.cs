// DEC-480: case-insensitive role name uniqueness via advisory lock in create/rename.
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Auth.Data.Migrations
{
    [DbContext(typeof(AuthDbContext))]
    [Migration("20261123230000_Dec480RoleNameUnique")]
    public partial class Dec480RoleNameUnique : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(Read("Dec480RoleNameUnique.sql"));

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Prior bodies live in Dec468OptionalReasons.sql; restoring them is out of scope.
        }

        static string Read(string name)
        {
            var full = "Auth.Data.Migrations." + name;
            using var stream = typeof(Dec480RoleNameUnique).Assembly.GetManifestResourceStream(full)
                ?? throw new InvalidOperationException("missing embedded resource " + full);
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }
    }
}
