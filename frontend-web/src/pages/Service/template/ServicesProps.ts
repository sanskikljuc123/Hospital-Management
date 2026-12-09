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
}
