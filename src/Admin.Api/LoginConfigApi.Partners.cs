using System.Text.Json;
using System.Text.Json.Nodes;
using Npgsql;

namespace Admin.Api;

// Org partners: list, get, create, edit and their helpers.
// One part of the partial class LoginConfigApi; the class declaration and shared constants are in LoginConfigApi.cs.
public sealed partial class LoginConfigApi
{
    // ---------- FFP Partner CRUD (DEC-259/260; Super Admin only; no FK from legacy partner_id columns) ----------

    public Task<IResult> ListOrgPartnersAsync(HttpContext ctx) => Run(ctx, async (Caller who, NpgsqlConnection c, NpgsqlTransaction tx) =>
    {
        // DEC-273 / DEC-323: SA sees all; PA sees assigned partners only.
        // DEC-331: Client Admin (and Location Admin) get access denied on the partners list.
        // DEC-489 / DEC-493: Partners list gated by partners ≥ View; PA create forms use my_partner when list level missing (UX-R2-2).
        if (!(who.IsSuper || who.IsPartnerAdmin)) throw Err(403, "forbidden");
        if (who.IsPartnerAdmin)
        {
            if (!who.Grant.Meets(ScreenLevels.Partners, ScreenLevels.View)
                && !who.Grant.Meets(ScreenLevels.MyPartner, ScreenLevels.View))
                await EnsureLevel(who, ScreenLevels.Partners, ScreenLevels.View);
        }
        else await EnsureLevel(who, ScreenLevels.Partners, ScreenLevels.View);
        var q = ParseListQuery(ctx, ["name", "status"]);
        var total = await CountScopedPartnersAsync(c, tx, who, q);
        var orderCol = q.Sort == "status" ? "status" : "name";
        var sql = $"""
            SELECT partner_id, name, status
              FROM auth.partner
             WHERE status = $1
               AND ($2::text IS NULL OR name ILIKE '%' || $2 || '%' ESCAPE E'\\')
             ORDER BY {orderCol} {(q.DirDesc ? "DESC" : "ASC")}, partner_id ASC
             LIMIT 10 OFFSET $3
            """;
        await using var cmd = new NpgsqlCommand(sql, c, tx);
        cmd.Parameters.Add(new() { Value = q.Status });
        cmd.Parameters.Add(new() { Value = (object?)EscapeIlike(q.Q) ?? DBNull.Value });
        cmd.Parameters.Add(new() { Value = (q.Page - 1) * 10 });
        var rows = new JsonArray();
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
        {
            var id = r.GetGuid(0);
            if (who.IsPartnerAdmin && !who.Grant.AssignedPartners.Contains(id)) continue;
            rows.Add(new JsonObject
            {
                ["partner_id"] = id.ToString("D"),
                ["name"] = r.GetString(1),
                ["status"] = r.GetString(2),
            });
        }
        return Json(200, ListPage(rows, total, q.Page));
    });

    public Task<IResult> GetOrgPartnerAsync(HttpContext ctx, string id) => Run(ctx, async (Caller who, NpgsqlConnection c, NpgsqlTransaction tx) =>
    {
        // DEC-273: SA any; PA only assigned partners (same 404 shape as GetOrgClient). RLS also
        // scopes SELECT via partner_admin_select_assigned / actor_can_partner.
        // DEC-275: CA may GET partner of own client only (locked Partner); foreign → 404.
        // DEC-493: own partner → my_partner ≥ View; other records → partners ≥ View.
        // DEC-639/640: Supervisor (no MayManageLocations) blocked on create-page GET must audit
        // level_denied — do not 403 before the level check.
        if (!who.MayManageLocations)
        {
            await WriteLevelDeniedAsync(who, ScreenLevels.Partners, "view", ScreenLevels.View);
            throw Err(403, "forbidden");
        }
        if (ParseId(id) is not { } partnerId || partnerId == Guid.Empty) throw Err(404, "not_found");
        if (who.IsPartnerAdmin && !who.Grant.AssignedPartners.Contains(partnerId))
            throw Err(404, "not_found");
        var row = await LoadPartnerAsync(c, tx, partnerId) ?? throw Err(404, "not_found");
        if (who.IsClientAdmin)
        {
            // Confirm at least one assigned client sits under this partner (RLS already filters).
            await using var chk = new NpgsqlCommand(
                "SELECT 1 FROM auth.client WHERE partner_id = $1 AND client_id = ANY($2) LIMIT 1", c, tx);
            chk.Parameters.Add(new() { Value = partnerId });
            chk.Parameters.Add(new() { Value = who.Grant.AssignedClients.ToArray() });
            await using var cr = await chk.ExecuteReaderAsync();
            if (!await cr.ReadAsync()) throw Err(404, "not_found");
        }
        var own = (who.IsPartnerAdmin && who.Grant.AssignedPartners.Contains(partnerId))
                  || who.IsClientAdmin;
        await EnsureLevel(who, own ? ScreenLevels.MyPartner : ScreenLevels.Partners, ScreenLevels.View);
        return Json(200, PartnerView(row));
    });

