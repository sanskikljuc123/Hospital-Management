import { Doctor } from "../../../../types/Dctor";
import { Department } from "../../../../types/Department";
import { DepartmentsStatus } from "../../../../features/department/departmentSlice";
import { departmentLabel } from "../../../departmentLabel";
import { useSeesDoctorStaffFields } from "../../../../auth/access";
interface doctorDetailsProps {
  doctor: Doctor;
  departments: Department[];
  departmentsStatus: DepartmentsStatus;
}
const DoctorDetails: React.FC<doctorDetailsProps> = ({ doctor, departments, departmentsStatus }) => {
  // The birthday and home address are for administrators only; the other roles get no such lines (Q-148, Q-152).
  const showsPersonalFields = useSeesDoctorStaffFields();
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
      {showsPersonalFields && (
        <>
          <p>
            <strong>Doctor Birthday:</strong> {doctor.birthday}
          </p>
          <p>
            <strong>Address:</strong> {doctor.address}
          </p>
        </>
      )}
      <p>
        <strong>Department:</strong> {departmentLabel(doctor.departmentId, departments, departmentsStatus)}
      </p>
    </>
  );
};

export default DoctorDetails;
