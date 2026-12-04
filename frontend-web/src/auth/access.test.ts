import { describe, expect, it } from "vitest";
import { canChangePatientEmail, canOpenPatientList } from "./access";
import type { HospitalRole } from "./keycloak";

// GET /api/Patient is for Admin, Doctor and Nurse (SECURITY_TESTING §2); several roles give the union and no
// recognised role gives nothing (RISK_REGISTER Q-020). Expected values are literals (assertion rule 2).
const cases: { name: string; roles: HospitalRole[]; expected: boolean }[] = [
  { name: "no recognised role", roles: [], expected: false },
  { name: "Patient only", roles: ["Patient"], expected: false },
  { name: "Admin", roles: ["Admin"], expected: true },
  { name: "Doctor", roles: ["Doctor"], expected: true },
  { name: "Nurse", roles: ["Nurse"], expected: true },
  { name: "Admin and Patient", roles: ["Admin", "Patient"], expected: true },
  { name: "Patient and Nurse", roles: ["Patient", "Nurse"], expected: true },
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
  { name: "Doctor and Nurse", roles: ["Doctor", "Nurse"], expected: false },
  { name: "Admin", roles: ["Admin"], expected: true },
  { name: "Nurse and Admin", roles: ["Nurse", "Admin"], expected: true }, // Admin not first
];

describe("who may change a patient's email @R-067", () => {
  it.each(emailCases)("$name → $expected", ({ roles, expected }) => {
    expect(canChangePatientEmail(roles)).toBe(expected);
  });
});
