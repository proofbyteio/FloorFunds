// DEC-554 / DEC-560 / DEC-561: NOT VALID NANP phone CHECKs alongside *_phone_e164.
using System.Text.RegularExpressions;
using Npgsql;

namespace Dec444.Checks;

public static class Dec554PhoneNanpChecks
{
    // Passes partner_phone_e164 (^\\+[1-9][0-9]{1,14}$) but fails NANP (NPA starts with 1).
    const string BadNanpOkE164 = "+11234567890";

    public static int RunDocs()
    {
        var pass = 0;
        var fail = 0;
        void Ok(string name, bool cond, string? detail = null)
        {
            if (cond) { pass++; Console.WriteLine($"PASS {name}"); }
            else { fail++; Console.WriteLine($"FAIL {name}{(detail is null ? "" : " :: " + detail)}"); }
        }

        var root = RepoRoot();
        // DEC-574 moved the NOT VALID NANP CHECKs out of Dec517SignoutConstraints.sql into their own migration; this check kept reading
        // the old file and failed. The NANP CHECKs are asserted against the new file; the old one must still not drop the e164 CHECKs.
        var sql574 = ApiSource.ReadLf(Path.Combine(root, "src", "Auth.Data", "Migrations", "Dec574PhoneNanp.sql"));
        var sql517 = ApiSource.ReadLf(Path.Combine(root, "src", "Auth.Data", "Migrations", "Dec517SignoutConstraints.sql"));
        var sql = sql574;
        var mig = ApiSource.ReadLf(Path.Combine(root, "db", "migrations.sql"));

        Ok("dec574-has-three-nanp-checks",
            sql.Contains("partner_phone_nanp", StringComparison.Ordinal)
            && sql.Contains("client_phone_nanp", StringComparison.Ordinal)
            && sql.Contains("location_phone_nanp", StringComparison.Ordinal)
            && sql.Contains("NOT VALID", StringComparison.Ordinal));
        Ok("nanp-regex",
            sql.Contains(@"^\+1[2-9][0-9]{2}[2-9][0-9]{6}$", StringComparison.Ordinal)
            || sql.Contains("^\\+1[2-9][0-9]{2}[2-9][0-9]{6}$", StringComparison.Ordinal));
        Ok("location-allows-null",
            Regex.IsMatch(sql, @"location_phone_nanp[\s\S]*?phone IS NULL OR phone ~"));
        Ok("keeps-e164-checks-in-migrations",
            mig.Contains("partner_phone_e164", StringComparison.Ordinal)
            && mig.Contains("client_phone_e164", StringComparison.Ordinal)
            && mig.Contains("location_phone_e164", StringComparison.Ordinal)
            && mig.Contains("partner_phone_nanp", StringComparison.Ordinal));
        Ok("does-not-drop-e164",
            new[] { sql574, sql517 }.All(s =>
                !Regex.IsMatch(s, @"DROP CONSTRAINT\s+partner_phone_e164", RegexOptions.IgnoreCase)
                && !Regex.IsMatch(s, @"DROP CONSTRAINT\s+client_phone_e164", RegexOptions.IgnoreCase)
                && !Regex.IsMatch(s, @"DROP CONSTRAINT\s+location_phone_e164", RegexOptions.IgnoreCase)));

        Console.WriteLine($"dec554-docs: pass={pass} fail={fail}");
        return fail == 0 ? 0 : 1;
    }