    public Task<IResult> PostOrgPartnerAsync(HttpContext ctx) => Run(ctx, async (Caller who, NpgsqlConnection c, NpgsqlTransaction tx) =>
    {
        // DEC-335: Location Admin gets no Create option on any screen / endpoint.
        // DEC-489: partners create needs Edit; SA-only today (DEC-496 bypasses level).
        if (who.IsLocationAdmin || !who.IsSuper) throw Err(403, "forbidden");
        await EnsureLevel(who, ScreenLevels.Partners, ScreenLevels.Edit);
        var read = await ReadBodyAsync(ctx);
        if (read.TimedOut) throw BodyTimeout(ctx, who);
        if (read.TooLarge) throw Err(413, "payload_too_large");
        if (ParseObject(read.Bytes) is not { } o) throw Err(400, "malformed_body");
        var (name, address) = await ParsePartnerBodyAsync(c, tx, o, excludePartnerId: null);
        var id = Guid.NewGuid();
        await InsertPartnerAsync(c, tx, id, name, address);
        await tx.CommitAsync();
        return Json(201, PartnerView((id, name, address, "active")));
    });

    public Task<IResult> PutOrgPartnerAsync(HttpContext ctx, string id) => Run(ctx, async (Caller who, NpgsqlConnection c, NpgsqlTransaction tx) =>
    {
        // DEC-489: partners edit needs Edit; SA-only today.
        if (!who.IsSuper) throw Err(403, "forbidden");
        await EnsureLevel(who, ScreenLevels.Partners, ScreenLevels.Edit);
        if (ParseId(id) is not { } partnerId || partnerId == Guid.Empty) throw Err(404, "not_found");
        var existing = await LoadPartnerAsync(c, tx, partnerId) ?? throw Err(404, "not_found");
        if (existing.Status == "inactive") throw Err(409, "org_inactive");
        var read = await ReadBodyAsync(ctx);
        if (read.TimedOut) throw BodyTimeout(ctx, who);
        if (read.TooLarge) throw Err(413, "payload_too_large");
        if (ParseObject(read.Bytes) is not { } o) throw Err(400, "malformed_body");
        if (o.TryGetProperty("status", out _)) throw Err(422, "status_immutable");
        var (name, address) = await ParsePartnerBodyAsync(c, tx, o, excludePartnerId: partnerId);
        await UpdatePartnerAsync(c, tx, partnerId, name, address);
        await tx.CommitAsync();
        return Json(200, PartnerView((partnerId, name, address, existing.Status)));
    });

    async Task<(string Name, OrgAddress Address)> ParsePartnerBodyAsync(
        NpgsqlConnection c, NpgsqlTransaction tx, JsonElement o, Guid? excludePartnerId)
    {
        var errs = new List<FieldError>();
        foreach (var p in o.EnumerateObject())
            if (p.Name is not ("name" or "address")) errs.Add(new(p.Name, "unknown_field"));
        string? nameRaw = null;
        if (!o.TryGetProperty("name", out var nm) || nm.ValueKind == JsonValueKind.Null) nameRaw = null;
        else if (nm.ValueKind != JsonValueKind.String) errs.Add(new("name", "Enter a partner name."));
        else nameRaw = nm.GetString();
        var name = OrgFormValidation.ValidateEntityName("partner", nameRaw, errs);
        if (name is not null && await PartnerNameTakenAsync(c, tx, name, excludePartnerId))
            errs.Add(new("name", "A partner with this name already exists."));
        OrgAddress? address = null;
        if (!o.TryGetProperty("address", out var addrEl) || addrEl.ValueKind != JsonValueKind.Object)
            errs.Add(new("address", "Enter a street address."));
        else
            address = await OrgFormValidation.ParseAddressAsync(addrEl, errs,
                country => CountryActive(c, tx, country),
                (co, re) => RegionExists(c, tx, co, re),
                (co, tz) => TimeZoneExists(c, tx, co, tz),
                co => PostalRule(c, tx, co));
        if (errs.Count > 0 || name is null || address is null) throw Validation(errs);
        return (name, address);
    }

    static JsonObject PartnerView((Guid Id, string Name, OrgAddress Address, string Status) row) => new()
    {
        ["partner_id"] = row.Id.ToString("D"),
        ["name"] = row.Name,
        ["status"] = row.Status,
        ["address"] = OrgFormValidation.AddressJson(row.Address, OrgFormValidation.FormatNational(row.Address.PhoneE164, row.Address.Country)),
    };

