using System.Net;
using System.Text.RegularExpressions;

namespace Login.Service;

/// <summary>
/// The sign-in pages: templates from ui/login, filled on the server. No script runs on these pages
/// and nothing is styled inline, so the content policy can forbid both.
/// </summary>
public sealed class Pages
{
    readonly Dictionary<string, string> _templates = new(StringComparer.Ordinal);
    readonly LoginOptions _opt;
    readonly string _csp;
    public const string BareCsp = "default-src 'none'; frame-ancestors 'none'";

    static readonly string[] Names = ["layout", "banner", "username", "password", "code", "new-password", "authenticator", "signout", "message"];

    public Pages(LoginOptions opt)
    {
        _opt = opt;
        foreach (var name in Names)
        {
            var path = Path.Combine(opt.UiDir, name + ".html");
            if (!File.Exists(path)) throw new LoginConfigException($"page template missing: {name}.html (Login:UiDir)");
            _templates[name] = File.ReadAllText(path);
        }
        // A form on these pages ends in a redirect to the application; browsers apply form-action to
        // that redirect too, so the application's own address is allowed beside 'self'.
        var app = new Uri(opt.RedirectUri).GetLeftPart(UriPartial.Authority);
        _csp = "default-src 'none'; style-src 'self'; font-src 'self'; img-src 'self'; "
             + $"form-action 'self' {app}; base-uri 'none'; frame-ancestors 'none'";
    }

    public string Product => _opt.ProductName.Length > 0 ? _opt.ProductName : "your account";

    static readonly Regex Slot = new(@"\{\{\{([\w-]+)\}\}\}|\{\{([\w-]+)\}\}", RegexOptions.Compiled);

    /// <summary>{{name}} is HTML-encoded; {{{name}}} is put in as it is and must already be safe HTML.</summary>
    public string Render(string template, params (string Key, string Value)[] values)
    {
        var map = values.ToDictionary(v => v.Key, v => v.Value);
        return Slot.Replace(_templates[template], m => m.Groups[1].Success
            ? map.GetValueOrDefault(m.Groups[1].Value, "")
            : WebUtility.HtmlEncode(map.GetValueOrDefault(m.Groups[2].Value, "")));
    }

    public string Error(string? message, IEnumerable<string>? items = null) => message is null ? "" : Banner("error", "alert", "error-area", "⚠", message, items);
    public string Notice(string? message) => message is null ? "" : Banner("info", "status", "notice-area", "i", message, null);

    string Banner(string kind, string role, string testid, string icon, string message, IEnumerable<string>? items)
    {
        var list = items is null ? "" : "<ul>" + string.Concat(items.Select(i => "<li>" + WebUtility.HtmlEncode(i) + "</li>")) + "</ul>";
        return Render("banner", ("kind", kind), ("role", role), ("testid", testid), ("icon", icon), ("message", message), ("list", list));
    }

    string Brand()
    {
        var src = WebUtility.HtmlEncode(_opt.IssuerPath + "/ui/logo-lockup-dark.png");
        var name = WebUtility.HtmlEncode(_opt.ProductName);
        return $"""<span class="admin-lockup admin-lockup--signin admin-lockup--full"><img class="admin-lockup__mark" src="{src}" alt=""><span class="admin-lockup__name" title="{name}">{name}</span></span>""";
    }

    public IResult Page(string title, string content, int status = 200) => new PageResult(
        Render("layout", ("title", title), ("base", _opt.IssuerPath), ("brand", Brand()), ("content", content)), status, _csp);

    sealed class PageResult(string html, int status, string csp) : IResult
    {
        public Task ExecuteAsync(HttpContext c)
        {
            c.Response.Headers.ContentSecurityPolicy = csp;
            c.Response.Headers.CacheControl = "no-store";
            c.Response.Headers.Pragma = "no-cache";
            c.Response.StatusCode = status;
            c.Response.ContentType = "text/html; charset=utf-8";
            return c.Response.WriteAsync(html);
        }
    }

    public void MapAssets(WebApplication app)
    {
        var p = _opt.IssuerPath;
        var theme = Path.GetFullPath(Path.Combine(_opt.UiDir, "..", "theme"));
        IResult Ui(string rel, string type) => Asset(_opt.UiDir, rel, type);
        IResult Theme(string rel, string type) => Asset(theme, rel, type);
        app.MapGet(p + "/ui/theme.css", () => Ui("theme.css", "text/css; charset=utf-8"));
        app.MapGet(p + "/ui/login.css", () => Ui("login.css", "text/css; charset=utf-8"));
        app.MapGet(p + "/ui/theme-tokens.css", () => Theme("theme-tokens.css", "text/css; charset=utf-8"));
        app.MapGet(p + "/ui/logo-1.svg", () => Theme("logo-1.svg", "image/svg+xml"));
        app.MapGet(p + "/ui/logo-lockup-dark.png", () => Theme("logo-lockup-dark.png", "image/png"));
        app.MapGet(p + "/ui/favicon.ico", () => Theme("favicon.ico", "image/x-icon"));
        app.MapGet(p + "/ui/favicon-32x32.png", () => Theme("favicon-32x32.png", "image/png"));
        app.MapGet(p + "/ui/favicon-16x16.png", () => Theme("favicon-16x16.png", "image/png"));
        app.MapGet(p + "/ui/apple-touch-icon.png", () => Theme("apple-touch-icon.png", "image/png"));
        app.MapGet(p + "/ui/fonts/{name}", (string name) => name switch
        {
            "InterVariable.woff2" or "InterVariable-Italic.woff2" => Theme("fonts/" + name, "font/woff2"),
            "Poppins-Regular.ttf" or "Poppins-Medium.ttf" or "Poppins-SemiBold.ttf" => Ui("fonts/" + name, "font/ttf"),
            _ => Results.NotFound(),
        });
    }

    static IResult Asset(string root, string rel, string type)
    {
        var full = Path.GetFullPath(Path.Combine(root, rel));
        return File.Exists(full) ? Results.File(full, type) : Results.NotFound();
    }
}
