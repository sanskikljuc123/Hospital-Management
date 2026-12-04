import React, { useEffect, useRef, useState } from "react";
import { Form, Input, Button, Select } from "antd";
import { Patient } from "../../../../types/Patient";
import { store } from "../../../../store/store";
import { fetchServices, selectServices } from "../../../../features/service/serviceSlice";
import { useSelector } from "react-redux";
import { getHospitalRoles } from "../../../../auth/keycloak";
import { canChangePatientEmail } from "../../../../auth/access";

interface ServiceFormProps {
  patient?: Patient;
  onSubmit: (values: Patient) => void | Promise<void>;
}

const PatientForm: React.FC<ServiceFormProps> = ({ patient, onSubmit }) => {
  const [form] = Form.useForm();
  const services = useSelector(selectServices);

  useEffect(() => {
    store.dispatch(fetchServices());
  }, []);

  // Set initial form values if service is provided (for updating)
  const initialValues = patient ? { ...patient } : {};
  // On edit only an administrator changes the email; others see it and send it unchanged (Q-073, Q-078). On create
  // everyone types it (registering a patient stays open to a nurse).
  const emailReadOnly = patient !== undefined && !canChangePatientEmail(getHospitalRoles());
  // One save at a time: a double click must not register the person twice (UI-CON-01, RISK_REGISTER Q-054). The ref
  // blocks a second submit before React re-renders; the button shows the save is running and works again after it,
  // also after a refusal, so a corrected email can be sent.
  const saving = useRef(false);
  const [isSaving, setIsSaving] = useState(false);
  const handleSubmit = async (values: Patient) => {
    if (saving.current) return;
    saving.current = true;
    setIsSaving(true);
    try {
      await onSubmit(values);
    } finally {
      saving.current = false;
      setIsSaving(false);
    }
  };

  return (
    <Form form={form} initialValues={initialValues} onFinish={handleSubmit} layout='vertical'>
      {/* Hidden input field for id */}
      {patient && (
        <Form.Item name='id' style={{ display: "none" }}>
          <Input type='hidden' />
        </Form.Item>
      )}
      <Form.Item
        label='Patient Name'
        name='userName'
        rules={[{ required: true, message: "Please enter the patient name" }]}
      >
        <Input />
      </Form.Item>
      <Form.Item
        label='Patient phone number'
        name='phone'
        rules={[{ required: true, message: "Please enter the patient phone" }]}
      >
        <Input type='number' />
      </Form.Item>
      {/* The API's PUT replaces every field, so a field missing from the form is cleared on every edit. The email is
          required and cannot be removed (RISK_REGISTER Q-053, Q-056). */}
      <Form.Item
        label='Patient email'
        name='email'
        rules={[
          { required: true, message: "Please enter the patient email" },
          { type: "email", message: "Please enter a valid email address" },
          { max: 254, message: "The email address can have at most 254 characters" },
        ]}
      >
        <Input type='email' readOnly={emailReadOnly} />
      </Form.Item>

      <Form.Item
        label='Select Service'
        name='serviceId'
        rules={[{ required: true, message: "Please select a service" }]}
      >
        <Select defaultValue={patient ? patient.serviceId : undefined}>
          {services.map((service) => (
            <Select.Option key={service.id} value={service.id}>
              {service.name}
            </Select.Option>
          ))}
        </Select>
      </Form.Item>
      <Form.Item>
        <Button type='primary' htmlType='submit' loading={isSaving}>
          {patient ? "Update Patient" : "Create Patient"}
        </Button>
      </Form.Item>
    </Form>
  );
};

export default PatientForm;
