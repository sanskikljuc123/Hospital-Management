import { createAsyncThunk, createSlice } from "@reduxjs/toolkit";
import axios from "axios";
import { RootState } from "../../store/store";
import api from "../../api/AxiosConfig";
import { apiErrorMessage } from "../../api/apiError";
import type {
  Appointment,
  AppointmentCreate,
  AppointmentFilter,
  AppointmentStatus,
  AppointmentUpdate,
} from "../../types/Appointment";

interface AppointmentState {
  appointments: Appointment[];
  status: "idle" | "loading" | "failed";
  error?: string;
  /** The latest list request: an answer to an older one is dropped, so a late answer never wins. */
  requestId?: string;
}

const initialState: AppointmentState = { appointments: [], status: "idle" };

const reject = <T>(rejectWithValue: (value: string) => T, error: unknown) => rejectWithValue(apiErrorMessage(error));

/** The list for the filters; a patient gets only their own, whatever is asked (AppointmentController.cs). */
export const fetchAppointments = createAsyncThunk<Appointment[], AppointmentFilter, { rejectValue: string }>(
  "appointments/fetchAppointments",
  async (filter, { rejectWithValue }) => {
    try {
      return (await api.get("/Appointment", { params: filter })).data as Appointment[];
    } catch (error) {
      return reject(rejectWithValue, error);
    }
  },
);

/** How many appointments pass the filter (R-050, R-055). It never touches the list, so the table keeps its rows. */
export const fetchAppointmentCount = createAsyncThunk<number, AppointmentFilter>(
  "appointments/fetchAppointmentCount",
  async (filter) => ((await api.get("/Appointment", { params: filter })).data as Appointment[]).length,
);

/** One appointment as stored now, loaded before an edit (RISK_REGISTER Q-102 9, R-088). */
export const fetchAppointment = createAsyncThunk<Appointment, number, { rejectValue: string }>(
  "appointments/fetchAppointment",
  async (id, { rejectWithValue }) => {
    try {
      return (await api.get(`/Appointment/${id}`)).data as Appointment;
    } catch (error) {
      return reject(rejectWithValue, error);
    }
  },
);

export const addAppointment = createAsyncThunk<Appointment, AppointmentCreate, { rejectValue: string }>(
  "appointments/addAppointment",
  async (body, { rejectWithValue }) => {
    try {
      return (await api.post("/Appointment", body)).data as Appointment;
    } catch (error) {
      return reject(rejectWithValue, error);
    }
  },
);

/** A refused edit: the message, and the status that decides whether the list is reloaded (R-088). */
export type UpdateRefusal = { message: string; status?: number };

export const updateAppointment = createAsyncThunk<
  Appointment,
  { id: number; body: AppointmentUpdate },
  { rejectValue: UpdateRefusal }
>("appointments/updateAppointment", async ({ id, body }, { rejectWithValue }) => {
  try {
    return (await api.put(`/Appointment/${id}`, body)).data as Appointment;
  } catch (error) {
    return rejectWithValue({
      message: apiErrorMessage(error),
      status: axios.isAxiosError(error) ? error.response?.status : undefined,
    });
  }
});

export const cancelAppointment = createAsyncThunk<Appointment, number, { rejectValue: string }>(
  "appointments/cancelAppointment",
  async (id, { rejectWithValue }) => {
    try {
      return (await api.post(`/Appointment/${id}/cancel`)).data as Appointment;
    } catch (error) {
      return reject(rejectWithValue, error);
    }
  },
);

export const correctAppointmentStatus = createAsyncThunk<
  Appointment,
  { id: number; status: AppointmentStatus; reason: string },
  { rejectValue: string }
>("appointments/correctAppointmentStatus", async ({ id, status, reason }, { rejectWithValue }) => {
  try {
    return (await api.post(`/Appointment/${id}/correct-status`, { status, reason })).data as Appointment;
  } catch (error) {
    return reject(rejectWithValue, error);
  }
});

/** The row takes what the API answered, never what the form sent: a move comes back Scheduled (R-087). */
const replace = (state: AppointmentState, saved: Appointment) => {
  state.appointments = state.appointments.map((appointment) => (appointment.id === saved.id ? saved : appointment));
};

const appointmentSlice = createSlice({
  name: "appointment",
  initialState,
  reducers: {},
  extraReducers: (builder) => {
    builder
      .addCase(fetchAppointments.pending, (state, action) => {
        state.status = "loading";
        state.requestId = action.meta.requestId;
      })
      .addCase(fetchAppointments.fulfilled, (state, action) => {
        if (action.meta.requestId !== state.requestId) return;
        state.status = "idle";
        state.error = undefined;
        state.appointments = action.payload;
      })
      .addCase(fetchAppointments.rejected, (state, action) => {
        if (action.meta.requestId !== state.requestId) return;
        // A list that failed says so and does not look empty (R-064).
        // The page shows the error instead of the table, so the rows of an earlier list are never shown with it.
        state.status = "failed";
        state.error = action.payload;
      })
      .addCase(addAppointment.fulfilled, (state, action) => {
        state.appointments = [...state.appointments, action.payload];
      })
      .addCase(updateAppointment.fulfilled, (state, action) => replace(state, action.payload))
      .addCase(cancelAppointment.fulfilled, (state, action) => replace(state, action.payload))
      .addCase(correctAppointmentStatus.fulfilled, (state, action) => replace(state, action.payload));
  },
});

export const selectAppointments = (state: RootState) => state.appointment.appointments;
export const selectAppointmentStatus = (state: RootState) => state.appointment.status;
export const selectAppointmentError = (state: RootState) => state.appointment.error;

export default appointmentSlice.reducer;
