import { describe, expect, it } from "vitest";
import { screen, waitFor, within } from "@testing-library/react";
import { http, HttpResponse } from "msw";
import { API, server } from "../../test/server";
import { inBrowserTimeZone, renderWithStore } from "../../test/render";
import type { HospitalRole } from "../../auth/keycloak";
import MedicalRecord from "./MedicalRecord";
import {
  appointment,
  choose,
  clickTwiceBeforeARender,
  patient,
  fixClock,
  problem,
  recordRequests,
  signedInAs,
  trackDispatches,
  writes,
  type User,
} from "../../test/appointmentTestKit";
import {
  actionNames,
  answerRecords,
  findRecordRow,
  NO_VITALS,
  record,
  recordListQueries,
  signed,
  type RecordDto,
} from "../../test/medicalRecordTestKit";
import { namesakes, openOptions } from "../../test/admissionTestKit";
import { formatLocal } from "../Appointment/localTime";

// The Medical records page (RISK_REGISTER Q-106 … Q-113; design: qa-test-designer, 2026-12-08). Expected values are
// literals (assertion rule 2): the texts from Q-108, the API's messages from MedicalRecordController.cs. The clock is
// fixed at 2027-03-01T08:00:00Z where time matters (appointmentTestKit.ts).
const CHOOSE = "Choose a patient to see their medical records.";
const UNLINKED_PATIENT = "Your account is not linked to a patient record yet. Ask the clinic to link it.";
const UNLINKED_DOCTOR = "Your account is not linked to a doctor profile. Ask an administrator to link it.";
const UNLINKED_NURSE = "Your account is not linked to a nurse profile. Ask an administrator to link it.";
const BLOOD_PRESSURE_BOTH = "Enter both blood pressure values, or neither";
const DIASTOLIC_BELOW_SYSTOLIC = "The diastolic value must be below the systolic value";
const CREATED = "Medical record created";
const SAVED = "Medical record saved";
const SIGNED = "Medical record signed";
const STALE = "Someone else saved this medical record in the meantime. Reload it and try again.";

/** The field that names what the new record documents (F-22.22). */
const SOURCE = "Visit or stay";
/** A completed visit in the past of every run, so the picker offers it (Q-111); every new record needs one (Q-131). */
const VISIT = appointment(81, "2026-01-05T08:00:00Z", "Completed");
// Only to find the option; the offered labels are asserted with literals in the R-053 test.
const pickVisit = (user: User) => choose(user, SOURCE, `Visit ${formatLocal(VISIT.scheduledAt)} Completed`);

/** Answers POST and PUT, keeping each body the page sent. */
function recordWrites(saved: RecordDto) {
  const bodies: unknown[] = [];
  server.use(
    http.post(`${API}/MedicalRecord`, async ({ request }) => {
      bodies.push(await request.json());
      return HttpResponse.json(saved, { status: 201 });
    }),
    http.put(`${API}/MedicalRecord/:id`, async ({ request }) => {
      bodies.push(await request.json());
      return HttpResponse.json(saved);
    }),
  );
  return bodies;
}

const openAs = async (roles: HospitalRole[]) => {
  signedInAs(roles);
  const rendered = renderWithStore(<MedicalRecord />);
  return rendered;
};
const choosePatient = (user: User) => choose(user, "Patient", "Test Patient 31 (1985-05-20)");
const openEdit = async (user: User, id: number) => {
  await user.click(within(await findRecordRow(id)).getByRole("button", { name: "Edit" }));
  await screen.findByRole("button", { name: "Save" });
};

describe("staff choose a patient before any record is loaded @R-095", () => {
  const rows: { role: HospitalRole; me: { doctorId?: number; nurseId?: number }; after: string[] }[] = [
    {
      role: "Doctor",
      me: { doctorId: 7 },
      // A linked doctor also loads the open correction requests of the team, which name no chosen patient (Q-167). The
      // chosen patient's access is asked first (Q-170).
      // The patient's visits and stays name the records' sources (F-22.22).
      after: [
        "GET /api/Admission?patientId=31",
        "GET /api/Appointment?patientId=31",
        "GET /api/EmergencyAccess/patient/31",
        "GET /api/MedicalRecord/correction-requests",
        "GET /api/MedicalRecord?patientId=31",
        "GET /api/Patient",
        "GET /api/User/me",
      ],
    },
    // A nurse writes drafts too, so the page asks for her nurse link (Q-158).
    {
      role: "Nurse",
      me: { nurseId: 12 },
      after: [
        "GET /api/Admission?patientId=31",
        "GET /api/Appointment?patientId=31",
        "GET /api/EmergencyAccess/patient/31",
        "GET /api/MedicalRecord?patientId=31",
        "GET /api/Patient",
        "GET /api/User/me",
      ],
    },
  ];
  it.each(rows)(
    "MedicalRecordsPage_Staff_SendsNoRecordRequestUntilAPatientIsChosen ($role)",
    async ({ role, me, after }) => {
      const requests = recordRequests();
      answerRecords({ list: [record(51)], me });
      const settled = trackDispatches();
      const { user } = await openAs([role]);

      expect(await screen.findByText(CHOOSE)).toBeInTheDocument();
      await settled();
      expect(recordListQueries(requests)).toEqual([]);

      await choosePatient(user);
      await findRecordRow(51);
      expect([...requests].sort()).toEqual(after);
      expect(screen.queryByText(CHOOSE)).toBeNull();
    },
  );

  it("CreateRecord_Doctor_OfferedOnlyOnceAPatientIsChosen", async () => {
    answerRecords({ list: [record(51)], me: { doctorId: 7 } });
    const settled = trackDispatches();
    const { user } = await openAs(["Doctor"]);
    await screen.findByText(CHOOSE);
    await settled();

    expect(screen.queryByRole("button", { name: "Create a record" })).toBeNull();
    await choosePatient(user);
    // Positive control: the same query finds the button once a patient is chosen (rule 4).
    expect(await screen.findByRole("button", { name: "Create a record" })).toBeInTheDocument();
  });
});

describe("a list that cannot be loaded says so @R-064", () => {
  it("MedicalRecordsPage_ListFails_ShowsTheReasonInsteadOfAnEmptyTable", async () => {
    answerRecords({ me: { nurseId: 12 }, list: () => problem(500, "Internal Server Error", "Synthetic failure") });
    const { user } = await openAs(["Nurse"]);
    await choosePatient(user);

    const alert = await screen.findByRole("alert");
    expect(alert).toHaveTextContent("The medical records could not be loaded.");
    expect(alert).toHaveTextContent("Synthetic failure");
    expect(screen.queryByRole("table")).toBeNull();
  });

  it("MedicalRecordsPage_ListPending_ShowsTheTableLoading", async () => {
    let release!: () => void;
    const answered = new Promise<void>((resolve) => {
      release = resolve;
    });
    answerRecords({ me: { nurseId: 12 }, list: [] });
    server.use(
      http.get(`${API}/MedicalRecord`, async () => {
        await answered;
        return HttpResponse.json([record(51)]);
      }),
    );
    const { user, container } = await openAs(["Nurse"]);
    await choosePatient(user);

    await waitFor(() => expect(container.querySelector(".ant-spin-spinning")).not.toBeNull());
    release();
    await findRecordRow(51);
    expect(container.querySelector(".ant-spin-spinning")).toBeNull();
  });

  it("MedicalRecordsPage_ElevenRecords_AreAllShown", async () => {
    answerRecords({ me: { nurseId: 12 }, list: Array.from({ length: 11 }, (_, index) => record(60 + index)) });
    const { user } = await openAs(["Nurse"]);
    await choosePatient(user);
    await findRecordRow(60);

    expect(screen.getAllByRole("row", { name: /Synthetic diagnosis/ })).toHaveLength(11);
  });
});

