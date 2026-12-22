import { describe, expect, it, vi } from "vitest";
import { screen, waitFor, within } from "@testing-library/react";
import { http, HttpResponse } from "msw";
import { API, server } from "../../test/server";
import { inBrowserTimeZone, renderWithStore } from "../../test/render";
import type { HospitalRole } from "../../auth/keycloak";
import MedicalRecord from "./MedicalRecord";
import {
  choose,
  clickTwiceBeforeARender,
  fixClock,
  problem,
  recordRequests,
  signedInAs,
  trackDispatches,
  writes,
  type User,
} from "../../test/appointmentTestKit";
import { actionNames, answerRecords, findRecordRow, record, signed } from "../../test/medicalRecordTestKit";

// Emergency access on the Medical records page (RISK_REGISTER Q-170 … Q-174; design: qe-test-designer, 2026-12-21).
// Expected texts are literals (assertion rule 2): the API's messages from EmergencyAccessService.cs and the page's from
// the decisions. Doctor 8 is not the records' doctor (7). The clock is fixed at 2027-03-01T08:00:00Z.
const OUTSIDE = "You are not in this patient's care team";
const WARNING = "Do not enter clinical information";
const TEXT_RULE = "With the reason Other, describe it in 10 to 200 characters other than spaces";
const LIMIT = "You already have 3 active emergency accesses";
const NONE = { access: "None" as const, grantId: null, endsAt: null };
const UNTIL_20 = { access: "Emergency" as const, grantId: 9, endsAt: "2027-03-01T20:00:00Z" };

/** `count` times the character `c` (padEnd: G5 refuses the string method that repeats, as it names a retried test). */
const chars = (c: string, count: number) => "".padEnd(count, c);

const openAs = (roles: HospitalRole[]) => {
  signedInAs(roles);
  return renderWithStore(<MedicalRecord />);
};
const choosePatient = (user: User) => choose(user, "Patient", "Test Patient 31");
const chooseReason = (user: User, label: string) => choose(user, "Reason", label);

/** Answers POST /api/EmergencyAccess with a grant until 20:00 UTC (or `answer`), keeping each body the page sent. */
function recordGrants(answer?: () => Response) {
  const bodies: unknown[] = [];
  server.use(
    http.post(`${API}/EmergencyAccess`, async ({ request }) => {
      bodies.push(await request.json());
      return answer
        ? answer()
        : HttpResponse.json(
            { id: 9, patientId: 31, startsAt: "2027-03-01T08:00:00Z", endsAt: "2027-03-01T20:00:00Z" },
            { status: 201 },
          );
    }),
  );
  return bodies;
}

/** The page outside the team, with the dialog open. */
async function openDialog(roles: HospitalRole[] = ["Doctor"]) {
  answerRecords({ list: [record(51)], me: { doctorId: 8 }, emergency: NONE });
  const { user } = openAs(roles);
  await choosePatient(user);
  await user.click(await screen.findByRole("button", { name: "Emergency access" }));
  await screen.findByText(WARNING);
  return user;
}

describe("outside the care team the page explains and offers emergency access @R-153", () => {
  it("MedicalRecordsPage_OutsideTheCareTeam_ShowsTheMessageAndTheOffer_AndLoadsNoRecords", async () => {
    const requests = recordRequests();
    answerRecords({ list: [record(51)], me: { doctorId: 8 }, emergency: NONE });
    const { user } = openAs(["Doctor"]);
    await choosePatient(user);

    expect(await screen.findByText(OUTSIDE)).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Emergency access" })).toBeInTheDocument();
    expect(screen.queryByRole("table")).toBeNull();
    expect(requests.filter((r) => r.startsWith("GET /api/MedicalRecord?"))).toEqual([]);
  });

  it.each(["Doctor", "Nurse"] as HospitalRole[])(
    "MedicalRecordsPage_InTheCareTeam_ShowsTheRecords_AndNoOffer (%s)",
    async (role) => {
      answerRecords({ list: [record(51)], me: { doctorId: 8 } });
      const { user } = openAs([role]);
      await choosePatient(user);

      await findRecordRow(51); // positive control: the same page, in the team (rule 4)
      expect(screen.queryByText(OUTSIDE)).toBeNull();
      expect(screen.queryByRole("button", { name: "Emergency access" })).toBeNull();
    },
  );
});

