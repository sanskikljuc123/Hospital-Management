import { Fragment, ReactNode, useEffect, useState } from "react";
import { useSelector } from "react-redux";
import { Alert, Button, Form, Modal, Select, Space, Table, Tooltip, message } from "antd";
import type { TableProps } from "antd";
import Title from "antd/es/typography/Title";
import {
  HiOutlineBan,
  HiOutlineClock,
  HiOutlineLogout,
  HiOutlinePlus,
  HiOutlineReply,
  HiOutlineSwitchHorizontal,
  HiOutlineUserCircle,
} from "react-icons/hi";
import api from "../../api/AxiosConfig";
import { apiErrorMessage, isOutdated } from "../../api/apiError";
import { admissionActions } from "../../auth/access";
import { getHospitalRoles } from "../../auth/keycloak";
import {
  fetchAdmissions,
  selectAdmissionError,
  selectAdmissions,
  selectAdmissionStatus,
} from "../../features/admission/admissionSlice";
import {
  fetchDepartments,
  selectDepartments,
  selectDepartmentsStatus,
} from "../../features/department/departmentSlice";
import { fetchDoctors, selectDoctors } from "../../features/doctor/doctorSlice";
import { fetchPatients, selectPatients } from "../../features/patient/patientSlice";
import { store } from "../../store/store";
import type { Admission, AdmissionStatus, Me } from "../../types/Admission";
import { UNLINKED_PATIENT } from "../Appointment/Appointment";
import { formatLocal } from "../Appointment/localTime";
import { departmentLabel, UNKNOWN_DEPARTMENT } from "../departmentLabel";
import { UNLINKED_DOCTOR, UNLINKED_NURSE } from "../MedicalRecord/MedicalRecord";
import {
  AdmitForm,
  CancelForm,
  ChangeDoctorForm,
  DischargeForm,
  LateTransferForm,
  ReasonForm,
  TransferForm,
} from "./AdmissionForms";
import { matchesFilters, patientOfStay, patientOption, rowActions, TYPE_LABELS } from "./admissionRules";
import type { AdmissionAction, AdmissionFilters } from "./admissionRules";
import "./Admission.scss";

export const NO_OWN_DEPARTMENT = "You are not assigned to a department. Ask an administrator to assign you.";
export const OWN_DEPARTMENTS_UNAVAILABLE = "Your departments could not be loaded, so you can only read the stays.";
/** The caller's department changed while the page was open, e.g. an assignment ended (Q-204). */
export const NOT_YOURS = "You no longer work in the department of this stay, or did not admit the patient.";
export const STAY_CHANGED = "This stay has changed meanwhile. The list shows it as it is now.";
export const NOT_IN_LIST = " The stay does not match the filters, so the list does not show it.";
/** The states as the user reads them; an open stay is called Admitted by the API. */
export const STATUS_LABELS: Record<AdmissionStatus, string> = {
  Admitted: "Open",
  Discharged: "Discharged",
  Cancelled: "Cancelled",
};

const ACTIONS: Record<AdmissionAction, { label: string; done: string; icon: ReactNode }> = {
  transfer: { label: "Transfer", done: "Patient transferred.", icon: <HiOutlineSwitchHorizontal /> },
  changeDoctor: { label: "Change doctor", done: "Responsible doctor changed.", icon: <HiOutlineUserCircle /> },
  discharge: { label: "Discharge", done: "Patient discharged.", icon: <HiOutlineLogout /> },
  cancel: { label: "Cancel admission", done: "Admission cancelled.", icon: <HiOutlineBan /> },
  lateTransfer: { label: "Enter a missed transfer", done: "Missed transfer entered.", icon: <HiOutlineClock /> },
  reopen: { label: "Reopen stay", done: "Stay reopened.", icon: <HiOutlineReply /> },
  correctTransfer: { label: "Correct transfer", done: "Transfer corrected.", icon: <HiOutlineReply /> },
};

type Dialog = { kind: "admit" } | { kind: AdmissionAction; stay: Admission } | undefined;

