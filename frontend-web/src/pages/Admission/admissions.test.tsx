import { beforeEach, describe, expect, it } from "vitest";
import { screen, waitFor, within } from "@testing-library/react";
import { http, HttpResponse } from "msw";
import { API, server } from "../../test/server";
import { inBrowserTimeZone, renderWithStore } from "../../test/render";
import type { HospitalRole } from "../../auth/keycloak";
import Admission from "./Admission";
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
import {
  answerAdmissions,
  answerWrites,
  moved,
  openOptions,
  rowActionNames,
  stay,
  stayDoctors,
  tableRows,
  type StayDto,
} from "../../test/admissionTestKit";
import { heldAnswer } from "../../test/nurseTestKit";
import { me, record, signed, type Links } from "../../test/medicalRecordTestKit";

// The Admissions page (BUSINESS_FLOWS F-22.18 … F-22.21, RISK_REGISTER R-166, Q-204 … Q-206). Expected values are
// literals (assertion rule 2). The clock is fixed at 2027-03-01T08:00:00Z and the browser is in Sarajevo (UTC+1).
const DOCTOR: Links = { doctorId: 7, departmentIds: [1] };
const NURSE: Links = { nurseId: 12, departmentIds: [1] };
const FIRST = "Test Patient 31 (1985-05-20), admitted 2027-02-28 10:00";
const NAMESAKE = "Test Patient 31 (1990-01-02), admitted 2027-02-27 08:30";
/** The open stay of the other patient called Test Patient 31. */
const namesakeStay = (over: Partial<StayDto> = {}) =>
  stay(602, { patientId: 32, admittedAt: "2027-02-27T07:30:00Z", ...over });
const DISCHARGED = { status: "Discharged", dischargedAt: "2027-03-01T07:00:00Z" } as const;
const REASON = "Synthetic reason of the correction";

const openAs = (role: HospitalRole) => {
  signedInAs([role]);
  return renderWithStore(<Admission />).user;
};
const press = async (user: User, name: string) => user.click(await screen.findByRole("button", { name }));
const dialog = () => screen.findByRole("dialog");
const submit = async (user: User, name: string) => user.click(within(await dialog()).getByRole("button", { name }));
/** Picks an option of the dropdown that is already open. */
const pick = async (user: User, option: string) => {
  const options = await screen.findAllByTitle(option);
  await user.click(options[options.length - 1]);
};
const dialogClosed = () => waitFor(() => expect(screen.queryByRole("dialog")).toBeNull());
const listRequests = (requests: string[]) => requests.filter((request) => request === "GET /api/Admission").length;
const names = async (...expected: string[]) => {
  await waitFor(() => expect(rowActionNames()).toEqual(expected));
};
/** The patients of the listed stays, in order. */
const listed = () => tableRows().map((cells) => cells[0]);
const shows = (...patients: string[]) => waitFor(() => expect(listed()).toEqual(patients));

beforeEach(() => fixClock());
const inSarajevo = (body: () => Promise<void>) => inBrowserTimeZone("Europe/Sarajevo", body);

describe("an action reaches the stay the user pressed @R-166", () => {
  it("Discharge_OfANamesakesStay_IsSentForTheClickedRow", async () => {
    await inSarajevo(async () => {
      answerAdmissions({ list: [[stay(601), namesakeStay()]], me: [DOCTOR], records: [] });
      const sent = answerWrites(namesakeStay(DISCHARGED));
      const user = openAs("Doctor");
      await press(user, `Discharge: ${NAMESAKE}`);

      const opened = await dialog();
      expect(within(opened).getByText("Discharge", { selector: ".ant-modal-title" })).toBeInTheDocument();
      expect(within(opened).getByText(`${NAMESAKE}, Test Department A`)).toBeInTheDocument();
      await submit(user, "Discharge");

      expect(
        await screen.findByText(
          "Patient discharged. The stay does not match the filters, so the list does not show it.",
        ),
      ).toBeInTheDocument();
      expect(sent).toEqual([{ path: "/api/Admission/602/discharge", body: {} }]);
      await dialogClosed();
    });
  });

  it("RowActions_HaveUniqueNames_AndAClosedDialogSendsNothing", async () => {
    await inSarajevo(async () => {
      answerAdmissions({ list: [[stay(601), namesakeStay()]], me: [DOCTOR] });
      const requests = recordRequests();
      const user = openAs("Doctor");
      await names(
        `Transfer: ${FIRST}`,
        `Change doctor: ${FIRST}`,
        `Discharge: ${FIRST}`,
        `Cancel admission: ${FIRST}`,
        `Transfer: ${NAMESAKE}`,
        `Change doctor: ${NAMESAKE}`,
        `Discharge: ${NAMESAKE}`,
        `Cancel admission: ${NAMESAKE}`,
      );
      await press(user, `Transfer: ${NAMESAKE}`);
      await dialog();
      await press(user, "Close");

      await dialogClosed();
      expect(writes(requests)).toEqual([]);
    });
  });

  it("CancelAdmission_IsSentOnlyAfterTheConfirmation", async () => {
    await inSarajevo(async () => {
      answerAdmissions({ list: [[stay(601, { admittedByMe: true })]], me: [NURSE] });
      const requests = recordRequests();
      const sent = answerWrites(stay(601, { status: "Cancelled" }));
      const user = openAs("Nurse");
      await press(user, `Cancel admission: ${FIRST}`);
      expect(
        within(await dialog()).getByText(
          "Cancel only an admission made by mistake. It ends the access to the medical records that this stay gave.",
        ),
      ).toBeInTheDocument();
      expect(writes(requests)).toEqual([]);

      await submit(user, "Cancel admission");

      expect(await screen.findByText(/^Admission cancelled\./)).toBeInTheDocument();
      expect(sent).toEqual([{ path: "/api/Admission/601/cancel", body: {} }]);
    });
  });
});