describe("a late list answer never replaces the patient chosen last @R-064", () => {
  const second = { ...patient, id: 32, lastName: "Patient 32", email: "test.32@hospital.test", phone: "+447700900132" };
  const rows = [
    { name: "an older list", first: () => HttpResponse.json([record(51)]) },
    { name: "an older failure", first: () => HttpResponse.error() },
  ];
  it.each(rows)("MedicalRecordsPage_LateAnswer_KeepsTheChosenPatientsList ($name)", async ({ first }) => {
    let release!: () => void;
    const answered = new Promise<void>((resolve) => {
      release = resolve;
    });
    answerRecords({ me: { nurseId: 12 }, list: [] });
    server.use(
      http.get(`${API}/Patient`, () => HttpResponse.json([patient, second])),
      http.get(`${API}/MedicalRecord`, async ({ request }) => {
        if (new URL(request.url).searchParams.get("patientId") === "32")
          return HttpResponse.json([record(52, { patientId: 32 })]);
        await answered;
        return first();
      }),
    );
    const settled = trackDispatches();
    const { user } = await openAs(["Nurse"]);
    await choosePatient(user);
    await choose(user, "Patient", "Test Patient 32 (1985-05-20)");
    await findRecordRow(52);

    release();
    await settled();

    expect(
      screen
        .getAllByRole("row", { name: /Synthetic diagnosis/ })
        .map((row) => row.textContent?.includes("diagnosis 52")),
    ).toEqual([true]);
    expect(screen.queryByRole("alert")).toBeNull();
  });
});

describe("two patients of the same name can be told apart @R-166", () => {
  it("PatientPicker_NamesakesDifferByTheDateOfBirth_LoadsTheChosenOne", async () => {
    answerRecords({ me: { nurseId: 12 }, list: [record(52, { patientId: 32 })] });
    server.use(http.get(`${API}/Patient`, () => HttpResponse.json(namesakes)));
    const requests = recordRequests();
    const { user } = await openAs(["Nurse"]);

    await user.click(screen.getByLabelText("Patient"));
    await screen.findByTitle("Test Patient 31 (1990-01-02)");
    expect(openOptions()).toEqual(["Test Patient 31 (1985-05-20)", "Test Patient 31 (1990-01-02)"]);
    await user.click(screen.getByTitle("Test Patient 31 (1990-01-02)"));

    await findRecordRow(52);
    expect(recordListQueries(requests)).toEqual([{ patientId: "32" }]);
  });
});

describe("a patient sees only their own records @R-067", () => {
  it("MedicalRecordsPage_Patient_ListsOwnWithoutPatientIdOrPicker", async () => {
    const requests = recordRequests();
    answerRecords({ list: [record(51)], me: { patientId: 31 } });
    await openAs(["Patient"]);
    await findRecordRow(51);

    expect(recordListQueries(requests)).toEqual([{}]);
    // No patient list: GET /api/Patient is staff only (SECURITY_TESTING §2).
    expect(requests.filter((request) => !request.startsWith("GET /api/MedicalRecord")).sort()).toEqual([
      "GET /api/Admission",
      "GET /api/Appointment",
      "GET /api/User/me",
    ]);
    // Positive control: the staff test above chooses the patient by this label (rule 4).
    expect(screen.queryByLabelText("Patient")).toBeNull();
    expect(screen.queryByText(CHOOSE)).toBeNull();
  });

  it("MedicalRecordsPage_UnlinkedPatient_ShowsExplanationAndLoadsNoRecords", async () => {
    const requests = recordRequests();
    answerRecords({ list: [record(51)], me: { patientId: null } });
    const settled = trackDispatches();
    await openAs(["Patient"]);

    expect(await screen.findByText(UNLINKED_PATIENT)).toBeInTheDocument();
    await settled();
    expect(recordListQueries(requests)).toEqual([]);
  });

  it("MedicalRecordsPage_PatientLinksCannotBeLoaded_ShowsReasonAndExplanation", async () => {
    const requests = recordRequests();
    answerRecords({ list: [record(51)] });
    server.use(http.get(`${API}/User/me`, () => problem(500, "Internal Server Error", "Synthetic failure")));
    const settled = trackDispatches();
    await openAs(["Patient"]);

    expect(await screen.findByText("Synthetic failure")).toBeInTheDocument();
    expect(await screen.findByText(UNLINKED_PATIENT)).toBeInTheDocument();
    await settled();
    expect(recordListQueries(requests)).toEqual([]);
  });
});

describe("a patient reads the whole record @R-065", () => {
  it("MedicalRecordsPage_Patient_SeesDiagnosisTreatmentAndNotes", async () => {
    await inBrowserTimeZone("Europe/Sarajevo", async () => {
      answerRecords({ list: [signed(51)], me: { patientId: 31 } });
      await openAs(["Patient"]);

      const row = await findRecordRow(51);
      expect(within(row).getByText("Synthetic treatment")).toBeInTheDocument();

      // Q-106: a patient sees everything the API sends for their own record; the time is local (09:00Z is 10:00).
      expect(
        within(row)
          .getAllByRole("cell")
          .map((cell) => cell.textContent)
          .slice(0, 7),
      ).toEqual([
        "2027-02-20 10:00",
        "Visit", // no visit is mocked, so none dates it; dates are in medicalRecordSource.test.tsx
        "Test Doctor",
        "Signed by Test Doctor 2027-02-20 11:00",
        "Synthetic diagnosis 51",
        "Synthetic treatment",
        "Synthetic notes",
      ]);
      // No doctor link is asked for: the doctor's explanation is not for a patient.
      expect(screen.queryByText(UNLINKED_DOCTOR)).toBeNull();
    });
  });
});

