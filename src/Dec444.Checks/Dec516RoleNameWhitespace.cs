// DEC-516 / DEC-545: whitespace-collapsed role name uniqueness (create + rename).
// Docs: Dec517 bodies carry the normalize compare; Dec480 untouched.
// SQL: live create/rename proofs when ADMIN_API + ISSUER + AUTH_CHECKS_DB are set.
using System.Text.RegularExpressions;
using Npgsql;

namespace Dec444.Checks;

public static class Dec516RoleNameWhitespace
{
    // Synthetic SA used only for this check (SSE2-FAKE-TEST-ONLY).
    static readonly Guid SaUser = Guid.Parse("5f0c3e1a-0064-4000-8000-000000000001");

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
        var sql480 = File.ReadAllText(Path.Combine(root, "src", "Auth.Data", "Migrations", "Dec480RoleNameUnique.sql"));
        var mig = File.ReadAllText(Path.Combine(root, "db", "migrations.sql"));
        var setup = File.ReadAllText(Path.Combine(root, "db", "setup.sh"));

        Ok("dec480-untouched-old-compare",
            sql480.Contains("WHERE lower(btrim(r.name)) = lower(btrim(p_name))", StringComparison.Ordinal)
            && !sql480.Contains("regexp_replace(btrim(r.name)", StringComparison.Ordinal));
        var norm = "lower(regexp_replace(btrim(r.name), '\\s+', ' ', 'g'))";
        var normP = "lower(regexp_replace(btrim(p_name), '\\s+', ' ', 'g'))";
        Ok("dec517-create-normalize-compare",
            sql517.Contains("CREATE OR REPLACE FUNCTION auth.create_custom_role", StringComparison.Ordinal)
            && sql517.Contains(norm, StringComparison.Ordinal)
            && sql517.Contains(normP, StringComparison.Ordinal));
        Ok("dec517-rename-normalize-compare",
            sql517.Contains("CREATE OR REPLACE FUNCTION auth.rename_role(", StringComparison.Ordinal)
            && Regex.IsMatch(sql517, @"rename_role[\s\S]*?" + Regex.Escape(norm) + @"[\s\S]*?role_id IS DISTINCT FROM p_role"));
        Ok("dec517-keeps-optional-reason-guard",
            Regex.IsMatch(sql517, @"create_custom_role[\s\S]*?char_length\(btrim\(p_reason\)\)\s*>\s*0[\s\S]*?_validate_reason")
            && Regex.IsMatch(sql517, @"rename_role[\s\S]*?char_length\(btrim\(p_reason\)\)\s*>\s*0[\s\S]*?_validate_reason"));
        Ok("dec517-keeps-advisory-lock-and-name-taken",
            sql517.Contains("pg_advisory_xact_lock(87201480, 480)", StringComparison.Ordinal)
            && sql517.Contains("name_taken", StringComparison.Ordinal)
            && sql517.Contains("DETAIL = v_existing", StringComparison.Ordinal));
        Ok("migrations-sql-has-dec517-normalize",
            mig.Contains("20261124100000_Dec517SignoutConstraints", StringComparison.Ordinal)
            && mig.Contains("regexp_replace(btrim(r.name), '\\s+', ' ', 'g')", StringComparison.Ordinal));
        Ok("reclaim-list-exactly-five",
            setup.Contains("'auth.save_role_levels(text, integer, jsonb, text)'", StringComparison.Ordinal)
            && setup.Contains("'auth.screen_level_for_wire(text, text)'", StringComparison.Ordinal)
            && setup.Contains("'auth.create_custom_role(text, text)'", StringComparison.Ordinal)
            && setup.Contains("'auth.rename_role(text, text, integer, text)'", StringComparison.Ordinal)
            && setup.Contains("ALTER TABLE auth.location OWNER", StringComparison.Ordinal)
            && !setup.Contains("'auth.begin_request(text)'", StringComparison.Ordinal)
            && !setup.Contains("'auth.set_role_active", StringComparison.Ordinal)
            && !Regex.IsMatch(setup, @"ALTER TABLE auth\.login_cutoff OWNER")
            && !Regex.IsMatch(setup, @"ALTER TABLE auth\.admin_assignment OWNER"));

