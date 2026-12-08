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
  createdAt: string;
  updatedAt?: string | null;
  lastEditedByDoctorId?: number | null;
  lastEditedByDoctorName?: string | null;
  revision: number;
};

/** The body of POST /api/MedicalRecord (MedicalRecordCreateDto). The author is the caller, so it has no doctorId. */
export type MedicalRecordCreate = {
  patientId: number;
  appointmentId: number | null;
  diagnosis: string;
  treatment: string | null;
  notes: string | null;
};

/** The body of PUT /api/MedicalRecord/{id} (MedicalRecordUpdateDto): it replaces all three texts (R-059). */
export type MedicalRecordUpdate = { diagnosis: string; treatment: string | null; notes: string | null };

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
