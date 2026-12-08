import { Doctor } from "../../../../types/Dctor";
import { Department } from "../../../../types/Department";
import { DepartmentsStatus } from "../../../../features/department/departmentSlice";
import { departmentLabel } from "../../../departmentLabel";
interface doctorDetailsProps {
  doctor: Doctor;
  departments: Department[];
  departmentsStatus: DepartmentsStatus;
}
const DoctorDetails: React.FC<doctorDetailsProps> = ({ doctor, departments, departmentsStatus }) => {
  return (
    <>
      <p>
        <strong>Doctor ID:</strong> {doctor.id}
      </p>
      <p>
        <strong>Doctor First Name:</strong> {doctor.firstName}
      </p>
      <p>
        <strong>Doctor Last Name:</strong> {doctor.lastName}
      </p>
      <p>
        <strong>Doctor Birthday:</strong> {doctor.birthday}
      </p>
      <p>
        <strong>Address:</strong> {doctor.address}
      </p>
      <p>
        <strong>Department:</strong> {departmentLabel(doctor.departmentId, departments, departmentsStatus)}
      </p>
    </>
  );
};

export default DoctorDetails;
