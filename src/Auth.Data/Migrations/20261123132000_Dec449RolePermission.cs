// DEC-449: auth.role_permission, DEC-371 seeds, SA-only grid definers.
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Auth.Data.Migrations
{
    [DbContext(typeof(AuthDbContext))]
    [Migration("20261123132000_Dec449RolePermission")]
    public partial class Dec449RolePermission : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(Read("Dec449RolePermission.sql"));

        protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(
            """
            DROP FUNCTION IF EXISTS auth.release_check_findings();
            DROP FUNCTION IF EXISTS auth.set_role_active(text, boolean, integer, text);
            DROP FUNCTION IF EXISTS auth.rename_role(text, text, integer, text);
            DROP FUNCTION IF EXISTS auth.create_custom_role(text, text);
            DROP FUNCTION IF EXISTS auth.save_role_levels(text, integer, jsonb, text);
            DROP FUNCTION IF EXISTS auth.get_role_permissions(text);
            DROP FUNCTION IF EXISTS auth.role_holders(text);
            DROP FUNCTION IF EXISTS auth.list_roles();
            DROP FUNCTION IF EXISTS auth._validate_reason(text);
            DROP FUNCTION IF EXISTS auth._actor_holds_role(text);
            DROP FUNCTION IF EXISTS auth._require_sa_grid();
            DROP FUNCTION IF EXISTS auth._role_audit(text, text, jsonb, text);
            DROP FUNCTION IF EXISTS auth.role_breaks_deactivate_children(text);
            DROP FUNCTION IF EXISTS auth.role_stronger_than(text, text);
            DROP FUNCTION IF EXISTS auth._strength_screen(text);
            DROP FUNCTION IF EXISTS auth.role_level(text, text);
            DROP TRIGGER IF EXISTS role_permission_max_guard ON auth.role_permission;
            DROP FUNCTION IF EXISTS auth._role_permission_max_guard();
            DROP POLICY IF EXISTS role_permission_definer ON auth.role_permission;
            DROP POLICY IF EXISTS role_permission_owner ON auth.role_permission;
            DROP TABLE IF EXISTS auth.role_permission;
            """);

        static string Read(string name)
        {
            var full = "Auth.Data.Migrations." + name;
            using var stream = typeof(Dec449RolePermission).Assembly.GetManifestResourceStream(full)
                ?? throw new InvalidOperationException("missing embedded resource " + full);
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }
    }
}
