import { useEffect, useState } from "react";
import { message } from "antd";
import DrawerComponent from "../../components/atoms/drawer/DrawerComponent";
import DoctorDetails from "./content/Details/DoctorDetails";
import DoctorForm from "./content/Form/DoctorForm";
import { useSelector } from "react-redux";
import { Doctor } from "../../types/Dctor";
import { store } from "../../store/store";
import {
  fetchDepartments,
  selectDepartments,
  selectDepartmentsStatus,
} from "../../features/department/departmentSlice";
import { fetchServices, selectServices, selectServicesListStatus } from "../../features/service/serviceSlice";
import {
  addDoctor,
  deleteDoctor,
  fetchDoctor,
  fetchDoctors,
  selectDoctors,
  selectDoctorsListError,
  selectStatus,
  updateDoctor,
} from "../../features/doctor/doctorSlice";
import Doctors from "./template/Doctors";

/** Loads the list; a list that cannot be loaded says so, in a toast and in the page (UI_TEST_DESIGN D-6, D-23). */
const loadDoctors = () =>
  store
    .dispatch(fetchDoctors())
    .unwrap()
    .catch((error: string) => message.error(error));

const Doctorc: React.FC = () => {
  const listError = useSelector(selectDoctorsListError);
  const doctors = useSelector(selectDoctors);
  const status = useSelector(selectStatus);
  const departments = useSelector(selectDepartments);
  const departmentsStatus = useSelector(selectDepartmentsStatus);
  const services = useSelector(selectServices);
  const servicesStatus = useSelector(selectServicesListStatus);
  const [isDrawerOpen, setIsDrawerOpen] = useState(false);
  const [doctorDetails, setDoctorDetails] = useState<Doctor>();
  const [doctorToUpdate, setDoctorToUpdate] = useState<Doctor>();
  const [drawerContent, setDrawerContent] = useState<"create" | "update" | "details">();
  const [drawerTitle, setDrawerTitle] = useState<string>("");
  useEffect(() => {
    loadDoctors();
    // A failed department list is shown in the column and the form (Q-118), not as a second error toast.
    store.dispatch(fetchDepartments());
    // The services by name (Q-150); a failed list is shown in the column and the View panel, not as a toast (Q-155).
    store.dispatch(fetchServices());
  }, []);

  return (
    <>
      <Doctors
        doctors={doctors}
        status={status}
        listError={listError}
        handleReload={loadDoctors}
        departments={departments}
        departmentsStatus={departmentsStatus}
        services={services}
        servicesStatus={servicesStatus}
        handleFilterChange={(_filter) => {
          console.log("Filter doctor");
        }}
        handleEditDoctor={(doctor) =>
          // The form starts from the doctor as stored now, not from a row another admin may have changed since
          // (Q-147, as for nurses); if that load fails, the reason is shown and no form opens.
          store
            .dispatch(fetchDoctor(doctor.id))
            .unwrap()
            .then((current) => {
              setDoctorToUpdate(current);
              setDrawerContent("update");
              setDrawerTitle("Edit doctor");
              setIsDrawerOpen(true);
            })
            .catch((error: string) => message.error(error))
        }
        handleDeleteDoctor={(id) => {
          // The row goes only when the API confirms; a refusal (e.g. 409, still in use) is shown (D-6).
          store
            .dispatch(deleteDoctor(String(id)))
            .unwrap()
            .then(() => message.success("Doctor deleted"))
            .catch((error: string) => message.error(error));
        }}
        handleViewDoctor={(doctor) => {
          setDoctorDetails(doctor);
          setDrawerContent("details");
          setDrawerTitle("Doctor Details");
          setIsDrawerOpen(true);
        }}
        handleCreateDoctor={() => {
          setDrawerContent("create");
          setDrawerTitle("Create doctor");
          setIsDrawerOpen(true);
        }}
      />
      <DrawerComponent
        isOpen={isDrawerOpen}
        content={
          drawerContent === "create" || drawerContent === "update" ? (
            <DoctorForm
              onSubmit={async (doctor) => {
                // The drawer closes only when the API saved the doctor; otherwise it stays open with the
                // user's input, and the form shows the API's reason at its field or as a message (UI_TEST_DESIGN D-6).
                if (drawerContent === "create") await store.dispatch(addDoctor(doctor)).unwrap();
                else await store.dispatch(updateDoctor(doctor)).unwrap();
                message.success(drawerContent === "create" ? "Doctor created" : "Doctor saved");
                setIsDrawerOpen(false);
              }}
              doctor={drawerContent === "update" ? doctorToUpdate : undefined}
            />
          ) : (
            <DoctorDetails
              doctor={doctorDetails!}
              departments={departments}
              departmentsStatus={departmentsStatus}
              services={services}
              servicesStatus={servicesStatus}
            />
          )
        }
        handleClose={() => setIsDrawerOpen(false)}
        title={drawerTitle}
      />
    </>
  );
};
export default Doctorc;
