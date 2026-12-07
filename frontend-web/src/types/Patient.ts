import { service } from "./Service";

/** A patient as the API returns it (PatientDto; RISK_REGISTER Q-094, Q-095). */
export type Patient = {
  id: number;
  firstName: string;
  lastName: string;
  /** "YYYY-MM-DD": a date without time, never moved by a time zone. */
  dateOfBirth: string;
  /** International E.164 text, e.g. "+38761123456" (Q-016). */
  phone: string;
  email?: string;
  serviceId?: number;
  serviceName?: string;
  /** When the patient was archived (UTC); null for an active patient. */
  archivedAt?: string | null;
  service?: service;
};
