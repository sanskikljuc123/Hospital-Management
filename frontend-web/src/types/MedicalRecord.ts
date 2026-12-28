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
  /** The record's source: a visit, a stay, or neither on an old record (Q-131, Q-179). */
  appointmentId?: number | null;
  admissionId?: number | null;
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
  /** Corrections added after signing, oldest first (Q-163); empty for a draft. */
  addenda?: Addendum[] | null;
};

/** The fields an addendum can correct (Q-163); a nurse only the vital signs and the notes. */
export const ADDENDUM_FIELDS = [
  "Diagnosis",
  "Treatment",
  "Notes",
  "SystolicMmHg",
  "DiastolicMmHg",
  "PulseBpm",
  "TemperatureC",
  "SpO2Percent",
  "WeightKg",
] as const;
export type AddendumField = (typeof ADDENDUM_FIELDS)[number];

/** An addendum of a signed record (MedicalRecordAddendumDto). For a patient a nurse has no name (Q-165). */
export type Addendum = {
  id: number;
  field: string;
  text: string;
  authorDoctorId?: number | null;
  authorNurseId?: number | null;
  authorName?: string | null;
  authorRole: "Doctor" | "Nurse";
  createdAt: string;
  correctionRequestId?: number | null;
};

/** The body of POST /api/MedicalRecord/{id}/addenda and of accepting a correction request. */
export type AddendumCreate = { field: AddendumField; text: string };

/** A patient's correction request with its outcome (CorrectionRequestDto, Q-164, Q-165). */
export type CorrectionRequest = {
  id: number;
  medicalRecordId: number;
  patientId: number;
  patientName?: string | null;
  text: string;
  status: "Open" | "Accepted" | "Refused" | "Withdrawn";
  createdAt: string;
  responsibleDoctorName?: string | null;
  decidedByDoctorId?: number | null;
  decidedByDoctorName?: string | null;
  decidedAt?: string | null;
  refusalReason?: string | null;
  /** The addendum that answered an accepted request. */
  addendumId?: number | null;
  addendumField?: string | null;
  addendumText?: string | null;
};

/** Exactly one source of a new record: a visit or a stay (F-22.7, R-161, R-167). */
export type RecordSource = { appointmentId: number } | { admissionId: number };

/** The body of POST /api/MedicalRecord (MedicalRecordCreateDto). The author is the caller, so it has no doctorId. */
export type MedicalRecordCreate = {
  patientId: number;
  /** Optional on a draft; required to sign it. A nurse sends null (Q-159). */
  diagnosis: string | null;
  treatment: string | null;
  notes: string | null;
} & RecordSource &
  Vitals;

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