describe("staff admit a patient to their own department @R-157 @R-166", () => {
  it("Admit_OffersOwnDepartmentsAndTheirDoctors_SendsExactlyTheChosenValues", async () => {
    await inSarajevo(async () => {
      answerAdmissions({ list: [[]], me: [{ doctorId: 7, departmentIds: [1, 2] }] });
      const sent = answerWrites(stay(603, { patientId: 32, departmentId: 2 }));
      const user = openAs("Doctor");
      await press(user, "Admit a patient");
      expect(
        within(await dialog()).getByText(
          "The staff of the department will be able to read this patient's whole medical history.",
        ),
      ).toBeInTheDocument();

      await user.click(screen.getByLabelText("Patient"));
      expect(openOptions()).toEqual(["Test Patient 31 (1985-05-20)", "Test Patient 31 (1990-01-02)"]);
      await pick(user, "Test Patient 31 (1990-01-02)");
      expect(screen.queryByLabelText("Responsible doctor")).toBeNull(); // offered below, once the department is known
      await user.click(screen.getByLabelText("Department"));
      expect(openOptions()).toEqual(["Test Department A", "Test Department B"]);
      await pick(user, "Test Department B");
      await user.click(screen.getByLabelText("Responsible doctor"));
      expect(openOptions()).toEqual(["Test Doctor B"]);
      await pick(user, "Test Doctor B");
      await user.click(screen.getByLabelText("Type"));
      expect(openOptions()).toEqual(["Planned", "Emergency", "From another hospital"]);
      await pick(user, "From another hospital");
      await submit(user, "Admit");

      expect(await screen.findByText("Patient admitted.")).toBeInTheDocument();
      expect(sent).toEqual([
        {
          path: "/api/Admission",
          body: { patientId: 32, departmentId: 2, responsibleDoctorId: 8, type: "FromAnotherHospital" },
        },
      ]);
    });
  });

  // Taking no new appointments says nothing about a stay: the responsible doctor is any doctor of the department (Q-219).
  it("Admit_DoctorWhoTakesNoAppointments_IsStillOffered @R-055", async () => {
    answerAdmissions({ list: [[]], me: [{ doctorId: 7, departmentIds: [2] }] });
    server.use(
      http.get(`${API}/doctor`, () =>
        HttpResponse.json([
          { ...stayDoctors[2], acceptsAppointments: false },
          { ...stayDoctors[2], id: 11, lastName: "Doctor D" },
        ]),
      ),
    );
    const user = openAs("Doctor");
    await press(user, "Admit a patient");
    await dialog();

    await user.click(screen.getByLabelText("Department"));
    await pick(user, "Test Department B");
    await user.click(screen.getByLabelText("Responsible doctor"));

    expect(openOptions()).toEqual(["Test Doctor B", "Test Doctor D"]);
  });

  it("Admit_AsksTheOwnDepartmentsAgain_WhenTheDialogOpens", async () => {
    // Her assignment to Department B ended after the page was opened (Q-204).
    answerAdmissions({ list: [[]], me: [{ nurseId: 12, departmentIds: [1, 2] }, NURSE] });
    const user = openAs("Nurse");
    await press(user, "Admit a patient");
    await dialog();

    await user.click(screen.getByLabelText("Department"));

    expect(openOptions()).toEqual(["Test Department A"]);
  });

  it("Admit_WithoutAnyDepartmentMeanwhile_OpensNoDialogAndSaysWhy", async () => {
    answerAdmissions({ list: [[]], me: [NURSE, { nurseId: 12, departmentIds: [] }] });
    const user = openAs("Nurse");
    await press(user, "Admit a patient");

    expect(
      await screen.findByText("You are not assigned to a department. Ask an administrator to assign you."),
    ).toBeInTheDocument();
    expect(screen.queryByRole("dialog")).toBeNull();
    expect(screen.queryByRole("button", { name: "Admit a patient" })).toBeNull();
  });

  it("Admit_Empty_ShowsEveryRuleSendsNothing", async () => {
    answerAdmissions({ list: [[]], me: [DOCTOR] });
    const requests = recordRequests();
    const user = openAs("Doctor");
    await press(user, "Admit a patient");
    await submit(user, "Admit");

    for (const rule of ["Please choose the patient", "Please choose the department", "Please choose the type"])
      expect(await screen.findByText(rule)).toBeInTheDocument();
    await choose(user, "Department", "Test Department A");
    await submit(user, "Admit");
    expect(await screen.findByText("Please choose the responsible doctor")).toBeInTheDocument();
    expect(writes(requests)).toEqual([]);
  });
});

describe("a transfer names a department and a doctor of it @R-166", () => {
  it("Transfer_Dialog_SaysBeforeSendingWhoCorrectsAMistake", async () => {
    await inSarajevo(async () => {
      answerAdmissions({ list: [[stay(601)]], me: [DOCTOR] });
      const user = openAs("Doctor");

      await press(user, `Transfer: ${FIRST}`);

      expect(
        within(await dialog()).getByText(
          "After the transfer you can no longer change this stay. Only an administrator can correct a wrong transfer.",
        ),
      ).toBeInTheDocument();
    });
  });

  it("Transfer_AnotherDepartment_ClearsTheDoctor_SendsExactlyTheChosenValues", async () => {
    await inSarajevo(async () => {
      answerAdmissions({ list: [[stay(601)]], me: [DOCTOR] });
      const sent = answerWrites(stay(601, { departmentId: 3 }));
      const user = openAs("Doctor");
      await press(user, `Transfer: ${FIRST}`);
      await dialog();
      const form = (await dialog()).querySelector("form")!;
      await user.click(within(form).getByLabelText("Department"));
      // The stay's own department is no target.
      expect(openOptions()).toEqual(["Test Department B", "Test Department C", "Test Department Empty"]);
      await pick(user, "Test Department B");
      await choose(user, "Responsible doctor", "Test Doctor B");

      await choose(user, "Department", "Test Department Empty");
      await user.click(screen.getByLabelText("Responsible doctor"));
      expect(await screen.findByText("No doctors in this department")).toBeInTheDocument();
      await submit(user, "Transfer");
      // The doctor of the first choice is gone, so the form asks for one.
      expect(await screen.findByText("Please choose the responsible doctor")).toBeInTheDocument();
      expect(sent).toEqual([]);

      await choose(user, "Department", "Test Department C");
      await choose(user, "Responsible doctor", "Test Doctor C");
      await submit(user, "Transfer");

      expect(await screen.findByText("Patient transferred.")).toBeInTheDocument();
      expect(sent).toEqual([
        { path: "/api/Admission/601/transfer", body: { departmentId: 3, responsibleDoctorId: 9 } },
      ]);
    });
  });

  it("ChangeDoctor_OffersTheOtherDoctorsOfTheDepartment", async () => {
    await inSarajevo(async () => {
      answerAdmissions({ list: [[stay(601)]], me: [DOCTOR] });
      const sent = answerWrites(stay(601, { responsibleDoctorId: 10 }));
      const user = openAs("Doctor");
      await press(user, `Change doctor: ${FIRST}`);
      await user.click(await screen.findByLabelText("Responsible doctor"));
      expect(openOptions()).toEqual(["Test Colleague"]);
      await pick(user, "Test Colleague");

      await submit(user, "Change doctor");

      expect(await screen.findByText("Responsible doctor changed.")).toBeInTheDocument();
      expect(sent).toEqual([{ path: "/api/Admission/601/responsible-doctor", body: { responsibleDoctorId: 10 } }]);
    });
  });
});

