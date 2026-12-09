import React from "react";
import { Form, Input, Button } from "antd";
import { service } from "../../../../types/Service";
import DepartmentField from "../../../DepartmentField";
import { blankToNull } from "../../../optionalText";

interface ServiceFormProps {
  service?: service;
  onSubmit: (values: service) => void;
}

const ServiceForm: React.FC<ServiceFormProps> = ({ service, onSubmit }) => {
  const [form] = Form.useForm();

  // Set initial form values if service is provided (for updating)
  const initialValues = service ? { ...service } : {};

  // Handle form submission
  const handleSubmit = async (submitted: service) => {
    // Empty or only spaces is no description: sent as null (Q-129).
    const values = { ...submitted, description: blankToNull(submitted.description) };
    // A cleared picker sends null, never leaves the field out (Q-116).
    onSubmit({ ...values, departmentId: values.departmentId ?? null });
  };

  return (
    <Form form={form} initialValues={initialValues} onFinish={handleSubmit} layout='vertical'>
      {/* Hidden input field for id */}
      {service && (
        <Form.Item name='id' style={{ display: "none" }}>
          <Input type='hidden' />
        </Form.Item>
      )}
      {/* The API's rules (ServiceDto.cs): the name is required, the description optional (RISK_REGISTER Q-129). */}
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
        <Button type='primary' htmlType='submit'>
          {service ? "Update Service" : "Create Service"}
        </Button>
      </Form.Item>
    </Form>
  );
};

export default ServiceForm;
