import { createAsyncThunk, createSlice } from "@reduxjs/toolkit";
import { RootState } from "../../store/store";
import api from "../../api/AxiosConfig";
import { apiErrorMessage } from "../../api/apiError";
import type { Admission } from "../../types/Admission";

interface AdmissionState {
  admissions: Admission[];
  status: "idle" | "loading" | "failed";
  error?: string;
  /** The latest list request: an answer to an older one is dropped, so a late answer never wins (R-064, R-166). */
  requestId?: string;
}

const initialState: AdmissionState = { admissions: [], status: "idle" };

/**
 * Every stay the caller may see, the latest admission first: staff all of them, a patient their own without cancelled
 * ones (AdmissionController.cs). The filters work on this list, because the API has none for status or department.
 */
export const fetchAdmissions = createAsyncThunk<Admission[], void, { rejectValue: string }>(
  "admissions/fetchAdmissions",
  async (_, { rejectWithValue }) => {
    try {
      return (await api.get("/Admission")).data as Admission[];
    } catch (error) {
      return rejectWithValue(apiErrorMessage(error));
    }
  },
);

const admissionSlice = createSlice({
  name: "admission",
  initialState,
  reducers: {},
  extraReducers: (builder) => {
    builder
      .addCase(fetchAdmissions.pending, (state, action) => {
        state.status = "loading";
        state.requestId = action.meta.requestId;
      })
      .addCase(fetchAdmissions.fulfilled, (state, action) => {
        if (action.meta.requestId !== state.requestId) return;
        state.status = "idle";
        state.admissions = action.payload;
      })
      .addCase(fetchAdmissions.rejected, (state, action) => {
        if (action.meta.requestId !== state.requestId) return;
        state.status = "failed";
        state.error = action.payload;
      });
  },
});

export const selectAdmissions = (state: RootState) => state.admission.admissions;
export const selectAdmissionStatus = (state: RootState) => state.admission.status;
export const selectAdmissionError = (state: RootState) => state.admission.error;

export default admissionSlice.reducer;
