import { Patient } from "./../../types/Patient";

import { createAsyncThunk, createSlice } from "@reduxjs/toolkit";
import { RootState } from "../../store/store";
import api from "../../api/AxiosConfig";
import axios from "axios";
import { apiErrorMessage } from "../../api/apiError";

/**
 * The body the API takes (PatientCreationDto in contracts/openapi.json; RISK_REGISTER Q-058, Q-094): only its fields,
 * so the id stays in the URL. The phone is sent as typed E.164 text (Q-016) and the date of birth as "YYYY-MM-DD".
 */
const toBody = ({ firstName, lastName, dateOfBirth, phone, email, serviceId }: Partial<Patient>) => ({
  firstName,
  lastName,
  dateOfBirth,
  phone,
  email,
  serviceId,
});

interface PatientState {
  patients: Patient[];
  status: "idle" | "loading" | "failed";
  error?: string;
  count: number;
  /** Archived patients, Admin only (GET /api/Patient?archived=true): kept apart from the active list (R-085). */
  archived: Patient[];
  archivedStatus: "idle" | "loading" | "failed";
  /** The latest list request of each kind: an answer to an older one is dropped, so a late answer never wins. */
  activeRequestId?: string;
  archivedRequestId?: string;
  /** Why the list could not be loaded, set only by the list request (R-064); saves and deletes leave it. */
  listError?: string;
  /** The same for the archived list. */
  archivedError?: string;
}

const initialState: PatientState = {
  patients: [],
  status: "idle",
  count: 0,
  // Stryker disable next-line ArrayDeclaration: every archived load empties the list before the Archived view shows it
  archived: [],
  archivedStatus: "idle",
};

/** A refused restore: the message to show, and the status that decides whether the list is reloaded (RISK_REGISTER Q-098). */
export type RestoreRefusal = { message: string; status?: number };

export const fetchPatients = createAsyncThunk<{ patient: Patient[] }, void, { rejectValue: string }>(
  "patients/fetchPatients",
  async (_, { rejectWithValue }) => {
    try {
      const response = await api.get("/Patient");
      return { patient: response.data };
    } catch (error) {
      return rejectWithValue(apiErrorMessage(error));
    }
  },
);

/** The archived patients; only an Admin may ask (SECURITY_TESTING §2, RISK_REGISTER Q-095 C). */
export const fetchArchivedPatients = createAsyncThunk<Patient[], void, { rejectValue: string }>(
  "patients/fetchArchivedPatients",
  async (_, { rejectWithValue }) => {
    try {
      return (await api.get("/Patient", { params: { archived: true } })).data as Patient[];
    } catch (error) {
      return rejectWithValue(apiErrorMessage(error));
    }
  },
);

/** Brings an archived patient back (POST /api/Patient/{id}/restore, Admin only; Q-095 A). */
export const restorePatient = createAsyncThunk<Patient, number, { rejectValue: RestoreRefusal }>(
  "patients/restorePatient",
  async (id, { rejectWithValue }) => {
    try {
      return (await api.post(`/Patient/${id}/restore`)).data as Patient;
    } catch (error) {
      return rejectWithValue({
        message: apiErrorMessage(error),
        status: axios.isAxiosError(error) ? error.response?.status : undefined,
      });
    }
  },
);

/** One patient as stored now: the edit form starts from it, not from the list (RISK_REGISTER Q-082). */
export const fetchPatient = createAsyncThunk<Patient, number, { rejectValue: string }>(
  "patients/fetchPatient",
  async (id, { rejectWithValue }) => {
    try {
      return (await api.get("/Patient/" + id)).data as Patient;
    } catch (error) {
      return rejectWithValue(apiErrorMessage(error));
    }
  },
);

export const addPatient = createAsyncThunk<Patient, Partial<Patient>, { state: RootState; rejectValue: string }>(
  "patients/addPatient",
  async (newPatient, { rejectWithValue }) => {
    try {
      return (await api.post("/Patient", toBody(newPatient))).data;
    } catch (error) {
      return rejectWithValue(apiErrorMessage(error));
    }
  },
);

/** Archives the patient: the API keeps them, with their appointments and records (RISK_REGISTER Q-094). */
export const deletePatient = createAsyncThunk<string, string, { state: RootState; rejectValue: string }>(
  "patients/deletePatient",
  async (PatientId, { rejectWithValue }) => {
    try {
      await api.delete(`/Patient/${PatientId}`);
      return PatientId;
    } catch (error) {
      return rejectWithValue(apiErrorMessage(error));
    }
  },
);

