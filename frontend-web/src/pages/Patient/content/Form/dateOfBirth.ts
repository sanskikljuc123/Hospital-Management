import dayjs from "dayjs";

/** The API's oldest date of birth, in years before today (PatientRules.MaxAgeYears, RISK_REGISTER Q-095 F). */
export const MAX_AGE_YEARS = 130;

/** "Today" as the API counts it: the UTC date, not the browser's (PatientServiceImp.cs, R-060). split, not slice (G9). */
export const utcToday = (now: Date): string => now.toISOString().split("T")[0];

/** Why a "YYYY-MM-DD" date of birth is refused, or undefined when the API accepts it (RISK_REGISTER Q-137). */
export function dateOfBirthProblem(value: string, now: Date): string | undefined {
  const today = utcToday(now);
  if (value > today) return "The date of birth cannot be in the future";
  const oldest = dayjs(today).subtract(MAX_AGE_YEARS, "year").format("YYYY-MM-DD");
  if (value < oldest) return `The date of birth cannot be more than ${MAX_AGE_YEARS} years ago`;
  return undefined;
}
