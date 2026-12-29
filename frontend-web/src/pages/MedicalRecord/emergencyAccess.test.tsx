import { describe, expect, it, vi } from "vitest";
import { act, screen, waitFor, within } from "@testing-library/react";
import { http, HttpResponse } from "msw";
import { message } from "antd";
import api from "../../api/AxiosConfig";
import { API, server } from "../../test/server";
import { inBrowserTimeZone, renderWithStore } from "../../test/render";
import type { HospitalRole } from "../../auth/keycloak";
import MedicalRecord from "./MedicalRecord";
import {
  choose,
  clickTwiceBeforeARender,
  fixClock,
  patient,
  problem,
  recordRequests,
  signedInAs,
  trackDispatches,
  writes,
  type User,
} from "../../test/appointmentTestKit";
import { actionNames, answerRecords, correction, findRecordRow, record, signed } from "../../test/medicalRecordTestKit";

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
const choosePatient = (user: User) => choose(user, "Patient", "Test Patient 31 (1985-05-20)");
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
    expect(await screen.findByText("Emergency access opened")).toBeInTheDocument();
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
    expect(await screen.findByText("Emergency access ended")).toBeInTheDocument();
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

/** A promise and the function that settles it, to hold an answer until the test lets it go. */
function gate() {
  let open!: () => void;
  const opened = new Promise<void>((resolve) => {
    open = resolve;
  });
  return { open, opened };
}

describe("the dialog shows a request on its way and allows another after a refusal @R-155 @R-062", () => {
  it("EmergencyDialog_WhileSending_ButtonIsBusy_AfterARefusal_SendsAgain", async () => {
    const first = gate();
    const holds = [first.opened, Promise.resolve()];
    const requests = recordRequests();
    const user = await openDialog();
    server.use(
      http.post(`${API}/EmergencyAccess`, async () => {
        await holds.shift();
        return problem(409, "Conflict", LIMIT);
      }),
    );
    await chooseReason(user, "Urgent consultation");
    const submit = screen.getByRole("button", { name: "Open emergency access" });

    await user.click(submit);
    expect(await within(submit).findByRole("img", { name: "loading" })).toBeInTheDocument(); // on its way
    first.open();
    expect(await screen.findByText(LIMIT)).toBeInTheDocument();
    expect(within(submit).queryByRole("img", { name: "loading" })).toBeNull(); // refused: no longer busy
    await user.click(submit);

    await waitFor(() => expect(writes(requests)).toHaveLength(2));
    expect(writes(requests)).toEqual(["POST /api/EmergencyAccess", "POST /api/EmergencyAccess"]);
  });
});

describe("closing the dialog sends nothing @R-153", () => {
  it("EmergencyDialog_Cancel_ClosesIt_AndSendsNothing", async () => {
    const requests = recordRequests();
    const user = await openDialog(); // open: the warning is shown (rule 4)

    await user.click(screen.getByRole("button", { name: "Close" }));

    await waitFor(() => expect(screen.queryByText(WARNING)).toBeNull());
    expect(screen.getByText(OUTSIDE)).toBeInTheDocument();
    expect(writes(requests)).toEqual([]);
  });
});

describe("a refused end keeps the access @R-153", () => {
  it("EndingEmergencyAccess_Api409_ShowsTheReason_AndKeepsTheRecords", async () => {
    server.use(
      http.post(`${API}/EmergencyAccess/:id/end`, () =>
        problem(409, "Conflict", "This emergency access has already ended"),
      ),
    );
    answerRecords({ list: [record(51)], me: { doctorId: 8 }, emergency: UNTIL_20 });
    const { user } = openAs(["Doctor"]);
    await choosePatient(user);
    await findRecordRow(51);

    await user.click(screen.getByRole("button", { name: "End emergency access" }));

    expect(await screen.findByText("This emergency access has already ended")).toBeInTheDocument();
    expect(await findRecordRow(51)).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "End emergency access" })).toBeInTheDocument();
    expect(screen.queryByText(OUTSIDE)).toBeNull();
  });
});

describe("if the access cannot be read, the API decides what the list holds @R-107", () => {
  it("MedicalRecordsPage_AccessStatusFails_ShowsTheReason_AndAsksForTheList", async () => {
    const requests = recordRequests();
    answerRecords({
      list: [record(51)],
      me: { doctorId: 8 },
      emergency: () => problem(503, "Service Unavailable", "The access could not be read"),
    });
    const { user } = openAs(["Doctor"]);
    await choosePatient(user);

    expect(await screen.findByText("The access could not be read")).toBeInTheDocument();
    expect(await findRecordRow(51)).toBeInTheDocument();
    expect(requests.filter((r) => r.startsWith("GET /api/MedicalRecord?"))).toEqual([
      "GET /api/MedicalRecord?patientId=31",
    ]);
  });
});