describe("an administrator corrects the stay as it is stored now @R-163 @R-165 @R-166", () => {
  const inB = stay(601, { departmentId: 2, transfers: [moved] });
  const inC = stay(601, {
    departmentId: 3,
    transfers: [moved, { fromDepartmentId: 2, toDepartmentId: 3, transferredAt: "2027-03-01T06:00:00Z" }],
  });

  it("CorrectTransfer_AfterAnotherTransfer_NamesAndSendsTheDepartmentNow", async () => {
    await inSarajevo(async () => {
      answerAdmissions({ list: [[inB], [inC]] });
      const sent = answerWrites(inB);
      const user = openAs("Admin");
      await press(user, `Correct transfer: ${FIRST}`);
      const opened = await dialog();
      expect(within(opened).getByText(`${FIRST}, Test Department C`)).toBeInTheDocument();
      expect(
        within(opened).getByText(
          "The patient returns from Test Department C to Test Department B, under the doctor who was responsible before the transfer. Test Department C loses the access the transfer gave it.",
        ),
      ).toBeInTheDocument();
      expect(within(opened).getByText("Do not enter clinical information")).toBeInTheDocument();
      await user.type(screen.getByLabelText("Reason for the correction"), REASON);

      await submit(user, "Correct transfer");

      expect(await screen.findByText("Transfer corrected.")).toBeInTheDocument();
      expect(sent).toEqual([
        { path: "/api/Admission/601/correct-transfer", body: { departmentId: 3, reason: REASON } },
      ]);
    });
  });

  it("ReopenStay_SendsTheReason", async () => {
    await inSarajevo(async () => {
      // Another patient's stay is first in the list.
      answerAdmissions({ list: [[namesakeStay(), stay(601, DISCHARGED)]] });
      const sent = answerWrites(stay(601));
      const user = openAs("Admin");
      await choose(user, "Filter by status", "Discharged");
      await press(user, `Reopen stay: ${FIRST}`);
      expect(
        within(await dialog()).getByText("The discharge is taken back and the stay is open again."),
      ).toBeInTheDocument();
      await user.type(screen.getByLabelText("Reason for the correction"), REASON);

      await submit(user, "Reopen stay");

      expect(await screen.findByText(/^Stay reopened\./)).toBeInTheDocument();
      expect(sent).toEqual([{ path: "/api/Admission/601/correct-discharge", body: { reason: REASON } }]);
    });
  });

  const changed: { name: string; now: StayDto[] | (() => Response); text: string; shown: number }[] = [
    {
      name: "already corrected",
      now: [stay(601)],
      text: "This stay has changed meanwhile. The list shows it as it is now.",
      shown: 1,
    },
    { name: "gone", now: [], text: "This stay has changed meanwhile. The list shows it as it is now.", shown: 1 },
    {
      name: "not loaded",
      now: () => problem(500, "Internal Server Error", "Synthetic failure"),
      text: "Synthetic failure",
      shown: 2, // the message, and the reason in place of the list
    },
  ];
  it.each(changed)("Correction_WhenTheStayIs_$name _OpensNoDialogAndSaysWhy", async ({ now, text, shown }) => {
    await inSarajevo(async () => {
      answerAdmissions({ list: [[inB], now] });
      const settled = trackDispatches();
      const user = openAs("Admin");
      await press(user, `Correct transfer: ${FIRST}`);

      await screen.findAllByText(text);
      await settled();
      expect(screen.getAllByText(text)).toHaveLength(shown);
      expect(screen.queryByRole("dialog")).toBeNull();
    });
  });

  const reasons = [
    { name: "nothing", reason: "", rule: "Please give the reason" },
    { name: "only spaces", reason: " ".repeat(12), rule: "Please give the reason" },
    { name: "9 characters", reason: "a".repeat(9), rule: "The reason needs at least 10 characters" },
    { name: "501 characters", reason: "a".repeat(501), rule: "The reason can have at most 500 characters" },
    { name: "10 characters", reason: "a".repeat(10), rule: null },
    { name: "500 characters", reason: "a".repeat(500), rule: null },
  ];
  it.each(reasons)("CorrectionReason_Of_$name", async ({ reason, rule }) => {
    await inSarajevo(async () => {
      answerAdmissions({ list: [[inB]] });
      const sent = answerWrites(stay(601));
      const user = openAs("Admin");
      await press(user, `Correct transfer: ${FIRST}`);
      await user.click(await screen.findByLabelText("Reason for the correction"));
      await user.paste(reason);

      await submit(user, "Correct transfer");

      expect(await screen.findByText(rule ?? "Transfer corrected.")).toBeInTheDocument();
      expect(sent.map(({ body }) => body)).toEqual(rule ? [] : [{ departmentId: 2, reason }]);
    });
  });
});

describe("a doctor enters a transfer missed until after the discharge @R-060 @R-157 @R-160 @R-166 @R-168", () => {
  const LATE = `Enter a missed transfer: ${FIRST}`;
  const openDischarged = async () => {
    const user = openAs("Doctor");
    await choose(user, "Filter by status", "Discharged");
    return user;
  };

  it("LateTransfer_ShowsThePeriodAndTheAccess_SendsTheChosenValues", async () => {
    await inSarajevo(async () => {
      // The row is old: the discharge was entered again since, at 08:00 local.
      const old = stay(601, { ...DISCHARGED, dischargedAt: "2027-03-01T06:00:00Z" });
      answerAdmissions({ list: [[old], [stay(601, DISCHARGED)]], me: [DOCTOR] });
      const sent = answerWrites(stay(601, { ...DISCHARGED, departmentId: 3 }));
      const user = await openDischarged();
      await press(user, LATE);
      const opened = await dialog();
      expect(within(opened).getByText(`${FIRST}, Test Department A`)).toBeInTheDocument();
      for (const text of [
        "The stay stays discharged. Enter when the patient moved: after 2027-02-28 10:00 and before 2027-03-01 08:00.",
        "The staff of the chosen department will be able to read this patient's whole medical history.",
        "Only an administrator can correct a wrong transfer.",
      ])
        expect(within(opened).getByText(text)).toBeInTheDocument();
      await user.click(within(opened).getByLabelText("Department"));
      // The stay's own department is no target.
      expect(openOptions()).toEqual(["Test Department B", "Test Department C", "Test Department Empty"]);
      await pick(user, "Test Department C");
      await choose(user, "Responsible doctor", "Test Doctor C");
      await user.type(screen.getByLabelText("Date"), "2027-02-28");
      await user.type(screen.getByLabelText("Time"), "20:00");

      await submit(user, "Enter a missed transfer");

      expect(await screen.findByText("Missed transfer entered.")).toBeInTheDocument();
      expect(sent).toEqual([
        {
          path: "/api/Admission/601/transfer",
          body: { departmentId: 3, responsibleDoctorId: 9, transferredAt: "2027-02-28T20:00:00+01:00" },
        },
      ]);
    });
  });

  it("LateTransfer_OfAStayThatMoved_StartsThePeriodAtItsLastTransfer", async () => {
    await inSarajevo(async () => {
      const again = { fromDepartmentId: 2, toDepartmentId: 1, transferredAt: "2027-02-28T22:00:00Z" };
      answerAdmissions({ list: [[stay(601, { ...DISCHARGED, transfers: [moved, again] })]], me: [DOCTOR] });
      const user = await openDischarged();

      await press(user, LATE);

      expect(
        within(await dialog()).getByText(
          "The stay stays discharged. Enter when the patient moved: after 2027-02-28 23:00 and before 2027-03-01 08:00.",
        ),
      ).toBeInTheDocument();
    });
  });

  const CHANGED = "This stay has changed meanwhile. The list shows it as it is now.";
  const outdated: { name: string; now: StayDto[] | (() => Response); me: Links[]; text: string; shown: number }[] = [
    { name: "reopened", now: [stay(601)], me: [DOCTOR], text: CHANGED, shown: 1 },
    {
      name: "in another department",
      now: [stay(601, { ...DISCHARGED, departmentId: 2 })],
      me: [DOCTOR],
      text: CHANGED,
      shown: 1,
    },
    { name: "gone", now: [], me: [DOCTOR], text: CHANGED, shown: 1 },
    {
      name: "not loaded",
      now: () => problem(500, "Internal Server Error", "Synthetic failure"),
      me: [DOCTOR],
      text: "Synthetic failure",
      shown: 2, // the message, and the reason in place of the list
    },
    {
      name: "no longer in the caller department",
      now: [stay(601, DISCHARGED)],
      me: [DOCTOR, { doctorId: 7, departmentIds: [2] }],
      text: "You no longer work in the department of this stay, or did not admit the patient.",
      shown: 1,
    },
  ];
  it.each(outdated)(
    "LateTransfer_WhenTheStayIs_$name _OpensNoDialogAndSaysWhy",
    async ({ now, me: links, text, shown }) => {
      await inSarajevo(async () => {
        answerAdmissions({ list: [[stay(601, DISCHARGED)], now], me: links });
        const settled = trackDispatches();
        const user = await openDischarged();

        await press(user, LATE);

        await screen.findAllByText(text);
        await settled();
        expect(screen.getAllByText(text)).toHaveLength(shown);
        expect(screen.queryByRole("dialog")).toBeNull();
      });
    },
  );

  it.each<{ name: string; date?: string; time?: string; rules: string[] }>([
    { name: "neither", rules: ["Please enter the date", "Please enter the time"] },
    { name: "only the date", date: "2027-02-28", rules: ["Please enter the time"] },
    { name: "only the time", time: "20:00", rules: ["Please enter the date"] },
  ])("LateTransferTime_With_$name _IsAskedFor", async ({ date, time, rules }) => {
    await inSarajevo(async () => {
      answerAdmissions({ list: [[stay(601, DISCHARGED)]], me: [DOCTOR] });
      const sent = answerWrites(stay(601, DISCHARGED));
      const user = await openDischarged();
      await press(user, LATE);
      // DischargeTime_With_* finds "Leave both empty for now." in front of it.
      expect(within(await dialog()).getByText("Times are in Europe/Sarajevo.")).toBeInTheDocument();
      for (const label of ["Date", "Time"]) expect(screen.getByLabelText(label)).toBeRequired();
      await choose(user, "Department", "Test Department C");
      await choose(user, "Responsible doctor", "Test Doctor C");
      if (date) await user.type(screen.getByLabelText("Date"), date);
      if (time) await user.type(screen.getByLabelText("Time"), time);

      await submit(user, "Enter a missed transfer");

      await screen.findByText(rules[0]);
      expect(screen.getAllByText(/^Please /).map((message) => message.textContent)).toEqual(rules);
      expect(sent).toEqual([]);
    });
  });
});

