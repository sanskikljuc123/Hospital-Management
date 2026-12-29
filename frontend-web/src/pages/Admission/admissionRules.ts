import type { AdmissionActions } from "../../auth/access";
import type { Admission, AdmissionStatus, AdmissionType, Me } from "../../types/Admission";
import type { MedicalRecord } from "../../types/MedicalRecord";
import type { Patient } from "../../types/Patient";

/** The texts of the listed types and of the states (RISK_REGISTER Q-181). */
export const TYPE_LABELS: Record<AdmissionType, string> = {
  Planned: "Planned",
  Emergency: "Emergency",
  FromAnotherHospital: "From another hospital",
};

export type AdmissionAction =
  "transfer" | "changeDoctor" | "discharge" | "cancel" | "lateTransfer" | "reopen" | "correctTransfer";

/**
 * Whether no other stay of the patient is open or ended after this one began: only that one's discharge can be taken
 * back (AdmissionService.cs, Q-182). `stays` are all loaded stays, not the filtered ones; a cancelled one never counts.
 */
export const isLatestStay = (stay: Admission, stays: Admission[]): boolean =>
  !stays.some(
    (other) =>
      other.id !== stay.id &&
      other.patientId === stay.patientId &&
      (other.status === "Admitted" ||
        // A stay without a discharge gives NaN, which is never later.
        Date.parse(other.dischargedAt ?? "") > Date.parse(stay.admittedAt)),
  );

/**
 * The actions of one row, as the API decides them (AdmissionService.cs); the page hides the others and the API still
 * refuses them if called. A doctor acts on open stays in their department now, whoever is responsible, and enters a
 * transfer missed until after the discharge (Q-209); a nurse cancels
 * only an admission of her own, while the department is hers (Q-183, Q-205); an administrator only corrects.
 */
export const rowActions = (
  actions: AdmissionActions,
  me: Me | undefined,
  stay: Admission,
  stays: Admission[],
  departmentGone: boolean,
): AdmissionAction[] => {
  const open = stay.status === "Admitted";
  const ownDepartment = me !== undefined && me.departmentIds.includes(stay.departmentId);
  const asDoctor = open && ownDepartment && me.doctorId !== null;
  const asAdmittingNurse = open && ownDepartment && me.nurseId !== null && stay.admittedByMe;
  const allowed: Record<AdmissionAction, boolean> = {
    transfer: actions.transfer && asDoctor,
    changeDoctor: actions.changeDoctor && asDoctor,
    discharge: actions.discharge && asDoctor,
    cancel: actions.cancel && (asDoctor || asAdmittingNurse),
    lateTransfer: actions.transfer && stay.status === "Discharged" && ownDepartment && me.doctorId !== null,
    reopen: actions.reopen && stay.status === "Discharged" && !departmentGone && isLatestStay(stay, stays),
    correctTransfer: actions.correctTransfer && stay.status !== "Cancelled" && stay.transfers.length > 0,
  };
  return (Object.keys(allowed) as AdmissionAction[]).filter((action) => allowed[action]);
};

export type AdmissionFilters = { status?: AdmissionStatus; departmentId?: number; patientId?: number };

export const matchesFilters = (stay: Admission, filters: AdmissionFilters): boolean =>
  (filters.status === undefined || stay.status === filters.status) &&
  (filters.departmentId === undefined || stay.departmentId === filters.departmentId) &&
  (filters.patientId === undefined || stay.patientId === filters.patientId);

/** When a missed transfer may have happened: after the last one shown, or the admission, and before the discharge (Q-210). */
export const missedTransferPeriod = (stay: Admission): { after: string; before: string } => ({
  after: stay.transfers[stay.transfers.length - 1]?.transferredAt ?? stay.admittedAt,
  before: stay.dischargedAt!,
});

/** A patient with the date of birth, so two of the same name can be told apart (R-166). */
export const patientOption = (patient: Patient): string =>
  `${patient.firstName} ${patient.lastName} (${patient.dateOfBirth})`;

/** The patient of a stay; only the name when the patient list does not hold them (archived, or not loaded). */
export const patientOfStay = (stay: Admission, patients: Patient[]): string => {
  const patient = patients.find((item) => item.id === stay.patientId);
  return patient ? patientOption(patient) : stay.patientName;
};

/**
 * The stays a new record may be written on (Q-179, Q-180): in one of the caller's departments now, open or discharged,
 * never cancelled. A former department or a responsible doctor who left does not count, as the API decides.
 */
export const offeredStays = (stays: Admission[], departmentIds: number[]): Admission[] =>
  stays.filter((stay) => stay.status !== "Cancelled" && departmentIds.includes(stay.departmentId));

/**
 * Whether the doctor the new record would belong to already has an open draft on the stay, which the API refuses (409):
 * the caller, or for a nurse the doctor responsible now.
 */
export const hasOpenDraft = (stay: Admission, records: MedicalRecord[], callerDoctorId: number | null): boolean =>
  records.some(
    (record) =>
      record.admissionId === stay.id &&
      record.status === "Draft" &&
      record.doctorId === (callerDoctorId ?? stay.responsibleDoctorId),
  );
