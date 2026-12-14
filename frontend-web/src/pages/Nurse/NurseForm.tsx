import React, { useState } from "react";
import { Button, Form, Input } from "antd";
import type { Nurse, NurseSave } from "../../types/Nurse";
import DepartmentField from "../DepartmentField";

type Values = { firstName: string; lastName: string; departmentId?: number | null };

/**
 * Create or edit a nurse profile. The API's rules (NurseSaveDto): both names required, at most 100 characters; the
 * department is optional, but without one the nurse reaches no medical record (Q-140 4). PUT replaces every field,
 * so the stored department is sent back unless the admin changes it (R-059).
 */
const NurseForm: React.FC<{ nurse?: Nurse; onSubmit: (body: NurseSave) => Promise<void> }> = ({ nurse, onSubmit }) => {
  const [isSaving, setIsSaving] = useState(false);
  const initialValues = nurse && { firstName: nurse.firstName, lastName: nurse.lastName, departmentId: nurse.departmentId };

  const handleFinish = async (values: Values) => {
    setIsSaving(true);
    try {
      await onSubmit({
        firstName: values.firstName,
        lastName: values.lastName,
        // A cleared picker sends null, never leaves the field out (Q-116).
        departmentId: values.departmentId ?? null,
      });
    } finally {
      setIsSaving(false);
    }
  };

  return (
    <Form layout='vertical' initialValues={initialValues} onFinish={handleFinish}>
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