describe("each role sees exactly the actions it may use @R-067", () => {
  const cases: {
    name: string;
    roles: HospitalRole[];
    me?: { patientId?: number; doctorId?: number; nurseId?: number };
    picks: boolean;
    expected: string[];
    create: string[];
  }[] = [
    {
      name: "linked Doctor",
      roles: ["Doctor"],
      me: { doctorId: 7 },
      picks: true,
      // The row is this doctor's own draft (record() is doctor 7's), so it may also be signed or deleted (Q-131, Q-135).
      expected: ["Edit", "Sign", "Delete draft", "History"],
      create: ["Create a record"],
    },
    // A linked nurse writes drafts (Q-158) but never signs, and the page offers her no Delete.
    {
      name: "linked Nurse",
      roles: ["Nurse"],
      me: { nurseId: 12 },
      picks: true,
      expected: ["Edit", "History"],
      create: ["Create a record"],
    },
    { name: "Patient", roles: ["Patient"], me: { patientId: 31 }, picks: false, expected: [], create: [] },
    // Admin may not read records, so Admin and Patient sees only their own, as the API answers (Q-115).
    {
      name: "Admin and Patient",
      roles: ["Admin", "Patient"],
      me: { patientId: 31 },
      picks: false,
      expected: [],
      create: [],
    },
  ];
  it.each(cases)("MedicalRecordsPage_Actions_FollowRole ($name)", async ({ roles, me, picks, expected, create }) => {
    const requests = recordRequests();
    answerRecords({ list: [record(51)], me });
    const settled = trackDispatches();
    const { user } = await openAs(roles);
    if (picks) await choosePatient(user);
    const row = await findRecordRow(51);
    await settled();

    expect(actionNames(row)).toEqual(expected);
    expect(screen.queryAllByRole("button", { name: "Create a record" }).map((button) => button.textContent)).toEqual(
      create,
    );
    // Own records only: no patientId in the request, and no patient picker.
    expect(recordListQueries(requests)).toEqual([picks ? { patientId: "31" } : {}]);
    // Positive control for these texts: the unlinked doctor and nurse tests.
    expect([UNLINKED_DOCTOR, UNLINKED_NURSE].filter((text) => screen.queryByText(text) !== null)).toEqual([]);
  });

  const stillLoading: { roles: HospitalRole[]; name: string }[] = [
    { roles: ["Doctor"], name: "Doctor" },
    { roles: ["Nurse"], name: "Nurse" },
  ];
  it.each(stillLoading)("MedicalRecordsPage_LinksStillLoading_ShowNoUnlinkedNotice ($name)", async ({ roles }) => {
    answerRecords({ list: [record(51)] });
    // The links never arrive, so the page has not yet learned whether the account is linked.
    server.use(http.get(`${API}/User/me`, () => new Promise<Response>(() => {})));
    const { user } = await openAs(roles);
    await choosePatient(user);

    // Positive control: the record is listed, so the page rendered past the notice's place (rule 4).
    const row = await findRecordRow(51);
    expect(actionNames(row)).toEqual(["History"]);
    expect([UNLINKED_DOCTOR, UNLINKED_NURSE].filter((text) => screen.queryByText(text) !== null)).toEqual([]);
  });

  it("MedicalRecordsPage_UnlinkedDoctor_ReadsButHasNoCreateOrEdit", async () => {
    answerRecords({ list: [record(51)], me: { doctorId: null } });
    const settled = trackDispatches();
    const { user } = await openAs(["Doctor"]);
    await choosePatient(user);

    // Positive control: the chosen patient's record is listed with History, so the absences could have failed (rule 4).
    const row = await findRecordRow(51);
    await settled();
    expect(actionNames(row)).toEqual(["History"]);
    expect(screen.queryByRole("button", { name: "Create a record" })).toBeNull();
    expect(screen.getByText(UNLINKED_DOCTOR)).toBeInTheDocument();
  });

  it("MedicalRecordsPage_DoctorLinksCannotBeLoaded_ShowsReasonAndOnlyReads", async () => {
    answerRecords({ list: [record(51)] });
    server.use(http.get(`${API}/User/me`, () => problem(500, "Internal Server Error", "Synthetic failure")));
    const { user } = await openAs(["Doctor"]);
    await choosePatient(user);

    const row = await findRecordRow(51);
    expect(await screen.findByText("Synthetic failure")).toBeInTheDocument();
    expect(actionNames(row)).toEqual(["History"]);
    expect(screen.getByText(UNLINKED_DOCTOR)).toBeInTheDocument();
  });
});

describe("a new record carries the patient, the appointment and the texts @R-061", () => {
  it("CreateRecord_Doctor_SendsPatientAppointmentAndTexts", async () => {
    await inBrowserTimeZone("Europe/Sarajevo", async () => {
      fixClock();
      answerRecords({
        list: [],
        me: { doctorId: 7 },
        appointments: [appointment(81, "2027-03-01T07:30:00Z", "Confirmed")],
      });
      const bodies = recordWrites(record(52, { appointmentId: 81 }));
      const { user } = await openAs(["Doctor"]);
      await choosePatient(user);
      await user.click(await screen.findByRole("button", { name: "Create a record" }));
      expect(await screen.findByText("Create a medical record")).toBeInTheDocument();
      await choose(user, SOURCE, "Visit 2027-03-01 08:30 Confirmed");
      await user.type(screen.getByLabelText("Diagnosis"), "Synthetic diagnosis new");
      await user.type(screen.getByLabelText("Treatment"), "Synthetic rest");
      await user.type(screen.getByLabelText("Notes"), "Synthetic follow-up");

      await user.click(screen.getByRole("button", { name: "Create" }));

      expect(await screen.findByText(CREATED)).toBeInTheDocument();
      // The drawer closes and the list shows the record as the API answered it.
      expect(screen.queryByLabelText("Diagnosis")).toBeNull();
      expect(await findRecordRow(52)).toBeInTheDocument();
      expect(bodies.map((body) => (body as { appointmentId: unknown }).appointmentId)).toEqual([81]);
      // No doctorId: the author is the caller's linked doctor (MedicalRecordDtos.cs).
      expect(bodies).toEqual([
        {
          patientId: 31,
          appointmentId: 81,
          diagnosis: "Synthetic diagnosis new",
          treatment: "Synthetic rest",
          notes: "Synthetic follow-up",
          ...NO_VITALS,
        },
      ]);
    });
  });
});

describe("empty and untouched texts are sent as null, never erased or changed @R-059", () => {
  it("CreateRecord_EmptyOptionalFields_SendNull", async () => {
    answerRecords({ list: [], me: { doctorId: 7 }, appointments: [VISIT] });
    const bodies = recordWrites(record(52, { treatment: null, notes: null }));
    const { user } = await openAs(["Doctor"]);
    await choosePatient(user);
    await user.click(await screen.findByRole("button", { name: "Create a record" }));
    await pickVisit(user);
    await user.type(screen.getByLabelText("Diagnosis"), "Synthetic diagnosis new");
    await user.type(screen.getByLabelText("Notes"), "x");
    await user.clear(screen.getByLabelText("Notes"));

    await user.click(screen.getByRole("button", { name: "Create" }));

    expect(await screen.findByText(CREATED)).toBeInTheDocument();
    expect(bodies.map((body) => (body as { notes: unknown }).notes)).toEqual([null]);
    expect(bodies).toEqual([
      {
        patientId: 31,
        appointmentId: 81,
        diagnosis: "Synthetic diagnosis new",
        treatment: null,
        notes: null,
        ...NO_VITALS,
      },
    ]);
  });

  it("EditRecord_DiagnosisChanged_SendsTreatmentAndNotesUnchanged", async () => {
    answerRecords({ list: [record(51), record(53)], me: { doctorId: 7 }, byId: () => HttpResponse.json(record(51)) });
    const bodies = recordWrites(record(51, { diagnosis: "Synthetic diagnosis changed", revision: 2 }));
    const { user } = await openAs(["Doctor"]);
    await choosePatient(user);
    await openEdit(user, 51);

    expect(screen.getByText("Edit medical record")).toBeInTheDocument();
    await user.clear(screen.getByLabelText("Diagnosis"));
    await user.type(screen.getByLabelText("Diagnosis"), "Synthetic diagnosis changed");
    await user.click(screen.getByRole("button", { name: "Save" }));

    expect(await screen.findByText(SAVED)).toBeInTheDocument();
    // The drawer closes and the row shows what the API answered.
    expect(screen.queryByLabelText("Diagnosis")).toBeNull();
    // Only the edited row changes.
    expect(screen.getAllByRole("row", { name: /Synthetic diagnosis/ }).map((row) => row.textContent)).toEqual([
      expect.stringContaining("Synthetic diagnosis changed"),
      expect.stringContaining("Synthetic diagnosis 53"),
    ]);
    expect(bodies.map((body) => (body as { treatment: unknown }).treatment)).toEqual(["Synthetic treatment"]);
    expect(bodies).toEqual([
      {
        revision: 1,
        diagnosis: "Synthetic diagnosis changed",
        treatment: "Synthetic treatment",
        notes: "Synthetic notes",
        ...NO_VITALS,
      },
    ]);
  });

  it("EditRecord_Fields_SendClearedAsNullAndUntouchedNullAsNull", async () => {
    const stored = record(51, { treatment: null });
    answerRecords({ list: [stored], me: { doctorId: 7 }, byId: () => HttpResponse.json(stored) });
    const bodies = recordWrites(record(51, { treatment: null, notes: null, revision: 2 }));
    const { user } = await openAs(["Doctor"]);
    await choosePatient(user);
    await openEdit(user, 51);

    await user.clear(screen.getByLabelText("Notes"));
    await user.click(screen.getByRole("button", { name: "Save" }));

    expect(await screen.findByText(SAVED)).toBeInTheDocument();
    // The null treatment stays null, not "": the API would count "" as a change and keep a false version.
    expect(bodies.map((body) => (body as { notes: unknown }).notes)).toEqual([null]);
    expect(bodies).toEqual([
      { revision: 1, diagnosis: "Synthetic diagnosis 51", treatment: null, notes: null, ...NO_VITALS },
    ]);
  });
});

