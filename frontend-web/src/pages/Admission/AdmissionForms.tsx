import React, { ReactNode, useEffect, useRef, useState } from "react";
import { Alert, Button, Form, Input, Select, Space } from "antd";
import api from "../../api/AxiosConfig";
import type {
  Admission,
  AdmissionCreate,
  AdmissionDischarge,
  AdmissionTransfer,
  AdmissionType,
} from "../../types/Admission";
import type { Department } from "../../types/Department";
import type { Doctor } from "../../types/Dctor";
import type { MedicalRecord } from "../../types/MedicalRecord";
import type { Patient } from "../../types/Patient";
import { browserTimeZone, withOffset } from "../Appointment/localTime";
import { patientOption, TYPE_LABELS } from "./admissionRules";

/** What admitting does beyond the bed: the department reads the whole history (Q-177, R-157). */
export const HISTORY_NOTICE = "The staff of the department will be able to read this patient's whole medical history.";
export const REASON_WARNING = "Do not enter clinical information";
export const NO_DOCTORS = "No doctors in this department";
/** Only an administrator corrects a transfer (Q-196), so the doctor reads it before sending one (Q-208). */
export const TRANSFER_WARNING =
  "After the transfer you can no longer change this stay. Only an administrator can correct a wrong transfer.";
export const DRAFTS_CHECKING = "Checking for unsigned medical records…";
export const DRAFTS_UNKNOWN = "Could not check for unsigned drafts. You can still discharge the patient.";
export const draftsWarning = (count: number): string =>
  `${count === 1 ? "1 medical record on this stay is" : `${count} medical records on this stay are`} not signed yet. You can still discharge the patient.`;
const DATE_MISSING = "Please enter the date too, or leave both empty";
const TIME_MISSING = "Please enter the time too, or leave both empty";

/** One request at a time (R-122): the ref blocks a second submit before React re-renders; a refusal releases it. */
const useSingleSave = <T,>(save: (values: T) => Promise<void>) => {
  const saving = useRef(false);
  const [isSaving, setIsSaving] = useState(false);
  const run = async (values: T) => {
    if (saving.current) return;
    saving.current = true;
    setIsSaving(true);
    try {
      await save(values);
    } finally {
      saving.current = false;
      setIsSaving(false);
    }
  };
  return { run, isSaving };
};

const SubmitButton: React.FC<{ isSaving: boolean; children: ReactNode }> = ({ isSaving, children }) => (
  <Form.Item>
    <Button type='primary' htmlType='submit' loading={isSaving}>
      {children}
    </Button>
  </Form.Item>
);

type Moment = { date?: string; time?: string };

/**
 * The chosen local moment with its own offset (R-060); undefined when both fields are empty, and the server uses now.
 * The rules of MomentFields guarantee the time once there is a date.
 */
const momentOf = ({ date, time }: Moment): string | undefined => (date ? withOffset(date, time!) : undefined);

/** An optional moment: both fields or none. Whether the time is allowed is the API's decision (Q-180, Q-188). */
const MomentFields: React.FC = () => (
  <Form.Item extra={`Leave both empty for now. Times are in ${browserTimeZone()}.`}>
    <Space>
      {(
        [
          ["date", "Date", "time", DATE_MISSING],
          ["time", "Time", "date", TIME_MISSING],
        ] as const
      ).map(([name, label, other, missing]) => (
        <Form.Item
          key={name}
          label={label}
          name={name}
          dependencies={[other]}
          rules={[
            ({ getFieldValue }) => ({
              validator: (_, value?: string) =>
                !value && getFieldValue(other) ? Promise.reject(new Error(missing)) : Promise.resolve(),
            }),
          ]}
        >
          <Input type={name} />
        </Form.Item>
      ))}
    </Space>
  </Form.Item>
);

const DoctorField: React.FC<{ doctors: Doctor[] }> = ({ doctors }) => (
  <Form.Item
    label='Responsible doctor'
    name='responsibleDoctorId'
    rules={[{ required: true, message: "Please choose the responsible doctor" }]}
  >
    <Select
      showSearch
      optionFilterProp='label'
      notFoundContent={NO_DOCTORS}
      options={doctors.map((doctor) => ({ value: doctor.id, label: `${doctor.firstName} ${doctor.lastName}` }))}
    />
  </Form.Item>
);

/** The department, and the doctors of the chosen one; another department clears the doctor (R-166). */
const DepartmentAndDoctor: React.FC<{ departments: Department[]; doctors: Doctor[] }> = ({ departments, doctors }) => {
  const form = Form.useFormInstance();
  const departmentId = Form.useWatch<number | undefined>("departmentId", form);
  return (
    <>
      <Form.Item
        label='Department'
        name='departmentId'
        rules={[{ required: true, message: "Please choose the department" }]}
      >
        <Select
          options={departments.map((department) => ({ value: department.id, label: department.name }))}
          onChange={() => form.setFieldValue("responsibleDoctorId", undefined)}
        />
      </Form.Item>
      {departmentId !== undefined && (
        <DoctorField doctors={doctors.filter((doctor) => doctor.departmentId === departmentId)} />
      )}
    </>
  );
};

