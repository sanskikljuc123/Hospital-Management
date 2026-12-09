import { createAsyncThunk, createSlice } from "@reduxjs/toolkit";
import { RootState } from "../../store/store";
import api from "../../api/AxiosConfig";
import { apiErrorMessage } from "../../api/apiError";
import type {
  MedicalRecord,
  MedicalRecordCreate,
  MedicalRecordRevision,
  MedicalRecordSign,
  MedicalRecordUpdate,
} from "../../types/MedicalRecord";

interface MedicalRecordState {
  records: MedicalRecord[];
  status: "idle" | "loading" | "failed";
  error?: string;
  /** The latest list request: an answer to an older one (another patient) is dropped, so it never wins. */
  requestId?: string;
}

// Stryker disable next-line ObjectLiteral: every page view replaces the records before it shows them, and an empty
// state reads as "idle" and no records; the first state is not observable on its own.
const initialState: MedicalRecordState = { records: [], status: "idle" };

const reject = <T>(rejectWithValue: (value: string) => T, error: unknown) => rejectWithValue(apiErrorMessage(error));

/**
 * The records of one patient for staff, or the caller's own for a patient (no patientId: the API filters them,
 * MedicalRecordController.cs). Staff always pass a patient: the page never asks for every record (RISK_REGISTER Q-107).
 */
export const fetchMedicalRecords = createAsyncThunk<MedicalRecord[], { patientId?: number }, { rejectValue: string }>(
  "medicalRecords/fetchMedicalRecords",
  async (filter, { rejectWithValue }) => {
    try {
      return (await api.get("/MedicalRecord", { params: filter })).data as MedicalRecord[];
    } catch (error) {
      return reject(rejectWithValue, error);
    }
  },
);

/** One record as stored now, loaded before an edit (RISK_REGISTER Q-109, R-056). */
export const fetchMedicalRecord = createAsyncThunk<MedicalRecord, number, { rejectValue: string }>(
  "medicalRecords/fetchMedicalRecord",
  async (id, { rejectWithValue }) => {
    try {
      return (await api.get(`/MedicalRecord/${id}`)).data as MedicalRecord;
    } catch (error) {
      return reject(rejectWithValue, error);
    }
  },
);

export const fetchMedicalRecordHistory = createAsyncThunk<MedicalRecordRevision[], number, { rejectValue: string }>(
  "medicalRecords/fetchMedicalRecordHistory",
  async (id, { rejectWithValue }) => {
    try {
      return (await api.get(`/MedicalRecord/${id}/history`)).data as MedicalRecordRevision[];
    } catch (error) {
      return reject(rejectWithValue, error);
    }
  },
);

export const addMedicalRecord = createAsyncThunk<MedicalRecord, MedicalRecordCreate, { rejectValue: string }>(
  "medicalRecords/addMedicalRecord",
  async (body, { rejectWithValue }) => {
    try {
      return (await api.post("/MedicalRecord", body)).data as MedicalRecord;
    } catch (error) {
      return reject(rejectWithValue, error);
    }
  },
);

export const updateMedicalRecord = createAsyncThunk<
  MedicalRecord,
  { id: number; body: MedicalRecordUpdate },
  { rejectValue: string }
>("medicalRecords/updateMedicalRecord", async ({ id, body }, { rejectWithValue }) => {
  try {
    return (await api.put(`/MedicalRecord/${id}`, body)).data as MedicalRecord;
  } catch (error) {
    return reject(rejectWithValue, error);
  }
});

/** The doctor of the record's visit signs the revision they saw (Q-136); from then on it never changes (R-100). */
export const signMedicalRecord = createAsyncThunk<
  MedicalRecord,
  { id: number; body: MedicalRecordSign },
  { rejectValue: string }
>("medicalRecords/signMedicalRecord", async ({ id, body }, { rejectWithValue }) => {
  try {
    return (await api.post(`/MedicalRecord/${id}/sign`, body)).data as MedicalRecord;
  } catch (error) {
    return reject(rejectWithValue, error);
  }
});

/** The author deletes a draft written by mistake; the API hides it and keeps its history (Q-135). */
export const deleteMedicalRecord = createAsyncThunk<number, number, { rejectValue: string }>(
  "medicalRecords/deleteMedicalRecord",
  async (id, { rejectWithValue }) => {
    try {
      await api.delete(`/MedicalRecord/${id}`);
      return id;
    } catch (error) {
      return reject(rejectWithValue, error);
    }
  },
);

const medicalRecordSlice = createSlice({
  name: "medicalRecord",
  initialState,
  reducers: {},
  extraReducers: (builder) => {
    builder
      .addCase(fetchMedicalRecords.pending, (state, action) => {
        state.status = "loading";
        // Another patient's rows never stay on screen under the patient chosen now (R-065).
        state.records = [];
        state.requestId = action.meta.requestId;
      })
      .addCase(fetchMedicalRecords.fulfilled, (state, action) => {
        if (action.meta.requestId !== state.requestId) return;
        state.status = "idle";
        state.error = undefined;
        state.records = action.payload;
      })
      .addCase(fetchMedicalRecords.rejected, (state, action) => {
        if (action.meta.requestId !== state.requestId) return;
        // A list that failed says so and does not look empty (R-064).
        state.status = "failed";
        state.error = action.payload;
      })
      .addCase(addMedicalRecord.fulfilled, (state, action) => {
        state.records = [...state.records, action.payload];
      })
      .addCase(updateMedicalRecord.fulfilled, (state, action) => {
        // The row takes what the API answered, never what the form sent.
        state.records = state.records.map((record) => (record.id === action.payload.id ? action.payload : record));
      })
      .addCase(signMedicalRecord.fulfilled, (state, action) => {
        state.records = state.records.map((record) => (record.id === action.payload.id ? action.payload : record));
      })
      .addCase(deleteMedicalRecord.fulfilled, (state, action) => {
        state.records = state.records.filter((record) => record.id !== action.payload);
      });
  },
});

export const selectMedicalRecords = (state: RootState) => state.medicalRecord.records;
export const selectMedicalRecordStatus = (state: RootState) => state.medicalRecord.status;
export const selectMedicalRecordError = (state: RootState) => state.medicalRecord.error;

export default medicalRecordSlice.reducer;
