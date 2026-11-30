// Source text of the Admin API handlers, for the source-gate checks (the *-docs modes and their mutants).
//
// Those checks assert on, and rewrite, the C# text. Reading one fixed file made them break whenever the code moved,
// and made them depend on the checkout's line endings (a Windows checkout with core.autocrlf=true has CRLF, while the
// checks' multi-line needles use "\n"). This helper is the one place that knows where the handlers live:
//   Handlers = LoginConfigApi.cs plus every other LoginConfigApi.*.cs partial except the roles one
//   Roles = LoginConfigApi.Roles.cs
// Both are returned with LF line endings, so a check passes the same on every checkout.
namespace Dec444.Checks;

public static class ApiSource
{
    const string Core = "LoginConfigApi.cs";
    const string RolesFile = "LoginConfigApi.Roles.cs";

    static string ApiDir(string repoRoot) => Path.Combine(repoRoot, "src", "Admin.Api");

    /// <summary>A text file with LF line endings, whatever the checkout has (core.autocrlf=true gives CRLF on Windows).</summary>
    public static string ReadLf(string path) => File.ReadAllText(path).Replace("\r\n", "\n", StringComparison.Ordinal);

    /// <summary>The core handlers: LoginConfigApi.cs first, then any other LoginConfigApi.*.cs partial (not Roles) by name.</summary>
    public static string Handlers(string repoRoot)
    {
        var dir = ApiDir(repoRoot);
        var others = Directory.GetFiles(dir, "LoginConfigApi*.cs", SearchOption.TopDirectoryOnly)
            .Where(f => Path.GetFileName(f) is not (Core or RolesFile))
            .OrderBy(f => Path.GetFileName(f), StringComparer.Ordinal);
        // The core file is required (a missing one throws FileNotFoundException, as File.ReadAllText did).
        return string.Join("\n", new[] { ReadLf(Path.Combine(dir, Core)) }.Concat(others.Select(ReadLf)));
    }

    /// <summary>The role-grid handlers (LoginConfigApi.Roles.cs).</summary>
    public static string Roles(string repoRoot) => ReadLf(Path.Combine(ApiDir(repoRoot), RolesFile));
}
