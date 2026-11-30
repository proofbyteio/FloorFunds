using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Npgsql;
using NpgsqlTypes;

namespace Admin.Api;

// Org locations: list, get, edit, create (POST /api/orgs/locations) and their helpers.
// One part of the partial class LoginConfigApi; the class declaration and shared constants are in LoginConfigApi.cs.
public sealed partial class LoginConfigApi
{
    /// <summary>DEC-476 / DEC-418: location edit (and DEC-509 sign-in write) when client is inactive.</summary>
    const string InactiveClientEditSentence =
        "This location's client is inactive, so the location can't be edited. Activate the client first.";

    /// <summary>DEC-512 / DEC-510: location edit and sign-in write when partner is inactive.</summary>
    const string InactivePartnerEditSentence =
        "This location's partner is inactive, so the location can't be edited. Activate the partner first.";

    /// <summary>
    /// DEC-509 / DEC-510 / DEC-512 / DEC-513: for location edit and location sign-in settings writes,
    /// refuse when client or partner is inactive. Client check first (both inactive → client sentence).
    /// Super Admin is not exempt (matches DEC-418).
    /// </summary>
    async Task EnsureLocationEditAncestorsActiveAsync(
        NpgsqlConnection c, NpgsqlTransaction tx, Guid? clientId, Guid partnerId)
    {
        if (clientId is { } cid)
        {
            var client = await LoadClientAsync(c, tx, cid);
            if (client is not null
                && !string.Equals(client.Value.Status, "active", StringComparison.Ordinal))
                throw Validation([new("client_id", InactiveClientEditSentence)]);
        }
        var partner = await LoadPartnerAsync(c, tx, partnerId);
        if (partner is not null
            && !string.Equals(partner.Value.Status, "active", StringComparison.Ordinal))
            throw Validation([new("partner_id", InactivePartnerEditSentence)]);
    }

    // ---------- POST /api/orgs/locations ----------

    const string SlugAlphabet = "0123456789abcdefghjkmnpqrstvwxyz";

    /// <summary>16 base32 chars from a CSPRNG (80 bits), grouped xxxx-xxxx-xxxx-xxxx (LD L193).</summary>
    public static string NewSlug()
    {
        Span<char> s = stackalloc char[19];
        int j = 0;
        for (int i = 0; i < 16; i++)
        {
            if (i > 0 && i % 4 == 0) s[j++] = '-';
            s[j++] = SlugAlphabet[RandomNumberGenerator.GetInt32(SlugAlphabet.Length)];
        }
        return new string(s);
    }

