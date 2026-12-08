import React from "react";
import { Form, Select } from "antd";
import { useSelector } from "react-redux";
import { selectDepartments, selectDepartmentsStatus } from "../features/department/departmentSlice";
import { departmentOptions } from "./departmentLabel";

export const DEPARTMENTS_FAILED = "Departments could not be loaded. The department is kept as it is.";

/**
 * The department picker of the doctor and service forms (RISK_REGISTER Q-116 … Q-120). Optional and clearable; locked until the list arrived (Q-127), and when
 * the list cannot be loaded (the page loads it, see Doctor.tsx and Service.tsx) it is locked with a message, and the form still sends the stored department (R-059).
 */
const DepartmentField: React.FC<{ storedId?: number | null }> = ({ storedId }) => {
  const departments = useSelector(selectDepartments);
  const status = useSelector(selectDepartmentsStatus);

  return (
    <Form.Item label='Department' name='departmentId' extra={status === "failed" ? DEPARTMENTS_FAILED : undefined}>
      <Select allowClear disabled={status !== "loaded"} options={departmentOptions(departments, storedId, status)} />
    </Form.Item>
  );
};

export default DepartmentField;
