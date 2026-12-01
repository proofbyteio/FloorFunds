using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Npgsql;
using NpgsqlTypes;

namespace Admin.Api;

// Location Options screen (design doc v1.4 section 11): per-location settings kept for the later
// transaction and fee screens (DEC-719). Screen key location_options: View to read, Edit to write.
// DEC-720: only Super Admin and Partner Admin edit, whatever the grid says. The validation URL's
// credentials are not handled here; that field waits for the DEC-722 encryption mechanism.
// One part of the partial class LoginConfigApi; the class declaration and shared constants are in LoginConfigApi.cs.
public sealed partial class LoginConfigApi
{
    /// <summary>The eleven on/off settings, in the order auth.save_location_options reads them. All start off.</summary>
    internal static readonly string[] LocationOptionFlags =
    [
        "tier_based_fee_check", "tier_based_fee_credit", "tier_based_fee_debit",
        "print_accounting_receipt_ccca", "print_merchant_copy_check", "print_merchant_copy_ccca",
        "allow_player_card_track", "allow_player_card_id", "enable_dynamic_pricing",
        "print_decline_receipt_check", "print_decline_receipt_ccca",
    ];

    internal const int LocationOptionsUrlMax = 500;
    static readonly Regex GamingDayRe = new(@"^([01][0-9]|2[0-3]):[0-5][0-9]\z", RegexOptions.CultureInvariant);

    internal sealed record LocationOptionsInput(
        string? PlayerValidationUrl, int BeginningReceiptNumber, string GamingDayStart, int MtlThresholdAmount,
        int CustomerAgeLimit, int? RefundHours, bool[] Flags, int MaximumTransactionAmount);

    /// <summary>What the screen shows before anything is saved. Gaming Day Start has no default and must be entered.</summary>
    static JsonObject LocationOptionsDefaults()
    {
        var o = new JsonObject
        {
            ["player_validation_url"] = null,
            ["beginning_receipt_number"] = 1,
            ["gaming_day_start"] = null,
            ["mtl_threshold_amount"] = 2999,
            ["customer_age_limit"] = 18,
            ["refund_hours"] = null,
        };
        foreach (var f in LocationOptionFlags) o[f] = false;
        o["maximum_transaction_amount"] = 50000;
        return o;
    }

