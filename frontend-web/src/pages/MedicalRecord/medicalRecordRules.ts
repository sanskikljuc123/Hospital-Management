import type { Appointment } from "../../types/Appointment";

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

/** An empty text is sent as null, never "" (RISK_REGISTER Q-112): "" and null are different values to the API. */
export const orNull = (text: string | null | undefined): string | null =>
  text === undefined || text === "" ? null : text;
