using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.IdentityModel.Tokens;
using Npgsql;

namespace Login.Service;

/// <summary>
/// The sign-in itself: the application sends the browser to authorize, the person gives a user
/// name, then a password, then an authenticator code, and the browser goes back to the application
/// with a one-use code that the application's server exchanges for a token.
///
/// A first sign-in with a temporary password has two more steps: choose a password, and set up an
/// authenticator. Stage 1 signs in Super Admins only.
/// </summary>
public static partial class Flow
{
    public const string TxCookie = "ff_login_tx", SessionCookie = "ff_login_session";
    // One message for a wrong name, a wrong password, a locked sign-in and an account that may not
    // sign in, so the page never says which names exist.
    public const string Generic = "Sign-in didn't work. Check your user name and password and try again.";
    public const string BadCode = "That code didn't work. Wait for the app to show a new code and try again.";

    [GeneratedRegex("^[a-z0-9][a-z0-9._@-]{2,63}$")] private static partial Regex NameShape();
    [GeneratedRegex("^[A-Za-z0-9_-]{43}$")] private static partial Regex ChallengeShape();
    [GeneratedRegex("^[A-Za-z0-9._~-]{43,128}$")] private static partial Regex VerifierShape();

    /// <summary>The form a user name is looked up in, or null when it cannot be anyone's name.</summary>
    public static string? NormalizeName(string entered)
    {
        string name;
        try { name = entered.Trim().Normalize(NormalizationForm.FormKC).ToLowerInvariant(); }
        catch (ArgumentException) { return null; }
        return NameShape().IsMatch(name) ? name : null;
    }

