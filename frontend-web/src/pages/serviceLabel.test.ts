import { describe, expect, it } from "vitest";
import { patientServiceLabel, servicesLabel } from "./serviceLabel";

// The texts the doctor and patient tables and drawers show for services (RISK_REGISTER Q-153 … Q-156). Literals, not
// read from the code under test. The ids are not in name order, so a list that is not sorted shows.
const statuses = ["idle", "loading", "loaded", "failed"] as const;
const services = [
  { id: 1, name: "Test Service C", description: null },
  { id: 2, name: "Test Service A", description: null },
  { id: 3, name: "Test Service B", description: null },
];

describe("servicesLabel @R-065 @R-138", () => {
  it.each(statuses)("ServicesLabel_NoServices_SaysNoServices (%s)", (status) => {
    expect(servicesLabel([], services, status)).toBe("No services");
    expect(servicesLabel(null, services, status)).toBe("No services");
    expect(servicesLabel(undefined, services, status)).toBe("No services");
  });

  it("ServicesLabel_ListFailed_SaysServicesUnavailable", () => {
    expect(servicesLabel([1], services, "failed")).toBe("Services unavailable");
  });

  it.each(["idle", "loading"] as const)("ServicesLabel_ListNotLoaded_IsEmpty (%s)", (status) => {
    expect(servicesLabel([1], services, status)).toBe("");
  });

  it("ServicesLabel_SeveralServices_AreSortedByNameAndCommaSeparated", () => {
    expect(servicesLabel([1, 2, 3], services, "loaded")).toBe("Test Service A, Test Service B, Test Service C");
    expect(servicesLabel([3, 2, 1], services, "loaded")).toBe("Test Service A, Test Service B, Test Service C");
  });

  it("ServicesLabel_OneService_ShowsItsNameOnly", () => {
    expect(servicesLabel([2], services, "loaded")).toBe("Test Service A");
  });

  it("ServicesLabel_IdNotInTheList_SaysUnknownService", () => {
    expect(servicesLabel([7], services, "loaded")).toBe("Unknown service");
    expect(servicesLabel([1, 7], services, "loaded")).toBe("Test Service C, Unknown service");
  });
});

describe("patientServiceLabel @R-065", () => {
  it("PatientServiceLabel_WithName_ShowsTheName", () => {
    expect(patientServiceLabel("Test Service B")).toBe("Test Service B");
  });

  const missing = [
    { what: "null", name: null },
    { what: "undefined", name: undefined },
    { what: "blank", name: "" },
  ];

  it.each(missing)("PatientServiceLabel_NoName_SaysUnknownService ($what)", ({ name }) => {
    expect(patientServiceLabel(name)).toBe("Unknown service");
  });
});
