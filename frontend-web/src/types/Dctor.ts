/** A doctor as the API returns it (DoctorDto, contracts/openapi.json). */
export type Doctor = {
  id: number;
  firstName: string;
  lastName: string;
  /** Administrators only, like the HR data below: left out for every other role (Q-148). */
  birthday?: string | null;
  address?: string | null;
  departmentId?: number | null;
  serviceIds?: number[];
  /** False while the doctor takes no new appointments; the API gives no reason (R-055). */
  acceptsAppointments?: boolean;
  /**
   * HR data, sent to administrators only and left out for every other role (Q-147 1). The email is stored in lower
   * case; both are missing on an older profile that has none yet.
   */
  email?: string | null;
  employeeNumber?: string | null;
  /** Administrators only: the user name of the linked account; missing until the doctor's first sign-in (Q-147). */
  linkedUserName?: string | null;
};
