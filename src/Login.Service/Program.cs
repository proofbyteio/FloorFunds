// The login service. Sign-in with a user name, a password and an authenticator code, checked
// against the database, for the admin shell. It issues the access token Auth.Issuer accepts.
//
//   Login.Service                                   run the service
//   Login.Service create-super-admin --username X   make a Super Admin (server command, run once)
//   Login.Service reset-super-admin --username X    new temporary password, authenticator removed
//   Login.Service --self-check                      check the code-making parts against known answers
using Login.Service;
using Npgsql;

if (args.Length > 0 && args[0] is "create-super-admin" or "reset-super-admin") return await AdminCommands.RunAsync(args);
if (args.Contains("--self-check")) return SelfCheck.Run();

var builder = WebApplication.CreateBuilder(args);
// Request lines carry codes and state in their query strings; framework logs below Warning are dropped.
builder.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.Warning);

LoginOptions opt;
SigningKey key;
Pages pages;
try
{
    opt = LoginOptions.Read(builder.Configuration, Environment.GetEnvironmentVariable);
    key = SigningKey.LoadOrCreate(opt.SigningKeyPath);
    pages = new Pages(opt);
    if (opt.JwksPath is not null) File.WriteAllBytes(opt.JwksPath, key.Jwks());
}
catch (LoginConfigException e)
{
    Console.Error.WriteLine("Login.Service refused to start: " + e.Message);
    return 2;
}
catch (Exception e) when (e is IOException or UnauthorizedAccessException)
{
    Console.Error.WriteLine("Login.Service refused to start: a key file could not be read or written (" + e.GetType().Name + ")");
    return 2;
}

// Listens only where it is told; ASPNETCORE_URLS is ignored.
builder.WebHost.UseUrls();
builder.WebHost.ConfigureKestrel(k =>
{
    k.AddServerHeader = false;
    k.Limits.MaxRequestBodySize = 64 * 1024;
    k.Listen(System.Net.IPAddress.Parse(opt.BindHost), opt.FrontPort);
    k.Listen(System.Net.IPAddress.Parse(opt.BindHost), opt.BackPort);
});
builder.Services.AddAntiforgery(o =>
{
    o.Cookie.Name = "ff_login_af";
    o.Cookie.Path = opt.IssuerPath.Length > 0 ? opt.IssuerPath : "/";
    o.Cookie.SecurePolicy = opt.SecureCookies ? CookieSecurePolicy.Always : CookieSecurePolicy.None;
    o.FormFieldName = "__RequestVerificationToken";
    o.SuppressXFrameOptionsHeader = true; // this service sends DENY itself
});
builder.Services.AddHttpClient();

var app = builder.Build();
await using var db = NpgsqlDataSource.Create(opt.ConnectionString);
pages.MapAssets(app);
Flow.Map(app, opt, new LoginStore(), new LoginDb(db), pages, new SecretBox(opt.DataKey), new TokenMaker(opt, key), key,
    TimeProvider.System, app.Services.GetRequiredService<IHttpClientFactory>(),
    new EntraClient(opt, app.Services.GetRequiredService<IHttpClientFactory>(), TimeProvider.System));

if (opt.EntraEnabled) Console.WriteLine($"login service: Microsoft sign-in is on; redirect URI {opt.Issuer}/signin/microsoft/callback");
Console.WriteLine($"login service: issuer {opt.Issuer}, pages on {opt.BindHost}:{opt.FrontPort}, token endpoint on {opt.BindHost}:{opt.BackPort}, key {key.Kid}{(key.Created ? " (new)" : "")}");
app.Run();
key.Dispose();
return 0;
