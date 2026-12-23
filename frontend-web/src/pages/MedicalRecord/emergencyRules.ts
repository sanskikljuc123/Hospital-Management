import type { EmergencyReason } from "../../types/EmergencyAccess";

/** The reasons as the dialog lists them (Q-171). */
export const REASON_LABELS: Record<EmergencyReason, string> = {
  PatientInEmergencyDepartment: "Patient in the emergency department",
  PatientUnconscious: "Patient unconscious / cannot give information",
  UrgentConsultation: "Urgent consultation",
  Other: "Other",
};

/** The API's rule for the description of Other (Q-171), word for word. */
export const OTHER_TEXT_RULE = "With the reason Other, describe it in 10 to 200 characters other than spaces";
/** At most this many characters in all, spaces included (Q-171, design answer 5). */
export const OTHER_TEXT_LIMIT = 500;

/** Whether a description of Other is valid: 10 to 200 characters other than spaces, at most 500 in all. */
export const validOtherText = (text: string | undefined): boolean => {
  // Counted in UTF-16 units, as the API counts them, so both agree on text outside the basic plane (an emoji is 2).
  const characters = (text ?? "").replace(/\s/g, "").length;
  return characters >= 10 && characters <= 200 && (text ?? "").length <= OTHER_TEXT_LIMIT;
};
