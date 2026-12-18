// Transaction tables: txn.customer, txn.transaction_session, txn.transaction and txn.session_payout in a
// new txn schema, and the Payout types master list (auth.payout_type: Cash, Chip, Ticket). Tables only:
// no function reads or writes them yet. Down removes them and puts the earlier master list names back.
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Auth.Data.Migrations
{
    [DbContext(typeof(AuthDbContext))]
    [Migration("20261217120000_TransactionTables")]
    public partial class TransactionTables : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(Read("TransactionTables.sql"));

        protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(
            """
            ALTER TABLE IF EXISTS txn.transaction_session DROP CONSTRAINT IF EXISTS transaction_session_current_fk;
            DROP TABLE IF EXISTS txn.session_payout;
            DROP TABLE IF EXISTS txn.transaction;
            DROP TABLE IF EXISTS txn.transaction_session;
            DROP TABLE IF EXISTS txn.customer;
            DROP FUNCTION IF EXISTS txn._transaction_settled();
            DROP FUNCTION IF EXISTS txn._emv_tags_ok(jsonb);
            DROP FUNCTION IF EXISTS txn._no_delete();
            DROP SCHEMA IF EXISTS txn;
            DROP INDEX IF EXISTS auth.terminal_id_location_uq;
            CREATE OR REPLACE FUNCTION auth._master_table(p_kind text) RETURNS text
              LANGUAGE sql
              IMMUTABLE
              SET search_path = pg_catalog
            AS $fn$
              SELECT CASE p_kind
                WHEN 'transaction_type' THEN 'transaction_type'
                WHEN 'check_type' THEN 'check_type'
                WHEN 'card_type' THEN 'card_type'
                WHEN 'id_type' THEN 'id_type'
                WHEN 'terminal_type' THEN 'terminal_type'
                WHEN 'processor' THEN 'processor'
              END
            $fn$;
            DROP TABLE IF EXISTS auth.payout_type;
            """);

        static string Read(string name)
        {
            var full = "Auth.Data.Migrations." + name;
            using var stream = typeof(TransactionTables).Assembly.GetManifestResourceStream(full)
                ?? throw new InvalidOperationException("missing embedded resource " + full);
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }
    }
}
