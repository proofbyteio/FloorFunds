using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Npgsql;
using NpgsqlTypes;

namespace Admin.Api;

// Location sign-in (login config) endpoints and the partner reason-bounds endpoints (spec v1.1-S2a).
// One part of the partial class LoginConfigApi; the class declaration and shared constants are in LoginConfigApi.cs.
public sealed partial class LoginConfigApi
{
    static async Task<LlcRow?> LoadAsync(NpgsqlConnection c, NpgsqlTransaction tx, Guid location, Guid filterPartner, bool forUpdate)
    {
        // Server query filter on partner_id (LD L173) in addition to RLS. The row's oidc_authority / oidc_client_id / secret_ref copies are
        // never selected: deployment config is the source of truth [TLD 2026-11-04 10:02 Q1; V11-ROWSECRETCLEANUP].
        await using var cmd = new NpgsqlCommand(
            """
            SELECT l.partner_id, l.slug, l.name, c.provider_kind, c.display_name, c.entra_allowed_tenant_ids,
                   c.allow_db_fallback, c.mfa_required, c.row_version, c.created_by, c.created_at, c.updated_by, c.updated_at
            FROM auth.location l JOIN auth.location_login_config c ON c.location_id = l.location_id
            WHERE l.location_id = $1 AND l.partner_id = $2
            """ + (forUpdate ? " FOR UPDATE OF c" : ""), c, tx);
        cmd.Parameters.Add(new() { Value = location });
        cmd.Parameters.Add(new() { Value = filterPartner });
        await using var r = await cmd.ExecuteReaderAsync();
        if (!await r.ReadAsync()) return null;
        return new LlcRow(location, r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetFieldValue<Guid[]>(5),
            r.GetBoolean(6), r.GetBoolean(7), r.GetInt64(8), r.GetGuid(9), r.GetFieldValue<DateTime>(10), r.GetGuid(11), r.GetFieldValue<DateTime>(12));
    }

    static string T(DateTime d) => AuditOutbox.Ts(new DateTimeOffset(DateTime.SpecifyKind(d, DateTimeKind.Utc)));

    JsonObject View(LlcRow r, bool super, ReasonBounds? limits = null)
    {
        var v = new JsonObject
        {
            ["location_id"] = r.LocationId.ToString("D"), ["partner_id"] = r.PartnerId.ToString("D"), ["slug"] = r.Slug, ["name"] = r.Name,
            ["provider_kind"] = r.ProviderKind, ["display_name"] = r.DisplayName,
            ["entra_allowed_tenant_ids"] = new JsonArray(r.Tenants.Select(t => (JsonNode)JsonValue.Create(t.ToString("D"))!).ToArray()),
        };
        // [TLD 2026-11-04 10:02 Q1] oidc_* and secret.set follow deployment config (Entra:Authority / Entra:ClientId / Entra:SecretRef) for
        // every entra location, never the row copy. [TLD 2026-11-04 10:02 Q2] oidc_* AND secret are Super Admin only: for a Partner Admin
        // or an org:V reader the keys are omitted (not null), as login_config_view_restricted and UX mockup cbb3ab4b.
        if (super)
        {
            var isEntra = r.ProviderKind == "entra";
            v["oidc_authority"] = isEntra ? opt.EntraAuthority : null;
            v["oidc_client_id"] = isEntra ? opt.EntraClientId : null;
            // secret is {set} only: rotated_at is dropped [TLD 2026-11-04 10:42]; the last rotation date comes from the secret store (V11-ROTATEDAT).
            v["secret"] = new JsonObject { ["set"] = isEntra };
        }
        v["allow_db_fallback"] = r.AllowDbFallback; v["mfa_required"] = r.MfaRequired; v["row_version"] = r.RowVersion;
        v["created_by"] = r.CreatedBy.ToString("D"); v["created_at"] = T(r.CreatedAt);
        v["updated_by"] = r.UpdatedBy.ToString("D"); v["updated_at"] = T(r.UpdatedAt);
        // DEC-107 [TLD 2026-11-04 16:32 Q2=(ii)]: the GET only (screen 9 Edit) carries the reason bounds; Slice A (TLD 08:00 Q3): the
        // location's partner's bounds from the resolver. The PUT 200 / POST 201 bodies stay unchanged.
        if (limits is { } b) { v["reason_min_length"] = b.Min; v["reason_max_length"] = b.Max; }
        return v;
    }

