import { createAsyncThunk, createSlice } from "@reduxjs/toolkit";
import { RootState } from "../../store/store";
import api from "../../api/AxiosConfig";
import { apiErrorMessage } from "../../api/apiError";
import type { Nurse, NurseAssignment, NurseAssignmentCreate, NurseSave } from "../../types/Nurse";

interface NurseState {
  nurses: Nurse[];
  status: "idle" | "loading" | "failed";
  error?: string;
}

// Stryker disable next-line ObjectLiteral: the page loads the list before it shows it; the first state is not observable.
const initialState: NurseState = { nurses: [], status: "idle" };

const reject = <T>(rejectWithValue: (value: string) => T, error: unknown) => rejectWithValue(apiErrorMessage(error));

/** Nurse administration is Admin only (SECURITY_TESTING §2, RISK_REGISTER Q-139, Q-140). */
export const fetchNurses = createAsyncThunk<Nurse[], void, { rejectValue: string }>(
  "nurses/fetchNurses",
  async (_, { rejectWithValue }) => {
    try {
      return (await api.get("/Nurse")).data as Nurse[];
    } catch (error) {
      return reject(rejectWithValue, error);
    }
  },
);

/** One nurse as stored now, loaded before an edit, so an old row does not undo another admin's change. */
export const fetchNurse = createAsyncThunk<Nurse, number, { rejectValue: string }>(
  "nurses/fetchNurse",
  async (id, { rejectWithValue }) => {
    try {
      return (await api.get(`/Nurse/${id}`)).data as Nurse;
    } catch (error) {
      return reject(rejectWithValue, error);
    }
  },
);

export const addNurse = createAsyncThunk<Nurse, NurseSave, { rejectValue: string }>(
  "nurses/addNurse",
  async (body, { rejectWithValue }) => {
    try {
      return (await api.post("/Nurse", body)).data as Nurse;
    } catch (error) {
      return reject(rejectWithValue, error);
    }
  },
);

export const updateNurse = createAsyncThunk<Nurse, { id: number; body: NurseSave }, { rejectValue: string }>(
  "nurses/updateNurse",
  async ({ id, body }, { rejectWithValue }) => {
    try {
      return (await api.put(`/Nurse/${id}`, body)).data as Nurse;
    } catch (error) {
      return reject(rejectWithValue, error);
    }
  },
);

export const assignNurse = createAsyncThunk<
  NurseAssignment,
  { id: number; body: NurseAssignmentCreate },
  { rejectValue: string }
>("nurses/assignNurse", async ({ id, body }, { rejectWithValue }) => {
  try {
    return (await api.post(`/Nurse/${id}/assignment`, body)).data as NurseAssignment;
  } catch (error) {
    return reject(rejectWithValue, error);
  }
});

/** Ends the active assignment now; resolves with the nurse's id. */
export const endNurseAssignment = createAsyncThunk<number, number, { rejectValue: string }>(
  "nurses/endNurseAssignment",
  async (id, { rejectWithValue }) => {
    try {
      await api.delete(`/Nurse/${id}/assignment`);
      return id;
    } catch (error) {
      return reject(rejectWithValue, error);
    }
  },
);

const nurseSlice = createSlice({
  name: "nurses",
  initialState,
  reducers: {},
  extraReducers: (builder) => {
    builder
      .addCase(fetchNurses.pending, (state) => {
        state.status = "loading";
      })
      .addCase(fetchNurses.fulfilled, (state, action) => {
        state.nurses = action.payload;
        state.status = "idle";
      })
      .addCase(fetchNurses.rejected, (state, action) => {
        state.status = "failed";
        state.error = action.payload;
      })
      .addCase(addNurse.fulfilled, (state, action) => {
        state.nurses.push(action.payload);
      })
      .addCase(updateNurse.fulfilled, (state, action) => {
        state.nurses = state.nurses.map((nurse) => (nurse.id === action.payload.id ? action.payload : nurse));
      })
      .addCase(assignNurse.fulfilled, (state, action) => {
        const { nurseId, departmentId, endsAt } = action.payload;
        state.nurses = state.nurses.map((nurse) =>
          nurse.id === nurseId ? { ...nurse, assignedDepartmentId: departmentId, assignmentEndsAt: endsAt } : nurse,
        );
      })
      .addCase(endNurseAssignment.fulfilled, (state, action) => {
        state.nurses = state.nurses.map((nurse) =>
          nurse.id === action.payload ? { ...nurse, assignedDepartmentId: null, assignmentEndsAt: null } : nurse,
        );
      });
  },
});

export const selectNurses = (state: RootState) => state.nurse.nurses;
export const selectNurseStatus = (state: RootState) => state.nurse.status;
export const selectNurseError = (state: RootState) => state.nurse.error;

export default nurseSlice.reducer;
