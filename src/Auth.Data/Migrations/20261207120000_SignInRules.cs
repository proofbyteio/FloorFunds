// Database sign-in, stage 2: the password-expiry rule for admins, each location's sign-in settings
// (database or Entra, authenticator required, password expiry) with their change history, and the
// function that creates a Partner Admin, Client Admin or location user. Down leaves auth.login_find
// as this migration made it; it still signs in Super Admins.
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Auth.Data.Migrations
{
    [DbContext(typeof(AuthDbContext))]
    [Migration("20261207120000_SignInRules")]
    public partial class SignInRules : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(Read("SignInRules.sql"));

        protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(
            """
            DROP FUNCTION IF EXISTS auth.list_sign_in_rule_changes(uuid);
            DROP FUNCTION IF EXISTS auth.create_user_login(text, uuid, uuid, uuid[], text, text, text, bytea, bytea, integer, integer);
            DROP FUNCTION IF EXISTS auth.save_location_sign_in_rule(uuid, bigint, text, uuid, boolean, integer, text);
            DROP FUNCTION IF EXISTS auth.get_location_sign_in_rule(uuid);
            DROP FUNCTION IF EXISTS auth.save_admin_sign_in_rule(bigint, integer, text);
            DROP FUNCTION IF EXISTS auth.get_admin_sign_in_rule();
            DROP FUNCTION IF EXISTS auth._sign_in_actor_name(text);
            DROP TABLE IF EXISTS auth.user_entra_login;
            DROP TABLE IF EXISTS auth.sign_in_rule_change;
            DROP TABLE IF EXISTS auth.location_sign_in_rule;
            ALTER TABLE auth.login_setting DROP COLUMN IF EXISTS updated_at;
            ALTER TABLE auth.login_setting DROP COLUMN IF EXISTS updated_by_name;
            ALTER TABLE auth.login_setting DROP COLUMN IF EXISTS updated_by;
            ALTER TABLE auth.login_setting DROP COLUMN IF EXISTS row_version;
            """);

        static string Read(string name)
        {
            var full = "Auth.Data.Migrations." + name;
            using var stream = typeof(SignInRules).Assembly.GetManifestResourceStream(full)
                ?? throw new InvalidOperationException("missing embedded resource " + full);
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }
    }
}
