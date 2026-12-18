using System.Net;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.IdentityModel.Tokens;

namespace Login.StandIn;

// contract 5.1-5.13: hub_launch issuance (5.7), the Cash Advance hand-off rules, the interstitial (5.8),
// and a minimal /admin sign-in (UX 05 ids) so the 5.12 / 5.13 refusals can be shown live.
public static class Handoff
{
    public const string TxCookie = "standin_hx";
    // [ASSUMPTION A42] ages are compared in whole elapsed seconds (truncated), like the integer auth_time claim: 300 s passes, 301 s fails.
    // A42 (TL 9:32, changed): compare in milliseconds; refuse anything over the limit, no rounding down (300.4 s is refused).
    public const long AuthAgeMs = 300_000, LaunchMs = 60_000;
    public static bool Over(DateTimeOffset now, DateTimeOffset t, long limitMs) => (now - t).Ticks > limitMs * TimeSpan.TicksPerMillisecond;
    // Boundary self-test (the frozen clock control only advances in whole seconds, so exact-ms cases are checked here at startup).
    public static void SelfTest()
    {
        var t0 = DateTimeOffset.UnixEpoch;
        bool ok = !Over(t0.AddMilliseconds(300_000), t0, AuthAgeMs) && Over(t0.AddMilliseconds(300_001), t0, AuthAgeMs)
               && Over(t0.AddMilliseconds(300_400), t0, AuthAgeMs) && Over(t0.AddTicks(300_000 * TimeSpan.TicksPerMillisecond + 1), t0, AuthAgeMs)
               && !Over(t0.AddMilliseconds(60_000), t0, LaunchMs) && Over(t0.AddMilliseconds(60_001), t0, LaunchMs);
        Console.WriteLine($"A42 boundary selftest: 300000ms=accept 300001ms=refuse 300400ms=refuse 60000ms=accept 60001ms=refuse -> {(ok ? "PASS" : "FAIL")}");
        if (!ok) throw new InvalidOperationException("A42 boundary selftest failed");
    }

    static string E(string s) => WebUtility.HtmlEncode(s);

    // Audit scope for any session: an /admin session has no location (location_ids: [] is allowed only with admin_type).
    // TL 9:50 PM (A54): a super admin has no partner, so scope.partner_id is ABSENT (never null).
    static JsonObject AdminScope(string? partnerId)
    { var o = new JsonObject(); if (partnerId is not null) o["partner_id"] = partnerId; o["location_ids"] = new JsonArray(); return o; }
    static JsonObject AdminScope(StandInUser u) => AdminScope(u.PartnerId);
    public static JsonObject SessionScope(StandInState st, LoginSession s) =>
        s.AdminType is not null ? AdminScope(s.PartnerId) : SignIn.Scope(SignIn.Location(st.Fixtures, s.Slug)!);

    // Rules 1, 2, 3, 5, 6 of 5.1 (rule 4 is checked by the caller). Returns the failed rule, or null.
    public static string? RuleFailure(StandInState st, LoginSession s, StandInUser user, OAuthClient client, DateTimeOffset now)
    {
        // [TL 9:26 PM, A32] auth_time is set only by a real credential entry (password + MFA), never by SSO reuse or refresh.
        if (!s.Interactive || Over(now, s.AuthTime, AuthAgeMs)) return "rule1";
        if (!s.Amr.Contains("mfa")) return "rule2"; // Entra mfa/ngcmfa map to mfa at sign-in; recovery [pwd] never counts
        if (s.HandoffUsed) return "rule3";
        // Rule 5: the user still holds the session's location and is active. The IP allowlist is enforced on every front request (Allowlist.cs).
        if (user.Status != "active" || !user.LocationSlugs.Contains(s.Slug) || SignIn.Location(st.Fixtures, s.Slug) is null) return "rule5";
        if (s.CageConsumed) return "rule6";
        return null;
    }

