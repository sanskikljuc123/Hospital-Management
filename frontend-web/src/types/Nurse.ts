/** A nurse profile as the API returns it to an administrator (NurseDto, contracts/openapi.json). */
export type Nurse = {
  id: number;
  firstName: string;
  lastName: string;
  departmentId: number | null;
  /** The department of the assignment that is active now; null without one, or when its department was deleted. */
  assignedDepartmentId: number | null;
  /** When the active assignment ends; null without one. */
  assignmentEndsAt: string | null;
  /** Official email, stored in lower case; null only on a profile created before the field existed (Q-143). */
  email: string | null;
  employeeNumber: string | null;
  /** The user name of the linked account; null until the nurse's first sign-in (Q-143 5). */
  linkedUserName: string | null;
};

/** Create or edit a nurse (NurseSaveDto). PUT replaces every field (R-059). */
export type NurseSave = {
  firstName: string;
  lastName: string;
  departmentId: number | null;
  email: string;
  employeeNumber: string;
};

/** Assign a nurse to another department until `endsAt`, which carries an offset (NurseAssignmentCreateDto, Q-140 5). */
export type NurseAssignmentCreate = { departmentId: number; endsAt: string };

/** An assignment as the API returns it (NurseAssignmentDto). */
export type NurseAssignment = {
  id: number;
  nurseId: number;
  departmentId: number | null;
  startsAt: string;
  endsAt: string;
};