/** Each reason as the dialog offers it, the text typed with Other, and the body the page must send. */
const REASONS: [string, string | undefined, object][] = [
  ["Patient unconscious / cannot give information", undefined, { patientId: 31, reason: "PatientUnconscious" }],
  ["Patient in the emergency department", undefined, { patientId: 31, reason: "PatientInEmergencyDepartment" }],
  ["Urgent consultation", undefined, { patientId: 31, reason: "UrgentConsultation" }],
  ["Other", "abcdefghij", { patientId: 31, reason: "Other", reasonText: "abcdefghij" }],
  ["Other", "a b c d e f g h i j", { patientId: 31, reason: "Other", reasonText: "a b c d e f g h i j" }],
  // The upper limits: 200 characters other than spaces, and 500 in all (Q-171).
  ["Other", chars("x", 200), { patientId: 31, reason: "Other", reasonText: chars("x", 200) }],
  [
    "Other",
    chars("x", 200) + chars(" ", 300),
    { patientId: 31, reason: "Other", reasonText: chars("x", 200) + chars(" ", 300) },
  ],
];

/** Descriptions of Other the rule refuses: too few or too many characters other than spaces, or over 500 in all. */
const REFUSED_TEXTS = [
  { name: "9 characters", text: "abcdefghi" },
  { name: "201 characters", text: chars("x", 201) },
  { name: "spaces only", text: "          " },
  { name: "501 in all", text: chars("x", 20) + chars(" ", 481) },
];

describe("the emergency dialog sends exactly the chosen reason @R-152", () => {
  it.each(REASONS)("EmergencyDialog_%s_%s_SendsOnlyThatReason", async (label, text, body) => {
    const bodies = recordGrants();
    const user = await openDialog();
    await chooseReason(user, label);
    if (text !== undefined) {
      await user.click(await screen.findByLabelText("Description"));
      await user.paste(text); // pasted: typing 500 characters one by one outlasts the time limit
    }

    await user.click(screen.getByRole("button", { name: "Open emergency access" }));

    await waitFor(() => expect(bodies).toHaveLength(1));
    expect(bodies).toEqual([body]);
  });

  it.each(REFUSED_TEXTS)(
    "EmergencyDialog_OtherWithTextOutsideTheRule_ShowsTheRule_AndSendsNothing ($name)",
    async ({ text }) => {
      const requests = recordRequests();
      recordGrants();
      const user = await openDialog();
      await chooseReason(user, "Other");
      // Pasted, not typed: typing 501 characters one by one outlasts the test's time limit on a busy machine.
      await user.click(await screen.findByLabelText("Description"));
      await user.paste(text);

      await user.click(screen.getByRole("button", { name: "Open emergency access" }));

      expect(await screen.findByText(TEXT_RULE)).toBeInTheDocument();
      expect(writes(requests)).toEqual([]);
    },
  );

  it("EmergencyDialog_SubmitIsDisabledUntilAReasonIsChosen", async () => {
    const user = await openDialog();
    const submit = screen.getByRole("button", { name: "Open emergency access" });

    expect(submit).toBeDisabled();
    await chooseReason(user, "Urgent consultation");
    expect(submit).toBeEnabled(); // positive control (rule 4)
  });

  it("EmergencyDialog_ShowsTheWarningAgainstClinicalInformation", async () => {
    await openDialog();

    expect(screen.getByText(WARNING)).toBeInTheDocument();
  });
});

describe("one request per double click @R-155 @R-062", () => {
  it("EmergencyDialog_DoubleClick_SendsOneRequest", async () => {
    let release!: () => void;
    const answered = new Promise<void>((resolve) => {
      release = resolve;
    });
    let arrived!: () => void;
    const firstPost = new Promise<void>((resolve) => {
      arrived = resolve;
    });
    const requests = recordRequests();
    const user = await openDialog();
    server.use(
      http.post(`${API}/EmergencyAccess`, async () => {
        arrived();
        await answered;
        return HttpResponse.json(
          { id: 9, patientId: 31, startsAt: "2027-03-01T08:00:00Z", endsAt: "2027-03-01T20:00:00Z" },
          { status: 201 },
        );
      }),
    );
    await chooseReason(user, "Urgent consultation");
    const submit = screen.getByRole("button", { name: "Open emergency access" });

    await clickTwiceBeforeARender(submit, firstPost, "The first emergency access POST");

    release();
    await waitFor(() => expect(screen.queryByText(WARNING)).toBeNull());
    expect(writes(requests)).toEqual(["POST /api/EmergencyAccess"]);
  });
});

