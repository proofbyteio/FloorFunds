// Dynamic pricing (owner request 2026-12-06): a location's pricing rules (#/locations/{id}/pricing).
// The client checks and the words the screen shows. The server decides every write and every price.
import {
  clockMinutes,
  daysWords,
  effectWords,
  minutesClock,
  priceLines,
  readRule,
  ruleStatus,
  scopeWords,
  whenWords,
  addDays,
  weekStartOf,
  weekWords,
  effectTone,
  weekBlocks,
} from "./dynamic-pricing.mjs";

let failed = 0;
function check(name, ok, detail) {
  if (ok) console.log("PASS " + name);
  else { failed += 1; console.log("FAIL " + name + (detail ? " :: " + detail : "")); }
}

const weekly = {
  name: " Friday night ", kind: "weekly", transaction_type_id: "", tier_id: "", terminal_type_id: "",
  days: [6, 5, 5], start_time: "18:00", end_time: "24:00", effect: "percent", direction: "raise", effect_value: "10",
  effective_from: "2026-12-07",
};
const event = {
  name: "New Year", kind: "event", transaction_type_id: "t-1", tier_id: "g-1", terminal_type_id: "",
  starts_at: "2026-12-31T18:00", ends_at: "2027-01-01T04:00", effect: "fixed", effect_value: "0", effective_from: "2026-12-07",
};
const fieldOf = (base, raw) => readRule({ ...base, ...raw }).fields.map((f) => f.field).join();

// ---------- clock ----------
check("clock-reads-24-hour-times", clockMinutes("18:00") === 1080 && clockMinutes("00:00") === 0 && clockMinutes("24:00") === 1440);
check("clock-refuses-other-text", clockMinutes("6pm") === null && clockMinutes("24:01") === null && clockMinutes("9:00") === null);
check("minutes-back-to-clock", minutesClock(1080) === "18:00" && minutesClock(1440) === "24:00" && minutesClock(5) === "00:05");

// ---------- the client checks ----------
check("weekly-good-body",
  JSON.stringify(readRule(weekly).body) === JSON.stringify({
    name: "Friday night", kind: "weekly", transaction_type_id: null, tier_id: null, terminal_type_id: null,
    days: [5, 6], start_time: "18:00", end_time: "24:00", effect: "percent", effect_value: "10", direction: "raise",
    effective_from: "2026-12-07",
  }), JSON.stringify(readRule(weekly)));
check("event-good-body",
  JSON.stringify(readRule(event).body) === JSON.stringify({
    name: "New Year", kind: "event", transaction_type_id: "t-1", tier_id: "g-1", terminal_type_id: null,
    starts_at: "2026-12-31T18:00", ends_at: "2027-01-01T04:00", effect: "fixed", effect_value: "0",
    effective_from: "2026-12-07",
  }), JSON.stringify(readRule(event)));
check("rule-needs-a-name", fieldOf(weekly, { name: " " }) === "name" && fieldOf(weekly, { name: "x".repeat(101) }) === "name");
check("weekly-needs-a-day", fieldOf(weekly, { days: [] }) === "days" && fieldOf(weekly, { days: [7] }) === "days");
check("weekly-needs-both-times", fieldOf(weekly, { start_time: "" }) === "start_time" && fieldOf(weekly, { end_time: "25:00" }) === "end_time");
check("weekly-end-is-after-start-on-the-same-day",
  fieldOf(weekly, { start_time: "22:00", end_time: "02:00" }) === "end_time" && fieldOf(weekly, { start_time: "22:00", end_time: "22:00" }) === "end_time"
  && fieldOf(weekly, { start_time: "24:00" }) === "start_time" && fieldOf(weekly, { end_time: "00:00" }) === "end_time");
check("event-needs-real-moments", fieldOf(event, { starts_at: "" }) === "starts_at" && fieldOf(event, { ends_at: "2026-02-30T10:00" }) === "ends_at");
check("event-ends-after-it-starts", fieldOf(event, { ends_at: "2026-12-31T18:00" }) === "ends_at");
check("percent-is-above-zero",
  fieldOf(weekly, { effect_value: "0" }) === "effect_value" && fieldOf(weekly, { effect_value: "" }) === "effect_value" && fieldOf(weekly, { effect_value: "-5" }) === "effect_value");
check("lowering-stops-at-100-percent-raising-at-1000",
  fieldOf(weekly, { direction: "lower", effect_value: "100" }) === "" && fieldOf(weekly, { direction: "lower", effect_value: "100.5" }) === "effect_value"
  && fieldOf(weekly, { effect_value: "1000" }) === "" && fieldOf(weekly, { effect_value: "1000.1" }) === "effect_value");
