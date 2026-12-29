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
  fixClock,
  patient,
  problem,
  recordRequests,
  signedInAs,
  trackDispatches,
  type User,
} from "../../test/appointmentTestKit";
import {
  answerRecords,
  findRecordRow,
  NO_VITALS,
  record,
  signed,
  type Links,
  type RecordDto,
} from "../../test/medicalRecordTestKit";
import { openOptions, stay, type StayDto } from "../../test/admissionTestKit";
import { heldAnswer } from "../../test/nurseTestKit";

// What a record documents: a visit or a stay (BUSINESS_FLOWS F-22.22, RISK_REGISTER R-161, R-167). The visit and the
// stay have the same id on purpose, so a mix-up of the two kinds cannot pass. Expected values are literals.
const SOURCE = "Visit or stay";
const VISIT = appointment(81, "2027-02-20T08:00:00Z", "Completed");
const STAY = stay(81, { admittedAt: "2027-02-25T09:00:00Z" });
const DOCTOR = { doctorId: 7, departmentIds: [1] };
const NURSE = { nurseId: 12, departmentIds: [1] };

const openPage = async (role: HospitalRole) => {
  signedInAs([role]);
  const { user } = renderWithStore(<MedicalRecord />);
  await choose(user, "Patient", "Test Patient 31 (1985-05-20)");
  return user;
};
const openCreate = async (user: User) => {
  await user.click(await screen.findByRole("button", { name: "Create a record" }));
  await screen.findByLabelText(SOURCE);
};
const sourceOf = async (id: number) => within(await findRecordRow(id)).getAllByRole("cell")[1].textContent;
const inSarajevo = (body: () => Promise<void>) =>
  inBrowserTimeZone("Europe/Sarajevo", async () => {
    fixClock();
    await body();
  });

