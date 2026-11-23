// DEC-449: admin_assignment.role_id CHECK → FK to auth.role(role_id).
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Auth.Data.Migrations
{
    [DbContext(typeof(AuthDbContext))]
    [Migration("20261123133000_Dec449AssignmentRoleFk")]
    public partial class Dec449AssignmentRoleFk : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(Read("Dec449AssignmentRoleFk.sql"));

        protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(
            """
            ALTER TABLE auth.admin_assignment DROP CONSTRAINT IF EXISTS admin_assignment_role_fk;
            ALTER TABLE auth.admin_assignment DROP CONSTRAINT IF EXISTS admin_assignment_role;
            ALTER TABLE auth.admin_assignment
              ADD CONSTRAINT admin_assignment_role CHECK (role_id IN (
                'super_admin', 'partner_admin', 'client_admin', 'supervisor',
                'cashier', 'auditor', 'accounting', 'support'));
            """);

        static string Read(string name)
        {
            var full = "Auth.Data.Migrations." + name;
            using var stream = typeof(Dec449AssignmentRoleFk).Assembly.GetManifestResourceStream(full)
                ?? throw new InvalidOperationException("missing embedded resource " + full);
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }
    }
}