        Console.WriteLine($"dec516-docs: pass={pass} fail={fail}");
        return fail == 0 ? 0 : 1;
    }

    public static async Task<int> RunSqlAsync()
    {
        var docs = RunDocs();
        var adminCs = Environment.GetEnvironmentVariable("ADMIN_API_CONNECTION_STRING") ?? "";
        var issuerCs = Environment.GetEnvironmentVariable("ISSUER_CONNECTION_STRING") ?? "";
        var ownerCs = Environment.GetEnvironmentVariable("CONNECTION_STRING") ?? "";
        var db = Environment.GetEnvironmentVariable("AUTH_CHECKS_DB") ?? "";
        if (adminCs.Length == 0 || issuerCs.Length == 0 || ownerCs.Length == 0 || db.Length == 0)
        {
            Console.WriteLine("SKIP dec516-sql: set AUTH_CHECKS_DB, CONNECTION_STRING, ADMIN_API_CONNECTION_STRING, ISSUER_CONNECTION_STRING");
            return docs;
        }

        var pass = 0;
        var fail = 0;
        void Ok(string name, bool cond, string? detail = null)
        {
            if (cond) { pass++; Console.WriteLine($"PASS {name}"); }
            else { fail++; Console.WriteLine($"FAIL {name}{(detail is null ? "" : " :: " + detail)}"); }
        }

        await EnsureSaAsync(ownerCs);

        var stamp = Guid.NewGuid().ToString("N")[..8];
        await using var admin = new NpgsqlConnection(adminCs);
        await admin.OpenAsync();
        await using var tx = await admin.BeginTransactionAsync();
        var token = await MintAsync(issuerCs, SaUser);
        await Exec(admin, tx, "SELECT auth.begin_request($1)", token);

        // Baseline role "Ops Lead"
        var baseName = "Ops Lead " + stamp;
        var baseId = await Scalar<string>(admin, tx, "SELECT auth.create_custom_role($1, $2)", baseName, DBNull.Value);
        Ok("create-baseline-ops-lead", !string.IsNullOrEmpty(baseId), baseId);
        var stored = await Scalar<string>(admin, tx, "SELECT name FROM auth.role WHERE role_id = $1", baseId!);
        Ok("stored-name-as-typed", stored == baseName, stored);

        // 'Ops  Lead' vs 'Ops Lead' → name_taken on create
        var (c1Ok, c1Code, c1Detail) = await TryCreate(admin, tx, "Ops  Lead " + stamp, null);
        Ok("create-double-space-name_taken", !c1Ok && c1Code == "name_taken", $"ok={c1Ok} code={c1Code} detail={c1Detail}");

        // tab/newline inner whitespace → name_taken
        var (c2Ok, c2Code, _) = await TryCreate(admin, tx, "Ops\tLead " + stamp, null);
        Ok("create-tab-inner-name_taken", !c2Ok && c2Code == "name_taken", $"ok={c2Ok} code={c2Code}");
        var (c3Ok, c3Code, _) = await TryCreate(admin, tx, "Ops\nLead " + stamp, null);
        Ok("create-newline-inner-name_taken", !c3Ok && c3Code == "name_taken", $"ok={c3Ok} code={c3Code}");

        // case + outer spaces → name_taken
        var (c4Ok, c4Code, _) = await TryCreate(admin, tx, "  ops lead " + stamp + "  ", null);
        Ok("create-case-outer-spaces-name_taken", !c4Ok && c4Code == "name_taken", $"ok={c4Ok} code={c4Code}");

        // Genuinely different name succeeds; no reason (DEC-532 / DEC-468)
        var otherName = "Ops Lead Distinct " + stamp;
        var (c5Ok, c5Code, _) = await TryCreate(admin, tx, otherName, null);
        Ok("create-distinct-no-reason-ok", c5Ok, $"ok={c5Ok} code={c5Code}");

        // Rename clash: rename distinct → "Ops  Lead {stamp}" should name_taken
        var otherId = await Scalar<string>(admin, tx, "SELECT role_id FROM auth.role WHERE name = $1", otherName);
        var ver = await Scalar<int>(admin, tx, "SELECT version FROM auth.role WHERE role_id = $1", otherId!);
        var (r1Ok, r1Code, _) = await TryRename(admin, tx, otherId!, "Ops  Lead " + stamp, ver, null);
        Ok("rename-double-space-name_taken", !r1Ok && r1Code == "name_taken", $"ok={r1Ok} code={r1Code}");

        // Rename to own name with extra spaces — self excluded → succeeds; stores spaced name
        var baseVer = await Scalar<int>(admin, tx, "SELECT version FROM auth.role WHERE role_id = $1", baseId!);
        var spacedOwn = "Ops  Lead " + stamp;
        var (r2Ok, r2Code, _) = await TryRename(admin, tx, baseId!, spacedOwn, baseVer, null);
        Ok("rename-own-extra-spaces-succeeds", r2Ok, $"ok={r2Ok} code={r2Code} (self-conflict: role_id excluded from compare → no name_taken)");
        var after = await Scalar<string>(admin, tx, "SELECT name FROM auth.role WHERE role_id = $1", baseId!);
        Ok("rename-own-stores-spaced-as-typed", after == spacedOwn, after);
        Console.WriteLine(
            "NOTE self-conflict-behavior: rename to own name with collapsed-equal whitespace " +
            "succeeds because compare excludes role_id IS DISTINCT FROM p_role; stored name is as typed (not normalised).");

        await tx.RollbackAsync(); // synthetic only — leave no roles
        Console.WriteLine($"dec516-sql: pass={pass} fail={fail}");
        return fail == 0 && docs == 0 ? 0 : 1;
    }

    static async Task EnsureSaAsync(string ownerCs)
    {
        await using var c = new NpgsqlConnection(ownerCs);
        await c.OpenAsync();
        // Owner may only SELECT auth tables after kit; use SECURITY DEFINER paths where possible.
        // Plant via seed-shaped inserts when owner still has rights (fresh migrate before definer),
        // otherwise rely on --seed having loaded req064-example-assignments.
        try
        {
            await using var cmd = new NpgsqlCommand(
                """
                INSERT INTO auth.app_user (user_id, partner_id, status, locked_until) VALUES
                  ($1, NULL, 'active', NULL)
                ON CONFLICT (user_id) DO NOTHING;
                INSERT INTO auth.admin_assignment (
                  assignment_id, user_id, role_id, scope_kind, partner_id, location_id,
                  status, version, granted_by, granted_at, revoked_at)
                VALUES (
                  '5f0c3e1a-0064-4000-8000-0000000000a1', $1, 'super_admin', 'global',
                  NULL, NULL, 'active', 1, $1, now(), NULL)
                ON CONFLICT (assignment_id) DO NOTHING;
                """, c);
            cmd.Parameters.AddWithValue(SaUser);
            await cmd.ExecuteNonQueryAsync();
        }
        catch (PostgresException)
        {
            // After definer-owner the login owner cannot INSERT; seed must already provide SA.
        }
    }

    static async Task<string> MintAsync(string issuerCs, Guid user)
    {
        await using var c = new NpgsqlConnection(issuerCs);
        await c.OpenAsync();
        await using var cmd = new NpgsqlCommand("SELECT auth.open_session($1, $2, $3, $4, $5)", c);
        cmd.Parameters.AddWithValue("https://auth-data.test.invalid");
        cmd.Parameters.AddWithValue(user.ToString("D"));
        cmd.Parameters.AddWithValue(Guid.NewGuid());
        cmd.Parameters.AddWithValue(DateTimeOffset.UtcNow.AddMinutes(5));
        cmd.Parameters.AddWithValue(DateTime.UtcNow);
        return (string)(await cmd.ExecuteScalarAsync())!;
    }

    static async Task<(bool Ok, string Code, string? Detail)> TryCreate(
        NpgsqlConnection c, NpgsqlTransaction tx, string name, string? reason)
    {
        try
        {
            await using var cmd = new NpgsqlCommand("SELECT auth.create_custom_role($1, $2)", c, tx);
            cmd.Parameters.AddWithValue(name);
            cmd.Parameters.AddWithValue((object?)reason ?? DBNull.Value);
            await cmd.ExecuteScalarAsync();
            return (true, "", null);
        }
        catch (PostgresException ex)
        {
            return (false, ex.MessageText, ex.Detail);
        }
    }

    static async Task<(bool Ok, string Code, string? Detail)> TryRename(
        NpgsqlConnection c, NpgsqlTransaction tx, string roleId, string name, int ver, string? reason)
    {
        try
        {
            await using var cmd = new NpgsqlCommand(
                "SELECT auth.rename_role($1, $2, $3, $4)", c, tx);
            cmd.Parameters.AddWithValue(roleId);
            cmd.Parameters.AddWithValue(name);
            cmd.Parameters.AddWithValue(ver);
            cmd.Parameters.AddWithValue((object?)reason ?? DBNull.Value);
            await cmd.ExecuteScalarAsync();
            return (true, "", null);
        }
        catch (PostgresException ex)
        {
            return (false, ex.MessageText, ex.Detail);
        }
    }

    static async Task Exec(NpgsqlConnection c, NpgsqlTransaction tx, string sql, params object?[] ps)
    {
        await using var cmd = new NpgsqlCommand(sql, c, tx);
        foreach (var p in ps) cmd.Parameters.Add(new NpgsqlParameter { Value = p ?? DBNull.Value });
        await cmd.ExecuteNonQueryAsync();
    }

    static async Task<T> Scalar<T>(NpgsqlConnection c, NpgsqlTransaction tx, string sql, params object?[] ps)
    {
        await using var cmd = new NpgsqlCommand(sql, c, tx);
        foreach (var p in ps) cmd.Parameters.Add(new NpgsqlParameter { Value = p ?? DBNull.Value });
        var v = await cmd.ExecuteScalarAsync();
        if (v is null or DBNull) return default!;
        return (T)Convert.ChangeType(v, typeof(T));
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
