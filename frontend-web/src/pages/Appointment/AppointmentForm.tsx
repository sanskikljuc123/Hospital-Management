import React, { useRef, useState } from "react";
import { Button, Form, Input, InputNumber, Radio, Select } from "antd";
import type { Appointment, AppointmentCreate, AppointmentStatus, AppointmentUpdate } from "../../types/Appointment";
import type { Doctor } from "../../types/Dctor";
import type { Patient } from "../../types/Patient";
import type { service } from "../../types/Service";
import { localParts, withOffset } from "./localTime";
import { patientOption } from "../Admission/admissionRules";
import { isFinal, PATIENT_BOOKING_MINUTES } from "./appointmentRules";

type Values = {
  patientId?: number;
  doctorId: number;
  serviceId?: number | null;
  date: string;
  time: string;
  durationMinutes?: number;
  status?: AppointmentStatus;
  reason?: string | null;
  notes?: string | null;
};

type Common = { doctors: Doctor[]; services: service[] };
type CreateProps = Common & {
  mode: "create";
  /**
   * Set for a user who may book only for themselves: their own patient id. They get no patient and no duration field
   * (RISK_REGISTER Q-102 2). The page opens the form for them only once the id is known.
   */
  ownPatientId?: number;
  patients: Patient[];
  onSubmit: (body: AppointmentCreate) => Promise<void>;
};
type EditProps = Common & {
  mode: "edit";
  /** The appointment as loaded just before the form opened (Q-102 9). */
  appointment: Appointment;
  statusChoices: AppointmentStatus[];
  onSubmit: (body: AppointmentUpdate) => Promise<void>;
};

const NO_OFFERED_SERVICES = "This doctor offers no services";
const SERVICES_NOT_LOADED = "The services are not loaded";
const SERVICE_CLEARED = "This doctor does not offer the chosen service. Choose another.";

const fullName = (person: { firstName: string; lastName: string }) => `${person.firstName} ${person.lastName}`;
const orNull = (text: string | null | undefined) => (text === undefined || text === "" ? null : text);

