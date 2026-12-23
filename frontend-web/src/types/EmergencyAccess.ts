/** Why a doctor or nurse outside the care team opens a patient's records (EmergencyAccessReason, contracts/openapi.json). */
export type EmergencyReason = "PatientInEmergencyDepartment" | "PatientUnconscious" | "UrgentConsultation" | "Other";

/** Body of POST /api/EmergencyAccess (EmergencyAccessCreateDto): only the patient, the reason and, with Other, its text. */
export type EmergencyAccessCreate = { patientId: number; reason: EmergencyReason; reasonText?: string };

/** The caller's own access to one patient's records (EmergencyAccessStatusDto, R-156). */
export type EmergencyAccessStatus = {
  access: "CareTeam" | "Emergency" | "None";
  grantId: number | null;
  endsAt: string | null;
};

/** An opened access (EmergencyAccessGrantDto): from now until exactly 24 hours later (Q-170). */
export type EmergencyAccessGrant = { id: number; patientId: number; startsAt: string; endsAt: string };
