/** A medical record as the API returns it (MedicalRecordDto). Times are UTC strings. */
export type MedicalRecord = {
  id: number;
  patientId: number;
  patientName?: string | null;
  doctorId: number;
  doctorName?: string | null;
  appointmentId?: number | null;
  diagnosis?: string | null;
  treatment?: string | null;
  notes?: string | null;
  /** A draft until the doctor of its appointment signs it; a signed record never changes (RISK_REGISTER Q-131, R-100). */
  status: "Draft" | "Signed";
  signedByDoctorId?: number | null;
  signedByDoctorName?: string | null;
  signedAt?: string | null;
  createdAt: string;
  updatedAt?: string | null;
  lastEditedByDoctorId?: number | null;
  lastEditedByDoctorName?: string | null;
  revision: number;
};

/** The body of POST /api/MedicalRecord (MedicalRecordCreateDto). The author is the caller, so it has no doctorId. */
export type MedicalRecordCreate = {
  patientId: number;
  /** Every new record documents a visit (Q-131). */
  appointmentId: number;
  /** Optional on a draft; required to sign it. */
  diagnosis: string | null;
  treatment: string | null;
  notes: string | null;
};

/**
 * The body of PUT /api/MedicalRecord/{id} (MedicalRecordUpdateDto): it replaces all three texts (R-059), and names the
 * revision the editor saw, so a save over someone else's newer one is refused with 409 (R-056).
 */
export type MedicalRecordUpdate = {
  revision: number;
  diagnosis: string | null;
  treatment: string | null;
  notes: string | null;
};

/** The body of POST /api/MedicalRecord/{id}/sign: the doctor signs the revision they saw (Q-136). */
export type MedicalRecordSign = { revision: number };

/** One version of a record (MedicalRecordRevisionDto). */
export type MedicalRecordRevision = {
  revision: number;
  diagnosis?: string | null;
  treatment?: string | null;
  notes?: string | null;
  changedFields?: string[] | null;
  editedByDoctorId: number;
  editedByDoctorName?: string | null;
  editedByUserName?: string | null;
  editedAt: string;
};
