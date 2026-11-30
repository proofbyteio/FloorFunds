using System.Text.Json;
using System.Text.Json.Nodes;
using Npgsql;

namespace Admin.Api;

// Org clients and the create-client screen: list, get, create, edit and their helpers.
// One part of the partial class LoginConfigApi; the class declaration and shared constants are in LoginConfigApi.cs.
public sealed partial class LoginConfigApi
{
    /// <summary>Create Client screen probe: Super Admin or Partner Admin (own partner scope).</summary>
    public Task<IResult> CreateClientAsync(HttpContext ctx) => Run(ctx, async (Caller who, NpgsqlConnection c, NpgsqlTransaction tx) =>
    {
        if (c.State != System.Data.ConnectionState.Open || tx.Connection is null) throw Err(403, "forbidden");
        // DEC-335: LA (and any non-IsAdmin) refused on create-client screen.
        if (who.IsLocationAdmin || !who.IsAdmin) throw Err(403, "forbidden");
        await EnsureLevel(who, ScreenLevels.Clients, ScreenLevels.Edit);
        return Json(200, new JsonObject { ["screen"] = "create_client", ["write"] = "open" });
    });

    /// <summary>POST create client. SA any partner; PA only assigned partners (DEC-273 role rules).</summary>
    public Task<IResult> CreateClientWriteAsync(HttpContext ctx) => Run(ctx, async (Caller who, NpgsqlConnection c, NpgsqlTransaction tx) =>
    {
        // DEC-335: LA refused on create-client write.
        if (who.IsLocationAdmin || !who.IsAdmin) throw Err(403, "forbidden");
        await EnsureLevel(who, ScreenLevels.Clients, ScreenLevels.Edit);
        var read = await ReadBodyAsync(ctx);
        if (read.TimedOut) throw BodyTimeout(ctx, who);
        if (read.TooLarge) throw Err(413, "payload_too_large");
        if (ParseObject(read.Bytes) is not { } o) throw Err(400, "malformed_body");
        var (partnerId, name, address) = await ParseClientBodyAsync(c, tx, o, excludeClientId: null);
        if (who.IsPartnerAdmin && !who.Grant.AssignedPartners.Contains(partnerId))
            throw Err(404, "not_found");
        var id = Guid.NewGuid();
        await InsertClientAsync(c, tx, id, partnerId, name, address);
        var partnerName = await PartnerNameAsync(c, tx, partnerId) ?? "";
        await tx.CommitAsync();
        return Json(201, ClientView((id, partnerId, partnerName, name, address, "active")));
    });

    public Task<IResult> ListOrgClientsAsync(HttpContext ctx) => Run(ctx, async (Caller who, NpgsqlConnection c, NpgsqlTransaction tx) =>
    {
        // F9 / DEC-241: SA sees all; PA reads clients of assigned partner(s) only.
        // DEC-275: CA reads only assigned own client(s) for the locked Location Client field (no Client screen).
        // DEC-489 / DEC-493: Clients list gated by clients ≥ View; CA may list own client(s) via my_client only (UX-R2-1/F-PO-R2-4).
        // DEC-639/640: Supervisor create-page client list must audit level_denied on refuse.
        if (!who.MayManageLocations)
        {
            await WriteLevelDeniedAsync(who, ScreenLevels.Clients, "view", ScreenLevels.View);
            throw Err(403, "forbidden");
        }
        if (who.IsClientAdmin)
        {
            if (!who.Grant.Meets(ScreenLevels.Clients, ScreenLevels.View)
                && !who.Grant.Meets(ScreenLevels.MyClient, ScreenLevels.View))
                await EnsureLevel(who, ScreenLevels.Clients, ScreenLevels.View);
        }
        else await EnsureLevel(who, ScreenLevels.Clients, ScreenLevels.View);
        var q = ParseListQuery(ctx, ["name", "status", "partner_name"]);
        var partnerFilter = (ctx.Request.Query["partner_id"].ToString() ?? "").Trim();
        Guid? onlyPartner = ParseId(partnerFilter);
        if (onlyPartner is { } want && who.IsPartnerAdmin && !who.Grant.AssignedPartners.Contains(want))
            throw Err(404, "not_found");
        var total = await CountScopedClientsAsync(c, tx, who, q, onlyPartner);
        var orderCol = q.Sort switch
        {
            "status" => "c.status",
            "partner_name" => "p.name",
            _ => "c.name",
        };
        var sql = $"""
            SELECT c.client_id, c.partner_id, c.name, c.status, p.name AS partner_name
              FROM auth.client c
              JOIN auth.partner p ON p.partner_id = c.partner_id
             WHERE c.status = $1
               AND ($2::text IS NULL OR c.name ILIKE '%' || $2 || '%' ESCAPE E'\\')
               AND ($3::uuid IS NULL OR c.partner_id = $3)
             ORDER BY {orderCol} {(q.DirDesc ? "DESC" : "ASC")}, c.client_id ASC
             LIMIT 10 OFFSET $4
            """;
        await using var cmd = new NpgsqlCommand(sql, c, tx);
        cmd.Parameters.Add(new() { Value = q.Status });
        cmd.Parameters.Add(new() { Value = (object?)EscapeIlike(q.Q) ?? DBNull.Value });
        cmd.Parameters.Add(new() { Value = (object?)onlyPartner ?? DBNull.Value });
        cmd.Parameters.Add(new() { Value = (q.Page - 1) * 10 });
        var rows = new JsonArray();
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
        {
            var clientId = r.GetGuid(0);
            var partnerId = r.GetGuid(1);
            if (who.IsClientAdmin && !who.Grant.AssignedClients.Contains(clientId)) continue;
            if (who.IsPartnerAdmin && !who.Grant.AssignedPartners.Contains(partnerId)) continue;
            rows.Add(new JsonObject
            {
                ["client_id"] = clientId.ToString("D"),
                ["partner_id"] = partnerId.ToString("D"),
                ["partner_name"] = r.GetString(4),
                ["name"] = r.GetString(2),
                ["status"] = r.GetString(3),
            });
        }
        return Json(200, ListPage(rows, total, q.Page));
    });