const PATIENT_32 = { ...patient, id: 32, lastName: "Patient 32", email: "test.32@hospital.test" };

/** Two patients to choose from, and the access to each as `answers` gives it. */
function answerTwoPatients(answers: Record<number, () => Promise<Response> | Response>) {
  server.use(
    http.get(`${API}/Patient`, () => HttpResponse.json([patient, PATIENT_32])),
    http.get(`${API}/EmergencyAccess/patient/:id`, ({ params }) => answers[Number(params.id)]()),
  );
}

describe("the access shown is always the chosen patient's @R-153", () => {
  it("ChoosingAnotherPatient_RemovesTheEarlierEmergencyBanner_BeforeTheNewAnswer", async () => {
    const never = gate();
    answerRecords({ list: [record(51)], me: { doctorId: 8 } });
    answerTwoPatients({
      31: () => HttpResponse.json(UNTIL_20),
      32: async () => {
        await never.opened; // patient 32's answer is still on its way
        return HttpResponse.json(NONE);
      },
    });
    const { user } = openAs(["Doctor"]);
    await choosePatient(user);
    await screen.findByText(/^Emergency access until .*, read only$/); // shown for patient 31 (rule 4)

    await choose(user, "Patient", "Test Patient 32 (1985-05-20)");

    await waitFor(() => expect(screen.queryByText(/^Emergency access until .*, read only$/)).toBeNull());
    expect(screen.queryByRole("button", { name: "End emergency access" })).toBeNull();
    never.open();
  });

  it("ChoosingAnotherPatient_ALateFailureForTheEarlierOne_IsDropped", async () => {
    const late = gate();
    const errors = vi.spyOn(message, "error");
    const gets = vi.spyOn(api, "get");
    const requests = recordRequests();
    answerRecords({ list: [record(51)], me: { doctorId: 8 } });
    answerTwoPatients({
      31: async () => {
        await late.opened;
        return problem(503, "Service Unavailable", "The access could not be read");
      },
      32: () => HttpResponse.json(NONE),
    });
    const { user } = openAs(["Doctor"]);
    await choosePatient(user);
    await choose(user, "Patient", "Test Patient 32 (1985-05-20)");
    expect(await screen.findByText(OUTSIDE)).toBeInTheDocument(); // patient 32's answer is shown

    late.open();
    const status31 = gets.mock.results[gets.mock.calls.findIndex(([url]) => url === "/EmergencyAccess/patient/31")];
    // Settles after the page's own handler of the same request has run (it was attached first).
    await expect(status31.value).rejects.toThrow("503");

    // The failure for patient 31 shows no error and does not turn patient 32's page into a list (positive control:
    // MedicalRecordsPage_AccessStatusFails_ShowsTheReason_AndAsksForTheList, where the failure is the chosen patient's).
    expect(errors).not.toHaveBeenCalled();
    expect(screen.getByText(OUTSIDE)).toBeInTheDocument();
    expect(requests.filter((r) => r.startsWith("GET /api/MedicalRecord?"))).toEqual([]);
  });

  it("ChoosingAnotherPatient_StopsTheEarlierAccessTimer", async () => {
    fixClock("2027-03-01T08:00:00Z");
    const timeouts = vi.spyOn(globalThis, "setTimeout");
    const clears = vi.spyOn(globalThis, "clearTimeout");
    answerRecords({ list: [record(51)], me: { doctorId: 8 } });
    answerTwoPatients({
      31: () => HttpResponse.json({ access: "Emergency", grantId: 9, endsAt: "2027-03-01T08:00:01.500Z" }),
      32: () => HttpResponse.json({ access: "CareTeam", grantId: null, endsAt: null }),
    });
    const { user } = openAs(["Doctor"]);
    await choosePatient(user);
    await screen.findByText(/^Emergency access until .*, read only$/);
    const index = timeouts.mock.calls.findIndex(([, delay]) => delay === 1500);
    const timer = timeouts.mock.results[index].value; // the wait for patient 31's end (rule 4: it was set)

    await choose(user, "Patient", "Test Patient 32 (1985-05-20)");

    // Assertion rule 1 exception: the timer is the behavior; a timer left running fires at an instant a test can only
    // wait for with a fixed sleep (rule 9), so the test asserts that it was stopped.
    await waitFor(() => expect(clears).toHaveBeenCalledWith(timer));
    expect(await findRecordRow(51)).toBeInTheDocument(); // patient 32's records, in the team
  });
});

