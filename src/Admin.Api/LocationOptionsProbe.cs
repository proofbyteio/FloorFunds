// Location Options screen: the PUT body rules (design doc v1.4 section 11.4), exercised without a database.
// Run: dotnet run --project src/Admin.Api -- --location-options-check
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Admin.Api;

public static class LocationOptionsProbe
{
    public static int Run()
    {
        var failed = 0;
        void Ok(string name, bool cond, string? detail = null)
        {
            if (cond) Console.WriteLine("PASS " + name);
            else { failed++; Console.WriteLine("FAIL " + name + (detail is null ? "" : " :: " + detail)); }
        }

        JsonObject Good()
        {
            var o = new JsonObject
            {
                ["player_validation_url"] = "https://cms.example.com/players/validate",
                ["beginning_receipt_number"] = 1,
                ["gaming_day_start"] = "04:00",
                ["mtl_threshold_amount"] = 2999,
                ["customer_age_limit"] = 18,
                ["refund_hours"] = null,
                ["maximum_transaction_amount"] = 50000,
            };
            foreach (var f in LoginConfigApi.LocationOptionFlags) o[f] = false;
            return o;
        }
        (LoginConfigApi.LocationOptionsInput? Value, List<FieldError> Errs) Check(JsonObject o)
        {
            using var doc = JsonDocument.Parse(o.ToJsonString());
            var errs = new List<FieldError>();
            return (LoginConfigApi.ValidateLocationOptions(doc.RootElement, errs), errs);
        }
        // True when changing one setting to `value` is refused on exactly that field.
        bool Refused(string field, JsonNode? value, string? sentence = null)
        {
            var o = Good();
            o[field] = value;
            var (v, errs) = Check(o);
            return v is null && errs.Count == 1 && errs[0].Field == field && (sentence is null || errs[0].Code == sentence);
        }
        bool Accepted(string field, JsonNode? value)
        {
            var o = Good();
            o[field] = value;
            var (v, errs) = Check(o);
            return v is not null && errs.Count == 0;
        }

        var good = Check(Good());
        Ok("a-complete-body-is-accepted", good.Value is not null && good.Errs.Count == 0, string.Join("; ", good.Errs.Select(e => e.Field + "=" + e.Code)));
        Ok("eleven-on-off-settings", LoginConfigApi.LocationOptionFlags.Length == 11 && good.Value?.Flags.Length == 11);

        // Player validation URL: blank allowed, otherwise http or https.
        Ok("url-blank-is-allowed", Accepted("player_validation_url", null) && Accepted("player_validation_url", "") && Accepted("player_validation_url", "   "));
        Ok("url-http-and-https-are-allowed", Accepted("player_validation_url", "http://cms.local/validate") && Accepted("player_validation_url", "https://cms.example.com"));
        Ok("url-other-schemes-are-refused", Refused("player_validation_url", "ftp://cms.example.com") && Refused("player_validation_url", "cms.example.com") && Refused("player_validation_url", "javascript:alert(1)"));
        Ok("url-with-spaces-is-refused", Refused("player_validation_url", "https://cms.example.com/a b"));
        Ok("url-with-credentials-is-refused", Refused("player_validation_url", "https://user:secret@cms.example.com/", "The web address can't include a user name or password."));
        Ok("url-over-500-is-refused", Refused("player_validation_url", "https://cms.example.com/" + new string('a', 500), "Player validation URL must be 500 characters or fewer."));
        Ok("url-is-trimmed", Check(With(Good(), "player_validation_url", "  https://cms.example.com/x  ")).Value?.PlayerValidationUrl == "https://cms.example.com/x");

        // Beginning Receipt Number: 1 to 9999.
        Ok("receipt-1-and-9999-are-allowed", Accepted("beginning_receipt_number", 1) && Accepted("beginning_receipt_number", 9999));
        Ok("receipt-0-and-10000-are-refused", Refused("beginning_receipt_number", 0) && Refused("beginning_receipt_number", 10000));
        Ok("receipt-must-be-a-whole-number", Refused("beginning_receipt_number", "100") && Refused("beginning_receipt_number", 1.5) && Refused("beginning_receipt_number", null));

        // Gaming Day Start: required, strict 24-hour HH:MM.
        Ok("gaming-day-is-required", Refused("gaming_day_start", null, "Enter a gaming day start time.") && Refused("gaming_day_start", "", "Enter a gaming day start time."));
        Ok("gaming-day-accepts-00-00-to-23-59", Accepted("gaming_day_start", "00:00") && Accepted("gaming_day_start", "23:59") && Accepted("gaming_day_start", "08:30"));
        Ok("gaming-day-refuses-single-digit-hour", Refused("gaming_day_start", "4:00"));
        Ok("gaming-day-refuses-24-00-and-60-minutes", Refused("gaming_day_start", "24:00") && Refused("gaming_day_start", "12:60") && Refused("gaming_day_start", "0400") && Refused("gaming_day_start", "04:00:00"));
        Ok("gaming-day-is-trimmed", Check(With(Good(), "gaming_day_start", " 04:00 ")).Value?.GamingDayStart == "04:00");

        // MTL Threshold Amount: whole dollars, 1 to 99999.
        Ok("mtl-1-and-99999-are-allowed", Accepted("mtl_threshold_amount", 1) && Accepted("mtl_threshold_amount", 99999));
        Ok("mtl-0-100000-decimals-and-blank-are-refused", Refused("mtl_threshold_amount", 0) && Refused("mtl_threshold_amount", 100000) && Refused("mtl_threshold_amount", 2999.5) && Refused("mtl_threshold_amount", null));

        // Customer Age Limit: 18 to 99.
        Ok("age-18-and-99-are-allowed", Accepted("customer_age_limit", 18) && Accepted("customer_age_limit", 99));
        Ok("age-17-0-and-100-are-refused", Refused("customer_age_limit", 17) && Refused("customer_age_limit", 0) && Refused("customer_age_limit", 100));

        // Refund Hours: optional, 1 to 99.
        Ok("refund-blank-1-and-99-are-allowed", Accepted("refund_hours", null) && Accepted("refund_hours", 1) && Accepted("refund_hours", 99));
        Ok("refund-0-and-100-are-refused", Refused("refund_hours", 0) && Refused("refund_hours", 100));

        // Maximum Transaction Amount: whole dollars, up to six digits.
        Ok("max-amount-1-and-999999-are-allowed", Accepted("maximum_transaction_amount", 1) && Accepted("maximum_transaction_amount", 999999));
        Ok("max-amount-0-and-1000000-are-refused", Refused("maximum_transaction_amount", 0) && Refused("maximum_transaction_amount", 1000000) && Refused("maximum_transaction_amount", null));

        // On/off settings must be real booleans, and none may be left out.
        var flag = LoginConfigApi.LocationOptionFlags[0];
        Ok("a-toggle-must-be-true-or-false", Refused(flag, "true") && Refused(flag, 1) && Refused(flag, null) && Accepted(flag, true));
        var missing = Good();
        missing.Remove("enable_dynamic_pricing");
        var miss = Check(missing);
        Ok("a-missing-setting-is-refused", miss.Value is null && miss.Errs.Count == 1 && miss.Errs[0].Field == "enable_dynamic_pricing");
        var noMax = Good();
        noMax.Remove("maximum_transaction_amount");
        Ok("a-missing-amount-is-refused", Check(noMax).Value is null);

        var many = Good();
        many["customer_age_limit"] = 5;
        many["gaming_day_start"] = "9am";
        many["refund_hours"] = 0;
        Ok("every-problem-is-reported-at-once", Check(many).Errs.Count == 3);

        return failed == 0 ? 0 : 1;
    }

    static JsonObject With(JsonObject o, string field, JsonNode? value)
    {
        o[field] = value;
        return o;
    }
}