describe("a new record refers only to an appointment that took place @R-053", () => {
  it("CreateRecord_AppointmentPicker_OffersOnlyStartedNotCancelledOrNoShow", async () => {
    await inBrowserTimeZone("Europe/Sarajevo", async () => {
      fixClock();
      const requests = recordRequests();
      answerRecords({
        list: [],
        me: { doctorId: 7 },
        appointments: [
          appointment(81, "2027-03-01T07:59:00Z", "Scheduled"),
          appointment(82, "2027-03-01T08:00:00Z", "Confirmed"),
          appointment(83, "2027-02-20T08:00:00Z", "Completed"),
          appointment(84, "2027-03-01T08:01:00Z", "Scheduled"),
          appointment(85, "2027-02-27T08:00:00Z", "Cancelled"),
          appointment(86, "2027-02-26T08:00:00Z", "NoShow"),
        ],
      });
      const { user } = await openAs(["Doctor"]);
      await choosePatient(user);
      await user.click(await screen.findByRole("button", { name: "Create a record" }));
      await user.click(await screen.findByLabelText(SOURCE));
      await screen.findByTitle("Visit 2027-03-01 09:00 Confirmed");

      // Started one minute ago, starting exactly now, and completed: offered. One minute ahead, Cancelled and
      // NoShow: not offered (Q-111, Q1 of the test design).
      // The open dropdown only: the patient picker's closed one stays in the document.
      const offered = Array.from(
        document.querySelectorAll(".ant-select-dropdown:not(.ant-select-dropdown-hidden) .ant-select-item-option"),
      ).map((option) => option.getAttribute("title"));
      expect(offered).not.toContain("Visit 2027-02-26 09:00 NoShow");
      expect(offered.sort()).toEqual([
        "Visit 2027-02-20 09:00 Completed",
        "Visit 2027-03-01 08:59 Scheduled",
        "Visit 2027-03-01 09:00 Confirmed",
      ]);
      // The first names the sources of the listed records (F-22.22), the second fills the picker.
      expect(requests.filter((request) => request.startsWith("GET /api/Appointment"))).toEqual([
        "GET /api/Appointment?patientId=31",
        "GET /api/Appointment?patientId=31&doctorId=7",
      ]);
    });
  });
});

describe("the form refuses exactly what the API refuses @R-062", () => {
  const cases = [
    { field: "Diagnosis", length: 2001, rule: "The diagnosis can have at most 2000 characters" },
    { field: "Treatment", length: 4001, rule: "The treatment can have at most 4000 characters" },
    { field: "Notes", length: 4001, rule: "The notes can have at most 4000 characters" },
  ];
  it.each(cases)("CreateRecord_OverTheLimit_ShowsRuleSendsNothing ($field)", async ({ field, length, rule }) => {
    const requests = recordRequests();
    answerRecords({ list: [], me: { doctorId: 7 }, appointments: [VISIT] });
    recordWrites(record(52));
    const { user } = await openAs(["Doctor"]);
    await choosePatient(user);
    await user.click(await screen.findByRole("button", { name: "Create a record" }));
    await pickVisit(user);
    if (field !== "Diagnosis") await user.type(screen.getByLabelText("Diagnosis"), "Synthetic diagnosis new");
    await user.click(screen.getByLabelText(field));
    await user.paste("x".repeat(length));

    await user.click(screen.getByRole("button", { name: "Create" }));

    expect(await screen.findByText(rule)).toBeInTheDocument();
    expect(writes(requests)).toEqual([]);
  });

  it("CreateRecord_AtTheLimits_Sends", async () => {
    answerRecords({ list: [], me: { doctorId: 7 }, appointments: [VISIT] });
    const bodies = recordWrites(record(52));
    const { user } = await openAs(["Doctor"]);
    await choosePatient(user);
    await user.click(await screen.findByRole("button", { name: "Create a record" }));
    await pickVisit(user);
    await user.click(screen.getByLabelText("Diagnosis"));
    await user.paste("d".repeat(2000));
    await user.click(screen.getByLabelText("Treatment"));
    await user.paste("t".repeat(4000));
    await user.click(screen.getByLabelText("Notes"));
    await user.paste("n".repeat(4000));

    await user.click(screen.getByRole("button", { name: "Create" }));

    expect(await screen.findByText(CREATED)).toBeInTheDocument();
    expect(bodies).toEqual([
      {
        patientId: 31,
        appointmentId: 81,
        diagnosis: "d".repeat(2000),
        treatment: "t".repeat(4000),
        notes: "n".repeat(4000),
        ...NO_VITALS,
      },
    ]);
  });

  it("EditRecord_ReloadFails_ShowsReasonOpensNoForm", async () => {
    const requests = recordRequests();
    answerRecords({
      list: [record(51)],
      me: { doctorId: 7 },
      byId: () => problem(404, "Not Found", "Medical record with ID 51 not found"),
    });
    const { user } = await openAs(["Doctor"]);
    await choosePatient(user);

    await user.click(within(await findRecordRow(51)).getByRole("button", { name: "Edit" }));

    expect(await screen.findByText("Medical record with ID 51 not found")).toBeInTheDocument();
    expect(screen.queryByLabelText("Diagnosis")).toBeNull();
    expect(writes(requests)).toEqual([]);
  });
});

describe("the edit form starts from the record as stored now @R-056", () => {
  // Narrows R-056 only: a save after another doctor's later save still overwrites it (no version check in the API).
  it("EditRecord_Opened_UsesTheReloadedRecordNotTheListRow", async () => {
    answerRecords({
      list: [record(51)],
      me: { doctorId: 7 },
      byId: () => HttpResponse.json(record(51, { notes: "Colleague's synthetic notes", revision: 2 })),
    });
    const { user } = await openAs(["Doctor"]);
    await choosePatient(user);

    await openEdit(user, 51);

    expect(screen.getByLabelText("Notes")).toHaveValue("Colleague's synthetic notes");
  });
});

