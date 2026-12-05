// Fee lookup: the rule for which fee is in effect, the quote a transaction will ask for, and the
// tidy-up job that marks replaced fees inactive.
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Auth.Data.Migrations
{
    [DbContext(typeof(AuthDbContext))]
    [Migration("20261205120000_FeeLookup")]
    public partial class FeeLookup : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(Read("FeeLookup.sql"));

        // updated_by stays nullable going back: rows the job stamped have no user to put there.
        protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(
            """
            DROP FUNCTION IF EXISTS auth.retire_replaced_fees();
            DROP FUNCTION IF EXISTS auth.quote_location_fee(uuid, uuid, uuid, uuid, numeric);
            DROP FUNCTION IF EXISTS auth._quote_location_fee(uuid, uuid, uuid, uuid, numeric, date);
            DROP FUNCTION IF EXISTS auth._location_fee_for(uuid, uuid, uuid, uuid, numeric, date);
            DROP FUNCTION IF EXISTS auth._location_fee_replaced(uuid, date);
            DROP FUNCTION IF EXISTS auth._location_today(uuid);
            """);

        static string Read(string name)
        {
            var full = "Auth.Data.Migrations." + name;
            using var stream = typeof(FeeLookup).Assembly.GetManifestResourceStream(full)
                ?? throw new InvalidOperationException("missing embedded resource " + full);
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }
    }
}
