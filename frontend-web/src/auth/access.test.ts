import { describe, expect, it } from "vitest";
import { canOpenPatientList } from "./access";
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
