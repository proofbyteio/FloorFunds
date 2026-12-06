using System.Text.Json;
using System.Text.Json.Nodes;
using Npgsql;
using NpgsqlTypes;

namespace Admin.Api;

// Sign-in rules (database sign-in, stage 2).
//   /api/sign-in-rules                          the password-expiry rule for Super, Partner and Client Admins.
//                                               Super Admin only, to read and to change.
//   /api/orgs/locations/{id}/sign-in-rules      one location's sign-in settings, shown on the Location options page:
//                                               database or Entra; for the database, authenticator required and
//                                               password expiry; for Entra, the tenant.
//                                               Read with View on location_options; change is Super Admin and
//                                               Partner Admin with Edit, the same people as Location options.
//   /api/users                                  create a Partner Admin, Client Admin or location user.
// The database functions make the same decisions again; this file only gives the refusals their HTTP shape.
// One part of the partial class LoginConfigApi; the class declaration and shared constants are in LoginConfigApi.cs.
public sealed partial class LoginConfigApi
{
    internal const int PasswordExpiryMinDays = 1, PasswordExpiryMaxDays = 365;
    internal const string PasswordExpiryMessage = "Enter a number of days from 1 to 365, or choose Never.";

    /// <summary>password_expiry_days: null (never) or a whole number from 1 to 365. The key must be present.</summary>
    internal static (bool Ok, int? Days) ReadExpiryDays(JsonElement o, List<FieldError> errs)
    {
        if (!o.TryGetProperty("password_expiry_days", out var v)) { errs.Add(new("password_expiry_days", PasswordExpiryMessage)); return (false, null); }
        if (v.ValueKind == JsonValueKind.Null) return (true, null);
        if (v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) && n >= PasswordExpiryMinDays && n <= PasswordExpiryMaxDays) return (true, n);
        errs.Add(new("password_expiry_days", PasswordExpiryMessage));
        return (false, null);
    }

    async Task<(long Expected, JsonElement Body)> ReadRuleWriteAsync(HttpContext ctx, Caller who)
    {
        var im = ctx.Request.Headers.IfMatch;
        if (im.Count == 0) throw Err(428, "precondition_required");
        if (im.Count != 1 || PrbIfMatchRe.Match(im[0] ?? "") is not { Success: true } m) throw Err(400, "if_match_invalid");
        var expected = long.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
        var read = await ReadBodyAsync(ctx);
        if (read.TimedOut) throw BodyTimeout(ctx, who);
        if (read.TooLarge) throw Err(413, "payload_too_large");
        if (ParseObject(read.Bytes) is not { } o) throw Err(400, "malformed_body");
        return (expected, o);
    }

    static async Task<JsonObject?> RuleJsonAsync(NpgsqlConnection c, NpgsqlTransaction tx, string sql, Guid? location)
    {
        await using var cmd = new NpgsqlCommand(sql, c, tx);
        if (location is { } id) cmd.Parameters.Add(new() { Value = id });
        return await cmd.ExecuteScalarAsync() is string s ? JsonNode.Parse(s) as JsonObject : null;
    }

    static async Task<JsonArray> RuleChangesAsync(NpgsqlConnection c, NpgsqlTransaction tx, Guid? location)
    {
        await using var cmd = new NpgsqlCommand(
            "SELECT change_id, at, actor_user_id, actor_name, before::text, after::text, row_version FROM auth.list_sign_in_rule_changes($1)", c, tx);
        cmd.Parameters.Add(new() { Value = (object?)location ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.Uuid });
        var items = new JsonArray();
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
            items.Add(new JsonObject
            {
                ["change_id"] = r.GetGuid(0).ToString("D"), ["at"] = T(r.GetFieldValue<DateTime>(1)), ["actor_user_id"] = r.GetGuid(2).ToString("D"),
                ["actor_name"] = r.IsDBNull(3) ? null : r.GetString(3),
                ["before"] = r.IsDBNull(4) ? null : JsonNode.Parse(r.GetString(4)), ["after"] = JsonNode.Parse(r.GetString(5)),
                ["row_version"] = r.GetInt64(6),
            });
        return items;
    }

    // ---------- The rule for Super, Partner and Client Admins ----------

    static JsonObject AdminRuleView(JsonObject saved) => new()
    {
        ["password_expiry_days"] = saved["password_expiry_days"]?.DeepClone(),
        ["row_version"] = saved["row_version"]!.GetValue<long>(),
        ["updated_at"] = saved["updated_at"]?.GetValue<string>(),
        ["updated_by"] = saved["updated_by_name"]?.GetValue<string>(),
        ["can_edit"] = true,
    };

    public Task<IResult> GetAdminSignInRuleAsync(HttpContext ctx) => Run(ctx, async (Caller who, NpgsqlConnection c, NpgsqlTransaction tx) =>
    {
        if (!who.IsSuper) throw Err(403, "forbidden");
        var saved = await RuleJsonAsync(c, tx, "SELECT auth.get_admin_sign_in_rule()::text", null) ?? throw Err(404, "not_found");
        await tx.CommitAsync();
        return Json(200, AdminRuleView(saved));
    });

    public Task<IResult> AdminSignInRuleChangesAsync(HttpContext ctx) => Run(ctx, async (Caller who, NpgsqlConnection c, NpgsqlTransaction tx) =>
    {
        if (!who.IsSuper) throw Err(403, "forbidden");
        var items = await RuleChangesAsync(c, tx, null);
        await tx.CommitAsync();
        return Json(200, new JsonObject { ["items"] = items });
    });

    public Task<IResult> PutAdminSignInRuleAsync(HttpContext ctx) => Run(ctx, async (Caller who, NpgsqlConnection c, NpgsqlTransaction tx) =>
    {
        if (!who.IsSuper) throw Err(403, "forbidden");
        var (expected, o) = await ReadRuleWriteAsync(ctx, who);
        var errs = new List<FieldError>();
        var (ok, days) = ReadExpiryDays(o, errs);
        if (!ok) throw Validation(errs);
        long wrote;
        await using (var up = new NpgsqlCommand("SELECT auth.save_admin_sign_in_rule($1, $2, $3)", c, tx))
        {
            up.Parameters.Add(new() { Value = expected });
            up.Parameters.Add(new() { Value = (object?)days ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.Integer });
            up.Parameters.Add(new() { Value = (object?)who.Id.UserName ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.Text });
            wrote = await up.ExecuteScalarAsync() switch { long l => l, int i => i, _ => 0L };
        }
        var current = await RuleJsonAsync(c, tx, "SELECT auth.get_admin_sign_in_rule()::text", null) ?? throw Err(404, "not_found");
        if (wrote == 0)
        {
            var version = current["row_version"]!.GetValue<long>();
            await tx.RollbackAsync();
            throw Err(409, "concurrency_conflict", b => b["current_row_version"] = version);
        }
        await tx.CommitAsync();
        return Json(200, AdminRuleView(current));
    });

    // ---------- One location's rules ----------

    static JsonObject LocationRuleView(
        Caller who, (Guid Id, Guid PartnerId, Guid? ClientId, string? ClientName, string? PartnerName, string Slug, string Name, OrgAddress? Address, string Status) loc,
        JsonObject? saved) => new()
    {
        ["location_id"] = loc.Id.ToString("D"),
        ["name"] = loc.Name,
        ["client_name"] = loc.ClientName,
        ["status"] = loc.Status,
        ["saved"] = saved is not null,
        // Nothing saved yet: the database, an authenticator is required and passwords never expire.
        ["method"] = saved?["method"]?.GetValue<string>() ?? "database",
        ["entra_tenant_id"] = saved?["entra_tenant_id"]?.GetValue<string>(),
        ["authenticator_required"] = saved?["authenticator_required"]?.GetValue<bool>() ?? true,
        ["password_expiry_days"] = saved?["password_expiry_days"]?.DeepClone(),
        ["row_version"] = saved?["row_version"]?.GetValue<long>() ?? 0L,
        ["updated_at"] = saved?["updated_at"]?.GetValue<string>(),
        ["updated_by"] = saved?["updated_by_name"]?.GetValue<string>(),
        ["can_edit"] = MayEditLocationOptions(who) && loc.Status == "active",
    };

    public Task<IResult> GetLocationSignInRuleAsync(HttpContext ctx, string id) => Run(ctx, async (Caller who, NpgsqlConnection c, NpgsqlTransaction tx) =>
    {
        if (!who.MayReadLocations) throw Err(403, "forbidden");
        await EnsureLevel(who, ScreenLevels.LocationOptions, ScreenLevels.View);
        var loc = await LocationForOptionsAsync(who, c, tx, id);
        var saved = await RuleJsonAsync(c, tx, "SELECT auth.get_location_sign_in_rule($1)::text", loc.Id);
        await tx.CommitAsync();
        return Json(200, LocationRuleView(who, loc, saved));
    });

    public Task<IResult> LocationSignInRuleChangesAsync(HttpContext ctx, string id) => Run(ctx, async (Caller who, NpgsqlConnection c, NpgsqlTransaction tx) =>
    {
        if (!who.MayReadLocations) throw Err(403, "forbidden");
        await EnsureLevel(who, ScreenLevels.LocationOptions, ScreenLevels.View);
        var loc = await LocationForOptionsAsync(who, c, tx, id);
        var items = await RuleChangesAsync(c, tx, loc.Id);
        await tx.CommitAsync();
        return Json(200, new JsonObject { ["items"] = items });
    });

    public Task<IResult> PutLocationSignInRuleAsync(HttpContext ctx, string id) => Run(ctx, async (Caller who, NpgsqlConnection c, NpgsqlTransaction tx) =>
    {
        // Decided before the body is read, and audited, as for Location options.
        if (!who.IsAdmin)
        {
            await WriteLevelDeniedAsync(who, ScreenLevels.LocationOptions, "edit", ScreenLevels.Edit);
            throw Err(403, "forbidden");
        }
        await EnsureLevel(who, ScreenLevels.LocationOptions, ScreenLevels.Edit);
        var loc = await LocationForOptionsAsync(who, c, tx, id);
        if (loc.Status == "inactive") throw Err(409, "org_inactive");
        var (expected, o) = await ReadRuleWriteAsync(ctx, who);
        await EnsureLocationEditAncestorsActiveAsync(c, tx, loc.ClientId, loc.PartnerId);

        var errs = new List<FieldError>();
        string? method = o.TryGetProperty("method", out var mv) && mv.ValueKind == JsonValueKind.String ? mv.GetString() : null;
        if (method is not ("database" or "entra")) errs.Add(new("method", "Choose Database or Microsoft Entra."));
        Guid? tenant = null;
        bool required = true;
        int? days = null;
        if (method == "entra")
        {
            // Entra decides its own second step and password age; only the tenant is kept.
            if (o.TryGetProperty("entra_tenant_id", out var tv) && tv.ValueKind == JsonValueKind.String
                && Guid.TryParseExact(tv.GetString()!.Trim(), "D", out var tid) && tid != Guid.Empty) tenant = tid;
            else errs.Add(new("entra_tenant_id", "Enter the Entra tenant ID, like 11111111-2222-3333-4444-555555555555."));
        }
        else if (method == "database")
        {
            if (o.TryGetProperty("authenticator_required", out var a) && a.ValueKind is JsonValueKind.True or JsonValueKind.False) required = a.GetBoolean();
            else errs.Add(new("authenticator_required", "Choose whether an authenticator is required."));
            (_, days) = ReadExpiryDays(o, errs);
        }
        if (errs.Count > 0) throw Validation(errs);

        long wrote;
        await using (var up = new NpgsqlCommand("SELECT auth.save_location_sign_in_rule($1, $2, $3, $4, $5, $6, $7)", c, tx))
        {
            up.Parameters.Add(new() { Value = loc.Id });
            up.Parameters.Add(new() { Value = expected });
            up.Parameters.Add(new() { Value = method! });
            up.Parameters.Add(new() { Value = (object?)tenant ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.Uuid });
            up.Parameters.Add(new() { Value = required });
            up.Parameters.Add(new() { Value = (object?)days ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.Integer });
            up.Parameters.Add(new() { Value = (object?)who.Id.UserName ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.Text });
            try { wrote = await up.ExecuteScalarAsync() switch { long l => l, int i => i, _ => 0L }; }
            catch (PostgresException e) when (e.MessageText == "sign_in_method_in_use")
            {
                // People already sign in to this location one way; changing it would lock them out.
                await tx.RollbackAsync();
                throw Err(409, "sign_in_method_in_use");
            }
        }
        var current = await RuleJsonAsync(c, tx, "SELECT auth.get_location_sign_in_rule($1)::text", loc.Id);
        if (wrote == 0)
        {
            var version = current?["row_version"]?.GetValue<long>() ?? 0L;
            await tx.RollbackAsync();
            throw Err(409, "concurrency_conflict", b => b["current_row_version"] = version);
        }
        await tx.CommitAsync();
        return Json(200, LocationRuleView(who, loc, current));
    });

    // ---------- POST /api/users ----------

    internal const int TemporaryPasswordHours = 24;
    internal const int PasswordIterations = 600_000;
    // No 0/O, 1/l/I: a temporary password is read aloud or copied by hand. Same as the login service's.
    const string TemporaryAlphabet = "ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnpqrstuvwxyz23456789";

    /// <summary>Four groups of five characters, always with a letter and a number.</summary>
    internal static string NewTemporaryPassword()
    {
        while (true)
        {
            var chars = new char[20];
            for (var i = 0; i < chars.Length; i++) chars[i] = TemporaryAlphabet[System.Security.Cryptography.RandomNumberGenerator.GetInt32(TemporaryAlphabet.Length)];
            var text = new string(chars);
            if (!text.Any(char.IsLetter) || !text.Any(char.IsDigit)) continue;
            return string.Join('-', Enumerable.Range(0, 4).Select(g => text.Substring(g * 5, 5)));
        }
    }

    /// <summary>
    /// Who may create which role. The database function decides again, by the caller's scope.
    /// Super Admin: any. Partner Admin: Client Admins and location users. Client Admin: location users.
    /// </summary>
    internal static bool MayCreateUser(Caller who, string role) => role switch
    {
        "partner_admin" => who.IsSuper,
        "client_admin" => who.IsSuper || who.IsPartnerAdmin,
        "supervisor" => who.IsSuper || who.IsPartnerAdmin || who.IsClientAdmin,
        _ => false,
    };

    public Task<IResult> CreateUserAsync(HttpContext ctx) => Run(ctx, async (Caller who, NpgsqlConnection c, NpgsqlTransaction tx) =>
    {
        if (!(who.IsSuper || who.IsPartnerAdmin || who.IsClientAdmin)) throw Err(403, "forbidden");
        await EnsureLevel(who, ScreenLevels.Users, ScreenLevels.Edit);
        var read = await ReadBodyAsync(ctx);
        if (read.TimedOut) throw BodyTimeout(ctx, who);
        if (read.TooLarge) throw Err(413, "payload_too_large");
        if (ParseObject(read.Bytes) is not { } o) throw Err(400, "malformed_body");

        string? Text(string key) => o.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()!.Trim() : null;
        Guid? Id(string key) => Text(key) is { } t && Guid.TryParseExact(t, "D", out var g) && g != Guid.Empty ? g : null;

        var errs = new List<FieldError>();
        var role = Text("role");
        if (role is not ("partner_admin" or "client_admin" or "supervisor")) { errs.Add(new("role", "Choose the kind of user.")); throw Validation(errs); }
        if (!MayCreateUser(who, role)) throw Err(403, "forbidden");

        Guid? partner = null, client = null;
        var locations = new List<Guid>();
        if (role == "partner_admin")
        {
            partner = Id("partner_id");
            if (partner is null) errs.Add(new("partner_id", "Select a partner."));
        }
        else
        {
            client = Id("client_id");
            if (client is null) errs.Add(new("client_id", "Select a client."));
        }
        if (role == "supervisor")
        {
            if (o.TryGetProperty("location_ids", out var arr) && arr.ValueKind == JsonValueKind.Array)
                foreach (var e in arr.EnumerateArray())
                    if (e.ValueKind == JsonValueKind.String && Guid.TryParseExact(e.GetString(), "D", out var g) && g != Guid.Empty) locations.Add(g);
                    else { locations.Clear(); break; }
            if (locations.Count is < 1 or > 50) errs.Add(new("location_ids", "Select at least one location."));
        }
        // Who the person is. The email is where they can be reached, and for Entra locations it is
        // also their Microsoft account.
        var firstName = System.Text.RegularExpressions.Regex.Replace(Text("first_name") ?? "", @"\s+", " ");
        var lastName = System.Text.RegularExpressions.Regex.Replace(Text("last_name") ?? "", @"\s+", " ");
        var email = (Text("email") ?? "").ToLowerInvariant();
        if (firstName.Length is < 1 or > 50 || firstName.Any(char.IsControl)) errs.Add(new("first_name", "Enter a first name of up to 50 characters."));
        if (lastName.Length is < 1 or > 50 || lastName.Any(char.IsControl)) errs.Add(new("last_name", "Enter a last name of up to 50 characters."));
        if (email.Length > 254 || !System.Text.RegularExpressions.Regex.IsMatch(email, @"^[^@\s]+@[^@\s]+\.[^@\s]+$")) errs.Add(new("email", "Enter an email address, like name@example.com."));
        if (errs.Count > 0) throw Validation(errs);

        // The user name is used only when the chosen locations sign in with the database.
        var username = Text("username") ?? "";
        var temporary = NewTemporaryPassword();
        var salt = System.Security.Cryptography.RandomNumberGenerator.GetBytes(16);
        var hash = System.Security.Cryptography.Rfc2898DeriveBytes.Pbkdf2(
            temporary.Normalize(System.Text.NormalizationForm.FormKC), salt, PasswordIterations, System.Security.Cryptography.HashAlgorithmName.SHA256, 32);

        JsonObject made;
        await using (var cmd = new NpgsqlCommand("SELECT auth.create_user_login($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, $12, $13)::text", c, tx))
        {
            cmd.Parameters.Add(new() { Value = role });
            cmd.Parameters.Add(new() { Value = (object?)partner ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.Uuid });
            cmd.Parameters.Add(new() { Value = (object?)client ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.Uuid });
            cmd.Parameters.Add(new() { Value = locations.ToArray(), NpgsqlDbType = NpgsqlDbType.Array | NpgsqlDbType.Uuid });
            cmd.Parameters.Add(new() { Value = username, NpgsqlDbType = NpgsqlDbType.Text });
            cmd.Parameters.Add(new() { Value = email, NpgsqlDbType = NpgsqlDbType.Text });
            cmd.Parameters.Add(new() { Value = opt.TokenIssuer, NpgsqlDbType = NpgsqlDbType.Text });
            cmd.Parameters.Add(new() { Value = salt });
            cmd.Parameters.Add(new() { Value = hash });
            cmd.Parameters.Add(new() { Value = PasswordIterations });
            cmd.Parameters.Add(new() { Value = TemporaryPasswordHours });
            cmd.Parameters.Add(new() { Value = firstName, NpgsqlDbType = NpgsqlDbType.Text });
            cmd.Parameters.Add(new() { Value = lastName, NpgsqlDbType = NpgsqlDbType.Text });
            try { made = (JsonObject)JsonNode.Parse((string)(await cmd.ExecuteScalarAsync())!)!; }
            // The database refuses a partner or client outside the caller's own.
            catch (PostgresException e) when (e.SqlState == "42501")
            {
                await tx.RollbackAsync();
                throw Err(403, "forbidden");
            }
            catch (PostgresException e) when (e.SqlState is "22023" or "23505")
            {
                await tx.RollbackAsync();
                var (field, message) = e.MessageText switch
                {
                    "bad_username" => ("username", "Enter a user name of 3 to 64 characters: lower-case letters, numbers, and . _ @ -"),
                    "username_taken" => ("username", "That user name is already in use."),
                    "bad_email" => ("email", "Enter an email address, like name@example.com."),
                    "bad_first_name" => ("first_name", "Enter a first name of up to 50 characters."),
                    "bad_last_name" => ("last_name", "Enter a last name of up to 50 characters."),
                    "email_taken" => ("email", "That Microsoft account already has a user."),
                    "partner_not_available" => ("partner_id", "Choose a partner that is active."),
                    "client_not_available" => ("client_id", "Choose a client that is active."),
                    "location_required" => ("location_ids", "Select at least one location."),
                    "location_not_available" => ("location_ids", "Select active locations of this client."),
                    "mixed_sign_in_methods" => ("location_ids", "These locations sign in different ways. Choose locations that all use the database, or all use the same Entra tenant."),
                    _ => ("role", "The user could not be created."),
                };
                throw Validation([new(field, message)]);
            }
        }
        await tx.CommitAsync();
        var method = made["method"]!.GetValue<string>();
        var body = new JsonObject
        {
            ["user_id"] = made["user_id"]!.GetValue<string>(),
            ["role"] = role,
            ["method"] = method,
            ["first_name"] = made["first_name"]!.GetValue<string>(),
            ["last_name"] = made["last_name"]!.GetValue<string>(),
            ["email"] = made["email"]!.GetValue<string>(),
        };
        if (method == "database")
        {
            body["username"] = made["username"]!.GetValue<string>();
            // Shown once, here. Only its hash is stored.
            body["temporary_password"] = temporary;
            body["valid_hours"] = TemporaryPasswordHours;
        }
        ctx.Response.Headers.CacheControl = "no-store";
        return Json(201, body);
    });
}