    public Task<IResult> GetOrgClientAsync(HttpContext ctx, string id) => Run(ctx, async (Caller who, NpgsqlConnection c, NpgsqlTransaction tx) =>
    {
        // F9: PA may GET own-partner clients (pull-address); foreign partner → 404 not_found (same as POST scope).
        // DEC-275: CA may GET own assigned client only (locked Client / pull-address); no Client screen.
        // DEC-493: own client → my_client ≥ View; other records → clients ≥ View.
        if (!who.MayManageLocations) throw Err(403, "forbidden");
        if (ParseId(id) is not { } clientId || clientId == Guid.Empty) throw Err(404, "not_found");
        var row = await LoadClientAsync(c, tx, clientId) ?? throw Err(404, "not_found");
        if (who.IsPartnerAdmin && !who.Grant.AssignedPartners.Contains(row.PartnerId))
            throw Err(404, "not_found");
        if (who.IsClientAdmin && !who.Grant.AssignedClients.Contains(clientId))
            throw Err(404, "not_found");
        var own = who.IsClientAdmin && who.Grant.AssignedClients.Contains(clientId);
        await EnsureLevel(who, own ? ScreenLevels.MyClient : ScreenLevels.Clients, ScreenLevels.View);
        return Json(200, ClientView(row));
    });

    public Task<IResult> PutOrgClientAsync(HttpContext ctx, string id) => Run(ctx, async (Caller who, NpgsqlConnection c, NpgsqlTransaction tx) =>
    {
        // DEC-273: SA any; PA only clients under assigned partners. REQ-068: partner_id immutable.
        // DEC-489: clients Edit.
        if (!who.IsAdmin) throw Err(403, "forbidden");
        await EnsureLevel(who, ScreenLevels.Clients, ScreenLevels.Edit);
        if (ParseId(id) is not { } clientId || clientId == Guid.Empty) throw Err(404, "not_found");
        var existing = await LoadClientAsync(c, tx, clientId) ?? throw Err(404, "not_found");
        if (who.IsPartnerAdmin && !who.Grant.AssignedPartners.Contains(existing.PartnerId))
            throw Err(404, "not_found");
        if (existing.Status == "inactive") throw Err(409, "org_inactive");
        var read = await ReadBodyAsync(ctx);
        if (read.TimedOut) throw BodyTimeout(ctx, who);
        if (read.TooLarge) throw Err(413, "payload_too_large");
        if (ParseObject(read.Bytes) is not { } o) throw Err(400, "malformed_body");
        if (o.TryGetProperty("status", out _)) throw Err(422, "status_immutable");
        var (partnerId, name, address) = await ParseClientBodyAsync(c, tx, o, excludeClientId: clientId);
        if (partnerId != existing.PartnerId) throw Err(422, "parent_immutable");
        if (who.IsPartnerAdmin && !who.Grant.AssignedPartners.Contains(partnerId))
            throw Err(404, "not_found");
        await UpdateClientAsync(c, tx, clientId, existing.PartnerId, name, address);
        await tx.CommitAsync();
        return Json(200, ClientView((clientId, existing.PartnerId, existing.PartnerName, name, address, existing.Status)));
    });