describe("the history shows each version with what changed, who and when @R-065 @R-142", () => {
  it("RecordHistory_Opened_ShowsVersionsFieldsEditorLocalTime", async () => {
    await inBrowserTimeZone("Europe/Sarajevo", async () => {
      answerRecords({ me: { nurseId: 12 }, list: [record(51)] });
      server.use(
        http.get(`${API}/MedicalRecord/51/history`, () =>
          HttpResponse.json([
            {
              revision: 1,
              diagnosis: "Synthetic diagnosis 51",
              treatment: null,
              notes: null,
              ...NO_VITALS,
              changedFields: null,
              editedByDoctorId: 7,
              editedByDoctorName: "Test Doctor",
              editedByNurseId: null,
              editedByName: "Test Doctor",
              editedByRole: "Doctor",
              editedByUserName: "test.doctor",
              editedAt: "2027-02-20T09:00:00Z",
            },
            {
              revision: 2,
              diagnosis: "Synthetic diagnosis 51",
              treatment: "Synthetic treatment",
              notes: "Synthetic notes",
              ...NO_VITALS,
              pulseBpm: 72,
              temperatureC: 37,
              changedFields: ["Treatment", "Notes", "PulseBpm", "TemperatureC"],
              editedByDoctorId: null,
              editedByDoctorName: null,
              editedByNurseId: 12,
              editedByName: "Test Nurse",
              editedByRole: "Nurse",
              editedByUserName: "test.nurse",
              editedAt: "2027-03-01T07:30:00Z",
            },
          ]),
        ),
      );
      const { user } = await openAs(["Nurse"]);
      await choosePatient(user);

      await user.click(within(await findRecordRow(51)).getByRole("button", { name: "History" }));

      const versions = await screen.findByRole("list", { name: "Versions" });
      // Each version's edit time, in the user's zone.
      expect(Array.from(versions.querySelectorAll("time")).map((time) => time.textContent)).toEqual([
        "2027-03-01 08:30",
        "2027-02-20 10:00",
      ]);
      expect(
        within(versions)
          .getAllByRole("listitem")
          .map((item) => item.textContent),
      ).toEqual([
        // The editor with their role, not the user name (Q-162); the vital signs with their units (Q-160).
        "Version 2 · Changed: Treatment, Notes, PulseBpm, TemperatureC · Nurse Test Nurse · 2027-03-01 08:30" +
          "DiagnosisSynthetic diagnosis 51TreatmentSynthetic treatmentNotesSynthetic notes" +
          "Vital signs72 bpm · 37.0 °C",
        "Version 1 · Created · Doctor Test Doctor · 2027-02-20 10:00" +
          "DiagnosisSynthetic diagnosis 51TreatmentNotesVital signs",
      ]);
    });
  });
});

describe("clinical text stays inside the page @R-090", () => {
  it("MedicalRecordsPage_KeepsClinicalTextOutOfUrlTitleAndStorage", async () => {
    const listed = record(51, { diagnosis: "Synthetic diagnosis 51 Unique", notes: "Synthetic notes Unique" });
    answerRecords({ list: [listed], me: { doctorId: 7 }, byId: () => HttpResponse.json(listed) });
    const { user } = await openAs(["Doctor"]);
    await choosePatient(user);
    await openEdit(user, 51);

    // Positive control: the texts are on the page, so their absence below could have failed (rule 4).
    expect(screen.getByLabelText("Diagnosis")).toHaveValue("Synthetic diagnosis 51 Unique");
    expect(screen.getByLabelText("Notes")).toHaveValue("Synthetic notes Unique");
    const stored = [localStorage, sessionStorage]
      .flatMap((storage) => Object.keys(storage).map((key) => storage.getItem(key)))
      .join(" ");
    for (const place of [window.location.href, document.title, stored])
      expect([place.includes("Unique"), place.includes("Test Patient")]).toEqual([false, false]);
  });
});

describe("a refused or failed action shows the API's reason and keeps the input @R-062", () => {
  it("CreateRecord_Refused409_ShowsReasonKeepsFormAndAllowsARetry", async () => {
    const requests = recordRequests();
    answerRecords({ list: [], me: { doctorId: 7 }, appointments: [VISIT] });
    server.use(http.post(`${API}/MedicalRecord`, () => problem(409, "Conflict", "Synthetic conflict from the API")));
    const { user } = await openAs(["Doctor"]);
    await choosePatient(user);
    await user.click(await screen.findByRole("button", { name: "Create a record" }));
    await pickVisit(user);
    await user.type(await screen.findByLabelText("Diagnosis"), "Synthetic diagnosis new");

    await user.click(screen.getByRole("button", { name: "Create" }));

    expect(await screen.findByText("Synthetic conflict from the API")).toBeInTheDocument();
    expect(screen.getByLabelText("Diagnosis")).toHaveValue("Synthetic diagnosis new");
    // Nothing was added to the list.
    expect(screen.queryAllByRole("row", { name: /Synthetic diagnosis/ })).toEqual([]);
    // The button works again after a refusal, so the doctor can correct and retry.
    await user.click(screen.getByRole("button", { name: "Create" }));
    await waitFor(() => expect(writes(requests)).toEqual(["POST /api/MedicalRecord", "POST /api/MedicalRecord"]));
  });

  it("EditRecord_Refused403_ShowsReasonKeepsForm", async () => {
    answerRecords({ list: [record(51)], me: { doctorId: 7 }, byId: () => HttpResponse.json(record(51)) });
    server.use(
      http.put(`${API}/MedicalRecord/:id`, () =>
        problem(403, "Forbidden", "This account is not linked to a doctor profile"),
      ),
    );
    const { user } = await openAs(["Doctor"]);
    await choosePatient(user);
    await openEdit(user, 51);

    await user.click(screen.getByRole("button", { name: "Save" }));

    expect(await screen.findByText("This account is not linked to a doctor profile")).toBeInTheDocument();
    expect(screen.getByLabelText("Diagnosis")).toHaveValue("Synthetic diagnosis 51");
    // The row is unchanged.
    expect(screen.getAllByRole("row", { name: /Synthetic diagnosis/ }).map((row) => row.textContent)).toEqual([
      expect.stringContaining("Synthetic diagnosis 51Synthetic treatmentSynthetic notes"),
    ]);
  });

  it("CreateRecord_AppointmentsCannotBeLoaded_ShowsReasonOpensNoForm", async () => {
    answerRecords({ list: [], me: { doctorId: 7 } });
    server.use(http.get(`${API}/Appointment`, () => problem(500, "Internal Server Error", "Synthetic failure")));
    const { user } = await openAs(["Doctor"]);
    await choosePatient(user);

    await user.click(await screen.findByRole("button", { name: "Create a record" }));

    expect(await screen.findByText("Synthetic failure")).toBeInTheDocument();
    expect(screen.queryByLabelText("Diagnosis")).toBeNull();
  });

  it("RecordHistory_LoadFails_ShowsReasonOpensNoHistory", async () => {
    answerRecords({ me: { nurseId: 12 }, list: [record(51)] });
    server.use(
      http.get(`${API}/MedicalRecord/51/history`, () =>
        problem(404, "Not Found", "Medical record with ID 51 not found"),
      ),
    );
    const { user } = await openAs(["Nurse"]);
    await choosePatient(user);

    await user.click(within(await findRecordRow(51)).getByRole("button", { name: "History" }));

    expect(await screen.findByText("Medical record with ID 51 not found")).toBeInTheDocument();
    expect(screen.queryByRole("list", { name: "Versions" })).toBeNull();
  });

  // Every new record documents a visit or a stay (Q-131, Q-179): without one, nothing is sent.
  it("CreateRecord_WithoutAppointment_ShowsRuleSendsNothing", async () => {
    const requests = recordRequests();
    answerRecords({ list: [], me: { doctorId: 7 }, appointments: [VISIT] });
    const { user } = await openAs(["Doctor"]);
    await choosePatient(user);
    await user.click(await screen.findByRole("button", { name: "Create a record" }));
    await user.type(await screen.findByLabelText("Diagnosis"), "Synthetic diagnosis new");

    await user.click(await screen.findByRole("button", { name: "Create" }));

    expect(await screen.findByText("Please choose the visit or the stay the record documents")).toBeInTheDocument();
    expect(writes(requests)).toEqual([]);
  });
});

