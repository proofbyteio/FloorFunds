using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Npgsql;
using NpgsqlTypes;

namespace Admin.Api;

// Master tables (owner request 2026-12-01; no DEC numbers yet): four simple lists a Super Admin maintains,
// and the selection of supported values for a location.
//   Lists: transaction types, check types, card types, ID types. A value has a name, an optional code,
//   an optional description and a status. Nothing is deleted: deactivate is the soft delete.
//   Who: every admin role reads the lists. Only a Super Admin adds, changes, activates or deactivates.
//   Location: the supported values are read with View on location_options and written with Edit, by
//   Super Admin and Partner Admin only (the same rule as Location options, DEC-720).
// One part of the partial class LoginConfigApi; the class declaration and shared constants are in LoginConfigApi.cs.
public sealed partial class LoginConfigApi
{
    /// <summary>The four lists: URL name, database name, and the words the screens show.</summary>
    internal static readonly (string Slug, string Kind, string Label)[] MasterLists =
    [
        ("transaction-types", "transaction_type", "Transaction types"),
        ("check-types", "check_type", "Check types"),
        ("card-types", "card_type", "Card types"),
        ("id-types", "id_type", "ID types"),
        // Added by the fee configuration work (2026-12-03): Cage, Kiosk, Mobile, Kiosk NFC.
        ("terminal-types", "terminal_type", "Terminal types"),
    ];

    /// <summary>
    /// Processors (2026-12-10): a master list like the others, but not selected per location, so it is kept out
    /// of <see cref="MasterLists"/> (which also drives a location's supported types). A terminal names one per service.
    /// </summary>
    internal static readonly (string Slug, string Kind, string Label) ProcessorList = ("processors", "processor", "Processors");

    internal const int MasterNameMax = 100;
    internal const int MasterCodeMax = 20;
    internal const int MasterDescriptionMax = 500;
    static readonly Regex MasterCodeRe = new(@"^[A-Za-z0-9_-]{1,20}\z", RegexOptions.CultureInvariant);

    internal sealed record MasterValueInput(string Name, string? Code, string? Description);

    /// <summary>The list for a URL name, or 404. Only the four names above reach the database.</summary>
    static (string Slug, string Kind, string Label) MasterListFromPath(string slug)
    {
        if (slug == ProcessorList.Slug) return ProcessorList;
        foreach (var l in MasterLists) if (l.Slug == slug) return l;
        throw Err(404, "not_found");
    }

    /// <summary>Validates an add or change body. Returns null and fills <paramref name="errs"/> when anything is wrong.</summary>
    internal static MasterValueInput? ValidateMasterValue(JsonElement o, List<FieldError> errs)
    {
        string? name = null;
        if (!o.TryGetProperty("name", out var n) || n.ValueKind != JsonValueKind.String || n.GetString()!.Trim().Length == 0)
            errs.Add(new("name", "Enter a name."));
        else
        {
            var t = n.GetString()!.Trim();
            if (t.Length > MasterNameMax) errs.Add(new("name", "Name must be 100 characters or fewer."));
            else if (t.Any(char.IsControl)) errs.Add(new("name", "Enter a name."));
            else name = t;
        }

        string? code = null;
        if (o.TryGetProperty("code", out var c) && c.ValueKind != JsonValueKind.Null)
        {
            var t = c.ValueKind == JsonValueKind.String ? c.GetString()!.Trim() : null;
            if (t is null || (t.Length > 0 && !MasterCodeRe.IsMatch(t)))
                errs.Add(new("code", "Code can use letters, numbers, hyphens and underscores, up to 20 characters."));
            else if (t.Length > 0) code = t;
        }

        string? description = null;
        if (o.TryGetProperty("description", out var d) && d.ValueKind != JsonValueKind.Null)
        {
            var t = d.ValueKind == JsonValueKind.String ? d.GetString()!.Trim() : null;
            if (t is null || t.Length > MasterDescriptionMax || t.Any(ch => char.IsControl(ch) && ch != '\n' && ch != '\r' && ch != '\t'))
                errs.Add(new("description", "Description must be 500 characters or fewer."));
            else if (t.Length > 0) description = t;
        }

        if (errs.Count > 0) return null;
        return new MasterValueInput(name!, code, description);
    }

