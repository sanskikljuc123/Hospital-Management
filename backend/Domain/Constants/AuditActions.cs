namespace Domain.Constants
{
    public static class AuditActions
    {
        public const string UserLogin = "User.Login";
        public const string UserProvisioned = "User.Provisioned";
        public const string UserActivated = "User.Activated";
        public const string UserDeactivated = "User.Deactivated";
        public const string UserLinked = "User.Linked";
        /// <summary>An account was linked to its patient record at sign-in, by email (RISK_REGISTER Q-105).</summary>
        public const string UserAutoLinked = "User.AutoLinked";
        public const string AppointmentCreated = "Appointment.Created";
        public const string AppointmentUpdated = "Appointment.Updated";
        public const string AppointmentDeleted = "Appointment.Deleted";
        public const string AppointmentStatusCorrected = "Appointment.StatusCorrected";
        /// <summary>A stay was opened, ended or undone (F-22): ids, the department and times only, never clinical content.</summary>
        public const string AdmissionCreated = "Admission.Created";
        public const string AdmissionDischarged = "Admission.Discharged";
        public const string AdmissionCancelled = "Admission.Cancelled";
        /// <summary>The patient moved to another department, with the former one, the new doctor and the time (Q-178).</summary>
        public const string AdmissionTransferred = "Admission.Transferred";
        /// <summary>Another doctor of the same department became responsible, with the former one (Q-187).</summary>
        public const string AdmissionResponsibleDoctorChanged = "Admission.ResponsibleDoctorChanged";
        /// <summary>An administrator reopened a mistaken discharge, with the previous time and the reason (Q-185).</summary>
        public const string AdmissionDischargeCorrected = "Admission.DischargeCorrected";
        /// <summary>An administrator undid a transfer, with both departments and doctors, its time and the reason (Q-196).</summary>
        public const string AdmissionTransferCorrected = "Admission.TransferCorrected";
        public const string MedicalRecordCreated = "MedicalRecord.Created";
        public const string MedicalRecordUpdated = "MedicalRecord.Updated";
        /// <summary>The doctor of the record's appointment signed it; from then on it never changes (R-100).</summary>
        public const string MedicalRecordSigned = "MedicalRecord.Signed";
        /// <summary>The author deleted a draft; it is hidden, its history is kept (Q-135, R-105).</summary>
        public const string MedicalRecordDraftDeleted = "MedicalRecord.DraftDeleted";
        /// <summary>An addendum was added to a signed record (Q-163); the entry holds ids and the field, never the text.</summary>
        public const string MedicalRecordAddendumAdded = "MedicalRecord.AddendumAdded";
        /// <summary>A patient asked for a correction of a signed record (Q-164); never the text.</summary>
        public const string MedicalRecordCorrectionRequested = "MedicalRecord.CorrectionRequested";
        public const string MedicalRecordCorrectionAccepted = "MedicalRecord.CorrectionAccepted";
        /// <summary>A doctor refused a correction request; never the reason (Q-167).</summary>
        public const string MedicalRecordCorrectionRefused = "MedicalRecord.CorrectionRefused";
        public const string MedicalRecordCorrectionWithdrawn = "MedicalRecord.CorrectionWithdrawn";
        public const string PatientCreated = "Patient.Created";
        public const string PatientUpdated = "Patient.Updated";
        /// <summary>A patient was archived instead of deleted (RISK_REGISTER Q-094, Q-095 I).</summary>
        public const string PatientArchived = "Patient.Archived";
        public const string PatientRestored = "Patient.Restored";
        public const string DoctorCreated = "Doctor.Created";
        public const string DoctorUpdated = "Doctor.Updated";
        public const string DoctorDeleted = "Doctor.Deleted";
        public const string ServiceCreated = "Service.Created";
        public const string ServiceUpdated = "Service.Updated";
        public const string ServiceDeleted = "Service.Deleted";
        public const string DepartmentCreated = "Department.Created";
        public const string DepartmentUpdated = "Department.Updated";
        public const string DepartmentDeleted = "Department.Deleted";
        public const string NurseCreated = "Nurse.Created";
        public const string NurseUpdated = "Nurse.Updated";
        /// <summary>A nurse was assigned to another department until a set end (Q-140 5, R-109).</summary>
        public const string NurseAssigned = "Nurse.Assigned";
        /// <summary>An administrator ended a nurse's assignment before its planned end.</summary>
        public const string NurseAssignmentEnded = "Nurse.AssignmentEnded";
        /// <summary>
        /// A doctor or nurse outside the care team opened emergency access to a patient (Q-170, Q-172): on the patient,
        /// with the grant id, the reason (and the description with Other) and the end; never clinical content.
        /// </summary>
        public const string EmergencyAccessGranted = "EmergencyAccess.Granted";
        /// <summary>One read under emergency access (list, record or history), on the patient, with ids only (Q-172).</summary>
        public const string EmergencyAccessRead = "EmergencyAccess.Read";
        /// <summary>The holder or an administrator ended an emergency access before its 24 hours (Q-170, Q-173).</summary>
        public const string EmergencyAccessEnded = "EmergencyAccess.Ended";
    }
}
