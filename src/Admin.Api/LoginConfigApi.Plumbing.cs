using System.Text.Json;
using System.Text.Json.Nodes;
using Npgsql;

namespace Admin.Api;

// Request pipeline: authn and grant resolution (Run), level and audit gates, bounded body reading and JSON parsing.
// One part of the partial class LoginConfigApi; the class declaration and shared constants are in LoginConfigApi.cs.
public sealed partial class LoginConfigApi
{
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

    static IResult Json(int status, JsonNode body) => Results.Text(body.ToJsonString(), "application/json; charset=utf-8", null, status);

    /// <summary>
    /// Server-generated UUIDv7 per request, on every response (incl. 401 and 500); a client value is ignored, never echoed
    /// [TLD 2026-11-04 9:04, OQ-P3-3]. Name as v1 errors.md L67 [TLD 2026-11-04 9:20]. Set by <see cref="RequestEnvelope"/>
    /// middleware, so 405 and unrouted 404 carry it too [TLD 2026-11-04 9:28, P3-4]. The same value is the audit event's
    /// correlation_id and is in the 500 error log line.
    /// </summary>
    public const string RequestIdHeader = RequestEnvelope.Header;

    // A request holds one pooled connection for its whole transaction and, while still holding it, opens a second short one: the denial
    // audit row (WriteLevelDeniedAsync, WriteDeniedAsync, which must commit even though the request rolls back), LocationPartnerAsync
    // and ThrowNameTakenAsync. Never more than two at once. If every pooled connection is held by a request waiting for its second,
    // none can finish: each waits out the acquire timeout and fails with a 500, and the denial it was about to record is never written.
    // Admitting at most half the pool's size makes that impossible (N requests x 2 connections <= pool size); the rest wait here.
    readonly SemaphoreSlim requestGate = new(RequestSlots(db));
    static readonly TimeSpan RequestGateWait = TimeSpan.FromSeconds(10);

    /// <summary>Requests allowed to hold database connections at once: half the pool, so each can take its second connection.</summary>
    static int RequestSlots(NpgsqlDataSource ds) => Math.Max(1, new NpgsqlConnectionStringBuilder(ds.ConnectionString).MaxPoolSize / 2);

    async Task<IResult> Run(HttpContext ctx, Func<Caller, NpgsqlConnection, NpgsqlTransaction, Task<IResult>> f)
    {
        var requestId = RequestEnvelope.Id(ctx);
        ctx.Response.Headers.CacheControl = "no-store";
        NpgsqlConnection? c = null;
        NpgsqlTransaction? tx = null;
        var gated = false;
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
            if (!await requestGate.WaitAsync(RequestGateWait, ctx.RequestAborted))
            {
                log.LogWarning("admin-api busy: no request slot within {Seconds} s: 503, request_id={RequestId}", (int)RequestGateWait.TotalSeconds, requestId);
                ctx.Response.Headers.RetryAfter = "5";
                return Results.StatusCode(503);
            }
            gated = true;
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
        catch (Exception x) when (CallerGone(x, ctx))
        {
            // The caller reset or dropped the connection mid-request, or sent a body Kestrel refused. That is the caller's doing, not
            // the database's: no Error line and no pool clear (one dropped client must not cost every other request its connection).
            // The transaction is rolled back when it is disposed below; SafeRollback is skipped because its own failure path clears the pool.
            log.LogDebug("admin-api caller went away: {Type} request_id={RequestId}", x.GetType().Name, requestId);
            return Results.StatusCode(x is BadHttpRequestException bad ? bad.StatusCode : 499);
        }
        catch (Exception x)
        {
            // Idle connections are dropped only when this one is probably unusable (I/O or protocol failure, a PostgreSQL connection or
            // shutdown error). Any other unexpected exception is a bug in this process, not a reason to reconnect everyone.
            if (c is not null && ConnectionMaybeBroken(x)) { try { NpgsqlConnection.ClearPool(c); } catch { } }
            log.LogError("admin-api request failed: {Type} {SqlState} request_id={RequestId}", x.GetType().Name, (x as PostgresException)?.SqlState, requestId);
            return Results.StatusCode(500);
        }
        finally
        {
            if (tx is not null) await tx.DisposeAsync();
            if (c is not null) await c.DisposeAsync();
            if (gated) requestGate.Release();   // only after the connection is back in the pool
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

    /// <summary>The caller went away or sent something Kestrel refused: a rejected or unreadable body, or a cancelled request that surfaced as a cancellation or I/O error.</summary>
    static bool CallerGone(Exception x, HttpContext ctx) =>
        x is BadHttpRequestException
        || (ctx.RequestAborted.IsCancellationRequested
            && (x is OperationCanceledException || x.InnerException is OperationCanceledException || x is IOException || x.InnerException is IOException));

    /// <summary>True when the database connection itself may be unusable: an I/O, socket or protocol failure, or a PostgreSQL connection (class 08) or operator-shutdown (57P) error.</summary>
    static bool ConnectionMaybeBroken(Exception x) => x switch
    {
        PostgresException pe => pe.SqlState is { } s && (s.StartsWith("08", StringComparison.Ordinal) || s.StartsWith("57P", StringComparison.Ordinal)),
        NpgsqlException or IOException or System.Net.Sockets.SocketException or TimeoutException => true,
        _ => false,
    };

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

    static Fail Validation(List<FieldError> errs) => Err(422, "validation_failed", b =>
        b["fields"] = new JsonArray(errs.Select(e => (JsonNode)new JsonObject { ["field"] = e.Field, ["code"] = e.Code }).ToArray()));
}
