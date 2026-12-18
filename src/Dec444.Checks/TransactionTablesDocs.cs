// Transaction tables (owner request 2026-12-10): storage gates, read from source.
// txn.customer, txn.transaction_session, txn.transaction and txn.session_payout hold cash advance and
// check cashing. Only the first 6 to 8 and last 4 card digits are kept, the EMV tags that carry card or
// PIN data are refused, nothing is deleted, and a settled transaction no longer changes.
//
//   --transaction-tables-docs   source gates (no database needed)
using System.Text.RegularExpressions;

namespace Dec444.Checks;

public static class TransactionTablesDocs
{
    static readonly string[] Tables = ["customer", "transaction_session", "transaction", "session_payout"];

    public static int RunDocs()
    {
        var pass = 0;
        var fail = 0;
        void Ok(string name, bool cond)
        {
            if (cond) { pass++; Console.WriteLine($"PASS {name}"); }
            else { fail++; Console.WriteLine($"FAIL {name}"); }
        }
        static bool Has(string text, string needle) => text.Contains(needle, StringComparison.Ordinal);
        static string Slice(string text, string start, string end) => FeeConfigurationDocs.Slice(text, start, end);

        var root = FeeConfigurationDocs.RepoRoot();
        string Read(params string[] parts) => ApiSource.ReadLf(Path.Combine([root, .. parts]));
        var sql = Read("src", "Auth.Data", "Migrations", "TransactionTables.sql");
        var migration = Read("src", "Auth.Data", "Migrations", "20261217120000_TransactionTables.cs");
        var kit = Read("db", "kit", "definer-owner.sql");
        var script = Read("db", "migrations.sql");
        var csproj = Read("src", "Auth.Data", "Auth.Data.csproj");
        string Table(string name) => Slice(sql, $"CREATE TABLE IF NOT EXISTS txn.{name} (", "\n);");
        var session = Table("transaction_session");
        var txn = Table("transaction");
        var payout = Table("session_payout");
        var customer = Table("customer");

        Ok("the-four-tables-are-created", new[] { customer, session, txn, payout }.All(t => t.Length > 0));
        Ok("migration-is-shipped-everywhere",
            Has(csproj, "<EmbeddedResource Include=\"Migrations\\TransactionTables.sql\" />")
            && Has(migration, "[Migration(\"20261217120000_TransactionTables\")]") && Has(migration, "Read(\"TransactionTables.sql\")")
            && FeeConfigurationDocs.ScriptCarries(script, sql, "20261217120000_TransactionTables"));

        // ---- card data ----
        Ok("no-column-holds-a-full-card-number-track-or-pin",
            !Regex.IsMatch(txn + session + customer + payout, @"^\s*(card_number|pan|track\w*|cvv\w*|cvc\w*|pin_block|pin)\s", RegexOptions.Multiline | RegexOptions.IgnoreCase));
        Ok("card-digits-are-first-6-to-8-and-last-4",
            Has(txn, "CONSTRAINT transaction_card_bin CHECK (card_bin IS NULL OR card_bin ~ '^[0-9]{6,8}$')")
            && Has(txn, "CONSTRAINT transaction_card_last4 CHECK (card_last4 IS NULL OR card_last4 ~ '^[0-9]{4}$')"));
        Ok("emv-tags-carrying-card-or-pin-data-are-refused",
            Has(txn, "CONSTRAINT transaction_emv_tags CHECK (txn._emv_tags_ok(emv_tags))")
            && Has(sql, "OR e.tag IN ('56', '57', '5A', '99', '9F1F', '9F20', '9F6B'))")
            && Has(sql, "WHERE e.tag !~ '^([0-9A-F]{2}){1,4}$'"));
        Ok("an-id-number-is-last-4-and-a-hash",
            Has(customer, "id_number_last4") && Has(customer, "id_number_hash") && !Regex.IsMatch(customer, @"^\s*id_number\s", RegexOptions.Multiline));
        Ok("debit-is-never-pinless",
            Has(txn, "CONSTRAINT transaction_no_pinless_debit CHECK (ran_as IS DISTINCT FROM 'purchase' OR status <> 'approved' OR pin_verified IS TRUE)"));

        // ---- shape ----
        Ok("session-statuses", Has(session, "CHECK (status IN ('open', 'approved', 'completed', 'declined', 'voided', 'abandoned'))"));
        Ok("a-terminal-is-on-session-transaction-and-payout", new[] { session, txn, payout }.All(t => Regex.IsMatch(t, @"^\s*terminal_id\s+uuid\s+NOT NULL", RegexOptions.Multiline)));
        Ok("the-receipt-number-is-on-the-transaction", Has(txn, "receipt_number") && !Has(session, "receipt_number")
            && Has(sql, "CREATE UNIQUE INDEX IF NOT EXISTS transaction_receipt_uq ON txn.transaction (location_id, business_date, receipt_number)"));
        Ok("a-void-is-its-own-row-pointing-at-the-sale",
            Has(txn, "CHECK ((entry_kind = 'void') = (reverses_transaction_id IS NOT NULL))")
            && Has(txn, "FOREIGN KEY (reverses_transaction_id, session_id) REFERENCES txn.transaction (transaction_id, session_id)")
            && Has(sql, "transaction_one_approved_void_uq"));
        Ok("the-session-points-at-one-of-its-own-transactions",
            Has(sql, "FOREIGN KEY (current_transaction_id, session_id)\n  REFERENCES txn.transaction (transaction_id, session_id)"));
        Ok("terminals-belong-to-the-location",
            Has(session, "FOREIGN KEY (terminal_id, location_id) REFERENCES auth.terminal (terminal_id, location_id)")
            && Has(txn, "FOREIGN KEY (terminal_id, location_id) REFERENCES auth.terminal (terminal_id, location_id)"));
        Ok("money-adds-up", Has(txn, "total_amount = amount + fee_amount") && Has(session, "total = amount + fee"));
        Ok("an-override-names-its-approver-and-is-never-higher",
            Has(txn, "fee_override_by IS NOT NULL AND fee_override_reason IS NOT NULL") && Has(txn, "fee_amount <= table_fee"));
        Ok("customers-are-per-partner", Has(sql, "customer_partner_id_uq ON txn.customer (partner_id, id_type_id, id_issuer_country, id_number_hash)"));

        // ---- nothing deleted, nothing rewritten ----
        Ok("no-foreign-key-cascades", !Has(sql, "ON DELETE CASCADE") && !Has(sql, "ON DELETE SET NULL"));
        Ok("every-table-refuses-delete-and-forces-rls",
            Has(sql, "FOREACH t IN ARRAY ARRAY['customer', 'transaction_session', 'transaction', 'session_payout'] LOOP")
            && Has(sql, "FORCE ROW LEVEL SECURITY") && Has(sql, "BEFORE DELETE ON txn.%I FOR EACH ROW EXECUTE FUNCTION txn._no_delete()"));
        Ok("a-settled-transaction-cannot-change",
            Has(sql, "IF OLD.status <> 'pending' THEN") && Has(sql, "CREATE TRIGGER transaction_settled BEFORE UPDATE ON txn.transaction"));
        Ok("nobody-is-granted-delete", !Regex.IsMatch(sql, @"GRANT[^;]*\bDELETE\b")
            && !Regex.IsMatch(Slice(kit, "DO $transaction_tables_own$", "$transaction_tables_own$;"), @"GRANT[^;]*\bDELETE\b"));
        Ok("the-admin-api-gets-nothing", Has(sql, "REVOKE ALL ON SCHEMA txn FROM %I', a)") && !Regex.IsMatch(sql, @"GRANT[^;]*TO %I',\s*a\)"));
        Ok("payout-types-are-a-master-list-with-three-values",
            Has(sql, "CREATE TABLE IF NOT EXISTS auth.payout_type (") && Has(sql, "('Cash', 'CASH'), ('Chip', 'CHIP'), ('Ticket', 'TICKET')")
            && Has(sql, "WHEN 'payout_type' THEN 'payout_type'") && Has(payout, "REFERENCES auth.payout_type (value_id)"));
        Ok("down-removes-everything", Tables.All(t => Has(migration, $"DROP TABLE IF EXISTS txn.{t};")) && Has(migration, "DROP SCHEMA IF EXISTS txn;")
            && Has(migration, "DROP TABLE IF EXISTS auth.payout_type;") && !Has(Slice(migration, "Down(", "\"\"\");"), "WHEN 'payout_type'"));

        Console.WriteLine($"transaction tables docs: pass={pass} fail={fail}");
        return fail == 0 ? 0 : 1;
    }
}
