// --api-source-docs: the ApiSource helper itself. The source-gate checks trust it to find the handlers wherever they live,
// so it is tested against a throwaway tree that already has the split layout (several partials, CRLF and LF files).
namespace Dec444.Checks;

public static class ApiSourceSelfCheck
{
    public static int RunDocs()
    {
        var pass = 0;
        var fail = 0;
        void Ok(string name, bool cond, string? detail = null)
        {
            if (cond) { pass++; Console.WriteLine($"PASS {name}"); }
            else { fail++; Console.WriteLine($"FAIL {name}{(detail is null ? "" : " :: " + detail)}"); }
        }

        var root = Path.Combine(Path.GetTempPath(), "apisource-" + Guid.NewGuid().ToString("N"));
        var dir = Path.Combine(root, "src", "Admin.Api");
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "LoginConfigApi.cs"), "CORE-1\r\nCORE-2\r\n");
            File.WriteAllText(Path.Combine(dir, "LoginConfigApi.Zed.cs"), "ZED\r\n");          // sorts before LoginConfigApi.cs by ordinal name
            File.WriteAllText(Path.Combine(dir, "LoginConfigApi.Alpha.cs"), "ALPHA\n");
            File.WriteAllText(Path.Combine(dir, "LoginConfigApi.Roles.cs"), "ROLES-1\r\nROLES-2\r\n");
            File.WriteAllText(Path.Combine(dir, "LoginConfigInput.cs"), "NOT-A-PARTIAL\n");     // different class family: must not be picked up
            File.WriteAllText(Path.Combine(dir, "AdminApiHost.cs"), "HOST\n");

            var h = ApiSource.Handlers(root);
            Ok("handlers-include-core-and-every-non-role-partial",
                h.Contains("CORE-1", StringComparison.Ordinal) && h.Contains("ZED", StringComparison.Ordinal) && h.Contains("ALPHA", StringComparison.Ordinal), h);
            Ok("handlers-exclude-roles", !h.Contains("ROLES", StringComparison.Ordinal), h);
            Ok("handlers-exclude-other-files",
                !h.Contains("NOT-A-PARTIAL", StringComparison.Ordinal) && !h.Contains("HOST", StringComparison.Ordinal), h);
            Ok("handlers-core-first-then-by-name",
                h.IndexOf("CORE-1", StringComparison.Ordinal) < h.IndexOf("ALPHA", StringComparison.Ordinal)
                && h.IndexOf("ALPHA", StringComparison.Ordinal) < h.IndexOf("ZED", StringComparison.Ordinal), h);
            Ok("handlers-are-lf-only", !h.Contains('\r'));
            Ok("handlers-multi-line-needle-matches-a-crlf-file", h.Contains("CORE-1\nCORE-2", StringComparison.Ordinal));
            Ok("roles-is-only-the-roles-file", ApiSource.Roles(root) == "ROLES-1\nROLES-2\n", ApiSource.Roles(root));

            File.Delete(Path.Combine(dir, "LoginConfigApi.cs"));
            var threw = false;
            try { ApiSource.Handlers(root); } catch (FileNotFoundException) { threw = true; }
            Ok("missing-core-file-throws-like-a-plain-read", threw);
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { /* temp dir; the OS cleans it up */ }
        }

        // The real tree: the helper must return something every existing handler check can find its text in.
        var real = RepoRoot();
        Ok("real-tree-handlers-nonempty", ApiSource.Handlers(real).Contains("class LoginConfigApi", StringComparison.Ordinal));
        Ok("real-tree-roles-nonempty", ApiSource.Roles(real).Contains("RolesScreen", StringComparison.Ordinal));

        Console.WriteLine($"api-source-docs: pass={pass} fail={fail}");
        return fail == 0 ? 0 : 1;
    }

    static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "src", "Admin.Api")))
                return dir.FullName;
            dir = dir.Parent;
        }
        return Directory.GetCurrentDirectory();
    }
}
