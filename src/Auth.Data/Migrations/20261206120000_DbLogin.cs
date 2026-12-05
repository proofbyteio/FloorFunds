// Database sign-in, stage 1: user names, passwords and authenticators, the functions the login
// service uses, and the server commands that create or reset a Super Admin.
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Auth.Data.Migrations
{
    [DbContext(typeof(AuthDbContext))]
    [Migration("20261206120000_DbLogin")]
    public partial class DbLogin : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(Read("DbLogin.sql"));

        // Users the server command created stay as users; only their passwords and authenticators go.
        protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(
            """
            DROP FUNCTION IF EXISTS auth.reset_super_admin_login(text, bytea, bytea, integer, integer);
            DROP FUNCTION IF EXISTS auth.create_super_admin_login(text, text, bytea, bytea, integer, integer, boolean);
            DROP FUNCTION IF EXISTS auth.login_set_authenticator(uuid, bytea, bigint);
            DROP FUNCTION IF EXISTS auth.login_set_password(uuid, bytea, bytea, integer);
            DROP FUNCTION IF EXISTS auth.login_password_history(uuid);
            DROP FUNCTION IF EXISTS auth.login_completed(uuid);
            DROP FUNCTION IF EXISTS auth.login_code_used(uuid, bigint);
            DROP FUNCTION IF EXISTS auth.login_failed(uuid, integer, integer);
            DROP FUNCTION IF EXISTS auth.login_find(text);
            DROP FUNCTION IF EXISTS auth.login_event(text, text, uuid, jsonb, text, text);
            DROP TABLE IF EXISTS auth.login_setting;
            DROP TABLE IF EXISTS auth.user_password_history;
            DROP TABLE IF EXISTS auth.user_credential;
            """);

        static string Read(string name)
        {
            var full = "Auth.Data.Migrations." + name;
            using var stream = typeof(DbLogin).Assembly.GetManifestResourceStream(full)
                ?? throw new InvalidOperationException("missing embedded resource " + full);
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }
    }
}
