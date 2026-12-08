import React, { useState } from "react";
import { Button, Form, Input, Select } from "antd";
import type { Appointment } from "../../types/Appointment";
import type { MedicalRecord, MedicalRecordCreate, MedicalRecordUpdate } from "../../types/MedicalRecord";
import { formatLocal } from "../Appointment/localTime";
import { orNull } from "./medicalRecordRules";

type Values = { appointmentId?: number | null; diagnosis: string; treatment?: string | null; notes?: string | null };

type CreateProps = {
  mode: "create";
  patientId: number;
  /** Started, non-cancelled appointments of this patient with this doctor (Q-111). */
  appointments: Appointment[];
  onSubmit: (body: MedicalRecordCreate) => Promise<void>;
};
type EditProps = {
  mode: "edit";
  /** The record as loaded just before the form opened (Q-109). */
  record: MedicalRecord;
  onSubmit: (body: MedicalRecordUpdate) => Promise<void>;
};

// The API's limits (MedicalRecordDtos.cs), so the form refuses exactly what the API would (R-062).
const DIAGNOSIS_MAX = 2000;
const TEXT_MAX = 4000;

/** Creates a record, or edits one. An edit always sends all three texts, as the API's PUT replaces them (R-059). */
const MedicalRecordForm: React.FC<CreateProps | EditProps> = (props) => {
  const [form] = Form.useForm<Values>();
  // Untouched texts go back as loaded: a null stays null, never "" (Q-112).
  const initialValues: Partial<Values> =
    props.mode === "edit"
      ? { diagnosis: props.record.diagnosis!, treatment: props.record.treatment, notes: props.record.notes }
      : {};
  // One save at a time: a double click must not create two records (as Q-103 1).
  const [isSaving, setIsSaving] = useState(false);

  const handleFinish = async (values: Values) => {
    setIsSaving(true);
    try {
      const texts = { diagnosis: values.diagnosis, treatment: orNull(values.treatment), notes: orNull(values.notes) };
      if (props.mode === "create")
        await props.onSubmit({ patientId: props.patientId, appointmentId: values.appointmentId ?? null, ...texts });
      else await props.onSubmit(texts);
    } finally {
      setIsSaving(false);
    }
  };

  return (
    <Form form={form} name='medicalRecord' initialValues={initialValues} onFinish={handleFinish} layout='vertical'>
      {props.mode === "create" && (
        <Form.Item label='Appointment' name='appointmentId'>
          <Select
            allowClear
            options={props.appointments.map((appointment) => ({
              value: appointment.id,
              label: `${formatLocal(appointment.scheduledAt)} ${appointment.status}`,
            }))}
          />
        </Form.Item>
      )}
      <Form.Item
        label='Diagnosis'
        name='diagnosis'
        rules={[
          { required: true, whitespace: true, message: "Please enter the diagnosis" },
          { max: DIAGNOSIS_MAX, message: "The diagnosis can have at most 2000 characters" },
        ]}
      >
        <Input.TextArea />
      </Form.Item>
      <Form.Item
        label='Treatment'
        name='treatment'
        rules={[{ max: TEXT_MAX, message: "The treatment can have at most 4000 characters" }]}
      >
        <Input.TextArea />
      </Form.Item>
      <Form.Item
        label='Notes'
        name='notes'
        rules={[{ max: TEXT_MAX, message: "The notes can have at most 4000 characters" }]}
      >
        <Input.TextArea />
      </Form.Item>
      <Form.Item>
        <Button type='primary' htmlType='submit' loading={isSaving}>
          {props.mode === "create" ? "Create" : "Save"}
        </Button>
      </Form.Item>
    </Form>
  );
};

export default MedicalRecordForm;
