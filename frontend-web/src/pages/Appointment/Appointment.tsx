import { useEffect, useMemo, useRef, useState } from "react";
import { useSelector } from "react-redux";
import { Alert, Button, Form, Input, Modal, Popconfirm, Select, Space, Table, Tooltip, message } from "antd";
import type { TableProps } from "antd";
import Title from "antd/es/typography/Title";
import { HiOutlineBan, HiOutlinePencilAlt, HiOutlinePlus, HiOutlineReply } from "react-icons/hi";
import api from "../../api/AxiosConfig";
import { apiErrorMessage } from "../../api/apiError";
import { appointmentActions, canOpenPatientList } from "../../auth/access";
import { getHospitalRoles } from "../../auth/keycloak";
import DrawerComponent from "../../components/atoms/drawer/DrawerComponent";
import {
  addAppointment,
  cancelAppointment,
  correctAppointmentStatus,
  fetchAppointment,
  fetchAppointments,
  fetchUnclosedCount,
  selectAppointmentError,
  selectAppointments,
  selectAppointmentStatus,
  updateAppointment,
  type UpdateRefusal,
} from "../../features/appointment/appointmentSlice";
import { fetchDoctors, selectDoctors } from "../../features/doctor/doctorSlice";
import { fetchPatients, selectPatients } from "../../features/patient/patientSlice";
import { fetchServices, selectServices } from "../../features/service/serviceSlice";
import { store } from "../../store/store";
import type { Appointment, AppointmentFilter } from "../../types/Appointment";
import AppointmentForm from "./AppointmentForm";
import CorrectStatusForm from "./CorrectStatusForm";
import { correctionTargets, rowActions, statusChoices } from "./appointmentRules";
import { endOfDay, endOfYesterday, formatLocal, startOfDay, today } from "./localTime";
import { patientOption } from "../Admission/admissionRules";
import "./Appointment.scss";

/** What a patient whose account has no patient record sees (RISK_REGISTER Q-103 3, as Q-019). */
export const UNLINKED_PATIENT = "Your account is not linked to a patient record yet. Ask the clinic to link it.";

type Filters = { patientId?: number; doctorId?: number; fromDay?: string; toDay?: string };
type Own =
  { state: "not needed" } | { state: "loading" } | { state: "unlinked" } | { state: "linked"; patientId: number };
/** "…" until the first answer, so a number not known yet never reads as 0 (R-050). */
type Count = number | "…" | "unavailable";
type Drawer = { mode: "create" } | { mode: "edit"; appointment: Appointment } | undefined;

