// DEC-552: NANP phone shape after E.164 for US/CA (create + edit share PhoneNumber / ParseAddress).
// Unit path always runs. HTTP path when AUTH_CHECKS_DB + ADMIN_API_BASE + SA_TOKEN are set.
using System.Text.Json;
using System.Text.RegularExpressions;
using Admin.Api;
using PhoneNumbers;

namespace Dec444.Checks;

public static class Dec552NanpPhoneShape
{
    const string CountryMsg = "Enter a valid phone number for the selected country.";
    const string ShapeNxx =
        "Check the area code and number. US and Canada numbers can't start with 0 or 1 in either part.";

    public static async Task<int> RunAsync()
    {
        var pass = 0;
        var fail = 0;
        void Ok(string name, bool cond, string? detail = null)
        {
            if (cond) { pass++; Console.WriteLine($"PASS {name}"); }
            else { fail++; Console.WriteLine($"FAIL {name}{(detail is null ? "" : " :: " + detail)}"); }
        }

        // --- libphonenumber probe: does IsValidNumberForRegion reject bad NPA/NXX FIRST? ---
        var util = PhoneNumberUtil.GetInstance();
        var probeCases = new (string Raw, string Region, string Label)[]
        {
            ("0155550198", "US", "bad-area-0"),
            ("1155550198", "US", "bad-area-1"),
            ("4150550198", "US", "bad-exchange-0"),
            ("4151550198", "US", "bad-exchange-1"),
            ("+10155550198", "US", "e164-bad-area-0"),
            ("+14150550198", "US", "e164-bad-exchange-0"),
            ("4155550198", "US", "valid-national"),
            ("+14155550198", "US", "valid-e164"),
        };
        Console.WriteLine("PROBE libphonenumber IsValidNumberForRegion (DEC-552):");
        foreach (var (raw, region, label) in probeCases)
        {
            try
            {
                var parsed = util.Parse(raw, region);
                var valid = util.IsValidNumberForRegion(parsed, region);
                var e164 = util.Format(parsed, PhoneNumberFormat.E164);
                Console.WriteLine($"  {label}: raw={raw} region={region} valid={valid} e164={e164}");
                if (label.StartsWith("bad-", StringComparison.Ordinal)
                    || label.StartsWith("e164-bad-", StringComparison.Ordinal))
                    Ok($"probe-{label}-invalid", valid == false, $"valid={valid}");
                else
                    Ok($"probe-{label}-valid", valid, $"valid={valid}");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"  {label}: EX {ex.GetType().Name}: {ex.Message}");
                Ok($"probe-{label}", false, ex.Message);
            }
        }

        // --- OrgFormValidation.PhoneNumber (create+edit shared helper) ---
        // Bad NPA/NXX: libphonenumber rejects first → CountryMsg (DEC-474 NANP sentences do not fire).
        foreach (var (raw, label) in new (string, string)[]
                 {
                     ("0155550198", "area-0"),
                     ("1155550198", "area-1"),
                     ("4150550198", "exchange-0"),
                     ("4151550198", "exchange-1"),
                     ("+10155550198", "e164-area-0"),
                     ("+14150550198", "e164-exchange-0"),
                 })
        {
            var errs = new List<FieldError>();
            var got = OrgFormValidation.PhoneNumber(raw, "US", errs);
            Ok($"phone-reject-{label}",
                got is null && errs.Count == 1 && errs[0].Field == "phone" && errs[0].Code == CountryMsg,
                $"got={got} errs=[{string.Join("; ", errs.Select(e => e.Field + "=" + e.Code))}]");
        }

        foreach (var (raw, label) in new (string, string)[]
                 {
                     ("4155550198", "national"),
                     ("+14155550198", "e164"),
                     ("(415) 555-0198", "formatted"),
                 })
        {
            var errs = new List<FieldError>();
            var got = OrgFormValidation.PhoneNumber(raw, "US", errs);
            Ok($"phone-accept-{label}",
                got == "+14155550198" && errs.Count == 0,
                $"got={got} errs={errs.Count}");
        }

        // ParseAddress (shared by partner/client/location create+edit) — same phone outcomes.
        foreach (var (phone, expectOk, label) in new (string, bool, string)[]
                 {
                     ("0155550198", false, "parse-bad-area"),
                     ("4150550198", false, "parse-bad-exchange"),
                     ("4155550198", true, "parse-valid-national"),
                     ("+14155550198", true, "parse-valid-e164"),
                 })
        {
            var errs = new List<FieldError>();
            var addr = await ParseUsAsync(phone, errs);
            if (expectOk)
                Ok(label, addr is not null && addr.PhoneE164 == "+14155550198" && errs.Count == 0,
                    $"phone={addr?.PhoneE164} errs={errs.Count}");
            else
                Ok(label,
                    addr is null && errs.Any(e => e.Field == "phone" && e.Code == CountryMsg),
                    $"errs=[{string.Join("; ", errs.Select(e => e.Field + "=" + e.Code))}]");
        }

