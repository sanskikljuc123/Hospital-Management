import React, { useState } from "react";
import { Button, Form, Input, Radio } from "antd";
import type { AppointmentStatus } from "../../types/Appointment";
import { CORRECTION_REASON_MIN } from "./appointmentRules";

type Values = { status: AppointmentStatus; reason: string };

/** An Admin's correction of a final status, with the reason the audit keeps (RISK_REGISTER Q-099, Q-100). */
const CorrectStatusForm: React.FC<{
  targets: AppointmentStatus[];
  onSubmit: (values: Values) => Promise<void>;
}> = ({ targets, onSubmit }) => {
  // One correction at a time, as the booking form: the loading button takes no second click.
  const [isSaving, setIsSaving] = useState(false);
  const handleFinish = async (values: Values) => {
    setIsSaving(true);
    try {
      await onSubmit(values);
    } finally {
      setIsSaving(false);
    }
  };

  return (
    <Form name='correction' layout='vertical' initialValues={{ status: targets[0] }} onFinish={handleFinish}>
      <Form.Item label='New status' name='status'>
        <Radio.Group options={targets.map((status) => ({ value: status, label: status }))} />
      </Form.Item>
      {/* Counted as typed, as the API counts it (Q-062). */}
      <Form.Item
        label='Reason for the correction'
        name='reason'
        rules={[
          { required: true, message: "Please give the reason" },
          { min: CORRECTION_REASON_MIN, message: "The reason needs at least 10 characters" },
          { max: 500, message: "The reason can have at most 500 characters" },
        ]}
      >
        <Input.TextArea />
      </Form.Item>
      <Form.Item>
        <Button type='primary' htmlType='submit' loading={isSaving}>
          Correct
        </Button>
      </Form.Item>
    </Form>
  );
};

export default CorrectStatusForm;
