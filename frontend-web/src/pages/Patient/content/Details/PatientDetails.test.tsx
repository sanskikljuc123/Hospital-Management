import { describe, expect, it } from "vitest";
import { act, screen } from "@testing-library/react";
import { http, HttpResponse } from "msw";
import { API, server, services } from "../../../../test/server";
import { inBrowserTimeZone, renderWithStore } from "../../../../test/render";
import PatientDetails from "./PatientDetails";

// The details drawer showed the service from the store, which may still hold the one loaded for the patient opened
// before (R-063). Found by the lint rule react-hooks/rules-of-hooks: the hooks were inside an if, and the service
// was written into the patient prop. The second test fails on that code.
const withService = (id: number, serviceId: number) => ({
  id,
  firstName: "Test",
  lastName: `Patient ${id}`,
  dateOfBirth: "1985-05-20",
  phone: "+447700900100",
  serviceId,
});

describe("patient details @R-063", () => {
  it("shows the service of the patient, loaded from the API", async () => {
    server.use(http.get(`${API}/service/1`, () => HttpResponse.json(services[0])));

    renderWithStore(<PatientDetails patient={withService(10, 1)} />);

    expect(await screen.findByText(services[0].name)).toBeInTheDocument();
  });

  it("never shows the service of the patient opened before while the next one loads", async () => {
    server.use(http.get(`${API}/service/2`, () => HttpResponse.json(services[1])));
    const { rerender } = renderWithStore(<PatientDetails patient={withService(11, 2)} />);
    expect(await screen.findByText(services[1].name)).toBeInTheDocument();

    // The answer for the next patient's service is held back, so the moment in between is visible.
    let answer: () => void = () => {};
    const held = new Promise<void>((resolve) => (answer = resolve));
    server.use(
      http.get(`${API}/service/1`, async () => {
        await held;
        return HttpResponse.json(services[0]);
      }),
    );
    rerender(<PatientDetails patient={withService(12, 1)} />);

    expect(screen.queryByText(services[1].name)).not.toBeInTheDocument();
    expect(screen.queryByText("Service details:")).not.toBeInTheDocument();
    await act(async () => answer());
    expect(await screen.findByText(services[0].name)).toBeInTheDocument();
  });

  it("opens patients with and without a service one after the other, and asks the API only for services", async () => {
    // Guards the hook order: the hooks run for every patient, with a service or without one.
    const { rerender } = renderWithStore(
      <PatientDetails
        patient={{
          id: 13,
          firstName: "Test",
          lastName: "Patient 13",
          dateOfBirth: "1985-05-20",
          phone: "+447700900100",
        }}
      />,
    );
    expect(screen.getByText("Test Patient 13")).toBeInTheDocument();

    server.use(http.get(`${API}/service/1`, () => HttpResponse.json(services[0])));
    rerender(<PatientDetails patient={withService(14, 1)} />);
    expect(await screen.findByText(services[0].name)).toBeInTheDocument();

    // No handler for another service request: one would fail the test (onUnhandledRequest: "error").
    rerender(
      <PatientDetails
        patient={{
          id: 15,
          firstName: "Test",
          lastName: "Patient 15",
          dateOfBirth: "1985-05-20",
          phone: "+447700900100",
        }}
      />,
    );
    expect(screen.getByText("Test Patient 15")).toBeInTheDocument();
    expect(screen.queryByText("Service details:")).not.toBeInTheDocument();
  });

  it("shows a service that comes with the patient when the patient has no service id", () => {
    renderWithStore(
      <PatientDetails
        patient={{
          id: 16,
          firstName: "Test",
          lastName: "Patient 16",
          dateOfBirth: "1985-05-20",
          phone: "+447700900100",
          service: services[1],
        }}
      />,
    );

    expect(screen.getByText(services[1].name)).toBeInTheDocument();
  });
});

describe("patient details show when the patient was archived @R-065", () => {
  // 23:30 UTC on 1 December: already 2 December in Sarajevo, 18:30 in New York; UTC would show neither (Q-098).
  const zones = [
    { timeZone: "Europe/Sarajevo", shown: "2026-12-02 00:30" },
    { timeZone: "America/New_York", shown: "2026-12-01 18:30" },
  ];
  it.each(zones)("shows the archive time in the user's local time ($timeZone)", async ({ timeZone, shown }) => {
    await inBrowserTimeZone(timeZone, async () => {
      renderWithStore(
        <PatientDetails
          patient={{
            id: 17,
            firstName: "Test",
            lastName: "Patient 17",
            dateOfBirth: "1985-05-20",
            phone: "+447700900100",
            archivedAt: "2026-12-01T23:30:00Z",
          }}
        />,
      );

      expect(screen.getByText("Archived at:").parentElement?.textContent).toBe(`Archived at: ${shown}`);
    });
  });

  it("shows no archive time for an active patient", () => {
    renderWithStore(
      <PatientDetails
        patient={{
          id: 18,
          firstName: "Test",
          lastName: "Patient 18",
          dateOfBirth: "1985-05-20",
          phone: "+447700900100",
          archivedAt: null,
        }}
      />,
    );

    expect(screen.getByText("Test Patient 18")).toBeInTheDocument(); // precondition (rule 18)
    // Positive control: the test above finds the label.
    expect(screen.queryByText("Archived at:")).not.toBeInTheDocument();
  });
});