    /// <summary>
    /// Validates a PUT body with the owner's rules (design doc 11.4). Every setting must be present, so a save
    /// can never silently reset one. Returns null and fills <paramref name="errs"/> when anything is wrong.
    /// </summary>
    internal static LocationOptionsInput? ValidateLocationOptions(JsonElement o, List<FieldError> errs)
    {
        string? url = null;
        if (!o.TryGetProperty("player_validation_url", out var u)) errs.Add(new("player_validation_url", "Enter a web address, or leave it blank."));
        else if (u.ValueKind == JsonValueKind.Null) url = null;
        else if (u.ValueKind != JsonValueKind.String) errs.Add(new("player_validation_url", "Enter a web address that starts with http:// or https://."));
        else
        {
            var t = u.GetString()!.Trim();
            if (t.Length == 0) url = null;
            else if (t.Length > LocationOptionsUrlMax) errs.Add(new("player_validation_url", "Player validation URL must be 500 characters or fewer."));
            else if (t.Any(char.IsWhiteSpace) || t.Any(char.IsControl)
                     || !Uri.TryCreate(t, UriKind.Absolute, out var parsed)
                     || (parsed.Scheme != Uri.UriSchemeHttp && parsed.Scheme != Uri.UriSchemeHttps)
                     || parsed.Host.Length == 0)
                errs.Add(new("player_validation_url", "Enter a web address that starts with http:// or https://."));
            else if (parsed.UserInfo.Length > 0) errs.Add(new("player_validation_url", "The web address can't include a user name or password."));
            else url = t;
        }

        var receipt = WholeNumber(o, "beginning_receipt_number", 1, 9999, false, "Enter a beginning receipt number from 1 to 9999.", errs);

        string? day = null;
        if (!o.TryGetProperty("gaming_day_start", out var g) || g.ValueKind == JsonValueKind.Null
            || (g.ValueKind == JsonValueKind.String && g.GetString()!.Trim().Length == 0))
            errs.Add(new("gaming_day_start", "Enter a gaming day start time."));
        else if (g.ValueKind != JsonValueKind.String || !GamingDayRe.IsMatch(g.GetString()!.Trim()))
            errs.Add(new("gaming_day_start", "Enter the gaming day start as HH:MM on the 24-hour clock, like 04:00."));
        else day = g.GetString()!.Trim();

        var mtl = WholeNumber(o, "mtl_threshold_amount", 1, 99999, false, "Enter an MTL threshold amount from 1 to 99999.", errs);
        var age = WholeNumber(o, "customer_age_limit", 18, 99, false, "Enter a customer age limit from 18 to 99.", errs);
        var refund = WholeNumber(o, "refund_hours", 1, 99, true, "Enter refund hours from 1 to 99, or leave it blank.", errs);
        var max = WholeNumber(o, "maximum_transaction_amount", 1, 999999, false, "Enter a maximum transaction amount from 1 to 999999.", errs);

        var flags = new bool[LocationOptionFlags.Length];
        for (var i = 0; i < flags.Length; i++)
        {
            if (o.TryGetProperty(LocationOptionFlags[i], out var b) && b.ValueKind is JsonValueKind.True or JsonValueKind.False)
                flags[i] = b.GetBoolean();
            else errs.Add(new(LocationOptionFlags[i], "Choose on or off."));
        }

        if (errs.Count > 0) return null;
        return new LocationOptionsInput(url, receipt!.Value, day!, mtl!.Value, age!.Value, refund, flags, max!.Value);
    }