    /// <summary>Locations the resolved grant can already read. An empty list is 200, not an error.</summary>
    public Task<IResult> LocationsAsync(HttpContext ctx) => Run(ctx, async (Caller who, NpgsqlConnection c, NpgsqlTransaction tx) =>
    {
        if (!who.MayReadLocations) throw Err(403, "forbidden");
        await EnsureLevel(who, ScreenLevels.Locations, ScreenLevels.View);
        var q = ParseListQuery(ctx, ["name", "status", "client_name"]);
        var total = await CountScopedLocationsAsync(c, tx, who, q);
        var orderCol = q.Sort switch
        {
            "status" => "l.status",
            "client_name" => "c.name",
            _ => "l.name",
        };
        var sql = $"""
            SELECT l.location_id, l.partner_id, l.client_id, l.name, l.slug, l.status,
                   c.name AS client_name
              FROM auth.location l
              LEFT JOIN auth.client c ON c.client_id = l.client_id
             WHERE l.status = $1
               AND ($2::text IS NULL OR l.name ILIKE '%' || $2 || '%' ESCAPE E'\\')
             ORDER BY {orderCol} {(q.DirDesc ? "DESC" : "ASC")}, l.location_id ASC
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
            var clientId = r.IsDBNull(2) ? (Guid?)null : r.GetGuid(2);
            var partnerId = r.GetGuid(1);
            var locationId = r.GetGuid(0);
            if (who.IsPartnerAdmin && !who.Grant.AssignedPartners.Contains(partnerId)) continue;
            if (who.IsClientAdmin && (clientId is null || !who.Grant.AssignedClients.Contains(clientId.Value))) continue;
            if (who.IsLocationAdmin && !who.Grant.AssignedLocations.Contains(locationId)) continue;
            rows.Add(new JsonObject
            {
                ["location_id"] = locationId.ToString("D"),
                ["partner_id"] = partnerId.ToString("D"),
                ["client_id"] = clientId?.ToString("D"),
                ["client_name"] = r.IsDBNull(6) ? null : r.GetString(6),
                ["name"] = r.GetString(3),
                ["slug"] = r.GetString(4),
                ["status"] = r.GetString(5),
            });
        }
        return Json(200, ListPage(rows, total, q.Page));
    });

    public Task<IResult> GetOrgLocationAsync(HttpContext ctx, string id) => Run(ctx, async (Caller who, NpgsqlConnection c, NpgsqlTransaction tx) =>
    {
        if (!who.MayReadLocations) throw Err(403, "forbidden");
        await EnsureLevel(who, ScreenLevels.Locations, ScreenLevels.View);
        if (ParseId(id) is not { } loc || loc == Guid.Empty) throw Err(404, "not_found");
        var row = await LoadOrgLocationAsync(c, tx, loc) ?? throw Err(404, "not_found");
        // G1 404 not_found for out-of-scope (same shape as PA foreign partner).
        if (!who.IsSuper && who.IsPartnerAdmin && !who.Grant.AssignedPartners.Contains(row.PartnerId))
            throw Err(404, "not_found");
        if (who.IsClientAdmin && (row.ClientId is null || !who.Grant.AssignedClients.Contains(row.ClientId.Value)))
            throw Err(404, "not_found");
        if (who.IsLocationAdmin && !who.Grant.AssignedLocations.Contains(row.Id))
            throw Err(404, "not_found");
        return Json(200, OrgLocationView(row));
    });

    public Task<IResult> PutOrgLocationAsync(HttpContext ctx, string id) => Run(ctx, async (Caller who, NpgsqlConnection c, NpgsqlTransaction tx) =>
    {
        // REQ-068 / DEC-286: location writes require IsAdmin (SA/PA). CA/LA cannot PUT (DEC-452 on top).
        // DEC-489: locations Edit.
        if (!who.IsAdmin) throw Err(403, "forbidden");
        await EnsureLevel(who, ScreenLevels.Locations, ScreenLevels.Edit);
        if (ParseId(id) is not { } loc || loc == Guid.Empty) throw Err(404, "not_found");
        var existing = await LoadOrgLocationAsync(c, tx, loc) ?? throw Err(404, "not_found");
        if (!who.IsSuper && who.IsPartnerAdmin && !who.Grant.AssignedPartners.Contains(existing.PartnerId))
            throw Err(404, "not_found");
        if (existing.Status == "inactive") throw Err(409, "org_inactive");
        var read = await ReadBodyAsync(ctx);
        if (read.TimedOut) throw BodyTimeout(ctx, who);
        if (read.TooLarge) throw Err(413, "payload_too_large");
        if (ParseObject(read.Bytes) is not { } o) throw Err(400, "malformed_body");
        if (o.TryGetProperty("status", out _)) throw Err(422, "status_immutable");
        var parsed = await ParseLocationBodyAsync(c, tx, who, o, excludeLocationId: loc);
        // DEC-421 / DEC-457 / DEC-479: client is immutable on location edit — field error (not parent_immutable).
        if (existing.ClientId is null || parsed.ClientId != existing.ClientId.Value)
            throw Validation([new("client_id",
                "A location's client can't be changed. Reload the page to see its current details.")]);
        await UpdateOrgLocationAsync(c, tx, loc, existing.ClientId.Value, existing.PartnerId, parsed.Name, parsed.Address);
        // F8: re-read inside the open transaction (same order as POST login-config ~1478–1479).
        // Loading after CommitAsync left the connection outside the tx and returned 500.
        var row = await LoadOrgLocationAsync(c, tx, loc) ?? throw new InvalidOperationException("row vanished");
        await tx.CommitAsync();
        return Json(200, OrgLocationView(row));
    });

    public Task<IResult> PostAsync(HttpContext ctx) => Run(ctx, async (Caller who, NpgsqlConnection c, NpgsqlTransaction tx) =>
    {
        // Step 2, decided before the body is read [TLD 2026-11-04 9:04, OQ-P3-8]: a 403 never depends on the body (never 400/413).
        // The refused create is still audited [TLD 2026-11-04 9:04, OQ-P3-2]: location_id null, target partner = the body's partner_id
        // when the body yields a valid one, else target.id / scope.partner_id absent (OQ-P3-10).
        // REQ-068 / DEC-286: location create requires IsAdmin (SA/PA). CA/LA cannot POST (DEC-452 on top).
        // DEC-335: Location Admin gets no Create option (explicit before IsAdmin).
        // DEC-461 / DEC-489: grid locations level < 2 clears OrgCreateEdit → 403 (same as non-admin).
        // login_config on create still needs LoginMethodWrite (checked below).
        // DEC-562: also write level_denied (keep change_denied).
        if (who.IsLocationAdmin || !who.IsAdmin || !who.Grant.OrgCreateEdit)
        {
            await WriteLevelDeniedAsync(who, ScreenLevels.Locations, "edit", ScreenLevels.Edit);
            var b0 = ParseObject(await TryReadBodyAsync(ctx));
            var lc0 = b0 is { } o0 && o0.TryGetProperty("login_config", out var l0) ? l0 : (JsonElement?)null;
            await DenyAsync(who, "not_admin", b0 is { } ob ? LoginConfigValidator.BodyPartner(ob) : null, null, LoginConfigValidator.AttemptedFields(lc0));
            throw Err(403, "forbidden");
        }
        var read = await ReadBodyAsync(ctx);
        if (read.TimedOut) throw BodyTimeout(ctx, who); // P3-7, as PUT
        // Steps 3-4 (create: the body's partner_id). Needs the body, so oversize is 413 [TLD 2026-11-04 9:28, P3-2] and a non-object
        // body is 400 here (authorised callers only); neither writes anything.
        if (read.TooLarge) throw Err(413, "payload_too_large");
        if (ParseObject(read.Bytes) is not { } o) throw Err(400, "malformed_body");

        // DEC-592: LoginMethodWrite gate before ParseLocationBodyAsync when login_config is present (invalid body still audited).
        if (o.TryGetProperty("login_config", out var lcEl) && !who.Grant.LoginMethodWrite)
        {
            // DEC-576: change_denied needs a partner even for client_id-only FFP bodies.
            var denyPartner = LoginConfigValidator.BodyPartner(o)
                ?? await PartnerIdFromClientBodyAsync(c, tx, o);
            await WriteLevelDeniedAsync(who, ScreenLevels.SignInConfig, "edit", ScreenLevels.Edit);
            await DenyAsync(who, "not_admin", denyPartner, null,
                LoginConfigValidator.AttemptedFields(lcEl.ValueKind == JsonValueKind.Object ? lcEl : null));
            throw Err(403, "forbidden");
        }

        // FFP STEP 4: client_id + required address; partner_id comes from the client (login_config still optional, not expanded).
        var parsed = await ParseLocationBodyAsync(c, tx, who, o, excludeLocationId: null);
        var errs = new List<FieldError>();
        var bounds = await ResolveBoundsAsync(c, tx, parsed.PartnerId);
        LoginConfigInput? cfg = null;
        Guid[] bound = [];
        if (o.TryGetProperty("login_config", out lcEl))
        {
            // login_config on create is a LoginMethodWrite surface (SA/PA), not Client Admin (gate above).
            if (lcEl.ValueKind != JsonValueKind.Object) errs.Add(new("login_config", "type"));
            else cfg = LoginConfigValidator.ValidateWrite(lcEl, "login_config/", null, bounds, errs, out bound);
        }
        var tenantBound = bound.Length > 0 && await TenantBoundAsync(c, tx, bound, parsed.PartnerId);
        if (tenantBound) errs.Add(new("login_config/entra_allowed_tenant_ids/0", "tenant_bound_elsewhere"));
        if (errs.Count > 0)
        {
            await tx.RollbackAsync();
            if (tenantBound) await DenyAsync(who, "tenant_bound_elsewhere", parsed.PartnerId, null, ["entra_allowed_tenant_ids"]);
            throw Validation(errs);
        }
        if (cfg is not null)
        {
            var down = DowngradeFields(true, false, cfg);
            if (down.Count > 0 && who.IsPartnerAdmin)
            {
                await tx.RollbackAsync();
                await DenyAsync(who, "not_super_admin", parsed.PartnerId, null, down);
                throw Err(403, "not_super_admin");
            }
            if (down.Count > 0 && cfg.Reason is null) throw Err(400, "reason_required");
        }

        var location = Guid.NewGuid();
        var slug = NewSlug();
        var now = Now();
        await using (var ins = new NpgsqlCommand(
            """
            INSERT INTO auth.location
              (location_id, partner_id, client_id, slug, name,
               address_line_1, address_line_2, city, country, region, postal_code, phone, email, time_zone, status)
            VALUES ($1,$2,$3,$4,$5,$6,$7,$8,$9,$10,$11,$12,$13,$14,'active')
            """, c, tx))
        {
            BindOrgLocation(ins, location, parsed.PartnerId, parsed.ClientId, slug, parsed.Name, parsed.Address);
            try { await ins.ExecuteNonQueryAsync(); }
            catch (PostgresException ex) when (IsNameUniqueViolation(ex, "location_client_name_ci_ux"))
            { throw Validation([new("name", "A location with this name already exists for this client.")]); }
            catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.InsufficientPrivilege)
            { throw Err(404, "not_found"); }
        }
        if (cfg is null)
        {
            var clientName = await ClientNameAsync(c, tx, parsed.ClientId) ?? "";
            var partnerName = await PartnerNameAsync(c, tx, parsed.PartnerId);
            await tx.CommitAsync();
            ctx.Response.Headers.Location = $"/api/orgs/locations/{location:D}";
            return Json(201, OrgLocationView((location, parsed.PartnerId, parsed.ClientId, clientName, partnerName, slug, parsed.Name, parsed.Address, "active")));
        }
        var entra = cfg.ProviderKind == "entra";
        await using (var ins = new NpgsqlCommand(
            """
            INSERT INTO auth.location_login_config (location_id, provider_kind, display_name, entra_allowed_tenant_ids, oidc_authority, oidc_client_id,
                   secret_ref, allow_db_fallback, mfa_required, created_by, created_at, updated_by, updated_at, row_version)
            VALUES ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, $10, $11, 1)
            """, c, tx))
        {
            ins.Parameters.Add(new() { Value = location });
            ins.Parameters.Add(new() { Value = cfg.ProviderKind });
            ins.Parameters.Add(new() { Value = cfg.DisplayName });
            ins.Parameters.Add(new() { Value = cfg.Tenants });
            ins.Parameters.Add(new() { Value = entra ? opt.EntraAuthority : DBNull.Value, NpgsqlDbType = NpgsqlDbType.Text });
            ins.Parameters.Add(new() { Value = entra ? opt.EntraClientId : DBNull.Value, NpgsqlDbType = NpgsqlDbType.Text });
            ins.Parameters.Add(new() { Value = entra ? opt.EntraSecretRef : DBNull.Value, NpgsqlDbType = NpgsqlDbType.Text }); // TLD 9:49, D-51
            ins.Parameters.Add(new() { Value = cfg.AllowDbFallback });
            ins.Parameters.Add(new() { Value = cfg.MfaRequired });
            ins.Parameters.Add(new() { Value = who.Id.UserId });
            ins.Parameters.Add(new() { Value = now.UtcDateTime, NpgsqlDbType = NpgsqlDbType.TimestampTz });
            await ins.ExecuteNonQueryAsync();
        }
        var changed = new List<string> { "provider_kind", "display_name" };
        if (cfg.Tenants.Length > 0) changed.Add("entra_allowed_tenant_ids");
        if (entra) { changed.Add("oidc_authority"); changed.Add("oidc_client_id"); changed.Add("secret_ref"); }
        if (cfg.AllowDbFallback) changed.Add("allow_db_fallback");
        changed.Add("mfa_required");
        var cf = changed.ToArray();
        var changeId = Guid.CreateVersion7();
        var after = AuditOutbox.State(cfg.ProviderKind, cfg.Tenants, cfg.AllowDbFallback, cfg.MfaRequired);
        await InsertChangeAsync(c, tx, changeId, location, who, cfg.Reason, now, true, cf, null, after, 1);
        await outbox.InsertAsync(c, tx, AuditOutbox.ProviderChanged(Guid.CreateVersion7(), now, who.Id, who.RequestId, parsed.PartnerId, location, changeId, true,
            1, cf, null, after, cfg.Reason), CancellationToken.None);
        var saved = await LoadAsync(c, tx, location, parsed.PartnerId, false) ?? throw new InvalidOperationException("row vanished");
        await tx.CommitAsync();
        ctx.Response.Headers.Location = $"/api/orgs/locations/{location:D}/login-config";
        return ViewResult(ctx, 201, saved, who);
    });

    sealed record LocationBody(Guid ClientId, Guid PartnerId, string Name, OrgAddress Address);

    async Task<LocationBody> ParseLocationBodyAsync(
        NpgsqlConnection c, NpgsqlTransaction tx, Caller who, JsonElement o, Guid? excludeLocationId)
    {
        var errs = new List<FieldError>();
        foreach (var p in o.EnumerateObject())
            if (p.Name is not ("client_id" or "name" or "address" or "login_config"))
                errs.Add(new(p.Name, "unknown_field"));

        Guid clientId = default;
        if (!o.TryGetProperty("client_id", out var cid) || cid.ValueKind != JsonValueKind.String
            || !Guid.TryParseExact(cid.GetString(), "D", out clientId) || clientId == Guid.Empty)
            errs.Add(new("client_id", "Select a client."));

        // DEC-275: CA scope check before load — foreign client_id must not leak as a field error.
        // G1 404 not_found (no DenyAsync: audit Denied requires a target partner).
        if (clientId != Guid.Empty && who.IsClientAdmin && !who.Grant.AssignedClients.Contains(clientId))
            throw Err(404, "not_found");
        // r4-F2: lock the client row on create (excludeLocationId null) so deactivate cannot
        // race between this status read and the location INSERT.
        var client = clientId == Guid.Empty
            ? null
            : await LoadClientAsync(c, tx, clientId, forShare: excludeLocationId is null);
        if (clientId != Guid.Empty && client is null)
        {
            // G1: missing and out-of-scope (RLS) both 404 for PA/CA; SA still gets the field error.
            if (who.IsPartnerAdmin || who.IsClientAdmin)
                throw Err(404, "not_found");
            errs.Add(new("client_id", "Select a client."));
        }
        var partnerId = client?.PartnerId ?? Guid.Empty;
        if (client is not null && who.IsPartnerAdmin && !who.Grant.AssignedPartners.Contains(partnerId))
        {
            await DenyAsync(who, "forbidden_scope", partnerId, null, ["client_id"]);
            throw Err(404, "not_found");
        }
        // DEC-370 / DEC-418: refuse create and edit when the client is inactive.
        // Field error on client_id so the form can show it (not 409 ancestor_inactive).
        // DEC-418: also runs when excludeLocationId is set (PutOrgLocationAsync).
        // DEC-509: Put login-config (sign-in settings) is gated separately in PutAsync with the same sentence.
        // DEC-476: edit path uses a distinct sentence.
        // DEC-479: create under inactive client uses the owner create sentence (supersedes DEC-476 "create unchanged").
        var clientInactive = client is not null
            && !string.Equals(client.Value.Status, "active", StringComparison.Ordinal);
        if (clientInactive)
            errs.Add(new("client_id", excludeLocationId is null
                ? "Select a client that's active. Inactive clients can't get new locations."
                : InactiveClientEditSentence));

        // DEC-422 / DEC-479: refuse creating a location under an inactive partner.
        // Field: partner_id (create form partner picker). Create only (excludeLocationId null).
        // DEC-510 / DEC-512 / DEC-513: on EDIT, also refuse when partner is inactive — but only when
        // the client is active (when both are inactive, client sentence wins).
        if (client is not null)
        {
            var partner = await LoadPartnerAsync(c, tx, client.Value.PartnerId);
            var partnerInactive = partner is not null
                && !string.Equals(partner.Value.Status, "active", StringComparison.Ordinal);
            if (partnerInactive)
            {
                if (excludeLocationId is null)
                    errs.Add(new("partner_id",
                        "Select a partner that's active. Inactive partners can't get new locations."));
                else if (!clientInactive)
                    errs.Add(new("partner_id", InactivePartnerEditSentence));
            }
        }

        string? nameRaw = null;
        if (!o.TryGetProperty("name", out var nm) || nm.ValueKind == JsonValueKind.Null) nameRaw = null;
        else if (nm.ValueKind != JsonValueKind.String) errs.Add(new("name", "Enter a location name."));
        else nameRaw = nm.GetString();
        var name = OrgFormValidation.ValidateEntityName("location", nameRaw, errs);
        if (name is not null && clientId != Guid.Empty
            && await LocationNameTakenAsync(c, tx, clientId, name, excludeLocationId))
            errs.Add(new("name", "A location with this name already exists for this client."));

        OrgAddress? address = null;
        if (!o.TryGetProperty("address", out var addrEl) || addrEl.ValueKind != JsonValueKind.Object)
            errs.Add(new("address", "Enter a street address."));
        else
            address = await OrgFormValidation.ParseAddressAsync(addrEl, errs,
                country => CountryActive(c, tx, country),
                (co, re) => RegionExists(c, tx, co, re),
                (co, tz) => TimeZoneExists(c, tx, co, tz),
                co => PostalRule(c, tx, co));

        if (errs.Count > 0 || name is null || address is null || client is null)
            throw Validation(errs);
        return new LocationBody(client.Value.Id, client.Value.PartnerId, name, address);
    }

    static async Task<bool> LocationNameTakenAsync(
        NpgsqlConnection c, NpgsqlTransaction tx, Guid clientId, string name, Guid? exclude)
    {
        await using var cmd = new NpgsqlCommand(
            exclude is null
                ? """
                  SELECT 1 FROM auth.location
                   WHERE client_id = $1
                     AND lower(regexp_replace(btrim(name), '\s+', ' ', 'g'))
                       = lower(regexp_replace(btrim($2), '\s+', ' ', 'g'))
                   LIMIT 1
                  """
                : """
                  SELECT 1 FROM auth.location
                   WHERE client_id = $1
                     AND lower(regexp_replace(btrim(name), '\s+', ' ', 'g'))
                       = lower(regexp_replace(btrim($2), '\s+', ' ', 'g'))
                     AND location_id <> $3
                   LIMIT 1
                  """, c, tx);
        cmd.Parameters.Add(new() { Value = clientId });
        cmd.Parameters.Add(new() { Value = name });
        if (exclude is { } ex) cmd.Parameters.Add(new() { Value = ex });
        await using var r = await cmd.ExecuteReaderAsync();
        return await r.ReadAsync();
    }

    async Task<(Guid Id, Guid PartnerId, Guid? ClientId, string? ClientName, string? PartnerName, string Slug, string Name, OrgAddress? Address, string Status)?> LoadOrgLocationAsync(
        NpgsqlConnection c, NpgsqlTransaction tx, Guid id)
    {
        await using var cmd = new NpgsqlCommand(
            """
            SELECT l.location_id, l.partner_id, l.client_id, l.slug, l.name,
                   l.address_line_1, l.address_line_2, l.city, l.country, l.region, l.postal_code, l.phone, l.email, l.time_zone,
                   l.status, c.name AS client_name, p.name AS partner_name
              FROM auth.location l
              LEFT JOIN auth.client c ON c.client_id = l.client_id
              LEFT JOIN auth.partner p ON p.partner_id = l.partner_id
             WHERE l.location_id = $1
            """, c, tx);
        cmd.Parameters.Add(new() { Value = id });
        await using var r = await cmd.ExecuteReaderAsync();
        if (!await r.ReadAsync()) return null;
        OrgAddress? addr = null;
        if (!r.IsDBNull(5) && !r.IsDBNull(7) && !r.IsDBNull(8) && !r.IsDBNull(11) && !r.IsDBNull(13))
        {
            addr = new OrgAddress(
                r.GetString(5), r.IsDBNull(6) ? "" : r.GetString(6), r.GetString(7), r.GetString(8).Trim(),
                r.IsDBNull(9) ? "" : r.GetString(9), r.IsDBNull(10) ? "" : r.GetString(10),
                r.GetString(11), r.IsDBNull(12) ? null : r.GetString(12), r.GetString(13));
        }
        return (r.GetGuid(0), r.GetGuid(1), r.IsDBNull(2) ? null : r.GetGuid(2),
            r.IsDBNull(15) ? null : r.GetString(15),
            r.IsDBNull(16) ? null : r.GetString(16),
            r.GetString(3), r.GetString(4), addr, r.GetString(14));
    }

    static JsonObject OrgLocationView((Guid Id, Guid PartnerId, Guid? ClientId, string? ClientName, string? PartnerName, string Slug, string Name, OrgAddress? Address, string Status) row)
    {
        var o = new JsonObject
        {
            ["location_id"] = row.Id.ToString("D"),
            ["partner_id"] = row.PartnerId.ToString("D"),
            ["client_id"] = row.ClientId is { } c ? c.ToString("D") : null,
            ["client_name"] = row.ClientName,
            ["partner_name"] = row.PartnerName,
            ["slug"] = row.Slug,
            ["name"] = row.Name,
            ["status"] = row.Status,
        };
        if (row.Address is { } a)
            o["address"] = OrgFormValidation.AddressJson(a, OrgFormValidation.FormatNational(a.PhoneE164, a.Country));
        return o;
    }

    static void BindOrgLocation(NpgsqlCommand cmd, Guid id, Guid partnerId, Guid clientId, string slug, string name, OrgAddress a)
    {
        cmd.Parameters.Add(new() { Value = id });
        cmd.Parameters.Add(new() { Value = partnerId });
        cmd.Parameters.Add(new() { Value = clientId });
        cmd.Parameters.Add(new() { Value = slug });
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

    static async Task UpdateOrgLocationAsync(
        NpgsqlConnection c, NpgsqlTransaction tx, Guid id, Guid clientId, Guid partnerId, string name, OrgAddress a)
    {
        // REQ-068: do not SET client_id/partner_id (parent immutable); keep WHERE aligned for name uniqueness scope.
        _ = clientId;
        _ = partnerId;
        await using var cmd = new NpgsqlCommand(
            """
            UPDATE auth.location SET
              name=$2,
              address_line_1=$3, address_line_2=$4, city=$5, country=$6, region=$7,
              postal_code=$8, phone=$9, email=$10, time_zone=$11
             WHERE location_id=$1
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
            // Same row-count guard as UpdateClientAsync (H1). Location RLS already scopes via
            // actor_can_location → actor_can_partner; this still refuses a silent 0-row update.
            var n = await cmd.ExecuteNonQueryAsync();
            if (n == 0) throw Err(404, "not_found");
        }
        catch (PostgresException ex) when (IsNameUniqueViolation(ex, "location_client_name_ci_ux"))
        { throw Validation([new("name", "A location with this name already exists for this client.")]); }
        catch (PostgresException ex) when (ex.MessageText is "org_inactive_readonly")
        { throw Err(409, "org_inactive"); }
        catch (PostgresException ex) when (ex.MessageText is "location_client_id_immutable" or "client_partner_id_immutable")
        { throw Err(422, "parent_immutable"); }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.InsufficientPrivilege)
        { throw Err(404, "not_found"); }
    }
}
