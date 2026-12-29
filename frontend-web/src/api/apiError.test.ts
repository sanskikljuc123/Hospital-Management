import { describe, expect, it } from "vitest";
import { AxiosError, type AxiosResponse } from "axios";
import { isOutdated } from "./apiError";

// Which refusals tell a page that it shows an old state (RISK_REGISTER R-166).
const refused = (status: number) =>
  new AxiosError("Synthetic failure", undefined, undefined, undefined, { status } as AxiosResponse);

describe("a refusal tells whether the page is outdated @R-166", () => {
  const failures = [
    { name: "not allowed any more", failure: refused(403), outdated: true },
    { name: "gone", failure: refused(404), outdated: true },
    { name: "changed meanwhile", failure: refused(409), outdated: true },
    { name: "a refused value", failure: refused(400), outdated: false },
    { name: "no answer from the server", failure: new AxiosError("Network Error"), outdated: false },
    { name: "an error of the page", failure: new Error("Synthetic failure"), outdated: false },
  ];
  it.each(failures)("Failure_$name _IsOutdated_$outdated", ({ failure, outdated }) => {
    expect(isOutdated(failure)).toBe(outdated);
  });
});
