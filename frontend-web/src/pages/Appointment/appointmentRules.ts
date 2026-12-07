import type { AppointmentActions } from "../../auth/access";
import type { Appointment, AppointmentStatus } from "../../types/Appointment";

/**
 * Which actions an appointment's state still allows, as the API decides them (AppointmentService.cs). The page hides
 * the others (RISK_REGISTER Q-099 3); the API still refuses them if called.
 */
export const FINAL: readonly AppointmentStatus[] = ["Completed", "Cancelled", "NoShow"];

export const isFinal = (status: AppointmentStatus): boolean => FINAL.includes(status);

/** An appointment has started once its time is reached: at exactly its start it is started. */
export const hasStarted = (appointment: Appointment, now: number): boolean =>
  Date.parse(appointment.scheduledAt) <= now;

/** The actions of one row: the role's actions narrowed by the appointment's state. Never Delete (Q-099 1). */
export const rowActions = (
  actions: AppointmentActions,
  appointment: Appointment,
  now: number,
): { edit: boolean; cancel: boolean; correct: boolean } => ({
  // A final appointment still takes notes, so Edit stays (AppointmentService.cs: only notes change once final).
  edit: actions.edit,
  cancel: actions.cancel && !isFinal(appointment.status) && !hasStarted(appointment, now),
  correct: actions.correct && correctionTargets(appointment, now).length > 0,
});

/**
 * The statuses an edit may choose. Scheduled and Confirmed at any time; Cancelled only before the start; Completed
 * (Doctor only) and NoShow only from the start. A final appointment keeps its status.
 */
export const statusChoices = (
  actions: AppointmentActions,
  appointment: Appointment,
  now: number,
): AppointmentStatus[] => {
  if (isFinal(appointment.status)) return [appointment.status];
  const started = hasStarted(appointment, now);
  return [
    "Scheduled" as const,
    "Confirmed" as const,
    ...(started ? [] : ["Cancelled" as const]),
    ...(started && actions.complete ? ["Completed" as const] : []),
    ...(started ? ["NoShow" as const] : []),
  ];
};

/**
 * What an Admin may correct a final status to: NoShow and Completed into each other, and a Cancelled appointment
 * back to Scheduled only before its start (AppointmentService.cs, correct-status).
 */
export const correctionTargets = (appointment: Appointment, now: number): AppointmentStatus[] => {
  switch (appointment.status) {
    case "NoShow":
      return ["Completed"];
    case "Completed":
      return ["NoShow"];
    case "Cancelled":
      return hasStarted(appointment, now) ? [] : ["Scheduled"];
    default:
      return [];
  }
};

/** The fixed length of a patient's own booking (RISK_REGISTER Q-099 2, R-089). */
export const PATIENT_BOOKING_MINUTES = 30;

/** The minimum length of a status correction's reason, counted as typed (AppointmentStatusCorrectionDto, Q-062). */
export const CORRECTION_REASON_MIN = 10;
