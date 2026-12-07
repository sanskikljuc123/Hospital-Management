import { getHospitalRoles, type HospitalRole } from "./keycloak";

/**
 * Which hospital roles the API lets call each endpoint behind the catalogue pages. A copy of
 * docs/testing/SECURITY_TESTING.md §2, the single source; `accessMatrix.test.ts` fails when the two differ (R-067,
 * Q-022). The frontend only decides what to show: the API refuses whatever a role may not do (R-005), whether or not
 * a button is shown.
 */
export const ENDPOINT_ROLES = {
  "GET /api/Doctor": ["Admin", "Doctor", "Nurse", "Patient"],
  "POST /api/Doctor": ["Admin"],
  "PUT /api/Doctor/{id}": ["Admin"],
  "DELETE /api/Doctor/{id}": ["Admin"],
  "GET /api/Patient": ["Admin", "Doctor", "Nurse"],
  "POST /api/Patient": ["Admin", "Nurse"],
  "PUT /api/Patient/{id}": ["Admin", "Nurse"],
  "DELETE /api/Patient/{id}": ["Admin"],
  "GET /api/Patient?archived=true": ["Admin"],
  "POST /api/Patient/{id}/restore": ["Admin"],
  "GET /api/Service": ["Admin", "Doctor", "Nurse", "Patient"],
  "POST /api/Service": ["Admin"],
  "PUT /api/Service/{id}": ["Admin"],
  "DELETE /api/Service/{id}": ["Admin"],
} as const satisfies Record<string, readonly HospitalRole[]>;

export type Operation = keyof typeof ENDPOINT_ROLES;
export type Catalogue = "Doctor" | "Patient" | "Service";

/** Several roles give the union of what each allows; no recognised role allows nothing (RISK_REGISTER Q-020). */
export const mayCall = (roles: readonly HospitalRole[], operation: Operation): boolean =>
  roles.some((role) => (ENDPOINT_ROLES[operation] as readonly HospitalRole[]).includes(role));

/** What a catalogue page offers. View opens a row of the loaded list, so it needs the list, not a call by id. */
export type CatalogueActions = { view: boolean; add: boolean; edit: boolean; remove: boolean };

export const catalogueActions = (roles: readonly HospitalRole[], catalogue: Catalogue): CatalogueActions => ({
  view: mayCall(roles, `GET /api/${catalogue}`),
  add: mayCall(roles, `POST /api/${catalogue}`),
  edit: mayCall(roles, `PUT /api/${catalogue}/{id}`),
  remove: mayCall(roles, `DELETE /api/${catalogue}/{id}`),
});

/** The actions of a catalogue page for the signed-in user, read from the current token on every render (Q-015). */
export const useCatalogueActions = (catalogue: Catalogue): CatalogueActions =>
  catalogueActions(getHospitalRoles(), catalogue);

/** Roles that may open the patient registry: the API's Staff policy for GET /api/Patient (SECURITY_TESTING §2). */
export const canOpenPatientList = (roles: readonly HospitalRole[]): boolean => mayCall(roles, "GET /api/Patient");

/** The patient archive (Q-095 A, C): who may list archived patients and restore one. */
export type PatientArchiveActions = { list: boolean; restore: boolean };

export const patientArchiveActions = (roles: readonly HospitalRole[]): PatientArchiveActions => ({
  list: mayCall(roles, "GET /api/Patient?archived=true"),
  restore: mayCall(roles, "POST /api/Patient/{id}/restore"),
});

/** Only an administrator changes a patient's email (RISK_REGISTER Q-073, Q-078); Admin with another role still may (Q-081). */
export const canChangePatientEmail = (roles: readonly HospitalRole[]): boolean => roles.includes("Admin");