/** Books an appointment, or edits one. The body always carries every field the API's PUT replaces (R-059). */
const AppointmentForm: React.FC<CreateProps | EditProps> = (props) => {
  const [form] = Form.useForm<Values>();
  // Only the edit form has an appointment, and only the create form an own patient id (the props' types).
  const editing = (props as Partial<EditProps>).appointment;
  const ownOnly = (props as Partial<CreateProps>).ownPatientId !== undefined;
  // A final appointment takes only notes (AppointmentService.cs); its other fields are shown but locked.
  const locked = editing !== undefined && isFinal(editing.status);
  // A doctor who takes no new appointments is not offered, unless the appointment is already with them (R-055).
  const bookable = props.doctors.filter(
    (doctor) => doctor.acceptsAppointments !== false || doctor.id === editing?.doctorId,
  );
  const doctorId = Form.useWatch<number | undefined>("doctorId", form);
  const [serviceCleared, setServiceCleared] = useState(false);
  const servicesOf = (id: number | undefined) => props.doctors.find((doctor) => doctor.id === id)?.serviceIds ?? [];
  // Only the doctor's own services (R-139); an appointment keeps the one it has while it stays with its doctor.
  const offers = (chosenDoctor: number | undefined, serviceId: number) =>
    servicesOf(chosenDoctor).includes(serviceId) ||
    (chosenDoctor === editing?.doctorId && serviceId === editing?.serviceId);
  const loadedTime = editing ? localParts(editing.scheduledAt) : undefined;

  const initialValues: Partial<Values> = editing
    ? {
        doctorId: editing.doctorId,
        serviceId: editing.serviceId ?? undefined,
        date: loadedTime!.date,
        time: loadedTime!.time,
        durationMinutes: editing.durationMinutes,
        status: editing.status,
        reason: editing.reason ?? undefined,
        notes: editing.notes ?? undefined,
      }
    : { durationMinutes: PATIENT_BOOKING_MINUTES };

  // One save at a time: a double click must not book twice (RISK_REGISTER Q-103 1, R-122). The ref blocks a second
  // submit before React re-renders; the loading button only shows the save is running. Both are released after a
  // refusal, so the user can correct and retry.
  const saving = useRef(false);
  const [isSaving, setIsSaving] = useState(false);

  const handleFinish = async (values: Values) => {
    if (saving.current) return;
    saving.current = true;
    setIsSaving(true);
    try {
      if (props.mode === "create") {
        await props.onSubmit({
          patientId: ownOnly ? props.ownPatientId! : values.patientId!,
          doctorId: values.doctorId,
          serviceId: values.serviceId ?? null,
          scheduledAt: withOffset(values.date, values.time),
          durationMinutes: ownOnly ? PATIENT_BOOKING_MINUTES : values.durationMinutes!,
          reason: orNull(values.reason?.trim()),
        });
      } else {
        const stored = props.appointment;
        // The API treats any difference in the time as a move (R-087): an unchanged local date and time sends back
        // the exact string the API returned, so a status-only or notes-only edit never moves the appointment.
        const timeUnchanged = values.date === loadedTime!.date && values.time === loadedTime!.time;
        await props.onSubmit(
          locked
            ? {
                version: stored.version,
                doctorId: stored.doctorId,
                serviceId: stored.serviceId ?? null,
                scheduledAt: stored.scheduledAt,
                durationMinutes: stored.durationMinutes,
                status: stored.status,
                reason: stored.reason ?? null,
                notes: orNull(values.notes),
              }
            : {
                version: stored.version,
                doctorId: values.doctorId,
                serviceId: values.serviceId ?? null,
                scheduledAt: timeUnchanged ? stored.scheduledAt : withOffset(values.date, values.time),
                durationMinutes: values.durationMinutes!,
                status: values.status!,
                reason: orNull(values.reason),
                notes: orNull(values.notes),
              },
        );
      }
    } finally {
      saving.current = false;
      setIsSaving(false);
    }
  };

  return (
    <Form form={form} name='appointment' initialValues={initialValues} onFinish={handleFinish} layout='vertical'>
      {props.mode === "create" && !ownOnly && (
        <Form.Item label='Patient' name='patientId' rules={[{ required: true, message: "Please choose the patient" }]}>
          <Select
            showSearch
            optionFilterProp='label'
            options={props.patients.map((patient) => ({ value: patient.id, label: patientOption(patient) }))}
          />
        </Form.Item>
      )}
      <Form.Item label='Doctor' name='doctorId' rules={[{ required: true, message: "Please choose the doctor" }]}>
        <Select
          disabled={locked}
          showSearch
          optionFilterProp='label'
          options={bookable.map((doctor) => ({ value: doctor.id, label: fullName(doctor) }))}
          onChange={(chosenDoctor: number) => {
            const chosen = form.getFieldValue("serviceId");
            const clear = chosen !== undefined && !offers(chosenDoctor, chosen);
            if (clear) form.setFieldValue("serviceId", undefined);
            setServiceCleared(clear);
          }}
        />
      </Form.Item>
      <Form.Item label='Service' name='serviceId' extra={serviceCleared ? SERVICE_CLEARED : undefined}>
        <Select
          disabled={locked || doctorId === undefined}
          allowClear
          onChange={() => setServiceCleared(false)}
          notFoundContent={servicesOf(doctorId).length === 0 ? NO_OFFERED_SERVICES : SERVICES_NOT_LOADED}
          options={props.services
            .filter((item) => offers(doctorId, item.id))
            .map((item) => ({ value: item.id, label: item.name }))}
        />
      </Form.Item>
      {/* Local date and time as typed: the page adds that day's offset when it sends them (R-060). */}
      <Form.Item label='Date' name='date' rules={[{ required: true, message: "Please enter the date" }]}>
        <Input type='date' disabled={locked} />
      </Form.Item>
      <Form.Item label='Time' name='time' rules={[{ required: true, message: "Please enter the time" }]}>
        <Input type='time' disabled={locked} />
      </Form.Item>
      {!ownOnly && (
        <Form.Item
          label='Duration (minutes)'
          name='durationMinutes'
          rules={[
            { required: true, message: "Please enter the duration" },
            { type: "number", min: 5, max: 480, message: "The duration is 5 to 480 minutes" },
          ]}
        >
          <InputNumber disabled={locked} />
        </Form.Item>
      )}
      {props.mode === "edit" && (
        <Form.Item label='Status' name='status'>
          <Radio.Group
            disabled={locked}
            options={props.statusChoices.map((status) => ({ value: status, label: status }))}
          />
        </Form.Item>
      )}
      <Form.Item
        label='Reason'
        name='reason'
        rules={[{ max: 500, message: "The reason can have at most 500 characters" }]}
      >
        <Input.TextArea disabled={locked} />
      </Form.Item>
      {props.mode === "edit" && (
        <Form.Item
          label='Notes'
          name='notes'
          rules={[{ max: 2000, message: "The notes can have at most 2000 characters" }]}
        >
          <Input.TextArea />
        </Form.Item>
      )}
      <Form.Item>
        <Button type='primary' htmlType='submit' loading={isSaving}>
          {props.mode === "create" ? "Book" : "Save"}
        </Button>
      </Form.Item>
    </Form>
  );
};

export default AppointmentForm;
