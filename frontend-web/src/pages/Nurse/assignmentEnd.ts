import type { Department } from "../../types/Department";
import type { DepartmentsStatus } from "../../features/department/departmentSlice";
import type { Nurse } from "../../types/Nurse";
import { UNKNOWN_DEPARTMENT, departmentLabel } from "../departmentLabel";
import { withOffset } from "../Appointment/localTime";

// The API's texts (NurseService.cs EndNotInFuture, EndTooLate), shown at the field before anything is sent.
export const END_NOT_IN_FUTURE = "An assignment must end in the future";
export const END_TOO_LATE = "An assignment ends at most 14 days after it starts";

/** 14 × 24 hours, as the API counts it: by the instant, not by the calendar (Q-140 5). */
export const MAX_ASSIGNMENT_MS = 14 * 24 * 60 * 60 * 1000;

/**
 * Why a local end date and time cannot end an assignment that starts at `now`, or undefined when it can. The end is
 * read in the browser's zone with the offset of that moment, as the form sends it (R-060, daylight saving).
 */
export const assignmentEndProblem = (date: string, time: string, now: number): string | undefined => {
  const end = Date.parse(withOffset(date, time));
  if (end <= now) return END_NOT_IN_FUTURE;
  if (end > now + MAX_ASSIGNMENT_MS) return END_TOO_LATE;
  return undefined;
};

/**
 * The "Assigned to" cell: empty without an active assignment; "Unknown department" when the assignment is active but
 * its department was deleted (the API keeps it active with no department), never "No department".
 */
export const assignmentLabel = (nurse: Nurse, departments: Department[], status: DepartmentsStatus): string =>
  nurse.assignmentEndsAt == null
    ? ""
    : nurse.assignedDepartmentId == null
      ? UNKNOWN_DEPARTMENT
      : departmentLabel(nurse.assignedDepartmentId, departments, status);
