import { createAsyncThunk, createSlice } from "@reduxjs/toolkit";
import { RootState } from "../../store/store";
import api from "../../api/AxiosConfig";
import { apiErrorMessage } from "../../api/apiError";
import type { Department } from "../../types/Department";

/** "loaded" only once the list arrived: before that no department is called unknown (Q-118, Q-120). */
export type DepartmentsStatus = "idle" | "loading" | "loaded" | "failed";

interface DepartmentState {
  departments: Department[];
  status: DepartmentsStatus;
  /** The latest request: an answer to an older one is dropped, so a late answer never wins (R-064). */
  requestId?: string;
}

const initialState: DepartmentState = { departments: [], status: "idle" };

/** Every department, sorted by name by the API (DepartmentService.GetAllAsync). */
export const fetchDepartments = createAsyncThunk<Department[], void, { rejectValue: string }>(
  "departments/fetchDepartments",
  async (_, { rejectWithValue }) => {
    try {
      return (await api.get("/Department")).data as Department[];
    } catch (error) {
      return rejectWithValue(apiErrorMessage(error));
    }
  },
);

const departmentSlice = createSlice({
  name: "department",
  initialState,
  reducers: {},
  extraReducers: (builder) => {
    builder
      .addCase(fetchDepartments.pending, (state, action) => {
        state.status = "loading";
        state.requestId = action.meta.requestId;
      })
      .addCase(fetchDepartments.fulfilled, (state, action) => {
        if (action.meta.requestId !== state.requestId) return;
        state.status = "loaded";
        state.departments = action.payload;
      })
      .addCase(fetchDepartments.rejected, (state, action) => {
        if (action.meta.requestId !== state.requestId) return;
        state.status = "failed";
      });
  },
});

export const selectDepartments = (state: RootState) => state.department.departments;
export const selectDepartmentsStatus = (state: RootState) => state.department.status;

export default departmentSlice.reducer;
