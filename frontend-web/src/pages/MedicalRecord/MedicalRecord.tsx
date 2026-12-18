import { useEffect, useState } from "react";
import { useSelector } from "react-redux";
import { Alert, Button, Form, Modal, Popconfirm, Select, Space, Table, Tag, Tooltip, message } from "antd";
import type { TableProps } from "antd";
import Title from "antd/es/typography/Title";
import {
  HiOutlineAnnotation,
  HiOutlineBadgeCheck,
  HiOutlineClock,
  HiOutlineFlag,
  HiOutlinePencilAlt,
  HiOutlinePlus,
  HiOutlineTrash,
} from "react-icons/hi";
import api from "../../api/AxiosConfig";
import { apiErrorMessage } from "../../api/apiError";
import { medicalRecordActions } from "../../auth/access";
import { getHospitalRoles } from "../../auth/keycloak";
import DrawerComponent from "../../components/atoms/drawer/DrawerComponent";
import {
  addMedicalRecord,
  deleteMedicalRecord,
  fetchMedicalRecord,
  fetchMedicalRecordHistory,
  fetchMedicalRecords,
  selectMedicalRecordError,
  selectMedicalRecords,
  selectMedicalRecordStatus,
  signMedicalRecord,
  updateMedicalRecord,
} from "../../features/medicalRecord/medicalRecordSlice";
import { fetchPatients, selectPatients } from "../../features/patient/patientSlice";
import { store } from "../../store/store";
import type { Appointment } from "../../types/Appointment";
import type {
  AddendumCreate,
  CorrectionRequest,
  MedicalRecord,
  MedicalRecordRevision,
} from "../../types/MedicalRecord";
import { UNLINKED_PATIENT } from "../Appointment/Appointment";
import { formatLocal } from "../Appointment/localTime";
import MedicalRecordForm from "./MedicalRecordForm";
import type { Editor } from "./MedicalRecordForm";
import RecordHistory from "./RecordHistory";
import { AddendaList, AddendumForm, CorrectionRequestList, RefuseForm, RequestCorrectionForm } from "./Corrections";
import { formatVitals, recordableAppointments } from "./medicalRecordRules";
import "./MedicalRecord.scss";

/** What a doctor whose account has no doctor profile sees; they can still read (RISK_REGISTER Q-108). */
export const UNLINKED_DOCTOR = "Your account is not linked to a doctor profile. Ask an administrator to link it.";
/** The same for a nurse: she reads, but writes only once her account is linked (Q-158). */
export const UNLINKED_NURSE = "Your account is not linked to a nurse profile. Ask an administrator to link it.";
export const CHOOSE_PATIENT = "Choose a patient to see their medical records.";
export const SIGN_CONFIRM = "Sign this record? A signed record can no longer be changed.";
export const DELETE_DRAFT_CONFIRM = "Delete this draft?";

/** The caller's links from /User/me, needed by a patient (own records) and by a doctor or nurse (create and edit). */
type Me = { patientId: number | null; doctorId: number | null; nurseId: number | null };
type Drawer = { mode: "create"; appointments: Appointment[] } | { mode: "edit"; record: MedicalRecord } | undefined;
/** The open correction dialog (Q-163, Q-164). */
type Correction =
  | { kind: "addendum"; record: MedicalRecord }
  | { kind: "request"; record: MedicalRecord }
  | { kind: "accept"; request: CorrectionRequest }
  | { kind: "refuse"; request: CorrectionRequest }
  | undefined;
const CORRECTION_TITLES = {
  addendum: "Add an addendum",
  request: "Request a correction",
  accept: "Accept the correction request",
  refuse: "Refuse the correction request",
};

