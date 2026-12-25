import { useEffect, useState } from "react";
import { message } from "antd";
import DrawerComponent from "../../components/atoms/drawer/DrawerComponent";
import { store } from "../../store/store";
import PatientDetails from "./content/Details/PatientDetails";
import PatientForm from "./content/Form/PatientForm";
import Patients from "./template/Patients";
import { useSelector } from "react-redux";
import {
  addPatient,
  deletePatient,
  fetchArchivedPatients,
  fetchPatient,
  fetchPatients,
  restorePatient,
  selectArchivedError,
  selectArchivedPatients,
  selectArchivedStatus,
  selectPatients,
  selectPatientsListError,
  selectStatus,
  updatePatient,
  type RestoreRefusal,
} from "../../features/patient/patientSlice";
import { Patient } from "../../types/Patient";
import { PatientView } from "./template/PatientsProps";
import { getHospitalRoles } from "../../auth/keycloak";
import { patientArchiveActions } from "../../auth/access";

/** Loads the list of a view and reports a refusal instead of looking empty (UI_TEST_DESIGN D-6). */
const loadList = (view: PatientView) =>
  (view === "archived"
    ? store.dispatch(fetchArchivedPatients()).unwrap()
    : store.dispatch(fetchPatients()).unwrap()
  ).catch((error: string) => message.error(error));

const PatientC: React.FC = () => {
  const activePatients = useSelector(selectPatients);
  const activeStatus = useSelector(selectStatus);
  const archivedPatients = useSelector(selectArchivedPatients);
  const archivedStatus = useSelector(selectArchivedStatus);
  const activeListError = useSelector(selectPatientsListError);
  const archivedError = useSelector(selectArchivedError);
  // Only an Admin may list and restore archived patients; others get no switch (R-067, Q-098).
  const archive = patientArchiveActions(getHospitalRoles());
  const [view, setView] = useState<PatientView>("active");
  // Each view shows only its own list, so a late answer for the other view never lands here (R-085).
  const patients = view === "archived" ? archivedPatients : activePatients;
  const status = view === "archived" ? archivedStatus : activeStatus;
  const listError = view === "archived" ? archivedError : activeListError;
  const [isDrawerOpen, setIsDrawerOpen] = useState(false);
  const [patientDetails, setPatientDetails] = useState<Patient>();
  const [patientToUpdate, setPatientToUpdate] = useState<Patient>();
  const [drawerContent, setDrawerContent] = useState<"create" | "update" | "details">();
  const [drawerTitle, setDrawerTitle] = useState<string>("");
  useEffect(() => {
    // A list that cannot be loaded says so, instead of looking empty (UI_TEST_DESIGN D-6).
    loadList("active");
  }, []);

  return (
    <>
      <Patients
        patients={patients}
        status={status}
        listError={listError}
        handleReload={() => loadList(view)}
        view={view}
        handleViewChange={
          archive.list
            ? (next) => {
                // Each switch loads the chosen list again, so it shows what the API holds now (Q-098).
                setView(next);
                loadList(next);
              }
            : undefined
        }
        handleRestorePatient={(id) => {
          store
            .dispatch(restorePatient(id))
            .unwrap()
            .then(() => message.success("Patient restored"))
            .catch((refusal: RestoreRefusal) => {
              message.error(refusal.message);
              // Restored or removed meanwhile (409, 404): reload, so the list matches the API. A 403 keeps the
              // list as it is (Q-098).
              if (refusal.status === 409 || refusal.status === 404) loadList("archived");
            });
        }}
        handleFilterChange={(_filter) => {
          console.log("Filter Patient");
        }}
        handleEditPatient={(patient) => {
          // The form starts from the patient as stored now, so it never sends an email changed since the list was
          // loaded (Q-082); if that load fails, the reason is shown and the form stays closed (Q-087, D-6).
          store
            .dispatch(fetchPatient(patient.id))
            .unwrap()
            .then((current) => {
              setPatientToUpdate(current);
              setDrawerContent("update");
              setDrawerTitle("Edit patient");
              setIsDrawerOpen(true);
            })
            .catch((error: string) => message.error(error));
        }}
        handleDeletePatient={(id) => {
          // The row goes only when the API confirms; a refusal (e.g. 409, still in use) is shown (D-6).
          store
            .dispatch(deletePatient(String(id)))
            .unwrap()
            .then(() => message.success("Patient archived"))
            .catch((error: string) => message.error(error));
        }}
        handleViewPatient={(patient) => {
          setPatientDetails(patient);
          setDrawerContent("details");
          setDrawerTitle("patient Details");
          setIsDrawerOpen(true);
        }}
        handleCreatePatient={() => {
          setDrawerContent("create");
          setDrawerTitle("Create patient");
          setIsDrawerOpen(true);
        }}
      />
      <DrawerComponent
        isOpen={isDrawerOpen}
        content={
          drawerContent === "create" || drawerContent === "update" ? (
            <PatientForm
              onSubmit={async (patient) => {
                // The drawer closes only when the API saved the patient; otherwise it stays open with the
                // user's input and shows the API's reason (UI_TEST_DESIGN D-6).
                try {
                  if (drawerContent === "create") await store.dispatch(addPatient(patient)).unwrap();
                  else if (drawerContent === "update") await store.dispatch(updatePatient(patient)).unwrap();
                  message.success(drawerContent === "create" ? "Patient created" : "Patient saved");
                  setIsDrawerOpen(false);
                } catch (error) {
                  message.error(error as string);
                }
              }}
              patient={drawerContent === "update" ? patientToUpdate : undefined}
            />
          ) : (
            <PatientDetails patient={patientDetails!} />
          )
        }
        handleClose={() => setIsDrawerOpen(false)}
        title={drawerTitle}
      />
    </>
  );
};
export default PatientC;
