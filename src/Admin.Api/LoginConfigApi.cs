using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Npgsql;
using NpgsqlTypes;

namespace Admin.Api;

/// <summary>A caller after step 1 (authn) and the server-side role lookup. Nothing here comes from request data.</summary>
public sealed record Caller(AdminIdentity Id, AdminGrant Grant, string RequestId, string SessionToken)
{
    public bool IsSuper => Grant.Role == BuiltInRole.SuperAdmin;
    public bool IsPartnerAdmin => Grant.Role == BuiltInRole.PartnerAdmin;
    public bool IsClientAdmin => Grant.Role == BuiltInRole.ClientAdmin;
    public bool IsLocationAdmin => Grant.Role == BuiltInRole.LocationAdmin;
    /// <summary>Super Admin or Partner Admin. Client Admin is not included (no partner/client write).</summary>
    public bool IsAdmin => IsSuper || IsPartnerAdmin;
    /// <summary>May list/get org partners/clients and lookups (SA, PA, CA, LA). Supervisors use MayReadLocations for lookups only (DEC-551/556).</summary>
    public bool MayManageLocations => IsAdmin || IsClientAdmin;
    /// <summary>May list/get locations (SA, PA, CA, or Location Admin under AssignedLocations).</summary>
    public bool MayReadLocations => IsAdmin || IsClientAdmin || IsLocationAdmin;
}

sealed record LlcRow(Guid LocationId, Guid PartnerId, string Slug, string Name, string ProviderKind, string DisplayName, Guid[] Tenants,
    bool AllowDbFallback, bool MfaRequired, long RowVersion,
    Guid CreatedBy, DateTime CreatedAt, Guid UpdatedBy, DateTime UpdatedAt)
{
    public CurrentConfig Current => new(ProviderKind, Tenants, AllowDbFallback, MfaRequired);
    public JsonObject State => AuditOutbox.State(ProviderKind, Tenants, AllowDbFallback, MfaRequired);
}