    public static void Map(WebApplication app, LoginOptions opt, LoginStore store, LoginDb db, Pages pages,
        SecretBox box, TokenMaker tokens, SigningKey key, TimeProvider clock, IHttpClientFactory http, EntraClient entra)
    {
        var af = app.Services.GetRequiredService<IAntiforgery>();
        var log = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Login.Service");
        string P = opt.IssuerPath;
        string appHome = new Uri(opt.RedirectUri).GetLeftPart(UriPartial.Authority) + "/";
        // Password hashing is deliberately slow. This bounds how many run at once.
        var hashGate = new SemaphoreSlim(Math.Clamp(Environment.ProcessorCount, 2, 8));

        DateTimeOffset Now() => clock.GetUtcNow();
        string? Ip(HttpContext c) => c.Connection.RemoteIpAddress?.ToString();
        string? Ua(HttpContext c) => c.Request.Headers.UserAgent.ToString() is { Length: > 0 } u ? u : null;
        CookieOptions Cookie() => new() { HttpOnly = true, SameSite = SameSiteMode.Lax, Path = P.Length > 0 ? P : "/", Secure = opt.SecureCookies, IsEssential = true };
        void SetCookie(HttpContext c, string name, string value) => c.Response.Cookies.Append(name, value, Cookie());
        void DropCookie(HttpContext c, string name) => c.Response.Cookies.Delete(name, Cookie());
        async Task<bool> Af(HttpContext c) { try { await af.ValidateRequestAsync(c); return true; } catch (AntiforgeryValidationException) { return false; } }

        // With the gate held.
        SignInTx? Tx(HttpContext c, DateTimeOffset now) =>
            c.Request.Cookies.TryGetValue(TxCookie, out var id) && store.Tx.TryGetValue(id, out var tx) && now - tx.Created <= SignInTx.Lifetime ? tx : null;
        LoginSession? Session(HttpContext c, DateTimeOffset now) =>
            c.Request.Cookies.TryGetValue(SessionCookie, out var sid) && store.Sessions.TryGetValue(sid, out var s) && s.Live(now) ? s : null;
        void Reissue(HttpContext c, SignInTx tx)
        {
            // A new id after each proof, so an id seen before the password is worth nothing after it.
            store.Tx.Remove(tx.Id);
            tx.Id = LoginStore.NewHandle();
            store.Tx[tx.Id] = tx;
            SetCookie(c, TxCookie, tx.Id);
        }
        void Advance(SignInTx tx)
        {
            if (tx.UsesAuthenticator && !tx.NeedsAuthenticator && !tx.CodeDone) tx.Stage = "code";
            else if (tx.NeedsPassword) tx.Stage = "new-password";
            else if (tx.UsesAuthenticator && tx.NeedsAuthenticator) { tx.PendingSecret ??= RandomNumberGenerator.GetBytes(Totp.SecretBytes); tx.Stage = "authenticator"; }
            else tx.Stage = "done";
        }
        void Restart(SignInTx tx)
        {
            tx.Stage = "username"; tx.UserId = Guid.Empty; tx.Username = ""; tx.AdminType = ""; tx.PartnerId = null; tx.UsesAuthenticator = true;
            tx.CodeDone = false; tx.NeedsPassword = false; tx.NeedsAuthenticator = false; tx.PendingSecret = null;
            tx.Provider = "database"; tx.EntraState = null; tx.EntraNonce = null; tx.EntraVerifier = null;
        }
        // The Microsoft button, shown on the first page when an app registration is configured.
        string MicrosoftChoice() => opt.EntraEnabled
            ? $"<p class=\"login-or\"><span>or</span></p><a class=\"button button--secondary button--block btn-secondary\" data-testid=\"signin-microsoft\" href=\"{P}/signin/microsoft\">Sign in with Microsoft</a>"
            : "";

        // The page for where this sign-in has got to. With the gate held.
        IResult Show(HttpContext c, SignInTx tx, string? error, IEnumerable<string>? items = null)
        {
            var token = af.GetAndStoreTokens(c).RequestToken!;
            var err = pages.Error(error, items);
            switch (tx.Stage)
            {
                case "password":
                    return pages.Page("Enter your password", pages.Render("password", ("base", P), ("af", token), ("error", err), ("username", tx.EnteredName)));
                case "code":
                    return pages.Page("Enter your code", pages.Render("code", ("base", P), ("af", token), ("error", err), ("product", pages.Product)));
                case "new-password":
                    return pages.Page("Choose a new password", pages.Render("new-password", ("base", P), ("af", token), ("error", err), ("username", tx.Username),
                        ("min", Passwords.MinLength.ToString()),
                        ("why", tx.PasswordWhy == "expired" ? "Your password has expired. Choose a new one to continue." : "Your password is temporary. Choose your own to continue.")));
                case "authenticator":
                    var secret = tx.PendingSecret!;
                    var qr = QrCode.Encode(Totp.Uri(opt.ProductName, tx.Username, secret)).ToSvg(220, "QR code to scan with your authenticator app");
                    return pages.Page("Set up your authenticator", pages.Render("authenticator", ("base", P), ("af", token), ("error", err), ("qr", qr),
                        ("account", tx.Username), ("key", Totp.Grouped(Totp.Base32(secret)))));
                default:
                    var notice = tx.Reason switch
                    {
                        "expired" => "You were signed out because your session ended. Sign in again.",
                        "access_changed" => "Your access changed. Sign in again.",
                        _ => null,
                    };
                    return pages.Page("Sign in", pages.Render("username", ("base", P), ("af", token), ("error", err), ("notice", pages.Notice(notice)), ("username", tx.EnteredName), ("microsoft", MicrosoftChoice())));
            }
        }
        IResult Unavailable() => pages.Page("Sign-in is not available", pages.Render("message", ("testid", "screen-unavailable"),
            ("heading", "Sign-in is not available right now"), ("body", "Try again in a few minutes."),
            ("action", $"<p class=\"login-help\"><a href=\"{System.Net.WebUtility.HtmlEncode(opt.StartUri)}\">Start again</a></p>")), 503);

        // ---- Listeners and headers ---------------------------------------------------------------
        app.Use(async (c, next) =>
        {
            c.Response.OnStarting(() =>
            {
                var h = c.Response.Headers;
                if (!h.ContainsKey("Content-Security-Policy")) h.ContentSecurityPolicy = Pages.BareCsp;
                h.XFrameOptions = "DENY";
                h.XContentTypeOptions = "nosniff";
                h["Referrer-Policy"] = "no-referrer";
                return Task.CompletedTask;
            });
            // The token endpoint answers only on the back port, and the back port answers nothing
            // else but the published documents. The port a request arrived on decides, not its Host header.
            var path = c.Request.Path.Value ?? "";
            bool back = c.Connection.LocalPort == opt.BackPort;
            bool token = path == P + "/connect/token";
            bool published = path == P + "/.well-known/openid-configuration" || path == P + "/.well-known/jwks";
            if (back ? !(token || published) : token) { c.Response.StatusCode = 404; return; }
            await next(c);
        });

        // ---- Published documents -----------------------------------------------------------------
        var discovery = JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, object>
        {
            ["issuer"] = opt.Issuer,
            ["authorization_endpoint"] = opt.Issuer + "/connect/authorize",
            ["token_endpoint"] = opt.Issuer + "/connect/token",
            ["end_session_endpoint"] = opt.Issuer + "/connect/endsession",
            ["jwks_uri"] = opt.Issuer + "/.well-known/jwks",
            ["response_types_supported"] = new[] { "code" },
            ["grant_types_supported"] = new[] { "authorization_code" },
            ["code_challenge_methods_supported"] = new[] { "S256" },
            ["token_endpoint_auth_methods_supported"] = new[] { "client_secret_basic" },
            ["id_token_signing_alg_values_supported"] = new[] { "RS256" },
            ["subject_types_supported"] = new[] { "public" },
            ["authorization_response_iss_parameter_supported"] = true,
        });
        var jwks = key.Jwks();
        app.MapGet(P + "/.well-known/openid-configuration", (HttpContext c) => { c.Response.Headers.CacheControl = "public, max-age=3600"; return Results.Bytes(discovery, "application/json"); });
        app.MapGet(P + "/.well-known/jwks", (HttpContext c) => { c.Response.Headers.CacheControl = "public, max-age=300"; return Results.Bytes(jwks, "application/json"); });

