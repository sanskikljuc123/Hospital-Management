import React from "react";
import { service } from "../../../../types/Service";
import { Department } from "../../../../types/Department";
import { DepartmentsStatus } from "../../../../features/department/departmentSlice";
import { departmentLabel } from "../../../departmentLabel";
interface ServiceDetailsProps {
  service: service;
  departments: Department[];
  departmentsStatus: DepartmentsStatus;
}
const ServiceDetails: React.FC<ServiceDetailsProps> = ({ service, departments, departmentsStatus }) => {
  return (
    <>
      <p>
        <strong>ID:</strong> {service.id}
      </p>
      <p>
        <strong>Name:</strong> {service.name}
      </p>
      <p>
        <strong>Description:</strong> {service.description}
      </p>
      <p>
        <strong>Department:</strong> {departmentLabel(service.departmentId, departments, departmentsStatus)}
      </p>
      {service.doctor && (
        <div>
          <strong>Doctors:</strong>
          <ul>
            {service.doctor.map((doctor, index) => (
              <li key={index}>
                <strong>First Name:</strong> {doctor.firstName}, <strong>Last Name:</strong> {doctor.lastName}
              </li>
            ))}
          </ul>
        </div>
      )}
    </>
  );
};

export default ServiceDetails;
