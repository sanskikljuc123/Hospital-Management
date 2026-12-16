import { describe, expect, it } from "vitest";
import { delay, http, HttpResponse } from "msw";
import { API, server, services } from "../../test/server";
import { store } from "../../store/store";
import serviceReducer, { fetchServices, getServiceById, updateService } from "./serviceSlice";

// The Services column and line of the doctor pages read this list (RISK_REGISTER Q-153 … Q-156). Its status is its own:
// "loaded" only once the list arrived, untouched by a failed single read or save elsewhere, and a late answer to an
// older request never replaces a newer list (R-138).
describe("serviceSlice list status @R-138 @R-064", () => {
  it("ServiceSlice_BeforeAnyRequest_ListIsIdle", () => {
    const state = serviceReducer(undefined, { type: "test/init" });

    expect(state.services).toEqual([]);
    expect(state.listStatus).toBe("idle");
  });

  it("FetchServices_ListArrives_StoresItAsLoaded", async () => {
    await store.dispatch(fetchServices());

    expect(store.getState().service.services).toEqual(services);
    expect(store.getState().service.listStatus).toBe("loaded");
  });

  it("FetchServices_WhileWaiting_IsLoading", async () => {
    server.use(http.get(`${API}/Service`, async () => (await delay(50), HttpResponse.json(services))));

    const request = store.dispatch(fetchServices());

    expect(store.getState().service.listStatus).toBe("loading");
    await request;
  });

  it("FetchServices_ApiFails_IsFailed", async () => {
    server.use(http.get(`${API}/Service`, () => new HttpResponse(null, { status: 500 })));

    await store.dispatch(fetchServices());

    expect(store.getState().service.listStatus).toBe("failed");
  });

  it("GetServiceById_FailsAfterTheListLoaded_KeepsTheListLoaded", async () => {
    server.use(
      http.get(`${API}/service/9`, () =>
        HttpResponse.json({ status: 404, detail: "Service with ID 9 not found" }, { status: 404 }),
      ),
    );
    await store.dispatch(fetchServices());

    const read = await store.dispatch(getServiceById(9));

    expect(read.payload).toBe("Service with ID 9 not found"); // precondition: the single read failed (rule 18)
    expect(store.getState().service.status).toBe("failed");
    expect(store.getState().service.listStatus).toBe("loaded");
    expect(store.getState().service.services).toEqual(services);
  });

  it("SaveService_RefusedAfterTheListLoaded_KeepsTheListLoaded", async () => {
    server.use(
      http.put(`${API}/service/1`, () =>
        HttpResponse.json({ status: 404, detail: "Service with ID 1 not found" }, { status: 404 }),
      ),
    );
    await store.dispatch(fetchServices());

    const save = await store.dispatch(updateService({ ...services[0], name: "Test Service B" }));

    expect(save.payload).toBe("Service with ID 1 not found"); // precondition: the save failed (rule 18)
    expect(store.getState().service.status).toBe("failed");
    expect(store.getState().service.listStatus).toBe("loaded");
    expect(store.getState().service.services).toEqual(services);
  });

  it("FetchServices_OlderRequestAnswersLast_KeepsTheNewerList", async () => {
    const newer = [{ id: 9, name: "Test Service Newer", description: null }];
    let calls = 0;
    server.use(
      http.get(`${API}/Service`, async () => {
        calls += 1;
        return calls === 1 ? (await delay(80), HttpResponse.json(services)) : HttpResponse.json(newer);
      }),
    );

    const older = store.dispatch(fetchServices());
    await store.dispatch(fetchServices());
    await older;

    expect(calls).toBe(2);
    expect(store.getState().service.services).toEqual(newer);
    expect(store.getState().service.listStatus).toBe("loaded");
  });

  it("FetchServices_OlderRequestFailsLast_KeepsTheNewerList", async () => {
    let calls = 0;
    server.use(
      http.get(`${API}/Service`, async () => {
        calls += 1;
        return calls === 1 ? (await delay(80), new HttpResponse(null, { status: 500 })) : HttpResponse.json(services);
      }),
    );

    const older = store.dispatch(fetchServices());
    await store.dispatch(fetchServices());
    await older;

    expect(calls).toBe(2);
    expect(store.getState().service.services).toEqual(services);
    expect(store.getState().service.listStatus).toBe("loaded");
  });
});
