import { describe, expect, it } from "vitest";
import { addCheck, attribute, requestSent, settle, takeProblems } from "./testRun";

// The setup must neither lose a contract problem nor let an answer it cannot attribute pass unnoticed.
describe("every contract problem and unowned answer is reported @R-071", () => {
  it("reports an API answer whose request no test started", async () => {
    const known = attribute({ url: "/service/75" });
    expect(settle(known, () => "answer")).toBe("answer");
    expect(await takeProblems()).toEqual([]); // positive control: a known request is not reported

    settle({ url: "/service/76" }, () => "answer");

    expect(await takeProblems(), "an API answer of no test passed silently").toEqual([
      "the answer to /service/76 belongs to no test",
    ]);
  });

  it("reports a contract problem of the running test, once", async () => {
    requestSent("own");
    addCheck("own", Promise.resolve(["own problem"]));

    expect(await takeProblems(), "a contract problem of the running test was lost").toEqual(["own problem"]);
    expect(await takeProblems()).toEqual([]);
  });

  it("reports a mocked answer whose request no test sent", async () => {
    requestSent("known");
    addCheck("known", Promise.resolve([]));
    expect(await takeProblems()).toEqual([]); // positive control: a known request is not reported

    addCheck("unknown", Promise.resolve([]));

    expect(await takeProblems(), "a mocked answer of no test passed silently").toEqual([
      "mocked request unknown belongs to no test",
    ]);
  });
});