/** Admits a patient to one of the caller's own departments (Q-177, Q-204). */
export const AdmitForm: React.FC<{
  patients: Patient[];
  departments: Department[];
  doctors: Doctor[];
  onSubmit: (body: AdmissionCreate) => Promise<void>;
}> = ({ patients, departments, doctors, onSubmit }) => {
  type Values = Moment & { patientId: number; departmentId: number; responsibleDoctorId: number; type: AdmissionType };
  const { run, isSaving } = useSingleSave<Values>(({ patientId, departmentId, responsibleDoctorId, type, ...moment }) =>
    onSubmit({ patientId, departmentId, responsibleDoctorId, type, admittedAt: momentOf(moment) }),
  );
  return (
    <Form name='admit' layout='vertical' onFinish={run}>
      <p>{HISTORY_NOTICE}</p>
      <Form.Item label='Patient' name='patientId' rules={[{ required: true, message: "Please choose the patient" }]}>
        <Select
          showSearch
          optionFilterProp='label'
          options={patients.map((patient) => ({ value: patient.id, label: patientOption(patient) }))}
        />
      </Form.Item>
      <DepartmentAndDoctor departments={departments} doctors={doctors} />
      <Form.Item label='Type' name='type' rules={[{ required: true, message: "Please choose the type" }]}>
        <Select
          options={(Object.keys(TYPE_LABELS) as AdmissionType[]).map((value) => ({ value, label: TYPE_LABELS[value] }))}
        />
      </Form.Item>
      <MomentFields />
      <SubmitButton isSaving={isSaving}>Admit</SubmitButton>
    </Form>
  );
};

/** Moves the patient to another department, under a doctor of it (Q-178). */
export const TransferForm: React.FC<{
  departments: Department[];
  doctors: Doctor[];
  onSubmit: (body: AdmissionTransfer) => Promise<void>;
}> = ({ departments, doctors, onSubmit }) => {
  type Values = Moment & { departmentId: number; responsibleDoctorId: number };
  const { run, isSaving } = useSingleSave<Values>(({ departmentId, responsibleDoctorId, ...moment }) =>
    onSubmit({ departmentId, responsibleDoctorId, transferredAt: momentOf(moment) }),
  );
  return (
    <Form name='transfer' layout='vertical' onFinish={run}>
      <Alert type='warning' showIcon message={TRANSFER_WARNING} />
      <DepartmentAndDoctor departments={departments} doctors={doctors} />
      <MomentFields />
      <SubmitButton isSaving={isSaving}>Transfer</SubmitButton>
    </Form>
  );
};

/** Hands the patient to another doctor of the same department (Q-187). */
export const ChangeDoctorForm: React.FC<{
  doctors: Doctor[];
  onSubmit: (body: { responsibleDoctorId: number }) => Promise<void>;
}> = ({ doctors, onSubmit }) => {
  const { run, isSaving } = useSingleSave(onSubmit);
  return (
    <Form name='changeDoctor' layout='vertical' onFinish={run}>
      <DoctorField doctors={doctors} />
      <SubmitButton isSaving={isSaving}>Change doctor</SubmitButton>
    </Form>
  );
};

/**
 * Ends the stay (Q-180). It warns about unsigned drafts on this stay and never blocks: only their number leaves the
 * answer, so no clinical text is kept or shown on this page.
 */
export const DischargeForm: React.FC<{ stay: Admission; onSubmit: (body: AdmissionDischarge) => Promise<void> }> = ({
  stay,
  onSubmit,
}) => {
  const [drafts, setDrafts] = useState<number | "checking" | "unknown">("checking");
  // Stryker disable ArrayDeclaration: equivalent; the page gives each stay a form of its own, so the stay of one form never changes.
  useEffect(() => {
    api
      .get<MedicalRecord[]>("/MedicalRecord", { params: { patientId: stay.patientId } })
      .then(({ data }) =>
        setDrafts(data.filter((record) => record.admissionId === stay.id && record.status === "Draft").length),
      )
      .catch(() => setDrafts("unknown"));
  }, [stay]);
  // Stryker restore ArrayDeclaration
  const { run, isSaving } = useSingleSave<Moment>((moment) => onSubmit({ dischargedAt: momentOf(moment) }));
  return (
    <Form name='discharge' layout='vertical' onFinish={run}>
      {drafts === "checking" && <Alert type='info' showIcon message={DRAFTS_CHECKING} />}
      {drafts !== 0 && drafts !== "checking" && (
        <Alert type='warning' showIcon message={drafts === "unknown" ? DRAFTS_UNKNOWN : draftsWarning(drafts)} />
      )}
      <MomentFields />
      <SubmitButton isSaving={isSaving}>Discharge</SubmitButton>
    </Form>
  );
};

/** Confirms the cancellation of a mistaken admission (Q-180). */
export const CancelForm: React.FC<{ onSubmit: () => Promise<void> }> = ({ onSubmit }) => {
  const { run, isSaving } = useSingleSave<object>(onSubmit);
  return (
    <Form name='cancelAdmission' layout='vertical' onFinish={run}>
      <p>Cancel only an admission made by mistake. It ends the access to the medical records that this stay gave.</p>
      <SubmitButton isSaving={isSaving}>Cancel admission</SubmitButton>
    </Form>
  );
};

/** An administrator's correction with the reason that only the audit log keeps (Q-185, Q-196). */
export const ReasonForm: React.FC<{
  explanation: string;
  submit: string;
  onSubmit: (reason: string) => Promise<void>;
}> = ({ explanation, submit, onSubmit }) => {
  const { run, isSaving } = useSingleSave<{ reason: string }>(({ reason }) => onSubmit(reason));
  return (
    <Form name='admissionCorrection' layout='vertical' onFinish={run}>
      <p>{explanation}</p>
      <Alert type='warning' showIcon message={REASON_WARNING} />
      {/* Counted as typed, as the API counts it. */}
      <Form.Item
        label='Reason for the correction'
        name='reason'
        rules={[
          { required: true, whitespace: true, message: "Please give the reason" },
          { min: 10, message: "The reason needs at least 10 characters" },
          { max: 500, message: "The reason can have at most 500 characters" },
        ]}
      >
        <Input.TextArea />
      </Form.Item>
      <SubmitButton isSaving={isSaving}>{submit}</SubmitButton>
    </Form>
  );
};
