using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Server.Kestrel.Core.Features;
using Npgsql;

namespace Admin.Api;

public static class AdminApiHost
{
    /// <summary>
    /// Builds the API (fail closed): options validated, audit schema loaded (unknown keyword = throw), DB role guard (§8.3).
    /// <paramref name="directory"/> defaults to the assignment resolver; only the in-process checks pass another one
    /// (and <paramref name="extraLogger"/>, to read the error log line).
    /// </summary>
    public static async Task<WebApplication> BuildAsync(AdminApiOptions options, IAdminDirectory? directory = null, TimeProvider? clock = null,
        ILoggerProvider? extraLogger = null)
    {
        var opt = options.Validated();
        var schema = JsonSchemaLite.Load(await File.ReadAllTextAsync(opt.AuditSchemaPath));
        var built = new NpgsqlConnectionStringBuilder(opt.ConnectionString) { NoResetOnClose = false };
        var ds = NpgsqlDataSource.Create(built.ConnectionString);
        await GuardRoleAsync(ds);

        var b = WebApplication.CreateSlimBuilder(new WebApplicationOptions { Args = [] });
        // Request logs at Information would record paths per request; keep framework logs at Warning (no bodies, no headers).
        b.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.Warning);
        if (extraLogger is not null) b.Logging.AddProvider(extraLogger);
        // No global body-size limit here [TLD 2026-11-04 10:02, P3-10]: the 1 MiB one was dead (lifted per request by RequestEnvelope;
        // every read is bounded by the API).
        b.WebHost.UseKestrel(k => { k.AddServerHeader = false; });
        if (opt.Urls.Length > 0) b.WebHost.UseUrls(opt.Urls);
        b.Services.AddSingleton(opt);
        b.Services.AddSingleton(ds);
        b.Services.AddSingleton(new AuditOutbox(schema));
        b.Services.AddSingleton(new SessionIssuer(opt));
        b.Services.AddSingleton(directory ?? new DbAdminDirectory());
        b.Services.AddSingleton(clock ?? TimeProvider.System);
        b.Services.AddSingleton<LoginConfigApi>();
        // Marks replaced fees inactive at start and then hourly (owner request 2026-12-05). It never stops the API.
        b.Services.AddHostedService<FeeTidyJob>();
        var app = b.Build();
        app.Use(RequestEnvelope.InvokeAsync); // before routing: 405 and unrouted 404 get X-Request-ID too [TLD 2026-11-04 9:28, P3-4]
        var api = app.Services.GetRequiredService<LoginConfigApi>();
        app.MapGet("/api/orgs/locations/{location_id}/login-config", (HttpContext ctx, string location_id) => api.GetAsync(ctx, location_id));
        app.MapPut("/api/orgs/locations/{location_id}/login-config", (HttpContext ctx, string location_id) => api.PutAsync(ctx, location_id));
        app.MapGet("/api/orgs/locations/{location_id}/login-config/changes", (HttpContext ctx, string location_id) => api.ChangesAsync(ctx, location_id));
        app.MapGet("/api/orgs/locations/{location_id}/options", (HttpContext ctx, string location_id) => api.GetLocationOptionsAsync(ctx, location_id));
        app.MapPut("/api/orgs/locations/{location_id}/options", (HttpContext ctx, string location_id) => api.PutLocationOptionsAsync(ctx, location_id));
        app.MapGet("/api/orgs/locations/{location_id}/options/changes", (HttpContext ctx, string location_id) => api.LocationOptionsChangesAsync(ctx, location_id));
        // Sign-in rules: one location's, and the one for Super, Partner and Client Admins.
        app.MapGet("/api/orgs/locations/{location_id}/sign-in-rules", (HttpContext ctx, string location_id) => api.GetLocationSignInRuleAsync(ctx, location_id));
        app.MapPut("/api/orgs/locations/{location_id}/sign-in-rules", (HttpContext ctx, string location_id) => api.PutLocationSignInRuleAsync(ctx, location_id));
        app.MapGet("/api/orgs/locations/{location_id}/sign-in-rules/changes", (HttpContext ctx, string location_id) => api.LocationSignInRuleChangesAsync(ctx, location_id));
        app.MapGet("/api/sign-in-rules", (Func<HttpContext, Task<IResult>>)(ctx => api.GetAdminSignInRuleAsync(ctx)));
        app.MapPut("/api/sign-in-rules", (Func<HttpContext, Task<IResult>>)(ctx => api.PutAdminSignInRuleAsync(ctx)));
        app.MapGet("/api/sign-in-rules/changes", (Func<HttpContext, Task<IResult>>)(ctx => api.AdminSignInRuleChangesAsync(ctx)));
        app.MapPost("/api/users", (Func<HttpContext, Task<IResult>>)(ctx => api.CreateUserAsync(ctx)));
        // The Users screen: list, read, change, deactivate / activate / delete, and reset a password.
        app.MapGet("/api/users", (Func<HttpContext, Task<IResult>>)(ctx => api.ListUsersAsync(ctx)));
        app.MapGet("/api/users/{user_id}", (HttpContext ctx, string user_id) => api.GetUserAsync(ctx, user_id));
        app.MapPut("/api/users/{user_id}", (HttpContext ctx, string user_id) => api.PutUserAsync(ctx, user_id));
        app.MapPost("/api/users/{user_id}/deactivate", (HttpContext ctx, string user_id) => api.SetUserStatusAsync(ctx, user_id, "deactivate"));
        app.MapPost("/api/users/{user_id}/activate", (HttpContext ctx, string user_id) => api.SetUserStatusAsync(ctx, user_id, "activate"));
        app.MapPost("/api/users/{user_id}/delete", (HttpContext ctx, string user_id) => api.SetUserStatusAsync(ctx, user_id, "delete"));
        app.MapPost("/api/users/{user_id}/reset-password", (HttpContext ctx, string user_id) => api.ResetUserPasswordAsync(ctx, user_id));
        // Master tables (owner request 2026-12-01): the supported values for a location, and the four lists.
        app.MapGet("/api/orgs/locations/{location_id}/supported-types", (HttpContext ctx, string location_id) => api.GetLocationSupportedTypesAsync(ctx, location_id));
        app.MapPut("/api/orgs/locations/{location_id}/supported-types", (HttpContext ctx, string location_id) => api.PutLocationSupportedTypesAsync(ctx, location_id));
        app.MapGet("/api/master", (Func<HttpContext, Task<IResult>>)(ctx => api.MasterListsAsync(ctx)));
        app.MapGet("/api/master/{list}", (HttpContext ctx, string list) => api.GetMasterListAsync(ctx, list));
        app.MapPost("/api/master/{list}", (HttpContext ctx, string list) => api.PostMasterValueAsync(ctx, list));
        app.MapPut("/api/master/{list}/{value_id}", (HttpContext ctx, string list, string value_id) => api.PutMasterValueAsync(ctx, list, value_id));
        app.MapPost("/api/master/{list}/{value_id}/activate", (HttpContext ctx, string list, string value_id) => api.SetMasterValueActiveAsync(ctx, list, value_id, true));
        app.MapPost("/api/master/{list}/{value_id}/deactivate", (HttpContext ctx, string list, string value_id) => api.SetMasterValueActiveAsync(ctx, list, value_id, false));
        // Fee configuration (owner request 2026-12-02): a location's player tiers and fees. Delete is a soft delete, sent as a POST.
        app.MapGet("/api/orgs/locations/{location_id}/player-tiers", (HttpContext ctx, string location_id) => api.GetLocationPlayerTiersAsync(ctx, location_id));
        app.MapPost("/api/orgs/locations/{location_id}/player-tiers", (HttpContext ctx, string location_id) => api.SaveLocationPlayerTierAsync(ctx, location_id, null));
        app.MapPut("/api/orgs/locations/{location_id}/player-tiers/{tier_id}", (HttpContext ctx, string location_id, string tier_id) => api.SaveLocationPlayerTierAsync(ctx, location_id, tier_id));
        app.MapPost("/api/orgs/locations/{location_id}/player-tiers/{tier_id}/activate", (HttpContext ctx, string location_id, string tier_id) => api.SetLocationPlayerTierActiveAsync(ctx, location_id, tier_id, true));
        app.MapPost("/api/orgs/locations/{location_id}/player-tiers/{tier_id}/deactivate", (HttpContext ctx, string location_id, string tier_id) => api.SetLocationPlayerTierActiveAsync(ctx, location_id, tier_id, false));
        app.MapGet("/api/orgs/locations/{location_id}/fees", (HttpContext ctx, string location_id) => api.GetLocationFeesAsync(ctx, location_id));
        app.MapPost("/api/orgs/locations/{location_id}/fees", (HttpContext ctx, string location_id) => api.AddLocationFeeAsync(ctx, location_id));
        app.MapPost("/api/orgs/locations/{location_id}/fees/{fee_id}/activate", (HttpContext ctx, string location_id, string fee_id) => api.SetLocationFeeStateAsync(ctx, location_id, fee_id, "activate"));
        app.MapPost("/api/orgs/locations/{location_id}/fees/{fee_id}/deactivate", (HttpContext ctx, string location_id, string fee_id) => api.SetLocationFeeStateAsync(ctx, location_id, fee_id, "deactivate"));
        app.MapPost("/api/orgs/locations/{location_id}/fees/{fee_id}/delete", (HttpContext ctx, string location_id, string fee_id) => api.SetLocationFeeStateAsync(ctx, location_id, fee_id, "delete"));
        // Dynamic pricing (owner request 2026-12-06): a location's pricing rules. A rule is added, deactivated or deleted, never edited.
        app.MapGet("/api/orgs/locations/{location_id}/pricing-rules", (HttpContext ctx, string location_id) => api.GetLocationPricingRulesAsync(ctx, location_id));
        app.MapPost("/api/orgs/locations/{location_id}/pricing-rules", (HttpContext ctx, string location_id) => api.AddLocationPricingRuleAsync(ctx, location_id));
        app.MapPost("/api/orgs/locations/{location_id}/pricing-rules/test", (HttpContext ctx, string location_id) => api.TestLocationPriceAsync(ctx, location_id));
        app.MapPost("/api/orgs/locations/{location_id}/pricing-rules/{rule_id}/deactivate", (HttpContext ctx, string location_id, string rule_id) => api.SetLocationPricingRuleStateAsync(ctx, location_id, rule_id, "deactivate"));
        app.MapPost("/api/orgs/locations/{location_id}/pricing-rules/{rule_id}/delete", (HttpContext ctx, string location_id, string rule_id) => api.SetLocationPricingRuleStateAsync(ctx, location_id, rule_id, "delete"));
        // Terminals (owner request 2026-12-10): a location's terminals. Added, changed, deactivated and activated; never removed.
        app.MapGet("/api/orgs/locations/{location_id}/terminals", (HttpContext ctx, string location_id) => api.GetLocationTerminalsAsync(ctx, location_id));
        app.MapPost("/api/orgs/locations/{location_id}/terminals", (HttpContext ctx, string location_id) => api.SaveLocationTerminalAsync(ctx, location_id, null));
        app.MapPut("/api/orgs/locations/{location_id}/terminals/{terminal_id}", (HttpContext ctx, string location_id, string terminal_id) => api.SaveLocationTerminalAsync(ctx, location_id, terminal_id));
        app.MapPost("/api/orgs/locations/{location_id}/terminals/{terminal_id}/activate", (HttpContext ctx, string location_id, string terminal_id) => api.SetLocationTerminalActiveAsync(ctx, location_id, terminal_id, true));
        app.MapPost("/api/orgs/locations/{location_id}/terminals/{terminal_id}/deactivate", (HttpContext ctx, string location_id, string terminal_id) => api.SetLocationTerminalActiveAsync(ctx, location_id, terminal_id, false));
        app.MapPost("/api/orgs/locations", (Func<HttpContext, Task<IResult>>)(ctx => api.PostAsync(ctx)));
        app.MapGet("/api/orgs/locations/{location_id}", (HttpContext ctx, string location_id) => api.GetOrgLocationAsync(ctx, location_id));
        app.MapPut("/api/orgs/locations/{location_id}", (HttpContext ctx, string location_id) => api.PutOrgLocationAsync(ctx, location_id));
        app.MapGet("/api/orgs/login-config/limits", (Func<HttpContext, Task<IResult>>)(ctx => api.LimitsAsync(ctx))); // DEC-107 (TLD 16:32 Q2); ?partner_id= Slice A
        // Slice A (TLD 06:59 route, LD 12b1d9cd): per-partner reason-length bounds.
        app.MapGet("/api/orgs/partners/{partner_id}/login-config/reason-bounds", (HttpContext ctx, string partner_id) => api.GetReasonBoundsAsync(ctx, partner_id));
        app.MapPut("/api/orgs/partners/{partner_id}/login-config/reason-bounds", (HttpContext ctx, string partner_id) => api.PutReasonBoundsAsync(ctx, partner_id));
        app.MapGet("/api/orgs/locations", (Func<HttpContext, Task<IResult>>)(ctx => api.LocationsAsync(ctx)));
        app.MapGet("/api/screens/location-partners", (Func<HttpContext, Task<IResult>>)(ctx => api.PartnersAsync(ctx)));
        app.MapGet("/api/lookups/countries", (Func<HttpContext, Task<IResult>>)(ctx => api.LookupCountriesAsync(ctx)));
        app.MapGet("/api/lookups/regions", (Func<HttpContext, Task<IResult>>)(ctx => api.LookupRegionsAsync(ctx)));
        app.MapGet("/api/lookups/time-zones", (Func<HttpContext, Task<IResult>>)(ctx => api.LookupTimeZonesAsync(ctx)));
        app.MapGet("/api/lookups/postal-rule", (Func<HttpContext, Task<IResult>>)(ctx => api.LookupPostalRuleAsync(ctx)));
        app.MapGet("/api/orgs/partners", (Func<HttpContext, Task<IResult>>)(ctx => api.ListOrgPartnersAsync(ctx)));
        app.MapPost("/api/orgs/partners", (Func<HttpContext, Task<IResult>>)(ctx => api.PostOrgPartnerAsync(ctx)));
        app.MapGet("/api/orgs/partners/{partner_id}", (HttpContext ctx, string partner_id) => api.GetOrgPartnerAsync(ctx, partner_id));
        app.MapPut("/api/orgs/partners/{partner_id}", (HttpContext ctx, string partner_id) => api.PutOrgPartnerAsync(ctx, partner_id));
        app.MapPost("/api/orgs/partners/{partner_id}/deactivate", (HttpContext ctx, string partner_id) => api.DeactivatePartnerAsync(ctx, partner_id));
        app.MapPost("/api/orgs/partners/{partner_id}/activate", (HttpContext ctx, string partner_id) => api.ActivatePartnerAsync(ctx, partner_id));
        app.MapGet("/api/orgs/partners/{partner_id}/deactivate-preview", (HttpContext ctx, string partner_id) => api.DeactivatePartnerPreviewAsync(ctx, partner_id));
        app.MapGet("/api/orgs/clients", (Func<HttpContext, Task<IResult>>)(ctx => api.ListOrgClientsAsync(ctx)));
        app.MapGet("/api/orgs/clients/{client_id}", (HttpContext ctx, string client_id) => api.GetOrgClientAsync(ctx, client_id));
        app.MapPut("/api/orgs/clients/{client_id}", (HttpContext ctx, string client_id) => api.PutOrgClientAsync(ctx, client_id));
        app.MapPost("/api/orgs/clients/{client_id}/deactivate", (HttpContext ctx, string client_id) => api.DeactivateClientAsync(ctx, client_id));
        app.MapPost("/api/orgs/clients/{client_id}/activate", (HttpContext ctx, string client_id) => api.ActivateClientAsync(ctx, client_id));
        app.MapGet("/api/orgs/clients/{client_id}/deactivate-preview", (HttpContext ctx, string client_id) => api.DeactivateClientPreviewAsync(ctx, client_id));
        app.MapPost("/api/orgs/locations/{location_id}/deactivate", (HttpContext ctx, string location_id) => api.DeactivateLocationAsync(ctx, location_id));
        app.MapPost("/api/orgs/locations/{location_id}/activate", (HttpContext ctx, string location_id) => api.ActivateLocationAsync(ctx, location_id));
        app.MapGet("/api/orgs/locations/{location_id}/deactivate-preview", (HttpContext ctx, string location_id) => api.DeactivateLocationPreviewAsync(ctx, location_id));
        app.MapGet("/api/nav", (Func<HttpContext, Task<IResult>>)(ctx => api.NavAsync(ctx)));
        app.MapGet("/api/screens/catalog", (Func<HttpContext, Task<IResult>>)(ctx => api.CatalogScreenAsync(ctx)));
        app.MapGet("/api/screens/create-client", (Func<HttpContext, Task<IResult>>)(ctx => api.CreateClientAsync(ctx)));
        app.MapPost("/api/screens/create-client", (Func<HttpContext, Task<IResult>>)(ctx => api.CreateClientWriteAsync(ctx)));
        // DEC-390 / DEC-417: Super Admin roles grid (no assign/revoke — HOLD DEC-454).
        app.MapGet("/api/roles", (Func<HttpContext, Task<IResult>>)(ctx => api.ListRolesAsync(ctx)));
        app.MapPost("/api/roles", (Func<HttpContext, Task<IResult>>)(ctx => api.CreateRoleAsync(ctx)));
        app.MapGet("/api/roles/release-check", (Func<HttpContext, Task<IResult>>)(ctx => api.ReleaseCheckAsync(ctx)));
        app.MapGet("/api/roles/{role_id}/permissions", (HttpContext ctx, string role_id) => api.GetRolePermissionsAsync(ctx, role_id));
        app.MapPut("/api/roles/{role_id}/permissions", (HttpContext ctx, string role_id) => api.PutRolePermissionsAsync(ctx, role_id));
        app.MapPost("/api/roles/{role_id}/rename", (HttpContext ctx, string role_id) => api.RenameRoleAsync(ctx, role_id));
        app.MapPost("/api/roles/{role_id}/active", (HttpContext ctx, string role_id) => api.SetRoleActiveAsync(ctx, role_id));
        return app;
    }

    /// <summary>Refuse to start if the connection's role is a superuser, has BYPASSRLS, owns auth, is the issuer, or can open or revoke a session. Also refuse statement logging that would record the session token.</summary>
    public static async Task GuardRoleAsync(NpgsqlDataSource ds)
    {
        await using var c = await ds.OpenConnectionAsync();
        await using var cmd = new NpgsqlCommand(
            """
            SELECT r.rolsuper, r.rolbypassrls,
                   EXISTS (SELECT 1 FROM pg_class t JOIN pg_namespace n ON n.oid = t.relnamespace
                           WHERE n.nspname = 'auth' AND pg_has_role(current_user, t.relowner, 'MEMBER'))
                   OR EXISTS (SELECT 1 FROM pg_namespace n WHERE n.nspname = 'auth' AND pg_has_role(current_user, n.nspowner, 'MEMBER')),
                   r.rolname = current_database() || '_issuer',
                   has_function_privilege(current_user, 'auth.open_session(text,text,uuid,timestamptz,timestamptz)', 'EXECUTE')
                   OR has_function_privilege(current_user, 'auth.revoke_session(text)', 'EXECUTE')
                   OR has_function_privilege(current_user, 'auth.revoke_login(text,text)', 'EXECUTE'),
                   current_setting('log_statement'),
                   current_setting('log_min_duration_statement'),
                   current_setting('log_parameter_max_length'),
                   current_setting('log_parameter_max_length_on_error'),
                   current_setting('log_min_duration_sample'),
                   current_setting('log_statement_sample_rate')
            FROM pg_roles r WHERE r.rolname = current_user
            """, c);
        await using var r = await cmd.ExecuteReaderAsync();
        if (!await r.ReadAsync()) throw new InvalidOperationException("startup guard: role not found");
        if (r.GetBoolean(0)) throw new InvalidOperationException("startup guard: the API role is a superuser");
        if (r.GetBoolean(1)) throw new InvalidOperationException("startup guard: the API role has BYPASSRLS");
        if (r.GetBoolean(2)) throw new InvalidOperationException("startup guard: the API role owns auth objects");
        if (r.GetBoolean(3)) throw new InvalidOperationException("startup guard: the API role is the issuer role");
        if (r.GetBoolean(4)) throw new InvalidOperationException("startup guard: the API role can open or revoke a session");
        RefuseStatementLogging(r.GetString(5), r.GetString(6), r.GetString(7), r.GetString(8), r.GetString(9), r.GetString(10));
    }

    /// <summary>
    /// Refuses a server setting that could write the session token to the server log. The token is the parameter of
    /// auth.begin_request, so it is at risk wherever PostgreSQL logs a statement together with its parameters:
    ///   log_statement=all                                   every statement
    ///   log_min_duration_statement at any threshold         a statement slower than the threshold (0 = every one); a slow
    ///                                                       begin_request is enough, so no threshold is safe
    ///   log_min_duration_sample with a sample rate above 0  a sampled slow statement
    ///   log_parameter_max_length_on_error other than 0      a statement that fails, which a refused session does
    /// The duration settings are safe only with log_parameter_max_length=0, which logs no parameters. Values are the text
    /// current_setting returns: a duration is "-1" when off and otherwise carries a unit ("0", "250ms", "1s").
    /// </summary>
    public static void RefuseStatementLogging(string statement, string minDuration, string parameterLength,
        string parameterLengthOnError = "0", string minDurationSample = "-1", string sampleRate = "0")
    {
        static string T(string s) => (s ?? "").Trim();
        if (string.Equals(T(statement), "all", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("startup guard: log_statement=all records the session token");
        var parametersLogged = T(parameterLength) != "0";
        if (T(minDuration) != "-1" && parametersLogged)
            throw new InvalidOperationException(T(minDuration) == "0"
                ? "startup guard: log_min_duration_statement=0 with parameter logging records the session token"
                : "startup guard: log_min_duration_statement with parameter logging records the session token of a slow request; set log_parameter_max_length=0");
        var sampled = !(double.TryParse(T(sampleRate), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var rate) && rate <= 0);
        if (T(minDurationSample) != "-1" && sampled && parametersLogged)
            throw new InvalidOperationException("startup guard: log_min_duration_sample with parameter logging records the session token of a sampled request; set log_parameter_max_length=0");
        if (T(parameterLengthOnError) != "0")
            throw new InvalidOperationException("startup guard: log_parameter_max_length_on_error records the session token of a refused request; set it to 0");
    }
}

/// <summary>
/// Middleware around every request (before routing). (1) X-Request-ID: a server UUIDv7, set on every response incl. 405 and unrouted
/// 404; a client value is ignored [TLD 2026-11-04 9:04 OQ-P3-3, 9:20 name, 9:28 P3-4]. (2) A request body the handler did not read to
/// the end (oversize 413, or a 401/403/404/405 that never needed it) [TLD 2026-11-04 9:28, P3-2]: the response gets Connection: close,
/// is flushed, then at most 1 MiB / 2 s more is read and discarded, so the client receives the status and headers instead of a reset.
/// Every read is bounded here or in LoginConfigApi.ReadBodyAsync (64 KiB, BodyReadTimeout), so Kestrel's own body-size limit and
/// minimum body data rate are lifted per request: one deadline (408 request_timeout, P3-7) instead of Kestrel's own abort.
/// (3) [TLD 2026-11-04 9:53/10:02, P3-8] a drain that hits its 2 s bound logs ONE Warning line (request_id, bytes, no exception, no
/// stack trace), unless the request already logged its Warning (408). A request with Expect: 100-continue whose body was never read
/// is not drained at all: the client is waiting for us and has sent nothing, so no 100 Continue is ever produced. [TLD 2026-11-04 10:42]
/// The connection is closed right after that 413 is sent (Kestrel's body limit is lowered below the declared length, so its own
/// end-of-request drain rejects the body at once); a ctx.Abort() after CompleteAsync was measured to lose the 413 (reset) sometimes.
/// </summary>
public static class RequestEnvelope
{
    public const string Header = "X-Request-ID";
    public const int DrainMaxBytes = 1 << 20;
    static readonly TimeSpan DrainMaxTime = TimeSpan.FromSeconds(2);
    static readonly object IdKey = new(), ReadKey = new(), WarnedKey = new();

    public static string Id(HttpContext ctx) => (string)ctx.Items[IdKey]!;
    public static void MarkBodyRead(HttpContext ctx) => ctx.Items[ReadKey] = true;
    /// <summary>The request has logged its one Warning line (408); the drain stays silent.</summary>
    public static void MarkWarned(HttpContext ctx) => ctx.Items[WarnedKey] = true;

    public static async Task InvokeAsync(HttpContext ctx, RequestDelegate next)
    {
        var id = Guid.CreateVersion7().ToString("D");
        ctx.Items[IdKey] = id;
        if (ctx.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit) limit.MaxRequestBodySize = null;
        if (ctx.Features.Get<IHttpMinRequestBodyDataRateFeature>() is { } rate) rate.MinDataRate = null;
        var canHaveBody = ctx.Features.Get<IHttpRequestBodyDetectionFeature>()?.CanHaveBody ?? true;
        bool Unread() => canHaveBody && ctx.Items[ReadKey] is not true;
        ctx.Response.OnStarting(() =>
        {
            ctx.Response.Headers[Header] = id;
            if (Unread()) ctx.Response.Headers.Connection = "close";
            return Task.CompletedTask;
        });
        await next(ctx);
        if (!Unread()) return;
        await ctx.Response.CompleteAsync();
        // Expect: 100-continue and nothing read: the client waits for a 100 Continue and has sent no body bytes; nothing to drain [P3-8].
        // Close right after the 413 is sent [TLD 2026-11-04 10:42]: otherwise Kestrel keeps the connection about 5-6 s (its own body
        // drain wait). Not ctx.Abort(): it can cancel the transport output before the flushed 413 reaches the socket (measured: a reset
        // instead of the 413 on 4 or more of 42 Expect requests, POSTs only). The client has sent no body bytes, so Kestrel's close is a FIN, not a reset.
        if (ctx.Request.Headers.Expect.Any(e => string.Equals(e, "100-continue", StringComparison.OrdinalIgnoreCase)))
        {
            // Lower Kestrel's body-size limit below the declared length (the body was never started, so the feature is still writable):
            // Kestrel's own end-of-request drain then rejects the body at once and closes the connection after the 413 has been sent.
            if (ctx.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } cap) cap.MaxRequestBodySize = 0;
            return;
        }
        var (end, drained) = await ReadBoundedAsync(ctx, DrainMaxTime, DrainMaxBytes, null);
        if (end == BodyEnd.TimedOut && ctx.Items[WarnedKey] is not true)
            ctx.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("Admin.Api.RequestEnvelope")
                .LogWarning("admin-api body drain timed out after {Seconds} s, {Bytes} bytes discarded, request_id={RequestId}",
                    (int)DrainMaxTime.TotalSeconds, drained, id);
        // After a timed-out drain the client has had DrainMaxTime to read the response: close now rather than let Kestrel keep the
        // connection open. (Before P3-8 the cancelled read did this by accident, logging an Error with a stack trace.)
        if (end == BodyEnd.TimedOut) ctx.Abort();
    }

    public enum BodyEnd { Complete, OverLimit, TimedOut, Failed }

    /// <summary>
    /// Reads the request body through its PipeReader, at most <paramref name="max"/> bytes and <paramref name="deadline"/> of wall time
    /// [TLD 2026-11-04 9:53/10:02, P3-7/P3-8]. The deadline uses CancelPendingRead, not a cancellation token: a cancelled token leaves
    /// Kestrel's body reader "already in progress" and Kestrel then logs an Error with a stack trace at the end of the request.
    /// <paramref name="sink"/> receives each segment (null = discard). Never throws for a client fault (reset, bad framing): Failed.
    /// </summary>
    public static async Task<(BodyEnd End, long Bytes)> ReadBoundedAsync(HttpContext ctx, TimeSpan deadline, long max, Action<ReadOnlyMemory<byte>>? sink)
    {
        var reader = ctx.Request.BodyReader;
        long total = 0;
        using var timer = new CancellationTokenSource(deadline);
        using var reg = timer.Token.Register(() => reader.CancelPendingRead());
        try
        {
            while (true)
            {
                var r = await reader.ReadAsync();
                if (r.IsCanceled) { reader.AdvanceTo(r.Buffer.Start); return (BodyEnd.TimedOut, total); }
                var len = r.Buffer.Length;
                if (total + len > max) { reader.AdvanceTo(r.Buffer.End); return (BodyEnd.OverLimit, total + len); }
                if (sink is not null) foreach (var seg in r.Buffer) sink(seg);
                total += len;
                reader.AdvanceTo(r.Buffer.End);
                if (r.IsCompleted) return (BodyEnd.Complete, total);
            }
        }
        catch (Exception x) when (x is BadHttpRequestException or IOException or OperationCanceledException) { return (BodyEnd.Failed, total); }
    }
}
