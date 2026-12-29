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
  // The department column and picker read the list; only Swagger changes departments (Q-117, Q-126).
  "GET /api/Department": ["Admin", "Doctor", "Nurse", "Patient"],
  "POST /api/Service": ["Admin"],
  "PUT /api/Service/{id}": ["Admin"],
  "DELETE /api/Service/{id}": ["Admin"],
  "GET /api/Appointment": ["Admin", "Doctor", "Nurse", "Patient"],
  "GET /api/Appointment/{id}": ["Admin", "Doctor", "Nurse", "Patient"],
  "POST /api/Appointment": ["Admin", "Doctor", "Nurse", "Patient"],
  "PUT /api/Appointment/{id}": ["Admin", "Doctor", "Nurse"],
  "PUT /api/Appointment/{id} status: Completed": ["Doctor"],
  "POST /api/Appointment/{id}/cancel": ["Admin", "Doctor", "Nurse", "Patient"],
  "POST /api/Appointment/{id}/correct-status": ["Admin"],
  // The stays (F-22): "Own department" in §2 also needs the stay in a department the account works in now, and a nurse
  // cancels only an admission of her own; the page compares both with /User/me and the stay (Q-204, Q-205).
  "GET /api/Admission": ["Admin", "Doctor", "Nurse", "Patient"],
  "POST /api/Admission": ["Doctor", "Nurse"],
  "POST /api/Admission/{id}/transfer": ["Doctor"],
  "POST /api/Admission/{id}/responsible-doctor": ["Doctor"],
  "POST /api/Admission/{id}/discharge": ["Doctor"],
  "POST /api/Admission/{id}/cancel": ["Doctor", "Nurse"],
  "POST /api/Admission/{id}/correct-discharge": ["Admin"],
  "POST /api/Admission/{id}/correct-transfer": ["Admin"],
  // "Team or emergency" in §2: a doctor or nurse outside the team reads a patient's records under emergency access
  // (Q-170); the page asks the status endpoint first.
  "GET /api/MedicalRecord": ["Doctor", "Nurse", "Patient"],
  "GET /api/MedicalRecord/{id}": ["Doctor", "Nurse", "Patient"],
  // "Linked" in §2: the API also needs the account linked to a doctor or nurse profile, which the page reads from
  // /User/me. A nurse writes only vital signs and notes of visits in her department (Q-158, Q-159).
  "POST /api/MedicalRecord": ["Doctor", "Nurse"],
  "PUT /api/MedicalRecord/{id}": ["Doctor", "Nurse"],
  // Signing also needs the doctor of the record's visit, deleting the draft's doctor or the nurse who started it; the
  // page compares the record's doctor with the account's and offers a nurse no Delete (Q-131, Q-135).
  "POST /api/MedicalRecord/{id}/sign": ["Doctor"],
  "DELETE /api/MedicalRecord/{id}": ["Doctor", "Nurse"],
  "GET /api/MedicalRecord/{id}/history": ["Doctor", "Nurse"],
  // Phase D (Q-163 … Q-167): the care team adds addenda to signed records, a nurse only on vital signs and notes; a
  // patient asks for a correction of an own signed record and may withdraw it; a doctor of the team answers it.
  "POST /api/MedicalRecord/{id}/addenda": ["Doctor", "Nurse"],
  "POST /api/MedicalRecord/{id}/correction-requests": ["Patient"],
  "GET /api/MedicalRecord/correction-requests": ["Doctor", "Patient"],
  "POST /api/MedicalRecord/correction-requests/{id}/accept": ["Doctor"],
  "POST /api/MedicalRecord/correction-requests/{id}/refuse": ["Doctor"],
  "POST /api/MedicalRecord/correction-requests/{id}/withdraw": ["Patient"],
  // Emergency access (Q-170 … Q-174): a linked doctor or nurse outside the team opens it with a reason; the page reads
  // the caller's own access to the chosen patient, and the holder ends it (an administrator too, through Swagger).
  "POST /api/EmergencyAccess": ["Doctor", "Nurse"],
  "GET /api/EmergencyAccess/patient/{id}": ["Doctor", "Nurse"],
  "POST /api/EmergencyAccess/{id}/end": ["Admin", "Doctor", "Nurse"],
  // Nurse administration (the Nurses page): Admin only (Q-139, Q-140).
  "GET /api/Nurse": ["Admin"],
  "GET /api/Nurse/{id}": ["Admin"],
  "POST /api/Nurse": ["Admin"],
  "PUT /api/Nurse/{id}": ["Admin"],
  "POST /api/Nurse/{id}/assignment": ["Admin"],
  "DELETE /api/Nurse/{id}/assignment": ["Admin"],
} as const satisfies Record<string, readonly HospitalRole[]>;

export type Operation = keyof typeof ENDPOINT_ROLES;

/**
 * Roles of ENDPOINT_ROLES that may call an operation only for their own patient record ("Own" in SECURITY_TESTING §2,
 * RISK_REGISTER Q-102). The API decides whose record it is; the page uses this only to know when a user sees nothing
 * but their own appointments.
 */
export const OWN_ONLY: Partial<Record<Operation, readonly HospitalRole[]>> = {
  "GET /api/Appointment": ["Patient"],
  "GET /api/Appointment/{id}": ["Patient"],
  "POST /api/Appointment": ["Patient"],
  "POST /api/Appointment/{id}/cancel": ["Patient"],
  "GET /api/Admission": ["Patient"],
  "GET /api/MedicalRecord": ["Patient"],
  "GET /api/MedicalRecord/{id}": ["Patient"],
  "POST /api/MedicalRecord/{id}/correction-requests": ["Patient"],
  "GET /api/MedicalRecord/correction-requests": ["Patient"],
  "POST /api/MedicalRecord/correction-requests/{id}/withdraw": ["Patient"],
};