describe("a refused emergency access keeps the dialog @R-155", () => {
  it("EmergencyDialog_Api409_ShowsTheReason_AndKeepsTheInput", async () => {
    recordGrants(() => problem(409, "Conflict", LIMIT));
    const user = await openDialog();
    await chooseReason(user, "Other");
    await user.type(await screen.findByLabelText("Description"), "Called in by the night registrar");

    await user.click(screen.getByRole("button", { name: "Open emergency access" }));

    expect(await screen.findByText(LIMIT)).toBeInTheDocument();
    expect(screen.getByLabelText("Description")).toHaveValue("Called in by the night registrar");
    expect(screen.getByText(WARNING)).toBeInTheDocument();
  });
});

describe("emergency access is read only @R-151", () => {
  it("DuringEmergencyAccess_ShowsTheBannerWithItsLocalEnd_AndOffersNoWriteAction", async () => {
    await inBrowserTimeZone("Europe/Sarajevo", async () => {
      fixClock("2027-03-01T08:00:00Z");
      const requests = recordRequests();
      answerRecords({ list: [record(51), signed(52)], me: { doctorId: 8 }, emergency: UNTIL_20 });
      const { user } = openAs(["Doctor"]);
      await choosePatient(user);

      // Until 20:00 UTC, shown in the browser's zone (UTC+1 on 2027-03-01), literal (rule 2).
      expect(await screen.findByText("Emergency access until 2027-03-01 21:00, read only")).toBeInTheDocument();
      // Allowlist (rule 4): both rows, the draft included, offer only History.
      expect(actionNames(await findRecordRow(51))).toEqual(["History"]);
      expect(actionNames(await findRecordRow(52))).toEqual(["History"]);
      expect(screen.queryByRole("button", { name: "Create a record" })).toBeNull();
      expect(writes(requests)).toEqual([]);
    });
  });

  it("InTheCareTeam_TheSameRowsOfferTheirWriteActions", async () => {
    answerRecords({ list: [record(51), signed(52)], me: { doctorId: 8 } });
    const { user } = openAs(["Doctor"]);
    await choosePatient(user);

    // Positive control for the test above: in the team a colleague edits the draft and adds an addendum (Q-163).
    expect(actionNames(await findRecordRow(51))).toEqual(["Edit", "History"]);
    expect(actionNames(await findRecordRow(52))).toEqual(["Add addendum", "History"]);
    expect(screen.getByRole("button", { name: "Create a record" })).toBeInTheDocument();
  });

  it("OpeningEmergencyAccess_ShowsTheRecordsAndTheBanner", async () => {
    recordGrants();
    answerRecords({ list: [record(51)], me: { doctorId: 8 }, emergency: NONE });
    const { user } = openAs(["Nurse"]);
    await choosePatient(user);
    await user.click(await screen.findByRole("button", { name: "Emergency access" }));
    await chooseReason(user, "Urgent consultation");

    await user.click(screen.getByRole("button", { name: "Open emergency access" }));

    expect(actionNames(await findRecordRow(51))).toEqual(["History"]);
    expect(screen.getByText(/^Emergency access until .*, read only$/)).toBeInTheDocument();
    expect(screen.queryByText(OUTSIDE)).toBeNull();
  });

  it("EndingEmergencyAccess_SendsTheEnd_AndRemovesTheRecords", async () => {
    const requests = recordRequests();
    server.use(http.post(`${API}/EmergencyAccess/:id/end`, () => new HttpResponse(null, { status: 204 })));
    answerRecords({ list: [record(51)], me: { doctorId: 8 }, emergency: UNTIL_20 });
    const { user } = openAs(["Doctor"]);
    await choosePatient(user);
    await findRecordRow(51);

    await user.click(screen.getByRole("button", { name: "End emergency access" }));

    expect(await screen.findByText(OUTSIDE)).toBeInTheDocument();
    expect(screen.queryByRole("row", { name: /Synthetic diagnosis 51/ })).toBeNull();
    expect(writes(requests)).toEqual(["POST /api/EmergencyAccess/9/end"]);
  });
});

describe("the records leave the screen when the access ends @R-153", () => {
  it("EmergencyAccess_AtItsEnd_ThePageRemovesTheRecords", async () => {
    // Only Date is fixed; the page's timer runs on the real clock for the 1.5 s left, then reads the time again.
    fixClock("2027-03-01T08:00:00Z");
    answerRecords({
      list: [record(51)],
      me: { doctorId: 8 },
      emergency: { access: "Emergency", grantId: 9, endsAt: "2027-03-01T08:00:01.500Z" },
    });
    const { user } = openAs(["Doctor"]);
    await choosePatient(user);
    await findRecordRow(51); // shown while the access lasts (rule 4)
    vi.setSystemTime(new Date("2027-03-01T08:00:01.500Z")); // the end, by the time the timer runs

    // Assertion rule 9 exception: the end is a timer; waitFor polls for its visible effect, with a deadline.
    expect(await screen.findByText(OUTSIDE, undefined, { timeout: 4000 })).toBeInTheDocument();
    expect(screen.queryByRole("row", { name: /Synthetic diagnosis 51/ })).toBeNull();
  });
});