describe("the time of an action is now or a whole local moment @R-060", () => {
  it.each<{ name: string; date?: string; time?: string; body?: object; rule?: string }>([
    { name: "neither", body: {} },
    {
      name: "both",
      date: "2027-03-01",
      time: "08:30",
      body: { dischargedAt: "2027-03-01T08:30:00+01:00" },
    },
    { name: "only the date", date: "2027-03-01", rule: "Please enter the time too, or leave both empty" },
    { name: "only the time", time: "08:30", rule: "Please enter the date too, or leave both empty" },
  ])("DischargeTime_With_$name", async ({ date, time, body, rule }) => {
    await inSarajevo(async () => {
      answerAdmissions({ list: [[stay(601)]], me: [DOCTOR], records: [] });
      const sent = answerWrites(stay(601, DISCHARGED));
      const user = openAs("Doctor");
      await press(user, `Discharge: ${FIRST}`);
      expect(await screen.findByText("Leave both empty for now. Times are in Europe/Sarajevo.")).toBeInTheDocument();
      for (const [label, value] of [
        ["Date", date],
        ["Time", time],
      ])
        if (value) await user.type(screen.getByLabelText(label!), value);

      await submit(user, "Discharge");

      expect(await screen.findByText(rule ?? /^Patient discharged\./)).toBeInTheDocument();
      expect(sent.map((request) => request.body)).toEqual(body ? [body] : []);
    });
  });

  it("DischargeTime_BothFieldsClearedAgain_RemovesTheMessage", async () => {
    await inSarajevo(async () => {
      answerAdmissions({ list: [[stay(601)]], me: [DOCTOR], records: [] });
      const user = openAs("Doctor");
      await press(user, `Discharge: ${FIRST}`);
      await dialog();
      await user.type(screen.getByLabelText("Date"), "2027-03-01");
      await user.type(screen.getByLabelText("Time"), "08:30");
      await user.clear(screen.getByLabelText("Time"));
      expect(await screen.findByText("Please enter the time too, or leave both empty")).toBeInTheDocument();

      await user.clear(screen.getByLabelText("Date"));

      await waitFor(() => expect(screen.queryByText("Please enter the time too, or leave both empty")).toBeNull());
    });
  });

  it("AdmitAndTransferTimes_AreSentWithTheUsersOffset", async () => {
    await inSarajevo(async () => {
      answerAdmissions({ list: [[stay(601)]], me: [DOCTOR] });
      const sent = answerWrites(stay(601));
      const user = openAs("Doctor");
      const enterTime = async () => {
        await user.type(screen.getByLabelText("Date"), "2027-03-01");
        await user.type(screen.getByLabelText("Time"), "08:30");
      };
      await press(user, "Admit a patient");
      await dialog();
      await choose(user, "Patient", "Test Patient 31 (1985-05-20)");
      await choose(user, "Department", "Test Department A");
      await choose(user, "Responsible doctor", "Test Doctor");
      await choose(user, "Type", "Planned");
      await enterTime();
      await submit(user, "Admit");
      await dialogClosed();

      await press(user, `Transfer: ${FIRST}`);
      await dialog();
      await choose(user, "Department", "Test Department B");
      await choose(user, "Responsible doctor", "Test Doctor B");
      await enterTime();
      await submit(user, "Transfer");
      await dialogClosed();

      expect(sent.map(({ body }) => body)).toEqual([
        {
          patientId: 31,
          departmentId: 1,
          responsibleDoctorId: 7,
          type: "Planned",
          admittedAt: "2027-03-01T08:30:00+01:00",
        },
        { departmentId: 2, responsibleDoctorId: 8, transferredAt: "2027-03-01T08:30:00+01:00" },
      ]);
    });
  });
});

