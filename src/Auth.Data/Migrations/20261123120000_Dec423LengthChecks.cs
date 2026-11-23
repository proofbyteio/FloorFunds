// DEC-423: NOT VALID length CHECK on auth.location_login_config.display_name
// (LoginConfigInput Runes 1..100; char_length BETWEEN 1 AND 100). Other DEC-346
// org fields already have length CHECKs (FfpAddressChecks / FfpConvergeAddressNotValid).
// Snapshot unchanged: CHECKs are not in the EF model.
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Auth.Data.Migrations
{
    [DbContext(typeof(AuthDbContext))]
    [Migration("20261123120000_Dec423LengthChecks")]
    public partial class Dec423LengthChecks : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DO $ck$
                BEGIN
                  IF NOT EXISTS (
                    SELECT 1 FROM pg_constraint
                     WHERE conname = 'location_login_config_display_name_len'
                  ) THEN
                    ALTER TABLE auth.location_login_config
                      ADD CONSTRAINT location_login_config_display_name_len
                      CHECK (char_length(display_name) BETWEEN 1 AND 100) NOT VALID;
                  END IF;
                END
                $ck$;
                """);
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                ALTER TABLE auth.location_login_config
                  DROP CONSTRAINT IF EXISTS location_login_config_display_name_len;
                """);
        }
    }
}
