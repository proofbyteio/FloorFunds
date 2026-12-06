using System.Text.Json;
using System.Text.Json.Nodes;
using Npgsql;
using NpgsqlTypes;

namespace Admin.Api;

// Sign-in rules (database sign-in, stage 2).
//   /api/sign-in-rules                          the password-expiry rule for Super, Partner and Client Admins.
//                                               Super Admin only, to read and to change.
//   /api/orgs/locations/{id}/sign-in-rules      one location's rules: authenticator required, password expiry.
//                                               Read with View on location_options; change is Super Admin and
//                                               Partner Admin with Edit, the same people as Location options.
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
        // Nothing saved yet: an authenticator is required and passwords never expire.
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
        bool required = false;
        if (o.TryGetProperty("authenticator_required", out var a) && a.ValueKind is JsonValueKind.True or JsonValueKind.False) required = a.GetBoolean();
        else errs.Add(new("authenticator_required", "Choose whether an authenticator is required."));
        var (_, days) = ReadExpiryDays(o, errs);
        if (errs.Count > 0) throw Validation(errs);

        long wrote;
        await using (var up = new NpgsqlCommand("SELECT auth.save_location_sign_in_rule($1, $2, $3, $4, $5)", c, tx))
        {
            up.Parameters.Add(new() { Value = loc.Id });
            up.Parameters.Add(new() { Value = expected });
            up.Parameters.Add(new() { Value = required });
            up.Parameters.Add(new() { Value = (object?)days ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.Integer });
            up.Parameters.Add(new() { Value = (object?)who.Id.UserName ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.Text });
            wrote = await up.ExecuteScalarAsync() switch { long l => l, int i => i, _ => 0L };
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
}
