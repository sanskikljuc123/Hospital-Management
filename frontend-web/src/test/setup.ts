import "@testing-library/jest-dom/vitest";
import { createElement } from "react";
import { act, cleanup } from "@testing-library/react";
import { ConfigProvider, message } from "antd";
import { combineReducers } from "@reduxjs/toolkit";
import { reducer, store } from "../store/store";
import { afterAll, afterEach, beforeAll, beforeEach, expect, vi } from "vitest";
import { server } from "./server";
import { checkMockedResponse, checkRequest } from "./contract";
import { addCheck, attribute, endRun, requestSent, settle, startRun, takeLateProblems, takeProblems } from "./testRun";
import api from "../api/AxiosConfig";
import { getHospitalRoles } from "../auth/keycloak";

// No Keycloak in component tests: the API client gets a fixed token, and the user is an Admin unless a test sets
// other roles with vi.mocked(getHospitalRoles).mockReturnValue(...); afterEach brings Admin back.
vi.mock("../auth/keycloak", () => ({
  HOSPITAL_ROLES: ["Admin", "Doctor", "Nurse", "Patient"],
  getAccessToken: async () => "component-test-token",
  getHospitalRoles: vi.fn(() => ["Admin"]),
  getDisplayName: () => "Test User",
  initKeycloak: async () => true,
  logout: () => {},
  default: {},
}));

// jsdom lacks two browser APIs antd uses.
Object.defineProperty(window, "matchMedia", {
  writable: true,
  value: (query: string) => ({
    matches: false,
    media: query,
    onchange: null,
    addListener: () => {},
    removeListener: () => {},
    addEventListener: () => {},
    removeEventListener: () => {},
    dispatchEvent: () => false,
  }),
});
// jsdom implements getComputedStyle but not its pseudo-element argument, which antd passes.
const getComputedStyle = window.getComputedStyle.bind(window);
window.getComputedStyle = (element: Element) => getComputedStyle(element);

// No antd motion for toasts: jsdom never finishes the leave animation, so a destroyed toast would stay in the DOM.
ConfigProvider.config({
  holderRender: (children) => createElement(ConfigProvider, { theme: { token: { motion: false } } }, children),
});

// One store per test: the pages dispatch to the app's store singleton directly, and Vitest isolates files, not
// tests, so without this a test would start with the lists and status an earlier test loaded (R-071). The state
// taken here, before any test runs, is the slices' initial state; a reset action brings it back after each test.
const RESET = "test/resetStore";
const initialState = store.getState();
const appReducer = combineReducers(reducer);
store.replaceReducer((state, action) => (action.type === RESET ? initialState : appReducer(state, action)));

// An answer that arrives after its test ended is dropped, so it cannot write to the next test's store or show a toast
// there (R-071, testRun.ts). Not covered: a request that code left over from an ended test starts during the next one,
// a mocked promise that never passes this client, and the contract check of an answer that comes after the whole file.
api.interceptors.request.use(attribute);
api.interceptors.response.use(
  (response) => settle(response.config, () => response),
  (error) => settle(error.config, () => Promise.reject(error)),
);
beforeEach(() => startRun(expect.getState().currentTestName ?? "a test without a name"));

// Every request must match a handler: an unexpected call (wrong method or path) fails the test instead of
// silently returning nothing.
beforeAll(() => server.listen({ onUnhandledRequest: "error" }));

// Every request the frontend sends and every response a test mocks must fit the API contract
// (contracts/openapi.json, R-061). A mismatch fails the test that caused it, or, when the
// answer came after that test ended, the file, with the test's name.
const CONTRACT = "The frontend or a test mock disagrees with the API contract (contracts/openapi.json)";
server.events.on("request:start", ({ request, requestId }) => {
  requestSent(requestId);
  addCheck(requestId, checkRequest(request));
});
server.events.on("response:mocked", ({ request, requestId, response }) => {
  addCheck(requestId, checkMockedResponse(request, response));
});

afterEach(async () => {
  endRun();
  const problems = await takeProblems();
  // A spy a test left behind would still hold that test's calls. The mock of getHospitalRoles is not a spy.
  vi.restoreAllMocks();
  // antd's message toasts live in document.body, outside what cleanup() unmounts, and stay for seconds. Without
  // this, a test that expects a toast can pass on the toast an earlier test left behind.
  await act(async () => message.destroy());
  cleanup();
  // After cleanup(), so no mounted page re-renders with the reset state.
  store.dispatch({ type: RESET });
  vi.mocked(getHospitalRoles)
    .mockReset()
    .mockImplementation(() => ["Admin"]);
  server.resetHandlers();
  expect(problems, CONTRACT).toEqual([]);
});
afterAll(async () => {
  server.close();
  expect(await takeLateProblems(), CONTRACT).toEqual([]);
});
