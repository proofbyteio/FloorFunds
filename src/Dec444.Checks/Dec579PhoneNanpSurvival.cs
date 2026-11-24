// DEC-579: fresh-DB NOT VALID NANP survival + docs against Dec574 migration (not Dec517).
// Replaces the silently-skipped preexisting-bad-row check from Dec554PhoneNanpChecks.
using System.Text.RegularExpressions;
using Npgsql;

namespace Dec444.Checks;

public static class Dec579PhoneNanpSurvival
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
        var sql517 = File.ReadAllText(Path.Combine(root, "src", "Auth.Data", "Migrations", "Dec517SignoutConstraints.sql"));
        var sql574 = File.ReadAllText(Path.Combine(root, "src", "Auth.Data", "Migrations", "Dec574PhoneNanp.sql"));
        var mig = File.ReadAllText(Path.Combine(root, "db", "migrations.sql"));

        Ok("dec517-has-no-nanp-checks",
            !sql517.Contains("partner_phone_nanp", StringComparison.Ordinal)
            && !sql517.Contains("client_phone_nanp", StringComparison.Ordinal)
            && !sql517.Contains("location_phone_nanp", StringComparison.Ordinal));
        Ok("dec574-has-three-nanp-checks",
            sql574.Contains("partner_phone_nanp", StringComparison.Ordinal)
            && sql574.Contains("client_phone_nanp", StringComparison.Ordinal)
            && sql574.Contains("location_phone_nanp", StringComparison.Ordinal)
            && sql574.Contains("NOT VALID", StringComparison.Ordinal));
        Ok("nanp-regex",
            sql574.Contains(@"^\+1[2-9][0-9]{2}[2-9][0-9]{6}$", StringComparison.Ordinal)
            || sql574.Contains("^\\+1[2-9][0-9]{2}[2-9][0-9]{6}$", StringComparison.Ordinal));
        Ok("location-allows-null",
            Regex.IsMatch(sql574, @"location_phone_nanp[\s\S]*?phone IS NULL OR phone ~"));
        Ok("keeps-e164-checks-in-migrations",
            mig.Contains("partner_phone_e164", StringComparison.Ordinal)
            && mig.Contains("client_phone_e164", StringComparison.Ordinal)
            && mig.Contains("location_phone_e164", StringComparison.Ordinal)
            && mig.Contains("20261124110000_Dec574PhoneNanp", StringComparison.Ordinal)
            && mig.Contains("partner_phone_nanp", StringComparison.Ordinal));
        Ok("does-not-drop-e164",
            !Regex.IsMatch(sql574, @"DROP CONSTRAINT\s+partner_phone_e164", RegexOptions.IgnoreCase)
            && !Regex.IsMatch(sql574, @"DROP CONSTRAINT\s+client_phone_e164", RegexOptions.IgnoreCase)
            && !Regex.IsMatch(sql574, @"DROP CONSTRAINT\s+location_phone_e164", RegexOptions.IgnoreCase));

        Console.WriteLine($"dec579-docs: pass={pass} fail={fail}");
        return fail == 0 ? 0 : 1;
    }

    public static async Task<int> RunSqlAsync()
    {
        var docs = RunDocs();
        var ownerCs = Environment.GetEnvironmentVariable("CONNECTION_STRING") ?? "";
        var db = Environment.GetEnvironmentVariable("AUTH_CHECKS_DB") ?? "";
        if (ownerCs.Length == 0 || db.Length == 0)
        {
            Console.Error.WriteLine("refuse: set AUTH_CHECKS_DB and CONNECTION_STRING for dec579-sql");
            return 2;
        }

        // Plant/DROP/ADD need a role that owns auth.location (often *_auth_owner) and bypasses RLS.
        // Throwaway suites use SUPERUSER_CONNECTION_STRING or postgres trust on the kit host/port.
        var ddlCs = Environment.GetEnvironmentVariable("SUPERUSER_CONNECTION_STRING");
        if (string.IsNullOrWhiteSpace(ddlCs))
        {
            var b = new NpgsqlConnectionStringBuilder(ownerCs)
            {
                Username = "postgres",
                Password = "",
                Database = db,
            };
            ddlCs = b.ConnectionString;
        }

        var pass = 0;
        var fail = 0;
        void Ok(string name, bool cond, string? detail = null)
        {
            if (cond) { pass++; Console.WriteLine($"PASS {name}"); }
            else { fail++; Console.WriteLine($"FAIL {name}{(detail is null ? "" : " :: " + detail)}"); }
        }

        var root = RepoRoot();
        var sql574 = File.ReadAllText(Path.Combine(root, "src", "Auth.Data", "Migrations", "Dec574PhoneNanp.sql"));

        await using var c = new NpgsqlConnection(ddlCs);
        await c.OpenAsync();

        // Reproduce DEC-579 sequence on this kit: drop NANP → plant bad rows → re-apply Dec574.
        foreach (var ddl in new[]
                 {
                     "ALTER TABLE auth.partner DROP CONSTRAINT IF EXISTS partner_phone_nanp",
                     "ALTER TABLE auth.client DROP CONSTRAINT IF EXISTS client_phone_nanp",
                     "ALTER TABLE auth.location DROP CONSTRAINT IF EXISTS location_phone_nanp",
                 })
        {
            await using var drop = new NpgsqlCommand(ddl, c);
            await drop.ExecuteNonQueryAsync();
        }

        // Synthetic org chain (kit seed is partners-only). Superuser bypasses RLS.
        Guid partnerId;
        await using (var q = new NpgsqlCommand(
            "SELECT partner_id FROM auth.partner ORDER BY partner_id LIMIT 1", c))
        {
            var v = await q.ExecuteScalarAsync();
            if (v is not Guid g)
            {
                Console.Error.WriteLine("refuse: need at least one partner row (setup --seed)");
                return 2;
            }
            partnerId = g;
        }

        var clientId = Guid.CreateVersion7();
        var locationId = Guid.CreateVersion7();
        await using (var updP = new NpgsqlCommand(
            "UPDATE auth.partner SET phone = $1 WHERE partner_id = $2", c))
        {
            updP.Parameters.AddWithValue(BadNanpOkE164);
            updP.Parameters.AddWithValue(partnerId);
            await updP.ExecuteNonQueryAsync();
        }
        await using (var insC = new NpgsqlCommand(
            """
            INSERT INTO auth.client (
              client_id, partner_id, name, address_line_1, address_line_2, city, country, region,
              postal_code, phone, email, time_zone, status)
            SELECT $1, $2,
                   'DEC579 Client ' || substr(md5($1::text), 1, 8),
                   p.address_line_1, p.address_line_2, p.city, p.country, p.region,
                   p.postal_code, $3, p.email, p.time_zone, 'active'
            FROM auth.partner p WHERE p.partner_id = $2
            """, c))
        {
            insC.Parameters.AddWithValue(clientId);
            insC.Parameters.AddWithValue(partnerId);
            insC.Parameters.AddWithValue(BadNanpOkE164);
            await insC.ExecuteNonQueryAsync();
        }
        await using (var insL = new NpgsqlCommand(
            """
            INSERT INTO auth.location (
              location_id, partner_id, client_id, slug, name, address_line_1, address_line_2, city, country, region,
              postal_code, phone, email, time_zone, status)
            SELECT $1, $2, $3,
                   'dec579-' || substr(md5($1::text), 1, 12),
                   'DEC579 Loc ' || substr(md5($1::text), 1, 8),
                   c.address_line_1, c.address_line_2, c.city, c.country, c.region,
                   c.postal_code, $4, c.email, c.time_zone, 'active'
            FROM auth.client c WHERE c.client_id = $3
            """, c))
        {
            insL.Parameters.AddWithValue(locationId);
            insL.Parameters.AddWithValue(partnerId);
            insL.Parameters.AddWithValue(clientId);
            insL.Parameters.AddWithValue(BadNanpOkE164);
            await insL.ExecuteNonQueryAsync();
        }

        string PhoneOf(string sql, Guid id)
        {
            using var q = new NpgsqlCommand(sql, c);
            q.Parameters.AddWithValue(id);
            return (string)q.ExecuteScalar()!;
        }

        var beforeP = PhoneOf("SELECT phone FROM auth.partner WHERE partner_id = $1", partnerId);
        var beforeC = PhoneOf("SELECT phone FROM auth.client WHERE client_id = $1", clientId);
        var beforeL = PhoneOf("SELECT phone FROM auth.location WHERE location_id = $1", locationId);
        Ok("planted-bad-nanp-bytes",
            beforeP == BadNanpOkE164 && beforeC == BadNanpOkE164 && beforeL == BadNanpOkE164,
            $"p={beforeP} c={beforeC} l={beforeL}");

        await using (var apply = new NpgsqlCommand(sql574, c))
            await apply.ExecuteNonQueryAsync();

        var afterP = PhoneOf("SELECT phone FROM auth.partner WHERE partner_id = $1", partnerId);
        var afterC = PhoneOf("SELECT phone FROM auth.client WHERE client_id = $1", clientId);
        var afterL = PhoneOf("SELECT phone FROM auth.location WHERE location_id = $1", locationId);
        Ok("preexisting-bad-row-survives-byte-unchanged",
            afterP == beforeP && afterC == beforeC && afterL == beforeL
            && afterP == BadNanpOkE164,
            $"p={afterP} c={afterC} l={afterL}");

        await using (var q = new NpgsqlCommand(
            "SELECT conname, convalidated FROM pg_constraint WHERE conname = ANY($1)", c))
        {
            q.Parameters.Add(new()
            {
                Value = new[]
                {
                    "partner_phone_nanp", "client_phone_nanp", "location_phone_nanp",
                    "partner_phone_e164", "client_phone_e164", "location_phone_e164",
                },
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

        try
        {
            await using var tx = await c.BeginTransactionAsync();
            await using (var upd = new NpgsqlCommand(
                "UPDATE auth.partner SET phone = $1 WHERE partner_id = $2", c, tx))
            {
                upd.Parameters.AddWithValue("+11239999999");
                upd.Parameters.AddWithValue(partnerId);
                await upd.ExecuteNonQueryAsync();
            }
            await tx.RollbackAsync();
            Ok("new-bad-update-refused", false, "update unexpectedly succeeded");
        }
        catch (PostgresException ex)
        {
            Ok("new-bad-update-refused", ex.SqlState == "23514", $"sqlstate={ex.SqlState}");
        }

        try
        {
            await using var tx = await c.BeginTransactionAsync();
            await using (var ins = new NpgsqlCommand(
                """
                INSERT INTO auth.partner (
                  partner_id, name, address_line_1, address_line_2, city, country, region, postal_code,
                  phone, email, time_zone, status)
                SELECT gen_random_uuid(),
                       'DEC579 Bad ' || substr(md5(random()::text), 1, 8),
                       address_line_1, address_line_2, city, country, region, postal_code,
                       $1, email, time_zone, status
                FROM auth.partner WHERE partner_id = $2
                """, c, tx))
            {
                ins.Parameters.AddWithValue("+11238887777");
                ins.Parameters.AddWithValue(partnerId);
                await ins.ExecuteNonQueryAsync();
            }
            await tx.RollbackAsync();
            Ok("new-bad-insert-refused", false, "insert unexpectedly succeeded");
        }
        catch (PostgresException ex)
        {
            Ok("new-bad-insert-refused", ex.SqlState == "23514", $"sqlstate={ex.SqlState}");
        }

        try
        {
            await using var tx = await c.BeginTransactionAsync();
            await using (var upd = new NpgsqlCommand(
                "UPDATE auth.location SET phone = NULL WHERE location_id = $1", c, tx))
            {
                upd.Parameters.AddWithValue(locationId);
                await upd.ExecuteNonQueryAsync();
            }
            await using (var q = new NpgsqlCommand(
                "SELECT phone IS NULL FROM auth.location WHERE location_id = $1", c, tx))
            {
                q.Parameters.AddWithValue(locationId);
                var isNull = (bool)(await q.ExecuteScalarAsync())!;
                Ok("location-null-phone-ok", isNull);
            }
            await tx.RollbackAsync();
        }
        catch (Exception ex)
        {
            Ok("location-null-phone-ok", false, ex.Message);
        }

        Console.WriteLine($"dec579-sql: pass={pass} fail={fail}");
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