        // ---- Authorize ---------------------------------------------------------------------------
        app.MapGet(P + "/connect/authorize", (HttpContext c) =>
        {
            c.Response.Headers.CacheControl = "no-store";
            var q = c.Request.Query;
            string? One(string k) => q.TryGetValue(k, out var v) && v.Count == 1 ? v.ToString() : null;
            // An unknown application or return address is never redirected to.
            if (One("client_id") != opt.ClientId || One("redirect_uri") != opt.RedirectUri)
                return pages.Page("This sign-in link is not valid", pages.Render("message", ("testid", "screen-bad-link"),
                    ("heading", "This sign-in link is not valid"), ("body", "Go back to the application and start again."), ("action", "")), 400);
            var state = One("state") is { Length: <= 512 } st ? st : null;
            string Return(string pairs) => opt.RedirectUri + (opt.RedirectUri.Contains('?') ? "&" : "?") + pairs
                + (state is null ? "" : "&state=" + Uri.EscapeDataString(state)) + "&iss=" + Uri.EscapeDataString(opt.Issuer);
            if (q.ContainsKey("state") && state is null) return Results.Redirect(Return("error=invalid_request"));
            if (One("response_type") != "code") return Results.Redirect(Return("error=unsupported_response_type"));
            var challenge = One("code_challenge");
            if (One("code_challenge_method") != "S256" || challenge is null || !ChallengeShape().IsMatch(challenge)) return Results.Redirect(Return("error=invalid_request"));
            var scopes = (One("scope") ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (scopes.Length != 2 || !scopes.Contains("openid") || !scopes.Contains(LoginOptions.ApiScope)) return Results.Redirect(Return("error=invalid_scope"));
            var nonce = One("nonce");
            if (nonce is { Length: > 256 }) return Results.Redirect(Return("error=invalid_request"));
            var now = Now();
            lock (store.Gate)
            {
                store.Prune(now);
                if (Session(c, now) is { } s)
                {
                    s.LastSeen = now;
                    var code = LoginStore.NewHandle();
                    store.Codes[LoginStore.Hash(code)] = new CodeGrant { Challenge = challenge, Nonce = nonce, Scope = string.Join(' ', scopes), Sid = s.Sid, IssuedAt = now };
                    return Results.Redirect(Return("code=" + Uri.EscapeDataString(code)));
                }
                var tx = new SignInTx
                {
                    Id = LoginStore.NewHandle(), Created = now, AuthorizeQuery = c.Request.QueryString.Value ?? "",
                    Reason = One("ff_reason") is "expired" or "access_changed" ? One("ff_reason")! : "",
                };
                store.Tx[tx.Id] = tx;
                SetCookie(c, TxCookie, tx.Id);
                return Results.Redirect(P + "/signin");
            }
        });

        // ---- The sign-in pages -------------------------------------------------------------------
        app.MapGet(P + "/signin", (HttpContext c) =>
        {
            var now = Now();
            lock (store.Gate)
            {
                var tx = Tx(c, now);
                // Opened with nothing to sign in to: the application starts a sign-in properly.
                if (tx is null) return Results.Redirect(opt.StartUri);
                if (c.Request.Query["restart"] == "1" && tx.Stage is "username" or "password") Restart(tx);
                return Show(c, tx, null);
            }
        });

        app.MapPost(P + "/signin", async (HttpContext c) =>
        {
            if (!await Af(c)) return Results.Redirect(P + "/signin");
            var form = await c.Request.ReadFormAsync();
            var now = Now();
            lock (store.Gate)
            {
                var tx = Tx(c, now);
                if (tx is null) return Results.Redirect(opt.StartUri);
                if (tx.Stage is not ("username" or "password")) return Show(c, tx, null);
                var name = form["username"].ToString().Trim();
                tx.EnteredName = name.Length > 128 ? name[..128] : name;
                if (name.Length == 0) { tx.Stage = "username"; return Show(c, tx, "Enter your user name."); }
                // Every name goes on to the password step, whether or not anyone has it.
                tx.Stage = "password";
                return Show(c, tx, null);
            }
        });

        app.MapPost(P + "/signin/password", async (HttpContext c) =>
        {
            if (!await Af(c)) return Results.Redirect(P + "/signin");
            var form = await c.Request.ReadFormAsync();
            var password = form["password"].ToString();
            var now = Now();
            var ct = c.RequestAborted;
            string entered, txId;
            lock (store.Gate)
            {
                var tx = Tx(c, now);
                if (tx is null) return Results.Redirect(opt.StartUri);
                if (tx.Stage != "password") return Show(c, tx, null);
                entered = tx.EnteredName; txId = tx.Id;
            }
            LoginUser? user;
            bool matches;
            try
            {
                var name = NormalizeName(entered);
                user = name is null ? null : await db.FindAsync(name, ct);
                await hashGate.WaitAsync(ct);
                try
                {
                    // A name nobody has still costs one hash, so it takes as long as a real one.
                    if (user is null) { Passwords.VerifyDummy(password); matches = false; }
                    else matches = Passwords.Verify(password, user.Salt, user.Hash, user.Iterations);
                }
                finally { hashGate.Release(); }
            }
            catch (NpgsqlException) { return Unavailable(); }

            string reason = "";
            string? shown = null;
            try
            {
                if (user is null) reason = "bad_credentials";
                else if (user.Locked) reason = "locked"; // refused whatever the password
                else if (!matches)
                {
                    reason = "bad_credentials";
                    if (await db.FailedAsync(user.UserId, opt.LockoutThreshold, opt.LockoutMinutes, ct))
                        await db.EventAsync("auth.account.locked", true, user.UserId, new { minutes = opt.LockoutMinutes, cause = "wrong_password" }, Ip(c), Ua(c), ct);
                }
                else if (!user.Active || !user.MaySignIn) reason = "not_allowed";
                else if (user.TempExpired) { reason = "temporary_password_expired"; shown = "This temporary password has expired. Ask for a new one."; }
            }
            catch (NpgsqlException) { return Unavailable(); }

            if (reason.Length > 0)
            {
                await db.EventAsync("auth.login.failed", false, user?.UserId, new { reason, provider_kind = "database" }, Ip(c), Ua(c), ct);
                lock (store.Gate)
                {
                    if (!store.Tx.TryGetValue(txId, out var tx)) return Results.Redirect(opt.StartUri);
                    return Show(c, tx, shown ?? Generic + $" After {opt.LockoutThreshold} wrong tries in a row, sign-in is paused for {opt.LockoutMinutes} minutes.");
                }
            }
            lock (store.Gate)
            {
                if (!store.Tx.TryGetValue(txId, out var tx) || tx.Stage != "password") return Results.Redirect(P + "/signin");
                tx.UserId = user!.UserId; tx.Username = user.Username; tx.AdminType = user.AdminType!; tx.PartnerId = user.PartnerId; tx.PasswordAt = now;
                tx.UsesAuthenticator = user.AuthenticatorRequired;
                tx.NeedsPassword = user.MustChange || user.PasswordExpired;
                tx.PasswordWhy = user.MustChange ? "temporary" : "expired";
                tx.NeedsAuthenticator = user.TotpSecret is null;
                tx.CodeDone = false;
                Reissue(c, tx);
                Advance(tx);
                // Only a location user whose locations ask for no authenticator is done at this point.
                if (tx.Stage != "done") return Show(c, tx, null);
                txId = tx.Id;
            }
            return await Finish(c, txId, ct);
        });

        app.MapPost(P + "/signin/code", async (HttpContext c) =>
        {
            if (!await Af(c)) return Results.Redirect(P + "/signin");
            var form = await c.Request.ReadFormAsync();
            var code = form["totp_code"].ToString();
            var now = Now();
            var ct = c.RequestAborted;
            string txId, username; Guid userId;
            lock (store.Gate)
            {
                var tx = Tx(c, now);
                if (tx is null) return Results.Redirect(opt.StartUri);
                if (tx.Stage != "code") return Show(c, tx, null);
                if (now - tx.PasswordAt > SignInTx.CodeWindow)
                {
                    Restart(tx);
                    Reissue(c, tx);
                    return Show(c, tx, "That took too long. Sign in again.");
                }
                txId = tx.Id; username = tx.Username; userId = tx.UserId;
            }
            bool ok = false;
            try
            {
                var user = await db.FindAsync(username, ct);
                bool usable = user is { Locked: false, Active: true, MaySignIn: true, TotpSecret: not null } && user.UserId == userId;
                if (usable)
                {
                    var secret = box.Open(user!.TotpSecret!, user.UserId);
                    if (secret is null) log.LogError("An authenticator secret could not be opened. LOGIN_DATA_KEY is not the key it was stored with.");
                    else if (Totp.Match(secret, code, now) is { } step) ok = await db.CodeUsedAsync(user.UserId, step, ct); // false: that code was already used
                }
                if (!ok)
                {
                    if (user is { Locked: false } && await db.FailedAsync(user.UserId, opt.LockoutThreshold, opt.LockoutMinutes, ct))
                        await db.EventAsync("auth.account.locked", true, user.UserId, new { minutes = opt.LockoutMinutes, cause = "wrong_code" }, Ip(c), Ua(c), ct);
                    await db.EventAsync("auth.mfa.failed", false, userId, new { method = "totp" }, Ip(c), Ua(c), ct);
                    await db.EventAsync("auth.login.failed", false, userId, new { reason = user is { Locked: true } ? "locked" : "mfa_failed", provider_kind = "database" }, Ip(c), Ua(c), ct);
                }
                else await db.EventAsync("auth.mfa.succeeded", true, userId, new { method = "totp" }, Ip(c), Ua(c), ct);
            }
            catch (NpgsqlException) { return Unavailable(); }

            lock (store.Gate)
            {
                if (!store.Tx.TryGetValue(txId, out var tx) || tx.Stage != "code") return Results.Redirect(P + "/signin");
                if (!ok) return Show(c, tx, BadCode);
                tx.CodeDone = true;
                Reissue(c, tx);
                Advance(tx);
                if (tx.Stage != "done") return Show(c, tx, null);
                txId = tx.Id;
            }
            return await Finish(c, txId, ct);
        });

        app.MapPost(P + "/signin/new-password", async (HttpContext c) =>
        {
            if (!await Af(c)) return Results.Redirect(P + "/signin");
            var form = await c.Request.ReadFormAsync();
            string chosen = form["new_password"].ToString(), again = form["confirm_password"].ToString();
            var now = Now();
            var ct = c.RequestAborted;
            string txId, username; Guid userId;
            lock (store.Gate)
            {
                var tx = Tx(c, now);
                if (tx is null) return Results.Redirect(opt.StartUri);
                if (tx.Stage != "new-password") return Show(c, tx, null);
                txId = tx.Id; username = tx.Username; userId = tx.UserId;
            }
            var broken = Passwords.Violations(chosen, username);
            if (chosen != again) broken.Add("mismatch");
            try
            {
                var user = await db.FindAsync(username, ct);
                if (user is null || user.UserId != userId || !user.Active || user.Locked)
                {
                    lock (store.Gate)
                    {
                        if (!store.Tx.TryGetValue(txId, out var gone)) return Results.Redirect(opt.StartUri);
                        Restart(gone); Reissue(c, gone);
                        return Show(c, gone, Generic);
                    }
                }
                if (broken.Count == 0)
                {
                    // Not the password just used, and not one of the last four chosen.
                    var earlier = await db.PasswordHistoryAsync(userId, ct);
                    await hashGate.WaitAsync(ct);
                    try
                    {
                        if (Passwords.Verify(chosen, user.Salt, user.Hash, user.Iterations)
                            || earlier.Any(p => Passwords.Verify(chosen, p.Salt, p.Hash, p.Iterations))) broken.Add("reused");
                    }
                    finally { hashGate.Release(); }
                }
                if (broken.Count == 0)
                {
                    var (salt, hash) = Passwords.Hash(Passwords.Normalize(chosen)!);
                    await db.SetPasswordAsync(userId, salt, hash, Passwords.Iterations, ct);
                    await db.EventAsync("auth.password.changed", true, userId, new { by = "user", at = "sign_in" }, Ip(c), Ua(c), ct);
                }
            }
            catch (NpgsqlException) { return Unavailable(); }

            lock (store.Gate)
            {
                if (!store.Tx.TryGetValue(txId, out var tx) || tx.Stage != "new-password") return Results.Redirect(P + "/signin");
                if (broken.Count > 0) return Show(c, tx, "That password can't be used.", broken.Select(Passwords.Explain));
                tx.NeedsPassword = false;
                Reissue(c, tx);
                Advance(tx);
                if (tx.Stage != "done") return Show(c, tx, null);
                txId = tx.Id;
            }
            return await Finish(c, txId, ct);
        });

        app.MapPost(P + "/signin/authenticator", async (HttpContext c) =>
        {
            if (!await Af(c)) return Results.Redirect(P + "/signin");
            var form = await c.Request.ReadFormAsync();
            var code = form["totp_code"].ToString();
            var now = Now();
            var ct = c.RequestAborted;
            string txId; Guid userId; byte[] secret; long step;
            lock (store.Gate)
            {
                var tx = Tx(c, now);
                if (tx is null) return Results.Redirect(opt.StartUri);
                if (tx.Stage != "authenticator" || tx.PendingSecret is null) return Show(c, tx, null);
                // The key is kept only once a code from the phone proves the app has it.
                if (Totp.Match(tx.PendingSecret, code, now) is not { } matched)
                    return Show(c, tx, "That code didn't match. Check that your phone sets its time automatically, then enter the newest code.");
                txId = tx.Id; userId = tx.UserId; secret = tx.PendingSecret; step = matched;
            }
            try
            {
                await db.SetAuthenticatorAsync(userId, box.Seal(secret, userId), step, ct);
                await db.EventAsync("auth.mfa.enrolled", true, userId, new { method = "totp" }, Ip(c), Ua(c), ct);
            }
            catch (PostgresException e) when (e.SqlState == "42501")
            {
                // An authenticator was set up for this user meanwhile. Start again and use that one.
                lock (store.Gate)
                {
                    if (!store.Tx.TryGetValue(txId, out var stale)) return Results.Redirect(opt.StartUri);
                    Restart(stale); Reissue(c, stale);
                    return Show(c, stale, Generic);
                }
            }
            catch (NpgsqlException) { return Unavailable(); }

            lock (store.Gate)
            {
                if (!store.Tx.TryGetValue(txId, out var tx) || tx.Stage != "authenticator") return Results.Redirect(P + "/signin");
                tx.NeedsAuthenticator = false; tx.PendingSecret = null; tx.CodeDone = true;
                Reissue(c, tx);
                Advance(tx);
                if (tx.Stage != "done") return Show(c, tx, null);
                txId = tx.Id;
            }
            return await Finish(c, txId, ct);
        });

        // ---- Sign in with Microsoft ---------------------------------------------------------------
        const string MicrosoftFailed = "Microsoft sign-in didn't finish. Try again.";
        const string MicrosoftNoAccess = "That Microsoft account can't sign in here. Ask the person who manages your location to add you.";

        app.MapGet(P + "/signin/microsoft", (HttpContext c) =>
        {
            c.Response.Headers.CacheControl = "no-store";
            if (!opt.EntraEnabled) return Results.Redirect(P + "/signin");
            var now = Now();
            lock (store.Gate)
            {
                var tx = Tx(c, now);
                if (tx is null) return Results.Redirect(opt.StartUri);
                if (tx.Stage is not ("username" or "password")) return Show(c, tx, null);
                Restart(tx);
                tx.EntraState = LoginStore.NewHandle();
                tx.EntraNonce = LoginStore.NewHandle();
                tx.EntraVerifier = Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(32));
                var challenge = Base64UrlEncoder.Encode(SHA256.HashData(Encoding.ASCII.GetBytes(tx.EntraVerifier)));
                return Results.Redirect(entra.AuthorizeUrl(tx.EntraState, tx.EntraNonce, challenge));
            }
        });

