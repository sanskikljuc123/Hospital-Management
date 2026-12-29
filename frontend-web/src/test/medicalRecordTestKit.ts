import { screen } from "@testing-library/react";
import { http, HttpResponse } from "msw";
import { API, server } from "./server";
import { meDto, patient, type Dto } from "./appointmentTestKit";
import type { StayDto } from "./admissionTestKit";

// DTO shapes from contracts/openapi.json; synthetic values (BUSINESS_FLOWS §4).
export type RecordDto = {
  id: number;
  patientId: number;
  patientName: string;
  doctorId: number;
  doctorName: string;
  appointmentId: number | null;
  admissionId: number | null;
  diagnosis: string | null;
  treatment: string | null;
  notes: string | null;
  systolicMmHg: number | null;
  diastolicMmHg: number | null;
  pulseBpm: number | null;
  temperatureC: number | null;
  spO2Percent: number | null;
  weightKg: number | null;
  status: "Draft" | "Signed";
  signedByDoctorId: number | null;
  signedByDoctorName: string | null;
  signedAt: string | null;
  createdAt: string;
  updatedAt: string | null;
  lastEditedByDoctorId: number | null;
  lastEditedByDoctorName: string | null;
  lastEditedByNurseId: number | null;
  lastEditedByName: string | null;
  lastEditedByRole: "Doctor" | "Nurse" | null;
  revision: number;
  addenda: AddendumDto[];
};

/** A record the doctor of its visit (doctor 7) signed (RISK_REGISTER Q-131). */
export const signed = (id: number, over: Partial<RecordDto> = {}): RecordDto =>
  record(id, {
    status: "Signed",
    signedByDoctorId: 7,
    signedByDoctorName: "Test Doctor",
    signedAt: "2027-02-20T10:00:00Z",
    ...over,
  });

export const record = (id: number, over: Partial<RecordDto> = {}): RecordDto => ({
  id,
  patientId: 31,
  patientName: "Test Patient 31",
  doctorId: 7,
  doctorName: "Test Doctor",
  appointmentId: 500 + id,
  admissionId: null,
  diagnosis: `Synthetic diagnosis ${id}`,
  treatment: "Synthetic treatment",
  notes: "Synthetic notes",
  systolicMmHg: null,
  diastolicMmHg: null,
  pulseBpm: null,
  temperatureC: null,
  spO2Percent: null,
  weightKg: null,
  status: "Draft",
  signedByDoctorId: null,
  signedByDoctorName: null,
  signedAt: null,
  createdAt: "2027-02-20T09:00:00Z",
  updatedAt: null,
  lastEditedByDoctorId: null,
  lastEditedByDoctorName: null,
  lastEditedByNurseId: null,
  lastEditedByName: null,
  lastEditedByRole: null,
  revision: 1,
  addenda: [],
  ...over,
});

/** A correction request as the API returns it (CorrectionRequestDto); open, on record 1 of patient 31. */
export type CorrectionDto = {
  id: number;
  medicalRecordId: number;
  patientId: number;
  patientName: string;
  text: string;
  status: "Open" | "Accepted" | "Refused" | "Withdrawn";
  createdAt: string;
  responsibleDoctorName: string | null;
  decidedByDoctorId: number | null;
  decidedByDoctorName: string | null;
  decidedAt: string | null;
  refusalReason: string | null;
  addendumId: number | null;
  addendumField: string | null;
  addendumText: string | null;
};

export type AddendumDto = {
  id: number;
  field: string;
  text: string;
  authorDoctorId: number | null;
  authorNurseId: number | null;
  authorName: string | null;
  authorRole: "Doctor" | "Nurse";
  createdAt: string;
  correctionRequestId: number | null;
};

export const addendum = (id: number, over: Partial<AddendumDto> = {}): AddendumDto => ({
  id,
  field: "Diagnosis",
  text: `Synthetic addendum ${id}`,
  authorDoctorId: 8,
  authorNurseId: null,
  authorName: "Test Colleague",
  authorRole: "Doctor",
  createdAt: "2027-02-21T09:00:00Z",
  correctionRequestId: null,
  ...over,
});

