import { Patient } from "../../../types/Patient";

export interface PatientsProps {
  patients: Patient[];
  status: "idle" | "loading" | "failed";
  search?: string;
  handleFilterChange: (filter: string) => void;
  handleEditPatient: (patient: Patient) => void;
  handleDeletePatient: (id: number) => void;
  handleViewPatient: (patient: Patient) => void;
  handleCreatePatient: () => void;
  /** Which list is shown; "archived" offers View and Restore only (RISK_REGISTER Q-098). Default "active". */
  view?: PatientView;
  /** Shows the Active / Archived switch; the page passes it for an Admin only (R-067). */
  handleViewChange?: (view: PatientView) => void;
  handleRestorePatient?: (id: number) => void;
  /** Why the list could not be loaded; undefined while it loads or once it has (R-064, UI_TEST_DESIGN D-23). */
  listError?: string;
  /** Asks for the list again ("Try again"). */
  handleReload: () => void;
}

export type PatientView = "active" | "archived";
