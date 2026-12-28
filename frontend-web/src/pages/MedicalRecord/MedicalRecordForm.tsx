import React, { useRef, useState } from "react";
import { Button, Form, Input, InputNumber, Select, Space } from "antd";
import type { Rule } from "antd/es/form";
import type { Appointment } from "../../types/Appointment";
import type { Admission } from "../../types/Admission";
import type {
  MedicalRecord,
  MedicalRecordCreate,
  MedicalRecordUpdate,
  RecordSource,
  Vitals,
} from "../../types/MedicalRecord";
import { VITAL_FIELDS, VITAL_LIMITS, orNull, stayLabel, visitLabel, vitalFits, vitalsOf } from "./medicalRecordRules";

type Values = {
  source?: string;
  diagnosis?: string | null;
  treatment?: string | null;
  notes?: string | null;
} & Partial<Vitals>;

/** Who fills the form: a nurse writes only vital signs and notes (RISK_REGISTER Q-159, R-140). */
export type Editor = "Doctor" | "Nurse";

/** The text of each vital sign's rule, the same as the API's limits (Q-160, R-143). */
export const vitalRuleText = (field: keyof Vitals): string => {
  const { label, unit, min, max, decimals } = VITAL_LIMITS[field];
  return decimals === 0
    ? `${label} must be a whole number from ${min} to ${max} ${unit}`
    : `${label} must be from ${min.toFixed(1)} to ${max.toFixed(1)} ${unit}, with at most one decimal`;
};
/** Why a stay cannot be chosen (F-22.8). */
export const DRAFTED = " (its doctor already has a draft on this stay)";
export const BLOOD_PRESSURE_BOTH = "Enter both blood pressure values, or neither";
export const DIASTOLIC_BELOW_SYSTOLIC = "The diastolic value must be below the systolic value";

const vitalRules = (field: keyof Vitals): Rule[] => [
  {
    validator: (_, value: number | null | undefined) => {
      if (value === null || value === undefined) return Promise.resolve();
      return vitalFits(field, value) ? Promise.resolve() : Promise.reject(new Error(vitalRuleText(field)));
    },
  },
];

/** A stay the record may be written on; `drafted` when its doctor already has an open draft there (F-22.8). */
export type StayChoice = { stay: Admission; drafted: boolean };

/** A visit and a stay may have the same id, so an option names the kind too (R-167). */
const sourceOf = (value: string): RecordSource => {
  const [kind, id] = value.split("-");
  return kind === "visit" ? { appointmentId: Number(id) } : { admissionId: Number(id) };
};

type CreateProps = {
  mode: "create";
  editor: Editor;
  patientId: number;
  /** Started, non-cancelled appointments of this patient with this doctor (Q-111). */
  appointments: Appointment[];
  /** The stays of this patient in the caller's departments (F-22.7). */
  stays: StayChoice[];
  onSubmit: (body: MedicalRecordCreate) => Promise<void>;
};
type EditProps = {
  mode: "edit";
  editor: Editor;
  /** The record as loaded just before the form opened (Q-109). */
  record: MedicalRecord;
  onSubmit: (body: MedicalRecordUpdate) => Promise<void>;
};

// The API's limits (MedicalRecordDtos.cs), so the form refuses exactly what the API would (R-062).
const DIAGNOSIS_MAX = 2000;
const TEXT_MAX = 4000;

/**
 * Creates a draft, or edits one. An edit always sends all three texts and the vital signs, as the API's PUT replaces
 * them (R-059, R-141), and the revision it was loaded at, so a save over someone else's newer one is refused (R-056).
 * The diagnosis may stay empty on a draft; signing needs it (Q-131). A nurse cannot change the diagnosis or the
 * treatment: they are shown read-only and sent back exactly as loaded (Q-159, R-140).
 */