const AdmissionPage: React.FC = () => {
  // Read from the current token on every render (Q-015): each role sees only what it may use (R-067).
  const actions = admissionActions(getHospitalRoles());
  const stays = useSelector(selectAdmissions);
  const status = useSelector(selectAdmissionStatus);
  const error = useSelector(selectAdmissionError);
  const departments = useSelector(selectDepartments);
  const departmentsStatus = useSelector(selectDepartmentsStatus);
  const doctors = useSelector(selectDoctors);
  const patients = useSelector(selectPatients);

  // A patient needs their link, a doctor or nurse their departments too; an administrator neither.
  const needsMe = actions.listOwnOnly || actions.admit;
  const [me, setMe] = useState<Me>();
  const [meFailed, setMeFailed] = useState(false);
  // Staff first see who is in the hospital now (Q-206); a patient sees all their own stays. The filters live in this
  // component only, never in the URL or storage (R-090).
  const [filters, setFilters] = useState<AdmissionFilters>(actions.listOwnOnly ? {} : { status: "Admitted" });
  const [dialog, setDialog] = useState<Dialog>();

  const loadMe = async (): Promise<Me> => {
    const { data } = await api.get<Me>("/User/me");
    setMe(data);
    setMeFailed(false);
    return data;
  };
  // A list that cannot be loaded says so below the filters (R-064).
  const loadList = () => store.dispatch(fetchAdmissions());
  const showReason = (reason: string) => message.error(reason);

  // Stryker disable ArrayDeclaration: the empty dependency list runs the effect once; a constant one does the same.
  useEffect(() => {
    if (needsMe)
      loadMe().catch((failure: unknown) => {
        setMeFailed(true);
        showReason(apiErrorMessage(failure));
      });
    store.dispatch(fetchDepartments());
    if (!actions.listOwnOnly) {
      store.dispatch(fetchDoctors()).unwrap().catch(showReason);
      store.dispatch(fetchPatients()).unwrap().catch(showReason);
    }
    // eslint-disable-next-line react-hooks/exhaustive-deps -- once per page visit: the roles come from the token the page opened with
  }, []);
  // Stryker restore ArrayDeclaration

  const listReady = !actions.listOwnOnly || me?.patientId != null;
  useEffect(() => {
    if (listReady) loadList();
  }, [listReady]);

  if (actions.listOwnOnly && me !== undefined && me.patientId === null) return <p>{UNLINKED_PATIENT}</p>;

  const departmentName = (id: number) => departmentLabel(id, departments, departmentsStatus);
  const actionsOf = (stay: Admission, all: Admission[], caller = me) =>
    rowActions(actions, caller, stay, all, departmentName(stay.departmentId) === UNKNOWN_DEPARTMENT);
  const describe = (stay: Admission) => `${patientOfStay(stay, patients)}, admitted ${formatLocal(stay.admittedAt)}`;

  /** The departments are asked again, so an assignment that ended meanwhile is not offered (Q-204). */
  const openAdmit = () =>
    loadMe()
      .then(({ departmentIds }) => departmentIds.length > 0 && setDialog({ kind: "admit" }))
      .catch((failure: unknown) => showReason(apiErrorMessage(failure)));

  /**
   * A correction or a missed transfer starts from the stay as it is stored now, not from an old row (R-165, R-166, Q-213).
   * All but a correction ask the caller's departments again, so an assignment that ended meanwhile offers nothing more (Q-204).
   */
  const openAction = async (kind: AdmissionAction, stay: Admission) => {
    let caller = me;
    if (kind !== "reopen" && kind !== "correctTransfer") {
      try {
        caller = await loadMe();
      } catch (failure) {
        return showReason(apiErrorMessage(failure));
      }
      if (!actionsOf(stay, stays, caller).includes(kind)) return message.warning(NOT_YOURS);
      if (kind !== "lateTransfer") return setDialog({ kind, stay });
    }
    try {
      const all = await loadList().unwrap();
      const current = all.find((item) => item.id === stay.id);
      if (current && actionsOf(current, all, caller).includes(kind)) setDialog({ kind, stay: current });
      else message.warning(STAY_CHANGED);
    } catch (reason) {
      showReason(reason as string);
    }
  };

  /** Sends an action; the dialog closes only once the API accepted it, a refusal keeps the input (R-062). */
  const send = async (path: string, body: object, done: string) => {
    const sentFrom = dialog;
    try {
      const { data } = await api.post<Admission>(path, body);
      message.success(done + (matchesFilters(data, filters) ? "" : NOT_IN_LIST));
      // A dialog closed and another opened while this was saving: that one keeps its input.
      setDialog((open) => (open === sentFrom ? undefined : open));
      loadList();
    } catch (failure) {
      showReason(apiErrorMessage(failure));
      // Someone else changed the stay or the caller's place meanwhile: the list and its actions show both as they are
      // now (R-166).
      if (isOutdated(failure)) {
        loadList();
        if (needsMe) loadMe().catch(() => setMeFailed(true));
      }
    }
  };

  const columns: TableProps<Admission>["columns"] = [
    { title: "Patient", key: "patient", render: (_, row) => patientOfStay(row, patients) },
    { title: "Type", key: "type", render: (_, row) => TYPE_LABELS[row.type] },
    { title: "Department", key: "department", render: (_, row) => departmentName(row.departmentId) },
    { title: "Responsible doctor", dataIndex: "responsibleDoctorName", key: "responsibleDoctorName" },
    { title: "Status", key: "status", render: (_, row) => STATUS_LABELS[row.status] },
    { title: "Admitted", key: "admittedAt", render: (_, row) => formatLocal(row.admittedAt) },
    {
      title: "Discharged",
      key: "dischargedAt",
      render: (_, row) => (row.dischargedAt ? formatLocal(row.dischargedAt) : ""),
    },
    {
      title: "Transfers",
      key: "transfers",
      render: (_, row) => (
        <ul className='admissions--transfers'>
          {row.transfers.map((move) => (
            <li key={move.transferredAt}>
              {`${formatLocal(move.transferredAt)} ${departmentName(move.fromDepartmentId)} → ${departmentName(move.toDepartmentId)}`}
            </li>
          ))}
        </ul>
      ),
    },
    ...(actions.listOwnOnly
      ? []
      : [
          {
            title: "Action",
            key: "action",
            render: (_: unknown, row: Admission) => (
              <Space size='middle'>
                {actionsOf(row, stays).map((kind) => (
                  <Tooltip key={kind} title={ACTIONS[kind].label}>
                    <Button
                      aria-label={`${ACTIONS[kind].label}: ${describe(row)}`}
                      onClick={() => openAction(kind, row)}
                      icon={ACTIONS[kind].icon}
                    />
                  </Tooltip>
                ))}
              </Space>
            ),
          },
        ]),
  ];

  const act = (kind: AdmissionAction, stay: Admission, path: string) => (body: object) =>
    send(`/Admission/${stay.id}/${path}`, body, ACTIONS[kind].done);

  const renderDialog = () => {
    if (dialog === undefined) return null;
    if (dialog.kind === "admit")
      return (
        <AdmitForm
          patients={patients}
          departments={departments.filter((department) => me!.departmentIds.includes(department.id))}
          doctors={doctors}
          onSubmit={(body) => send("/Admission", body, "Patient admitted.")}
        />
      );
    const { kind, stay } = dialog;
    switch (kind) {
      case "transfer":
        return (
          <TransferForm
            departments={departments.filter((department) => department.id !== stay.departmentId)}
            doctors={doctors}
            onSubmit={act(kind, stay, "transfer")}
          />
        );
      case "lateTransfer":
        return (
          <LateTransferForm
            stay={stay}
            departments={departments.filter((department) => department.id !== stay.departmentId)}
            doctors={doctors}
            onSubmit={act(kind, stay, "transfer")}
          />
        );
      case "changeDoctor":
        return (
          <ChangeDoctorForm
            doctors={doctors.filter(
              (doctor) => doctor.departmentId === stay.departmentId && doctor.id !== stay.responsibleDoctorId,
            )}
            onSubmit={act(kind, stay, "responsible-doctor")}
          />
        );
      case "discharge":
        return <DischargeForm stay={stay} onSubmit={act(kind, stay, "discharge")} />;
      case "cancel":
        return <CancelForm onSubmit={() => act(kind, stay, "cancel")({})} />;
      case "reopen":
        return (
          <ReasonForm
            explanation='The discharge is taken back and the stay is open again.'
            submit='Reopen stay'
            onSubmit={(reason) => act(kind, stay, "correct-discharge")({ reason })}
          />
        );
      case "correctTransfer": {
        const former = stay.transfers[stay.transfers.length - 1].fromDepartmentId;
        return (
          <ReasonForm
            explanation={`The patient returns from ${departmentName(stay.departmentId)} to ${departmentName(former)}, under the doctor who was responsible before the transfer. ${departmentName(stay.departmentId)} loses the access the transfer gave it.`}
            submit='Correct transfer'
            onSubmit={(reason) => act(kind, stay, "correct-transfer")({ departmentId: stay.departmentId, reason })}
          />
        );
      }
    }
  };

  const linked = me !== undefined && (me.doctorId !== null || me.nurseId !== null);
  const worksSomewhere = linked && me.departmentIds.length > 0;

  return (
    <div className='service-container'>
      <div className='service-container--header'>
        <Title level={4}>Admissions</Title>
        {actions.admit && worksSomewhere && (
          <Button type='primary' icon={<HiOutlinePlus />} onClick={openAdmit}>
            Admit a patient
          </Button>
        )}
      </div>
      {actions.admit && meFailed && <Alert type='warning' showIcon message={OWN_DEPARTMENTS_UNAVAILABLE} />}
      {actions.admit && me !== undefined && !worksSomewhere && (
        // Only a doctor may transfer, so that action tells the two roles apart.
        <Alert
          type='info'
          showIcon
          message={linked ? NO_OWN_DEPARTMENT : actions.transfer ? UNLINKED_DOCTOR : UNLINKED_NURSE}
        />
      )}
      {!actions.listOwnOnly && (
        <Form
          name='filters'
          layout='inline'
          initialValues={filters}
          onValuesChange={(_, all: AdmissionFilters) => setFilters(all)}
          className='admissions--filters'
        >
          <Form.Item label='Filter by status' name='status'>
            <Select
              allowClear
              placeholder='All'
              className='admissions--filter-select'
              options={(Object.keys(STATUS_LABELS) as AdmissionStatus[]).map((value) => ({
                value,
                label: STATUS_LABELS[value],
              }))}
            />
          </Form.Item>
          <Form.Item label='Filter by department' name='departmentId'>
            <Select
              allowClear
              placeholder='All'
              className='admissions--filter-select'
              options={departments.map((department) => ({ value: department.id, label: department.name }))}
            />
          </Form.Item>
          <Form.Item label='Filter by patient' name='patientId'>
            <Select
              allowClear
              showSearch
              placeholder='All'
              optionFilterProp='label'
              className='admissions--filter-select'
              options={patients.map((patient) => ({ value: patient.id, label: patientOption(patient) }))}
            />
          </Form.Item>
        </Form>
      )}
      {status === "failed" || (actions.listOwnOnly && meFailed) ? (
        <Alert type='error' showIcon message='The stays could not be loaded.' description={error} />
      ) : (
        <Table
          loading={status === "loading" || !listReady}
          columns={columns}
          dataSource={stays.filter((stay) => matchesFilters(stay, filters))}
          rowKey='id'
          pagination={false}
          locale={{ emptyText: "No stays" }}
        />
      )}
      <Modal
        open={dialog !== undefined}
        title={dialog?.kind === "admit" ? "Admit a patient" : dialog && ACTIONS[dialog.kind].label}
        footer={null}
        destroyOnClose
        onCancel={() => setDialog(undefined)}
      >
        {dialog && dialog.kind !== "admit" && (
          <p>{`${describe(dialog.stay)}, ${departmentName(dialog.stay.departmentId)}`}</p>
        )}
        {/* Each stay has its own form: two actions pressed quickly never share input or a draft warning (R-166). */}
        <Fragment key={dialog && dialog.kind !== "admit" ? dialog.stay.id : "admit"}>{renderDialog()}</Fragment>
      </Modal>
    </div>
  );
};

export default AdmissionPage;