describe("a new record is written on the chosen source @R-167 @R-161", () => {
  const sources = [
    { kind: "stay", option: "Stay from 2027-02-25 10:00", source: { admissionId: 81 } },
    { kind: "visit", option: "Visit 2027-02-20 09:00 Completed", source: { appointmentId: 81 } },
  ];
  it.each(sources)(
    "CreateRecord_VisitAndStayWithTheSameId_SendsOnlyTheChosenSource ($kind)",
    async ({ option, source }) => {
      await inSarajevo(async () => {
        answerRecords({ list: [], me: DOCTOR, appointments: [VISIT], stays: [STAY] });
        const bodies: unknown[] = [];
        server.use(
          http.post(`${API}/MedicalRecord`, async ({ request }) => {
            bodies.push(await request.json());
            return HttpResponse.json(record(52, { appointmentId: null, ...source }), { status: 201 });
          }),
        );
        const user = await openPage("Doctor");
        await openCreate(user);
        await choose(user, SOURCE, option);

        await user.click(screen.getByRole("button", { name: "Create" }));

        expect(await screen.findByText("Medical record created")).toBeInTheDocument();
        expect(bodies).toEqual([
          { patientId: 31, ...source, diagnosis: null, treatment: null, notes: null, ...NO_VITALS },
        ]);
      });
    },
  );

  it.each<{ role: HospitalRole; me: Links; drafted: string }>([
    { role: "Doctor", me: DOCTOR, drafted: "Stay from 2027-02-25 10:00" },
    // A nurse's draft would belong to the responsible doctor of the stay (Q-179).
    { role: "Nurse", me: NURSE, drafted: "Stay from 2027-02-23 10:00" },
  ])("SourcePicker_OffersVisitsAndOwnStays_TheDraftedOneDisabled ($role)", async ({ role, me, drafted }) => {
    await inSarajevo(async () => {
      answerRecords({
        // Doctor 7 has a draft on stay 81, doctor 10 one on stay 82, for which doctor 10 is responsible.
        list: [
          record(51, { appointmentId: null, admissionId: 81 }),
          record(52, { appointmentId: null, admissionId: 82, doctorId: 10 }),
        ],
        me,
        appointments: [VISIT],
        stays: [
          { ...STAY, responsibleDoctorId: 8 },
          stay(82, {
            responsibleDoctorId: 10,
            admittedAt: "2027-02-23T09:00:00Z",
            status: "Discharged",
            dischargedAt: "2027-02-24T09:00:00Z",
          }),
          stay(83, { admittedAt: "2027-02-22T09:00:00Z", status: "Cancelled" }),
          stay(84, { admittedAt: "2027-02-21T09:00:00Z", departmentId: 2 }),
        ],
      });
      const user = await openPage(role);
      await findRecordRow(52);
      await openCreate(user);
      await user.click(screen.getByLabelText(SOURCE));
      await screen.findByTitle("Visit 2027-02-20 09:00 Completed");

      const reason = " (its doctor already has a draft on this stay)";
      expect(openOptions()).toEqual([
        "Visit 2027-02-20 09:00 Completed",
        ...["Stay from 2027-02-25 10:00", "Stay from 2027-02-23 10:00"].map((title) =>
          title === drafted ? title + reason : title,
        ),
      ]);
      expect(
        Array.from(document.querySelectorAll(".ant-select-item-option-disabled"), (option) =>
          option.getAttribute("title"),
        ),
      ).toEqual([drafted + reason]);
      expect(Array.from(document.querySelectorAll(".ant-select-item-group"), (group) => group.textContent)).toEqual([
        "Visits",
        "Stays",
      ]);
    });
  });

  it("SourcePicker_WithoutAnyVisit_HasNoEmptyGroup", async () => {
    await inSarajevo(async () => {
      answerRecords({ list: [], me: DOCTOR, stays: [STAY] });
      const user = await openPage("Doctor");
      await openCreate(user);

      await user.click(screen.getByLabelText(SOURCE));

      expect(await screen.findByTitle("Stay from 2027-02-25 10:00")).toBeInTheDocument();
      expect(Array.from(document.querySelectorAll(".ant-select-item-group"), (group) => group.textContent)).toEqual([
        "Stays",
      ]);
    });
  });

  it("SourcePicker_AsksTheDepartmentsAgain_WhenTheFormOpens", async () => {
    // Her assignment to Department A ended after the page was opened (Q-204).
    answerRecords({ list: [], me: NURSE, stays: [STAY] });
    const user = await openPage("Nurse");
    await screen.findByRole("button", { name: "Create a record" });
    answerRecords({
      list: [],
      me: { nurseId: 12, departmentIds: [2] },
      stays: [STAY, stay(82, { departmentId: 2, patientId: 31, admittedAt: "2027-02-26T09:00:00Z" })],
    });
    await openCreate(user);

    await user.click(screen.getByLabelText(SOURCE));

    expect(await screen.findByTitle(/^Stay from 2027-02-26/)).toBeInTheDocument();
    expect(openOptions()).toHaveLength(1);
  });

  it("CreateRecord_LateStaysOfAnEarlierPatient_AreNeverOffered", async () => {
    await inSarajevo(async () => {
      const late = heldAnswer(() => HttpResponse.json([STAY]));
      const never = heldAnswer(() => HttpResponse.json([]));
      const others = stay(82, { patientId: 32, admittedAt: "2027-02-24T09:00:00Z" });
      let next: (() => Response | Promise<Response>) | undefined;
      const taken = () => waitFor(() => expect(next).toBeUndefined());
      answerRecords({ list: [], me: DOCTOR });
      server.use(
        http.get(`${API}/Patient`, () => HttpResponse.json([patient, { ...patient, id: 32, lastName: "Patient 32" }])),
        http.get(`${API}/Admission`, ({ request }) => {
          // As the API: only the asked patient's stays, or everyone's when none is named.
          const asked = new URL(request.url).searchParams.get("patientId");
          const found = [STAY, others].filter((item) => asked === null || String(item.patientId) === asked);
          const answer = next ?? (() => HttpResponse.json(found));
          next = undefined;
          return answer();
        }),
      );
      const user = await openPage("Doctor");
      const create = await screen.findByRole("button", { name: "Create a record" });
      next = late.held;
      await user.click(create);
      await taken();
      await choose(user, "Patient", "Test Patient 32 (1985-05-20)");
      await openCreate(user);

      late.release();
      // Another request that is sent only after the late answer has arrived, and is never answered itself.
      next = never.held;
      await user.click(screen.getByRole("button", { name: "Create a record" }));
      await taken();

      await user.click(screen.getByLabelText(SOURCE));
      expect(await screen.findByTitle("Stay from 2027-02-24 10:00")).toBeInTheDocument();
      expect(openOptions()).toEqual(["Stay from 2027-02-24 10:00"]);
    });
  });

  it("CreateRecord_OnAStayBegunSinceThePageOpened_IsDatedInTheList", async () => {
    await inSarajevo(async () => {
      let stays: StayDto[] = [];
      // An older record on a visit with another doctor, which the form's own visits do not hold.
      const list: RecordDto[] = [record(51, { appointmentId: 82, doctorId: 10 })];
      const others = appointment(82, "2027-02-19T08:00:00Z", "Completed", { doctorId: 10 });
      answerRecords({
        list: () => HttpResponse.json(list),
        me: DOCTOR,
        stays: () => HttpResponse.json(stays),
      });
      server.use(
        http.get(`${API}/Appointment`, ({ request }) =>
          HttpResponse.json(new URL(request.url).searchParams.has("doctorId") ? [] : [others]),
        ),
      );
      server.use(
        http.post(`${API}/MedicalRecord`, () => {
          list.push(record(52, { appointmentId: null, admissionId: 81 }));
          return HttpResponse.json(list[1], { status: 201 });
        }),
      );
      const user = await openPage("Doctor");
      await screen.findByRole("button", { name: "Create a record" });
      stays = [STAY]; // admitted meanwhile
      await openCreate(user);
      await choose(user, SOURCE, "Stay from 2027-02-25 10:00");
      await user.click(screen.getByRole("button", { name: "Create" }));
      expect(await screen.findByText("Medical record created")).toBeInTheDocument();

      expect(await sourceOf(52)).toBe("Stay from 2027-02-25 10:00");
      expect(await sourceOf(51)).toBe("Visit 2027-02-19 09:00");
    });
  });

  it("CreateRecord_StaysCannotBeLoaded_ShowsReasonOpensNoForm", async () => {
    answerRecords({
      list: [],
      me: DOCTOR,
      appointments: [VISIT],
      stays: () => problem(500, "Internal Server Error", "Synthetic failure"),
    });
    const user = await openPage("Doctor");

    await user.click(await screen.findByRole("button", { name: "Create a record" }));

    expect(await screen.findByText("Synthetic failure")).toBeInTheDocument();
    expect(screen.queryByLabelText("Diagnosis")).toBeNull();
  });
});

