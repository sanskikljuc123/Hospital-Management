import React, { useRef, useState } from "react";
import { Button, Form, Input, Select, Space, Tag } from "antd";
import type { Addendum, AddendumCreate, AddendumField, CorrectionRequest } from "../../types/MedicalRecord";
import { ADDENDUM_FIELDS } from "../../types/MedicalRecord";
import { formatLocal } from "../Appointment/localTime";
import type { Editor } from "./MedicalRecordForm";

/** The API's limit for an addendum, a request and a refusal reason (RISK_REGISTER Q-166, Q-169). */
export const TEXT_LIMIT = 2000;
export const TEXT_RULE = "The text can have at most 2000 characters";
export const TEXT_REQUIRED = "Enter the text";

/** How a corrected field is named on the page. */
export const FIELD_LABELS: Record<AddendumField, string> = {
  Diagnosis: "Diagnosis",
  Treatment: "Treatment",
  Notes: "Notes",
  SystolicMmHg: "Systolic (mmHg)",
  DiastolicMmHg: "Diastolic (mmHg)",
  PulseBpm: "Pulse (bpm)",
  TemperatureC: "Temperature (°C)",
  SpO2Percent: "SpO2 (%)",
  WeightKg: "Weight (kg)",
};

/** The fields an editor may correct: a nurse only the vital signs and the notes (Q-163, R-145). */
export const addendumFieldsFor = (editor: Editor): AddendumField[] =>
  ADDENDUM_FIELDS.filter((field) => editor === "Doctor" || (field !== "Diagnosis" && field !== "Treatment"));

const label = (field: string) => FIELD_LABELS[field as AddendumField] ?? field;

/** The author as the API names them; for a patient a nurse is "Nurse" without a name (Q-165). */
export const authorOf = (addendum: Addendum) =>
  addendum.authorName ? `${addendum.authorName} (${addendum.authorRole})` : addendum.authorRole;

/** A signed record's addenda, oldest first, under the original they correct (R-146). */
export const AddendaList: React.FC<{ addenda?: Addendum[] | null }> = ({ addenda }) =>
  addenda && addenda.length > 0 ? (
    <ul className='medical-records--addenda'>
      {addenda.map((addendum) => (
        <li key={addendum.id}>
          {`Addendum to ${label(addendum.field)}: ${addendum.text} (${authorOf(addendum)}, ${formatLocal(addendum.createdAt)})`}
        </li>
      ))}
    </ul>
  ) : null;

const textRules = [
  { required: true, whitespace: true, message: TEXT_REQUIRED },
  { max: TEXT_LIMIT, message: TEXT_RULE },
];

/** One text field and a submit button; the caller closes the form only once the API saved it (R-062). */
const TextForm: React.FC<{
  name: string;
  label: string;
  submit: string;
  onSubmit: (text: string) => Promise<unknown>;
}> = ({ name, label: fieldLabel, submit, onSubmit }) => {
  const [isSaving, setSaving] = useState(false);
  return (
    <Form
      layout='vertical'
      name={name}
      onFinish={async (values: { text: string }) => {
        setSaving(true);
        try {
          await onSubmit(values.text);
        } finally {
          setSaving(false);
        }
      }}
    >
      <Form.Item label={fieldLabel} name='text' rules={textRules}>
        <Input.TextArea />
      </Form.Item>
      <Form.Item>
        <Button type='primary' htmlType='submit' loading={isSaving}>
          {submit}
        </Button>
      </Form.Item>
    </Form>
  );
};

/** The patient's request: only the text; the record is in the URL and the patient comes from the token (R-147). */
export const RequestCorrectionForm: React.FC<{ onSubmit: (body: { text: string }) => Promise<unknown> }> = ({
  onSubmit,
}) => (
  <TextForm
    name='correctionRequest'
    label='What should be corrected?'
    submit='Send request'
    onSubmit={(text) => onSubmit({ text })}
  />
);

/** The doctor's refusal: the reason the patient will read word for word (Q-133, Q-165). */
export const RefuseForm: React.FC<{ onSubmit: (body: { reason: string }) => Promise<unknown> }> = ({ onSubmit }) => (
  <TextForm name='refuseCorrection' label='Reason' submit='Refuse' onSubmit={(reason) => onSubmit({ reason })} />
);