        // Source: create + edit bodies all call ParseAddressAsync (shared PhoneNumber path).
        var api = File.ReadAllText(Path.Combine(RepoRoot(), "src", "Admin.Api", "LoginConfigApi.cs"));
        var val = File.ReadAllText(Path.Combine(RepoRoot(), "src", "Admin.Api", "OrgFormValidation.cs"));
        Ok("source-nanp-helper-present",
            val.Contains("NanpPhoneShapeError", StringComparison.Ordinal)
            && val.Contains("DEC-552", StringComparison.Ordinal));
        Ok("source-partner-create-edit-parse-address",
            MethodDefCallsParseAddress(api, "ParsePartnerBodyAsync"));
        Ok("source-client-create-edit-parse-address",
            MethodDefCallsParseAddress(api, "ParseClientBodyAsync"));
        Ok("source-location-create-edit-parse-address",
            MethodDefCallsParseAddress(api, "ParseLocationBodyAsync"));
        // Put/Post partners/clients/locations go through those parsers.
        Ok("source-put-partner-uses-parse-partner-body",
            SliceContains(api, "PutOrgPartnerAsync", "ParsePartnerBodyAsync"));
        Ok("source-post-partner-uses-parse-partner-body",
            SliceContains(api, "PostOrgPartnerAsync", "ParsePartnerBodyAsync"));
        Ok("source-put-client-uses-parse-client-body",
            SliceContains(api, "PutOrgClientAsync", "ParseClientBodyAsync"));
        Ok("source-note-libphonenumber-first",
            // PhoneNumber checks IsValidNumberForRegion before NanpPhoneShapeError.
            Regex.IsMatch(val,
                @"IsValidNumberForRegion[\s\S]{0,2500}NanpPhoneShapeError",
                RegexOptions.CultureInvariant));

