import type { HospitalRole } from "./keycloak";

/** Roles that may open the patient registry: the API's Staff policy for GET /api/Patient (SECURITY_TESTING §2). */
const PATIENT_LIST_ROLES: readonly HospitalRole[] = ["Admin", "Doctor", "Nurse"];

/** Several roles give the union of what each allows; no recognised role allows nothing (RISK_REGISTER Q-020). */
export const canOpenPatientList = (roles: readonly HospitalRole[]): boolean =>
  roles.some((role) => PATIENT_LIST_ROLES.includes(role));
