import { describe, expect, it } from "vitest";
import { admissionActions } from "../../auth/access";
import type { HospitalRole } from "../../auth/keycloak";
import { moved, stay, type StayDto } from "../../test/admissionTestKit";
import { me, record, signed, type Links } from "../../test/medicalRecordTestKit";
import { hasOpenDraft, isLatestStay, offeredStays, rowActions } from "./admissionRules";

// Which actions a stay offers and on which stays a record may be written (BUSINESS_FLOWS F-22.19, F-22.22; Q-183,
// Q-187, Q-196, Q-205). Expected values are literals (assertion rule 2).
const DISCHARGED = { status: "Discharged", dischargedAt: "2027-02-28T15:00:00Z" } as const;
const CANCELLED = { status: "Cancelled" } as const;
const DOCTOR = { doctorId: 7, departmentIds: [1] };
const NURSE = { nurseId: 12, departmentIds: [1] };

const offered = (role: HospitalRole, links: Links | undefined, row: StayDto, others: StayDto[] = [], gone = false) =>
  rowActions(admissionActions([role]), links && me(links), row, [row, ...others], gone);

describe("a stay offers only the actions its state, its department and the caller allow @R-067 @R-163 @R-166", () => {
  it.each<{ name: string; role: HospitalRole; links?: Links; over?: Partial<StayDto>; expected: string[] }>([
    {
      name: "doctor of the department, not responsible",
      role: "Doctor",
      links: DOCTOR,
      over: { responsibleDoctorId: 10 },
      expected: ["transfer", "changeDoctor", "discharge", "cancel"],
    },
    { name: "responsible doctor elsewhere", role: "Doctor", links: DOCTOR, over: { departmentId: 2 }, expected: [] },
    { name: "doctor, discharged", role: "Doctor", links: DOCTOR, over: DISCHARGED, expected: ["lateTransfer"] },
    {
      name: "doctor elsewhere, discharged",
      role: "Doctor",
      links: DOCTOR,
      over: { ...DISCHARGED, departmentId: 2 },
      expected: [],
    },
    {
      name: "doctor not linked, discharged",
      role: "Doctor",
      links: { departmentIds: [1] },
      over: DISCHARGED,
      expected: [],
    },
    { name: "doctor, cancelled", role: "Doctor", links: DOCTOR, over: CANCELLED, expected: [] },
    { name: "doctor not linked", role: "Doctor", links: { departmentIds: [1] }, expected: [] },
    { name: "links not loaded", role: "Doctor", expected: [] },
    { name: "nurse who admitted", role: "Nurse", links: NURSE, over: { admittedByMe: true }, expected: ["cancel"] },
    { name: "another nurse", role: "Nurse", links: NURSE, expected: [] },
    {
      name: "nurse who admitted, moved on",
      role: "Nurse",
      links: NURSE,
      over: { admittedByMe: true, departmentId: 2 },
      expected: [],
    },
    {
      name: "nurse who admitted, assigned there",
      role: "Nurse",
      links: { nurseId: 12, departmentIds: [1, 2] },
      over: { admittedByMe: true, departmentId: 2 },
      expected: ["cancel"],
    },
    {
      name: "nurse who admitted, discharged",
      role: "Nurse",
      links: NURSE,
      over: { ...DISCHARGED, admittedByMe: true },
      expected: [],
    },
    {
      name: "nurse not linked",
      role: "Nurse",
      links: { departmentIds: [1] },
      over: { admittedByMe: true },
      expected: [],
    },
    {
      name: "patient",
      role: "Patient",
      links: { patientId: 31, departmentIds: [1] },
      over: { admittedByMe: true, transfers: [moved] },
      expected: [],
    },
    { name: "admin, open", role: "Admin", expected: [] },
    { name: "admin, open and moved", role: "Admin", over: { transfers: [moved] }, expected: ["correctTransfer"] },
    { name: "admin, discharged", role: "Admin", over: DISCHARGED, expected: ["reopen"] },
    {
      name: "admin, discharged and moved",
      role: "Admin",
      over: { ...DISCHARGED, transfers: [moved] },
      expected: ["reopen", "correctTransfer"],
    },
    {
      name: "admin, cancelled and moved",
      role: "Admin",
      over: { ...CANCELLED, transfers: [moved] },
      expected: [],
    },
  ])("RowActions_$name", ({ role, links, over, expected }) => {
    expect(offered(role, links, stay(601, over))).toEqual(expected);
  });

  it("Reopen_NotOffered_WhenTheDepartmentIsGone", () => {
    expect(offered("Admin", undefined, stay(601, DISCHARGED), [], true)).toEqual([]);
  });

  it.each<{ name: string; other: Partial<StayDto>; latest: boolean }>([
    { name: "a later open stay", other: { admittedAt: "2027-03-01T07:00:00Z" }, latest: false },
    {
      name: "a later discharged stay",
      other: { ...DISCHARGED, admittedAt: "2027-02-28T15:00:00Z", dischargedAt: "2027-02-28T16:00:00Z" },
      latest: false,
    },
    { name: "a later cancelled stay", other: { ...CANCELLED, admittedAt: "2027-03-01T07:00:00Z" }, latest: true },
    {
      name: "a stay that ended exactly when this one began",
      other: { ...DISCHARGED, admittedAt: "2027-02-27T09:00:00Z", dischargedAt: "2027-02-28T09:00:00Z" },
      latest: true,
    },
    { name: "another patient's open stay", other: { patientId: 32 }, latest: true },
  ])("LatestStay_With_$name", ({ other, latest }) => {
    const row = stay(601, DISCHARGED);

    expect(isLatestStay(row, [row, stay(602, other)])).toBe(latest);
  });
});

describe("a record is offered only the stays the API accepts @R-161 @R-167", () => {
  it("OfferedStays_InOwnDepartmentsNow_NeverCancelled", () => {
    const stays = [
      stay(601),
      stay(602, DISCHARGED),
      stay(603, CANCELLED),
      stay(604, { departmentId: 2, transfers: [moved] }), // came from Department 1
      stay(605, { departmentId: 3 }),
    ];

    expect(offeredStays(stays, [1]).map((item) => item.id)).toEqual([601, 602]);
    expect(offeredStays(stays, [1, 3]).map((item) => item.id)).toEqual([601, 602, 605]);
    expect(offeredStays(stays, [])).toEqual([]);
  });

  const onStay = { appointmentId: null, admissionId: 601 };
  const records = [
    { name: "own draft on this stay", row: record(1, onStay), doctorId: 10, drafted: false },
    { name: "own draft on this stay", row: record(1, onStay), doctorId: 7, drafted: true },
    { name: "the responsible doctor's draft", row: record(1, onStay), doctorId: null, drafted: true },
    { name: "a colleague's draft", row: record(1, { ...onStay, doctorId: 10 }), doctorId: null, drafted: false },
    { name: "a signed record", row: signed(1, onStay), doctorId: 7, drafted: false },
    { name: "a draft on another stay", row: record(1, { ...onStay, admissionId: 602 }), doctorId: 7, drafted: false },
    {
      name: "a draft of a visit with the stay's number",
      row: record(1, { appointmentId: 601 }),
      doctorId: 7,
      drafted: false,
    },
  ];
  it.each(records)("OpenDraft_$name (caller $doctorId) is $drafted", ({ row, doctorId, drafted }) => {
    expect(hasOpenDraft(stay(601), [row], doctorId)).toBe(drafted);
  });
});
