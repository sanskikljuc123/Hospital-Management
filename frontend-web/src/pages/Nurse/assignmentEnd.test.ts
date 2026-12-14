import { describe, expect, it } from "vitest";
import { inBrowserTimeZone } from "../../test/render";
import { assignmentEndProblem } from "./assignmentEnd";

// The end of a nurse's assignment (Q-140 5, product decision Q-A; NurseService.cs EndNotInFuture, EndTooLate): after
// now and at most 14 × 24 hours later, counted by the instant, not by the calendar. Literals (rule 2). EU summer time
// 2027: 03-28 to 10-31 at 01:00 UTC; US: from 03-14 at 07:00 UTC.
const FUTURE = "An assignment must end in the future";
const TOO_LATE = "An assignment ends at most 14 days after it starts";
const SJ = "Europe/Sarajevo";
const NY = "America/New_York";

describe("an assignment ends after now and at most 14 × 24 hours later @R-124 @R-109", () => {
  const assignmentEndRows = [
    {
      what: "exactly now",
      timeZone: SJ,
      now: "2027-03-01T08:00:00Z",
      date: "2027-03-01",
      time: "09:00",
      problem: FUTURE,
    },
    {
      what: "one minute after now",
      timeZone: SJ,
      now: "2027-03-01T08:00:00Z",
      date: "2027-03-01",
      time: "09:01",
      problem: undefined,
    },
    {
      what: "exactly 14 × 24 h",
      timeZone: SJ,
      now: "2027-03-01T08:00:00Z",
      date: "2027-03-15",
      time: "09:00",
      problem: undefined,
    },
    {
      what: "one minute too late",
      timeZone: SJ,
      now: "2027-03-01T08:00:00Z",
      date: "2027-03-15",
      time: "09:01",
      problem: TOO_LATE,
    },
    {
      what: "14 × 24 h across spring DST",
      timeZone: SJ,
      now: "2027-03-20T08:00:00Z",
      date: "2027-04-03",
      time: "10:00",
      problem: undefined,
    },
    {
      what: "one minute too late across spring DST",
      timeZone: SJ,
      now: "2027-03-20T08:00:00Z",
      date: "2027-04-03",
      time: "10:01",
      problem: TOO_LATE,
    },
    {
      what: "14 × 24 h across autumn DST",
      timeZone: SJ,
      now: "2027-10-24T08:00:00Z",
      date: "2027-11-07",
      time: "09:00",
      problem: undefined,
    },
    {
      what: "one minute too late across autumn DST",
      timeZone: SJ,
      now: "2027-10-24T08:00:00Z",
      date: "2027-11-07",
      time: "09:01",
      problem: TOO_LATE,
    },
    {
      what: "14 × 24 h across US spring DST",
      timeZone: NY,
      now: "2027-03-10T15:00:00Z",
      date: "2027-03-24",
      time: "11:00",
      problem: undefined,
    },
    {
      what: "one minute too late across US spring DST",
      timeZone: NY,
      now: "2027-03-10T15:00:00Z",
      date: "2027-03-24",
      time: "11:01",
      problem: TOO_LATE,
    },
  ];

  it.each(assignmentEndRows)(
    "AssignmentEnd_$what ($timeZone $date $time)",
    async ({ timeZone, now, date, time, problem }) => {
      await inBrowserTimeZone(timeZone, async () => {
        expect(assignmentEndProblem(date, time, Date.parse(now))).toBe(problem);
      });
    },
  );
});