describe("a refusal shows its reason, keeps the input and refreshes an outdated list @R-062 @R-166", () => {
  type Refusal = {
    action: string;
    role: HospitalRole;
    status: number;
    fill: (user: User) => Promise<void>;
    kept: [label: string, value: string] | null;
    stays?: StayDto;
    filter?: string;
    path: string;
    lists: number;
    done: string;
  };
  const time = async (user: User) => {
    await user.type(screen.getByLabelText("Date"), "2027-03-01");
    await user.type(screen.getByLabelText("Time"), "08:30");
  };
  const reason = (user: User) => user.type(screen.getByLabelText("Reason for the correction"), REASON);
  const cases: Refusal[] = [
    {
      action: "Transfer",
      role: "Doctor",
      status: 409,
      fill: async (user) => {
        await choose(user, "Department", "Test Department B");
        await choose(user, "Responsible doctor", "Test Doctor B");
        await time(user);
      },
      kept: ["Time", "08:30"],
      path: "transfer",
      lists: 2,
      done: "Patient transferred.",
    },
    {
      action: "Enter a missed transfer",
      role: "Doctor",
      status: 409,
      fill: async (user) => {
        await choose(user, "Department", "Test Department B");
        await choose(user, "Responsible doctor", "Test Doctor B");
        await time(user);
      },
      kept: ["Time", "08:30"],
      stays: stay(601, DISCHARGED),
      filter: "Discharged",
      path: "transfer",
      lists: 3, // loaded before its dialog opens too, as for a correction
      done: "Missed transfer entered.",
    },
    {
      action: "Change doctor",
      role: "Doctor",
      status: 403,
      fill: (user) => choose(user, "Responsible doctor", "Test Colleague"),
      kept: null,
      path: "responsible-doctor",
      lists: 2,
      done: "Responsible doctor changed.",
    },
    // A refused value is not an outdated page: nothing is loaded again.
    {
      action: "Discharge",
      role: "Doctor",
      status: 400,
      fill: time,
      kept: ["Time", "08:30"],
      path: "discharge",
      lists: 1,
      done: "Patient discharged.",
    },
    {
      action: "Cancel admission",
      role: "Doctor",
      status: 404,
      fill: async () => {},
      kept: null,
      path: "cancel",
      lists: 2,
      done: "Admission cancelled.",
    },
    {
      action: "Correct transfer",
      role: "Admin",
      status: 409,
      fill: reason,
      kept: ["Reason for the correction", REASON],
      stays: stay(601, { departmentId: 2, transfers: [moved] }),
      path: "correct-transfer",
      lists: 3,
      done: "Transfer corrected.", // the correction loads the list before its dialog opens too
    },
  ];

  it.each(cases)("$action _Refused($status)_CanBeRepeated", async (refusal) => {
    await inSarajevo(async () => {
      const row = refusal.stays ?? stay(601);
      answerAdmissions({ list: [[row]], me: refusal.role === "Admin" ? undefined : [DOCTOR], records: [] });
      const requests = recordRequests();
      const sent = answerWrites(() => problem(refusal.status, "Refused", "Synthetic refusal"), row);
      const user = openAs(refusal.role);
      if (refusal.filter) await choose(user, "Filter by status", refusal.filter);
      await press(user, `${refusal.action}: ${FIRST}`);
      await dialog();
      await refusal.fill(user);

      await submit(user, refusal.action);

      expect(await screen.findByText("Synthetic refusal")).toBeInTheDocument();
      await waitFor(() => expect(listRequests(requests)).toBe(refusal.lists));
      expect(screen.queryByText(refusal.done)).toBeNull();
      // An administrator has no departments to ask about.
      expect(requests.includes("GET /api/User/me")).toBe(refusal.role !== "Admin");
      expect(await dialog()).toBeInTheDocument();
      expect(refusal.kept && (screen.getByLabelText(refusal.kept[0]) as HTMLInputElement).value).toBe(
        refusal.kept && refusal.kept[1],
      );

      await submit(user, refusal.action);

      expect(await screen.findByText(refusal.done)).toBeInTheDocument(); // positive control of its absence above
      await dialogClosed();
      expect(sent.map(({ path }) => path)).toEqual(Array(2).fill(`/api/Admission/601/${refusal.path}`));
      expect(sent[1].body).toEqual(sent[0].body);
    });
  });

  it("Admit_Refused_KeepsTheInput", async () => {
    answerAdmissions({ list: [[]], me: [DOCTOR] });
    const sent = answerWrites(() => problem(409, "Conflict", "Synthetic refusal"), stay(603));
    const user = openAs("Doctor");
    await press(user, "Admit a patient");
    await dialog();
    await choose(user, "Patient", "Test Patient 31 (1985-05-20)");
    await choose(user, "Department", "Test Department A");
    await choose(user, "Responsible doctor", "Test Doctor");
    await choose(user, "Type", "Emergency");
    await submit(user, "Admit");
    expect(await screen.findByText("Synthetic refusal")).toBeInTheDocument();
    expect(screen.queryByText("Patient admitted.")).toBeNull();

    await submit(user, "Admit");

    expect(await screen.findByText("Patient admitted.")).toBeInTheDocument();
    await dialogClosed();
    const body = { patientId: 31, departmentId: 1, responsibleDoctorId: 7, type: "Emergency" };
    expect(sent.map((request) => request.body)).toEqual([body, body]);
  });
});

describe("an assignment that ends while the page is open ends its actions @R-157 @R-163", () => {
  const NOWHERE: Links = { nurseId: 12, departmentIds: [] };
  const own = stay(601, { admittedByMe: true });

  it("Action_AfterTheAssignmentEnded_OpensNoDialogAndIsGone", async () => {
    await inSarajevo(async () => {
      answerAdmissions({ list: [[own]], me: [NURSE, NOWHERE] });
      const user = openAs("Nurse");
      await press(user, `Cancel admission: ${FIRST}`);

      expect(
        await screen.findByText("You no longer work in the department of this stay, or did not admit the patient."),
      ).toBeInTheDocument();
      expect(screen.queryByRole("dialog")).toBeNull();
      await names();
    });
  });

  it("Action_RefusedBecauseTheAssignmentEnded_IsGoneFromTheRow", async () => {
    await inSarajevo(async () => {
      // It ended between the opening of the dialog and the click in it.
      answerAdmissions({ list: [[own]], me: [NURSE, NURSE, NOWHERE] });
      answerWrites(() => problem(403, "Forbidden", "Synthetic refusal"));
      const user = openAs("Nurse");
      await press(user, `Cancel admission: ${FIRST}`);
      await submit(user, "Cancel admission");
      expect(await screen.findByText("Synthetic refusal")).toBeInTheDocument();

      await press(user, "Close");

      await dialogClosed();
      await shows("Test Patient 31 (1985-05-20)");
      await names();
    });
  });

  it("Action_WhenTheDepartmentsCannotBeAsked_OpensNoDialogAndSaysWhy", async () => {
    await inSarajevo(async () => {
      answerAdmissions({ list: [[own]], me: [NURSE] });
      const user = openAs("Nurse");
      const button = await screen.findByRole("button", { name: `Cancel admission: ${FIRST}` });
      server.use(http.get(`${API}/User/me`, () => problem(500, "Internal Server Error", "Synthetic failure")));
      await user.click(button);

      expect(await screen.findByText("Synthetic failure")).toBeInTheDocument();
      expect(screen.queryByRole("dialog")).toBeNull();
    });
  });
});

describe("the caller's departments are asked again and may not answer @R-157 @R-064", () => {
  const failing = () =>
    server.use(http.get(`${API}/User/me`, () => problem(500, "Internal Server Error", "Synthetic failure")));

  it("Admit_WhenTheDepartmentsCannotBeAsked_OpensNoDialogAndSaysWhy", async () => {
    answerAdmissions({ list: [[]], me: [NURSE] });
    const user = openAs("Nurse");
    const button = await screen.findByRole("button", { name: "Admit a patient" });
    failing();

    await user.click(button);

    expect(await screen.findByText("Synthetic failure")).toBeInTheDocument();
    expect(screen.queryByRole("dialog")).toBeNull();
  });

  it("Action_RefusedAndTheDepartmentsCannotBeAsked_SaysSo", async () => {
    await inSarajevo(async () => {
      answerAdmissions({ list: [[stay(601)]], me: [DOCTOR] });
      answerWrites(() => problem(409, "Conflict", "Synthetic refusal"));
      const user = openAs("Doctor");
      await press(user, `Cancel admission: ${FIRST}`);
      await dialog();
      failing();

      await submit(user, "Cancel admission");

      expect(
        await screen.findByText("Your departments could not be loaded, so you can only read the stays."),
      ).toBeInTheDocument();
    });
  });
});