const AppointmentPage: React.FC = () => {
  // Read from the current token on every render (Q-015): each role sees only what it may use (R-067, Q-102).
  const roles = getHospitalRoles();
  const actions = appointmentActions(roles);
  const staffLists = canOpenPatientList(roles);
  const appointments = useSelector(selectAppointments);
  const status = useSelector(selectAppointmentStatus);
  const error = useSelector(selectAppointmentError);
  const doctors = useSelector(selectDoctors);
  const patients = useSelector(selectPatients);
  const services = useSelector(selectServices);

  // A patient without a staff role sees and books only their own appointments; the page needs their patient id.
  const [own, setOwn] = useState<Own>(actions.listOwnOnly ? { state: "loading" } : { state: "not needed" });
  // The first view shows what is still to come: from the start of today, so today's started visits stay (Q-102 6, Q-104).
  const [filters, setFilters] = useState<Filters>({ fromDay: today() });
  const [drawer, setDrawer] = useState<Drawer>();
  const [correcting, setCorrecting] = useState<Appointment>();
  // Visits from before today that nobody closed: staff see how many there are and can list them (R-050, Q-218).
  const [unclosedView, setUnclosedView] = useState(false);
  const [unclosedCount, setUnclosedCount] = useState<Count>("…");
  const latestCount = useRef<unknown>();
  const loadCount = () => {
    const request = store.dispatch(fetchUnclosedCount(endOfYesterday()));
    latestCount.current = request;
    // An answer to an older request is dropped, so a late one never wins (R-064).
    const show = (count: Count) => {
      if (latestCount.current === request) setUnclosedCount(count);
    };
    request.unwrap().then(show, () => show("unavailable"));
  };

  // Stryker disable ArrayDeclaration: the effect's empty dependency list runs it once; a constant one ("Stryker was
  // here") does the same, so that mutant is equivalent.
  useEffect(() => {
    if (actions.listOwnOnly)
      api
        .get("/User/me")
        .then(({ data }) =>
          setOwn(data.patientId ? { state: "linked", patientId: data.patientId } : { state: "unlinked" }),
        )
        .catch((failure) => message.error(apiErrorMessage(failure)));
    store.dispatch(fetchDoctors());
    store.dispatch(fetchServices());
    if (staffLists) store.dispatch(fetchPatients());
    if (staffLists) loadCount();
    // eslint-disable-next-line react-hooks/exhaustive-deps -- once per page visit: the roles come from the token the page opened with
  }, []);
  // Stryker restore ArrayDeclaration

  // Filters live in this component only, never in the URL or storage (R-090).
  const query = useMemo<AppointmentFilter>(
    () => ({
      ...(actions.listOwnOnly ? {} : { patientId: filters.patientId, doctorId: filters.doctorId }),
      from: filters.fromDay ? startOfDay(filters.fromDay) : undefined,
      to: filters.toDay ? endOfDay(filters.toDay) : undefined,
      ...(unclosedView && { open: true, from: undefined, to: endOfYesterday() }),
    }),
    [filters, actions.listOwnOnly, unclosedView],
  );
  const loadList = () =>
    // A list that cannot be loaded says so, here and below the filters (R-064).
    store
      .dispatch(fetchAppointments(query))
      .unwrap()
      .catch((reason: string) => message.error(reason));
  const listReady = own.state === "not needed" || own.state === "linked";
  useEffect(() => {
    if (listReady) loadList();
    // eslint-disable-next-line react-hooks/exhaustive-deps -- loadList reads only `query`, which is listed
  }, [query, listReady]);

  if (own.state === "unlinked") return <p>{UNLINKED_PATIENT}</p>;

  const now = Date.now();
  const sorted = [...appointments].sort((a, b) => Date.parse(a.scheduledAt) - Date.parse(b.scheduledAt));

  const openEdit = (appointment: Appointment) =>
    // The form starts from the appointment as stored now (Q-102 9, R-088); if that load fails, the reason is shown
    // and the form stays closed (Q-103 4).
    store
      .dispatch(fetchAppointment(appointment.id))
      .unwrap()
      .then((current) => setDrawer({ mode: "edit", appointment: current }))
      .catch((reason: string) => message.error(reason));

  const cancel = (id: number) =>
    store
      .dispatch(cancelAppointment(id))
      .unwrap()
      .then(() => message.success("Appointment cancelled"))
      .catch((reason: string) => message.error(reason));

  const columns: TableProps<Appointment>["columns"] = [
    { title: "Time", key: "time", render: (_, row) => formatLocal(row.scheduledAt) },
    { title: "Patient", dataIndex: "patientName", key: "patientName" },
    { title: "Doctor", dataIndex: "doctorName", key: "doctorName" },
    { title: "Service", dataIndex: "serviceName", key: "serviceName" },
    { title: "Duration", key: "duration", render: (_, row) => `${row.durationMinutes} min` },
    { title: "Status", dataIndex: "status", key: "status" },
    {
      title: "Action",
      key: "action",
      render: (_, row) => {
        const allowed = rowActions(actions, row, now);
        return (
          <Space size='middle'>
            {allowed.edit && (
              <Tooltip title='Edit'>
                <Button aria-label='Edit' onClick={() => openEdit(row)} icon={<HiOutlinePencilAlt />} />
              </Tooltip>
            )}
            {allowed.cancel && (
              <Tooltip title='Cancel'>
                <Popconfirm
                  title='Cancel this appointment?'
                  okText='Cancel appointment'
                  cancelText='Keep'
                  onConfirm={() => cancel(row.id)}
                >
                  <Button aria-label='Cancel' icon={<HiOutlineBan />} />
                </Popconfirm>
              </Tooltip>
            )}
            {allowed.correct && (
              <Tooltip title='Correct status'>
                <Button aria-label='Correct status' onClick={() => setCorrecting(row)} icon={<HiOutlineReply />} />
              </Tooltip>
            )}
          </Space>
        );
      },
    },
  ];

  const fullName = (person: { firstName: string; lastName: string }) => `${person.firstName} ${person.lastName}`;

  return (
    <div className='service-container'>
      <div className='service-container--header'>
        <Title level={4}>Appointments</Title>
        {staffLists && (
          <Button
            onClick={() => {
              setUnclosedView(true);
              loadCount();
            }}
          >{`Unclosed appointments (${unclosedCount})`}</Button>
        )}
        {unclosedView && <Button onClick={() => setUnclosedView(false)}>Back to the appointment list</Button>}
        {/* A user who books only for themselves needs their patient id first (Q-102 2). */}
        {actions.book && listReady && (
          <Button type='primary' icon={<HiOutlinePlus />} onClick={() => setDrawer({ mode: "create" })}>
            Book an appointment
          </Button>
        )}
      </div>
      <Form
        name='filters'
        layout='inline'
        initialValues={filters}
        // Only the changed field: the dates are not on the form while the unclosed visits are listed, and stay as they were.
        onValuesChange={(changed: Filters) => setFilters((former) => ({ ...former, ...changed }))}
        className='appointments--filters'
      >
        {!actions.listOwnOnly && (
          <>
            <Form.Item label='Filter by patient' name='patientId'>
              <Select
                allowClear
                showSearch
                optionFilterProp='label'
                className='appointments--filter-select'
                options={patients.map((patient) => ({ value: patient.id, label: patientOption(patient) }))}
              />
            </Form.Item>
            <Form.Item label='Filter by doctor' name='doctorId'>
              <Select
                allowClear
                showSearch
                optionFilterProp='label'
                className='appointments--filter-select'
                options={doctors.map((doctor) => ({ value: doctor.id, label: fullName(doctor) }))}
              />
            </Form.Item>
          </>
        )}
        {!unclosedView && (
          <>
            <Form.Item label='From' name='fromDay'>
              <Input type='date' />
            </Form.Item>
            <Form.Item label='To' name='toDay'>
              <Input type='date' />
            </Form.Item>
          </>
        )}
      </Form>
      {status === "failed" ? (
        <Alert type='error' showIcon message='The appointments could not be loaded.' description={error} />
      ) : (
        <Table
          loading={status === "loading" || own.state === "loading"}
          columns={columns}
          dataSource={sorted}
          rowKey='id'
          pagination={false}
        />
      )}
      <DrawerComponent
        isOpen={drawer !== undefined}
        title={drawer?.mode === "edit" ? "Edit appointment" : "Book an appointment"}
        handleClose={() => setDrawer(undefined)}
        content={
          drawer?.mode === "create" ? (
            <AppointmentForm
              mode='create'
              // Stryker disable next-line ConditionalExpression: only a linked state has a patientId; the check narrows the type
              ownPatientId={own.state === "linked" ? own.patientId : undefined}
              patients={patients}
              doctors={doctors}
              services={services}
              onSubmit={async (body) => {
                // The drawer closes only once the API booked it; a refusal keeps the input (R-062).
                try {
                  await store.dispatch(addAppointment(body)).unwrap();
                  message.success("Appointment booked");
                  setDrawer(undefined);
                } catch (reason) {
                  message.error(reason as string);
                }
              }}
            />
          ) : drawer?.mode === "edit" ? (
            <AppointmentForm
              mode='edit'
              appointment={drawer.appointment}
              statusChoices={statusChoices(actions, drawer.appointment, now)}
              doctors={doctors}
              services={services}
              onSubmit={async (body) => {
                try {
                  await store.dispatch(updateAppointment({ id: drawer.appointment.id, body })).unwrap();
                  // A closed visit leaves the list of unclosed ones; the normal list keeps the row.
                  if (unclosedView) loadList();
                  loadCount();
                  message.success("Appointment saved");
                  setDrawer(undefined);
                } catch (failure) {
                  const refusal = failure as UpdateRefusal;
                  message.error(refusal.message);
                  // Changed meanwhile (409, R-088): the list shows what the API holds now; the form keeps the input.
                  if (refusal.status === 409) {
                    loadList();
                    loadCount();
                  }
                }
              }}
            />
          ) : null
        }
      />
      <Modal
        open={correcting !== undefined}
        title='Correct status'
        footer={null}
        destroyOnClose
        onCancel={() => setCorrecting(undefined)}
      >
        {correcting && (
          <CorrectStatusForm
            targets={correctionTargets(correcting, now)}
            onSubmit={async ({ status: target, reason }) => {
              try {
                await store.dispatch(correctAppointmentStatus({ id: correcting.id, status: target, reason })).unwrap();
                message.success("Status corrected");
                setCorrecting(undefined);
              } catch (failure) {
                message.error(failure as string);
              }
            }}
          />
        )}
      </Modal>
    </div>
  );
};

export default AppointmentPage;