describe("an open history leaves the screen with the records @R-153", () => {
  it("EmergencyAccess_Ended_ClosesAnOpenHistory", async () => {
    server.use(
      http.get(`${API}/MedicalRecord/51/history`, () => HttpResponse.json([])),
      http.post(`${API}/EmergencyAccess/:id/end`, () => new HttpResponse(null, { status: 204 })),
    );
    answerRecords({ list: [record(51)], me: { doctorId: 8 }, emergency: UNTIL_20 });
    const { user } = openAs(["Doctor"]);
    await choosePatient(user);
    await user.click(within(await findRecordRow(51)).getByRole("button", { name: "History" }));
    await screen.findByRole("list", { name: "Versions" }); // open while the access lasts (rule 4)

    await user.click(screen.getByRole("button", { name: "End emergency access" }));

    expect(await screen.findByText(OUTSIDE)).toBeInTheDocument();
    expect(screen.queryByRole("list", { name: "Versions" })).toBeNull();
  });
});

describe("an end further away than setTimeout's limit does not end the access at once @R-153", () => {
  it("EmergencyAccess_EndingIn30Days_KeepsTheRecords", async () => {
    // The browser's clock may be wrong by weeks; a delay above 2^31 - 1 ms (about 24.8 days) would run at once.
    fixClock("2027-03-01T08:00:00Z");
    const timeouts = vi.spyOn(globalThis, "setTimeout");
    const settled = trackDispatches();
    answerRecords({
      list: [record(51)],
      me: { doctorId: 8 },
      emergency: { access: "Emergency", grantId: 9, endsAt: "2027-03-31T08:00:00Z" },
    });
    const { user } = openAs(["Doctor"]);
    await choosePatient(user);
    await findRecordRow(51);
    await settled();

    expect(await findRecordRow(51)).toBeInTheDocument();
    expect(screen.queryByText(OUTSIDE)).toBeNull();
    // The page waits in the longest step a timer keeps, not in a delay the browser would cut to 1 ms and repeat.
    const delays = timeouts.mock.calls.map(([, delay]) => delay ?? 0);
    expect(delays, "the page waits in the longest step a timer keeps").toContain(2147483647);
    expect(delays.filter((delay) => delay > 2147483647)).toEqual([]);
  });
});

/** A role, its links, and a text its page shows once loaded (the positive control, rule 4). */
const NEVER_OFFERED: [HospitalRole, { patientId?: number }, RegExp][] = [
  ["Patient", { patientId: 31 }, /^Synthetic diagnosis 52$/],
  ["Admin", {}, /^Choose a patient to see their medical records\.$/],
];

describe("patients and administrators are never offered emergency access @R-154", () => {
  it.each(NEVER_OFFERED)("MedicalRecordsPage_%s_NoOfferAndNoEmergencyRequest", async (role, links, shown) => {
    const requests = recordRequests();
    answerRecords({ list: [signed(52)], me: links, emergency: NONE });
    const settled = trackDispatches();
    openAs([role]);
    await settled();

    expect(screen.queryByRole("button", { name: "Emergency access" })).toBeNull();
    expect(requests.filter((r) => r.includes("/api/EmergencyAccess"))).toEqual([]);
    expect(await screen.findByText(shown)).toBeInTheDocument(); // the page did load (rule 4)
  });
});

describe("the reason stays in the request body @R-152", () => {
  // Break exception: the page puts the reason nowhere but the request body, so there is no line to break; the test guards against one (Q-171).
  it("EmergencyReason_NeverInTheUrlStorageOrTitle", async () => {
    const marker = "reasonmarker31";
    const requests = recordRequests();
    const bodies = recordGrants();
    const user = await openDialog(["Nurse"]);
    await chooseReason(user, "Other");
    await user.type(await screen.findByLabelText("Description"), `Called in by ${marker}`);

    await user.click(screen.getByRole("button", { name: "Open emergency access" }));

    await waitFor(() => expect(JSON.stringify(bodies)).toContain(marker)); // positive control (rule 4)
    expect(requests.filter((r) => r.includes(marker))).toEqual([]);
    expect(window.location.href).not.toContain(marker);
    expect(JSON.stringify({ ...localStorage })).not.toContain(marker);
    expect(JSON.stringify({ ...sessionStorage })).not.toContain(marker);
    expect(document.title).not.toContain(marker);
  });
});
