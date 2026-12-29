import { useEffect, useRef, useState } from "react";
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
import type { Admission, Me } from "../../types/Admission";
import type { Appointment } from "../../types/Appointment";
import type { EmergencyAccessCreate, EmergencyAccessGrant, EmergencyAccessStatus } from "../../types/EmergencyAccess";
import type {
  AddendumCreate,
  CorrectionRequest,
  MedicalRecord,
  MedicalRecordRevision,
} from "../../types/MedicalRecord";
import { UNLINKED_PATIENT } from "../Appointment/Appointment";
import { formatLocal } from "../Appointment/localTime";
import { hasOpenDraft, offeredStays } from "../Admission/admissionRules";
import MedicalRecordForm from "./MedicalRecordForm";
import type { Editor, StayChoice } from "./MedicalRecordForm";
import RecordHistory from "./RecordHistory";
import { AddendaList, AddendumForm, CorrectionRequestList, RefuseForm, RequestCorrectionForm } from "./Corrections";
import { formatVitals, recordableAppointments, sourceLabel } from "./medicalRecordRules";
import type { Sources } from "./medicalRecordRules";
import { EmergencyAccessForm } from "./EmergencyAccessForm";
import "./MedicalRecord.scss";

/** What a doctor whose account has no doctor profile sees; they can still read (RISK_REGISTER Q-108). */
export const UNLINKED_DOCTOR = "Your account is not linked to a doctor profile. Ask an administrator to link it.";
/** The same for a nurse: she reads, but writes only once her account is linked (Q-158). */
export const UNLINKED_NURSE = "Your account is not linked to a nurse profile. Ask an administrator to link it.";
export const CHOOSE_PATIENT = "Choose a patient to see their medical records.";
export const SIGN_CONFIRM = "Sign this record? A signed record can no longer be changed.";
export const DELETE_DRAFT_CONFIRM = "Delete this draft?";
/** The longest delay setTimeout keeps (a signed 32-bit number of milliseconds). */
const MAX_TIMER_DELAY = 2 ** 31 - 1;

/** A doctor or nurse outside the chosen patient's care team, with no emergency access to them (Q-170). */
export const OUTSIDE_TEAM = "You are not in this patient's care team";
export const emergencyBanner = (endsAt: string) => `Emergency access until ${formatLocal(endsAt)}, read only`;
const NO_ACCESS: EmergencyAccessStatus = { access: "None", grantId: null, endsAt: null };
// If the status cannot be read, the page asks for the list as before; the API decides what it holds (R-107).
// Stryker disable next-line ObjectLiteral: equivalent; an empty status, like CareTeam, is neither Emergency nor None, so the page reads the list.
const STATUS_UNKNOWN: EmergencyAccessStatus = { access: "CareTeam", grantId: null, endsAt: null };

