import React, { useRef, useState } from "react";
import { Alert, Button, Form, Input, Select } from "antd";
import type { EmergencyAccessCreate, EmergencyReason } from "../../types/EmergencyAccess";
import { OTHER_TEXT_RULE, REASON_LABELS, validOtherText } from "./emergencyRules";

/** Shown above the reason: the description is audited and read by administrators (Q-171). */
export const EMERGENCY_WARNING = "Do not enter clinical information";
export const EMERGENCY_EXPLANATION =
  "Emergency access lets you read this patient's records for 24 hours, without changing them. Every look is recorded.";

type Values = { reason?: EmergencyReason; reasonText?: string };

/**
 * The emergency access dialog (Q-170, Q-171): a listed reason, or Other with a description. It sends only the patient,
 * the reason and, with Other, the text; the caller closes it only once the API opened the access (R-062).
 */
export const EmergencyAccessForm: React.FC<{
  patientId: number;
  onSubmit: (body: EmergencyAccessCreate) => Promise<void>;
}> = ({ patientId, onSubmit }) => {
  const [form] = Form.useForm<Values>();
  const reason = Form.useWatch("reason", form);
  // A ref, so a second click before the next render already sees the first request on its way (R-155, R-062).
  const sending = useRef(false);
  const [isSending, setSending] = useState(false);
  return (
    <Form
      form={form}
      layout='vertical'
      name='emergencyAccess'
      onFinish={async (values: Values) => {
        // One request per click: a second click while one is on its way sends nothing.
        if (sending.current) return;
        sending.current = true;
        setSending(true);
        try {
          await onSubmit(
            values.reason === "Other"
              ? { patientId, reason: "Other", reasonText: values.reasonText }
              : { patientId, reason: values.reason! },
          );
        } finally {
          sending.current = false;
          setSending(false);
        }
      }}
    >
      <p>{EMERGENCY_EXPLANATION}</p>
      <Alert type='warning' showIcon message={EMERGENCY_WARNING} />
      <Form.Item label='Reason' name='reason'>
        <Select
          options={(Object.keys(REASON_LABELS) as EmergencyReason[]).map((value) => ({
            value,
            label: REASON_LABELS[value],
          }))}
        />
      </Form.Item>
      {reason === "Other" && (
        <Form.Item
          label='Description'
          name='reasonText'
          rules={[
            {
              validator: (_, text?: string) =>
                validOtherText(text) ? Promise.resolve() : Promise.reject(new Error(OTHER_TEXT_RULE)),
            },
          ]}
        >
          <Input.TextArea />
        </Form.Item>
      )}
      <Form.Item>
        <Button type='primary' htmlType='submit' disabled={reason === undefined} loading={isSending}>
          Open emergency access
        </Button>
      </Form.Item>
    </Form>
  );
};
