// DEC-525 / M-1: issuer login_cutoff_reason helper (own migration id after Dec574).
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Auth.Data.Migrations
{
    [DbContext(typeof(AuthDbContext))]
    [Migration("20261124120000_Dec525IssuerAccessChanged")]
    public partial class Dec525IssuerAccessChanged : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(Read("Dec525IssuerAccessChanged.sql"));

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Dropping the issuer helper is out of scope for this round.
        }

        static string Read(string name)
        {
            var full = "Auth.Data.Migrations." + name;
            using var stream = typeof(Dec525IssuerAccessChanged).Assembly.GetManifestResourceStream(full)
                ?? throw new InvalidOperationException("missing embedded resource " + full);
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }
    }
}