/// <summary>
/// S2a location login config endpoints (spec §3), check order §4. Trust boundary: app.resolved_global_admin,
/// app.resolved_partner_ids, and app.resolved_location_ids are set only by <see cref="SetScopeAsync"/>, transaction-local
/// (set_config(..., true)), from the resolved grant, never from the body, headers, query, path, or token admin_type.
/// All SQL is parameterised.
/// </summary>
public sealed partial class LoginConfigApi(AdminApiOptions opt, NpgsqlDataSource db, SessionIssuer tokens, IAdminDirectory directory,
    AuditOutbox outbox, ILogger<LoginConfigApi> log, TimeProvider clock)
{
    const int MaxBody = 64 * 1024;
    static readonly Regex IfMatchRe = new(@"^""([1-9][0-9]{0,17})""\z", RegexOptions.CultureInvariant);
    static readonly JsonDocumentOptions DocOpts = new() { MaxDepth = 16 };

    // ---------- plumbing ----------

    sealed class Fail(int status, JsonObject? body) : Exception
    {
        public int Status { get; } = status;
        public JsonObject? Body { get; } = body;
    }

    sealed class ClosedSession : Exception
    {
    }

    sealed class AccessChangedClosed : Exception
    {
    }

    const string ClosedBody = "{\"error\":\"session_expired\"}";
    const string AccessChangedBody = "{\"error\":\"access_changed\"}";

    static bool IsClosedSession(PostgresException ex)
        => ex.SqlState == PostgresErrorCodes.InsufficientPrivilege
           && ex.MessageText is "session_expired" or "session_denied";

    static bool IsAccessChanged(PostgresException ex)
        => ex.SqlState == PostgresErrorCodes.InsufficientPrivilege
           && ex.MessageText == "access_changed";

    static IResult Closed(HttpContext ctx)
    {
        ctx.Response.Headers.WWWAuthenticate = "Bearer";
        return Results.Text(ClosedBody, "application/json; charset=utf-8", null, 401);
    }

    static IResult AccessChanged(HttpContext ctx)
    {
        ctx.Response.Headers.WWWAuthenticate = "Bearer";
        return Results.Text(AccessChangedBody, "application/json; charset=utf-8", null, 401);
    }

    static Fail Err(int status, string code, Action<JsonObject>? more = null)
    {
        var b = new JsonObject { ["error"] = code };
        more?.Invoke(b);
        return new Fail(status, b);
    }

    /// <summary>
    /// DEC-489 / DEC-496 / DEC-503 / DEC-546 / DEC-549: Super Admin bypasses; else level ≥ need or 403
    /// with one auth.admin.level_denied outbox row (own short committed transaction).
    /// UI shows Access denied on 403.
    /// </summary>
    async Task EnsureLevel(Caller who, string screen, int need)
    {
        if (who.Grant.Meets(screen, need)) return;
        await WriteLevelDeniedAsync(who, screen, ActionForNeed(need), need);
        throw Err(403, "forbidden");
    }

    /// <summary>
    /// DEC-494 / DEC-505 / DEC-549: partner/client deactivate(+preview) needs Delete on that screen AND
    /// Locations Delete. One level_denied row naming the screen whose Delete level was missing.
    /// </summary>
    async Task EnsureLevelAndLocationsDelete(Caller who, string screen)
    {
        if (who.IsSuper) return;
        if (!who.Grant.Meets(screen, ScreenLevels.Delete))
        {
            await WriteLevelDeniedAsync(who, screen, "delete", ScreenLevels.Delete);
            throw Err(403, "forbidden");
        }
        if (!who.Grant.Meets(ScreenLevels.Locations, ScreenLevels.Delete))
        {
            await WriteLevelDeniedAsync(who, ScreenLevels.Locations, "delete", ScreenLevels.Delete);
            throw Err(403, "forbidden");
        }
    }

    static string ActionForNeed(int need) => need switch
    {
        ScreenLevels.View => "view",
        ScreenLevels.Edit => "edit",
        ScreenLevels.Delete => "delete",
        _ => throw new ArgumentOutOfRangeException(nameof(need), need, "need_level must be 1..3"),
    };

    /// <summary>role_wire strings for actor.roles (DEC-546 minItems 1).</summary>
    static string RoleWire(BuiltInRole role) => role switch
    {
        BuiltInRole.SuperAdmin => "super_admin",
        BuiltInRole.PartnerAdmin => "partner_admin",
        BuiltInRole.ClientAdmin => "client_admin",
        BuiltInRole.LocationAdmin => "supervisor",
        _ => "none",
    };

    /// <summary>DEC-549: level_denied on its own short outbox transaction (same pattern as WriteDeniedAsync).</summary>
    async Task WriteLevelDeniedAsync(Caller who, string screen, string action, int need)
    {
        Guid? partner = who.Id.PartnerId;
        if (partner is null && who.Grant.AssignedPartners.Count == 1)
            partner = who.Grant.AssignedPartners.First();
        var ev = AuditOutbox.LevelDenied(
            Guid.CreateVersion7(), Now(), who.Id, who.RequestId,
            [RoleWire(who.Grant.Role)], screen, action, need, partner);
        await using var c = await db.OpenConnectionAsync();
        await using var tx = await c.BeginTransactionAsync();
        await outbox.InsertAsync(c, tx, ev, CancellationToken.None);
        await tx.CommitAsync();
    }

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

    static IResult Json(int status, JsonNode body) => Results.Text(body.ToJsonString(), "application/json; charset=utf-8", null, status);

    /// <summary>
    /// Server-generated UUIDv7 per request, on every response (incl. 401 and 500); a client value is ignored, never echoed
    /// [TLD 2026-11-04 9:04, OQ-P3-3]. Name as v1 errors.md L67 [TLD 2026-11-04 9:20]. Set by <see cref="RequestEnvelope"/>
    /// middleware, so 405 and unrouted 404 carry it too [TLD 2026-11-04 9:28, P3-4]. The same value is the audit event's
    /// correlation_id and is in the 500 error log line.
    /// </summary>
    public const string RequestIdHeader = RequestEnvelope.Header;

    async Task<IResult> Run(HttpContext ctx, Func<Caller, NpgsqlConnection, NpgsqlTransaction, Task<IResult>> f)
    {
        var requestId = RequestEnvelope.Id(ctx);
        ctx.Response.Headers.CacheControl = "no-store";
        NpgsqlConnection? c = null;
        NpgsqlTransaction? tx = null;
        try
        {
            IssuedSession issued;
            try
            {
                var opened = await tokens.OpenAsync(ctx.Request, ctx.RequestAborted);
                if (opened is null) { ctx.Response.Headers.WWWAuthenticate = "Bearer"; return Results.StatusCode(401); }
                issued = opened;
            }
            catch (SessionClosedException)
            {
                return Closed(ctx);
            }
            catch (AccessChangedException)
            {
                return AccessChanged(ctx);
            }
            catch (IssuerUnavailableException)
            {
                return Results.StatusCode(503);
            }
            var id = issued.Identity;
            c = await db.OpenConnectionAsync(ctx.RequestAborted);
            tx = await c.BeginTransactionAsync(ctx.RequestAborted);
            try { await BeginRequestAsync(c, tx, issued.SessionToken); }
            catch (PostgresException ex) when (IsAccessChanged(ex))
            {
                await SafeRollback(c, tx);
                return AccessChanged(ctx);
            }
            catch (PostgresException ex) when (IsClosedSession(ex))
            {
                await SafeRollback(c, tx);
                return Closed(ctx);
            }
            catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.InsufficientPrivilege)
            {
                await SafeRollback(c, tx);
                return Results.StatusCode(403);
            }
            AdminGrant g;
            try { g = await directory.ResolveAsync(id, c, tx, ctx.RequestAborted); }
            catch (PostgresException)
            {
                await SafeRollback(c, tx);
                return Results.StatusCode(403);
            }
            await SetScopeAsync(c, tx, g, id.UserId);
            return await f(new Caller(Wire(id, g), g, requestId, issued.SessionToken), c, tx);
        }
        catch (Fail x)
        {
            await SafeRollback(c, tx);
            return x.Body is null ? Results.StatusCode(x.Status) : Json(x.Status, x.Body);
        }
        catch (ClosedSession)
        {
            await SafeRollback(c, tx);
            return Closed(ctx);
        }
        catch (AccessChangedClosed)
        {
            await SafeRollback(c, tx);
            return AccessChanged(ctx);
        }
        catch (Exception x)
        {
            if (c is not null) { try { NpgsqlConnection.ClearPool(c); } catch { } }
            log.LogError("admin-api request failed: {Type} {SqlState} request_id={RequestId}", x.GetType().Name, (x as PostgresException)?.SqlState, requestId);
            return Results.StatusCode(500);
        }
        finally
        {
            if (tx is not null) await tx.DisposeAsync();
            if (c is not null) await c.DisposeAsync();
        }
    }

    static AdminIdentity Wire(AdminIdentity token, AdminGrant g)
    {
        if (g.Role == BuiltInRole.SuperAdmin)
            return token with { AdminType = "super", PartnerId = null };
        if (g.Role == BuiltInRole.PartnerAdmin && g.AssignedPartners.Count == 1)
            return token with { AdminType = "partner", PartnerId = g.AssignedPartners.First() };
        if (g.Role == BuiltInRole.PartnerAdmin)
            return token with { AdminType = "partner", PartnerId = null };
        return token;
    }

    static async Task SafeRollback(NpgsqlConnection? c, NpgsqlTransaction? tx)
    {
        if (tx is null) return;
        try
        {
            // RollbackAsync disposes the transaction. The race handler rolls back before it throws Fail,
            // so this second rollback must tolerate an already-disposed transaction.
            if (tx.Connection is null) return;
            await tx.RollbackAsync();
        }
        catch (ObjectDisposedException) { }
        catch { if (c is not null) { try { NpgsqlConnection.ClearPool(c); } catch { } } }
    }

    DateTimeOffset Now()
    {
        var t = clock.GetUtcNow();
        return new DateTimeOffset(t.UtcTicks - t.UtcTicks % 10, TimeSpan.Zero); // PostgreSQL keeps microseconds.
    }

    static Guid? ParseId(string s) => Guid.TryParseExact(s, "D", out var g) ? g : null;

    /// <summary>
    /// The only admin-api writer of the request principal. Transaction-local.
    /// Called from Run after the issuer returns a session token, and again on the
    /// reason-bounds retry because that retry opens a new transaction. Both calls
    /// are begin_request of the same session token. The host does not call
    /// open_session and does not set app.request_iss or app.request_sub.
    /// </summary>
    static async Task BeginRequestAsync(NpgsqlConnection c, NpgsqlTransaction tx, string sessionToken)
    {
        await using var cmd = new NpgsqlCommand("SELECT auth.begin_request($1)", c, tx);
        cmd.Parameters.Add(new() { Value = sessionToken });
        await cmd.ExecuteNonQueryAsync();
    }

    /// <summary>Clears token admin_type. The resolved flags are not an authorization source.</summary>
    static async Task SetScopeAsync(NpgsqlConnection c, NpgsqlTransaction tx, AdminGrant g, Guid actor)
    {
        var partners = g.Role == BuiltInRole.SuperAdmin ? "" : string.Join(',', g.AssignedPartners.Select(id => id.ToString("D")));
        var locations = new HashSet<Guid>();
        if (g.Role != BuiltInRole.SuperAdmin)
        {
            foreach (var id in g.AssignedLocations) locations.Add(id);
            foreach (var id in g.OrgViewLocations) locations.Add(id);
        }
        var privileged = g.Role != BuiltInRole.None || g.OrgViewLocations.Count > 0;
        await using var cmd = new NpgsqlCommand(
            """
            SELECT set_config('app.resolved_global_admin', $1, true),
                   set_config('app.resolved_partner_ids', $2, true),
                   set_config('app.resolved_location_ids', $3, true),
                   set_config('app.actor_user_id', $4, true),
                   set_config('app.perm_version', $5, true),
                   set_config('app.admin_type', '', true),
                   set_config('app.partner_id', '', true)
            """, c, tx);
        cmd.Parameters.Add(new() { Value = g.Role == BuiltInRole.SuperAdmin ? "on" : "" });
        cmd.Parameters.Add(new() { Value = partners });
        cmd.Parameters.Add(new() { Value = string.Join(',', locations.Select(id => id.ToString("D"))) });
        cmd.Parameters.Add(new() { Value = privileged ? actor.ToString("D") : "" });
        cmd.Parameters.Add(new() { Value = g.PermVersion.ToString(System.Globalization.CultureInfo.InvariantCulture) });
        await cmd.ExecuteNonQueryAsync();
    }

    /// <summary>§4 steps 3-4: the definer function sees every row, so it can tell missing (null) from out of scope.</summary>
    async Task<Guid?> LocationPartnerAsync(Guid location)
    {
        await using var c = await db.OpenConnectionAsync();
        await using var cmd = new NpgsqlCommand("SELECT auth.location_partner($1)", c);
        cmd.Parameters.Add(new() { Value = location });
        return await cmd.ExecuteScalarAsync() is Guid g ? g : null;
    }

    /// <summary>Denied events: their own short outbox-only transaction (§8.5). A failure here propagates (500, fail closed).</summary>
    async Task WriteDeniedAsync(JsonObject ev)
    {
        await using var c = await db.OpenConnectionAsync();
        await using var tx = await c.BeginTransactionAsync();
        await outbox.InsertAsync(c, tx, ev, CancellationToken.None);
        await tx.CommitAsync();
    }

    Task DenyAsync(Caller who, string reason, Guid? targetPartner, Guid? location, IEnumerable<string> attempted) =>
        WriteDeniedAsync(AuditOutbox.Denied(Guid.CreateVersion7(), Now(), who.Id, who.RequestId, reason, targetPartner, location, attempted));

    /// <summary>The body as read: <see cref="TooLarge"/> = over 64 KiB by Content-Length (nothing read) or while reading (chunked or
    /// unknown length: reading stops at the first buffer past the cap) [TLD 2026-11-04 9:28, P3-2]. <see cref="TimedOut"/> = not fully
    /// received within BodyReadTimeout [TLD 2026-11-04 9:53/10:02, P3-7]. Bytes is null when TooLarge or TimedOut.</summary>
    readonly record struct ReadBody(byte[]? Bytes, bool TooLarge, bool TimedOut = false);

    /// <summary>Reads at most 64 KiB + one 8 KiB buffer. Reaching the end marks the body consumed (<see cref="RequestEnvelope"/>);
    /// a body left unread gets Connection: close and a bounded drain after the response, so the client sees the status, not a reset.</summary>
    async Task<ReadBody> ReadBodyAsync(HttpContext ctx)
    {
        var req = ctx.Request;
        // Checked before the first read, so Expect: 100-continue over the cap never gets a 100 Continue [P3-8].
        if (req.ContentLength is > MaxBody) return new(null, true);
        using var ms = new MemoryStream();
        var (end, _) = await RequestEnvelope.ReadBoundedAsync(ctx, opt.BodyReadTimeout, MaxBody, seg => ms.Write(seg.Span));
        switch (end)
        {
            case RequestEnvelope.BodyEnd.OverLimit: return new(null, true);
            case RequestEnvelope.BodyEnd.TimedOut: return new(null, false, true);
            case RequestEnvelope.BodyEnd.Failed: throw new BadHttpRequestException("request body read failed");
        }
        RequestEnvelope.MarkBodyRead(ctx);
        return new(ms.ToArray(), false);
    }

    /// <summary>408 request_timeout [TLD 2026-11-04 9:53/10:02, P3-7]: ONE Warning line (request_id only, no exception), nothing
    /// written. The body stays unread, so RequestEnvelope adds Connection: close; its drain does not log again.</summary>
    Fail BodyTimeout(HttpContext ctx, Caller who)
    {
        log.LogWarning("admin-api request body not received within {Seconds} s: 408 request_timeout, request_id={RequestId}",
            opt.BodyReadTimeout.TotalSeconds, who.RequestId);
        RequestEnvelope.MarkWarned(ctx);
        return Err(408, "request_timeout");
    }

    /// <summary>For attributing a refusal only: any read problem (too large, aborted) = no body; never changes the answer.</summary>
    async Task<byte[]?> TryReadBodyAsync(HttpContext ctx)
    {
        try { return (await ReadBodyAsync(ctx)).Bytes; }
        catch (Exception x) when (x is BadHttpRequestException or IOException or OperationCanceledException) { return null; }
    }

    /// <summary>Step 7. Null = not a JSON object (or too large, duplicate keys, too deep).</summary>
    static JsonElement? ParseObject(byte[]? body)
    {
        if (body is null || body.Length == 0) return null;
        try
        {
            using var d = JsonDocument.Parse(body, DocOpts);
            if (d.RootElement.ValueKind != JsonValueKind.Object || !StringsDecodable(d.RootElement) || LoginConfigValidator.HasDuplicateKeys(d.RootElement)) return null;
            return d.RootElement.Clone();
        }
        catch (JsonException) { return null; }
    }

    /// <summary>F-SURR [SSE2 9b3b546d, TLD 2026-11-04 15:58]: JsonDocument.Parse accepts an unpaired or reversed surrogate escape
    /// ("\ud83d", "\ude00\ud83d"), but GetString() / JsonProperty.Name then throw InvalidOperationException (was an empty-body 500).
    /// Every string value and property name is decoded once here, right after the body is parsed; one that cannot be decoded makes the
    /// body malformed: 400 malformed_body (spec v1.1-S2a §4 step 7 L259, error table L283; schema enum L510). Later GetString calls only
    /// see bodies that passed this. The catch is only around these decode calls.</summary>
    static bool StringsDecodable(JsonElement root)
    {
        try { Decode(root); return true; }
        catch (InvalidOperationException) { return false; }

        static void Decode(JsonElement e)
        {
            switch (e.ValueKind)
            {
                case JsonValueKind.Object: foreach (var p in e.EnumerateObject()) { _ = p.Name; Decode(p.Value); } break;
                case JsonValueKind.Array: foreach (var x in e.EnumerateArray()) Decode(x); break;
                case JsonValueKind.String: _ = e.GetString(); break;
            }
        }
    }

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

    static Fail Validation(List<FieldError> errs) => Err(422, "validation_failed", b =>
        b["fields"] = new JsonArray(errs.Select(e => (JsonNode)new JsonObject { ["field"] = e.Field, ["code"] = e.Code }).ToArray()));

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

    /// <summary>
    /// Partners that already exist, filtered by the resolved grant. PQ-284 reversible default:
    /// the shell offers this list and does not accept a typed partner id.
    /// </summary>
    public Task<IResult> PartnersAsync(HttpContext ctx) => Run(ctx, async (Caller who, NpgsqlConnection c, NpgsqlTransaction tx) =>
    {
        if (!who.MayManageLocations) throw Err(403, "forbidden");
        await using var cmd = new NpgsqlCommand("SELECT partner_id FROM auth.list_existing_partners()", c, tx);
        var ids = new JsonArray();
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync()) ids.Add(r.GetGuid(0).ToString());
        return Json(200, new JsonObject { ["partners"] = ids });
    });

    /// <summary>FFP shared lookups (DEC-258/260): active countries for address dropdowns.</summary>
    public Task<IResult> LookupCountriesAsync(HttpContext ctx) => Run(ctx, async (Caller who, NpgsqlConnection c, NpgsqlTransaction tx) =>
    {
        // DEC-551 / DEC-556 / DEC-557: Supervisor (Location Admin) may read lookups.
        if (!who.MayReadLocations) throw Err(403, "forbidden");
        await using var cmd = new NpgsqlCommand(
            "SELECT iso_code, name FROM auth.countries WHERE active ORDER BY name", c, tx);
        var rows = new JsonArray();
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
        {
            var code = r.GetString(0).Trim();
            rows.Add(new JsonObject { ["code"] = code, ["label"] = r.GetString(1) + " (" + code + ")" });
        }
        return Json(200, new JsonObject { ["countries"] = rows });
    });

    /// <summary>Regions for a country ISO code (?country=US|CA).</summary>
    public Task<IResult> LookupRegionsAsync(HttpContext ctx) => Run(ctx, async (Caller who, NpgsqlConnection c, NpgsqlTransaction tx) =>
    {
        if (!who.MayReadLocations) throw Err(403, "forbidden");
        var country = (ctx.Request.Query["country"].ToString() ?? "").Trim().ToUpperInvariant();
        if (country.Length != 2) throw Validation([new("country", "required")]);
        await using var cmd = new NpgsqlCommand(
            "SELECT iso_3166_2, name FROM auth.regions WHERE country_iso = $1 ORDER BY name", c, tx);
        cmd.Parameters.Add(new() { Value = country });
        var rows = new JsonArray();
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
            rows.Add(new JsonObject { ["code"] = r.GetString(0), ["label"] = r.GetString(1) + " (" + r.GetString(0) + ")" });
        return Json(200, new JsonObject { ["country"] = country, ["regions"] = rows });
    });

    /// <summary>IANA time zones for a country (?country=US|CA).</summary>
    public Task<IResult> LookupTimeZonesAsync(HttpContext ctx) => Run(ctx, async (Caller who, NpgsqlConnection c, NpgsqlTransaction tx) =>
    {
        if (!who.MayReadLocations) throw Err(403, "forbidden");
        var country = (ctx.Request.Query["country"].ToString() ?? "").Trim().ToUpperInvariant();
        if (country.Length != 2) throw Validation([new("country", "required")]);
        await using var cmd = new NpgsqlCommand(
            "SELECT iana_name, label FROM auth.time_zones WHERE country_iso = $1 ORDER BY label", c, tx);
        cmd.Parameters.Add(new() { Value = country });
        var rows = new JsonArray();
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
            rows.Add(new JsonObject { ["value"] = r.GetString(0), ["label"] = r.GetString(1) + " (" + r.GetString(0) + ")" });
        return Json(200, new JsonObject { ["country"] = country, ["time_zones"] = rows });
    });

    /// <summary>Postal-rule metadata for a country (?country=US|CA).</summary>
    public Task<IResult> LookupPostalRuleAsync(HttpContext ctx) => Run(ctx, async (Caller who, NpgsqlConnection c, NpgsqlTransaction tx) =>
    {
        if (!who.MayReadLocations) throw Err(403, "forbidden");
        var country = (ctx.Request.Query["country"].ToString() ?? "").Trim().ToUpperInvariant();
        if (country.Length != 2) throw Validation([new("country", "required")]);
        await using var cmd = new NpgsqlCommand(
            "SELECT pattern, max_length, normalize FROM auth.postal_rules WHERE country_iso = $1", c, tx);
        cmd.Parameters.Add(new() { Value = country });
        await using var r = await cmd.ExecuteReaderAsync();
        if (!await r.ReadAsync()) throw Err(404, "not_found");
        return Json(200, new JsonObject
        {
            ["country"] = country,
            ["pattern"] = r.GetString(0),
            ["max_length"] = r.GetInt32(1),
            ["normalize"] = r.GetString(2),
        });
    });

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

    static async Task<bool> CountryActive(NpgsqlConnection c, NpgsqlTransaction tx, string country)
    {
        await using var cmd = new NpgsqlCommand("SELECT 1 FROM auth.countries WHERE iso_code = $1 AND active LIMIT 1", c, tx);
        cmd.Parameters.Add(new() { Value = country });
        await using var r = await cmd.ExecuteReaderAsync();
        return await r.ReadAsync();
    }

    static async Task<bool> RegionExists(NpgsqlConnection c, NpgsqlTransaction tx, string country, string region)
    {
        await using var cmd = new NpgsqlCommand(
            "SELECT 1 FROM auth.regions WHERE country_iso = $1 AND iso_3166_2 = $2 LIMIT 1", c, tx);
        cmd.Parameters.Add(new() { Value = country });
        cmd.Parameters.Add(new() { Value = region });
        await using var r = await cmd.ExecuteReaderAsync();
        return await r.ReadAsync();
    }

    static async Task<bool> TimeZoneExists(NpgsqlConnection c, NpgsqlTransaction tx, string country, string iana)
    {
        await using var cmd = new NpgsqlCommand(
            "SELECT 1 FROM auth.time_zones WHERE country_iso = $1 AND iana_name = $2 LIMIT 1", c, tx);
        cmd.Parameters.Add(new() { Value = country });
        cmd.Parameters.Add(new() { Value = iana });
        await using var r = await cmd.ExecuteReaderAsync();
        return await r.ReadAsync();
    }

    static async Task<(string Pattern, int MaxLength, string Normalize)?> PostalRule(
        NpgsqlConnection c, NpgsqlTransaction tx, string country)
    {
        await using var cmd = new NpgsqlCommand(
            "SELECT pattern, max_length, normalize FROM auth.postal_rules WHERE country_iso = $1", c, tx);
        cmd.Parameters.Add(new() { Value = country });
        await using var r = await cmd.ExecuteReaderAsync();
        if (!await r.ReadAsync()) return null;
        return (r.GetString(0), r.GetInt32(1), r.GetString(2));
    }

    public Task<IResult> NavAsync(HttpContext ctx) => Run(ctx, async (Caller who, NpgsqlConnection c, NpgsqlTransaction tx) =>
    {
        if (c.State != System.Data.ConnectionState.Open || tx.Connection is null) throw Err(403, "forbidden");
        var screens = new JsonArray();
        // DEC-499: menu from each person's levels. DEC-496: SA hard bypass (full menu).
        // DEC-502: roles / release_check stay SA-only (not grid rows).
        if (who.IsSuper)
        {
            // REQ-068: list screens + create_* for SA create buttons.
            // DEC-343: create_location_admin removed from /api/nav (shell NAV_DEFS entry already gone; no test asserts the key).
            screens.Add("list_partners");
            screens.Add("list_clients");
            screens.Add("list_locations");
            screens.Add("create_partner");
            screens.Add("create_client");
            screens.Add("create_location");
            screens.Add("config");
            screens.Add("roles");
            screens.Add("release_check");
        }
        else if (who.IsPartnerAdmin)
        {
            // REQ-068 / DEC-499: hide list/create/config below the needed level.
            if (who.Grant.Meets(ScreenLevels.Clients, ScreenLevels.View)) screens.Add("list_clients");
            if (who.Grant.Meets(ScreenLevels.Locations, ScreenLevels.View)) screens.Add("list_locations");
            if (who.Grant.Meets(ScreenLevels.MyPartner, ScreenLevels.View)) screens.Add("my_partner");
            if (who.Grant.Meets(ScreenLevels.Clients, ScreenLevels.Edit)) screens.Add("create_client");
            if (who.Grant.Meets(ScreenLevels.Locations, ScreenLevels.Edit)) screens.Add("create_location");
            if (who.Grant.Meets(ScreenLevels.SignInConfig, ScreenLevels.Edit)) screens.Add("config");
        }
        else if (who.IsClientAdmin)
        {
            // DEC-286 / DEC-499: CA views locations + my_client when level ≥ View; no create_* keys.
            if (who.Grant.Meets(ScreenLevels.Locations, ScreenLevels.View)) screens.Add("list_locations");
            if (who.Grant.Meets(ScreenLevels.MyClient, ScreenLevels.View)) screens.Add("my_client");
        }
        else if (who.IsLocationAdmin)
        {
            // DEC-303 / DEC-499: supervisor — assigned locations list only when View.
            if (who.Grant.Meets(ScreenLevels.Locations, ScreenLevels.View)) screens.Add("list_locations");
        }
        // DEC-498 / DEC-499: catalog only when Catalog View (CatalogNav still applies for role class).
        if (CatalogNav.Includes(who.Id.UserId, who.Grant)
            && who.Grant.Meets(ScreenLevels.Catalog, ScreenLevels.View))
            screens.Add("catalog");
        string signedInAs = "";
        await using (var sub = new NpgsqlCommand("SELECT auth.session_subject()", c, tx))
        {
            var value = await sub.ExecuteScalarAsync();
            if (value is string s) signedInAs = s;
        }
        return Json(200, new JsonObject
        {
            ["screens"] = screens,
            ["product_name"] = opt.ProductName,
            ["signed_in_as"] = signedInAs,
            ["role"] = SignedInCopy.Role(who.Grant.Role),
        });
    });

    /// <summary>Catalog stays read-only in this shell. The screen is granted to an admin; the write is not performed.</summary>
    public Task<IResult> CatalogScreenAsync(HttpContext ctx) => Run(ctx, async (Caller who, NpgsqlConnection c, NpgsqlTransaction tx) =>
    {
        if (c.State != System.Data.ConnectionState.Open || tx.Connection is null) throw Err(403, "forbidden");
        if (!CatalogNav.Includes(who.Id.UserId, who.Grant)) throw Err(403, "forbidden");
        // DEC-498: Catalog View required.
        await EnsureLevel(who, ScreenLevels.Catalog, ScreenLevels.View);
        return Json(200, new JsonObject { ["screen"] = "catalog", ["write"] = "held" });
    });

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

    // ---------- REQ-068 list helpers + activate/deactivate ----------

    sealed record ListQuery(string? Q, string Status, string Sort, bool DirDesc, int Page);

    /// <summary>Escape \ % _ for ILIKE … ESCAPE '\' (SA L-7 / PO F-16).</summary>
    static string? EscapeIlike(string? q)
    {
        if (q is null) return null;
        return q.Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("%", "\\%", StringComparison.Ordinal)
            .Replace("_", "\\_", StringComparison.Ordinal);
    }


    static ListQuery ParseListQuery(HttpContext ctx, string[] allowedSort)
    {
        // SA L-7 / PO F-16: bound q length; escape ILIKE wildcards at call sites via EscapeIlike.
        var qRaw = (ctx.Request.Query["q"].ToString() ?? "").Trim();
        if (qRaw.Length > 100) throw Err(400, "invalid_q");
        string? q = qRaw.Length == 0 ? null : qRaw;
        var statusRaw = (ctx.Request.Query["status"].ToString() ?? "").Trim().ToLowerInvariant();
        var status = statusRaw switch
        {
            "" or "active" => "active",
            "inactive" => "inactive",
            _ => throw Err(400, "invalid_status"),
        };
        var sortRaw = (ctx.Request.Query["sort"].ToString() ?? "").Trim().ToLowerInvariant();
        var sort = string.IsNullOrEmpty(sortRaw) ? "name"
            : allowedSort.Contains(sortRaw, StringComparer.Ordinal) ? sortRaw : throw Err(400, "invalid_sort");
        var dirRaw = (ctx.Request.Query["dir"].ToString() ?? "").Trim().ToLowerInvariant();
        var dirDesc = dirRaw switch
        {
            "" or "asc" => false,
            "desc" => true,
            _ => throw Err(400, "invalid_dir"),
        };
        var pageRaw = (ctx.Request.Query["page"].ToString() ?? "").Trim();
        var page = 1;
        if (pageRaw.Length > 0)
        {
            if (!int.TryParse(pageRaw, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out page)
                || page < 1 || page > 100000)
                throw Err(400, "invalid_page");
        }
        return new ListQuery(q, status, sort, dirDesc, page);
    }

    static JsonObject ListPage(JsonArray items, long total, int page) => new()
    {
        ["items"] = items,
        ["total"] = total,
        ["page"] = page,
        ["page_size"] = 10,
    };

    static async Task<string?> PartnerNameAsync(NpgsqlConnection c, NpgsqlTransaction tx, Guid partnerId)
    {
        await using var cmd = new NpgsqlCommand("SELECT name FROM auth.partner WHERE partner_id = $1", c, tx);
        cmd.Parameters.Add(new() { Value = partnerId });
        return await cmd.ExecuteScalarAsync() as string;
    }

    static async Task<string?> ClientNameAsync(NpgsqlConnection c, NpgsqlTransaction tx, Guid clientId)
    {
        await using var cmd = new NpgsqlCommand("SELECT name FROM auth.client WHERE client_id = $1", c, tx);
        cmd.Parameters.Add(new() { Value = clientId });
        return await cmd.ExecuteScalarAsync() as string;
    }

    static async Task<long> CountScopedPartnersAsync(NpgsqlConnection c, NpgsqlTransaction tx, Caller who, ListQuery q)
    {
        await using var cmd = new NpgsqlCommand(
            """
            SELECT count(*)::bigint FROM auth.partner
             WHERE status = $1
               AND ($2::text IS NULL OR name ILIKE '%' || $2 || '%' ESCAPE E'\\')
               AND ($3::uuid[] IS NULL OR partner_id = ANY($3))
            """, c, tx);
        cmd.Parameters.Add(new() { Value = q.Status });
        cmd.Parameters.Add(new() { Value = (object?)EscapeIlike(q.Q) ?? DBNull.Value });
        cmd.Parameters.Add(new() { Value = who.IsPartnerAdmin ? who.Grant.AssignedPartners.ToArray() : (object)DBNull.Value });
        var v = await cmd.ExecuteScalarAsync();
        return v is long l ? l : 0;
    }

    static async Task<long> CountScopedClientsAsync(
        NpgsqlConnection c, NpgsqlTransaction tx, Caller who, ListQuery q, Guid? onlyPartner)
    {
        await using var cmd = new NpgsqlCommand(
            """
            SELECT count(*)::bigint
              FROM auth.client c
             WHERE c.status = $1
               AND ($2::text IS NULL OR c.name ILIKE '%' || $2 || '%' ESCAPE E'\\')
               AND ($3::uuid IS NULL OR c.partner_id = $3)
               AND ($4::uuid[] IS NULL OR c.partner_id = ANY($4))
               AND ($5::uuid[] IS NULL OR c.client_id = ANY($5))
            """, c, tx);
        cmd.Parameters.Add(new() { Value = q.Status });
        cmd.Parameters.Add(new() { Value = (object?)EscapeIlike(q.Q) ?? DBNull.Value });
        cmd.Parameters.Add(new() { Value = (object?)onlyPartner ?? DBNull.Value });
        cmd.Parameters.Add(new() { Value = who.IsPartnerAdmin ? who.Grant.AssignedPartners.ToArray() : (object)DBNull.Value });
        cmd.Parameters.Add(new() { Value = who.IsClientAdmin ? who.Grant.AssignedClients.ToArray() : (object)DBNull.Value });
        var v = await cmd.ExecuteScalarAsync();
        return v is long l ? l : 0;
    }

    static async Task<long> CountScopedLocationsAsync(NpgsqlConnection c, NpgsqlTransaction tx, Caller who, ListQuery q)
    {
        await using var cmd = new NpgsqlCommand(
            """
            SELECT count(*)::bigint
              FROM auth.location l
             WHERE l.status = $1
               AND ($2::text IS NULL OR l.name ILIKE '%' || $2 || '%' ESCAPE E'\\')
               AND ($3::uuid[] IS NULL OR l.partner_id = ANY($3))
               AND ($4::uuid[] IS NULL OR l.client_id = ANY($4))
               AND ($5::uuid[] IS NULL OR l.location_id = ANY($5))
            """, c, tx);
        cmd.Parameters.Add(new() { Value = q.Status });
        cmd.Parameters.Add(new() { Value = (object?)EscapeIlike(q.Q) ?? DBNull.Value });
        cmd.Parameters.Add(new() { Value = who.IsPartnerAdmin ? who.Grant.AssignedPartners.ToArray() : (object)DBNull.Value });
        cmd.Parameters.Add(new() { Value = who.IsClientAdmin ? who.Grant.AssignedClients.ToArray() : (object)DBNull.Value });
        cmd.Parameters.Add(new() { Value = who.IsLocationAdmin ? who.Grant.AssignedLocations.ToArray() : (object)DBNull.Value });
        var v = await cmd.ExecuteScalarAsync();
        return v is long l ? l : 0;
    }

    static void MapOrgStatusEx(PostgresException ex)
    {
        if (ex.MessageText is "partner_inactive" or "client_inactive")
            throw Err(409, "ancestor_inactive", b => b["ancestor"] = ex.MessageText.Replace("_inactive", "", StringComparison.Ordinal));
        if (ex.MessageText is "org_inactive_readonly")
            throw Err(409, "org_inactive");
        if (ex.MessageText is "partner_not_found" or "client_not_found" or "location_not_found")
            throw Err(404, "not_found");
        if (ex.MessageText is "forbidden" && ex.SqlState == PostgresErrorCodes.InsufficientPrivilege)
            throw Err(403, "forbidden");
        if (ex.SqlState == PostgresErrorCodes.InsufficientPrivilege)
            throw Err(403, "forbidden");
        throw ex;
    }

    public Task<IResult> DeactivatePartnerAsync(HttpContext ctx, string id) => Run(ctx, async (Caller who, NpgsqlConnection c, NpgsqlTransaction tx) =>
    {
        if (!who.IsSuper) throw Err(403, "forbidden");
        // DEC-494 / DEC-489: partners Delete + locations Delete (SA bypasses).
        await EnsureLevelAndLocationsDelete(who, ScreenLevels.Partners);
        if (ParseId(id) is not { } partnerId || partnerId == Guid.Empty) throw Err(404, "not_found");
        await using var cmd = new NpgsqlCommand(
            "SELECT clients_cascaded, locations_cascaded FROM auth.deactivate_partner($1)", c, tx);
        cmd.Parameters.Add(new() { Value = partnerId });
        try
        {
            await using var r = await cmd.ExecuteReaderAsync();
            if (!await r.ReadAsync()) throw Err(404, "not_found");
            var clients = r.GetInt32(0);
            var locations = r.GetInt32(1);
            await r.DisposeAsync();
            await tx.CommitAsync();
            return Json(200, new JsonObject { ["clients_cascaded"] = clients, ["locations_cascaded"] = locations });
        }
        catch (PostgresException ex) { MapOrgStatusEx(ex); throw; }
    });

    public Task<IResult> ActivatePartnerAsync(HttpContext ctx, string id) => Run(ctx, async (Caller who, NpgsqlConnection c, NpgsqlTransaction tx) =>
    {
        if (!who.IsSuper) throw Err(403, "forbidden");
        // DEC-353 / DEC-489: Activate = Delete level; DEC-494 also needs Locations Delete.
        await EnsureLevelAndLocationsDelete(who, ScreenLevels.Partners);
        if (ParseId(id) is not { } partnerId || partnerId == Guid.Empty) throw Err(404, "not_found");
        await using var cmd = new NpgsqlCommand("SELECT auth.activate_partner($1)", c, tx);
        cmd.Parameters.Add(new() { Value = partnerId });
        try
        {
            await cmd.ExecuteNonQueryAsync();
            await tx.CommitAsync();
            return Json(200, new JsonObject { ["ok"] = true });
        }
        catch (PostgresException ex) { MapOrgStatusEx(ex); throw; }
    });

    public Task<IResult> DeactivateClientAsync(HttpContext ctx, string id) => Run(ctx, async (Caller who, NpgsqlConnection c, NpgsqlTransaction tx) =>
    {
        if (!who.IsAdmin) throw Err(403, "forbidden");
        // DEC-494: clients Delete + locations Delete.
        await EnsureLevelAndLocationsDelete(who, ScreenLevels.Clients);
        if (ParseId(id) is not { } clientId || clientId == Guid.Empty) throw Err(404, "not_found");
        var existing = await LoadClientAsync(c, tx, clientId) ?? throw Err(404, "not_found");
        if (who.IsPartnerAdmin && !who.Grant.AssignedPartners.Contains(existing.PartnerId))
            throw Err(404, "not_found");
        await using var cmd = new NpgsqlCommand(
            "SELECT locations_cascaded FROM auth.deactivate_client($1)", c, tx);
        cmd.Parameters.Add(new() { Value = clientId });
        try
        {
            await using var r = await cmd.ExecuteReaderAsync();
            if (!await r.ReadAsync()) throw Err(404, "not_found");
            var locations = r.GetInt32(0);
            await r.DisposeAsync();
            await tx.CommitAsync();
            return Json(200, new JsonObject { ["locations_cascaded"] = locations });
        }
        catch (PostgresException ex) { MapOrgStatusEx(ex); throw; }
    });

    public Task<IResult> ActivateClientAsync(HttpContext ctx, string id) => Run(ctx, async (Caller who, NpgsqlConnection c, NpgsqlTransaction tx) =>
    {
        if (!who.IsAdmin) throw Err(403, "forbidden");
        // DEC-353 / DEC-494: Activate = Delete; also Locations Delete.
        await EnsureLevelAndLocationsDelete(who, ScreenLevels.Clients);
        if (ParseId(id) is not { } clientId || clientId == Guid.Empty) throw Err(404, "not_found");
        var existing = await LoadClientAsync(c, tx, clientId) ?? throw Err(404, "not_found");
        if (who.IsPartnerAdmin && !who.Grant.AssignedPartners.Contains(existing.PartnerId))
            throw Err(404, "not_found");
        await using var cmd = new NpgsqlCommand("SELECT auth.activate_client($1)", c, tx);
        cmd.Parameters.Add(new() { Value = clientId });
        try
        {
            await cmd.ExecuteNonQueryAsync();
            await tx.CommitAsync();
            return Json(200, new JsonObject { ["ok"] = true });
        }
        catch (PostgresException ex) { MapOrgStatusEx(ex); throw; }
    });

    public Task<IResult> DeactivateLocationAsync(HttpContext ctx, string id) => Run(ctx, async (Caller who, NpgsqlConnection c, NpgsqlTransaction tx) =>
    {
        // REQ-068: location status SA/PA only (not CA), own scope for PA.
        // DEC-489: locations Delete. DEC-455: CA cannot deactivate (blocked by !IsAdmin).
        if (!who.IsAdmin) throw Err(403, "forbidden");
        await EnsureLevel(who, ScreenLevels.Locations, ScreenLevels.Delete);
        if (ParseId(id) is not { } loc || loc == Guid.Empty) throw Err(404, "not_found");
        var existing = await LoadOrgLocationAsync(c, tx, loc) ?? throw Err(404, "not_found");
        if (who.IsPartnerAdmin && !who.Grant.AssignedPartners.Contains(existing.PartnerId))
            throw Err(404, "not_found");
        await using var cmd = new NpgsqlCommand("SELECT auth.deactivate_location($1)", c, tx);
        cmd.Parameters.Add(new() { Value = loc });
        try
        {
            await cmd.ExecuteNonQueryAsync();
            await tx.CommitAsync();
            return Json(200, new JsonObject { ["ok"] = true });
        }
        catch (PostgresException ex) { MapOrgStatusEx(ex); throw; }
    });

    public Task<IResult> ActivateLocationAsync(HttpContext ctx, string id) => Run(ctx, async (Caller who, NpgsqlConnection c, NpgsqlTransaction tx) =>
    {
        if (!who.IsAdmin) throw Err(403, "forbidden");
        // DEC-353 / DEC-489: Activate = Delete on locations.
        await EnsureLevel(who, ScreenLevels.Locations, ScreenLevels.Delete);
        if (ParseId(id) is not { } loc || loc == Guid.Empty) throw Err(404, "not_found");
        var existing = await LoadOrgLocationAsync(c, tx, loc) ?? throw Err(404, "not_found");
        if (who.IsPartnerAdmin && !who.Grant.AssignedPartners.Contains(existing.PartnerId))
            throw Err(404, "not_found");
        await using var cmd = new NpgsqlCommand("SELECT auth.activate_location($1)", c, tx);
        cmd.Parameters.Add(new() { Value = loc });
        try
        {
            await cmd.ExecuteNonQueryAsync();
            await tx.CommitAsync();
            return Json(200, new JsonObject { ["ok"] = true });
        }
        catch (PostgresException ex) { MapOrgStatusEx(ex); throw; }
    });

    public Task<IResult> DeactivatePartnerPreviewAsync(HttpContext ctx, string id) => Run(ctx, async (Caller who, NpgsqlConnection c, NpgsqlTransaction tx) =>
    {
        if (!who.IsSuper) throw Err(403, "forbidden");
        // DEC-505: partners Delete + locations Delete (match deactivate).
        await EnsureLevelAndLocationsDelete(who, ScreenLevels.Partners);
        if (ParseId(id) is not { } partnerId || partnerId == Guid.Empty) throw Err(404, "not_found");
        await using var cmd = new NpgsqlCommand(
            """
            SELECT p.name,
                   (SELECT count(*)::int FROM auth.client c WHERE c.partner_id = p.partner_id AND c.status = 'active'),
                   (SELECT count(*)::int FROM auth.location l WHERE l.partner_id = p.partner_id AND l.status = 'active')
              FROM auth.partner p WHERE p.partner_id = $1
            """, c, tx);
        cmd.Parameters.Add(new() { Value = partnerId });
        await using var r = await cmd.ExecuteReaderAsync();
        if (!await r.ReadAsync()) throw Err(404, "not_found");
        return Json(200, new JsonObject
        {
            ["name"] = r.GetString(0),
            ["active_clients"] = r.GetInt32(1),
            ["active_locations"] = r.GetInt32(2),
        });
    });

    public Task<IResult> DeactivateClientPreviewAsync(HttpContext ctx, string id) => Run(ctx, async (Caller who, NpgsqlConnection c, NpgsqlTransaction tx) =>
    {
        if (!who.IsAdmin) throw Err(403, "forbidden");
        // DEC-505: clients Delete + locations Delete (match deactivate).
        await EnsureLevelAndLocationsDelete(who, ScreenLevels.Clients);
        if (ParseId(id) is not { } clientId || clientId == Guid.Empty) throw Err(404, "not_found");
        var existing = await LoadClientAsync(c, tx, clientId) ?? throw Err(404, "not_found");
        if (who.IsPartnerAdmin && !who.Grant.AssignedPartners.Contains(existing.PartnerId))
            throw Err(404, "not_found");
        await using var cmd = new NpgsqlCommand(
            """
            SELECT c.name,
                   (SELECT count(*)::int FROM auth.location l WHERE l.client_id = c.client_id AND l.status = 'active')
              FROM auth.client c WHERE c.client_id = $1
            """, c, tx);
        cmd.Parameters.Add(new() { Value = clientId });
        await using var r = await cmd.ExecuteReaderAsync();
        if (!await r.ReadAsync()) throw Err(404, "not_found");
        return Json(200, new JsonObject
        {
            ["name"] = r.GetString(0),
            ["active_locations"] = r.GetInt32(1),
        });
    });

    public Task<IResult> DeactivateLocationPreviewAsync(HttpContext ctx, string id) => Run(ctx, async (Caller who, NpgsqlConnection c, NpgsqlTransaction tx) =>
    {
        if (!who.IsAdmin) throw Err(403, "forbidden");
        // DEC-505: locations Delete only.
        await EnsureLevel(who, ScreenLevels.Locations, ScreenLevels.Delete);
        if (ParseId(id) is not { } loc || loc == Guid.Empty) throw Err(404, "not_found");
        var existing = await LoadOrgLocationAsync(c, tx, loc) ?? throw Err(404, "not_found");
        if (who.IsPartnerAdmin && !who.Grant.AssignedPartners.Contains(existing.PartnerId))
            throw Err(404, "not_found");
        return Json(200, new JsonObject { ["name"] = existing.Name });
    });
}

