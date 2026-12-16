import { screen } from "@testing-library/react";
import { http, HttpResponse } from "msw";
import { API, server } from "./server";
import { meDto, patient, type Dto } from "./appointmentTestKit";

// DTO shapes from contracts/openapi.json; synthetic values (BUSINESS_FLOWS §4).
export type RecordDto = {
  id: number;
  patientId: number;
  patientName: string;
  doctorId: number;
  doctorName: string;
  appointmentId: number | null;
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
  ...over,
});

/** The vital signs of a record or a body, all null: nothing measured. */
export const NO_VITALS = {
  systolicMmHg: null,
  diastolicMmHg: null,
  pulseBpm: null,
  temperatureC: null,
  spO2Percent: null,
  weightKg: null,
};

type Links = { patientId?: number | null; doctorId?: number | null; nurseId?: number | null };

/** /User/me with the caller's patient, doctor and nurse links. */
export const me = ({ patientId = null, doctorId = null, nurseId = null }: Links) => ({
  ...meDto(patientId),
  doctorId,
  nurseId,
});

/**
 * What the page loads. `me` is answered only when a test passes it, and `appointments` only when given: a request the
 * test did not expect fails it (setup.ts, onUnhandledRequest). `byId` answers GET /api/MedicalRecord/{id}.
 */
export function answerRecords({
  list,
  me: links,
  byId,
  appointments,
}: {
  list: RecordDto[] | (() => Response);
  me?: Links;
  byId?: (id: number) => Response;
  appointments?: Dto[];
}) {
  server.use(
    http.get(`${API}/Patient`, () => HttpResponse.json([patient])),
    http.get(`${API}/MedicalRecord`, () => (typeof list === "function" ? list() : HttpResponse.json(list))),
    ...(links === undefined ? [] : [http.get(`${API}/User/me`, () => HttpResponse.json(me(links)))]),
    ...(byId === undefined ? [] : [http.get(`${API}/MedicalRecord/:id`, ({ params }) => byId(Number(params.id)))]),
    ...(appointments === undefined ? [] : [http.get(`${API}/Appointment`, () => HttpResponse.json(appointments))]),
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
