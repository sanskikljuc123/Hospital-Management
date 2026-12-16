import React, { useEffect, useState } from "react";
import { Form, Input, Button, Select, DatePicker, message } from "antd";
import dayjs, { Dayjs } from "dayjs";
import { store } from "../../../../store/store";
import { fetchServices, selectServices } from "../../../../features/service/serviceSlice";
import { useSelector } from "react-redux";
import { Doctor } from "../../../../types/Dctor";
import DepartmentField from "../../../DepartmentField";
import { blankToNull } from "../../../optionalText";

// The API's 409 texts (StaffRegister.cs, DoctorServiceImp.cs); each is shown at the field it names (Q-147).
export const DUPLICATE_EMAIL = "An employee with this email already exists.";
export const DUPLICATE_NUMBER = "An employee with this employee number already exists.";
export const LINKED_EMAIL =
  "The email of a doctor who is linked to an account cannot be changed. Remove the link first.";
const FIELD_OF: Record<string, "email" | "employeeNumber"> = {
  [DUPLICATE_EMAIL]: "email",
  [LINKED_EMAIL]: "email",
  [DUPLICATE_NUMBER]: "employeeNumber",
};

interface DoctorFormProps {
  doctor?: Doctor;
  /** Rejects with the API's reason; the form shows it at its field, or as a message, and stays open. */
  onSubmit: (values: Doctor) => Promise<void>;
}

const DoctorForm: React.FC<DoctorFormProps> = ({ doctor, onSubmit }) => {
  const [form] = Form.useForm();
  const [isSaving, setIsSaving] = useState(false);
  const services = useSelector(selectServices);
  useEffect(() => {
    store.dispatch(fetchServices());
  }, []);

  // The API stores the birthday as a calendar date. Read only the date part ("1980-01-02") and show it as
  // that local day, so the picker never moves it to the previous day in a time zone west of UTC.
  const initialValues = doctor
    ? { ...doctor, birthday: doctor.birthday ? dayjs(doctor.birthday.slice(0, 10)) : undefined }
    : {};
  // The email decided which account was linked: read-only while linked (Q-147 3). A doctor linked before the field
  // existed has none yet and may get the account's email (Q-147 2).
  const emailLocked = Boolean(doctor?.linkedUserName && doctor.email);
  // Send the birthday as "YYYY-MM-DD", not as a UTC timestamp: local midnight in UTC+1 is the day before
  // in UTC and would be saved one day early.
  const toDoctor = (values: Omit<Doctor, "birthday"> & { birthday?: Dayjs }) =>
    ({
      ...values,
      birthday: values.birthday ? values.birthday.format("YYYY-MM-DD") : null,
      // Empty or only spaces is no address (Q-137).
      address: blankToNull(values.address),
      // No services picked: an empty list, never null (the API reads the list, Q-137).
      serviceIds: values.serviceIds ?? [],
      // A cleared picker sends null, never leaves the field out (Q-116).
      departmentId: values.departmentId ?? null,
    }) as unknown as Doctor;
  const handleSubmit = async (values: Omit<Doctor, "birthday"> & { birthday?: Dayjs }) => {
    setIsSaving(true);
    try {
      await onSubmit(toDoctor(values));
    } catch (reason) {
      const field = FIELD_OF[reason as string];
      if (field) form.setFields([{ name: field, errors: [reason as string] }]);
      else message.error(reason as string);
    } finally {
      setIsSaving(false);
    }
  };

  return (
    <Form form={form} initialValues={initialValues} onFinish={handleSubmit} layout='vertical'>
      {/* Hidden input field for id */}
      {doctor && (
        <Form.Item name='id' style={{ display: "none" }}>
          <Input type='hidden' />
        </Form.Item>
      )}
      {/* The API's rules (DoctorCreationDto.cs): the two names, the email and the employee number are required; address,
          birthday and services are optional (RISK_REGISTER Q-137, Q-147). */}
      <Form.Item
        label='Doctor First Name'
        name='firstName'
        rules={[
          { required: true, whitespace: true, message: "Please enter the doctor's first name" },
          { max: 100, message: "The first name can have at most 100 characters" },
        ]}
      >
        <Input />
      </Form.Item>
      <Form.Item
        label='Doctor Last Name'
        name='lastName'
        rules={[
          { required: true, whitespace: true, message: "Please enter the doctor's last name" },
          { max: 100, message: "The last name can have at most 100 characters" },
        ]}
      >
        <Input />
      </Form.Item>
      <Form.Item
        label='Doctor Address'
        name='address'
        rules={[{ max: 300, message: "The address can have at most 300 characters" }]}
      >
        <Input />
      </Form.Item>
      {/* HR data (Q-147): required, unique among doctors and nurses, at most 320 and 20 characters (DoctorCreationDto). */}
      <Form.Item
        label='Email'
        name='email'
        // One reason at a time, the first that applies.
        validateFirst
        rules={[
          { required: true, whitespace: true, message: "Please enter the doctor's email" },
          { max: 320, message: "The email can have at most 320 characters" },
          { type: "email", message: "Please enter a valid email address" },
        ]}
        extra={emailLocked ? "Linked to an account: remove the link before changing the email." : undefined}
      >
        <Input readOnly={emailLocked} />
      </Form.Item>
      <Form.Item
        label='Employee number'
        name='employeeNumber'
        rules={[
          { required: true, whitespace: true, message: "Please enter the employee number" },
          { max: 20, message: "The employee number can have at most 20 characters" },
        ]}
      >
        <Input />
      </Form.Item>
      {/* Shown when editing too: otherwise the birthday is not sent and PUT clears it. */}
      <Form.Item label='Doctor Birthday' name='birthday'>
        <DatePicker format='YYYY-MM-DD' />
      </Form.Item>

      <Form.Item label='Select Service' name='serviceIds'>
        <Select mode='multiple'>
          {services.map((service) => (
            <Select.Option key={service.id} value={service.id}>
              {service.name}
            </Select.Option>
          ))}
        </Select>
      </Form.Item>
      {/* The API's PUT replaces every field: the picker sends the stored department back unless it is changed (R-059). */}
      <DepartmentField storedId={doctor?.departmentId} />
      <Form.Item>
        <Button type='primary' htmlType='submit' loading={isSaving}>
          {doctor ? "Update Doctor" : "Create Doctor"}
        </Button>
      </Form.Item>
    </Form>
  );
};

export default DoctorForm;
