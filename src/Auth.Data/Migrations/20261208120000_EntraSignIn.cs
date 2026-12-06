// Database sign-in, stage 3: signing in with Microsoft Entra (auth.login_entra and the account id
// on auth.user_entra_login), and the first name, last name and email of each created user
// (auth.user_profile). auth.create_user_login now takes the names. Down removes all of it,
// including auth.create_user_login: run the SignInRules migration again to get the stage 2 one back.
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Auth.Data.Migrations
{
    [DbContext(typeof(AuthDbContext))]
    [Migration("20261208120000_EntraSignIn")]
    public partial class EntraSignIn : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(Read("EntraSignIn.sql"));

        protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(
            """
            DROP FUNCTION IF EXISTS auth.login_entra(uuid, text, uuid);
            DROP FUNCTION IF EXISTS auth.create_user_login(text, uuid, uuid, uuid[], text, text, text, bytea, bytea, integer, integer, text, text);
            DROP INDEX IF EXISTS auth.user_entra_login_object_ux;
            ALTER TABLE auth.user_entra_login DROP COLUMN IF EXISTS linked_at;
            ALTER TABLE auth.user_entra_login DROP COLUMN IF EXISTS object_id;
            DROP TABLE IF EXISTS auth.user_profile;
            """);

        static string Read(string name)
        {
            var full = "Auth.Data.Migrations." + name;
            using var stream = typeof(EntraSignIn).Assembly.GetManifestResourceStream(full)
                ?? throw new InvalidOperationException("missing embedded resource " + full);
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }
    }
}
