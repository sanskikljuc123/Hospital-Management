import type { MedicalRecord, Vitals } from "../../types/MedicalRecord";
import type { Admission } from "../../types/Admission";
import type { Appointment } from "../../types/Appointment";
import { formatLocal } from "../Appointment/localTime";

/**
 * The appointments a new record may refer to (RISK_REGISTER Q-111): ones that have started, and that were neither
 * cancelled nor missed (NoShow), as the API refuses a record for those with 409 (F-08.4).
 */
export const recordableAppointments = (appointments: Appointment[], now: number): Appointment[] =>
  appointments.filter(
    (appointment) =>
      Date.parse(appointment.scheduledAt) <= now &&
      appointment.status !== "Cancelled" &&
      appointment.status !== "NoShow",
  );

/** The visits and stays the page has read, to name the sources of the listed records. */
export type Sources = { appointments: Appointment[]; stays: Admission[] };

export const visitLabel = (visit: Appointment): string => `Visit ${formatLocal(visit.scheduledAt)}`;
export const stayLabel = (stay: Admission): string => `Stay from ${formatLocal(stay.admittedAt)}`;
export const NO_SOURCE = "Not recorded";

/**
 * What a record documents: its own visit or stay with the date, without one when that was not loaded, and "Not
 * recorded" on an old record. Never the stay's department: the patient may have moved since the record (R-167).
 */
export const sourceLabel = (record: MedicalRecord, sources: Sources): string => {
  if (record.appointmentId != null) {
    const visit = sources.appointments.find((item) => item.id === record.appointmentId);
    return visit ? visitLabel(visit) : "Visit";
  }
  if (record.admissionId != null) {
    const stay = sources.stays.find((item) => item.id === record.admissionId);
    return stay ? stayLabel(stay) : "Stay";
  }
  return NO_SOURCE;
};

/** An empty text is sent as null, never "" (RISK_REGISTER Q-112): "" and null are different values to the API. */
export const orNull = (text: string | null | undefined): string | null =>
  text === undefined || text === "" ? null : text;

/** The API's limits for each vital sign (MedicalRecordVitalsDto, Q-160), so the form refuses exactly what the API would. */
export const VITAL_LIMITS = {
  systolicMmHg: { label: "Systolic", unit: "mmHg", min: 50, max: 300, decimals: 0 },
  diastolicMmHg: { label: "Diastolic", unit: "mmHg", min: 20, max: 200, decimals: 0 },
  pulseBpm: { label: "Pulse", unit: "bpm", min: 20, max: 300, decimals: 0 },
  temperatureC: { label: "Temperature", unit: "°C", min: 30, max: 45, decimals: 1 },
  spO2Percent: { label: "SpO2", unit: "%", min: 50, max: 100, decimals: 0 },
  weightKg: { label: "Weight", unit: "kg", min: 0.2, max: 500, decimals: 1 },
} as const satisfies Record<keyof Vitals, { label: string; unit: string; min: number; max: number; decimals: number }>;

export const VITAL_FIELDS = Object.keys(VITAL_LIMITS) as (keyof Vitals)[];

/** Whether a value fits the API's limit and number of decimals (Q-160, R-143); the limits themselves are allowed. */
export const vitalFits = (field: keyof Vitals, value: number): boolean => {
  const { min, max, decimals } = VITAL_LIMITS[field];
  const scaled = value * 10 ** decimals;
  // Math.round copes with binary fractions such as 36.6 * 10 = 365.99999999999994.
  // Stryker disable next-line EqualityOperator: equivalent; a typed value is never exactly 1e-9 away from a whole number.
  const wholeSteps = Math.abs(scaled - Math.round(scaled)) < 1e-9;
  return value >= min && value <= max && wholeSteps;
};

/** The record's vital signs as the API stores them; a missing one is null. */
export const vitalsOf = (record: Partial<Vitals>): Vitals => ({
  systolicMmHg: record.systolicMmHg ?? null,
  diastolicMmHg: record.diastolicMmHg ?? null,
  pulseBpm: record.pulseBpm ?? null,
  temperatureC: record.temperatureC ?? null,
  spO2Percent: record.spO2Percent ?? null,
  weightKg: record.weightKg ?? null,
});

/** The vital signs with their units, e.g. "120/80 mmHg · 72 bpm · 37.2 °C · SpO2 98 % · 70.5 kg"; "" when none. */
export const formatVitals = (record: Partial<Vitals>): string => {
  const v = vitalsOf(record);
  const parts: string[] = [];
  if (v.systolicMmHg !== null && v.diastolicMmHg !== null) parts.push(`${v.systolicMmHg}/${v.diastolicMmHg} mmHg`);
  if (v.pulseBpm !== null) parts.push(`${v.pulseBpm} bpm`);
  if (v.temperatureC !== null) parts.push(`${v.temperatureC.toFixed(1)} °C`);
  if (v.spO2Percent !== null) parts.push(`SpO2 ${v.spO2Percent} %`);
  if (v.weightKg !== null) parts.push(`${v.weightKg.toFixed(1)} kg`);
  return parts.join(" · ");
};

/** "Doctor Ann Lee" or "Nurse Emily Carter" (Q-162); null when the API names nobody. */
export const editorLabel = (name: string | null | undefined, role: MedicalRecord["lastEditedByRole"]): string | null =>
  name && role ? `${role} ${name}` : null;