describe("a late answer never closes another dialog @R-166", () => {
  it("Success_OfAClosedDialog_KeepsTheDialogOpenedSince", async () => {
    await inSarajevo(async () => {
      answerAdmissions({ list: [[stay(601), namesakeStay()]], me: [DOCTOR], records: [] });
      const saved = heldAnswer(() => HttpResponse.json(stay(601, DISCHARGED)));
      const requests = recordRequests();
      server.use(http.post(`${API}/Admission/601/discharge`, saved.held));
      const user = openAs("Doctor");
      await press(user, `Discharge: ${FIRST}`);
      await submit(user, "Discharge");
      await waitFor(() => expect(writes(requests)).toEqual(["POST /api/Admission/601/discharge"]));
      await press(user, "Close");
      await dialogClosed();
      await press(user, `Discharge: ${NAMESAKE}`);
      await user.type(within(await dialog()).getByLabelText("Time"), "08:30");

      saved.release();

      expect(await screen.findByText(/^Patient discharged\./)).toBeInTheDocument();
      expect(within(await dialog()).getByText(`${NAMESAKE}, Test Department A`)).toBeInTheDocument();
      expect(screen.getByLabelText("Time")).toHaveValue("08:30");
    });
  });
});

describe("one action sends one request and a late list never wins @R-122 @R-064", () => {
  it("Discharge_DoubleClick_SendsOneRequest", async () => {
    await inSarajevo(async () => {
      answerAdmissions({ list: [[stay(601)]], me: [DOCTOR], records: [] });
      let arrived!: () => void;
      const firstSaveSent = new Promise<void>((resolve) => {
        arrived = resolve;
      });
      const { held, release } = heldAnswer(() => HttpResponse.json(stay(601, DISCHARGED)));
      const requests = recordRequests();
      server.use(
        http.post(`${API}/Admission/601/discharge`, () => {
          arrived();
          return held();
        }),
      );
      const user = openAs("Doctor");
      await press(user, `Discharge: ${FIRST}`);
      const button = within(await dialog()).getByRole("button", { name: "Discharge" });

      await clickTwiceBeforeARender(button, firstSaveSent, "The discharge");
      await waitFor(() => expect(button).toHaveClass("ant-btn-loading"));
      release();

      await dialogClosed();
      expect(writes(requests)).toEqual(["POST /api/Admission/601/discharge"]);
    });
  });

  const lateAnswers = [
    { name: "a list", answer: () => HttpResponse.json([stay(601)]) },
    { name: "a failure", answer: () => problem(500, "Internal Server Error", "Synthetic failure") },
  ];
  it.each(lateAnswers)("List_OlderAnswerArrivingLast_IsDropped ($name)", async ({ answer }) => {
    await inSarajevo(async () => {
      const older = heldAnswer(answer);
      answerAdmissions({ list: [[stay(601)], older.held, [namesakeStay()]], me: [DOCTOR], records: [] });
      answerWrites(stay(601, DISCHARGED), stay(603));
      const requests = recordRequests();
      const settled = trackDispatches();
      const user = openAs("Doctor");
      // The discharge and the admission each load the list again; the answer after the discharge is held back.
      await press(user, `Discharge: ${FIRST}`);
      await submit(user, "Discharge");
      await waitFor(() => expect(listRequests(requests)).toBe(2));
      await dialogClosed();
      await press(user, "Admit a patient");
      await dialog();
      await choose(user, "Patient", "Test Patient 31 (1985-05-20)");
      await choose(user, "Department", "Test Department A");
      await choose(user, "Responsible doctor", "Test Doctor");
      await choose(user, "Type", "Planned");
      await submit(user, "Admit");
      await shows("Test Patient 31 (1990-01-02)");

      older.release();
      await settled();

      expect(screen.queryByText("The stays could not be loaded.")).toBeNull();
      expect(listed()).toEqual(["Test Patient 31 (1990-01-02)"]);
    });
  });
});

describe("a discharge warns about unsigned drafts on this stay and never blocks @R-140 @R-161", () => {
  const onStay = { appointmentId: null, admissionId: 601 };
  const DRAFT = record(1, onStay);

  const dialogs = [
    {
      name: "one draft",
      records: [
        DRAFT,
        signed(2, onStay),
        record(3, { appointmentId: null, admissionId: 602 }),
        record(4, { appointmentId: 601 }),
      ],
      text: "1 medical record on this stay is not signed yet. You can still discharge the patient.",
    },
    {
      name: "two drafts",
      records: [DRAFT, record(2, { ...onStay, doctorId: 10 })],
      text: "2 medical records on this stay are not signed yet. You can still discharge the patient.",
    },
    {
      name: "unknown drafts",
      records: () => problem(500, "Internal Server Error", "Synthetic failure"),
      text: "Could not check for unsigned drafts. You can still discharge the patient.",
    },
  ];
  it.each(dialogs)("DischargeDialog_With_$name _WarnsAndDischarges", async ({ records, text }) => {
    await inSarajevo(async () => {
      answerAdmissions({ list: [[stay(601)]], me: [DOCTOR], records });
      const requests = recordRequests();
      const sent = answerWrites(stay(601, DISCHARGED));
      const user = openAs("Doctor");
      const button = await screen.findByRole("button", { name: `Discharge: ${FIRST}` });
      const recordReads = () => requests.filter((request) => request.startsWith("GET /api/MedicalRecord"));
      // Clinical content is read only when a discharge needs it.
      expect(recordReads()).toEqual([]);
      await user.click(button);

      expect(await screen.findByText(text)).toBeInTheDocument();
      expect(recordReads()).toEqual(["GET /api/MedicalRecord?patientId=31"]);
      expect(document.body.textContent).not.toContain("Synthetic diagnosis");
      await submit(user, "Discharge");

      expect(await screen.findByText(/^Patient discharged\./)).toBeInTheDocument();
      expect(sent).toHaveLength(1);
    });
  });

  it("DischargeDialog_WithoutADraftOnThisStay_DoesNotWarn", async () => {
    await inSarajevo(async () => {
      const read = heldAnswer(() => HttpResponse.json([signed(2, onStay)]));
      answerAdmissions({ list: [[stay(601)]], me: [DOCTOR] });
      const requests = recordRequests();
      server.use(http.get(`${API}/MedicalRecord`, read.held));
      const save = heldAnswer(() => HttpResponse.json(stay(601, DISCHARGED)));
      server.use(http.post(`${API}/Admission/601/discharge`, save.held));
      const user = openAs("Doctor");
      await press(user, `Discharge: ${FIRST}`);
      await waitFor(() => expect(requests).toContain("GET /api/MedicalRecord?patientId=31"));
      expect(
        within(await dialog())
          .getAllByRole("alert")
          .map((alert) => alert.textContent),
      ).toEqual(["Checking for unsigned medical records…"]);
      read.release();
      await waitFor(() => expect(screen.queryByText("Checking for unsigned medical records…")).toBeNull());
      await submit(user, "Discharge");
      await waitFor(() => expect(writes(requests)).toEqual(["POST /api/Admission/601/discharge"]));

      // The records were answered before the discharge was sent, and its answer is held, so the dialog is still open.
      // Positive control: the rows above find these texts in the same dialog (rule 4).
      expect(await dialog()).toBeInTheDocument();
      expect(screen.queryByText(/not signed yet|unsigned drafts/)).toBeNull();
      save.release();
      await dialogClosed();
    });
  });

  it("DischargeDialog_OpenedForTwoStaysQuickly_NeverShowsTheOtherStaysDrafts", async () => {
    await inSarajevo(async () => {
      answerAdmissions({ list: [[stay(601), namesakeStay()]], me: [DOCTOR] });
      const read = heldAnswer(() => HttpResponse.json([]));
      server.use(
        http.get(`${API}/MedicalRecord`, ({ request }) =>
          new URL(request.url).searchParams.get("patientId") === "31" ? HttpResponse.json([DRAFT]) : read.held(),
        ),
      );
      const user = openAs("Doctor");
      const [first, second] = await Promise.all(
        [FIRST, NAMESAKE].map((name) => screen.findByRole("button", { name: `Discharge: ${name}` })),
      );
      // Both buttons are pressed before the departments are answered, so the second dialog replaces the first.
      const asked = [DOCTOR, DOCTOR].map((links) => heldAnswer(() => HttpResponse.json(me(links))));
      const waiting = [...asked];
      server.use(http.get(`${API}/User/me`, () => waiting.shift()!.held()));
      await user.click(first);
      await waitFor(() => expect(waiting).toHaveLength(1));
      await user.click(second);
      await waitFor(() => expect(waiting).toHaveLength(0));
      asked[0].release();
      expect(await screen.findByText(/^1 medical record on this stay is not signed yet/)).toBeInTheDocument();

      asked[1].release();

      expect(await screen.findByText(`${NAMESAKE}, Test Department A`)).toBeInTheDocument();
      expect(await screen.findByText("Checking for unsigned medical records…")).toBeInTheDocument();
      expect(screen.queryByText(/not signed yet/)).toBeNull();
      read.release();
      await waitFor(() => expect(within(screen.getByRole("dialog")).queryByRole("alert")).toBeNull());
    });
  });
});

