// DEC-450 / DEC-627: ListOrgClients comment must not cite DEC-524 for the CA my_client fix.
namespace Dec444.Checks;

public static class Dec627Comment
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

        var api = File.ReadAllText(Path.Combine(RepoRoot(), "src", "Admin.Api", "LoginConfigApi.cs"));
        var listIdx = api.IndexOf("ListOrgClientsAsync", StringComparison.Ordinal);
        Ok("list-org-clients-present", listIdx >= 0);
        var slice = listIdx >= 0 ? api.Substring(listIdx, Math.Min(600, api.Length - listIdx)) : "";
        Ok("dec627-comment-cites-ux-r2-1",
            slice.Contains("UX-R2-1/F-PO-R2-4", StringComparison.Ordinal)
            || slice.Contains("UX-R2-1", StringComparison.Ordinal));
        Ok("dec627-comment-does-not-cite-dec-524-for-ca",
            !slice.Contains("DEC-524/F-PO-R2-4", StringComparison.Ordinal)
            && !slice.Contains("(DEC-524", StringComparison.Ordinal));

        // Mutant: restore wrong DEC-524 citation — must fail the no-DEC-524 check.
        var mutant = api.Replace(
            "UX-R2-1/F-PO-R2-4",
            "DEC-524/F-PO-R2-4",
            StringComparison.Ordinal);
        Ok("dec627-mutant-applied", mutant != api && mutant.Contains("DEC-524/F-PO-R2-4", StringComparison.Ordinal));
        var mIdx = mutant.IndexOf("ListOrgClientsAsync", StringComparison.Ordinal);
        var mSlice = mIdx >= 0 ? mutant.Substring(mIdx, Math.Min(600, mutant.Length - mIdx)) : "";
        var mutantPassesProduct = !mSlice.Contains("DEC-524/F-PO-R2-4", StringComparison.Ordinal)
            && !mSlice.Contains("(DEC-524", StringComparison.Ordinal);
        Ok("dec627-mutant-caught", !mutantPassesProduct);

        Console.WriteLine($"dec627-docs: pass={pass} fail={fail}");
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
