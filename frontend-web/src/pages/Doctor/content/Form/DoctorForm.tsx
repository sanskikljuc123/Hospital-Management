import React, { useEffect } from "react";
import { Form, Input, Button, Select, DatePicker } from "antd";
import dayjs, { Dayjs } from "dayjs";
import { store } from "../../../../store/store";
import { fetchServices, selectServices } from "../../../../features/service/serviceSlice";
import { useSelector } from "react-redux";
import { Doctor } from "../../../../types/Dctor";
import DepartmentField from "../../../DepartmentField";
import { blankToNull } from "../../../optionalText";

interface DoctorFormProps {
  doctor?: Doctor;
  onSubmit: (values: Doctor) => void;
}

const DoctorForm: React.FC<DoctorFormProps> = ({ doctor, onSubmit }) => {
  const [form] = Form.useForm();
  const services = useSelector(selectServices);
  useEffect(() => {
    store.dispatch(fetchServices());
  }, []);

  // The API stores the birthday as a calendar date. Read only the date part ("1980-01-02") and show it as
  // that local day, so the picker never moves it to the previous day in a time zone west of UTC.
  const initialValues = doctor
    ? { ...doctor, birthday: doctor.birthday ? dayjs(doctor.birthday.slice(0, 10)) : undefined }
    : {};
  // Send the birthday as "YYYY-MM-DD", not as a UTC timestamp: local midnight in UTC+1 is the day before
  // in UTC and would be saved one day early.
  const handleSubmit = async (values: Omit<Doctor, "birthday"> & { birthday?: Dayjs }) => {
    onSubmit({
      ...values,
      birthday: values.birthday ? values.birthday.format("YYYY-MM-DD") : null,
      // Empty or only spaces is no address (Q-129).
      address: blankToNull(values.address),
      // No services picked: an empty list, never null (the API reads the list, Q-129).
      serviceIds: values.serviceIds ?? [],
      // A cleared picker sends null, never leaves the field out (Q-116).
      departmentId: values.departmentId ?? null,
    } as unknown as Doctor);
  };

  return (
    <Form form={form} initialValues={initialValues} onFinish={handleSubmit} layout='vertical'>
      {/* Hidden input field for id */}
      {doctor && (
        <Form.Item name='id' style={{ display: "none" }}>
          <Input type='hidden' />
        </Form.Item>
      )}
      {/* The API's rules (DoctorCreationDto.cs): only the two names are required; address, birthday and services are
          optional (RISK_REGISTER Q-129). */}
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
        <Button type='primary' htmlType='submit'>
          {doctor ? "Update Doctor" : "Create Doctor"}
        </Button>
      </Form.Item>
    </Form>
  );
};

export default DoctorForm;
