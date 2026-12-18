/**
 * The vital signs of a record, each optional (RISK_REGISTER Q-160): blood pressure in mmHg, pulse in beats per minute,
 * temperature in °C, SpO2 in %, weight in kg.
 */
export type Vitals = {
  systolicMmHg: number | null;
  diastolicMmHg: number | null;
  pulseBpm: number | null;
  temperatureC: number | null;
  spO2Percent: number | null;
  weightKg: number | null;
};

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
  systolicMmHg?: number | null;
  diastolicMmHg?: number | null;
  pulseBpm?: number | null;
  temperatureC?: number | null;
  spO2Percent?: number | null;
  weightKg?: number | null;
  /** A draft until the doctor of its appointment signs it; a signed record never changes (RISK_REGISTER Q-131, R-100). */
  status: "Draft" | "Signed";
  signedByDoctorId?: number | null;
  signedByDoctorName?: string | null;
  signedAt?: string | null;
  createdAt: string;
  updatedAt?: string | null;
  lastEditedByDoctorId?: number | null;
  lastEditedByDoctorName?: string | null;
  lastEditedByNurseId?: number | null;
  /** The latest editor's name and role (Q-162); a patient never gets a nurse's (Q-161). */
  lastEditedByName?: string | null;
  lastEditedByRole?: "Doctor" | "Nurse" | null;
  revision: number;
};

/** The body of POST /api/MedicalRecord (MedicalRecordCreateDto). The author is the caller, so it has no doctorId. */
export type MedicalRecordCreate = {
  patientId: number;
  /** Every new record documents a visit (Q-131). */
  appointmentId: number;
  /** Optional on a draft; required to sign it. A nurse sends null (Q-159). */
  diagnosis: string | null;
  treatment: string | null;
  notes: string | null;
} & Vitals;

/**
 * The body of PUT /api/MedicalRecord/{id} (MedicalRecordUpdateDto): it replaces all three texts and the vital signs
 * (R-059, R-141), and names the revision the editor saw, so a save over someone else's newer one is refused with 409
 * (R-056).
 */
export type MedicalRecordUpdate = {
  revision: number;
  diagnosis: string | null;
  treatment: string | null;
  notes: string | null;
} & Vitals;

/** The body of POST /api/MedicalRecord/{id}/sign: the doctor signs the revision they saw (Q-136). */
export type MedicalRecordSign = { revision: number };

/** One version of a record (MedicalRecordRevisionDto). */
export type MedicalRecordRevision = {
  revision: number;
  diagnosis?: string | null;
  treatment?: string | null;
  notes?: string | null;
  systolicMmHg?: number | null;
  diastolicMmHg?: number | null;
  pulseBpm?: number | null;
  temperatureC?: number | null;
  spO2Percent?: number | null;
  weightKg?: number | null;
  changedFields?: string[] | null;
  /** Exactly one of the two editors is set (Q-162). */
  editedByDoctorId?: number | null;
  editedByDoctorName?: string | null;
  editedByNurseId?: number | null;
  editedByName?: string | null;
  editedByRole?: "Doctor" | "Nurse" | null;
  editedByUserName?: string | null;
  editedAt: string;
};
