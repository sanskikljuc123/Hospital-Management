import type { Department } from "../types/Department";
import type { DepartmentsStatus } from "../features/department/departmentSlice";

// The texts of RISK_REGISTER Q-118, Q-120 and Q-125.
export const NO_DEPARTMENT = "No department";
export const UNKNOWN_DEPARTMENT = "Unknown department";
export const DEPARTMENT_UNAVAILABLE = "Department unavailable";

/**
 * What a table, a drawer or the picker shows for a doctor's or service's department: its name; "No department" when
 * it has none; "Department unavailable" when the list could not be loaded; "Unknown department" when the list has no
 * such department (deleted after loading, Q-120); nothing while the list loads, so no department reads as unknown.
 */
export const departmentLabel = (
  departmentId: number | null | undefined,
  departments: Department[],
  status: DepartmentsStatus,
): string => {
  if (departmentId == null) return NO_DEPARTMENT;
  if (status === "failed") return DEPARTMENT_UNAVAILABLE;
  if (status !== "loaded") return "";
  return departments.find((department) => department.id === departmentId)?.name ?? UNKNOWN_DEPARTMENT;
};

/**
 * The picker's options: every department by name, in the API's order. A stored department missing from the list is
 * kept as an option of its own, so the form sends it back unchanged and the API decides (Q-118, Q-120).
 */
export const departmentOptions = (
  departments: Department[],
  storedId: number | null | undefined,
  status: DepartmentsStatus,
): { value: number; label: string }[] => {
  const options = departments.map((department) => ({ value: department.id, label: department.name }));
  return storedId != null && !departments.some((department) => department.id === storedId)
    ? [...options, { value: storedId, label: departmentLabel(storedId, departments, status) }]
    : options;
};