        app.MapGet(P + "/signin/microsoft/callback", async (HttpContext c) =>
        {
            c.Response.Headers.CacheControl = "no-store";
            if (!opt.EntraEnabled) return Results.Redirect(P + "/signin");
            var q = c.Request.Query;
            var now = Now();
            var ct = c.RequestAborted;
            string txId, nonce, verifier;
            lock (store.Gate)
            {
                var tx = Tx(c, now);
                if (tx is null) return Results.Redirect(opt.StartUri);
                var state = q["state"].ToString();
                // What comes back must answer what this browser's sign-in sent, once.
                bool ours = tx.Stage == "username" && tx.EntraState is not null && state.Length == tx.EntraState.Length
                    && CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(state), Encoding.ASCII.GetBytes(tx.EntraState));
                if (!ours) return Show(c, tx, null);
                nonce = tx.EntraNonce!; verifier = tx.EntraVerifier!; txId = tx.Id;
                tx.EntraState = null; tx.EntraNonce = null; tx.EntraVerifier = null;
                // The person cancelled at Microsoft, or Microsoft refused.
                if (q["code"].Count != 1 || q["code"].ToString() is not { Length: > 0 and <= 4096 }) return Show(c, tx, MicrosoftFailed);
            }
            EntraIdentity? who;
            try { who = await entra.RedeemAsync(q["code"].ToString(), verifier, nonce, ct); }
            catch (HttpRequestException) { return Unavailable(); }
            catch (TaskCanceledException) { return Unavailable(); }
            EntraUser? user = null;
            try { if (who is not null) user = await db.FindEntraAsync(who, ct); }
            catch (NpgsqlException) { return Unavailable(); }

            if (who is null || user is null || !user.MaySignIn)
            {
                var reason = who is null ? "provider_refused" : user is null ? "unknown_account" : "not_allowed";
                await db.EventAsync("auth.login.failed", false, user?.UserId, new { reason, provider_kind = "entra", tenant_id = who?.TenantId }, Ip(c), Ua(c), ct);
                lock (store.Gate)
                {
                    if (!store.Tx.TryGetValue(txId, out var tx)) return Results.Redirect(opt.StartUri);
                    return Show(c, tx, who is null ? MicrosoftFailed : MicrosoftNoAccess);
                }
            }
            lock (store.Gate)
            {
                if (!store.Tx.TryGetValue(txId, out var tx) || tx.Stage != "username") return Results.Redirect(P + "/signin");
                tx.UserId = user.UserId; tx.Username = user.Email; tx.AdminType = user.AdminType!; tx.PartnerId = user.PartnerId;
                tx.Provider = "entra"; tx.UsesAuthenticator = false;
                tx.NeedsPassword = false; tx.NeedsAuthenticator = false; tx.CodeDone = true;
                Reissue(c, tx);
                tx.Stage = "done";
                txId = tx.Id;
            }
            return await Finish(c, txId, ct);
        });

        // Every proof is in. The session starts and the browser goes back to the authorize request.
        async Task<IResult> Finish(HttpContext c, string txId, CancellationToken ct)
        {
            SignInTx? tx;
            lock (store.Gate) { store.Tx.TryGetValue(txId, out tx); }
            if (tx is null || tx.Stage != "done") return Results.Redirect(P + "/signin");
            var now = Now();
            var session = new LoginSession
            {
                Sid = LoginStore.NewHandle(), UserId = tx.UserId, Username = tx.Username, AdminType = tx.AdminType, PartnerId = tx.PartnerId,
                // With Microsoft, the proofs were Microsoft's; all this service knows is that it vouched.
                AuthTime = now, LastSeen = now, Amr = tx.Provider == "entra" ? ["fed"] : tx.UsesAuthenticator ? ["pwd", "otp", "mfa"] : ["pwd"],
            };
            bool recorded;
            try
            {
                await db.CompletedAsync(tx.UserId, ct);
                recorded = await db.EventAsync("auth.login.succeeded", true, tx.UserId,
                    new { provider_kind = tx.Provider, amr = session.Amr, auth_time = now.ToUnixTimeSeconds(), admin_type = tx.AdminType }, Ip(c), Ua(c), ct);
            }
            catch (NpgsqlException) { recorded = false; }
            lock (store.Gate)
            {
                store.Tx.Remove(txId);
                // A sign-in that cannot be recorded does not happen.
                if (recorded) store.Sessions[session.Sid] = session;
            }
            DropCookie(c, TxCookie);
            if (!recorded) return Unavailable();
            SetCookie(c, SessionCookie, session.Sid);
            return Results.Redirect(P + "/connect/authorize" + tx.AuthorizeQuery);
        }

        // ---- Token (back port only) --------------------------------------------------------------
        IResult TokenError(HttpContext c, int status, string error)
        {
            if (status == 401) c.Response.Headers.WWWAuthenticate = "Basic";
            return Results.Json(new { error }, statusCode: status);
        }
        bool ClientOk(HttpRequest req)
        {
            var h = req.Headers.Authorization.ToString();
            if (!h.StartsWith("Basic ", StringComparison.Ordinal)) return false;
            string raw;
            try { raw = Encoding.UTF8.GetString(Convert.FromBase64String(h[6..].Trim())); } catch (FormatException) { return false; }
            var i = raw.IndexOf(':');
            if (i <= 0) return false;
            var id = Uri.UnescapeDataString(raw[..i].Replace('+', ' '));
            var secret = Uri.UnescapeDataString(raw[(i + 1)..].Replace('+', ' '));
            bool secretOk = CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(secret)), opt.ClientSecretHash);
            return id == opt.ClientId && secretOk;
        }

        app.MapPost(P + "/connect/token", async (HttpContext c) =>
        {
            c.Response.Headers.CacheControl = "no-store";
            c.Response.Headers.Pragma = "no-cache";
            if (!c.Request.HasFormContentType) return TokenError(c, 400, "invalid_request");
            var form = await c.Request.ReadFormAsync();
            if (!ClientOk(c.Request)) return TokenError(c, 401, "invalid_client");
            if (form["grant_type"].ToString() != "authorization_code") return TokenError(c, 400, "unsupported_grant_type");
            string code = form["code"].ToString(), verifier = form["code_verifier"].ToString();
            if (code.Length == 0 || form["redirect_uri"].ToString() != opt.RedirectUri || !VerifierShape().IsMatch(verifier)) return TokenError(c, 400, "invalid_grant");
            var now = Now();
            LoginSession session;
            CodeGrant grant;
            lock (store.Gate)
            {
                if (!store.Codes.TryGetValue(LoginStore.Hash(code), out var found)) return TokenError(c, 400, "invalid_grant");
                grant = found;
                store.Sessions.TryGetValue(grant.Sid, out var owner);
                if (grant.Used)
                {
                    // A code sent twice means it leaked: the session it came from is ended.
                    if (owner is not null) owner.Revoked = true;
                    return TokenError(c, 400, "invalid_grant");
                }
                grant.Used = true;
                var expected = Base64UrlEncoder.Encode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
                if (now - grant.IssuedAt > CodeGrant.Lifetime
                    || !CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(expected), Encoding.ASCII.GetBytes(grant.Challenge))
                    || owner is null || !owner.Live(now)) return TokenError(c, 400, "invalid_grant");
                session = owner;
            }
            var (access, expiresIn) = tokens.Access(session, grant.Scope, now);
            return Results.Json(new { access_token = access, token_type = "Bearer", expires_in = expiresIn, scope = grant.Scope, id_token = tokens.Id(session, now, grant.Nonce) });
        });

        // ---- Sign-out ----------------------------------------------------------------------------
        async Task<IResult> EndSession(HttpContext c)
        {
            c.Response.Headers.CacheControl = "no-store";
            bool post = HttpMethods.IsPost(c.Request.Method);
            if (post && !await Af(c)) return Results.Redirect(P + "/connect/endsession");
            var form = post && c.Request.HasFormContentType ? await c.Request.ReadFormAsync() : null;
            var now = Now();
            Guid user;
            lock (store.Gate)
            {
                var s = Session(c, now);
                if (s is null) { DropCookie(c, SessionCookie); return Results.Redirect(opt.StartUri); }
                // A link alone does not sign anyone out; the person confirms on this page.
                if (form?["confirm"].ToString() != "yes")
                    return pages.Page("Sign out", pages.Render("signout", ("base", P), ("af", af.GetAndStoreTokens(c).RequestToken!), ("product", pages.Product), ("back", appHome)));
                s.Revoked = true;
                foreach (var g in store.Codes.Values.Where(g => g.Sid == s.Sid)) g.Used = true;
                user = s.UserId;
                DropCookie(c, SessionCookie);
            }
            await db.EventAsync("auth.session.revoked", true, user, new { reason = "sign_out" }, Ip(c), Ua(c), c.RequestAborted);
            await CloseRequestSessions(user);
            return Results.Redirect(opt.StartUri);
        }
        app.MapGet(P + "/connect/endsession", (Delegate)EndSession);
        app.MapPost(P + "/connect/endsession", (Delegate)EndSession);

        // Sign-out also closes the person's open sessions at Auth.Issuer, when this service is told
        // where it is. The secret is this service's own; the admin host does not hold it.
        async Task CloseRequestSessions(Guid user)
        {
            if (opt.IssuerUrl is null || opt.IssuerCallerSecret is null) return;
            try
            {
                using var client = http.CreateClient();
                client.Timeout = TimeSpan.FromSeconds(3);
                using var msg = new HttpRequestMessage(HttpMethod.Post, opt.IssuerUrl.TrimEnd('/') + "/v1/revoke");
                msg.Headers.TryAddWithoutValidation("X-Caller-Secret", opt.IssuerCallerSecret);
                msg.Content = new StringContent(JsonSerializer.Serialize(new Dictionary<string, string> { ["iss"] = opt.Issuer, ["sub"] = user.ToString("D") }), Encoding.UTF8, "application/json");
                await client.SendAsync(msg);
            }
            catch (HttpRequestException) { }
            catch (TaskCanceledException) { }
        }
    }
}