describe("a double click saves once @R-122 @R-062", () => {
  it("CreateRecord_DoubleClick_SendsOnePost", async () => {
    let release!: () => void;
    const answered = new Promise<void>((resolve) => {
      release = resolve;
    });
    let arrived!: () => void;
    const firstPost = new Promise<void>((resolve) => {
      arrived = resolve;
    });
    const requests = recordRequests();
    answerRecords({ list: [], me: { doctorId: 7 }, appointments: [VISIT] });
    server.use(
      http.post(`${API}/MedicalRecord`, async () => {
        arrived();
        await answered;
        return HttpResponse.json(record(52), { status: 201 });
      }),
    );
    const settled = trackDispatches();
    const { user } = await openAs(["Doctor"]);
    await choosePatient(user);
    await user.click(await screen.findByRole("button", { name: "Create a record" }));
    await pickVisit(user);
    await user.type(await screen.findByLabelText("Diagnosis"), "Synthetic diagnosis new");
    const create = screen.getByRole("button", { name: "Create" });

    await clickTwiceBeforeARender(create, firstPost, "The first record POST");

    expect(create).toHaveClass("ant-btn-loading"); // the first save runs and shows it (rule 18)
    release();
    await settled(); // every save the page dispatched has finished (rule 9)
    expect(writes(requests), "one record request per double click").toEqual(["POST /api/MedicalRecord"]);
    expect(await screen.findAllByText(CREATED)).toHaveLength(1);
  });
});

describe("the drawer and the history close without saving @R-062", () => {
  it("EditRecord_Closed_SendsNothing", async () => {
    const requests = recordRequests();
    answerRecords({ list: [record(51)], me: { doctorId: 7 }, byId: () => HttpResponse.json(record(51)) });
    const { user } = await openAs(["Doctor"]);
    await choosePatient(user);
    await openEdit(user, 51);

    await user.click(screen.getByRole("button", { name: "Close" }));

    expect(screen.queryByLabelText("Diagnosis")).toBeNull();
    expect(writes(requests)).toEqual([]);
  });

  it("RecordHistory_CloseClicked_HidesTheVersions", async () => {
    answerRecords({ me: { nurseId: 12 }, list: [record(51)] });
    server.use(http.get(`${API}/MedicalRecord/51/history`, () => HttpResponse.json([])));
    const { user } = await openAs(["Nurse"]);
    await choosePatient(user);
    await user.click(within(await findRecordRow(51)).getByRole("button", { name: "History" }));
    await screen.findByRole("list", { name: "Versions" });

    await user.click(screen.getByRole("button", { name: "Close" }));

    expect(screen.queryByRole("list", { name: "Versions" })).toBeNull();
  });
});