    async Task<(Guid PartnerId, string Name, OrgAddress Address)> ParseClientBodyAsync(
        NpgsqlConnection c, NpgsqlTransaction tx, JsonElement o, Guid? excludeClientId)
    {
        var errs = new List<FieldError>();
        foreach (var p in o.EnumerateObject())
            if (p.Name is not ("partner_id" or "name" or "address")) errs.Add(new(p.Name, "unknown_field"));
        Guid partnerId = default;
        if (!o.TryGetProperty("partner_id", out var pid) || pid.ValueKind != JsonValueKind.String
            || !Guid.TryParseExact(pid.GetString(), "D", out partnerId) || partnerId == Guid.Empty
            || !await PartnerExistsAsync(c, tx, partnerId))
            errs.Add(new("partner_id", "Select a partner."));
        string? nameRaw = null;
        if (!o.TryGetProperty("name", out var nm) || nm.ValueKind == JsonValueKind.Null) nameRaw = null;
        else if (nm.ValueKind != JsonValueKind.String) errs.Add(new("name", "Enter a client name."));
        else nameRaw = nm.GetString();
        var name = OrgFormValidation.ValidateEntityName("client", nameRaw, errs);
        if (name is not null && partnerId != Guid.Empty && await ClientNameTakenAsync(c, tx, partnerId, name, excludeClientId))
            errs.Add(new("name", "A client with this name already exists for this partner."));
        OrgAddress? address = null;
        if (!o.TryGetProperty("address", out var addrEl) || addrEl.ValueKind != JsonValueKind.Object)
            errs.Add(new("address", "Enter a street address."));
        else
            address = await OrgFormValidation.ParseAddressAsync(addrEl, errs,
                country => CountryActive(c, tx, country),
                (co, re) => RegionExists(c, tx, co, re),
                (co, tz) => TimeZoneExists(c, tx, co, tz),
                co => PostalRule(c, tx, co));
        if (errs.Count > 0 || name is null || address is null || partnerId == Guid.Empty) throw Validation(errs);
        return (partnerId, name, address);
    }

    static JsonObject ClientView((Guid Id, Guid PartnerId, string PartnerName, string Name, OrgAddress Address, string Status) row) => new()
    {
        ["client_id"] = row.Id.ToString("D"),
        ["partner_id"] = row.PartnerId.ToString("D"),
        ["partner_name"] = row.PartnerName,
        ["name"] = row.Name,
        ["status"] = row.Status,
        ["address"] = OrgFormValidation.AddressJson(row.Address, OrgFormValidation.FormatNational(row.Address.PhoneE164, row.Address.Country)),
    };

    async Task<(Guid Id, Guid PartnerId, string PartnerName, string Name, OrgAddress Address, string Status)?> LoadClientAsync(
        NpgsqlConnection c, NpgsqlTransaction tx, Guid id, bool forShare = false)
    {
        // r4-F2: FOR SHARE on create so a concurrent client deactivate serializes with this read
        // (no migration / no BEFORE INSERT). Edit loads stay unlocked.
        await using var cmd = new NpgsqlCommand(
            """
            SELECT c.client_id, c.partner_id, c.name, c.address_line_1, c.address_line_2, c.city, c.country, c.region,
                   c.postal_code, c.phone, c.email, c.time_zone, c.status, p.name AS partner_name
              FROM auth.client c
              JOIN auth.partner p ON p.partner_id = c.partner_id
             WHERE c.client_id = $1
            """ + (forShare ? " FOR SHARE OF c" : ""), c, tx);
        cmd.Parameters.Add(new() { Value = id });
        await using var r = await cmd.ExecuteReaderAsync();
        if (!await r.ReadAsync()) return null;
        var addr = new OrgAddress(
            r.GetString(3), r.IsDBNull(4) ? "" : r.GetString(4), r.GetString(5), r.GetString(6).Trim(),
            r.GetString(7), r.GetString(8), r.GetString(9), r.IsDBNull(10) ? null : r.GetString(10), r.GetString(11));
        return (r.GetGuid(0), r.GetGuid(1), r.GetString(13), r.GetString(2), addr, r.GetString(12));
    }