describe("an administrator lists records only for a chosen patient @R-154", () => {
  it("MedicalRecordsPage_AdminBeforeChoosingAPatient_RequestsNoList", async () => {
    const requests = recordRequests();
    answerRecords({ list: [record(51)], me: {} });
    const settled = trackDispatches();
    const { user } = openAs(["Admin"]);
    await settled();
    expect(await screen.findByText("Choose a patient to see their medical records.")).toBeInTheDocument();
    expect(requests.filter((r) => r.startsWith("GET /api/MedicalRecord"))).toEqual([]);

    await choosePatient(user);

    // Positive control (rule 4): the same filter finds the request once a patient is chosen.
    await waitFor(() => expect(requests.filter((r) => r.startsWith("GET /api/MedicalRecord?"))).toHaveLength(1));
    expect(requests.filter((r) => r.startsWith("GET /api/MedicalRecord"))).toEqual([
      "GET /api/MedicalRecord?patientId=31",
    ]);
  });
});

const EMERGENCY_REQUESTS = "Open correction requests of this patient";
const REPORTED = "Reported by the patient, not confirmed";

/** GET correction-requests: patient 31's open request when the page names the patient, else the team's (none). */
function answerEmergencyRequests() {
  server.use(
    http.get(`${API}/MedicalRecord/correction-requests`, ({ request }) =>
      HttpResponse.json(
        new URL(request.url).searchParams.get("patientId") === "31"
          ? [correction(61, { text: "The allergy is to penicillin" })]
          : [],
      ),
    ),
  );
}

describe("under emergency access a doctor reads the patient's open correction requests @R-156 @R-151", () => {
  it("EmergencyDoctor_SeesThePatientsOpenRequests_LabelledAsNotConfirmed_WithoutDecisions", async () => {
    const requests = recordRequests();
    answerRecords({ list: [record(51)], me: { doctorId: 8 }, emergency: UNTIL_20 });
    answerEmergencyRequests();
    const { user } = openAs(["Doctor"]);
    await choosePatient(user);

    const section = await screen.findByRole("region", { name: EMERGENCY_REQUESTS });
    const item = within(section).getByRole("listitem", { name: "Correction request 61" });
    expect(within(item).getByText(REPORTED)).toBeInTheDocument();
    expect(within(item).getByText("The allergy is to penicillin")).toBeInTheDocument();
    // No decision on the request (R-151); the team's list of the same doctor offers them (corrections.test.tsx).
    expect(within(section).queryAllByRole("button")).toEqual([]);
    expect(requests).toContain("GET /api/MedicalRecord/correction-requests?patientId=31");
  });

  it("EmergencyNurse_AsksForNoCorrectionRequests", async () => {
    const requests = recordRequests();
    answerRecords({ list: [record(51)], me: { nurseId: 5 }, emergency: UNTIL_20 });
    answerEmergencyRequests();
    const settled = trackDispatches();
    const { user } = openAs(["Nurse"]);
    await choosePatient(user);
    await findRecordRow(51); // the nurse reads the records under the access (rule 4)
    await settled();

    expect(requests.filter((r) => r.includes("correction-requests"))).toEqual([]);
    expect(screen.queryByRole("region", { name: EMERGENCY_REQUESTS })).toBeNull();
  });

  it("EmergencyAccess_Ended_RemovesThePatientsCorrectionRequests", async () => {
    server.use(http.post(`${API}/EmergencyAccess/:id/end`, () => new HttpResponse(null, { status: 204 })));
    answerRecords({ list: [record(51)], me: { doctorId: 8 }, emergency: UNTIL_20 });
    answerEmergencyRequests();
    const { user } = openAs(["Doctor"]);
    await choosePatient(user);
    await screen.findByRole("region", { name: EMERGENCY_REQUESTS }); // shown while the access lasts (rule 4)

    await user.click(screen.getByRole("button", { name: "End emergency access" }));

    expect(await screen.findByText(OUTSIDE)).toBeInTheDocument();
    expect(screen.queryByRole("region", { name: EMERGENCY_REQUESTS })).toBeNull();
    expect(screen.queryByText("The allergy is to penicillin")).toBeNull();
  });

  it("InTheCareTeam_AsksForThePatientsRequestsOnlyAsTheTeam", async () => {
    const requests = recordRequests();
    answerRecords({ list: [record(51)], me: { doctorId: 8 } });
    answerEmergencyRequests();
    const settled = trackDispatches();
    const { user } = openAs(["Doctor"]);
    await choosePatient(user);
    await findRecordRow(51);
    await settled();

    // In the team the page asks for the team's list only (positive control: the first test names the patient).
    await waitFor(() => expect(requests.filter((r) => r.includes("correction-requests"))).toHaveLength(1));
    expect(requests.filter((r) => r.includes("correction-requests"))).toEqual([
      "GET /api/MedicalRecord/correction-requests",
    ]);
    expect(screen.queryByRole("region", { name: EMERGENCY_REQUESTS })).toBeNull();
  });
});