describe("a draft is signed or deleted by its doctor, and a signed record no longer changes @R-100", () => {
  /** Presses the button of the open confirmation (antd Popconfirm). */
  const confirm = async (user: User, button: string) => {
    const open = await waitFor(() => {
      const popconfirm = document.querySelector<HTMLElement>(".ant-popconfirm");
      expect(popconfirm).not.toBeNull();
      return popconfirm!;
    });
    await user.click(within(open).getByRole("button", { name: button }));
  };

  /** Answers POST sign and DELETE, keeping each request the page sent. */
  function signAndDelete(
    signAnswer: () => Response,
    deleteAnswer: () => Response = () => new HttpResponse(null, { status: 204 }),
  ) {
    const sent: string[] = [];
    server.use(
      http.post(`${API}/MedicalRecord/:id/sign`, async ({ request, params }) => {
        sent.push(`POST ${params.id} ${JSON.stringify(await request.json())}`);
        return signAnswer();
      }),
      http.delete(`${API}/MedicalRecord/:id`, ({ params }) => {
        sent.push(`DELETE ${params.id}`);
        return deleteAnswer();
      }),
    );
    return sent;
  }

  it("CreateRecord_DiagnosisEmpty_SendsNullForADraft", async () => {
    answerRecords({ list: [], me: { doctorId: 7 }, appointments: [VISIT] });
    const bodies = recordWrites(record(52, { diagnosis: null }));
    const { user } = await openAs(["Doctor"]);
    await choosePatient(user);
    await user.click(await screen.findByRole("button", { name: "Create a record" }));
    await pickVisit(user);
    await user.type(screen.getByLabelText("Notes"), "Synthetic follow-up");

    await user.click(screen.getByRole("button", { name: "Create" }));

    expect(await screen.findByText(CREATED)).toBeInTheDocument();
    // A draft may have no diagnosis yet; signing needs it (Q-131).
    expect(bodies).toEqual([
      {
        patientId: 31,
        appointmentId: 81,
        diagnosis: null,
        treatment: null,
        notes: "Synthetic follow-up",
        ...NO_VITALS,
      },
    ]);
  });

  it("SignRecord_OwnDraft_SendsTheRevisionShownAndShowsTheSigner", async () => {
    await inBrowserTimeZone("Europe/Sarajevo", async () => {
      answerRecords({ list: [record(51, { revision: 3 }), record(53)], me: { doctorId: 7 } });
      const sent = signAndDelete(() => HttpResponse.json(signed(51, { revision: 3 })));
      const { user } = await openAs(["Doctor"]);
      await choosePatient(user);

      await user.click(within(await findRecordRow(51)).getByRole("button", { name: "Sign" }));
      expect(
        await screen.findByText("Sign this record? A signed record can no longer be changed."),
      ).toBeInTheDocument();
      await confirm(user, "Sign");

      expect(await screen.findByText(SIGNED)).toBeInTheDocument();
      expect(sent).toEqual(['POST 51 {"revision":3}']);
      const row = await findRecordRow(51);
      expect(within(row).getByText("Signed by Test Doctor 2027-02-20 11:00")).toBeInTheDocument();
      // A signed record is never edited, signed again or deleted (R-100); it takes addenda (Q-163) and History stays.
      expect(actionNames(row)).toEqual(["Add addendum", "History"]);
      // Only the signed row takes the answer: the other draft in the list is unchanged.
      expect(actionNames(await findRecordRow(53))).toEqual(["Edit", "Sign", "Delete draft", "History"]);
    });
  });

  it("SignRecord_Refused409Stale_ShowsTheReasonAndKeepsTheDraft", async () => {
    answerRecords({ list: [record(51)], me: { doctorId: 7 } });
    signAndDelete(() => problem(409, "Conflict", STALE));
    const { user } = await openAs(["Doctor"]);
    await choosePatient(user);

    await user.click(within(await findRecordRow(51)).getByRole("button", { name: "Sign" }));
    await confirm(user, "Sign");

    expect(await screen.findByText(STALE)).toBeInTheDocument();
    expect(within(await findRecordRow(51)).getByText("Draft")).toBeInTheDocument();
  });

  it("DeleteDraft_OwnDraft_RemovesTheRowAfterTheApiDeletedIt", async () => {
    answerRecords({ list: [record(51), record(53)], me: { doctorId: 7 } });
    const sent = signAndDelete(() => HttpResponse.json(signed(51)));
    const { user } = await openAs(["Doctor"]);
    await choosePatient(user);

    await user.click(within(await findRecordRow(51)).getByRole("button", { name: "Delete draft" }));
    await confirm(user, "Delete");

    expect(await screen.findByText("Draft deleted")).toBeInTheDocument();
    expect(sent).toEqual(["DELETE 51"]);
    expect(screen.getAllByRole("row", { name: /Synthetic diagnosis/ }).map((row) => row.textContent)).toEqual([
      expect.stringContaining("Synthetic diagnosis 53"),
    ]);
  });

  it("DeleteDraft_Refused409_ShowsTheReasonAndKeepsTheRow", async () => {
    answerRecords({ list: [record(51)], me: { doctorId: 7 } });
    const sent = signAndDelete(
      () => HttpResponse.json(signed(51)),
      () => problem(409, "Conflict", "A signed medical record cannot be deleted"),
    );
    const { user } = await openAs(["Doctor"]);
    await choosePatient(user);

    await user.click(within(await findRecordRow(51)).getByRole("button", { name: "Delete draft" }));
    await confirm(user, "Delete");

    expect(await screen.findByText("A signed medical record cannot be deleted")).toBeInTheDocument();
    expect(sent).toEqual(["DELETE 51"]);
    expect(screen.queryByText("Draft deleted")).not.toBeInTheDocument();
    expect(within(await findRecordRow(51)).getByText("Draft")).toBeInTheDocument();
  });

  const rows = [
    { name: "a signed record", row: signed(51), expected: ["Add addendum", "History"] },
    // Another doctor may edit the draft (phase A), but only its own doctor signs or deletes it (Q-131, Q-135).
    { name: "a draft by another doctor", row: record(51, { doctorId: 8 }), expected: ["Edit", "History"] },
  ];
  it.each(rows)("MedicalRecordsPage_LinkedDoctor_ActionsFor ($name)", async ({ row, expected }) => {
    answerRecords({ list: [row, record(53)], me: { doctorId: 7 } });
    const { user } = await openAs(["Doctor"]);
    await choosePatient(user);

    expect(actionNames(await findRecordRow(51))).toEqual(expected);
    // Positive control (rule 4): the doctor's own draft in the same list offers every action.
    expect(actionNames(await findRecordRow(53))).toEqual(["Edit", "Sign", "Delete draft", "History"]);
  });
});