check("amount-is-whole-cents-above-zero",
  fieldOf(weekly, { effect: "amount", effect_value: "2.50" }) === "" && fieldOf(weekly, { effect: "amount", effect_value: "0" }) === "effect_value"
  && fieldOf(weekly, { effect: "amount", effect_value: "2.505" }) === "effect_value");
check("fixed-fee-may-be-zero-and-has-no-direction",
  fieldOf(weekly, { effect: "fixed", effect_value: "0" }) === "" && !("direction" in readRule({ ...weekly, effect: "fixed", effect_value: "5" }).body));
check("rule-needs-an-effective-date", fieldOf(weekly, { effective_from: "" }) === "effective_from" && fieldOf(weekly, { effective_from: "2026-13-01" }) === "effective_from");

// ---------- the words ----------
check("days-in-words",
  daysWords([0, 1, 2, 3, 4, 5, 6]) === "Every day" && daysWords([1, 2, 3, 4, 5]) === "Mon to Fri" && daysWords([5, 6]) === "Fri, Sat"
  && daysWords([6, 0]) === "Sat, Sun" && daysWords([5, 6, 0]) === "Fri to Sun" && daysWords([1, 3]) === "Mon, Wed");
check("when-in-words",
  whenWords({ kind: "weekly", days: [5, 6], start_minute: 1080, end_minute: 1440 }) === "Fri, Sat, 18:00 to 24:00"
  && whenWords({ kind: "event", starts_at: "2026-12-31T18:00", ends_at: "2027-01-01T04:00" }) === "2026-12-31 18:00 to 2027-01-01 04:00");
check("effect-in-words",
  effectWords({ effect: "percent", effect_value: 10 }) === "Raise 10%" && effectWords({ effect: "percent", effect_value: -12.5 }) === "Lower 12.5%"
  && effectWords({ effect: "amount", effect_value: -2 }) === "Lower 2.00" && effectWords({ effect: "amount", effect_value: 1.5 }) === "Raise 1.50"
  && effectWords({ effect: "fixed", effect_value: 5 }) === "Fixed fee 5.00" && effectWords({ effect: "fixed", effect_value: 0 }) === "Fee waived"
  && effectWords({ effect: "percent", effect_value: -100 }) === "Fee waived");
check("scope-in-words",
  scopeWords({}) === "All transaction types · All tiers · All terminals"
  && scopeWords({ transaction_type_id: "t", transaction_type_name: "Check", tier_id: "g", tier_name: "Gold", terminal_type_id: "k", terminal_type_name: "Kiosk" }) === "Check · Gold · Kiosk");

// ---------- status ----------
const now = "2026-12-07T12:00";
check("status-inactive", ruleStatus({ is_active: false }, now) === "Inactive");
check("status-future-until-its-date", ruleStatus({ is_active: true, kind: "weekly", effective_from: "2026-12-08" }, now) === "Future"
  && ruleStatus({ is_active: true, kind: "weekly", effective_from: "2026-12-07" }, now) === "Active");
check("event-status-follows-the-location-clock",
  ruleStatus({ is_active: true, kind: "event", effective_from: "2026-12-01", starts_at: "2026-12-07T13:00", ends_at: "2026-12-07T15:00" }, now) === "Future"
  && ruleStatus({ is_active: true, kind: "event", effective_from: "2026-12-01", starts_at: "2026-12-07T11:00", ends_at: "2026-12-07T15:00" }, now) === "Active"
  && ruleStatus({ is_active: true, kind: "event", effective_from: "2026-12-01", starts_at: "2026-12-07T09:00", ends_at: "2026-12-07T12:00" }, now) === "Ended");

// ---------- week view ----------
check("week-starts-on-monday", weekStartOf("2026-12-11") === "2026-12-07" && weekStartOf("2026-12-07") === "2026-12-07"
  && weekStartOf("2026-12-13") === "2026-12-07" && weekStartOf("2027-01-01") === "2026-12-28" && weekStartOf("x") === "");
check("days-add-across-months-and-years", addDays("2026-12-28", 7) === "2027-01-04" && addDays("2026-03-01", -1) === "2026-02-28");
check("week-in-words", weekWords("2026-12-07") === "7 Dec to 13 Dec 2026" && weekWords("2026-12-28") === "28 Dec 2026 to 3 Jan 2027");
check("tone-of-a-rule", effectTone({ effect: "percent", effect_value: 10 }) === "raise" && effectTone({ effect: "amount", effect_value: -2 }) === "lower"
  && effectTone({ effect: "fixed", effect_value: 0 }) === "fixed");
const wk = (rules, start = "2026-12-07") => weekBlocks(rules, start)
  .map((d) => d.blocks.map((b) => `${b.rule.name}@${b.start}-${b.end}/${b.lane}of${b.lanes}`).join("+"));