    /// <summary>A JSON whole number in [min, max]. Text, decimals and out-of-range values get the one owner sentence.</summary>
    static int? WholeNumber(JsonElement o, string field, int min, int max, bool optional, string message, List<FieldError> errs)
    {
        if (!o.TryGetProperty(field, out var v) || v.ValueKind == JsonValueKind.Null)
        {
            if (!optional) errs.Add(new(field, message));
            return null;
        }
        if (v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) && n >= min && n <= max) return n;
        errs.Add(new(field, message));
        return null;
    }

    /// <summary>
    /// The location row, or 404 when the caller may not see it. Same scope rule as GET /api/orgs/locations/{id}:
    /// Partner Admin by partner, Client Admin by client, Supervisor by assigned location.
    /// </summary>
    async Task<(Guid Id, Guid PartnerId, Guid? ClientId, string? ClientName, string? PartnerName, string Slug, string Name, OrgAddress? Address, string Status)>
        LocationForOptionsAsync(Caller who, NpgsqlConnection c, NpgsqlTransaction tx, string id)
    {
        if (ParseId(id) is not { } loc || loc == Guid.Empty) throw Err(404, "not_found");
        var row = await LoadOrgLocationAsync(c, tx, loc) ?? throw Err(404, "not_found");
        if (!who.IsSuper && who.IsPartnerAdmin && !who.Grant.AssignedPartners.Contains(row.PartnerId)) throw Err(404, "not_found");
        if (who.IsClientAdmin && (row.ClientId is null || !who.Grant.AssignedClients.Contains(row.ClientId.Value))) throw Err(404, "not_found");
        if (who.IsLocationAdmin && !who.Grant.AssignedLocations.Contains(row.Id)) throw Err(404, "not_found");
        return row;
    }

    static async Task<JsonObject?> ReadLocationOptionsAsync(NpgsqlConnection c, NpgsqlTransaction tx, Guid location)
    {
        await using var cmd = new NpgsqlCommand("SELECT auth.get_location_options($1)::text", c, tx);
        cmd.Parameters.Add(new() { Value = location });
        return await cmd.ExecuteScalarAsync() is string s ? JsonNode.Parse(s) as JsonObject : null;
    }

    /// <summary>DEC-720: Edit level AND the Super Admin / Partner Admin role class.</summary>
    static bool MayEditLocationOptions(Caller who) => who.IsAdmin && who.Grant.Meets(ScreenLevels.LocationOptions, ScreenLevels.Edit);

    static JsonObject LocationOptionsView(
        Caller who, (Guid Id, Guid PartnerId, Guid? ClientId, string? ClientName, string? PartnerName, string Slug, string Name, OrgAddress? Address, string Status) loc,
        JsonObject? saved)
    {
        var options = LocationOptionsDefaults();
        long version = 0;
        string? updatedAt = null, updatedBy = null;
        if (saved is not null)
        {
            foreach (var key in options.Select(kv => kv.Key).ToArray()) options[key] = saved[key]?.DeepClone();
            version = saved["row_version"]!.GetValue<long>();
            updatedAt = saved["updated_at"]?.GetValue<string>();
            updatedBy = saved["updated_by"]?.GetValue<string>();
        }
        return new JsonObject
        {
            ["location_id"] = loc.Id.ToString("D"),
            ["name"] = loc.Name,
            ["client_name"] = loc.ClientName,
            ["partner_name"] = loc.PartnerName,
            ["status"] = loc.Status,
            ["saved"] = saved is not null,
            ["row_version"] = version,
            ["updated_at"] = updatedAt,
            ["updated_by"] = updatedBy,
            // The shell disables the form on this; the server still decides every write.
            ["can_edit"] = MayEditLocationOptions(who) && loc.Status == "active",
            ["options"] = options,
        };
    }

    // ---------- GET /api/orgs/locations/{id}/options ----------

    public Task<IResult> GetLocationOptionsAsync(HttpContext ctx, string id) => Run(ctx, async (Caller who, NpgsqlConnection c, NpgsqlTransaction tx) =>
    {
        if (!who.MayReadLocations) throw Err(403, "forbidden");
        await EnsureLevel(who, ScreenLevels.LocationOptions, ScreenLevels.View);
        var loc = await LocationForOptionsAsync(who, c, tx, id);
        var saved = await ReadLocationOptionsAsync(c, tx, loc.Id);
        await tx.CommitAsync();
        return Json(200, LocationOptionsView(who, loc, saved));
    });

    // ---------- GET /api/orgs/locations/{id}/options/changes (DEC-721) ----------

    public Task<IResult> LocationOptionsChangesAsync(HttpContext ctx, string id) => Run(ctx, async (Caller who, NpgsqlConnection c, NpgsqlTransaction tx) =>
    {
        if (!who.MayReadLocations) throw Err(403, "forbidden");
        await EnsureLevel(who, ScreenLevels.LocationOptions, ScreenLevels.View);
        var loc = await LocationForOptionsAsync(who, c, tx, id);
        await using var cmd = new NpgsqlCommand(
            "SELECT change_id, at, actor_user_id, change_kind, changed_fields, before::text, after::text, row_version, actor_name FROM auth.list_location_options_changes($1)", c, tx);
        cmd.Parameters.Add(new() { Value = loc.Id });
        var items = new JsonArray();
        await using (var r = await cmd.ExecuteReaderAsync())
            while (await r.ReadAsync())
                items.Add(new JsonObject
                {
                    ["change_id"] = r.GetGuid(0).ToString("D"), ["at"] = T(r.GetFieldValue<DateTime>(1)), ["actor_user_id"] = r.GetGuid(2).ToString("D"),
                    ["change_kind"] = r.GetString(3),
                    ["changed_fields"] = new JsonArray(r.GetFieldValue<string[]>(4).Select(s => (JsonNode)JsonValue.Create(s)!).ToArray()),
                    ["before"] = r.IsDBNull(5) ? null : JsonNode.Parse(r.GetString(5)), ["after"] = JsonNode.Parse(r.GetString(6)),
                    ["row_version"] = r.GetInt64(7),
                    // contract 8.16: the sign-in user name recorded with the change; null on rows saved without one.
                    ["actor_name"] = r.IsDBNull(8) ? null : r.GetString(8),
                });
        await tx.CommitAsync();
        return Json(200, new JsonObject { ["items"] = items });
    });

    // ---------- PUT /api/orgs/locations/{id}/options ----------

    public Task<IResult> PutLocationOptionsAsync(HttpContext ctx, string id) => Run(ctx, async (Caller who, NpgsqlConnection c, NpgsqlTransaction tx) =>
    {
        // DEC-720: decided before the body is read. A role that is not Super Admin or Partner Admin is refused
        // and the refusal is audited, even if the grid gives it Edit.
        if (!who.IsAdmin)
        {
            await WriteLevelDeniedAsync(who, ScreenLevels.LocationOptions, "edit", ScreenLevels.Edit);
            throw Err(403, "forbidden");
        }
        await EnsureLevel(who, ScreenLevels.LocationOptions, ScreenLevels.Edit);
        var loc = await LocationForOptionsAsync(who, c, tx, id);
        if (loc.Status == "inactive") throw Err(409, "org_inactive");

        var im = ctx.Request.Headers.IfMatch;
        if (im.Count == 0) throw Err(428, "precondition_required");
        // "0" means no options have been saved for this location yet.
        if (im.Count != 1 || PrbIfMatchRe.Match(im[0] ?? "") is not { Success: true } m) throw Err(400, "if_match_invalid");
        var expected = long.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);

        var read = await ReadBodyAsync(ctx);
        if (read.TimedOut) throw BodyTimeout(ctx, who);
        if (read.TooLarge) throw Err(413, "payload_too_large");
        if (ParseObject(read.Bytes) is not { } o) throw Err(400, "malformed_body");

        // Same rule as the other location writes: nothing changes under an inactive client or partner.
        await EnsureLocationEditAncestorsActiveAsync(c, tx, loc.ClientId, loc.PartnerId);

        var errs = new List<FieldError>();
        var n = ValidateLocationOptions(o, errs);
        if (n is null) throw Validation(errs);

        var flags = new JsonObject();
        for (var i = 0; i < LocationOptionFlags.Length; i++) flags[LocationOptionFlags[i]] = n.Flags[i];
        long wrote;
        await using (var up = new NpgsqlCommand("SELECT auth.save_location_options($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11)", c, tx))
        {
            up.Parameters.Add(new() { Value = loc.Id });
            up.Parameters.Add(new() { Value = expected });
            up.Parameters.Add(new() { Value = (object?)n.PlayerValidationUrl ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.Text });
            up.Parameters.Add(new() { Value = n.BeginningReceiptNumber });
            up.Parameters.Add(new() { Value = n.GamingDayStart });
            up.Parameters.Add(new() { Value = n.MtlThresholdAmount });
            up.Parameters.Add(new() { Value = n.CustomerAgeLimit });
            up.Parameters.Add(new() { Value = (object?)n.RefundHours ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.Integer });
            up.Parameters.Add(new() { Value = flags.ToJsonString(), NpgsqlDbType = NpgsqlDbType.Jsonb });
            up.Parameters.Add(new() { Value = n.MaximumTransactionAmount });
            // contract 8.16: who, by name, for the change history. Display only; the function still decides by user id.
            up.Parameters.Add(new() { Value = (object?)who.Id.UserName ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.Text });
            wrote = await up.ExecuteScalarAsync() switch { long l => l, int i => i, _ => 0L };
        }
        if (wrote == 0)
        {
            var current = await ReadLocationOptionsAsync(c, tx, loc.Id);
            var version = current?["row_version"]?.GetValue<long>() ?? 0L;
            await tx.RollbackAsync();
            throw Err(409, "concurrency_conflict", b => b["current_row_version"] = version);
        }
        var saved = await ReadLocationOptionsAsync(c, tx, loc.Id) ?? throw new InvalidOperationException("row vanished");
        await tx.CommitAsync();
        return Json(200, LocationOptionsView(who, loc, saved));
    });
}