describe("a nurse writes the vital signs and notes of a draft, never the doctor's texts @R-140 @R-141 @R-143", () => {
  const MEASURED = {
    systolicMmHg: 120,
    diastolicMmHg: 80,
    pulseBpm: 72,
    temperatureC: 37.2,
    spO2Percent: 98,
    weightKg: 70.5,
  };
  const typeVitals = async (user: User) => {
    await user.type(screen.getByLabelText("Systolic (mmHg)"), "120");
    await user.type(screen.getByLabelText("Diastolic (mmHg)"), "80");
    await user.type(screen.getByLabelText("Pulse (bpm)"), "72");
    await user.type(screen.getByLabelText("Temperature (°C)"), "37.2");
    await user.type(screen.getByLabelText("SpO2 (%)"), "98");
    await user.type(screen.getByLabelText("Weight (kg)"), "70.5");
  };

  it("MedicalRecordsPage_UnlinkedNurse_ReadsButHasNoCreateOrEdit", async () => {
    answerRecords({ list: [record(51)], me: { nurseId: null } });
    const settled = trackDispatches();
    const { user } = await openAs(["Nurse"]);
    await choosePatient(user);

    const row = await findRecordRow(51);
    await settled();
    expect(actionNames(row)).toEqual(["History"]);
    expect(screen.queryByRole("button", { name: "Create a record" })).toBeNull();
    expect(screen.getByText(UNLINKED_NURSE)).toBeInTheDocument();
    expect(screen.queryByText(UNLINKED_DOCTOR)).toBeNull();
  });

  it("CreateRecord_Nurse_SendsPatientVisitVitalsAndNotes_WithoutTheDoctorsTexts", async () => {
    const requests = recordRequests();
    answerRecords({ list: [], me: { nurseId: 12 }, appointments: [VISIT] });
    const bodies = recordWrites(record(52));
    const { user } = await openAs(["Nurse"]);
    await choosePatient(user);
    await user.click(await screen.findByRole("button", { name: "Create a record" }));
    await pickVisit(user);
    expect(screen.getByLabelText("Diagnosis")).toBeDisabled();
    expect(screen.getByLabelText("Treatment")).toBeDisabled();
    await typeVitals(user);
    await user.type(screen.getByLabelText("Notes"), "Measured at arrival");

    await user.click(screen.getByRole("button", { name: "Create" }));

    expect(await screen.findByText(CREATED)).toBeInTheDocument();
    expect(bodies).toEqual([
      { patientId: 31, appointmentId: 81, diagnosis: null, treatment: null, notes: "Measured at arrival", ...MEASURED },
    ]);
    // A nurse is offered the patient's visits with every doctor; the API decides by department (Q-158).
    // Once to name the sources of the listed records (F-22.22), once for the picker.
    expect(requests.filter((request) => request.startsWith("GET /api/Appointment"))).toEqual([
      "GET /api/Appointment?patientId=31",
      "GET /api/Appointment?patientId=31",
    ]);
  });

  it("EditRecord_Nurse_DiagnosisAndTreatmentReadOnly_SendsThemUnchangedWithTheVitals", async () => {
    const stored = record(51, { notes: null });
    answerRecords({ list: [stored], me: { nurseId: 12 }, byId: () => HttpResponse.json(stored) });
    const bodies = recordWrites(record(51, { revision: 2 }));
    const { user } = await openAs(["Nurse"]);
    await choosePatient(user);
    await openEdit(user, 51);

    expect(screen.getByLabelText("Diagnosis")).toBeDisabled();
    expect(screen.getByLabelText("Treatment")).toBeDisabled();
    // Positive control (rule 4): the nurse's own fields are open.
    expect(screen.getByLabelText("Notes")).toBeEnabled();
    await typeVitals(user);
    await user.click(screen.getByRole("button", { name: "Save" }));

    expect(await screen.findByText(SAVED)).toBeInTheDocument();
    expect(bodies).toEqual([
      {
        revision: 1,
        diagnosis: "Synthetic diagnosis 51",
        treatment: "Synthetic treatment",
        notes: null,
        ...MEASURED,
      },
    ]);
  });

  it("EditRecord_Doctor_VitalsUntouched_SentUnchanged", async () => {
    const stored = record(51, { ...MEASURED });
    answerRecords({ list: [stored], me: { doctorId: 7 }, byId: () => HttpResponse.json(stored) });
    const bodies = recordWrites(record(51, { revision: 2 }));
    const { user } = await openAs(["Doctor"]);
    await choosePatient(user);
    await openEdit(user, 51);

    await user.clear(screen.getByLabelText("Diagnosis"));
    await user.type(screen.getByLabelText("Diagnosis"), "Synthetic diagnosis changed");
    await user.click(screen.getByRole("button", { name: "Save" }));

    expect(await screen.findByText(SAVED)).toBeInTheDocument();
    // The nurse's vital signs go back exactly as loaded (R-141).
    expect(bodies).toEqual([
      {
        revision: 1,
        diagnosis: "Synthetic diagnosis changed",
        treatment: "Synthetic treatment",
        notes: "Synthetic notes",
        ...MEASURED,
      },
    ]);
  });

  const outside = [
    { field: "Systolic (mmHg)", value: "49", rule: "Systolic must be a whole number from 50 to 300 mmHg" },
    { field: "Pulse (bpm)", value: "301", rule: "Pulse must be a whole number from 20 to 300 bpm" },
    {
      field: "Temperature (°C)",
      value: "98.6",
      rule: "Temperature must be from 30.0 to 45.0 °C, with at most one decimal",
    },
    {
      field: "Temperature (°C)",
      value: "36.55",
      rule: "Temperature must be from 30.0 to 45.0 °C, with at most one decimal",
    },
    { field: "SpO2 (%)", value: "101", rule: "SpO2 must be a whole number from 50 to 100 %" },
    { field: "Weight (kg)", value: "0.1", rule: "Weight must be from 0.2 to 500.0 kg, with at most one decimal" },
  ];
  it.each(outside)(
    "VitalsField_OutsideItsRange_ShowsRuleSendsNothing ($field $value)",
    async ({ field, value, rule }) => {
      const requests = recordRequests();
      answerRecords({ list: [], me: { nurseId: 12 }, appointments: [VISIT] });
      recordWrites(record(52));
      const { user } = await openAs(["Nurse"]);
      await choosePatient(user);
      await user.click(await screen.findByRole("button", { name: "Create a record" }));
      await pickVisit(user);
      if (field === "Systolic (mmHg)") await user.type(screen.getByLabelText("Diastolic (mmHg)"), "40");
      await user.type(screen.getByLabelText(field), value);

      await user.click(screen.getByRole("button", { name: "Create" }));

      expect(await screen.findByText(rule)).toBeInTheDocument();
      expect(writes(requests)).toEqual([]);
    },
  );

  const pressure = [
    { systolic: "120", diastolic: "", rule: "Enter both blood pressure values, or neither" },
    { systolic: "", diastolic: "80", rule: "Enter both blood pressure values, or neither" },
    { systolic: "120", diastolic: "120", rule: "The diastolic value must be below the systolic value" },
  ];
  it.each(pressure)(
    "VitalsField_BloodPressureHalfOrDiastolicNotBelow_ShowsRuleSendsNothing ($systolic/$diastolic)",
    async ({ systolic, diastolic, rule }) => {
      const requests = recordRequests();
      answerRecords({ list: [], me: { nurseId: 12 }, appointments: [VISIT] });
      recordWrites(record(52));
      const { user } = await openAs(["Nurse"]);
      await choosePatient(user);
      await user.click(await screen.findByRole("button", { name: "Create a record" }));
      await pickVisit(user);
      if (systolic) await user.type(screen.getByLabelText("Systolic (mmHg)"), systolic);
      if (diastolic) await user.type(screen.getByLabelText("Diastolic (mmHg)"), diastolic);

      await user.click(screen.getByRole("button", { name: "Create" }));

      expect(await screen.findAllByText(rule)).toHaveLength(1);
      expect(writes(requests)).toEqual([]);
    },
  );

  it("VitalsField_EachVitalSignHasExactlyOneInput", async () => {
    answerRecords({ list: [], me: { nurseId: 12 }, appointments: [VISIT] });
    const { user } = await openAs(["Nurse"]);
    await choosePatient(user);
    await user.click(await screen.findByRole("button", { name: "Create a record" }));

    const vitals = screen.getByRole("group", { name: "Vital signs" });
    expect(
      within(vitals)
        .getAllByRole("spinbutton")
        .map((input) => input.id),
    ).toEqual([
      "medicalRecord_systolicMmHg",
      "medicalRecord_diastolicMmHg",
      "medicalRecord_pulseBpm",
      "medicalRecord_temperatureC",
      "medicalRecord_spO2Percent",
      "medicalRecord_weightKg",
    ]);
  });

  const corrected = [
    {
      name: "diastolic cleared",
      first: { systolic: "", diastolic: "80" },
      rule: "Enter both blood pressure values, or neither",
      fix: "Diastolic (mmHg)",
      to: "",
    },
    {
      name: "systolic raised",
      first: { systolic: "120", diastolic: "120" },
      rule: "The diastolic value must be below the systolic value",
      fix: "Systolic (mmHg)",
      to: "130",
    },
  ];
  it.each(corrected)(
    "VitalsField_OtherBloodPressureValueCorrected_RemovesTheMessage ($name)",
    async ({ first, rule, fix, to }) => {
      answerRecords({ list: [], me: { nurseId: 12 }, appointments: [VISIT] });
      recordWrites(record(52));
      const { user } = await openAs(["Nurse"]);
      await choosePatient(user);
      await user.click(await screen.findByRole("button", { name: "Create a record" }));
      await pickVisit(user);
      if (first.systolic) await user.type(screen.getByLabelText("Systolic (mmHg)"), first.systolic);
      await user.type(screen.getByLabelText("Diastolic (mmHg)"), first.diastolic);
      await user.click(screen.getByRole("button", { name: "Create" }));
      // Positive control: the message is shown before the correction, and only this one (rule 4).
      expect(await screen.findAllByText(rule)).toHaveLength(1);
      expect(
        [BLOOD_PRESSURE_BOTH, DIASTOLIC_BELOW_SYSTOLIC].filter((text) => screen.queryByText(text) !== null),
      ).toEqual([rule]);

      // Only the other field is corrected; the message on this field must follow it.
      await user.clear(screen.getByLabelText(fix));
      if (to) await user.type(screen.getByLabelText(fix), to);

      await waitFor(() => expect(screen.queryByText(rule)).toBeNull());
    },
  );

  it("MedicalRecordsPage_ShowsVitalsWithUnits", async () => {
    answerRecords({ list: [signed(51, { ...MEASURED }), signed(53)], me: { patientId: 31 } });
    await openAs(["Patient"]);

    const rows = [await findRecordRow(51), await findRecordRow(53)];
    // The column after Notes; a record without measurements shows nothing.
    expect(rows.map((row) => within(row).getAllByRole("cell")[7].textContent)).toEqual([
      "120/80 mmHg · 72 bpm · 37.2 °C · SpO2 98 % · 70.5 kg",
      "",
    ]);
  });
});
