import { describe, expect, it } from "vitest";
import { delay, http, HttpResponse } from "msw";
import { API, departments, server } from "../../test/server";
import { store } from "../../store/store";
import departmentReducer, { fetchDepartments } from "./departmentSlice";

// The department column and picker read this list (RISK_REGISTER Q-116 … Q-120). "loaded" only once the list arrived,
// so no department is called unknown before then; a late answer to an older request never replaces a newer list (R-064).
describe("departmentSlice @R-059 @R-064", () => {
  it("DepartmentSlice_BeforeAnyRequest_HasNoDepartmentsAndIsIdle", () => {
    // A form opened before the list arrived offers no department but the stored one (Q-127).
    const state = departmentReducer(undefined, { type: "test/init" });

    expect(state.departments).toEqual([]);
    expect(state).toEqual({ departments: [], status: "idle" });
  });

  it("FetchDepartments_ListArrives_StoresItAsLoaded", async () => {
    await store.dispatch(fetchDepartments());

    expect(store.getState().department.departments).toEqual(departments);
    expect(store.getState().department).toEqual({
      departments,
      status: "loaded",
      requestId: expect.any(String),
    });
  });

  it("FetchDepartments_WhileWaiting_IsLoading", async () => {
    server.use(http.get(`${API}/Department`, async () => (await delay(50), HttpResponse.json(departments))));

    const request = store.dispatch(fetchDepartments());

    expect(store.getState().department.status).toBe("loading");
    await request;
  });

  it("FetchDepartments_ApiFails_IsFailed", async () => {
    server.use(http.get(`${API}/Department`, () => new HttpResponse(null, { status: 403 })));

    await store.dispatch(fetchDepartments());

    expect(store.getState().department.status).toBe("failed");
  });

  it("FetchDepartments_OlderRequestAnswersLast_KeepsTheNewerList", async () => {
    const newer = [{ id: 9, name: "Test Department Newer", description: null }];
    let calls = 0;
    server.use(
      http.get(`${API}/Department`, async () => {
        calls += 1;
        return calls === 1 ? (await delay(80), HttpResponse.json(departments)) : HttpResponse.json(newer);
      }),
    );

    const older = store.dispatch(fetchDepartments());
    await store.dispatch(fetchDepartments());
    await older;

    expect(calls).toBe(2);
    expect(store.getState().department.departments).toEqual(newer);
    expect(store.getState().department.status).toBe("loaded");
  });

  it("FetchDepartments_OlderRequestFailsLast_KeepsTheNewerList", async () => {
    let calls = 0;
    server.use(
      http.get(`${API}/Department`, async () => {
        calls += 1;
        return calls === 1
          ? (await delay(80), new HttpResponse(null, { status: 403 }))
          : HttpResponse.json(departments);
      }),
    );

    const older = store.dispatch(fetchDepartments());
    await store.dispatch(fetchDepartments());
    await older;

    expect(calls).toBe(2);
    expect(store.getState().department.status).toBe("loaded");
    expect(store.getState().department.departments).toEqual(departments);
  });
});