    /// <summary>Every admin role reads the lists.</summary>
    static bool MayReadMasterTables(Caller who) => who.MayReadLocations;

    static async Task<JsonObject> MasterListViewAsync(Caller who, NpgsqlConnection c, NpgsqlTransaction tx, (string Slug, string Kind, string Label) list)
    {
        await using var cmd = new NpgsqlCommand("SELECT auth.list_master_values($1)::text", c, tx);
        cmd.Parameters.Add(new() { Value = list.Kind });
        var items = JsonNode.Parse((string)(await cmd.ExecuteScalarAsync())!) as JsonArray ?? [];
        return new JsonObject
        {
            ["list"] = list.Slug,
            ["label"] = list.Label,
            // The shell hides the add box and the row actions on this; the server still decides every write.
            ["can_edit"] = who.IsSuper,
            ["items"] = items,
        };
    }

    /// <summary>The expected row version from If-Match: 428 when absent, 400 when it is not a quoted whole number.</summary>
    static long ExpectedVersion(HttpContext ctx)
    {
        var im = ctx.Request.Headers.IfMatch;
        if (im.Count == 0) throw Err(428, "precondition_required");
        if (im.Count != 1 || PrbIfMatchRe.Match(im[0] ?? "") is not { Success: true } m) throw Err(400, "if_match_invalid");
        return long.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
    }

    async Task<JsonElement> ReadObjectBodyAsync(HttpContext ctx, Caller who)
    {
        var read = await ReadBodyAsync(ctx);
        if (read.TimedOut) throw BodyTimeout(ctx, who);
        if (read.TooLarge) throw Err(413, "payload_too_large");
        return ParseObject(read.Bytes) ?? throw Err(400, "malformed_body");
    }

    /// <summary>Turns a write function's answer into the HTTP error it stands for. Returns when the write went through.</summary>
    static void ThrowOnMasterError(JsonObject result)
    {
        switch (result["error"]?.GetValue<string>())
        {
            case null: return;
            case "not_found": throw Err(404, "not_found");
            case "stale":
                var version = result["row_version"]?.GetValue<long>() ?? 0L;
                throw Err(409, "concurrency_conflict", b => b["current_row_version"] = version);
            case "name_taken": throw Validation([new("name", "A value with this name already exists.")]);
            case "code_taken": throw Validation([new("code", "A value with this code already exists.")]);
            default: throw new InvalidOperationException("unexpected master table answer");
        }
    }

    static async Task<JsonObject> MasterCallAsync(NpgsqlCommand cmd) =>
        JsonNode.Parse((string)(await cmd.ExecuteScalarAsync())!) as JsonObject ?? throw new InvalidOperationException("no answer");

    static NpgsqlParameter TextOrNull(string? value) => new() { Value = (object?)value ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.Text };

    // ---------- GET /api/master ----------

    /// <summary>The four lists, for the menu.</summary>
    public Task<IResult> MasterListsAsync(HttpContext ctx) => Run(ctx, async (Caller who, NpgsqlConnection c, NpgsqlTransaction tx) =>
    {
        if (c.State != System.Data.ConnectionState.Open || tx.Connection is null) throw Err(403, "forbidden");
        if (!MayReadMasterTables(who)) throw Err(403, "forbidden");
        await Task.CompletedTask;
        return Json(200, new JsonObject
        {
            ["can_edit"] = who.IsSuper,
            ["lists"] = new JsonArray(MasterLists.Append(ProcessorList).Select(l => (JsonNode)new JsonObject { ["list"] = l.Slug, ["label"] = l.Label }).ToArray()),
        });
    });

