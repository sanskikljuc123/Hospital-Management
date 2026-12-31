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
  fetchAppointmentCount,
  fetchAppointments,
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
/**
 * What staff still have to do, each a list with its count: visits from before today that nobody closed (R-050, Q-218) and
 * future ones of a doctor who takes no appointments any more (R-055, Q-219). The filters are read at each request, so
 * "now" is never the moment the page was opened.
 */
const toDo = {
  unclosed: { title: "Unclosed appointments", filter: () => ({ open: true, from: undefined, to: endOfYesterday() }) },
  reassign: {
    title: "Appointments to reassign",
    filter: () => ({ open: true, doctorInactive: true, from: new Date().toISOString(), to: undefined }),
  },
} satisfies Record<string, { title: string; filter: () => AppointmentFilter }>;
type ToDo = keyof typeof toDo;
const toDoLists = Object.keys(toDo) as ToDo[];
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
  // The list staff work through instead of the normal one, and how many are left in each.
  const [view, setView] = useState<ToDo>();
  const [counts, setCounts] = useState<Record<ToDo, Count>>({ unclosed: "…", reassign: "…" });
  const latestCount = useRef<Partial<Record<ToDo, unknown>>>({});
  const loadCounts = () =>
    toDoLists.forEach((list) => {
      const request = store.dispatch(fetchAppointmentCount(toDo[list].filter()));
      latestCount.current[list] = request;
      // An answer to an older request is dropped, so a late one never wins (R-064).
      const show = (count: Count) => {
        if (latestCount.current[list] === request) setCounts((former) => ({ ...former, [list]: count }));
      };
      request.unwrap().then(show, () => show("unavailable"));
    });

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
    if (staffLists) loadCounts();
    // eslint-disable-next-line react-hooks/exhaustive-deps -- once per page visit: the roles come from the token the page opened with
  }, []);
  // Stryker restore ArrayDeclaration

  // Filters live in this component only, never in the URL or storage (R-090).
  const query = useMemo<AppointmentFilter>(
    () => ({
      ...(actions.listOwnOnly ? {} : { patientId: filters.patientId, doctorId: filters.doctorId }),
      from: filters.fromDay ? startOfDay(filters.fromDay) : undefined,
      to: filters.toDay ? endOfDay(filters.toDay) : undefined,
    }),
    [filters, actions.listOwnOnly],
  );
  const loadList = () =>
    // A list that cannot be loaded says so, here and below the filters (R-064).
    store
      .dispatch(fetchAppointments({ ...query, ...(view && toDo[view].filter()) }))
      .unwrap()
      .catch((reason: string) => message.error(reason));
  const listReady = own.state === "not needed" || own.state === "linked";
  useEffect(() => {
    if (listReady) loadList();
    // eslint-disable-next-line react-hooks/exhaustive-deps -- loadList reads only `query` and `view`, which are listed
  }, [query, view, listReady]);
  /** After a change: it leaves the list of what is still to do; the normal list keeps the row. */
  const refresh = () => {
    if (view) loadList();
    if (staffLists) loadCounts();
  };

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

  const cancel = async (id: number) => {
    try {
      await store.dispatch(cancelAppointment(id)).unwrap();
      message.success("Appointment cancelled");
    } catch (reason) {
      message.error(reason as string);
    }
    // Also after a refusal: a colleague may have closed it meanwhile.
    refresh();
  };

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
        {staffLists &&
          toDoLists.map((list) => (
            <Button
              key={list}
              onClick={() => {
                setView(list);
                loadCounts();
              }}
            >{`${toDo[list].title} (${counts[list]})`}</Button>
          ))}
        {view && <Button onClick={() => setView(undefined)}>Back to the appointment list</Button>}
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
        // Only the changed field: the dates are not on the form while a list of what is still to do is shown, and stay as they were.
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
        {!view && (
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
                  refresh();
                  message.success("Appointment saved");
                  setDrawer(undefined);
                } catch (failure) {
                  const refusal = failure as UpdateRefusal;
                  message.error(refusal.message);
                  // Changed meanwhile (409, R-088): the list shows what the API holds now; the form keeps the input.
                  if (refusal.status === 409) {
                    loadList();
                    loadCounts();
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
