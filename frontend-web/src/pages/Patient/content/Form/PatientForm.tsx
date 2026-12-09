import React, { useEffect, useRef, useState } from "react";
import { Form, Input, Button, Select } from "antd";
import { Patient } from "../../../../types/Patient";
import { store } from "../../../../store/store";
import { fetchServices, selectServices } from "../../../../features/service/serviceSlice";
import { useSelector } from "react-redux";
import { getHospitalRoles } from "../../../../auth/keycloak";
import { canChangePatientEmail } from "../../../../auth/access";
import { dateOfBirthProblem } from "./dateOfBirth";

/** E.164: "+", a country code that does not start with 0, 8 to 15 digits in all (RISK_REGISTER Q-016). */
const E164 = /^\+[1-9][0-9]{7,14}$/;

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
      {/* The rules of the API (RISK_REGISTER Q-094, Q-095 G, Q-016), so most mistakes are shown before a request. */}
      <Form.Item
        label='First name'
        name='firstName'
        rules={[
          { required: true, whitespace: true, message: "Please enter the first name" },
          { max: 100, message: "The first name can have at most 100 characters" },
        ]}
      >
        <Input />
      </Form.Item>
      <Form.Item
        label='Last name'
        name='lastName'
        rules={[
          { required: true, whitespace: true, message: "Please enter the last name" },
          { max: 100, message: "The last name can have at most 100 characters" },
        ]}
      >
        <Input />
      </Form.Item>
      {/* A date input gives "YYYY-MM-DD" text: no time and no time zone that could move the day (R-060). */}
      <Form.Item
        label='Date of birth'
        name='dateOfBirth'
        rules={[
          { required: true, message: "Please enter the date of birth" },
          {
            // The API's limits (Q-095 F, Q-137), today as the UTC date (R-060).
            validator: (_, value?: string) => {
              const problem = value ? dateOfBirthProblem(value, new Date()) : undefined;
              return problem ? Promise.reject(new Error(problem)) : Promise.resolve();
            },
          },
        ]}
      >
        <Input type='date' />
      </Form.Item>
      <Form.Item
        label='Patient phone number'
        name='phone'
        rules={[
          { required: true, message: "Please enter the patient phone" },
          {
            pattern: E164,
            message: "Enter the phone in international form: + and 8 to 15 digits, no spaces, e.g. +447700900123",
          },
        ]}
      >
        <Input type='tel' placeholder='+38761123456' />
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