    // ---------- GET /api/master/{list} ----------

    public Task<IResult> GetMasterListAsync(HttpContext ctx, string list) => Run(ctx, async (Caller who, NpgsqlConnection c, NpgsqlTransaction tx) =>
    {
        if (!MayReadMasterTables(who)) throw Err(403, "forbidden");
        var l = MasterListFromPath(list);
        var view = await MasterListViewAsync(who, c, tx, l);
        await tx.CommitAsync();
        return Json(200, view);
    });

    // ---------- POST /api/master/{list} ----------

    public Task<IResult> PostMasterValueAsync(HttpContext ctx, string list) => Run(ctx, async (Caller who, NpgsqlConnection c, NpgsqlTransaction tx) =>
    {
        // Decided before the body is read: only a Super Admin writes the lists.
        if (!who.IsSuper) throw Err(403, "forbidden");
        var l = MasterListFromPath(list);
        var o = await ReadObjectBodyAsync(ctx, who);
        var errs = new List<FieldError>();
        var n = ValidateMasterValue(o, errs);
        if (n is null) throw Validation(errs);

        JsonObject result;
        await using (var cmd = new NpgsqlCommand("SELECT auth.add_master_value($1, $2, $3, $4, $5)::text", c, tx))
        {
            cmd.Parameters.Add(new() { Value = l.Kind });
            cmd.Parameters.Add(new() { Value = n.Name });
            cmd.Parameters.Add(TextOrNull(n.Code));
            cmd.Parameters.Add(TextOrNull(n.Description));
            // contract 8.16: who, by name, for "added by". Display only; the function decides by user id.
            cmd.Parameters.Add(TextOrNull(who.Id.UserName));
            result = await MasterCallAsync(cmd);
        }
        if (result["error"] is not null) { await tx.RollbackAsync(); ThrowOnMasterError(result); }
        var view = await MasterListViewAsync(who, c, tx, l);
        await tx.CommitAsync();
        view["value_id"] = result["value_id"]!.GetValue<string>();
        return Json(201, view);
    });

    // ---------- PUT /api/master/{list}/{id} ----------

    public Task<IResult> PutMasterValueAsync(HttpContext ctx, string list, string id) => Run(ctx, async (Caller who, NpgsqlConnection c, NpgsqlTransaction tx) =>
    {
        if (!who.IsSuper) throw Err(403, "forbidden");
        var l = MasterListFromPath(list);
        if (ParseId(id) is not { } value || value == Guid.Empty) throw Err(404, "not_found");
        var expected = ExpectedVersion(ctx);
        var o = await ReadObjectBodyAsync(ctx, who);
        var errs = new List<FieldError>();
        var n = ValidateMasterValue(o, errs);
        if (n is null) throw Validation(errs);

        JsonObject result;
        await using (var cmd = new NpgsqlCommand("SELECT auth.update_master_value($1, $2, $3, $4, $5, $6, $7)::text", c, tx))
        {
            cmd.Parameters.Add(new() { Value = l.Kind });
            cmd.Parameters.Add(new() { Value = value });
            cmd.Parameters.Add(new() { Value = expected });
            cmd.Parameters.Add(new() { Value = n.Name });
            cmd.Parameters.Add(TextOrNull(n.Code));
            cmd.Parameters.Add(TextOrNull(n.Description));
            cmd.Parameters.Add(TextOrNull(who.Id.UserName));
            result = await MasterCallAsync(cmd);
        }
        if (result["error"] is not null) { await tx.RollbackAsync(); ThrowOnMasterError(result); }
        var view = await MasterListViewAsync(who, c, tx, l);
        await tx.CommitAsync();
        return Json(200, view);
    });

    // ---------- POST /api/master/{list}/{id}/activate and /deactivate ----------

