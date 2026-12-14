import React, { useState } from "react";
import { Button, Form, Input, Select } from "antd";
import { useSelector } from "react-redux";
import { selectDepartments, selectDepartmentsStatus } from "../../features/department/departmentSlice";
import type { Nurse, NurseAssignmentCreate } from "../../types/Nurse";
import { withOffset } from "../Appointment/localTime";
import { assignmentEndProblem } from "./assignmentEnd";

/** Without the department list there is nothing to choose: the picker stays locked (as DepartmentField, Q-127). */
export const ASSIGN_DEPARTMENTS_FAILED = "Departments could not be loaded. Try again later.";

type Values = { departmentId: number; endDate: string; endTime: string };

/**
 * Assigns a nurse to another department from now until a local end date and time (Q-140 5, product decision Q-A):
 * to the minute, at most 14 × 24 hours away, with no default. Her home department is not offered; the API refuses it
 * (Q-B). The end is sent with the offset of that moment (R-060).
 */
const AssignmentForm: React.FC<{ nurse: Nurse; onSubmit: (body: NurseAssignmentCreate) => Promise<void> }> = ({
  nurse,
  onSubmit,
}) => {
  const [form] = Form.useForm<Values>();
  const [isSaving, setIsSaving] = useState(false);
  const departments = useSelector(selectDepartments);
  const status = useSelector(selectDepartmentsStatus);

  const checkEnd = async (_: unknown, time?: string) => {
    const date = form.getFieldValue("endDate") as string | undefined;
    const problem = date && time ? assignmentEndProblem(date, time, Date.now()) : undefined;
    if (problem) throw new Error(problem);
  };

  const handleFinish = async (values: Values) => {
    setIsSaving(true);
    try {
      await onSubmit({ departmentId: values.departmentId, endsAt: withOffset(values.endDate, values.endTime) });
    } finally {
      setIsSaving(false);
    }
  };

  return (
    <Form form={form} layout='vertical' onFinish={handleFinish}>
      <Form.Item
        label='Department'
        name='departmentId'
        rules={[{ required: true, message: "Please choose the department" }]}
        extra={status === "failed" ? ASSIGN_DEPARTMENTS_FAILED : undefined}
      >
        <Select
          disabled={status !== "loaded"}
          options={departments
            .filter((department) => department.id !== nurse.departmentId)
            .map((department) => ({ value: department.id, label: department.name }))}
        />
      </Form.Item>
      <Form.Item label='Ends on' name='endDate' rules={[{ required: true, message: "Please enter the end date" }]}>
        <Input type='date' />
      </Form.Item>
      <Form.Item
        label='Ends at'
        name='endTime'
        // Stryker disable next-line ArrayDeclaration: only refreshes the message while typing; a submit checks it again.
        dependencies={["endDate"]}
        rules={[{ required: true, message: "Please enter the end time" }, { validator: checkEnd }]}
      >
        <Input type='time' />
      </Form.Item>
      <Form.Item>
        <Button type='primary' htmlType='submit' loading={isSaving}>
          Assign to department
        </Button>
      </Form.Item>
    </Form>
  );
};

export default AssignmentForm;