export const correction = (id: number, over: Partial<CorrectionDto> = {}): CorrectionDto => ({
  id,
  medicalRecordId: 1,
  patientId: 31,
  patientName: "Test Patient 31",
  text: `Synthetic request ${id}`,
  status: "Open",
  createdAt: "2027-02-22T09:00:00Z",
  responsibleDoctorName: "Test Doctor",
  decidedByDoctorId: null,
  decidedByDoctorName: null,
  decidedAt: null,
  refusalReason: null,
  addendumId: null,
  addendumField: null,
  addendumText: null,
  ...over,
});

/** The caller's access to one patient, as GET /api/EmergencyAccess/patient/{id} returns it (EmergencyAccessStatusDto). */
export type EmergencyStatusDto = {
  access: "CareTeam" | "Emergency" | "None";
  grantId: number | null;
  endsAt: string | null;
};

/** The vital signs of a record or a body, all null: nothing measured. */
export const NO_VITALS = {
  systolicMmHg: null,
  diastolicMmHg: null,
  pulseBpm: null,
  temperatureC: null,
  spO2Percent: null,
  weightKg: null,
};

export type Links = {
  patientId?: number | null;
  doctorId?: number | null;
  nurseId?: number | null;
  departmentIds?: number[];
};

/** /User/me with the caller's patient, doctor and nurse links and own departments. */
export const me = ({ patientId = null, doctorId = null, nurseId = null, departmentIds = [] }: Links) => ({
  ...meDto(patientId),
  doctorId,
  nurseId,
  departmentIds,
});

/**
 * What the page loads. `me` is answered only when a test passes it: a request the test did not expect fails it
 * (setup.ts, onUnhandledRequest). The visits and stays, which the page reads with every list to name the records'
 * sources (F-22.22), are none by default; tests of who asks for what check the whole request list. `byId` answers GET /api/MedicalRecord/{id}.
 */
export function answerRecords({
  list,
  me: links,
  byId,
  appointments = [],
  stays = [],
  corrections = [],
  emergency = { access: "CareTeam", grantId: null, endsAt: null },
}: {
  list: RecordDto[] | (() => Response);
  me?: Links;
  byId?: (id: number) => Response;
  appointments?: Dto[] | (() => Response);
  stays?: StayDto[] | (() => Response);
  /** GET /api/MedicalRecord/correction-requests, which a linked doctor or patient loads (Q-167); none by default. */
  corrections?: CorrectionDto[];
  /** GET /api/EmergencyAccess/patient/{id}, which a doctor or nurse asks first (Q-170); in the care team by default. */
  emergency?: EmergencyStatusDto | (() => Response);
}) {
  server.use(
    http.get(`${API}/EmergencyAccess/patient/:id`, () =>
      typeof emergency === "function" ? emergency() : HttpResponse.json(emergency),
    ),
    http.get(`${API}/MedicalRecord/correction-requests`, () => HttpResponse.json(corrections)),
    http.get(`${API}/Patient`, () => HttpResponse.json([patient])),
    http.get(`${API}/MedicalRecord`, () => (typeof list === "function" ? list() : HttpResponse.json(list))),
    ...(links === undefined ? [] : [http.get(`${API}/User/me`, () => HttpResponse.json(me(links)))]),
    ...(byId === undefined ? [] : [http.get(`${API}/MedicalRecord/:id`, ({ params }) => byId(Number(params.id)))]),
    http.get(`${API}/Appointment`, () =>
      typeof appointments === "function" ? appointments() : HttpResponse.json(appointments),
    ),
    http.get(`${API}/Admission`, () => (typeof stays === "function" ? stays() : HttpResponse.json(stays))),
  );
}

/** The query of every medical record list request, as an object. */
export const recordListQueries = (requests: string[]) =>
  requests
    .filter((request) => request.startsWith("GET /api/MedicalRecord?") || request === "GET /api/MedicalRecord")
    .map((request) => Object.fromEntries(new URLSearchParams(request.split("?")[1] ?? "")));

/** The row of a record, found by its diagnosis. */
export const findRecordRow = (id: number) =>
  screen.findByRole("row", { name: new RegExp(`Synthetic diagnosis ${id}\\b`) });

/** The action buttons of a row, by name. */
export const actionNames = (row: HTMLElement) =>
  Array.from(row.querySelectorAll("button[aria-label]")).map((button) => button.getAttribute("aria-label"));