    public Task<IResult> SetMasterValueActiveAsync(HttpContext ctx, string list, string id, bool active) => Run(ctx, async (Caller who, NpgsqlConnection c, NpgsqlTransaction tx) =>
    {
        if (!who.IsSuper) throw Err(403, "forbidden");
        var l = MasterListFromPath(list);
        if (ParseId(id) is not { } value || value == Guid.Empty) throw Err(404, "not_found");
        var expected = ExpectedVersion(ctx);

        JsonObject result;
        await using (var cmd = new NpgsqlCommand("SELECT auth.set_master_value_active($1, $2, $3, $4, $5)::text", c, tx))
        {
            cmd.Parameters.Add(new() { Value = l.Kind });
            cmd.Parameters.Add(new() { Value = value });
            cmd.Parameters.Add(new() { Value = expected });
            cmd.Parameters.Add(new() { Value = active });
            cmd.Parameters.Add(TextOrNull(who.Id.UserName));
            result = await MasterCallAsync(cmd);
        }
        if (result["error"] is not null) { await tx.RollbackAsync(); ThrowOnMasterError(result); }
        var view = await MasterListViewAsync(who, c, tx, l);
        await tx.CommitAsync();
        return Json(200, view);
    });

    // ---------- GET /api/orgs/locations/{id}/supported-types ----------

    static async Task<JsonObject> ReadSupportedTypesAsync(NpgsqlConnection c, NpgsqlTransaction tx, Guid location)
    {
        await using var cmd = new NpgsqlCommand("SELECT auth.get_location_supported_types($1)::text", c, tx);
        cmd.Parameters.Add(new() { Value = location });
        return JsonNode.Parse((string)(await cmd.ExecuteScalarAsync())!) as JsonObject ?? throw new InvalidOperationException("no answer");
    }

    static JsonObject SupportedTypesView(
        Caller who, (Guid Id, Guid PartnerId, Guid? ClientId, string? ClientName, string? PartnerName, string Slug, string Name, OrgAddress? Address, string Status) loc,
        JsonObject saved)
    {
        var lists = new JsonArray();
        foreach (var l in MasterLists)
            lists.Add(new JsonObject
            {
                ["list"] = l.Slug,
                ["label"] = l.Label,
                ["items"] = saved["lists"]![l.Kind]!.DeepClone(),
            });
        return new JsonObject
        {
            ["location_id"] = loc.Id.ToString("D"),
            ["name"] = loc.Name,
            ["client_name"] = loc.ClientName,
            ["partner_name"] = loc.PartnerName,
            ["status"] = loc.Status,
            ["row_version"] = saved["row_version"]!.GetValue<long>(),
            ["updated_at"] = saved["updated_at"]?.GetValue<string>(),
            ["updated_by_name"] = saved["updated_by_name"]?.GetValue<string>(),
            // The shell disables the form on this; the server still decides every write.
            ["can_edit"] = MayEditLocationOptions(who) && loc.Status == "active",
            ["lists"] = lists,
        };
    }

    public Task<IResult> GetLocationSupportedTypesAsync(HttpContext ctx, string id) => Run(ctx, async (Caller who, NpgsqlConnection c, NpgsqlTransaction tx) =>
    {
        if (!who.MayReadLocations) throw Err(403, "forbidden");
        await EnsureLevel(who, ScreenLevels.LocationOptions, ScreenLevels.View);
        var loc = await LocationForOptionsAsync(who, c, tx, id);
        var saved = await ReadSupportedTypesAsync(c, tx, loc.Id);
        await tx.CommitAsync();
        return Json(200, SupportedTypesView(who, loc, saved));
    });