const fri = { name: "Fri", is_active: true, kind: "weekly", days: [5, 6], start_minute: 1080, end_minute: 1440, effective_from: "2026-12-01", effect: "percent", effect_value: 10 };
check("weekly-rule-shows-on-its-days", JSON.stringify(wk([fri])) === JSON.stringify(["", "", "", "", "Fri@1080-1440/0of1", "Fri@1080-1440/0of1", ""]));
check("days-run-monday-to-sunday", weekBlocks([], "2026-12-07").map((d) => d.day).join("") === "1234560"
  && weekBlocks([], "2026-12-07")[6].date === "2026-12-13");
check("inactive-rule-is-not-shown", wk([{ ...fri, is_active: false }]).join("") === "");
check("rule-shows-only-from-its-effective-date", JSON.stringify(wk([{ ...fri, effective_from: "2026-12-12" }])) === JSON.stringify(["", "", "", "", "", "Fri@1080-1440/0of1", ""])
  && wk([{ ...fri, effective_from: "2026-12-14" }]).join("") === "" && wk([{ ...fri, effective_from: "2026-12-14" }], "2026-12-14")[4] !== "");
const ev = { name: "Ev", is_active: true, kind: "event", starts_at: "2026-12-11T20:00", ends_at: "2026-12-13T02:30", effective_from: "2026-12-01", effect: "fixed", effect_value: 0 };
check("event-is-cut-at-midnight", JSON.stringify(wk([ev])) === JSON.stringify(["", "", "", "", "Ev@1200-1440/0of1", "Ev@0-1440/0of1", "Ev@0-150/0of1"]));
check("event-outside-the-week-is-not-shown", wk([ev], "2026-12-14").join("") === "" && wk([ev], "2026-11-30").join("") === "");
check("event-ending-at-midnight-does-not-touch-the-next-day",
  wk([{ ...ev, starts_at: "2026-12-11T20:00", ends_at: "2026-12-12T00:00" }])[5] === "");
check("overlapping-rules-sit-side-by-side", wk([fri, ev])[4] === "Fri@1080-1440/0of2+Ev@1200-1440/1of2");
const a = { ...fri, name: "A", days: [1], start_minute: 0, end_minute: 600 };
const b2 = { ...fri, name: "B", days: [1], start_minute: 600, end_minute: 900 };
const c2 = { ...fri, name: "C", days: [1], start_minute: 840, end_minute: 960 };
check("rules-that-only-touch-keep-full-width", wk([a, b2])[0] === "A@0-600/0of1+B@600-900/0of1");
check("each-group-of-overlaps-has-its-own-width", wk([a, b2, c2])[0] === "A@0-600/0of1+B@600-900/0of2+C@840-960/1of2");
check("a-freed-lane-is-used-again", wk([{ ...a, end_minute: 1440 }, b2, { ...c2, start_minute: 900, end_minute: 1000 }])[0] === "A@0-1440/0of2+B@600-900/1of2+C@900-1000/1of2");

// ---------- Test a price ----------
const lines = (r) => priceLines(r).map((l) => l.join(": ")).join(" | ");
check("price-with-no-fee", lines({ error: "no_fee" }) === "Result: No fee is set up for this transaction.");
check("price-with-dynamic-pricing-off",
  lines({ at: "2026-12-07T12:00", table_fee: 7, fee: 7, dynamic_pricing: false })
  === "Tested for: 2026-12-07 12:00 | Fee from Fee configuration: 7.00 | Rule applied: None. Dynamic pricing is switched off for this location. | Fee charged: 7.00");
check("price-with-no-rule-at-that-time",
  lines({ at: "2026-12-07T12:00", table_fee: 7, fee: 7, dynamic_pricing: true }).includes("Rule applied: None at this time"));
check("price-with-a-rule",
  lines({ at: "2026-12-11T20:00", table_fee: 7, fee: 7.7, dynamic_pricing: true, rule_id: "r", rule_name: "Friday night", effect: "percent", effect_value: 10, max_fee: null })
  === "Tested for: 2026-12-11 20:00 | Fee from Fee configuration: 7.00 | Rule applied: Friday night (Raise 10%) | Fee charged: 7.70");
check("price-held-at-the-maximum-says-so",
  lines({ at: "2026-12-11T20:00", table_fee: 9, fee: 10, dynamic_pricing: true, rule_id: "r", rule_name: "Friday night", effect: "percent", effect_value: 50, max_fee: 10 })
    .endsWith("Fee charged: 10.00 | Note: Held at this fee's maximum of 10.00."));

console.log(failed ? `dynamic-pricing: ${failed} failed` : "dynamic-pricing: all passed");
process.exit(failed ? 1 : 0);