    IResult ViewResult(HttpContext ctx, int status, LlcRow r, Caller who, ReasonBounds? limits = null)
    {
        ctx.Response.Headers.ETag = $"\"{r.RowVersion}\"";
        return Json(status, View(r, who.IsSuper, limits));
    }

    /// <summary>tenant_bound_elsewhere (§5.2), under per-tenant advisory locks taken in sorted order (§8.5).</summary>
    static async Task<bool> TenantBoundAsync(NpgsqlConnection c, NpgsqlTransaction tx, Guid[] tenants, Guid partner)
    {
        bool bound = false;
        foreach (var t in tenants.Distinct().OrderBy(x => x.ToString("D"), StringComparer.Ordinal))
        {
            await using var l = new NpgsqlCommand("SELECT pg_advisory_xact_lock(hashtext('llc-tenant:' || $1::text))", c, tx);
            l.Parameters.Add(new() { Value = t });
            await l.ExecuteNonQueryAsync();
            await using var q = new NpgsqlCommand("SELECT auth.tenant_bound_elsewhere($1, $2)", c, tx);
            q.Parameters.Add(new() { Value = t });
            q.Parameters.Add(new() { Value = partner });
            bound |= await q.ExecuteScalarAsync() is true;
        }
        return bound;
    }

    static async Task InsertChangeAsync(NpgsqlConnection c, NpgsqlTransaction tx, Guid changeId, Guid location, Caller who, string? reason,
        DateTimeOffset at, bool created, string[] changed, JsonObject? before, JsonObject after, long rowVersion)
    {
        await using var cmd = new NpgsqlCommand(
            """
            INSERT INTO auth.location_login_config_change (change_id, location_id, actor_user_id, admin_type, reason, at, change_kind, changed_fields, before, after, row_version)
            VALUES ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11)
            """, c, tx);
        cmd.Parameters.Add(new() { Value = changeId });
        cmd.Parameters.Add(new() { Value = location });
        cmd.Parameters.Add(new() { Value = who.Id.UserId });
        cmd.Parameters.Add(new() { Value = who.Id.AdminType });
        cmd.Parameters.Add(new() { Value = (object?)reason ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.Text });
        cmd.Parameters.Add(new() { Value = at.UtcDateTime, NpgsqlDbType = NpgsqlDbType.TimestampTz });
        cmd.Parameters.Add(new() { Value = created ? "created" : "updated" });
        cmd.Parameters.Add(new() { Value = changed, NpgsqlDbType = NpgsqlDbType.Array | NpgsqlDbType.Text });
        cmd.Parameters.Add(new() { Value = (object?)before?.ToJsonString() ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.Jsonb });
        cmd.Parameters.Add(new() { Value = after.ToJsonString(), NpgsqlDbType = NpgsqlDbType.Jsonb });
        cmd.Parameters.Add(new() { Value = rowVersion });
        await cmd.ExecuteNonQueryAsync();
        await using var recorded = new NpgsqlCommand("SELECT auth.record_login_write('location_login_config', $1)", c, tx);
        recorded.Parameters.Add(new() { Value = location });
        await recorded.ExecuteNonQueryAsync();
    }

    // ---------- Slice A: per-partner reason-length bounds ----------

    sealed record PrbRow(Guid PartnerId, int Min, int Max, Guid UpdatedBy, DateTime UpdatedAt, long RowVersion);

    /// <summary>If-Match "0" = "expect unset": the first PUT on a partner with no row (its GET has no ETag) [TLD 2026-11-05 11:23 A, replaces
    /// the 08:00 Q2 "1"]. A partner with a row always has row_version >= 1, so a late second "0" is a 409 and never updates the row.</summary>
    public const long ReasonBoundsUnsetVersion = 0;
    /// <summary>The INSERT is at v1 (persisted versions start at 1) [TLD 11:23 A].</summary>
    public const long ReasonBoundsCreateVersion = 1;
    /// <summary>The reason-bounds PUT accepts "0" (unset) besides the positive versions; the location PUT keeps IfMatchRe (no "0").</summary>
    static readonly Regex PrbIfMatchRe = new(@"^""(0|[1-9][0-9]{0,17})""\z", RegexOptions.CultureInvariant);