describe("the list names each record's own source @R-167", () => {
  const list = [
    signed(51, { appointmentId: 81 }),
    signed(52, { appointmentId: null, admissionId: 81 }),
    signed(53, { appointmentId: null }),
  ];

  it("RecordList_ShowsVisitStayOrNotRecorded_NeverTheStaysDepartment", async () => {
    await inSarajevo(async () => {
      // The patient has moved to Department B since the record was written.
      answerRecords({
        list,
        me: NURSE,
        appointments: [appointment(80, "2027-02-18T08:00:00Z", "Completed"), VISIT],
        stays: [stay(80, { admittedAt: "2027-02-17T09:00:00Z" }), { ...STAY, departmentId: 2 }],
      });
      await openPage("Nurse");

      expect(await screen.findByText("Stay from 2027-02-25 10:00")).toBeInTheDocument();
      expect([await sourceOf(51), await sourceOf(52), await sourceOf(53)]).toEqual([
        "Visit 2027-02-20 09:00",
        "Stay from 2027-02-25 10:00",
        "Not recorded",
      ]);
      expect((await findRecordRow(52)).textContent).not.toContain("Department");
    });
  });

  it("RecordList_SourcesCannotBeLoaded_ShowsTheKindWithoutADate", async () => {
    const failed = () => problem(500, "Internal Server Error", "Synthetic failure");
    answerRecords({ list, me: NURSE, appointments: failed, stays: failed });
    await openPage("Nurse");

    expect([await sourceOf(51), await sourceOf(52), await sourceOf(53)]).toEqual(["Visit", "Stay", "Not recorded"]);
    expect(screen.queryByText("Synthetic failure")).toBeNull();
  });

  const sourceRequests = (requests: string[]) =>
    requests.filter((request) => /^GET \/api\/(Appointment|Admission)\b/.test(request)).sort();
  const FOR_31 = ["GET /api/Admission?patientId=31", "GET /api/Appointment?patientId=31"];

  it("Sources_AreAskedOnlyForAChosenPatient", async () => {
    answerRecords({ list, me: {}, appointments: [VISIT], stays: [STAY] });
    const requests = recordRequests();
    const settled = trackDispatches();
    signedInAs(["Admin"]);
    const { user } = renderWithStore(<MedicalRecord />);
    await settled();
    expect(await screen.findByText("Choose a patient to see their medical records.")).toBeInTheDocument();
    expect(sourceRequests(requests)).toEqual([]);

    await choose(user, "Patient", "Test Patient 31 (1985-05-20)");

    await findRecordRow(52);
    await waitFor(() => expect(sourceRequests(requests)).toEqual(FOR_31));
  });

  it("Sources_OutsideTheCareTeam_AreNotAskedFor", async () => {
    answerRecords({ list, me: DOCTOR, emergency: { access: "None", grantId: null, endsAt: null } });
    const requests = recordRequests();
    await openPage("Doctor");

    // Positive control (rule 4): the test above finds the same requests for a patient whose records are read.
    expect(await screen.findByText("You are not in this patient's care team")).toBeInTheDocument();
    expect(sourceRequests(requests)).toEqual([]);
  });

  it("EditRecord_OffersNoChangeOfTheSource", async () => {
    const stored = record(51, { appointmentId: null, admissionId: 81 });
    answerRecords({ list: [stored], me: DOCTOR, byId: () => HttpResponse.json(stored), stays: [STAY] });
    const user = await openPage("Doctor");
    await user.click(within(await findRecordRow(51)).getByRole("button", { name: "Edit" }));

    expect(await screen.findByRole("button", { name: "Save" })).toBeInTheDocument();
    expect(screen.getByLabelText("Diagnosis")).toBeEnabled();
    // Positive control: the create form above has the field under this label (rule 4).
    expect(screen.queryByLabelText(SOURCE)).toBeNull();
  });
});