    /// <summary>
    /// Validates a save body: one array of value ids per list, all four present, so a save can never silently
    /// clear a list. Returns the ids by database list name, or null with <paramref name="errs"/> filled.
    /// </summary>
    internal static Dictionary<string, Guid[]>? ValidateSupportedTypes(JsonElement o, List<FieldError> errs)
    {
        var picked = new Dictionary<string, Guid[]>(StringComparer.Ordinal);
        foreach (var l in MasterLists)
        {
            if (!o.TryGetProperty(l.Slug, out var a) || a.ValueKind != JsonValueKind.Array || a.GetArrayLength() > 500)
            {
                errs.Add(new(l.Slug, "Choose the supported " + l.Label.ToLowerInvariant() + "."));
                continue;
            }
            var ids = new List<Guid>();
            var bad = false;
            foreach (var x in a.EnumerateArray())
            {
                if (x.ValueKind == JsonValueKind.String && ParseId(x.GetString()!) is { } g && g != Guid.Empty) ids.Add(g);
                else bad = true;
            }
            if (bad) errs.Add(new(l.Slug, "Choose the supported " + l.Label.ToLowerInvariant() + "."));
            else picked[l.Kind] = ids.Distinct().ToArray();
        }
        return errs.Count > 0 ? null : picked;
    }

    // ---------- PUT /api/orgs/locations/{id}/supported-types ----------

    public Task<IResult> PutLocationSupportedTypesAsync(HttpContext ctx, string id) => Run(ctx, async (Caller who, NpgsqlConnection c, NpgsqlTransaction tx) =>
    {
        // Same rule as Location options (DEC-720): a role that is not Super Admin or Partner Admin is refused
        // and the refusal is audited, even if the grid gives it Edit.
        if (!who.IsAdmin)
        {
            await WriteLevelDeniedAsync(who, ScreenLevels.LocationOptions, "edit", ScreenLevels.Edit);
            throw Err(403, "forbidden");
        }
        await EnsureLevel(who, ScreenLevels.LocationOptions, ScreenLevels.Edit);
        var loc = await LocationForOptionsAsync(who, c, tx, id);
        if (loc.Status == "inactive") throw Err(409, "org_inactive");
        // "0" means nothing has been selected for this location yet.
        var expected = ExpectedVersion(ctx);
        var o = await ReadObjectBodyAsync(ctx, who);
        await EnsureLocationEditAncestorsActiveAsync(c, tx, loc.ClientId, loc.PartnerId);

        var errs = new List<FieldError>();
        var picked = ValidateSupportedTypes(o, errs);
        if (picked is null) throw Validation(errs);
        var selected = new JsonObject();
        foreach (var kv in picked) selected[kv.Key] = new JsonArray(kv.Value.Select(g => (JsonNode)JsonValue.Create(g.ToString("D"))!).ToArray());

        JsonObject result;
        await using (var cmd = new NpgsqlCommand("SELECT auth.save_location_supported_types($1, $2, $3, $4)::text", c, tx))
        {
            cmd.Parameters.Add(new() { Value = loc.Id });
            cmd.Parameters.Add(new() { Value = expected });
            cmd.Parameters.Add(new() { Value = selected.ToJsonString(), NpgsqlDbType = NpgsqlDbType.Jsonb });
            cmd.Parameters.Add(TextOrNull(who.Id.UserName));
            result = await MasterCallAsync(cmd);
        }
        if (result["error"]?.GetValue<string>() is { } error)
        {
            await tx.RollbackAsync();
            if (error == "stale")
            {
                var version = result["row_version"]?.GetValue<long>() ?? 0L;
                throw Err(409, "concurrency_conflict", b => b["current_row_version"] = version);
            }
            // A value that is not in the list, or one that was deactivated after the screen was opened.
            var slug = MasterLists.First(l => l.Kind == result["list"]!.GetValue<string>()).Slug;
            throw Validation([new(slug, error == "inactive_value"
                ? "One of the selected values is no longer active. Reload the page and try again."
                : "One of the selected values is not in the list. Reload the page and try again.")]);
        }
        var saved = await ReadSupportedTypesAsync(c, tx, loc.Id);
        await tx.CommitAsync();
        return Json(200, SupportedTypesView(who, loc, saved));
    });
}