/**
 * True when the user's roles allow the operation, each only for the user's own record (no staff role). A role the
 * operation refuses does not count: Admin and Patient read only their own medical records, as the API answers them
 * (RISK_REGISTER Q-115).
 */
export const onlyOwn = (roles: readonly HospitalRole[], operation: keyof typeof OWN_ONLY): boolean =>
  mayCall(roles, operation) &&
  roles.every(
    (role) =>
      !(ENDPOINT_ROLES[operation] as readonly HospitalRole[]).includes(role) || OWN_ONLY[operation]!.includes(role),
  );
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

/**
 * Whether the doctor list carries each doctor's email, employee number and account: the API sends them to
 * administrators only (SECURITY_TESTING §2, the row of `GET /api/Doctor` with these fields; Q-147 1).
 */
export const seesDoctorStaffFields = (roles: readonly HospitalRole[]): boolean => roles.includes("Admin");

export const useSeesDoctorStaffFields = (): boolean => seesDoctorStaffFields(getHospitalRoles());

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

/** What the Appointments page may offer by role (RISK_REGISTER Q-102); the appointment's state narrows it further. */
export type AppointmentActions = {
  book: boolean;
  /**
   * Sees and books only their own appointments: no patient filter or picker, no patientId in the list, a fixed 30
   * minutes (Q-102 2). The list and the booking are Own for the same roles (SECURITY_TESTING §2, OWN_ONLY).
   */
  listOwnOnly: boolean;
  edit: boolean;
  complete: boolean;
  cancel: boolean;
  correct: boolean;
};

export const appointmentActions = (roles: readonly HospitalRole[]): AppointmentActions => ({
  book: mayCall(roles, "POST /api/Appointment"),
  listOwnOnly: onlyOwn(roles, "GET /api/Appointment"),
  edit: mayCall(roles, "PUT /api/Appointment/{id}"),
  complete: mayCall(roles, "PUT /api/Appointment/{id} status: Completed"),
  cancel: mayCall(roles, "POST /api/Appointment/{id}/cancel"),
  correct: mayCall(roles, "POST /api/Appointment/{id}/correct-status"),
});

/** What the Admissions page may offer by role (F-22); the stay, its department and who admitted narrow it further. */
export type AdmissionActions = {
  /** Sees only their own stays, without cancelled ones: no filters and no actions (Q-181). */
  listOwnOnly: boolean;
  admit: boolean;
  transfer: boolean;
  changeDoctor: boolean;
  discharge: boolean;
  cancel: boolean;
  reopen: boolean;
  correctTransfer: boolean;
};

export const admissionActions = (roles: readonly HospitalRole[]): AdmissionActions => ({
  listOwnOnly: onlyOwn(roles, "GET /api/Admission"),
  admit: mayCall(roles, "POST /api/Admission"),
  transfer: mayCall(roles, "POST /api/Admission/{id}/transfer"),
  changeDoctor: mayCall(roles, "POST /api/Admission/{id}/responsible-doctor"),
  discharge: mayCall(roles, "POST /api/Admission/{id}/discharge"),
  cancel: mayCall(roles, "POST /api/Admission/{id}/cancel"),
  reopen: mayCall(roles, "POST /api/Admission/{id}/correct-discharge"),
  correctTransfer: mayCall(roles, "POST /api/Admission/{id}/correct-transfer"),
});

/**
 * What the Medical records page may offer by role (RISK_REGISTER Q-106 … Q-111). Create and edit also need the account
 * linked to a doctor profile ("Linked" in SECURITY_TESTING §2); the page checks that from /User/me (Q-108).
 */
export type MedicalRecordActions = {
  /** Sees only their own records: no patient picker and no patientId in the list request (Q-106). */
  listOwnOnly: boolean;
  create: boolean;
  edit: boolean;
  sign: boolean;
  deleteDraft: boolean;
  history: boolean;
  /** Adds an addendum to a signed record (Q-163). */
  addAddendum: boolean;
  /** Asks for a correction of an own signed record (Q-164). */
  requestCorrection: boolean;
  /** Sees correction requests: a patient their own, a doctor the open ones of the team (Q-167). */
  listCorrections: boolean;
  /** Accepts or refuses a correction request. */
  decideCorrection: boolean;
  withdrawCorrection: boolean;
  /** Opens emergency access to a patient outside the care team, and reads the own access to the chosen patient (Q-170). */
  emergency: boolean;
};

export const medicalRecordActions = (roles: readonly HospitalRole[]): MedicalRecordActions => ({
  listOwnOnly: onlyOwn(roles, "GET /api/MedicalRecord"),
  create: mayCall(roles, "POST /api/MedicalRecord"),
  edit: mayCall(roles, "PUT /api/MedicalRecord/{id}"),
  sign: mayCall(roles, "POST /api/MedicalRecord/{id}/sign"),
  deleteDraft: mayCall(roles, "DELETE /api/MedicalRecord/{id}"),
  history: mayCall(roles, "GET /api/MedicalRecord/{id}/history"),
  addAddendum: mayCall(roles, "POST /api/MedicalRecord/{id}/addenda"),
  requestCorrection: mayCall(roles, "POST /api/MedicalRecord/{id}/correction-requests"),
  listCorrections: mayCall(roles, "GET /api/MedicalRecord/correction-requests"),
  decideCorrection: mayCall(roles, "POST /api/MedicalRecord/correction-requests/{id}/accept"),
  withdrawCorrection: mayCall(roles, "POST /api/MedicalRecord/correction-requests/{id}/withdraw"),
  emergency: mayCall(roles, "POST /api/EmergencyAccess"),
});
