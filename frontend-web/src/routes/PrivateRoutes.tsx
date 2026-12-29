import { Route, Routes, useLocation } from "react-router-dom";
import Service from "../pages/Service/Service";
import Home from "../pages/Home/Home";
import Doctor from "../pages/Doctor/Doctor";
import Patient from "../pages/Patient/Patient";
import Appointment from "../pages/Appointment/Appointment";
import Admission from "../pages/Admission/Admission";
import MedicalRecord from "../pages/MedicalRecord/MedicalRecord";
import Nurse from "../pages/Nurse/Nurse";
import Layout, { Content } from "antd/es/layout/layout";
import NavBar from "../components/NavBar/NavBar";
import SideMenu from "../components/SideMenu/SideMenu";
import { MdOutlineSpaceDashboard } from "react-icons/md";
import { FaUserDoctor } from "react-icons/fa6";
import { MdOutlineSick } from "react-icons/md";
import { RiServiceLine } from "react-icons/ri";
import { MdOutlineEventNote } from "react-icons/md";
import { MdOutlineHotel } from "react-icons/md";
import { MdOutlineMedicalInformation } from "react-icons/md";
import { FaUserNurse } from "react-icons/fa6";
import { getDisplayName, getHospitalRoles, logout } from "../auth/keycloak";
import { canOpenPatientList, mayCall } from "../auth/access";
import PatientListUnavailable from "../pages/Patient/PatientListUnavailable";

const PrivateRouts = () => {
  const location = useLocation();
  // The title follows the address on every render, so it cannot lag behind a navigation.
  const page = menuItems.find((item) => item.key === location.pathname);
  // Only staff may open the patient registry; others get neither the menu item nor the list (RISK_REGISTER Q-018).
  // The title above still comes from the full list, so a patient on /patient sees "Patients List Page" (Q-030).
  const mayOpenPatientList = canOpenPatientList(getHospitalRoles());
  // The Appointments page needs a role that may list appointments; without one it is neither listed nor routed
  // (RISK_REGISTER Q-102, R-067).
  const mayOpenAppointments = mayCall(getHospitalRoles(), "GET /api/Appointment");
  // The stays: every hospital role; without one the page is neither listed nor routed (Q-181, R-067).
  const mayOpenAdmissions = mayCall(getHospitalRoles(), "GET /api/Admission");
  // Clinical content: only roles that may read medical records; an Admin may not (RISK_REGISTER Q-106, R-067).
  const mayOpenMedicalRecords = mayCall(getHospitalRoles(), "GET /api/MedicalRecord");
  // Nurse administration: only a role that may list nurses (Admin) gets the menu item and the route (Q-139, R-067).
  const mayOpenNurses = mayCall(getHospitalRoles(), "GET /api/Nurse");
  const visibleMenuItems = menuItems.filter(
    (item) =>
      (item.key !== "/patient" || mayOpenPatientList) &&
      (item.key !== "/appointment" || mayOpenAppointments) &&
      (item.key !== "/admission" || mayOpenAdmissions) &&
      (item.key !== "/medical-record" || mayOpenMedicalRecords) &&
      (item.key !== "/nurse" || mayOpenNurses),
  );

  // Ends the Keycloak session as well, so the next visit asks for a login again.
  const handelLogOut = () => logout();
  return (
    <>
      <Layout style={{ overflow: "auto", display: "flex", flexDirection: "row", flexWrap: "nowrap", height: "100vh" }}>
        <SideMenu menuItems={visibleMenuItems} logOut={handelLogOut}></SideMenu>

        <Layout>
          <NavBar
            userName={getDisplayName()}
            pageName={page ? `${page.label} Page` : ""}
            userImg=''
            pageIcon={page?.icon}
          />
          <Content
            style={{
              margin: "24px 16px",
              padding: 24,
              minHeight: 280,
            }}
          >
            <Routes>
              <Route path='/' element={<Home />}></Route>
              <Route path='/home' element={<Home />}></Route>
              <Route path='/service' element={<Service />}></Route>
              <Route path='/doctor' element={<Doctor />}></Route>
              {mayOpenAppointments && <Route path='/appointment' element={<Appointment />}></Route>}
              {mayOpenAdmissions && <Route path='/admission' element={<Admission />}></Route>}
              {mayOpenMedicalRecords && <Route path='/medical-record' element={<MedicalRecord />}></Route>}
              {mayOpenNurses && <Route path='/nurse' element={<Nurse />}></Route>}
              <Route path='/patient' element={mayOpenPatientList ? <Patient /> : <PatientListUnavailable />}></Route>
            </Routes>
          </Content>
        </Layout>
      </Layout>
    </>
  );
};
export default PrivateRouts;
const menuItems = [
  { key: "/home", label: "Home", icon: <MdOutlineSpaceDashboard /> },
  { key: "/doctor", label: "Doctors List", icon: <FaUserDoctor /> },
  { key: "/patient", label: "Patients List", icon: <MdOutlineSick /> },
  { key: "/service", label: "Services List", icon: <RiServiceLine /> },
  // Every hospital role may open it; what each role sees on it follows the role table (RISK_REGISTER Q-102).
  { key: "/appointment", label: "Appointments", icon: <MdOutlineEventNote /> },
  { key: "/admission", label: "Admissions", icon: <MdOutlineHotel /> },
  { key: "/medical-record", label: "Medical Records", icon: <MdOutlineMedicalInformation /> },
  { key: "/nurse", label: "Nurses", icon: <FaUserNurse /> },
];