    async Task<(Guid Id, string Name, OrgAddress Address, string Status)?> LoadPartnerAsync(NpgsqlConnection c, NpgsqlTransaction tx, Guid id)
    {
        await using var cmd = new NpgsqlCommand(
            """
            SELECT partner_id, name, address_line_1, address_line_2, city, country, region, postal_code, phone, email, time_zone, status
              FROM auth.partner WHERE partner_id = $1
            """, c, tx);
        cmd.Parameters.Add(new() { Value = id });
        await using var r = await cmd.ExecuteReaderAsync();
        if (!await r.ReadAsync()) return null;
        var addr = new OrgAddress(
            r.GetString(2), r.IsDBNull(3) ? "" : r.GetString(3), r.GetString(4), r.GetString(5).Trim(),
            r.GetString(6), r.GetString(7), r.GetString(8), r.IsDBNull(9) ? null : r.GetString(9), r.GetString(10));
        return (r.GetGuid(0), r.GetString(1), addr, r.GetString(11));
    }

    static async Task InsertPartnerAsync(NpgsqlConnection c, NpgsqlTransaction tx, Guid id, string name, OrgAddress a)
    {
        await using var cmd = new NpgsqlCommand(
            """
            INSERT INTO auth.partner
              (partner_id, name, address_line_1, address_line_2, city, country, region, postal_code, phone, email, time_zone, status)
            VALUES ($1,$2,$3,$4,$5,$6,$7,$8,$9,$10,$11,'active')
            """, c, tx);
        BindPartner(cmd, id, name, a);
        try { await cmd.ExecuteNonQueryAsync(); }
        catch (PostgresException ex) when (IsNameUniqueViolation(ex, "partner_name_ci_ux"))
        { throw Validation([new("name", "A partner with this name already exists.")]); }
    }

    static async Task UpdatePartnerAsync(NpgsqlConnection c, NpgsqlTransaction tx, Guid id, string name, OrgAddress a)
    {
        await using var cmd = new NpgsqlCommand(
            """
            UPDATE auth.partner SET
              name=$2, address_line_1=$3, address_line_2=$4, city=$5, country=$6, region=$7,
              postal_code=$8, phone=$9, email=$10, time_zone=$11
             WHERE partner_id=$1
            """, c, tx);
        BindPartner(cmd, id, name, a);
        try { await cmd.ExecuteNonQueryAsync(); }
        catch (PostgresException ex) when (IsNameUniqueViolation(ex, "partner_name_ci_ux"))
        { throw Validation([new("name", "A partner with this name already exists.")]); }
        catch (PostgresException ex) when (ex.MessageText is "org_inactive_readonly")
        { throw Err(409, "org_inactive"); }
    }

    static bool IsNameUniqueViolation(PostgresException ex, string indexOrConstraint) =>
        ex.SqlState == PostgresErrorCodes.UniqueViolation
        && (ex.ConstraintName == indexOrConstraint
            || string.Equals(ex.ConstraintName, indexOrConstraint, StringComparison.OrdinalIgnoreCase));

    static void BindPartner(NpgsqlCommand cmd, Guid id, string name, OrgAddress a)
    {
        cmd.Parameters.Add(new() { Value = id });
        cmd.Parameters.Add(new() { Value = name });
        cmd.Parameters.Add(new() { Value = a.AddressLine1 });
        cmd.Parameters.Add(new() { Value = a.AddressLine2 });
        cmd.Parameters.Add(new() { Value = a.City });
        cmd.Parameters.Add(new() { Value = a.Country });
        cmd.Parameters.Add(new() { Value = a.Region });
        cmd.Parameters.Add(new() { Value = a.PostalCode });
        cmd.Parameters.Add(new() { Value = a.PhoneE164 });
        cmd.Parameters.Add(new() { Value = (object?)a.Email ?? DBNull.Value });
        cmd.Parameters.Add(new() { Value = a.TimeZone });
    }

    static async Task<bool> PartnerNameTakenAsync(NpgsqlConnection c, NpgsqlTransaction tx, string name, Guid? exclude)
    {
        await using var cmd = new NpgsqlCommand(
            exclude is null
                ? "SELECT 1 FROM auth.partner WHERE lower(name) = lower($1) LIMIT 1"
                : "SELECT 1 FROM auth.partner WHERE lower(name) = lower($1) AND partner_id <> $2 LIMIT 1", c, tx);
        cmd.Parameters.Add(new() { Value = name });
        if (exclude is { } ex) cmd.Parameters.Add(new() { Value = ex });
        await using var r = await cmd.ExecuteReaderAsync();
        return await r.ReadAsync();
    }
}
