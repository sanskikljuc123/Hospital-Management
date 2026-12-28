import type { Department } from "../../../types/Department";
import type { DepartmentsStatus } from "../../../features/department/departmentSlice";
import type { ServicesStatus } from "../../../features/service/serviceSlice";
import { Doctor } from "../../../types/Dctor";
import type { service } from "../../../types/Service";

export interface DoctorsProps {
  doctors: Doctor[];
  status: "idle" | "loading" | "failed";
  /** For the Department column (Q-118 … Q-120). */
  departments: Department[];
  departmentsStatus: DepartmentsStatus;
  /** For the Services column (Q-150, Q-153 … Q-156). */
  services: service[];
  servicesStatus: ServicesStatus;
  search?: string;
  handleFilterChange: (filter: string) => void;
  handleEditDoctor: (doctor: Doctor) => void;
  handleDeleteDoctor: (id: number) => void;
  handleViewDoctor: (doctor: Doctor) => void;
  handleCreateDoctor: () => void;
  /** Why the list could not be loaded; undefined while it loads or once it has (R-064, UI_TEST_DESIGN D-23). */
  listError?: string;
  /** Asks for the list again ("Try again"). */
  handleReload: () => void;
}