const MedicalRecordForm: React.FC<CreateProps | EditProps> = (props) => {
  const [form] = Form.useForm<Values>();
  // Untouched texts go back as loaded: a null stays null, never "" (Q-112).
  const initialValues: Partial<Values> =
    props.mode === "edit"
      ? {
          diagnosis: props.record.diagnosis,
          treatment: props.record.treatment,
          notes: props.record.notes,
          ...vitalsOf(props.record),
        }
      : {};
  const nurse = props.editor === "Nurse";
  // One save at a time: a double click must not create two records (as Q-103 1, R-122). The ref blocks a second
  // submit before React re-renders.
  const saving = useRef(false);
  const [isSaving, setIsSaving] = useState(false);

  const handleFinish = async (values: Values) => {
    if (saving.current) return;
    saving.current = true;
    setIsSaving(true);
    try {
      // A nurse's form sends the doctor's texts back exactly as loaded, and none on a new draft (Q-159).
      const doctorsTexts = nurse
        ? props.mode === "edit"
          ? { diagnosis: props.record.diagnosis ?? null, treatment: props.record.treatment ?? null }
          : { diagnosis: null, treatment: null }
        : { diagnosis: orNull(values.diagnosis), treatment: orNull(values.treatment) };
      const texts = { ...doctorsTexts, notes: orNull(values.notes), ...vitalsOf(values) };
      // The form's required rule guarantees the source before onFinish runs.
      if (props.mode === "create")
        await props.onSubmit({ patientId: props.patientId, ...sourceOf(values.source!), ...texts });
      else await props.onSubmit({ revision: props.record.revision, ...texts });
    } finally {
      saving.current = false;
      setIsSaving(false);
    }
  };

  return (
    <Form form={form} name='medicalRecord' initialValues={initialValues} onFinish={handleFinish} layout='vertical'>
      {props.mode === "create" && (
        <Form.Item
          label='Visit or stay'
          name='source'
          rules={[{ required: true, message: "Please choose the visit or the stay the record documents" }]}
        >
          <Select
            allowClear
            options={[
              {
                label: "Visits",
                title: "Visits",
                options: props.appointments.map((visit) => ({
                  value: `visit-${visit.id}`,
                  label: `${visitLabel(visit)} ${visit.status}`,
                })),
              },
              {
                label: "Stays",
                title: "Stays",
                options: props.stays.map(({ stay, drafted }) => ({
                  value: `stay-${stay.id}`,
                  label: `${stayLabel(stay)}${drafted ? DRAFTED : ""}`,
                  disabled: drafted,
                })),
              },
            ].filter((group) => group.options.length > 0)}
          />
        </Form.Item>
      )}
      <Form.Item
        label='Diagnosis'
        name='diagnosis'
        extra='Required to sign the record'
        rules={[{ max: DIAGNOSIS_MAX, message: "The diagnosis can have at most 2000 characters" }]}
      >
        <Input.TextArea disabled={nurse} />
      </Form.Item>
      <Form.Item
        label='Treatment'
        name='treatment'
        rules={[{ max: TEXT_MAX, message: "The treatment can have at most 4000 characters" }]}
      >
        <Input.TextArea disabled={nurse} />
      </Form.Item>
      <fieldset className='medical-records--vitals'>
        <legend>Vital signs</legend>
        <Space wrap>
          <Form.Item
            label='Systolic (mmHg)'
            name='systolicMmHg'
            dependencies={["diastolicMmHg"]}
            rules={[
              ...vitalRules("systolicMmHg"),
              ({ getFieldValue }) => ({
                validator: (_, value: number | null | undefined) =>
                  (value ?? null) === null && (getFieldValue("diastolicMmHg") ?? null) !== null
                    ? Promise.reject(new Error(BLOOD_PRESSURE_BOTH))
                    : Promise.resolve(),
              }),
            ]}
          >
            <InputNumber />
          </Form.Item>
          <Form.Item
            label='Diastolic (mmHg)'
            name='diastolicMmHg'
            dependencies={["systolicMmHg"]}
            rules={[
              ...vitalRules("diastolicMmHg"),
              ({ getFieldValue }) => ({
                validator: (_, value: number | null | undefined) => {
                  const systolic: number | null = getFieldValue("systolicMmHg") ?? null;
                  if ((value ?? null) === null)
                    return systolic === null ? Promise.resolve() : Promise.reject(new Error(BLOOD_PRESSURE_BOTH));
                  return systolic !== null && value! >= systolic
                    ? Promise.reject(new Error(DIASTOLIC_BELOW_SYSTOLIC))
                    : Promise.resolve();
                },
              }),
            ]}
          >
            <InputNumber />
          </Form.Item>
          {VITAL_FIELDS.filter((field) => field !== "systolicMmHg" && field !== "diastolicMmHg").map((field) => (
            <Form.Item
              key={field}
              label={`${VITAL_LIMITS[field].label} (${VITAL_LIMITS[field].unit})`}
              name={field}
              rules={vitalRules(field)}
            >
              <InputNumber />
            </Form.Item>
          ))}
        </Space>
      </fieldset>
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
