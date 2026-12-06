// Database sign-in, stage 4: the Users screen. auth.list_users and auth.get_user read the users an
// admin looks after; auth.update_user, auth.set_user_status and auth.reset_user_password change
// them. A deleted user is recorded in auth.user_removal; nothing is hard-deleted. Down removes the
// functions and the table, which brings every removed user back as a deactivated one.
// It also adds the screen key users to Roles & permissions (View / Edit / Delete).
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Auth.Data.Migrations
{
    [DbContext(typeof(AuthDbContext))]
    [Migration("20261209120000_UserAdmin")]
    public partial class UserAdmin : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(Read("UserAdmin.sql"));

        protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(
            """
            DROP FUNCTION IF EXISTS auth.reset_user_password(uuid, bytea, bytea, integer, integer);
            DROP FUNCTION IF EXISTS auth.set_user_status(uuid, text);
            DROP FUNCTION IF EXISTS auth.update_user(uuid, text, text, text, uuid[]);
            DROP FUNCTION IF EXISTS auth.get_user(uuid);
            DROP FUNCTION IF EXISTS auth.list_users(uuid, uuid, text, text);
            DROP FUNCTION IF EXISTS auth._user_view(uuid);
            DROP FUNCTION IF EXISTS auth._actor_manages_user(uuid, text, uuid, uuid);
            DROP FUNCTION IF EXISTS auth._user_scopes();
            DROP TABLE IF EXISTS auth.user_removal;
            ALTER TABLE auth.role_permission DROP CONSTRAINT IF EXISTS role_permission_users_admin_roles;
            DELETE FROM auth.role_permission WHERE screen_key = 'users';
            DELETE FROM auth.screen WHERE screen_key = 'users';
            """);

        static string Read(string name)
        {
            var full = "Auth.Data.Migrations." + name;
            using var stream = typeof(UserAdmin).Assembly.GetManifestResourceStream(full)
                ?? throw new InvalidOperationException("missing embedded resource " + full);
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }
    }
}
