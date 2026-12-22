import { describe, expect, it } from "vitest";
import { canChangePatientEmail, canOpenPatientList, medicalRecordActions, patientArchiveActions } from "./access";
import type { HospitalRole } from "./keycloak";

// GET /api/Patient is for Admin, Doctor and Nurse (SECURITY_TESTING §2); no recognised role gives nothing (RISK_REGISTER
// Q-020). Every account has one role (Q-115): only a few safety cases with two roles are kept. Expected values are literals (assertion rule 2).
const cases: { name: string; roles: HospitalRole[]; expected: boolean }[] = [
  { name: "no recognised role", roles: [], expected: false },
  { name: "Patient only", roles: ["Patient"], expected: false },
  { name: "Admin", roles: ["Admin"], expected: true },
  { name: "Doctor", roles: ["Doctor"], expected: true },
  { name: "Nurse", roles: ["Nurse"], expected: true },
];

describe("who may open the patient list @R-067", () => {
  it.each(cases)("$name → $expected", ({ roles, expected }) => {
    expect(canOpenPatientList(roles)).toBe(expected);
  });
});

// Only Admin changes a patient's email (RISK_REGISTER Q-073, Q-078); holding Admin is enough (Q-081). Literals (rule 2).
const emailCases: { name: string; roles: HospitalRole[]; expected: boolean }[] = [
  { name: "no recognised role", roles: [], expected: false },
  { name: "Patient only", roles: ["Patient"], expected: false },
  { name: "Nurse", roles: ["Nurse"], expected: false },
  { name: "Doctor", roles: ["Doctor"], expected: false },
  { name: "Admin", roles: ["Admin"], expected: true },
];

describe("who may change a patient's email @R-067", () => {
  it.each(emailCases)("$name → $expected", ({ roles, expected }) => {
    expect(canChangePatientEmail(roles)).toBe(expected);
  });
});

// GET /api/Patient?archived=true and POST /api/Patient/{id}/restore are Admin only (SECURITY_TESTING §2). Kept safety
// case: a patient account given a staff role by mistake still gets no archive (Q-115). Literals (rule 2).
const archiveCases: { name: string; roles: HospitalRole[]; expected: { list: boolean; restore: boolean } }[] = [
  { name: "no recognised role", roles: [], expected: { list: false, restore: false } },
  { name: "Patient only", roles: ["Patient"], expected: { list: false, restore: false } },
  { name: "Doctor", roles: ["Doctor"], expected: { list: false, restore: false } },
  { name: "Nurse", roles: ["Nurse"], expected: { list: false, restore: false } },
  { name: "Nurse and Patient", roles: ["Nurse", "Patient"], expected: { list: false, restore: false } },
  { name: "Admin", roles: ["Admin"], expected: { list: true, restore: true } },
];

describe("who may use the patient archive @R-067", () => {
  it.each(archiveCases)("$name → $expected", ({ roles, expected }) => {
    expect(patientArchiveActions(roles)).toEqual(expected);
  });
});

// The Medical records page (RISK_REGISTER Q-106 … Q-111, Q-131): reading for Doctor, Nurse and Patient (own only); create,
// edit, sign and delete a draft for Doctor; history for Doctor and Nurse; an Admin gets nothing.
const recordCases: {
  name: string;
  roles: HospitalRole[];
  expected: {
    listOwnOnly: boolean;
    create: boolean;
    edit: boolean;
    sign: boolean;
    deleteDraft: boolean;
    history: boolean;
    addAddendum: boolean;
    requestCorrection: boolean;
    listCorrections: boolean;
    decideCorrection: boolean;
    withdrawCorrection: boolean;
    emergency: boolean;
  };
}[] = [
  {
    name: "no recognised role",
    roles: [],
    expected: {
      listOwnOnly: false,
      create: false,
      edit: false,
      sign: false,
      deleteDraft: false,
      history: false,
      addAddendum: false,
      requestCorrection: false,
      listCorrections: false,
      decideCorrection: false,
      withdrawCorrection: false,
      emergency: false,
    },
  },
  {
    name: "Admin",
    roles: ["Admin"],
    expected: {
      listOwnOnly: false,
      create: false,
      edit: false,
      sign: false,
      deleteDraft: false,
      history: false,
      addAddendum: false,
      requestCorrection: false,
      listCorrections: false,
      decideCorrection: false,
      withdrawCorrection: false,
      emergency: false,
    },
  },
  {
    name: "Patient only",
    roles: ["Patient"],
    expected: {
      listOwnOnly: true,
      create: false,
      edit: false,
      sign: false,
      deleteDraft: false,
      history: false,
      addAddendum: false,
      requestCorrection: true,
      listCorrections: true,
      decideCorrection: false,
      withdrawCorrection: true,
      emergency: false,
    },
  },
  {
    name: "Nurse",
    roles: ["Nurse"],
    // A nurse writes drafts (Q-158) but never signs; the page offers her no Delete (MedicalRecord.tsx).
    expected: {
      listOwnOnly: false,
      create: true,
      edit: true,
      sign: false,
      deleteDraft: true,
      history: true,
      addAddendum: true,
      requestCorrection: false,
      listCorrections: false,
      decideCorrection: false,
      withdrawCorrection: false,
      emergency: true,
    },
  },
  {
    name: "Doctor",
    roles: ["Doctor"],
    expected: {
      listOwnOnly: false,
      create: true,
      edit: true,
      sign: true,
      deleteDraft: true,
      history: true,
      addAddendum: true,
      requestCorrection: false,
      listCorrections: true,
      decideCorrection: true,
      withdrawCorrection: false,
      emergency: true,
    },
  },
  // Admin may not read records, so only the Patient role counts: own records only (Q-115).
  {
    name: "Admin and Patient",
    roles: ["Admin", "Patient"],
    expected: {
      listOwnOnly: true,
      create: false,
      edit: false,
      sign: false,
      deleteDraft: false,
      history: false,
      addAddendum: false,
      requestCorrection: true,
      listCorrections: true,
      decideCorrection: false,
      withdrawCorrection: true,
      emergency: false,
    },
  },
];

describe("what each role may do on the Medical records page @R-067", () => {
  it.each(recordCases)("$name → $expected", ({ roles, expected }) => {
    expect(medicalRecordActions(roles)).toEqual(expected);
  });
});