    static async Task InsertClientAsync(NpgsqlConnection c, NpgsqlTransaction tx, Guid id, Guid partnerId, string name, OrgAddress a)
    {
        await using var cmd = new NpgsqlCommand(
            """
            INSERT INTO auth.client
              (client_id, partner_id, name, address_line_1, address_line_2, city, country, region, postal_code, phone, email, time_zone, status)
            VALUES ($1,$2,$3,$4,$5,$6,$7,$8,$9,$10,$11,$12,'active')
            """, c, tx);
        BindClient(cmd, id, partnerId, name, a);
        try { await cmd.ExecuteNonQueryAsync(); }
        catch (PostgresException ex) when (IsNameUniqueViolation(ex, "client_partner_name_ci_ux"))
        { throw Validation([new("name", "A client with this name already exists for this partner.")]); }
        // H1: RLS 42501 must not surface as 500 — same not_found shape as foreign-partner scope.
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.InsufficientPrivilege)
        { throw Err(404, "not_found"); }
    }

    static async Task UpdateClientAsync(NpgsqlConnection c, NpgsqlTransaction tx, Guid id, Guid partnerId, string name, OrgAddress a)
    {
        // REQ-068: partner_id not updated (parent immutable); retained for call-site clarity.
        _ = partnerId;
        await using var cmd = new NpgsqlCommand(
            """
            UPDATE auth.client SET
              name=$2, address_line_1=$3, address_line_2=$4, city=$5, country=$6, region=$7,
              postal_code=$8, phone=$9, email=$10, time_zone=$11
             WHERE client_id=$1
            """, c, tx);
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
        try
        {
            // H1: RLS can yield 0 rows; never return the unsaved body as success.
            var n = await cmd.ExecuteNonQueryAsync();
            if (n == 0) throw Err(404, "not_found");
        }
        catch (PostgresException ex) when (IsNameUniqueViolation(ex, "client_partner_name_ci_ux"))
        { throw Validation([new("name", "A client with this name already exists for this partner.")]); }
        catch (PostgresException ex) when (ex.MessageText is "org_inactive_readonly")
        { throw Err(409, "org_inactive"); }
        catch (PostgresException ex) when (ex.MessageText is "client_partner_id_immutable")
        { throw Err(422, "parent_immutable"); }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.InsufficientPrivilege)
        { throw Err(404, "not_found"); }
    }

    static void BindClient(NpgsqlCommand cmd, Guid id, Guid partnerId, string name, OrgAddress a)
    {
        cmd.Parameters.Add(new() { Value = id });
        cmd.Parameters.Add(new() { Value = partnerId });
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

    static async Task<bool> PartnerExistsAsync(NpgsqlConnection c, NpgsqlTransaction tx, Guid partnerId)
    {
        await using var cmd = new NpgsqlCommand("SELECT 1 FROM auth.partner WHERE partner_id = $1 LIMIT 1", c, tx);
        cmd.Parameters.Add(new() { Value = partnerId });
        await using var r = await cmd.ExecuteReaderAsync();
        return await r.ReadAsync();
    }

    /// <summary>DEC-576: derive partner from client_id-only create bodies for change_denied scope.</summary>
    static async Task<Guid?> PartnerIdFromClientBodyAsync(NpgsqlConnection c, NpgsqlTransaction tx, JsonElement o)
    {
        if (!o.TryGetProperty("client_id", out var cidEl) || !LoginConfigValidator.TryUuid(cidEl, out var clientId) || clientId == Guid.Empty)
            return null;
        await using var cmd = new NpgsqlCommand(
            "SELECT partner_id FROM auth.client WHERE client_id = $1 LIMIT 1", c, tx);
        cmd.Parameters.Add(new() { Value = clientId });
        var v = await cmd.ExecuteScalarAsync();
        return v is Guid g && g != Guid.Empty ? g : null;
    }

    static async Task<bool> ClientNameTakenAsync(NpgsqlConnection c, NpgsqlTransaction tx, Guid partnerId, string name, Guid? exclude)
    {
        await using var cmd = new NpgsqlCommand(
            exclude is null
                ? "SELECT 1 FROM auth.client WHERE partner_id = $1 AND lower(name) = lower($2) LIMIT 1"
                : "SELECT 1 FROM auth.client WHERE partner_id = $1 AND lower(name) = lower($2) AND client_id <> $3 LIMIT 1",
            c, tx);
        cmd.Parameters.Add(new() { Value = partnerId });
        cmd.Parameters.Add(new() { Value = name });
        if (exclude is { } ex) cmd.Parameters.Add(new() { Value = ex });
        await using var r = await cmd.ExecuteReaderAsync();
        return await r.ReadAsync();
    }
}
