import type { Department } from "../../../types/Department";
import type { DepartmentsStatus } from "../../../features/department/departmentSlice";
import { Doctor } from "../../../types/Dctor";

export interface DoctorsProps {
  doctors: Doctor[];
  status: "idle" | "loading" | "failed";
  /** For the Department column (Q-118 … Q-120). */
  departments: Department[];
  departmentsStatus: DepartmentsStatus;
  search?: string;
  handleFilterChange: (filter: string) => void;
  handleEditDoctor: (doctor: Doctor) => void;
  handleDeleteDoctor: (id: number) => void;
  handleViewDoctor: (doctor: Doctor) => void;
  handleCreateDoctor: () => void;
}