    public static async Task<int> RunSqlAsync()
    {
        var docs = RunDocs();
        // Live SQL skip: PM DIRECTION Q2 (plan 2026-11-24 08:14) — run when CONNECTION_STRING and
        // AUTH_CHECKS_DB are set (throwaway kit only). Dec554 SQL never uses SUPERUSER_CONNECTION_STRING.
        var ownerCs = Environment.GetEnvironmentVariable("CONNECTION_STRING") ?? "";
        var db = Environment.GetEnvironmentVariable("AUTH_CHECKS_DB") ?? "";
        if (string.IsNullOrWhiteSpace(ownerCs) || string.IsNullOrWhiteSpace(db))
        {
            Console.WriteLine("SKIP dec554-sql: set AUTH_CHECKS_DB and CONNECTION_STRING");
            return docs;
        }

        var pass = 0;
        var fail = 0;
        void Ok(string name, bool cond, string? detail = null)
        {
            if (cond) { pass++; Console.WriteLine($"PASS {name}"); }
            else { fail++; Console.WriteLine($"FAIL {name}{(detail is null ? "" : " :: " + detail)}"); }
        }

        await using var c = new NpgsqlConnection(ownerCs);
        await c.OpenAsync();

        await using (var q = new NpgsqlCommand(
            "SELECT conname, convalidated FROM pg_constraint WHERE conname = ANY($1)", c))
        {
            q.Parameters.Add(new()
            {
                Value = new[] { "partner_phone_nanp", "client_phone_nanp", "location_phone_nanp",
                    "partner_phone_e164", "client_phone_e164", "location_phone_e164" },
            });
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var unvalidated = 0;
            await using var r = await q.ExecuteReaderAsync();
            while (await r.ReadAsync())
            {
                seen.Add(r.GetString(0));
                if (!r.GetBoolean(1) && r.GetString(0).EndsWith("_nanp", StringComparison.Ordinal))
                    unvalidated++;
            }
            Ok("constraints-present",
                seen.Contains("partner_phone_nanp") && seen.Contains("client_phone_nanp")
                && seen.Contains("location_phone_nanp")
                && seen.Contains("partner_phone_e164") && seen.Contains("client_phone_e164")
                && seen.Contains("location_phone_e164"),
                string.Join(",", seen.OrderBy(x => x)));
            Ok("nanp-not-validated", unvalidated == 3, $"unvalidated={unvalidated}");
        }

        // New UPDATE of a bad NANP that still matches E.164 must be refused (23514).
        try
        {
            await using var tx = await c.BeginTransactionAsync();
            await using (var upd = new NpgsqlCommand(
                "UPDATE auth.partner SET phone = $1 WHERE partner_id = (SELECT partner_id FROM auth.partner LIMIT 1)",
                c, tx))
            {
                upd.Parameters.AddWithValue(BadNanpOkE164);
                var n = await upd.ExecuteNonQueryAsync();
                if (n == 0)
                    Ok("new-bad-update-refused", false, "no partner row to update");
                else
                    Ok("new-bad-update-refused", false, "update unexpectedly succeeded");
            }
            await tx.RollbackAsync();
        }
        catch (PostgresException ex)
        {
            Ok("new-bad-update-refused", ex.SqlState == "23514", $"sqlstate={ex.SqlState}");
        }

        // Optional: pre-existing bad row planted before upgrade (env DEC554_BAD_PARTNER_ID).
        var badId = Environment.GetEnvironmentVariable("DEC554_BAD_PARTNER_ID");
        if (!string.IsNullOrEmpty(badId) && Guid.TryParse(badId, out var pid))
        {
            await using var q = new NpgsqlCommand(
                "SELECT phone FROM auth.partner WHERE partner_id = $1", c);
            q.Parameters.AddWithValue(pid);
            var phone = (string?)await q.ExecuteScalarAsync();
            Ok("preexisting-bad-row-survives", phone == BadNanpOkE164, $"phone={phone}");
        }
        else
        {
            Console.WriteLine("SKIP preexisting-bad-row-survives: set DEC554_BAD_PARTNER_ID after inplace plant");
        }

        Console.WriteLine($"dec554-sql: pass={pass} fail={fail}");
        return docs != 0 || fail != 0 ? 1 : 0;
    }

    static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "src", "Auth.Data")))
                return dir.FullName;
            dir = dir.Parent;
        }
        return Directory.GetCurrentDirectory();
    }
}