const MedicalRecordPage: React.FC = () => {
  // Read from the current token on every render (Q-015): each role sees only what it may use (R-067).
  const actions = medicalRecordActions(getHospitalRoles());
  const records = useSelector(selectMedicalRecords);
  const status = useSelector(selectMedicalRecordStatus);
  const error = useSelector(selectMedicalRecordError);
  const patients = useSelector(selectPatients);

  // Undefined until /User/me has answered.
  const [me, setMe] = useState<Me>();
  // Staff choose a patient first; the page never asks for every patient's records (Q-107, R-095). The choice lives
  // in this component only, never in the URL or storage (R-090).
  const [patientId, setPatientId] = useState<number>();
  const [drawer, setDrawer] = useState<Drawer>();
  const [history, setHistory] = useState<MedicalRecordRevision[]>();
  const [correction, setCorrection] = useState<Correction>();
  // Undefined until loaded: a patient's own requests, or a doctor's open requests of the team (Q-167).
  const [requests, setRequests] = useState<CorrectionRequest[]>();

  // Stryker disable ArrayDeclaration: the empty dependency list runs the effect once; a constant one does the same.
  useEffect(() => {
    if (actions.listOwnOnly || actions.create)
      api
        .get("/User/me")
        .then(({ data }) =>
          setMe({ patientId: data.patientId ?? null, doctorId: data.doctorId ?? null, nurseId: data.nurseId ?? null }),
        )
        .catch((failure) => {
          // Without the links, a patient sees nothing and a doctor or nurse only reads.
          setMe({ patientId: null, doctorId: null, nurseId: null });
          message.error(apiErrorMessage(failure));
        });
    if (!actions.listOwnOnly) store.dispatch(fetchPatients());
    // eslint-disable-next-line react-hooks/exhaustive-deps -- once per page visit: the roles come from the token the page opened with
  }, []);
  // Stryker restore ArrayDeclaration

  // A patient's own list needs no patientId: the API filters it (F-10.1). Staff always send the chosen patient.
  const ownLinked = actions.listOwnOnly && me?.patientId != null;
  useEffect(() => {
    if (ownLinked) store.dispatch(fetchMedicalRecords({}));
    else if (!actions.listOwnOnly && patientId !== undefined) store.dispatch(fetchMedicalRecords({ patientId }));
    // eslint-disable-next-line react-hooks/exhaustive-deps -- the request follows these two values only
  }, [patientId, ownLinked]);

  // A linked patient sees their requests, a linked doctor the open requests of the team; a nurse sees none (Q-167).
  const seesRequests = actions.listCorrections && (me?.patientId != null || me?.doctorId != null);
  const loadRequests = () =>
    api
      .get<CorrectionRequest[]>("/MedicalRecord/correction-requests")
      .then(({ data }) => setRequests(data))
      .catch((failure: unknown) => message.error(apiErrorMessage(failure)));
  useEffect(() => {
    if (seesRequests) loadRequests();
    // eslint-disable-next-line react-hooks/exhaustive-deps -- loaded once the account's links are known
  }, [seesRequests]);

  if (actions.listOwnOnly && me !== undefined && me.patientId === null) return <p>{UNLINKED_PATIENT}</p>;

  // Create and edit need the account linked to a doctor or nurse profile ("Linked", SECURITY_TESTING §2, Q-108,
  // Q-158). A nurse writes only the vital signs and notes (Q-159).
  const doctorId = me?.doctorId ?? null;
  const nurseId = me?.nurseId ?? null;
  const editor: Editor | undefined = doctorId !== null ? "Doctor" : nurseId !== null ? "Nurse" : undefined;
  const mayEdit = actions.edit && editor !== undefined;
  // Only a draft changes (R-100). Its doctor (the author, always the doctor of its visit) signs or deletes it.
  const isDraft = (row: MedicalRecord) => row.status === "Draft";
  const ownDraft = (row: MedicalRecord) => isDraft(row) && row.doctorId === doctorId;
  const mayCreate = mayEdit && patientId !== undefined;
  const choosing = !actions.listOwnOnly && patientId === undefined;

  const openCreate = () =>
    // Only this doctor's started appointments with this patient that were not cancelled or missed (Q-111, Q-114 1). A
    // nurse gets the patient's visits with every doctor; the API refuses one outside her department, with the reason
    // (Q-158).
    api
      // A nurse's doctorId is null, and axios leaves a null parameter out.
      .get("/Appointment", { params: { patientId, doctorId } })
      .then(({ data }) => setDrawer({ mode: "create", appointments: recordableAppointments(data, Date.now()) }))
      .catch((failure) => message.error(apiErrorMessage(failure)));

  const openEdit = (record: MedicalRecord) =>
    // The form starts from the record as stored now (Q-109, R-056); if that load fails, the reason is shown and the
    // form stays closed (as Q-087).
    store
      .dispatch(fetchMedicalRecord(record.id))
      .unwrap()
      .then((current) => setDrawer({ mode: "edit", record: current }))
      .catch((reason: string) => message.error(reason));

  // The doctor signs the revision shown in the row; if someone saved since, the API refuses it (Q-136, 409).
  const sign = (record: MedicalRecord) =>
    store
      .dispatch(signMedicalRecord({ id: record.id, body: { revision: record.revision } }))
      .unwrap()
      .then(() => message.success("Medical record signed"))
      .catch((reason: string) => message.error(reason));

  const deleteDraft = (record: MedicalRecord) =>
    store
      .dispatch(deleteMedicalRecord(record.id))
      .unwrap()
      .then(() => message.success("Draft deleted"))
      .catch((reason: string) => message.error(reason));

  // After an addendum or a decision the list shows the record with its addenda as stored now.
  const reload = () => {
    if (actions.listOwnOnly) store.dispatch(fetchMedicalRecords({}));
    else if (patientId !== undefined) store.dispatch(fetchMedicalRecords({ patientId }));
    if (seesRequests) loadRequests();
  };

  /** Sends a correction call; the dialog closes only once the API accepted it, a refusal keeps the input (R-062). */
  const send = async (url: string, body: object | undefined, done: string) => {
    try {
      await api.post(url, body);
      message.success(done);
      setCorrection(undefined);
      reload();
    } catch (failure) {
      message.error(apiErrorMessage(failure));
    }
  };

  const withdraw = (request: CorrectionRequest) =>
    send(`/MedicalRecord/correction-requests/${request.id}/withdraw`, undefined, "Correction request withdrawn");

  const openHistory = (record: MedicalRecord) =>
    store
      .dispatch(fetchMedicalRecordHistory(record.id))
      .unwrap()
      .then(setHistory)
      .catch((reason: string) => message.error(reason));

  const columns: TableProps<MedicalRecord>["columns"] = [
    { title: "Created", key: "createdAt", render: (_, row) => formatLocal(row.createdAt) },
    { title: "Doctor", dataIndex: "doctorName", key: "doctorName" },
    {
      title: "Status",
      key: "status",
      render: (_, row) =>
        isDraft(row) ? (
          <Tag>Draft</Tag>
        ) : (
          <Tag color='green'>{`Signed by ${row.signedByDoctorName} ${formatLocal(row.signedAt!)}`}</Tag>
        ),
    },
    { title: "Diagnosis", dataIndex: "diagnosis", key: "diagnosis" },
    { title: "Treatment", dataIndex: "treatment", key: "treatment" },
    { title: "Notes", dataIndex: "notes", key: "notes" },
    // With their units (Q-160); a patient sees them on signed records only, as the API sends no draft (Q-161).
    { title: "Vital signs", key: "vitals", render: (_, row) => formatVitals(row) },
    // Corrections added after signing, under the original (Q-163, R-146).
    { title: "Addenda", key: "addenda", render: (_, row) => <AddendaList addenda={row.addenda} /> },
    {
      title: "Action",
      key: "action",
      render: (_, row) => (
        <Space size='middle'>
          {mayEdit && isDraft(row) && (
            <Tooltip title='Edit'>
              <Button aria-label='Edit' onClick={() => openEdit(row)} icon={<HiOutlinePencilAlt />} />
            </Tooltip>
          )}
          {actions.sign && ownDraft(row) && (
            <Popconfirm title={SIGN_CONFIRM} okText='Sign' onConfirm={() => sign(row)}>
              <Tooltip title='Sign'>
                <Button aria-label='Sign' icon={<HiOutlineBadgeCheck />} />
              </Tooltip>
            </Popconfirm>
          )}
          {actions.deleteDraft && ownDraft(row) && (
            <Popconfirm title={DELETE_DRAFT_CONFIRM} okText='Delete' onConfirm={() => deleteDraft(row)}>
              <Tooltip title='Delete draft'>
                <Button aria-label='Delete draft' danger icon={<HiOutlineTrash />} />
              </Tooltip>
            </Popconfirm>
          )}
          {actions.addAddendum && editor !== undefined && !isDraft(row) && (
            <Tooltip title='Add addendum'>
              <Button
                aria-label='Add addendum'
                onClick={() => setCorrection({ kind: "addendum", record: row })}
                icon={<HiOutlineAnnotation />}
              />
            </Tooltip>
          )}
          {actions.requestCorrection && !isDraft(row) && (
            <Tooltip title='Request correction'>
              <Button
                aria-label='Request correction'
                onClick={() => setCorrection({ kind: "request", record: row })}
                icon={<HiOutlineFlag />}
              />
            </Tooltip>
          )}
          {actions.history && (
            <Tooltip title='History'>
              <Button aria-label='History' onClick={() => openHistory(row)} icon={<HiOutlineClock />} />
            </Tooltip>
          )}
        </Space>
      ),
    },
  ];

  const fullName = (person: { firstName: string; lastName: string }) => `${person.firstName} ${person.lastName}`;

  return (
    <div className='service-container'>
      <div className='service-container--header'>
        <Title level={4}>Medical records</Title>
        {mayCreate && (
          <Button type='primary' icon={<HiOutlinePlus />} onClick={openCreate}>
            Create a record
          </Button>
        )}
      </div>
      {actions.create && me !== undefined && editor === undefined && (
        // Only a doctor may sign, so the sign action tells the two roles apart.
        <Alert type='info' showIcon message={actions.sign ? UNLINKED_DOCTOR : UNLINKED_NURSE} />
      )}
      {!actions.listOwnOnly && (
        <Form name='patientPicker' layout='inline' className='medical-records--picker'>
          <Form.Item label='Patient' name='patientId'>
            <Select
              allowClear
              showSearch
              optionFilterProp='label'
              className='medical-records--patient-select'
              onChange={(value?: number) => setPatientId(value ?? undefined)}
              options={patients.map((patient) => ({ value: patient.id, label: fullName(patient) }))}
            />
          </Form.Item>
        </Form>
      )}
      {choosing ? (
        <p>{CHOOSE_PATIENT}</p>
      ) : status === "failed" ? (
        <Alert type='error' showIcon message='The medical records could not be loaded.' description={error} />
      ) : (
        <Table loading={status === "loading"} columns={columns} dataSource={records} rowKey='id' pagination={false} />
      )}
      {seesRequests && requests !== undefined && (
        <CorrectionRequestList
          requests={requests}
          view={actions.listOwnOnly ? "patient" : "doctor"}
          onWithdraw={actions.withdrawCorrection ? withdraw : undefined}
          onAccept={actions.decideCorrection ? (request) => setCorrection({ kind: "accept", request }) : undefined}
          onRefuse={actions.decideCorrection ? (request) => setCorrection({ kind: "refuse", request }) : undefined}
        />
      )}
      <Modal
        open={correction !== undefined}
        title={correction ? CORRECTION_TITLES[correction.kind] : undefined}
        footer={null}
        destroyOnClose
        onCancel={() => setCorrection(undefined)}
      >
        {correction?.kind === "addendum" && (
          <AddendumForm
            editor={editor!}
            onSubmit={(body: AddendumCreate) =>
              send(`/MedicalRecord/${correction.record.id}/addenda`, body, "Addendum added")
            }
          />
        )}
        {correction?.kind === "request" && (
          <RequestCorrectionForm
            onSubmit={(body) =>
              send(`/MedicalRecord/${correction.record.id}/correction-requests`, body, "Correction request sent")
            }
          />
        )}
        {correction?.kind === "accept" && (
          <>
            <p>{correction.request.text}</p>
            <AddendumForm
              editor='Doctor'
              submit='Accept with this addendum'
              onSubmit={(body: AddendumCreate) =>
                send(
                  `/MedicalRecord/correction-requests/${correction.request.id}/accept`,
                  body,
                  "Correction request accepted",
                )
              }
            />
          </>
        )}
        {correction?.kind === "refuse" && (
          <>
            <p>{correction.request.text}</p>
            <RefuseForm
              onSubmit={(body) =>
                send(
                  `/MedicalRecord/correction-requests/${correction.request.id}/refuse`,
                  body,
                  "Correction request refused",
                )
              }
            />
          </>
        )}
      </Modal>
      <DrawerComponent
        isOpen={drawer !== undefined}
        title={drawer?.mode === "edit" ? "Edit medical record" : "Create a medical record"}
        handleClose={() => setDrawer(undefined)}
        content={
          drawer?.mode === "create" ? (
            <MedicalRecordForm
              mode='create'
              editor={editor!}
              patientId={patientId!}
              appointments={drawer.appointments}
              onSubmit={async (body) => {
                // The drawer closes only once the API saved it; a refusal keeps the input (R-062).
                try {
                  await store.dispatch(addMedicalRecord(body)).unwrap();
                  message.success("Medical record created");
                  setDrawer(undefined);
                } catch (reason) {
                  message.error(reason as string);
                }
              }}
            />
          ) : drawer?.mode === "edit" ? (
            <MedicalRecordForm
              mode='edit'
              editor={editor!}
              record={drawer.record}
              onSubmit={async (body) => {
                try {
                  await store.dispatch(updateMedicalRecord({ id: drawer.record.id, body })).unwrap();
                  message.success("Medical record saved");
                  setDrawer(undefined);
                } catch (reason) {
                  message.error(reason as string);
                }
              }}
            />
          ) : null
        }
      />
      <Modal
        open={history !== undefined}
        title='Record history'
        footer={null}
        destroyOnClose
        onCancel={() => setHistory(undefined)}
      >
        {history && <RecordHistory revisions={history} />}
      </Modal>
    </div>
  );
};

export default MedicalRecordPage;
