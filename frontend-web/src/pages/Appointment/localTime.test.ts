import { describe, expect, it } from "vitest";
import { inBrowserTimeZone } from "../../test/render";
import { fixClock } from "../../test/appointmentTestKit";
import { endOfDay, endOfYesterday, withOffset } from "./localTime";

// The offset a local appointment time is sent with (RISK_REGISTER R-060, Q-102). Expected values are literals (rule 2):
// EU summer time 2027 starts on 03-28 at 01:00 UTC.
describe("a local time is sent with the offset of its own moment @R-060", () => {
  const rows = [
    // Zero offset is written "+00:00", never "-00:00" (RFC 3339 reserves -00:00 for an unknown offset).
    { timeZone: "Europe/London", date: "2027-01-10", time: "09:00", sent: "2027-01-10T09:00:00+00:00" },
    // 01:30 local is still winter time, although 01:30 UTC is already summer time: the first guess is wrong here.
    { timeZone: "Europe/Sarajevo", date: "2027-03-28", time: "01:30", sent: "2027-03-28T01:30:00+01:00" },
    { timeZone: "Europe/Sarajevo", date: "2027-03-28", time: "03:30", sent: "2027-03-28T03:30:00+02:00" },
  ];
  it.each(rows)("WithOffset_$timeZone $date $time", async ({ timeZone, date, time, sent }) => {
    await inBrowserTimeZone(timeZone, async () => {
      expect(withOffset(date, time)).toBe(sent);
    });
  });

  it("EndOfDay_IsTheLastMillisecondOfTheLocalDay", async () => {
    await inBrowserTimeZone("America/New_York", async () => {
      expect(endOfDay("2027-03-01")).toBe("2027-03-01T23:59:59.999-05:00");
    });
  });
});

describe("unclosed means before today in the user's zone @R-050 @R-060", () => {
  const rows = [
    // 00:30 on 29 March; 28 March had 23 hours, so "now minus 24 hours" is still 27 March.
    { timeZone: "Europe/Sarajevo", now: "2027-03-28T22:30:00Z", end: "2027-03-28T23:59:59.999+02:00" },
    // 22:00 on 28 February in New York, already 1 March in UTC.
    { timeZone: "America/New_York", now: "2027-03-01T03:00:00Z", end: "2027-02-27T23:59:59.999-05:00" },
  ];
  it.each(rows)(
    "EndOfYesterday_IsTheLastMomentBeforeTodayInTheUsersZone ($timeZone)",
    async ({ timeZone, now, end }) => {
      await inBrowserTimeZone(timeZone, async () => {
        fixClock(now);
        expect(endOfYesterday()).toBe(end);
      });
    },
  );
});
