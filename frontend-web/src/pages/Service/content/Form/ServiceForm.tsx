import React, { useRef, useState } from "react";
import { Form, Input, Button } from "antd";
import { service } from "../../../../types/Service";
import DepartmentField from "../../../DepartmentField";
import { blankToNull } from "../../../optionalText";

interface ServiceFormProps {
  service?: service;
  /** Resolves to whether the API saved it. */
  onSubmit: (values: service) => Promise<boolean>;
}

const ServiceForm: React.FC<ServiceFormProps> = ({ service, onSubmit }) => {
  const [form] = Form.useForm();

  // Set initial form values if service is provided (for updating)
  const initialValues = service ? { ...service } : {};

  // One click, one save (Q-144, Q-214): the ref blocks a second submit before React re-renders. After a save the lock
  // stays, because the form is closing; after a refusal it opens, so the user can correct and send again.
  const saving = useRef(false);
  const [isSaving, setIsSaving] = useState(false);
  // Handle form submission
  const handleSubmit = async (submitted: service) => {
    if (saving.current) return;
    saving.current = true;
    setIsSaving(true);
    // Empty or only spaces is no description: sent as null (Q-137).
    const values = { ...submitted, description: blankToNull(submitted.description) };
    // A cleared picker sends null, never leaves the field out (Q-116).
    const saved = await onSubmit({ ...values, departmentId: values.departmentId ?? null });
    if (saved) return;
    saving.current = false;
    setIsSaving(false);
  };

  return (
    <Form form={form} initialValues={initialValues} onFinish={handleSubmit} layout='vertical'>
      {/* Hidden input field for id */}
      {service && (
        <Form.Item name='id' style={{ display: "none" }}>
          <Input type='hidden' />
        </Form.Item>
      )}
      {/* The API's rules (ServiceDto.cs): the name is required, the description optional (RISK_REGISTER Q-137). */}
      <Form.Item
        label='Name'
        name='name'
        rules={[
          { required: true, whitespace: true, message: "Please enter the service name" },
          { max: 200, message: "The service name can have at most 200 characters" },
        ]}
      >
        <Input />
      </Form.Item>

      <Form.Item
        label='Description'
        name='description'
        rules={[{ max: 1000, message: "The description can have at most 1000 characters" }]}
      >
        <Input.TextArea />
      </Form.Item>
      {/* The API's PUT replaces every field: the picker sends the stored department back unless it is changed (R-059). */}
      <DepartmentField storedId={service?.departmentId} />
      <Form.Item>
        <Button type='primary' htmlType='submit' loading={isSaving}>
          {service ? "Update Service" : "Create Service"}
        </Button>
      </Form.Item>
    </Form>
  );
};

export default ServiceForm;