describe("the correction requests shown are always the chosen patient's @R-156", () => {
  it("ChoosingAnotherPatientUnderEmergencyAccess_ShowsNoRequestsOfTheEarlierOne", async () => {
    const held = gate();
    answerRecords({ list: [record(51)], me: { doctorId: 8 } });
    answerTwoPatients({
      31: () => HttpResponse.json(UNTIL_20),
      32: () => HttpResponse.json({ ...UNTIL_20, grantId: 10 }),
    });
    server.use(
      http.get(`${API}/MedicalRecord/correction-requests`, async ({ request }) => {
        const patient = new URL(request.url).searchParams.get("patientId");
        await (patient === "32" ? held.opened : Promise.resolve()); // patient 32's list is still on its way
        return HttpResponse.json(patient === "31" ? [correction(61, { text: "The allergy is to penicillin" })] : []);
      }),
    );
    const { user } = openAs(["Doctor"]);
    await choosePatient(user);
    expect(await screen.findByText("The allergy is to penicillin")).toBeInTheDocument(); // patient 31's (rule 4)

    await choose(user, "Patient", "Test Patient 32 (1985-05-20)");
    await screen.findByText(/^Emergency access until .*, read only$/); // patient 32's access is shown

    expect(screen.queryByText("The allergy is to penicillin")).toBeNull();
    expect(screen.queryByRole("region", { name: EMERGENCY_REQUESTS })).toBeNull();
    held.open();
  });

  it("BackToTheFirstPatient_ALateListOfTheSecond_IsDropped", async () => {
    const held = gate();
    const gets = vi.spyOn(api, "get");
    answerRecords({ list: [record(51)], me: { doctorId: 8 } });
    answerTwoPatients({
      31: () => HttpResponse.json(UNTIL_20),
      32: () => HttpResponse.json({ ...UNTIL_20, grantId: 10 }),
    });
    server.use(
      http.get(`${API}/MedicalRecord/correction-requests`, async ({ request }) => {
        const patient = new URL(request.url).searchParams.get("patientId");
        await (patient === "32" ? held.opened : Promise.resolve()); // patient 32's list arrives last
        return HttpResponse.json(patient === "31" ? [correction(61, { text: "The allergy is to penicillin" })] : []);
      }),
    );
    const { user } = openAs(["Doctor"]);
    await choosePatient(user);
    await screen.findByText("The allergy is to penicillin");
    await choose(user, "Patient", "Test Patient 32 (1985-05-20)");
    await screen.findByText(/^Emergency access until .*, read only$/);
    await choose(user, "Patient", "Test Patient 31 (1985-05-20)");
    expect(await screen.findByText("The allergy is to penicillin")).toBeInTheDocument(); // patient 31's again (rule 4)

    held.open();
    const late =
      gets.mock.results[
        gets.mock.calls.findIndex(([url]) => url === "/MedicalRecord/correction-requests?patientId=32")
      ];
    // Settled after the page's own handler of the same answer (attached first); act lets React render what it set.
    await act(async () => {
      await late.value;
    });

    expect(screen.getByText("The allergy is to penicillin")).toBeInTheDocument();
    expect(screen.getByRole("region", { name: EMERGENCY_REQUESTS })).toBeInTheDocument();
  });

  it("EmergencyDoctor_RequestsCannotBeRead_ShowsTheReason", async () => {
    answerRecords({ list: [record(51)], me: { doctorId: 8 }, emergency: UNTIL_20 });
    server.use(
      http.get(`${API}/MedicalRecord/correction-requests`, ({ request }) =>
        new URL(request.url).searchParams.has("patientId")
          ? problem(503, "Service Unavailable", "The requests could not be read")
          : HttpResponse.json([]),
      ),
    );
    const { user } = openAs(["Doctor"]);
    await choosePatient(user);

    expect(await screen.findByText("The requests could not be read")).toBeInTheDocument();
    expect(await findRecordRow(51)).toBeInTheDocument(); // the records stay (positive control, rule 4)
    expect(screen.queryByRole("region", { name: EMERGENCY_REQUESTS })).toBeNull();
  });
});