    /// <summary>Needs app.* scope super, or partner with app.partner_id set (RLS prb_admin): every caller of the resolver has it.</summary>
    static async Task<PrbRow?> LoadBoundsAsync(NpgsqlConnection c, NpgsqlTransaction tx, Guid partner, bool forUpdate)
    {
        await using var cmd = new NpgsqlCommand(forUpdate
            ? "SELECT reason_min_length, reason_max_length, updated_by, updated_at, row_version FROM auth.read_partner_bounds($1)"
            : "SELECT reason_min_length, reason_max_length, updated_by, updated_at, row_version FROM auth.partner_reason_bounds WHERE partner_id = $1", c, tx);
        cmd.Parameters.Add(new() { Value = partner });
        await using var r = await cmd.ExecuteReaderAsync();
        if (!await r.ReadAsync()) return null;
        return new PrbRow(partner, r.GetInt32(0), r.GetInt32(1), r.GetGuid(2), r.GetFieldValue<DateTime>(3), r.GetInt64(4));
    }

    /// <summary>
    /// THE reason-bounds resolver [TLD 08:00 Q3]: the partner's auth.partner_reason_bounds row if present, else the deployment config
    /// LoginConfig:ReasonMinLength / ReasonMaxLength (startup snapshot; ships 10/500 = DEC-115's inherit). Used by the limits GET, the
    /// location GET, and the location PUT / POST reason check, so screen 9's hint and the server agree.
    /// </summary>
    async Task<ReasonBounds> ResolveBoundsAsync(NpgsqlConnection c, NpgsqlTransaction tx, Guid partner) =>
        await LoadBoundsAsync(c, tx, partner, false) is { } r ? new ReasonBounds(r.Min, r.Max) : ReasonBounds.FromConfig(opt);

    /// <summary>
    /// The ONE read check point for another partner's reason bounds: GET .../reason-bounds and GET /api/orgs/login-config/limits?partner_id=.
    /// DEC-426: Super Admin any partner, or Partner Admin whose AssignedPartners contains that partner.
    /// </summary>
    static bool MayReadPartnerBounds(Caller who, Guid partner) =>
        who.IsSuper || (who.IsPartnerAdmin && who.Grant.AssignedPartners.Contains(partner));

    /// <summary>org:partner_reason_bounds:write [LD 12b1d9cd]: built-in Super Admin or ANY Partner Admin, any partner [Confirmed DEC-111].</summary>
    static bool MayWritePartnerBounds(Caller who) => who.IsAdmin && who.Grant.PartnerReasonBoundsWrite;

    static JsonObject LimitsJson(ReasonBounds b) => new() { ["reason_min_length"] = b.Min, ["reason_max_length"] = b.Max };

    /// <summary>
    /// Identity in the reason-bounds view [TLD 11:23 identity scope, SSE2 relay; interim pending LS-OQ-61 / PQ-240, NOT a DEC]: a Partner Admin
    /// reading ANOTHER partner's bounds gets no `updated_by`; a Partner Admin on their own partner and every Super Admin keep it. Bounds,
    /// row_version / ETag and updated_at stay. Applies to every reason-bounds view (GET and the PUT 200 bodies); audit events keep full identity.
    /// </summary>
    /// ALLOWLIST [TLD 2026-11-05 13:27 item 2]: only a Super Admin, or a Partner Admin of THIS partner, sees updated_by. Any other or future
    /// admin type (e.g. a Client Admin) fails closed (no updated_by). Who may call the endpoint is decided elsewhere and is not widened here.
    /// DEC-144 gap 1: the same predicate is also `bounds_editor` on every view, including when no row exists. A missing row is not authority
    /// and is not a refusal. The value comes from the validated token identity, never from the row, the body, or a browser label.
    public static bool ShowsBoundsEditor(AdminIdentity id, Guid partner) =>
        id.AdminType == "super" || (id.AdminType == "partner" && id.PartnerId is { } p && p == partner);

    JsonObject BoundsView(Caller who, Guid partner, PrbRow? r)
    {
        var b = r is null ? ReasonBounds.FromConfig(opt) : new ReasonBounds(r.Min, r.Max);
        var editor = who.IsSuper || (who.IsPartnerAdmin && who.Grant.AssignedPartners.Contains(partner));
        var v = new JsonObject
        {
            ["partner_id"] = partner.ToString("D"), ["reason_min_length"] = b.Min, ["reason_max_length"] = b.Max,
            ["source"] = r is null ? "default" : "partner", ["bounds_editor"] = editor,
        };
        if (r is not null)
        {
            v["row_version"] = r.RowVersion;
            if (editor) v["updated_by"] = r.UpdatedBy.ToString("D");
            v["updated_at"] = T(r.UpdatedAt);
        }
        return v;
    }