export const updatePatient = createAsyncThunk<Patient, Patient, { state: RootState; rejectValue: string }>(
  "patients/updatePatient",
  async (updatedPatient, { rejectWithValue }) => {
    try {
      // The API returns the updated patient (PatientDto).
      return (await api.put("/Patient/" + updatedPatient.id, toBody(updatedPatient))).data as Patient;
    } catch (error) {
      return rejectWithValue(apiErrorMessage(error));
    }
  },
);

const patientSlice = createSlice({
  name: "patient",
  initialState,
  reducers: {},
  extraReducers: (builder) => {
    builder
      .addCase(fetchPatients.pending, (state, action) => {
        state.status = "loading";
        state.activeRequestId = action.meta.requestId;
        state.listError = undefined;
      })
      .addCase(fetchPatients.fulfilled, (state, action) => {
        if (action.meta.requestId !== state.activeRequestId) return;
        state.patients = action.payload.patient;
        state.status = "idle";
      })
      .addCase(fetchPatients.rejected, (state, action) => {
        // A late failure of an older request never covers the newer list (R-064).
        if (action.meta.requestId !== state.activeRequestId) return;
        state.status = "failed";
        state.error = action.payload ?? action.error.message;
        state.listError = action.payload ?? action.error.message;
      })
      .addCase(fetchArchivedPatients.pending, (state, action) => {
        // The rows of an earlier load go, so a refused load never shows a stale list as current (R-085, R-064).
        state.archived = [];
        state.archivedStatus = "loading";
        state.archivedRequestId = action.meta.requestId;
        state.archivedError = undefined;
      })
      .addCase(fetchArchivedPatients.fulfilled, (state, action) => {
        if (action.meta.requestId !== state.archivedRequestId) return;
        state.archived = action.payload;
        state.archivedStatus = "idle";
      })
      .addCase(fetchArchivedPatients.rejected, (state, action) => {
        if (action.meta.requestId !== state.archivedRequestId) return;
        // The page shows the reason (Patient.tsx); the table stops loading.
        state.archivedStatus = "failed";
        state.archivedError = action.payload ?? action.error.message;
      })
      .addCase(restorePatient.fulfilled, (state, action) => {
        state.archived = state.archived.filter((patient) => patient.id !== action.payload.id);
      })
      .addCase(addPatient.pending, (state) => {
        state.status = "loading";
      })
      .addCase(addPatient.fulfilled, (state, action) => {
        state.status = "idle";
        // check if the patient is already in the list
        const index = state.patients.findIndex((Patient) => Patient.id === action.payload.id);
        if (index == -1) {
          state.patients.unshift(action.payload);
          state.count++;
        }
      })
      .addCase(addPatient.rejected, (state, action) => {
        state.status = "failed";
        state.error = action.payload ?? action.error.message;
      })
      .addCase(deletePatient.pending, (state) => {
        state.status = "loading";
      })
      .addCase(deletePatient.fulfilled, (state, action) => {
        state.status = "idle";
        const index = state.patients.findIndex((Patient) => Patient.id === parseInt(action.payload));
        if (index !== -1) {
          state.patients.splice(index, 1);
          state.count--;
        }
      })
      .addCase(deletePatient.rejected, (state, action) => {
        state.status = "failed";
        state.error = action.payload ?? action.error.message;
      })
      .addCase(updatePatient.pending, (state) => {
        state.status = "loading";
      })
      .addCase(updatePatient.fulfilled, (state, action) => {
        state.status = "idle";
        const index = state.patients.findIndex((Patient) => Patient.id === action.payload.id);
        if (index !== -1) {
          // check if the Patient is different from the one in the list
          if (JSON.stringify(state.patients[index]) !== JSON.stringify(action.payload.id)) {
            state.patients[index] = action.payload;
          }
        }
      })
      .addCase(updatePatient.rejected, (state, action) => {
        state.status = "failed";
        state.error = action.payload ?? action.error.message;
      });
  },
});

export const getPatientState = (state: RootState) => state.patient;

export const selectStatus = (state: RootState) => state.patient.status;

export const selectPatients = (state: RootState) => state.patient.patients;

export const selectArchivedPatients = (state: RootState) => state.patient.archived;

export const selectArchivedStatus = (state: RootState) => state.patient.archivedStatus;

export const selectError = (state: RootState) => state.patient.error;

export default patientSlice.reducer;

export const selectPatientsListError = (state: RootState) => state.patient.listError;

export const selectArchivedError = (state: RootState) => state.patient.archivedError;
