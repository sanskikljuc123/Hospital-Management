import React, { useState } from "react";
import { Button, Form, Input, message } from "antd";
import type { Nurse, NurseSave } from "../../types/Nurse";
import DepartmentField from "../DepartmentField";

type Values = {
  firstName: string;
  lastName: string;
  departmentId?: number | null;
  email: string;
  employeeNumber: string;
};

// The API's 409 texts (NurseService.cs, StaffRegister.cs: one register with the doctors, Q-147 5); each is shown at the
// field it names, so the admin knows what to fix.
export const DUPLICATE_EMAIL = "An employee with this email already exists.";
export const DUPLICATE_NUMBER = "An employee with this employee number already exists.";
export const LINKED_EMAIL =
  "The email of a nurse who is linked to an account cannot be changed. Remove the link first.";
const FIELD_OF: Record<string, keyof Values> = {
  [DUPLICATE_EMAIL]: "email",
  [LINKED_EMAIL]: "email",
  [DUPLICATE_NUMBER]: "employeeNumber",
};

/**
 * Create or edit a nurse profile, as HR (Q-146). The API's rules (NurseSaveDto): both names required, at most 100
 * characters; email and employee number required (at most 320 and 20 characters), each unique; the department is
 * optional, but without one the nurse reaches no medical record (Q-140 4). PUT replaces every field, so the stored
 * values are sent back unless the admin changes them (R-059). The email of a linked nurse is read-only (Q-146 4).
 * `onSubmit` rejects with the API's reason; the form shows it at its field, or as a message.
 */
const NurseForm: React.FC<{ nurse?: Nurse; onSubmit: (body: NurseSave) => Promise<void> }> = ({ nurse, onSubmit }) => {
  const [form] = Form.useForm<Values>();
  const [isSaving, setIsSaving] = useState(false);
  const initialValues = nurse && {
    firstName: nurse.firstName,
    lastName: nurse.lastName,
    departmentId: nurse.departmentId,
    email: nurse.email ?? undefined,
    employeeNumber: nurse.employeeNumber ?? undefined,
  };

  const handleFinish = async (values: Values) => {
    setIsSaving(true);
    try {
      await onSubmit({
        firstName: values.firstName,
        lastName: values.lastName,
        // A cleared picker sends null, never leaves the field out (Q-116).
        departmentId: values.departmentId ?? null,
        email: values.email,
        employeeNumber: values.employeeNumber,
      });
    } catch (reason) {
      const field = FIELD_OF[reason as string];
      if (field) form.setFields([{ name: field, errors: [reason as string] }]);
      else message.error(reason as string);
    } finally {
      setIsSaving(false);
    }
  };

  return (
    <Form form={form} layout='vertical' initialValues={initialValues} onFinish={handleFinish}>
      <Form.Item
        label='First name'
        name='firstName'
        rules={[
          { required: true, whitespace: true, message: "Please enter the nurse's first name" },
          { max: 100, message: "The first name can have at most 100 characters" },
        ]}
      >
        <Input />
      </Form.Item>
      <Form.Item
        label='Last name'
        name='lastName'
        rules={[
          { required: true, whitespace: true, message: "Please enter the nurse's last name" },
          { max: 100, message: "The last name can have at most 100 characters" },
        ]}
      >
        <Input />
      </Form.Item>
      <Form.Item
        label='Email'
        name='email'
        // One reason at a time, the first that applies.
        validateFirst
        rules={[
          { required: true, whitespace: true, message: "Please enter the nurse's email" },
          { max: 320, message: "The email can have at most 320 characters" },
          { type: "email", message: "Please enter a valid email address" },
        ]}
        extra={nurse?.linkedUserName ? "Linked to an account: remove the link before changing the email." : undefined}
      >
        <Input readOnly={Boolean(nurse?.linkedUserName)} />
      </Form.Item>
      <Form.Item
        label='Employee number'
        name='employeeNumber'
        rules={[
          { required: true, whitespace: true, message: "Please enter the employee number" },
          { max: 20, message: "The employee number can have at most 20 characters" },
        ]}
      >
        <Input />
      </Form.Item>
      <DepartmentField storedId={nurse?.departmentId} />
      <Form.Item>
        <Button type='primary' htmlType='submit' loading={isSaving}>
          {nurse ? "Save" : "Create"}
        </Button>
      </Form.Item>
    </Form>
  );
};

export default NurseForm;
