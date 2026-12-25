import type { Department } from "../../../types/Department";
import type { DepartmentsStatus } from "../../../features/department/departmentSlice";
import { service } from "../../../types/Service";

export interface ServicesProps {
  services: service[];
  status: "idle" | "loading" | "failed";
  /** For the Department column (Q-118 … Q-120). */
  departments: Department[];
  departmentsStatus: DepartmentsStatus;
  search?: string;
  handleFilterChange: (filter: string) => void;
  handleEditService: (service: service) => void;
  handleDeleteService: (id: number) => void;
  handleViewService: (service: service) => void;
  handleCreateService: () => void;
  /** Why the list could not be loaded; undefined while it loads or once it has (R-064, UI_TEST_DESIGN D-23). */
  listError?: string;
  /** Asks for the list again ("Try again"). */
  handleReload: () => void;
}
