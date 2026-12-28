export type AdmissionType = "Planned" | "Emergency" | "FromAnotherHospital";
export type AdmissionStatus = "Admitted" | "Discharged" | "Cancelled";

/** One move of a stay to another department (AdmissionTransferredDto). */
export type AdmissionTransferred = { fromDepartmentId: number; toDepartmentId: number; transferredAt: string };

/** A stay as the API returns it (AdmissionDto): no clinical content. Times are UTC strings. */
export type Admission = {
  id: number;
  patientId: number;
  patientName: string;
  departmentId: number;
  responsibleDoctorId: number;
  responsibleDoctorName: string;
  type: AdmissionType;
  status: AdmissionStatus;
  admittedAt: string;
  dischargedAt?: string | null;
  /** Whether the signed-in user admitted this patient; nobody else is named (RISK_REGISTER Q-205). */
  admittedByMe: boolean;
  /** The moves between departments, the earliest first (Q-178). */
  transfers: AdmissionTransferred[];
};

/** The body of POST /api/Admission; without admittedAt the server uses now (Q-180). */
export type AdmissionCreate = {
  patientId: number;
  departmentId: number;
  responsibleDoctorId: number;
  type: AdmissionType;
  admittedAt?: string;
};

export type AdmissionTransfer = { departmentId: number; responsibleDoctorId: number; transferredAt?: string };
export type AdmissionResponsibleDoctor = { responsibleDoctorId: number };
export type AdmissionDischarge = { dischargedAt?: string };
export type AdmissionDischargeCorrection = { reason: string };
/** departmentId is the wrong department, where the patient is now (Q-196). */
export type AdmissionTransferCorrection = { departmentId: number; reason: string };

/** The caller's own profile as the pages need it (CurrentUserDto): the links, and where they work now (Q-204). */
export type Me = {
  patientId: number | null;
  doctorId: number | null;
  nurseId: number | null;
  departmentIds: number[];
};
