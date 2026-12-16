import { describe, expect, it } from "vitest";
import { screen } from "@testing-library/react";
import { inBrowserTimeZone, renderWithStore } from "../../../../test/render";
import PatientDetails from "./PatientDetails";

// The drawer showed the service from the store, which could still hold the one loaded for the patient opened before
// (R-063). It now shows the name the patient's own data carries, the same text as the row, and asks the API for
// nothing (Q-153 … Q-155): no request handler is set, and an unhandled request fails the test.
const withService = (id: number, serviceId: number, serviceName: string | undefined) => ({
  id,
  firstName: "Test",
  lastName: `Patient ${id}`,
  dateOfBirth: "1985-05-20",
  phone: "+447700900100",
  serviceId,
  serviceName,
});
const lines = () => Array.from(document.querySelectorAll("p")).map((p) => p.textContent);

describe("patient details @R-063 @R-065", () => {
  it("PatientDetails_Service_ShowsTheNameFromThePatient", () => {
    renderWithStore(<PatientDetails patient={withService(20, 2, "Test Service B")} />);

    expect(lines()).toEqual([
      "Patient ID: 20",
      "Patient Name: Test Patient 20",
      "Date of birth: 1985-05-20",
      "Service: Test Service B",
    ]);
  });

  it("PatientDetails_NextPatientOpened_ShowsOnlyItsOwnService", () => {
    const { rerender } = renderWithStore(<PatientDetails patient={withService(11, 2, "Test Service B")} />);
    expect(screen.getByText("Service:").parentElement?.textContent).toBe("Service: Test Service B"); // positive control

    rerender(<PatientDetails patient={withService(12, 1, "Test Service A")} />);

    expect(screen.getByText("Service:").parentElement?.textContent).toBe("Service: Test Service A");
    expect(screen.queryByText(/Test Service B/)).not.toBeInTheDocument();
  });

  it("PatientDetails_NoServiceName_SaysUnknownService", () => {
    renderWithStore(<PatientDetails patient={withService(21, 9, undefined)} />);

    expect(screen.getByText("Service:").parentElement?.textContent).toBe("Service: Unknown service");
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