/** An addendum: the field it corrects and the text (Q-163). Also the answer that accepts a request. */
export const AddendumForm: React.FC<{
  editor: Editor;
  submit?: string;
  /** Resolves to whether the API saved it. */
  onSubmit: (body: AddendumCreate) => Promise<boolean>;
}> = ({ editor, submit = "Add addendum", onSubmit }) => {
  // One click, one save (Q-144, Q-209): an addendum can never be deleted. The ref blocks a second submit before React
  // re-renders. After a save the lock stays, because the dialog is closing; after a refusal it opens again.
  const sending = useRef(false);
  const [isSaving, setSaving] = useState(false);
  return (
    <Form
      layout='vertical'
      name='addendum'
      onFinish={async (values: AddendumCreate) => {
        if (sending.current) return;
        sending.current = true;
        setSaving(true);
        const saved = await onSubmit({ field: values.field, text: values.text });
        if (saved) return;
        sending.current = false;
        setSaving(false);
      }}
    >
      <Form.Item label='Field' name='field' rules={[{ required: true, message: "Choose the field it corrects" }]}>
        <Select options={addendumFieldsFor(editor).map((field) => ({ value: field, label: FIELD_LABELS[field] }))} />
      </Form.Item>
      <Form.Item label='Addendum' name='text' rules={textRules}>
        <Input.TextArea />
      </Form.Item>
      <Form.Item>
        <Button type='primary' htmlType='submit' loading={isSaving}>
          {submit}
        </Button>
      </Form.Item>
    </Form>
  );
};

const STATUS_COLORS: Record<CorrectionRequest["status"], string> = {
  Open: "blue",
  Accepted: "green",
  Refused: "red",
  Withdrawn: "default",
};

/** What a request's outcome says: the refusal reason word for word, or the addendum that answered it (Q-165). */
export const outcomeOf = (request: CorrectionRequest): string | null =>
  request.status === "Refused"
    ? `Refused by ${request.decidedByDoctorName}: ${request.refusalReason}`
    : request.status === "Accepted"
      ? `Accepted by ${request.decidedByDoctorName}: ${request.addendumText}`
      : null;

/** How an open request reads under emergency access: the patient's words, not a checked fact (Q-170, 2026-12-23). */
export const REPORTED_NOT_CONFIRMED = "Reported by the patient, not confirmed";

const LIST_TITLES: Record<ListProps["view"], string> = {
  patient: "My correction requests",
  doctor: "Open correction requests",
  emergency: "Open correction requests of this patient",
};

type ListProps = {
  requests: CorrectionRequest[];
  /**
   * A patient's own list (with Withdraw), a doctor's open requests of the team (with Accept and Refuse), or the open
   * requests of the one patient a doctor reads under emergency access, read only (Q-170, 2026-12-23).
   */
  view: "patient" | "doctor" | "emergency";
  onWithdraw?: (request: CorrectionRequest) => void;
  onAccept?: (request: CorrectionRequest) => void;
  onRefuse?: (request: CorrectionRequest) => void;
};

export const CorrectionRequestList: React.FC<ListProps> = ({ requests, view, onWithdraw, onAccept, onRefuse }) => (
  <section
    aria-label={view === "emergency" ? LIST_TITLES.emergency : "Correction requests"}
    className='medical-records--requests'
  >
    <h5>{LIST_TITLES[view]}</h5>
    {requests.length === 0 ? (
      <p>No correction requests.</p>
    ) : (
      <ul>
        {requests.map((request) => (
          <li key={request.id} aria-label={`Correction request ${request.id}`}>
            <Space wrap>
              {view === "emergency" ? (
                <Tag color='orange'>{REPORTED_NOT_CONFIRMED}</Tag>
              ) : (
                <Tag color={STATUS_COLORS[request.status]}>{request.status}</Tag>
              )}
              {view === "doctor" && <span>{request.patientName}</span>}
              <span>{request.text}</span>
              <span>{`Sent ${formatLocal(request.createdAt)}; responsible: ${request.responsibleDoctorName}`}</span>
              {/* Space leaves out a null child, so an open request shows no outcome. */}
              {outcomeOf(request)}
              {view === "patient" && request.status === "Open" && onWithdraw && (
                <Button size='small' onClick={() => onWithdraw(request)}>
                  Withdraw
                </Button>
              )}
              {view === "doctor" && request.status === "Open" && onAccept && (
                <Button size='small' type='primary' onClick={() => onAccept(request)}>
                  Accept
                </Button>
              )}
              {view === "doctor" && request.status === "Open" && onRefuse && (
                <Button size='small' danger onClick={() => onRefuse(request)}>
                  Refuse
                </Button>
              )}
            </Space>
          </li>
        ))}
      </ul>
    )}
  </section>
);