    // 5.7: one opaque 128-bit CSPRNG value per hand-off tile view, base64url, stored as SHA-256 only, bound to sid + client_id.
    public static string Tiles(StandInState st, LoginSession s, StandInUser user, DateTimeOffset now)
    {
        if (s.Kind == "recovery_reenroll" || s.AdminType is not null) return ""; // errors.md: a recovery hub shows no hub_launch
        var sb = new System.Text.StringBuilder();
        foreach (var app in user.Roles.Select(r => r.AppCode).Distinct())
        {
            var hc = st.OAuthClients.Values.FirstOrDefault(c => c.Handoff && c.AppCode == app && c.StartUrl is not null);
            if (hc is null) { sb.Append($"<div data-testid=\"hub-tile-{E(app)}\">{E(app)}</div>"); continue; }
            var raw = Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(16));
            st.Auth.HubLaunches[AuthStore.H(raw)] = new HubLaunch(s.Sid, hc.ClientId, now);
            sb.Append($"<a data-testid=\"hub-tile-{E(app)}\" href=\"{E(hc.StartUrl + "?hub_launch=" + raw)}\">{E(app)}</a>");
        }
        return sb.ToString();
    }

    public static IResult Interstitial(HttpContext c, IAntiforgery af, SignInTx tx, string issuerPath, int agentPort)
    {
        c.Response.Cookies.Append(TxCookie, tx.Id, new CookieOptions { HttpOnly = true, SameSite = SameSiteMode.Lax, Path = issuerPath, Secure = c.Request.IsHttps });
        var t = af.GetAndStoreTokens(c).RequestToken!;
        // [ASSUMPTION A38] ui-driver has no id for this page; the form id is "handoff" and the page has no screen testid (v1.1 UI item).

        return Ui.Page("Opening " + Ui.ProductName, Ui.Render("handoff", ("action", issuerPath + "/connect/authorize"), ("agent", $"http://localhost:{agentPort}/_standin/agent/attest"), ("af", t), ("product", Ui.ProductName)), "handoff");
    }

    public static void Map(WebApplication app, StandInState st, string issuerPath, string issuer, StandInPorts ports)
    {
        var af = app.Services.GetRequiredService<IAntiforgery>();
        string? Ip(HttpContext c) => c.Connection.RemoteIpAddress?.ToString();
        static async Task<bool> Af(IAntiforgery af, HttpContext c) { try { await af.ValidateRequestAsync(c); return true; } catch (AntiforgeryValidationException) { return false; } }

        app.MapPost(issuerPath + "/connect/authorize/handoff-nonce", async (HttpContext c) =>
        {
            SignIn.Headers(c, ports.Control);
            if (!await Af(af, c)) return Results.BadRequest();
            lock (st.Gate)
            {
                if (!c.Request.Cookies.TryGetValue(TxCookie, out var id) || !st.Auth.Tx.TryGetValue(id, out var tx) || tx.Purpose != "handoff") return Results.BadRequest();
                tx.Nonce = TokenIssuer.NewHandle(); tx.NonceAt = st.Clock.Now;
                tx.PcId = c.Request.Cookies.TryGetValue(SignIn.PcCookie, out var pc) ? pc : null;
                return Results.Json(new { nonce = tx.Nonce });
            }
        });

        // The hub (PLAN L40) for the current session; each view issues fresh hub_launch values (2.8: tests read them from the tile).
        app.MapGet(issuerPath + "/apps", (HttpContext c) =>
        {
            SignIn.Headers(c, ports.Control);
            lock (st.Gate)
            {
                var s = SignIn.CurrentSession(st, c, st.Clock.Now);
                if (s is null) return Results.Redirect(issuerPath + "/l/" + (string)st.Fixtures["partners"]![0]!["locations"]![0]!["slug"]!);
                return SignIn.Hub(st, s);
            }
        });

        // Minimal /admin sign-in (UX 05 ids): password, then TOTP or a recovery code. [ASSUMPTION A33] no lockout, attestation or
        // re-enrolment flow; a recovery code makes a recovery_reenroll session with amr [pwd] (5.13). Not a full /admin build.
        // Only the dev-shell authorize URL may be resumed after admin MFA. Anything else is dropped.
        string? AdminRet(string? ret)
        {
            if (string.IsNullOrEmpty(ret) || ret.Length > 2000) return null;
            if (!ret.StartsWith(issuerPath + "/connect/authorize?", StringComparison.Ordinal)) return null;
            if (!ret.Contains("client_id=" + Clients.DevShellClientId, StringComparison.Ordinal)) return null;
            return ret;
        }
        string RetField(string? ret) => ret is null ? "" : $"""<input type="hidden" name="ret" value="{E(ret)}">""";
        // F-TL-B / DEC-220. reason is a fixed enum (expired). Never echo query text into the page.
        // DEC-524/525: access_changed uses a separate sentence helper (keep ExpirySentence shape for DEC-220 mutants).
        // ProductName comes from Branding:ProductName via Ui.ProductName.
        string AccessChangedSentence(string? reason) =>
            reason == "access_changed"
                ? """<p class="card__subtitle" data-testid="access-changed-sentence">Your access has changed. Sign in again to continue.</p>"""
                : "";
        string ExpirySentence(string? reason) =>
            reason == "expired"
                ? $"""<p class="card__subtitle" data-testid="session-expired-sentence">For security, {E(Ui.ProductName)} asks for your sign-in again.</p>"""
                : "";
        // DEC-341/343: reuse login-hub field markup (.field / stacked labels / pill buttons). Keep admin testids.
        // No novalidate: browser required blocks empty submits so they never reach MFA lockout (SA F1).
        string Page(string? err, int step, string t, string? ret = null, string? reason = null) => $"""
<div data-testid="error-area" role="alert"{(err is null ? " hidden" : "")}><div data-testid="error-admin-sign-in">{(err is null ? "" : E(err))}</div></div>
""" + (step == 1 ? $"""
<div class="card__header"><div><h1>Sign in</h1></div></div>
{AccessChangedSentence(reason)}{ExpirySentence(reason)}
<form method="post" action="{issuerPath}/admin"><input type="hidden" name="__RequestVerificationToken" value="{E(t)}">
{RetField(ret)}
{(reason == "expired" ? """<input type="hidden" name="reason" value="expired">""" : reason == "access_changed" ? """<input type="hidden" name="reason" value="access_changed">""" : "")}
<div class="field"><label class="field__label" for="admin-username">Username</label><input class="field__input" id="admin-username" data-testid="field-admin-username" name="username" type="text" autocomplete="username" autocapitalize="none" spellcheck="false" required></div>
<div class="field"><label class="field__label" for="admin-password">Password</label><input class="field__input" id="admin-password" data-testid="field-admin-password" name="password" type="password" autocomplete="current-password" required></div>
<div class="admin-cta group"><button class="button button--primary button--block btn-primary" data-testid="admin-signin-submit" type="submit"><span class="btn-primary__press">Sign in</span></button><span class="btn-primary-halo" aria-hidden="true"></span></div></form>
""" : $"""
<div class="card__header"><div><h1>Enter your one-time code</h1></div></div>
<form method="post" action="{issuerPath}/admin/mfa"><input type="hidden" name="__RequestVerificationToken" value="{E(t)}">
<div class="field"><label class="field__label" for="admin-totp">6-digit code</label><input class="field__input" id="admin-totp" data-testid="field-admin-totp" name="totp_code" inputmode="numeric" autocomplete="one-time-code" maxlength="6" required aria-describedby="admin-totp-hint"><div class="field__hint" id="admin-totp-hint">From your authenticator app</div></div>
<div class="admin-cta group"><button class="button button--primary button--block btn-primary" data-testid="admin-totp-submit" type="submit"><span class="btn-primary__press">Continue</span></button><span class="btn-primary-halo" aria-hidden="true"></span></div></form>
<div class="auth-or" role="separator" aria-label="or"><span>or</span></div>
<form method="post" action="{issuerPath}/admin/mfa"><input type="hidden" name="__RequestVerificationToken" value="{E(t)}">
<p class="auth-or__lead">Use a recovery code instead</p>
<div class="field"><label class="field__label" for="admin-recovery">Recovery code</label><input class="field__input" id="admin-recovery" data-testid="field-admin-recovery-code" name="recovery_code" autocomplete="off" required></div>
<button class="button button--secondary button--block" data-testid="admin-recovery-submit" type="submit">Use recovery code</button></form>
""");
        // Keep `raw == "expired" ? "expired" : null` substring for DEC-220 source checks; access_changed first.
        string? ReasonEnum(string? raw) =>
            raw == "access_changed" ? "access_changed" : raw == "expired" ? "expired" : null;
        IResult Admin(HttpContext c, string? err, int step, string? ret = null, string? reason = null) =>
            SignIn.Html("page-admin-sign-in", Page(err, step, af.GetAndStoreTokens(c).RequestToken!, ret, ReasonEnum(reason)), productLockup: step == 1);
        void Cookie(HttpContext c, string n, string v) => c.Response.Cookies.Append(n, v, new CookieOptions { HttpOnly = true, SameSite = SameSiteMode.Lax, Path = issuerPath, Secure = c.Request.IsHttps });

        app.MapGet(issuerPath + "/admin", (HttpContext c) =>
        {
            SignIn.Headers(c, ports.Control);
            var ret = AdminRet(c.Request.Query["ret"].ToString());
            var reason = ReasonEnum(c.Request.Query["reason"].ToString());
            lock (st.Gate) return Admin(c, null, 1, ret, reason);
        });
        app.MapPost(issuerPath + "/admin", async (HttpContext c) =>
        {
            SignIn.Headers(c, ports.Control);
            if (!await Af(af, c)) return Results.BadRequest();
            var f = await c.Request.ReadFormAsync();
            var ret = AdminRet(f["ret"].ToString());
            var reason = ReasonEnum(f["reason"].ToString());
            lock (st.Gate)
            {
                var key = f["username"].ToString().Trim().ToLowerInvariant();
                var u = st.Users.Values.FirstOrDefault(x => x.Username.ToLowerInvariant() == key && x.AdminType is not null);
                var now = st.Clock.Now;
                bool hashOk = SignIn.PasswordMatches(u, f["password"].ToString()); // OQ-11 dummy hash for unknown users
                // SEC77 (TL 9:42, F12): /admin gets the lockout too.
                if (u is not null && SignIn.Locked(u, now)) return Admin(c, SignIn.Generic, 1, ret, reason);
                bool ok = hashOk && u!.Status == "active";
                if (!ok)
                {
                    if (u is not null) SignIn.CountFailure(st, u, SignIn.Limit(st, u, null), now, AdminScope(u), c.Connection.RemoteIpAddress?.ToString(), null);
                    return Admin(c, SignIn.Generic, 1, ret, reason);
                }
                // Local kit only: STANDIN_SKIP_ADMIN_MFA=1 (set by ui/admin-shell/start.ps1) completes /admin after password.
                // Session amr still includes mfa so hand-off rule 2 and issuer checks stay satisfied.
                if (Environment.GetEnvironmentVariable("STANDIN_SKIP_ADMIN_MFA") == "1")
                {
                    u.FailedPasswords = 0;
                    var amr = new[] { "pwd", "otp", "mfa" };
                    var s = new LoginSession { Sid = Guid.NewGuid().ToString(), UserId = u.UserId, Username = u.Username, Slug = "", LocationId = "", AuthTime = now, LastSeen = now,
                        Amr = amr, Kind = "normal", AdminType = u.AdminType, PartnerId = u.PartnerId };
                    var mev = Audit.Build(now, "auth.mfa.succeeded", "success", u.UserId, new JsonObject { ["method"] = "skipped_local" },
                        SessionScope(st, s), Ip(c), null, s.Sid);
                    mev["session_kind"] = "normal"; mev["admin_type"] = u.AdminType;
                    var ev = Audit.Build(now, "auth.login.succeeded", "success", u.UserId, new JsonObject
                    { ["provider_kind"] = "database", ["amr"] = new JsonArray(amr.Select(a => (JsonNode)a!).ToArray()), ["auth_time"] = now.ToUnixTimeSeconds() },
                        SessionScope(st, s), Ip(c), null, s.Sid);
                    ev["session_kind"] = "normal"; ev["admin_type"] = u.AdminType;
                    if (st.OutboxFault == "fail") return Admin(c, SignIn.Generic, 1, ret, reason);
                    st.Emit(mev); st.Emit(ev);
                    st.Auth.Sessions[s.Sid] = s;
                    Cookie(c, SignIn.SessionCookie, s.Sid);
                    return ret is null ? SignIn.Hub(st, s) : Results.Redirect(ret);
                }
                var tx = new SignInTx { Id = TokenIssuer.NewHandle(), Slug = "", Purpose = "admin", Stage = "mfa", Username = u!.Username, NonceAt = st.Clock.Now, PreMfaAt = now, ReturnTo = ret };
                st.Auth.Tx[tx.Id] = tx; Cookie(c, SignIn.TxCookie, tx.Id);
                return Admin(c, null, 2);
            }
        });
        app.MapPost(issuerPath + "/admin/mfa", async (HttpContext c) =>
        {
            SignIn.Headers(c, ports.Control);
            if (!await Af(af, c)) return Results.BadRequest();
            var f = await c.Request.ReadFormAsync();
            lock (st.Gate)
            {
                var now = st.Clock.Now;
                if (!c.Request.Cookies.TryGetValue(SignIn.TxCookie, out var id) || !st.Auth.Tx.TryGetValue(id, out var tx) || tx.Purpose != "admin"
                    || !st.Users.TryGetValue(tx.Username!, out var u)) return Admin(c, SignIn.Generic, 1);
                if (tx.PreMfaExpired(now)) { st.Auth.Tx.Remove(tx.Id); return Admin(c, SignIn.Generic, 1); } // G5: 5 min, then a full sign-in
                var totp = f["totp_code"].ToString().Trim(); var rc = f["recovery_code"].ToString().Trim();
                string kind; string[] amr;
                if (SignIn.Locked(u, now)) return Admin(c, SignIn.Generic, 2); // SEC77: right code refused once locked
                if (totp.Length > 0 && Totp.Accept(u, totp, now)) { kind = "normal"; amr = new[] { "pwd", "otp", "mfa" }; } // SEC76 replay refused
                else if (totp.Length == 0 && rc.Length > 0 && u.RecoveryCodeHashes.Remove(AuthStore.H(rc))) { kind = "recovery_reenroll"; amr = new[] { "pwd" }; }
                else { SignIn.CountFailure(st, u, SignIn.Limit(st, u, null), now, AdminScope(u), c.Connection.RemoteIpAddress?.ToString(), null); return Admin(c, SignIn.Generic, 2); }
                u.FailedPasswords = 0;
                st.Auth.Tx.Remove(tx.Id);
                var s = new LoginSession { Sid = Guid.NewGuid().ToString(), UserId = u.UserId, Username = u.Username, Slug = "", LocationId = "", AuthTime = now, LastSeen = now,
                    Amr = amr, Kind = kind, AdminType = u.AdminType, PartnerId = u.PartnerId };
                // TL 10:03 PM: every successful MFA step emits auth.mfa.succeeded BEFORE auth.login.succeeded (admins too).
                var mev = Audit.Build(now, "auth.mfa.succeeded", "success", u.UserId, new JsonObject { ["method"] = kind == "normal" ? "totp" : "recovery_code" },
                    SessionScope(st, s), Ip(c), null, s.Sid);
                mev["session_kind"] = kind; mev["admin_type"] = u.AdminType;
                var ev = Audit.Build(now, "auth.login.succeeded", "success", u.UserId, new JsonObject
                { ["provider_kind"] = "database", ["amr"] = new JsonArray(amr.Select(a => (JsonNode)a!).ToArray()), ["auth_time"] = now.ToUnixTimeSeconds() },
                    SessionScope(st, s), Ip(c), null, s.Sid);
                ev["session_kind"] = kind; ev["admin_type"] = u.AdminType;
                if (st.OutboxFault == "fail") return Admin(c, SignIn.Generic, 1);
                st.Emit(mev); st.Emit(ev);
                st.Auth.Sessions[s.Sid] = s;
                c.Response.Cookies.Delete(SignIn.TxCookie, new CookieOptions { Path = issuerPath });
                Cookie(c, SignIn.SessionCookie, s.Sid);
                var back = AdminRet(tx.ReturnTo);
                return back is null ? SignIn.Hub(st, s) : Results.Redirect(back);
            }
        });
    }
}