/** The caller's links from /User/me, needed by a patient (own records) and by a doctor or nurse (create and edit). */
type Links = Pick<Me, "patientId" | "doctorId" | "nurseId">;
// Stryker disable next-line ArrayDeclaration: equivalent; an entry without an id is never the source of a record.
const NO_SOURCES: Sources = { appointments: [], stays: [] };
type Drawer =
  | { mode: "create"; appointments: Appointment[]; stays: StayChoice[] }
  | { mode: "edit"; record: MedicalRecord }
  | undefined;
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
  const [me, setMe] = useState<Links>();
  // Staff choose a patient first; the page never asks for every patient's records (Q-107, R-095). The choice lives
  // in this component only, never in the URL or storage (R-090).
  const [patientId, setPatientId] = useState<number>();
  const [drawer, setDrawer] = useState<Drawer>();
  const [history, setHistory] = useState<MedicalRecordRevision[]>();
  const [correction, setCorrection] = useState<Correction>();
  // Each opening gets a new addendum form: one reopened while the dialog still closes would keep the saved form and its
  // lock (R-122).
  const [dialogOpened, setDialogOpened] = useState(0);
  const openCorrection = (next: Correction) => {
    // Stryker disable next-line ArithmeticOperator: equivalent; any other number is a new key.
    setDialogOpened((count) => count + 1);
    setCorrection(next);
  };
  // Undefined until loaded: a patient's own requests, or a doctor's open requests of the team (Q-167).
  const [requests, setRequests] = useState<CorrectionRequest[]>();
  // The caller's own access to the chosen patient (Q-170); undefined until the API answered for this patient.
  const [access, setAccess] = useState<EmergencyAccessStatus>();
  const [granting, setGranting] = useState(false);
  const asksAccess = actions.emergency;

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

  // A doctor or nurse first asks how they reach the chosen patient's records: in the team, under their own emergency
  // access, or not at all (Q-170). An answer for an earlier choice is dropped.
  useEffect(() => {
    setAccess(undefined);
    if (!asksAccess || patientId === undefined) return;
    let current = true;
    api
      .get<EmergencyAccessStatus>(`/EmergencyAccess/patient/${patientId}`)
      .then(({ data }) => current && setAccess(data))
      .catch((failure: unknown) => {
        if (!current) return;
        setAccess(STATUS_UNKNOWN);
        message.error(apiErrorMessage(failure));
      });
    return () => {
      current = false;
    };
    // eslint-disable-next-line react-hooks/exhaustive-deps -- the status follows the chosen patient only
  }, [patientId]);
  const emergency = access?.access === "Emergency" ? access : undefined;
  const outsideTeam = asksAccess && access?.access === "None";
  const readsPatient = !asksAccess || (access !== undefined && access.access !== "None");

  // When the access ends, the records leave the screen at that instant (Q-170). A browser runs a delay above 2^31 - 1 ms
  // at once, so a longer wait is taken in steps of at most that.
  useEffect(() => {
    if (emergency?.endsAt == null) return;
    const endsAt = Date.parse(emergency.endsAt);
    let timer: ReturnType<typeof setTimeout>;
    const wait = () => {
      const left = endsAt - Date.now();
      if (left <= 0) setAccess(NO_ACCESS);
      else timer = setTimeout(wait, Math.min(left, MAX_TIMER_DELAY));
    };
    wait();
    return () => clearTimeout(timer);
  }, [emergency?.endsAt]);

  // When the records leave the screen, an open history of one leaves with them (Q-170).
  useEffect(() => {
    // Stryker disable next-line ConditionalExpression: equivalent; a history opens only from a listed record, so none is open when the records appear.
    if (!readsPatient) setHistory(undefined);
  }, [readsPatient]);

  // A patient's own list needs no patientId: the API filters it (F-10.1). Staff always send the chosen patient.
  const ownLinked = actions.listOwnOnly && me?.patientId != null;
  useEffect(() => {
    if (ownLinked) store.dispatch(fetchMedicalRecords({}));
    else if (!actions.listOwnOnly && patientId !== undefined && readsPatient)
      store.dispatch(fetchMedicalRecords({ patientId }));
    // eslint-disable-next-line react-hooks/exhaustive-deps -- the request follows these three values only
  }, [patientId, ownLinked, readsPatient]);

  // The visits and stays that date each record's source, for the same patient as the list. If one cannot be read, its
  // records say only "Visit" or "Stay" (F-22.22). Answers add up: an id names one visit or stay, whoever it belongs to.
  const [sources, setSources] = useState<Sources>(NO_SOURCES);
  const chosenPatient = useRef(patientId);
  chosenPatient.current = patientId;
  const listsRecords = ownLinked || (patientId !== undefined && readsPatient);
  useEffect(() => {
    if (!listsRecords) return;
    api
      .get<Appointment[]>("/Appointment", { params: { patientId } })
      .then(({ data }) => setSources((loaded) => ({ ...loaded, appointments: [...data, ...loaded.appointments] })))
      .catch(() => undefined);
    api
      .get<Admission[]>("/Admission", { params: { patientId } })
      .then(({ data }) => setSources((loaded) => ({ ...loaded, stays: [...data, ...loaded.stays] })))
      .catch(() => undefined);
  }, [patientId, listsRecords]);

  // A linked patient sees their requests, a linked doctor the open requests of the team; a nurse sees none (Q-167).
  const seesRequests = actions.listCorrections && (me?.patientId != null || me?.doctorId != null);
  const loadRequests = () =>
    api
      .get<CorrectionRequest[]>("/MedicalRecord/correction-requests")
      .then(({ data }) => setRequests(data))
      .catch((failure: unknown) => message.error(apiErrorMessage(failure)));
  useEffect(() => {
    if (seesRequests) loadRequests();
  }, [seesRequests]);

  // Under emergency access a doctor also reads that patient's open requests, read only; a nurse none (Q-170,
  // 2026-12-23). They are kept with the patient they belong to, so they show only with that patient's access, and an
  // answer for an earlier choice is dropped.
  const [emergencyRequests, setEmergencyRequests] = useState<{ patientId: number; list: CorrectionRequest[] }>();
  // An access is held only through a linked profile (Q-170), so the role alone decides here.
  const readsEmergencyRequests = emergency !== undefined && actions.listCorrections;
  useEffect(() => {
    // Stryker disable next-line ConditionalExpression: equivalent; an emergency access is always to the chosen patient, so patientId is set.
    if (!readsEmergencyRequests || patientId === undefined) return;
    let current = true;
    api
      .get<CorrectionRequest[]>(`/MedicalRecord/correction-requests?patientId=${patientId}`)
      .then(({ data }) => current && setEmergencyRequests({ patientId, list: data }))
      .catch((failure: unknown) => message.error(apiErrorMessage(failure)));
    return () => {
      current = false;
    };
  }, [patientId, readsEmergencyRequests]);

  if (actions.listOwnOnly && me !== undefined && me.patientId === null) return <p>{UNLINKED_PATIENT}</p>;

  // Create and edit need the account linked to a doctor or nurse profile ("Linked", SECURITY_TESTING §2, Q-108,
  // Q-158). A nurse writes only the vital signs and notes (Q-159).
  const doctorId = me?.doctorId ?? null;
  const nurseId = me?.nurseId ?? null;
  const editor: Editor | undefined = doctorId !== null ? "Doctor" : nurseId !== null ? "Nurse" : undefined;
  // Emergency access reads only: no write is offered (R-151); the API refuses one anyway.
  const readOnly = emergency !== undefined;
  const mayEdit = actions.edit && editor !== undefined && !readOnly;
  // Only a draft changes (R-100). Its doctor (the author, always the doctor of its visit) signs or deletes it.
  const isDraft = (row: MedicalRecord) => row.status === "Draft";
  const ownDraft = (row: MedicalRecord) => !readOnly && isDraft(row) && row.doctorId === doctorId;
  const mayCreate = mayEdit && patientId !== undefined;
  const choosing = !actions.listOwnOnly && patientId === undefined;

  const openCreate = () =>
    // Only this doctor's started appointments with this patient that were not cancelled or missed (Q-111, Q-114 1). A
    // nurse gets the patient's visits with every doctor; the API refuses one outside her department, with the reason
    // (Q-158). The stays are those in the caller's departments now, which are asked again (Q-204).
    Promise.all([
      // A nurse's doctorId is null, and axios leaves a null parameter out.
      api.get<Appointment[]>("/Appointment", { params: { patientId, doctorId } }),
      api.get<Admission[]>("/Admission", { params: { patientId } }),
      api.get<Me>("/User/me"),
    ])
      .then(([visits, stays, caller]) => {
        // Another patient was chosen meanwhile: this answer is not theirs (R-167).
        if (chosenPatient.current !== patientId) return;
        // Also dates a new record's source that began after the list was loaded.
        setSources((loaded) => ({
          appointments: [...visits.data, ...loaded.appointments],
          stays: [...stays.data, ...loaded.stays],
        }));
        setDrawer({
          mode: "create",
          appointments: recordableAppointments(visits.data, Date.now()),
          stays: offeredStays(stays.data, caller.data.departmentIds).map((stay) => ({
            stay,
            drafted: hasOpenDraft(stay, records, doctorId),
          })),
        });
      })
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

  /**
   * Sends a correction call; the dialog closes only once the API accepted it, a refusal keeps the input (R-062).
   * Resolves to whether it was accepted.
   */
  const send = async (url: string, body: object | undefined, done: string) => {
    try {
      await api.post(url, body);
      message.success(done);
      setCorrection(undefined);
      reload();
      return true;
    } catch (failure) {
      message.error(apiErrorMessage(failure));
      return false;
    }
  };

  /** Opens emergency access; the dialog closes only once the API opened it, a refusal keeps the input (R-062). */
  const openAccess = async (body: EmergencyAccessCreate) => {
    try {
      const { data } = await api.post<EmergencyAccessGrant>("/EmergencyAccess", body);
      setGranting(false);
      setAccess({ access: "Emergency", grantId: data.id, endsAt: data.endsAt });
      message.success("Emergency access opened");
    } catch (failure) {
      message.error(apiErrorMessage(failure));
    }
  };

  const endAccess = (grantId: number) =>
    api
      .post(`/EmergencyAccess/${grantId}/end`)
      .then(() => {
        setAccess(NO_ACCESS);
        message.success("Emergency access ended");
      })
      .catch((failure: unknown) => message.error(apiErrorMessage(failure)));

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
    { title: "Visit or stay", key: "source", render: (_, row) => sourceLabel(row, sources) },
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
          {actions.addAddendum && editor !== undefined && !readOnly && !isDraft(row) && (
            <Tooltip title='Add addendum'>
              <Button
                aria-label='Add addendum'
                onClick={() => openCorrection({ kind: "addendum", record: row })}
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
      {emergency && (
        <Alert
          type='warning'
          showIcon
          message={emergencyBanner(emergency.endsAt!)}
          action={<Button onClick={() => endAccess(emergency.grantId!)}>End emergency access</Button>}
        />
      )}
      {choosing ? (
        <p>{CHOOSE_PATIENT}</p>
      ) : outsideTeam ? (
        <div>
          <p>{OUTSIDE_TEAM}</p>
          <Button danger onClick={() => setGranting(true)}>
            Emergency access
          </Button>
        </div>
      ) : status === "failed" ? (
        <Alert type='error' showIcon message='The medical records could not be loaded.' description={error} />
      ) : (
        <Table
          loading={status === "loading" || !readsPatient}
          columns={columns}
          dataSource={readsPatient ? records : []}
          rowKey='id'
          pagination={false}
        />
      )}
      {readsEmergencyRequests && emergencyRequests && emergencyRequests.patientId === patientId && (
        <CorrectionRequestList requests={emergencyRequests.list} view='emergency' />
      )}
      {seesRequests && requests !== undefined && (
        <CorrectionRequestList
          requests={requests}
          view={actions.listOwnOnly ? "patient" : "doctor"}
          onWithdraw={actions.withdrawCorrection ? withdraw : undefined}
          onAccept={actions.decideCorrection ? (request) => openCorrection({ kind: "accept", request }) : undefined}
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
            key={dialogOpened}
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
              key={dialogOpened}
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
              stays={drawer.stays}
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
        // Stryker disable next-line ConditionalExpression: equivalent; the offer that opens the dialog is shown only with a chosen patient, and the dialog covers the patient choice.
        open={granting && patientId !== undefined}
        title='Emergency access'
        footer={null}
        destroyOnClose
        onCancel={() => setGranting(false)}
      >
        {
          // Stryker disable next-line ConditionalExpression: equivalent; the dialog opens only with a chosen patient.
          patientId !== undefined && <EmergencyAccessForm patientId={patientId} onSubmit={openAccess} />
        }
      </Modal>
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
