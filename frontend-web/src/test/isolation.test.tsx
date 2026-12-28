import { describe, expect, it, vi } from "vitest";
import { http, HttpResponse } from "msw";
import api from "../api/AxiosConfig";
import { getServiceById } from "../features/service/serviceSlice";
import { getHospitalRoles } from "../auth/keycloak";
import { screen } from "@testing-library/react";
import { message } from "antd";
import { renderWithStore } from "./render";
import { API, server, services } from "./server";
import { takeLateProblems, takeProblems } from "./testRun";
import { reducer, store } from "../store/store";
import Service from "../pages/Service/Service";

// The state a fresh app starts with, built from each slice's own initial state, not from the store under test.
const freshState = () =>
  Object.fromEntries(Object.entries(reducer).map(([key, slice]) => [key, slice(undefined, { type: "test/probe" })]));

// Called when the answer to a held request reaches axios: before any response interceptor, so the signal does not
// depend on the isolation these tests check.
const onArrival = new Map<string, () => void>();
api.interceptors.request.use((config) => {
  const arrived = onArrival.get(config.url ?? "");
  onArrival.delete(config.url ?? "");
  // Changed in place: a copied config would belong to no test (testRun.ts).
  config.transformResponse = [config.transformResponse ?? []].flat().concat((data: unknown) => (arrived?.(), data));
  return config;
});

/** Holds the answer to the next GET of `url` until `release`. */
function hold(url: string, answer: () => Response) {
  let open = () => {};
  const released = new Promise<void>((resolve) => (open = resolve));
  let send = () => {};
  const sent = new Promise<void>((resolve) => (send = resolve));
  const arrived = new Promise<void>((resolve) => onArrival.set(url, resolve));
  server.use(http.get(`${API}${url}`, async () => (send(), await released, answer())));
  return {
    sent,
    /** Releases the answer and waits until it reached axios, then for a round trip outside axios, so the code
     * behind the answer has run. The tests that release inside their own test show that this wait is long enough. */
    release: async () => {
      open();
      await arrived;
      await (await fetch(`${API}/Department`)).json();
    },
  };
}
const lateService = (id: number) => ({ id, name: "Late Service", description: null });
const failure = (detail: string) => () => HttpResponse.json({ detail }, { status: 500 });

/** antd shows toasts in order: once this one is visible, an earlier one would be too. */
async function showMarkerToast() {
  message.info("Marker toast");
  await screen.findByText("Marker toast");
}

/** The request a test leaves pending for the next test to release. */
let late: ReturnType<typeof hold>;
let lateRead: ReturnType<typeof hold>;

// Each test must start clean, whatever ran before it in the file (R-071). The pairs depend on order on purpose:
// the first leaves state behind, the second checks the shared setup removed it. `shuffle: false` keeps that order
// even in a shuffled run; this file is the one exception to TEST_STRATEGY §4 rule 5 and §8.
describe("component tests do not inherit state from earlier tests @R-071", { shuffle: false }, () => {
  it("loads the service list into the store", async () => {
    renderWithStore(<Service />);

    expect(await screen.findByRole("row", { name: new RegExp(services[0].name) })).toBeInTheDocument();
    expect(store.getState().service.services).toHaveLength(services.length);
  });

  it("starts the next test with a fresh store", () => {
    expect(store.getState()).toEqual(freshState());
  });

  it("shows a toast", async () => {
    message.error("Toast left by an earlier test");

    expect(await screen.findByText("Toast left by an earlier test")).toBeInTheDocument();
  });

  it("starts the next test without the earlier toast", () => {
    expect(screen.queryByText("Toast left by an earlier test")).not.toBeInTheDocument();
  });

  it("signs the user in as a patient", () => {
    vi.mocked(getHospitalRoles).mockReturnValue(["Patient"]);

    expect(getHospitalRoles()).toEqual(["Patient"]);
  });

  it("starts the next test as an administrator again", () => {
    expect(getHospitalRoles()).toEqual(["Admin"]);
  });

  // Break exception: only arranges the pending answer that the next test releases
  it("ends while a single service is still loading", async () => {
    late = hold("/service/71", () => HttpResponse.json(lateService(71)));
    void store.dispatch(getServiceById(71)); // no request-ID guard in the slice, unlike the list
    await late.sent;

    expect(store.getState().service.status).toBe("loading");
  });

  it("keeps a fresh store when that service arrives", async () => {
    await late.release();

    expect(store.getState(), "a late answer changed the store of the next test").toEqual(freshState());
  });

  it("stores a held service inside its own test", async () => {
    const held = hold("/service/72", () => HttpResponse.json(lateService(72)));
    void store.dispatch(getServiceById(72));
    await held.sent;
    await held.release();

    expect(store.getState().service.service, "an answer inside its own test did not reach the store").toEqual(
      lateService(72),
    );
  });

  // Break exception: only arranges the pending failure that the next test releases
  it("ends while the service list and a single service are still loading", async () => {
    late = hold("/Service", failure("Late list failure"));
    lateRead = hold("/service/73", failure("Late read failure"));
    renderWithStore(<Service />);
    void store.dispatch(getServiceById(73)); // the list ignores an old answer by itself, a single read does not
    await Promise.all([late.sent, lateRead.sent]);

    expect(store.getState().service.listStatus).toBe("loading");
  });

  it("stays without a toast and with a fresh store when both fail", async () => {
    await late.release();
    await lateRead.release();
    await showMarkerToast();

    expect(screen.queryAllByText("Late list failure"), "a late failure showed its toast in the next test").toEqual([]);
    expect(store.getState(), "a late failure changed the store of the next test").toEqual(freshState());
  });

  it("reports a held list failure inside its own test", async () => {
    const held = hold("/Service", failure("Own list failure"));
    renderWithStore(<Service />);
    await held.sent;
    await held.release();
    await showMarkerToast();

    // In the toast and in the page, which keeps a failed list's reason (R-064).
    expect(screen.getAllByText("Own list failure")).toHaveLength(2);
  });

  // Break exception: only arranges the contract-breaking answer that the next test releases
  it("ends before its broken mock answers", async () => {
    late = hold("/service/74", () => HttpResponse.json({ ...lateService(74), surprise: true }));
    void store.dispatch(getServiceById(74));
    await late.sent;

    expect(store.getState().service.status).toBe("loading");
  });

  it("names the test that sent a late broken mock", async () => {
    await late.release();

    expect(await takeLateProblems(), "the late problem was not reported with the test that sent it").toEqual([
      expect.stringMatching(/ends before its broken mock answers: GET .*surprise/),
    ]);
    // Positive control: testRun.test.ts, "reports a contract problem of the running test, once".
    expect(await takeProblems(), "the late problem was reported for the running test").toEqual([]);
  });

  // Break exception: only arranges the spy that the next test must not see
  it("replaces the API client's get with a spy", () => {
    vi.spyOn(api, "get").mockResolvedValue({ data: [] });

    expect(vi.isMockFunction(api.get)).toBe(true);
  });

  it("starts the next test with the real API client", () => {
    expect(vi.isMockFunction(api.get), "the spy of an earlier test is still in place").toBe(false);
  });
});