    /// <summary>ETag only when the partner has a row [TLD 08:00 Q2]: an unset partner's GET has none (the first PUT sends If-Match "0", TLD 11:23 A).</summary>
    IResult BoundsResult(HttpContext ctx, Caller who, Guid partner, PrbRow? r)
    {
        if (r is not null) ctx.Response.Headers.ETag = $"\"{r.RowVersion}\"";
        return Json(200, BoundsView(who, partner, r));
    }

    /// <summary>Malformed or nil partner id = 404 not_found (as a malformed location id). S2a has no partner registry: any other id is a partner.</summary>
    static Guid PartnerFromPath(string s) => ParseId(s) is { } g && g != Guid.Empty ? g : throw Err(404, "not_found");

    // ---------- GET /api/orgs/partners/{partner_id}/login-config/reason-bounds (Slice A) ----------

    public Task<IResult> GetReasonBoundsAsync(HttpContext ctx, string partnerId) => Run(ctx, async (Caller who, NpgsqlConnection c, NpgsqlTransaction tx) =>
    {
        if (!who.IsAdmin) throw Err(403, "forbidden");
        var partner = PartnerFromPath(partnerId);
        if (!MayReadPartnerBounds(who, partner)) throw Err(404, "not_found");
        var row = await LoadBoundsAsync(c, tx, partner, false);
        await tx.CommitAsync();
        return BoundsResult(ctx, who, partner, row);
    });

    // ---------- PUT /api/orgs/partners/{partner_id}/login-config/reason-bounds (Slice A) ----------