describe("the page offers each caller only what the API allows @R-067 @R-157", () => {
  it("RowActions_FollowTheRoleTheDepartmentAndWhoAdmitted", async () => {
    await inSarajevo(async () => {
      const elsewhere = namesakeStay({ departmentId: 2, transfers: [moved], admittedByMe: true });
      answerAdmissions({ list: [[stay(601, { admittedByMe: true }), elsewhere]], me: [NURSE] });
      openAs("Nurse");
      await names(`Cancel admission: ${FIRST}`);
      expect(screen.getByRole("button", { name: "Admit a patient" })).toBeInTheDocument();
    });
  });

  it("Admin_CorrectsOnly_AndIsNotAskedForLinks", async () => {
    await inSarajevo(async () => {
      answerAdmissions({ list: [[stay(601), namesakeStay({ departmentId: 2, transfers: [moved] })]] });
      const requests = recordRequests();
      openAs("Admin");

      await names(`Correct transfer: ${NAMESAKE}`);
      expect(screen.queryByRole("button", { name: "Admit a patient" })).toBeNull();
      expect(requests).not.toContain("GET /api/User/me");
    });
  });

  it.each<{ name: string; role: HospitalRole; me: Links; text: string }>([
    {
      name: "doctor without a link",
      role: "Doctor",
      me: {},
      text: "Your account is not linked to a doctor profile. Ask an administrator to link it.",
    },
    {
      name: "nurse without a link",
      role: "Nurse",
      me: {},
      text: "Your account is not linked to a nurse profile. Ask an administrator to link it.",
    },
    {
      name: "nurse without a department",
      role: "Nurse",
      me: { nurseId: 12 },
      text: "You are not assigned to a department. Ask an administrator to assign you.",
    },
  ])("Staff_$name _ReadsTheListOnly", async ({ role, me, text }) => {
    answerAdmissions({ list: [[stay(601, { admittedByMe: true })]], me: [me] });
    openAs(role);

    expect(await screen.findByText(text)).toBeInTheDocument();
    await shows("Test Patient 31 (1985-05-20)");
    expect(rowActionNames()).toEqual([]);
    expect(screen.queryByRole("button", { name: "Admit a patient" })).toBeNull();
  });

  const loaded = [
    { role: "Doctor" as const, links: DOCTOR, before: 1 },
    { role: "Nurse" as const, links: NURSE, before: 1 },
    { role: "Admin" as const, links: {}, before: 1 },
    { role: "Patient" as const, links: { patientId: 31 }, before: 0 },
  ];
  it.each(loaded)("Page_WhileAndAfterTheLinksLoad_ShowsNoNotice ($role)", async ({ role, links, before }) => {
    const asked = heldAnswer(() => HttpResponse.json(me(links)));
    answerAdmissions({ list: [[stay(601)]] });
    server.use(http.get(`${API}/User/me`, asked.held));
    openAs(role);
    // Positive control (rule 4): the tests around this one find the notices as alerts on the same page.
    await screen.findByRole("columnheader", { name: "Patient" });
    await waitFor(() => expect(tableRows()).toHaveLength(before));
    expect(screen.queryAllByRole("alert")).toEqual([]);

    asked.release();

    await waitFor(() => expect(tableRows()).toHaveLength(1));
    if (role === "Doctor" || role === "Nurse") await screen.findByRole("button", { name: "Admit a patient" });
    expect(screen.queryAllByRole("alert")).toEqual([]);
  });

  it("Staff_OwnDepartmentsCannotBeLoaded_ReadsTheListOnlyAndSaysSo", async () => {
    answerAdmissions({ list: [[stay(601)]] });
    server.use(http.get(`${API}/User/me`, () => problem(500, "Internal Server Error", "Synthetic failure")));
    openAs("Doctor");

    expect(
      await screen.findByText("Your departments could not be loaded, so you can only read the stays."),
    ).toBeInTheDocument();
    expect(await screen.findByText("Synthetic failure")).toBeInTheDocument();
    await shows("Test Patient 31 (1985-05-20)");
    expect(rowActionNames()).toEqual([]);
  });
});