        // Optional HTTP when pack harness supplies env.
        var httpRc = await RunHttpIfConfiguredAsync(Ok);
        Console.WriteLine($"dec552: pass={pass} fail={fail} http_extra_rc={httpRc}");
        return fail == 0 && httpRc == 0 ? 0 : 1;
    }

    static async Task<int> RunHttpIfConfiguredAsync(Action<string, bool, string?> Ok)
    {
        var db = Environment.GetEnvironmentVariable("AUTH_CHECKS_DB") ?? "";
        var baseUrl = Environment.GetEnvironmentVariable("ADMIN_API_BASE") ?? "";
        var saTok = Environment.GetEnvironmentVariable("SA_TOKEN") ?? "";
        if (!(db == "ff_sse" || Regex.IsMatch(db, "^ff_kit_[a-z0-9_]{1,45}$"))
            || baseUrl.Length == 0 || saTok.Length == 0)
        {
            Console.WriteLine("SKIP dec552-http: set AUTH_CHECKS_DB (ff_sse|ff_kit_*), ADMIN_API_BASE, SA_TOKEN");
            return 0;
        }

        using var http = new HttpClient { BaseAddress = new Uri(baseUrl.TrimEnd('/') + "/") };
        // Create partner with bad area → 422 phone CountryMsg
        var bad = await PostPartner(http, saTok, "Dec552 Bad " + Guid.NewGuid().ToString("N")[..6], "0155550198");
        Ok("http-create-partner-bad-area-422",
            bad.Status is 400 or 422 && bad.Body.Contains(CountryMsg, StringComparison.Ordinal),
            $"status={bad.Status} body={Clip(bad.Body)}");

        var good = await PostPartner(http, saTok, "Dec552 Good " + Guid.NewGuid().ToString("N")[..6], "4155550198");
        Ok("http-create-partner-valid-2xx",
            good.Status is >= 200 and < 300,
            $"status={good.Status} body={Clip(good.Body)}");

        if (good.Status is >= 200 and < 300
            && good.Json?.TryGetProperty("partner_id", out var idEl) == true)
        {
            var id = idEl.GetString() ?? "";
            var editBad = await PutPartner(http, saTok, id, "Dec552 EditBad " + Guid.NewGuid().ToString("N")[..6], "4150550198");
            Ok("http-edit-partner-bad-exchange-422",
                editBad.Status is 400 or 422 && editBad.Body.Contains(CountryMsg, StringComparison.Ordinal),
                $"status={editBad.Status} body={Clip(editBad.Body)}");
            var editOk = await PutPartner(http, saTok, id, "Dec552 EditOk " + Guid.NewGuid().ToString("N")[..6], "+14155550198");
            Ok("http-edit-partner-valid-2xx",
                editOk.Status is >= 200 and < 300,
                $"status={editOk.Status}");
        }
        else
            Ok("http-edit-partner-skipped", false, "create did not return partner_id");

        return 0;
    }

    static async Task<OrgAddress?> ParseUsAsync(string phone, List<FieldError> errs)
    {
        var json = JsonDocument.Parse($$"""
            {
              "address_line_1": "1 Market St",
              "address_line_2": "",
              "city": "San Francisco",
              "country": "US",
              "region": "CA",
              "postal_code": "94105",
              "phone": {{JsonSerializer.Serialize(phone)}},
              "email": "",
              "time_zone": "America/Los_Angeles"
            }
            """);
        return await OrgFormValidation.ParseAddressAsync(
            json.RootElement, errs,
            country => Task.FromResult(country is "US" or "CA"),
            (co, re) => Task.FromResult(
                (co == "US" && re == "CA") || (co == "CA" && re is "ON" or "BC")),
            (co, tz) => Task.FromResult(
                (co == "US" && tz == "America/Los_Angeles")
                || (co == "CA" && tz == "America/Toronto")),
            co => Task.FromResult<(string, int, string)?>(co switch
            {
                "US" => ("^\\d{5}(-\\d{4})?$", 10, "us_zip"),
                "CA" => ("^[A-Z]\\d[A-Z] \\d[A-Z]\\d$", 7, "ca_postal"),
                _ => null,
            }));
    }

    /// <summary>Find the method *definition* (not a call site) and require ParseAddressAsync inside it.</summary>
    static bool MethodDefCallsParseAddress(string source, string methodName)
    {
        var markers = new[]
        {
            $"async Task<(string Name, OrgAddress Address)> {methodName}(",
            $"async Task<(Guid PartnerId, string Name, OrgAddress Address)> {methodName}(",
            $"async Task<LocationBody> {methodName}(",
            $"Task<(string Name, OrgAddress Address)> {methodName}(",
            $" {methodName}(",
        };
        var idx = -1;
        foreach (var m in markers)
        {
            // Prefer a definition-looking occurrence: preceded by newline and not a call with await on same indent heuristic.
            var from = 0;
            while (true)
            {
                var at = source.IndexOf(m, from, StringComparison.Ordinal);
                if (at < 0) break;
                // Skip pure call sites that start with "await ".
                var lineStart = source.LastIndexOf('\n', at);
                var line = source[(lineStart + 1)..at].TrimStart();
                if (!line.StartsWith("await ", StringComparison.Ordinal)
                    && !line.Contains("= await ", StringComparison.Ordinal))
                {
                    idx = at;
                    break;
                }
                from = at + m.Length;
            }
            if (idx >= 0) break;
        }
        if (idx < 0) return false;
        var slice = source.AsSpan(idx, Math.Min(6000, source.Length - idx)).ToString();
        return slice.Contains("ParseAddressAsync", StringComparison.Ordinal);
    }

    static bool SliceContains(string source, string method, string needle)
    {
        var idx = source.IndexOf($"public Task<IResult> {method}(", StringComparison.Ordinal);
        if (idx < 0) return false;
        var slice = source.AsSpan(idx, Math.Min(1800, source.Length - idx)).ToString();
        return slice.Contains(needle, StringComparison.Ordinal);
    }

    static async Task<(int Status, string Body, JsonElement? Json)> PostPartner(
        HttpClient http, string tok, string name, string phone)
    {
        var body = JsonSerializer.Serialize(new
        {
            name,
            address = new
            {
                address_line_1 = "1 Market St",
                city = "San Francisco",
                region = "CA",
                postal_code = "94105",
                country = "US",
                phone,
                time_zone = "America/Los_Angeles",
            },
        });
        using var req = new HttpRequestMessage(HttpMethod.Post, "api/orgs/partners")
        {
            Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json"),
        };
        req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + tok);
        using var res = await http.SendAsync(req);
        var text = await res.Content.ReadAsStringAsync();
        JsonElement? el = null;
        try { el = JsonDocument.Parse(text).RootElement.Clone(); } catch { /* non-json */ }
        return ((int)res.StatusCode, text, el);
    }

    static async Task<(int Status, string Body, JsonElement? Json)> PutPartner(
        HttpClient http, string tok, string id, string name, string phone)
    {
        var body = JsonSerializer.Serialize(new
        {
            name,
            address = new
            {
                address_line_1 = "1 Market St",
                city = "San Francisco",
                region = "CA",
                postal_code = "94105",
                country = "US",
                phone,
                time_zone = "America/Los_Angeles",
            },
        });
        using var req = new HttpRequestMessage(HttpMethod.Put, "api/orgs/partners/" + Uri.EscapeDataString(id))
        {
            Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json"),
        };
        req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + tok);
        using var res = await http.SendAsync(req);
        var text = await res.Content.ReadAsStringAsync();
        JsonElement? el = null;
        try { el = JsonDocument.Parse(text).RootElement.Clone(); } catch { /* non-json */ }
        return ((int)res.StatusCode, text, el);
    }

    static string Clip(string s) => s.Length <= 240 ? s : s[..240] + "…";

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