    /// <summary>
    /// Step order as the location PUT [TLD 08:00 Q1]: 401 / 403 (before the body is read), 404, 428 precondition_required (no If-Match)
    /// / 400 if_match_invalid, 409 concurrency_conflict + current_row_version, then 413 / 400 malformed_body / 422. No 412.
    /// Unset partner: If-Match "0" (expect unset) creates the row at v1; any other version = 409 with current_row_version 0 [TLD 11:23 A].
    /// A set partner: "0" = 409 with the current row_version (a late second create never updates the row) [TLD 11:23 A].
    /// Racing first PUTs: one INSERT wins; the other hits the primary key (23505) and gets 409 + the winner's row_version [TLD 08:00b(1)].
    /// 200 on create and update; ETag = the new row_version. Same values on a stored row = 200, nothing written, no event, no bump
    /// [TLD 11:23 B]; an explicit first PUT always creates v1 + event, even with the inherited default values [TLD 11:23 C].
    /// </summary>
    public Task<IResult> PutReasonBoundsAsync(HttpContext ctx, string partnerId) => Run(ctx, async (Caller who, NpgsqlConnection c, NpgsqlTransaction tx) =>
    {
        if (!MayWritePartnerBounds(who)) throw Err(403, "forbidden");
        var read = await ReadBodyAsync(ctx);
        if (read.TimedOut) throw BodyTimeout(ctx, who);
        var partner = PartnerFromPath(partnerId);
        var im = ctx.Request.Headers.IfMatch;
        if (im.Count == 0) throw Err(428, "precondition_required");
        if (im.Count != 1 || PrbIfMatchRe.Match(im[0] ?? "") is not { Success: true } m) throw Err(400, "if_match_invalid");
        var expected = long.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);

        var row = await LoadBoundsAsync(c, tx, partner, true);
        var current = row?.RowVersion ?? ReasonBoundsUnsetVersion;
        if (current != expected) throw Err(409, "concurrency_conflict", b => b["current_row_version"] = current);
        if (read.TooLarge) throw Err(413, "payload_too_large");
        if (ParseObject(read.Bytes) is not { } o) throw Err(400, "malformed_body");
        var errs = new List<FieldError>();
        if (LoginConfigValidator.ValidateBounds(o, errs) is not { } n) { await tx.RollbackAsync(); throw Validation(errs); }
        var old = row is null ? ReasonBounds.FromConfig(opt) : new ReasonBounds(row.Min, row.Max);
        if (row is not null && old == n)
        {
            await tx.RollbackAsync(); // no-op PUT: nothing written, no event (as the location PUT, OQ-P3-6).
            return BoundsResult(ctx, who, partner, row);
        }
        var now = Now();
        var created = row is null;
        var next = created ? ReasonBoundsCreateVersion : expected + 1;
        try
        {
            await using var w = new NpgsqlCommand(
                "SELECT auth.save_partner_bounds($1, $2, $3, $4, $5, $6)", c, tx);
            w.Parameters.Add(new() { Value = partner });
            w.Parameters.Add(new() { Value = expected });
            w.Parameters.Add(new() { Value = n.Min });
            w.Parameters.Add(new() { Value = n.Max });
            w.Parameters.Add(new() { Value = who.Id.UserId });
            w.Parameters.Add(new() { Value = now.UtcDateTime, NpgsqlDbType = NpgsqlDbType.TimestampTz });
            if (await w.ExecuteScalarAsync() is not long) throw Err(409, "concurrency_conflict", b => b["current_row_version"] = current);
        }
        catch (PostgresException x) when (created && x.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            // TLD 08:00b(1): a racing first PUT committed the row first. Report the winner's version.
            await tx.RollbackAsync();
            await using var tx2 = await c.BeginTransactionAsync();
            // The principal is transaction-local, so the rolled-back transaction dropped it.
            // Same begin_request as Run, same session token, not a second open_session.
            try { await BeginRequestAsync(c, tx2, who.SessionToken); }
            catch (PostgresException ex) when (IsAccessChanged(ex))
            {
                await tx2.RollbackAsync();
                throw new AccessChangedClosed();
            }
            catch (PostgresException ex) when (IsClosedSession(ex))
            {
                await tx2.RollbackAsync();
                throw new ClosedSession();
            }
            await SetScopeAsync(c, tx2, who.Grant, who.Id.UserId);
            var won = await LoadBoundsAsync(c, tx2, partner, true) ?? throw new InvalidOperationException("unique violation without a row");
            await tx2.CommitAsync();
            throw Err(409, "concurrency_conflict", b => b["current_row_version"] = won.RowVersion);
        }
        await using (var recorded = new NpgsqlCommand("SELECT auth.record_login_write('partner_reason_bounds', $1)", c, tx))
        {
            recorded.Parameters.Add(new() { Value = partner });
            await recorded.ExecuteNonQueryAsync();
        }
        await outbox.InsertAsync(c, tx, AuditOutbox.PartnerReasonBoundsChanged(Guid.CreateVersion7(), now, who.Id, who.RequestId, partner, created, next,
            old.Min, old.Max, n.Min, n.Max), CancellationToken.None);
        var saved = await LoadBoundsAsync(c, tx, partner, true) ?? throw new InvalidOperationException("row vanished");
        await tx.CommitAsync();
        return BoundsResult(ctx, who, partner, saved);
    });

    static List<string> DowngradeFields(bool mfaBefore, bool fallbackBefore, LoginConfigInput n)
    {
        var f = new List<string>();
        if (mfaBefore && !n.MfaRequired) f.Add("mfa_required");
        if (!fallbackBefore && n.AllowDbFallback) f.Add("allow_db_fallback");
        return f;
    }

    // ---------- GET /api/orgs/locations/{id}/login-config ----------

    public Task<IResult> GetAsync(HttpContext ctx, string id) => Run(ctx, async (Caller who, NpgsqlConnection c, NpgsqlTransaction tx) =>
    {
        // Step 2: org:V (built-in admins hold it; a reader holds it on listed locations).
        // DEC-489: sign_in_config View. DEC-497: limits helper stays ungated separately.
        if (!who.IsAdmin && who.Grant.OrgViewLocations.Count == 0) throw Err(403, "forbidden");
        await EnsureLevel(who, ScreenLevels.SignInConfig, ScreenLevels.View);
        var loc = ParseId(id) ?? throw Err(404, "not_found");
        var real = await LocationPartnerAsync(loc) ?? throw Err(404, "not_found");
        if (who.IsPartnerAdmin && !who.Grant.AssignedPartners.Contains(real)) throw Err(404, "not_found");
        if (!who.IsAdmin && !who.Grant.OrgViewLocations.Contains(loc)) throw Err(404, "not_found");
        // Scope was set from the grant inside Run. org:V is the resolved location list.
        var row = await LoadAsync(c, tx, loc, real, false) ?? throw Err(404, "not_found");
        var bounds = await ResolveBoundsAsync(c, tx, row.PartnerId); // Slice A: the location's partner
        await tx.CommitAsync();
        return ViewResult(ctx, 200, row, who, bounds);
    });

    // ---------- GET /api/orgs/login-config/limits (DEC-107, TLD 2026-11-04 16:32 Q2=(ii)) ----------

    /// <summary>
    /// The reason bounds for screen 9 Create (no location yet, so no GET to carry them): exactly reason_min_length / reason_max_length.
    /// Same read rule as the GET's step 2 (org:V); 401 / 403 as everywhere. Slice A (TLD 08:00 Q3), through the resolver:
    /// ?partner_id=X (the create page's partner) = X's bounds, behind the LS-OQ-61 read check point (else 404 not_found; malformed = 422
    /// partner_id_format); no partner_id = a Partner Admin's own partner, else (Super Admin, org:V reader) the deployment config.
    /// </summary>
    public Task<IResult> LimitsAsync(HttpContext ctx) => Run(ctx, async (Caller who, NpgsqlConnection c, NpgsqlTransaction tx) =>
    {
        if (!who.IsAdmin && who.Grant.OrgViewLocations.Count == 0) throw Err(403, "forbidden");
        Guid? partner = null;
        if (ctx.Request.Query.TryGetValue("partner_id", out var q))
        {
            if (q.Count != 1 || ParseId(q[0] ?? "") is not { } g || g == Guid.Empty) throw Validation([new("partner_id", "partner_id_format")]);
            if (!MayReadPartnerBounds(who, g)) throw Err(404, "not_found");
            partner = g;
        }
        else if (who.IsPartnerAdmin && who.Grant.AssignedPartners.Count == 1) partner = who.Grant.AssignedPartners.First();
        if (partner is not { } p) return Json(200, LimitsJson(ReasonBounds.FromConfig(opt)));
        var b = await ResolveBoundsAsync(c, tx, p);
        await tx.CommitAsync();
        return Json(200, LimitsJson(b));
    });

    // ---------- GET /api/orgs/locations/{id}/login-config/changes ----------

    public Task<IResult> ChangesAsync(HttpContext ctx, string id) => Run(ctx, async (Caller who, NpgsqlConnection c, NpgsqlTransaction tx) =>
    {
        if (!who.IsAdmin) throw Err(403, "forbidden");
        await EnsureLevel(who, ScreenLevels.SignInConfig, ScreenLevels.View);
        var loc = ParseId(id) ?? throw Err(404, "not_found");
        var real = await LocationPartnerAsync(loc) ?? throw Err(404, "not_found");
        if (who.IsPartnerAdmin && !who.Grant.AssignedPartners.Contains(real)) throw Err(404, "not_found");
        await using var cmd = new NpgsqlCommand(
            """
            SELECT ch.change_id, ch.at, ch.actor_user_id, ch.admin_type, ch.change_kind, ch.changed_fields, ch.before::text, ch.after::text, ch.reason, ch.row_version
            FROM auth.location_login_config_change ch JOIN auth.location l ON l.location_id = ch.location_id
            WHERE ch.location_id = $1 AND l.partner_id = $2
            ORDER BY ch.at DESC, ch.row_version DESC LIMIT 100
            """, c, tx);
        cmd.Parameters.Add(new() { Value = loc });
        cmd.Parameters.Add(new() { Value = real });
        var items = new JsonArray();
        await using (var r = await cmd.ExecuteReaderAsync())
            while (await r.ReadAsync())
                items.Add(new JsonObject
                {
                    ["change_id"] = r.GetGuid(0).ToString("D"), ["at"] = T(r.GetFieldValue<DateTime>(1)), ["actor_user_id"] = r.GetGuid(2).ToString("D"),
                    ["admin_type"] = r.GetString(3), ["change_kind"] = r.GetString(4),
                    ["changed_fields"] = new JsonArray(r.GetFieldValue<string[]>(5).Select(s => (JsonNode)JsonValue.Create(s)!).ToArray()),
                    ["before"] = r.IsDBNull(6) ? null : JsonNode.Parse(r.GetString(6)), ["after"] = JsonNode.Parse(r.GetString(7)),
                    ["reason"] = r.IsDBNull(8) ? null : r.GetString(8), ["row_version"] = r.GetInt64(9),
                });
        await tx.CommitAsync();
        return Json(200, new JsonObject { ["items"] = items });
    });

    // ---------- PUT /api/orgs/locations/{id}/login-config ----------

    public Task<IResult> PutAsync(HttpContext ctx, string id) => Run(ctx, async (Caller who, NpgsqlConnection c, NpgsqlTransaction tx) =>
    {
        var loc = ParseId(id);
        // Step 2, decided before the body is read [TLD 2026-11-04 9:04, OQ-P3-8]; the body is read afterwards only to name the attempted fields.
        // DEC-461 / DEC-489: sign_in_config Edit via LoginMethodWrite (SA bypasses).
        // DEC-562: also write level_denied (keep change_denied).
        if (!who.IsAdmin || !who.Grant.LoginMethodWrite)
        {
            await WriteLevelDeniedAsync(who, ScreenLevels.SignInConfig, "edit", ScreenLevels.Edit);
            if (loc is { } l0 && await LocationPartnerAsync(l0) is { } p0)
                await DenyAsync(who, "not_admin", p0, l0, LoginConfigValidator.AttemptedFields(ParseObject(await TryReadBodyAsync(ctx))));
            throw Err(403, "forbidden");
        }
        await EnsureLevel(who, ScreenLevels.SignInConfig, ScreenLevels.Edit);
        var read = await ReadBodyAsync(ctx);
        // [TLD 2026-11-04 9:53/10:02, P3-7] an incomplete body is answered at once (before steps 3-6): nothing to evaluate, nothing written.
        if (read.TimedOut) throw BodyTimeout(ctx, who);
        var body = ParseObject(read.Bytes);
        // Steps 3-4.
        if (loc is not { } location) throw Err(404, "not_found");
        var real = await LocationPartnerAsync(location) ?? throw Err(404, "not_found");
        if (who.IsPartnerAdmin && !who.Grant.AssignedPartners.Contains(real))
        {
            await DenyAsync(who, "forbidden_scope", real, location, LoginConfigValidator.AttemptedFields(body));
            throw Err(404, "not_found");
        }
        // Step 5.
        var im = ctx.Request.Headers.IfMatch;
        if (im.Count == 0) throw Err(428, "precondition_required");
        if (im.Count != 1 || IfMatchRe.Match(im[0] ?? "") is not { Success: true } m) throw Err(400, "if_match_invalid");
        var expected = long.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);

        // admin_api has no UPDATE, so this read cannot FOR UPDATE. The version predicate inside
        // auth.save_location_login_config is the write lock; a lost race returns 0 and becomes 409.
        var row = await LoadAsync(c, tx, location, real, false) ?? throw Err(404, "not_found");
        // DEC-509 / DEC-510 / DEC-512 / DEC-513: refuse location login-config writes when the
        // location's client or partner is inactive. Same 422 shape as PutOrgLocationAsync.
        // Client check first (DEC-513); SA not exempt (matches DEC-418).
        {
            var orgLoc = await LoadOrgLocationAsync(c, tx, location) ?? throw Err(404, "not_found");
            await EnsureLocationEditAncestorsActiveAsync(c, tx, orgLoc.ClientId, orgLoc.PartnerId);
        }
        // Step 6.
        if (row.RowVersion != expected) throw Err(409, "concurrency_conflict", b => b["current_row_version"] = row.RowVersion);
        // Step 7. Oversize = 413, nothing written (rolled back) [TLD 2026-11-04 9:28, P3-2]; steps 3-6 still answer first (P3-3: no change).
        if (read.TooLarge) throw Err(413, "payload_too_large");
        if (body is not { } o) throw Err(400, "malformed_body");
        // Step 8.
        var errs = new List<FieldError>();
        var bounds = await ResolveBoundsAsync(c, tx, row.PartnerId); // Slice A: the location's partner
        var n = LoginConfigValidator.ValidateWrite(o, "", row.Current, bounds, errs, out var bound);
        var tenantBound = bound.Length > 0 && await TenantBoundAsync(c, tx, bound, row.PartnerId);
        if (tenantBound) errs.Add(new("entra_allowed_tenant_ids/0", "tenant_bound_elsewhere"));
        if (errs.Count > 0)
        {
            await tx.RollbackAsync();
            if (tenantBound) await DenyAsync(who, "tenant_bound_elsewhere", row.PartnerId, location, ["entra_allowed_tenant_ids"]);
            throw Validation(errs);
        }
        // Steps 9-10.
        var down = DowngradeFields(row.MfaRequired, row.AllowDbFallback, n!);
        if (down.Count > 0 && who.IsPartnerAdmin)
        {
            await tx.RollbackAsync();
            await DenyAsync(who, "not_super_admin", row.PartnerId, location, down);
            throw Err(403, "not_super_admin");
        }
        if (down.Count > 0 && n!.Reason is null) throw Err(400, "reason_required");

        // Step 11: new state; the server owns oidc_* and secret_ref (TLD 2026-11-04 9:49, D-51). [TLD 2026-11-04 10:02 Q1] deployment
        // config is the source of truth and the row columns are a non-authoritative copy kept only for the DB CHECK (db/ frozen;
        // V11-ROWSECRETCLEANUP): set from config on a switch to entra, cleared on a switch to database, left untouched (never read,
        // never rewritten) on Entra -> Entra. changed_fields names them only on a provider switch.
        var entra = n!.ProviderKind == "entra";
        var wasEntra = row.ProviderKind == "entra";
        var keepCopy = entra && wasEntra;
        var changed = new List<string>();
        if (n.ProviderKind != row.ProviderKind) changed.Add("provider_kind");
        if (n.DisplayName != row.DisplayName) changed.Add("display_name");
        if (!n.Tenants.SequenceEqual(row.Tenants)) changed.Add("entra_allowed_tenant_ids");
        if (entra != wasEntra) { changed.Add("oidc_authority"); changed.Add("oidc_client_id"); changed.Add("secret_ref"); }
        if (n.AllowDbFallback != row.AllowDbFallback) changed.Add("allow_db_fallback");
        if (n.MfaRequired != row.MfaRequired) changed.Add("mfa_required");
        if (changed.Count == 0)
        {
            await tx.RollbackAsync(); // no-op PUT: nothing written, no event (OQ-P3-6).
            return ViewResult(ctx, 200, row, who);
        }

        var now = Now();
        await using (var up = new NpgsqlCommand(
            "SELECT auth.save_location_login_config($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, $12, $13)", c, tx))
        {
            up.Parameters.Add(new() { Value = location });
            up.Parameters.Add(new() { Value = expected });
            up.Parameters.Add(new() { Value = n.ProviderKind });
            up.Parameters.Add(new() { Value = n.DisplayName });
            up.Parameters.Add(new() { Value = n.Tenants });
            up.Parameters.Add(new() { Value = entra ? opt.EntraAuthority : DBNull.Value, NpgsqlDbType = NpgsqlDbType.Text });
            up.Parameters.Add(new() { Value = entra ? opt.EntraClientId : DBNull.Value, NpgsqlDbType = NpgsqlDbType.Text });
            up.Parameters.Add(new() { Value = keepCopy });
            up.Parameters.Add(new() { Value = entra ? opt.EntraSecretRef : DBNull.Value, NpgsqlDbType = NpgsqlDbType.Text });
            up.Parameters.Add(new() { Value = n.AllowDbFallback });
            up.Parameters.Add(new() { Value = n.MfaRequired });
            up.Parameters.Add(new() { Value = who.Id.UserId });
            up.Parameters.Add(new() { Value = now.UtcDateTime, NpgsqlDbType = NpgsqlDbType.TimestampTz });
            var wrote = await up.ExecuteScalarAsync();
            var savedRows = wrote switch { int i => (long)i, long l => l, _ => 0L };
            if (savedRows != 1)
                throw Err(409, "concurrency_conflict", b => b["current_row_version"] = row.RowVersion);
        }
        var changeId = Guid.CreateVersion7();
        var after = AuditOutbox.State(n.ProviderKind, n.Tenants, n.AllowDbFallback, n.MfaRequired);
        var cf = changed.ToArray();
        await InsertChangeAsync(c, tx, changeId, location, who, n.Reason, now, false, cf, row.State, after, expected + 1);
        await outbox.InsertAsync(c, tx, AuditOutbox.ProviderChanged(Guid.CreateVersion7(), now, who.Id, who.RequestId, row.PartnerId, location, changeId, false,
            expected + 1, cf, row.State, after, n.Reason), CancellationToken.None);
        var saved = await LoadAsync(c, tx, location, row.PartnerId, false) ?? throw new InvalidOperationException("row vanished");
        await tx.CommitAsync();
        return ViewResult(ctx, 200, saved, who);
    });
}