describe("a patient sees only their own stays, without any action @R-067 @R-101", () => {
  it("Patient_SeesEveryOwnStay_AndAsksOnlyForOwnData", async () => {
    await inSarajevo(async () => {
      answerAdmissions({ list: [[stay(601), stay(600, DISCHARGED)]], me: [{ patientId: 31 }] });
      const requests = recordRequests();
      openAs("Patient");

      await waitFor(() => expect(tableRows().map((cells) => cells[4])).toEqual(["Open", "Discharged"]));
      expect([...requests].sort()).toEqual(["GET /api/Admission", "GET /api/Department", "GET /api/User/me"]);
      expect(screen.getAllByRole("columnheader").map((header) => header.textContent)).toEqual([
        "Patient",
        "Type",
        "Department",
        "Responsible doctor",
        "Status",
        "Admitted",
        "Discharged",
        "Transfers",
      ]);
      // Positive control: staff get buttons and filters in the tests around this one (rule 4).
      expect(within(document.body).queryAllByRole("button")).toEqual([]);
      expect(within(document.body).queryAllByRole("combobox")).toEqual([]);
    });
  });

  it("Patient_WithoutALink_SeesTheExplanationAndAsksForNoStay", async () => {
    answerAdmissions({ list: [[stay(601)]], me: [{}] });
    const requests = recordRequests();
    const settled = trackDispatches();
    openAs("Patient");

    expect(
      await screen.findByText("Your account is not linked to a patient record yet. Ask the clinic to link it."),
    ).toBeInTheDocument();
    await settled();
    expect(listRequests(requests)).toBe(0);
  });

  it("Patient_LinkCannotBeLoaded_SaysTheStaysCouldNotBeLoaded", async () => {
    answerAdmissions({ list: [[stay(601)]] });
    server.use(http.get(`${API}/User/me`, () => problem(500, "Internal Server Error", "Synthetic failure")));
    openAs("Patient");

    expect(await screen.findByText("The stays could not be loaded.")).toBeInTheDocument();
    expect(await screen.findByText("Synthetic failure")).toBeInTheDocument();
    expect(screen.queryByText("No stays")).toBeNull();
    expect(screen.queryByText("Your departments could not be loaded, so you can only read the stays.")).toBeNull();
  });
});

describe("the list shows every stay as it is @R-064 @R-065", () => {
  const all = [
    stay(601, {
      departmentId: 3,
      responsibleDoctorName: "Test Doctor C",
      type: "FromAnotherHospital",
      transfers: [moved, { fromDepartmentId: 2, toDepartmentId: 3, transferredAt: "2027-03-01T06:00:00Z" }],
    }),
    namesakeStay({ ...DISCHARGED, type: "Emergency" }),
    stay(603, { patientId: 99, patientName: "Test Archived", departmentId: 9, status: "Cancelled" }),
  ];

  it("List_ShowsEveryField_WithTimesInTheUsersZone", async () => {
    await inSarajevo(async () => {
      answerAdmissions({ list: [all] });
      const user = openAs("Admin");
      await shows("Test Patient 31 (1985-05-20)");
      // The open stays come first; without the filter every stay is listed (Q-206).
      await user.click(screen.getByLabelText("Filter by status"));
      expect(openOptions()).toEqual(["Open", "Discharged", "Cancelled"]);
      await user.click(document.querySelector(".ant-select-clear")!);

      await waitFor(() =>
        expect(tableRows()).toEqual([
          [
            "Test Patient 31 (1985-05-20)",
            "From another hospital",
            "Test Department C",
            "Test Doctor C",
            "Open",
            "2027-02-28 10:00",
            "",
            "2027-02-28 22:00 Test Department A → Test Department B2027-03-01 07:00 Test Department B → Test Department C",
          ],
          [
            "Test Patient 31 (1990-01-02)",
            "Emergency",
            "Test Department A",
            "Test Doctor",
            "Discharged",
            "2027-02-27 08:30",
            "2027-03-01 08:00",
            "",
          ],
          ["Test Archived", "Planned", "Unknown department", "Test Doctor", "Cancelled", "2027-02-28 10:00", "", ""],
        ]),
      );
    });
  });

  it("Filters_ByStatusDepartmentAndPatient_NarrowTheList", async () => {
    answerAdmissions({ list: [[stay(601), namesakeStay({ departmentId: 2 }), stay(603, DISCHARGED)]] });
    const user = openAs("Admin");
    await shows("Test Patient 31 (1985-05-20)", "Test Patient 31 (1990-01-02)");

    await choose(user, "Filter by department", "Test Department B");
    await shows("Test Patient 31 (1990-01-02)");
    await choose(user, "Filter by patient", "Test Patient 31 (1985-05-20)");
    await shows();
    expect(screen.getByText("No stays")).toBeInTheDocument();
    await choose(user, "Filter by department", "Test Department A");
    await shows("Test Patient 31 (1985-05-20)");
    expect(tableRows()[0][4]).toBe("Open");
    await choose(user, "Filter by status", "Discharged");
    await waitFor(() => expect(tableRows().map((cells) => cells[4])).toEqual(["Discharged"]));
  });

  it("List_CannotBeLoaded_SaysSoInsteadOfNoStays", async () => {
    const answer = heldAnswer(() => problem(500, "Internal Server Error", "Synthetic failure"));
    answerAdmissions({ list: [answer.held] });
    const requests = recordRequests();
    openAs("Admin");
    await waitFor(() => expect(listRequests(requests)).toBe(1));
    expect(document.querySelector("[aria-busy='true']")).not.toBeNull();
    answer.release();

    expect(await screen.findByText("The stays could not be loaded.")).toBeInTheDocument();
    expect(screen.getByText("Synthetic failure")).toBeInTheDocument();
    expect(screen.queryByText("No stays")).toBeNull();
  });

  it("List_DepartmentsCannotBeLoaded_SaysSoAndStillOffersReopening", async () => {
    await inSarajevo(async () => {
      answerAdmissions({ list: [[stay(601, DISCHARGED)]] });
      server.use(http.get(`${API}/Department`, () => problem(500, "Internal Server Error", "Synthetic failure")));
      const user = openAs("Admin");
      await choose(user, "Filter by status", "Discharged");

      await waitFor(() => expect(tableRows().map((cells) => cells[2])).toEqual(["Department unavailable"]));
      // Only a deleted department ends the correction, not one whose name could not be loaded.
      await names(`Reopen stay: ${FIRST}`);
    });
  });

  it("List_StayOfADeletedDepartment_OffersNoReopening", async () => {
    await inSarajevo(async () => {
      answerAdmissions({ list: [[stay(601, { ...DISCHARGED, departmentId: 9 }), namesakeStay(DISCHARGED)]] });
      const user = openAs("Admin");
      await choose(user, "Filter by status", "Discharged");

      await names(`Reopen stay: ${NAMESAKE}`);
    });
  });
});

describe("names and reasons stay inside the page @R-090", () => {
  it("AdmissionsPage_KeepsNamesAndReasonsOutOfUrlTitleAndStorage", async () => {
    await inSarajevo(async () => {
      answerAdmissions({ list: [[stay(601, { departmentId: 2, transfers: [moved] })]] });
      const user = openAs("Admin");
      await choose(user, "Filter by patient", "Test Patient 31 (1985-05-20)");
      await press(user, `Correct transfer: ${FIRST}`);
      await user.type(await screen.findByLabelText("Reason for the correction"), REASON);

      // Positive control: the reason is on the page, so its absence below could have failed (rule 4).
      expect(screen.getByLabelText("Reason for the correction")).toHaveValue(REASON);
      const stored = [localStorage, sessionStorage]
        .flatMap((storage) => Object.keys(storage).map((key) => storage.getItem(key)))
        .join(" ");
      for (const place of [window.location.href, document.title, stored])
        expect([place.includes("Synthetic reason"), place.includes("Test Patient")]).toEqual([false, false]);
    });
  });
});
