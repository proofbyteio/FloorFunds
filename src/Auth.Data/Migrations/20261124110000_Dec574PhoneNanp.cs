// DEC-574: NOT VALID NANP phone CHECKs on partner/client/location (own migration id).
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Auth.Data.Migrations
{
    [DbContext(typeof(AuthDbContext))]
    [Migration("20261124110000_Dec574PhoneNanp")]
    public partial class Dec574PhoneNanp : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(Read("Dec574PhoneNanp.sql"));

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Dropping NOT VALID CHECKs is out of scope for this round.
        }

        static string Read(string name)
        {
            var full = "Auth.Data.Migrations." + name;
            using var stream = typeof(Dec574PhoneNanp).Assembly.GetManifestResourceStream(full)
                ?? throw new InvalidOperationException("missing embedded resource " + full);
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }
    }
}
