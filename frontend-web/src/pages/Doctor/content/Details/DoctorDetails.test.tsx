import { describe, expect, it, vi } from "vitest";
import { render, screen } from "@testing-library/react";
import DoctorDetails from "./DoctorDetails";
import { departments, services } from "../../../../test/server";
import { getHospitalRoles, type HospitalRole } from "../../../../auth/keycloak";

// The drawer showed the first name as the last name (UI_TEST_DESIGN D-8, RISK_REGISTER Q-121), and now also shows the
// department with the table's texts (Q-125). Only an administrator sees the birthday and the home address (Q-148,
// Q-152). Synthetic values (BUSINESS_FLOWS §4).
const doctor = {
  id: 4,
  firstName: "Testfirst",
  lastName: "Testlast",
  birthday: "1980-01-02T00:00:00Z",
  address: "4 Test Street",
  departmentId: 1,
  serviceIds: [1],
};
const line = (label: string) => screen.getByText(label).parentElement?.textContent;

const lines = () => Array.from(document.querySelectorAll("p")).map((p) => p.textContent);

describe("DoctorDetails personal fields @R-068", () => {
  it.each(["Doctor", "Nurse", "Patient"] as HospitalRole[])(
    "DoctorDetails_NonAdmin_ShowsNoBirthdayOrAddressLine (%s)",
    (role) => {
      vi.mocked(getHospitalRoles).mockReturnValue([role]);
      // The data is at hand on purpose: the panel itself must leave the two lines out.
      render(
        <DoctorDetails
          doctor={doctor}
          departments={departments}
          departmentsStatus='loaded'
          services={services}
          servicesStatus='loaded'
        />,
      );

      expect(lines()).toEqual([
        "Doctor ID: 4",
        "Doctor First Name: Testfirst",
        "Doctor Last Name: Testlast",
        "Services: Test Service A",
        "Department: Test Department A",
      ]);
    },
  );

  it("DoctorDetails_Admin_ShowsBirthdayAndAddress", () => {
    render(
      <DoctorDetails
        doctor={doctor}
        departments={departments}
        departmentsStatus='loaded'
        services={services}
        servicesStatus='loaded'
      />,
    );

    expect(line("Doctor Birthday:")).toBe("Doctor Birthday: 1980-01-02T00:00:00Z");
    expect(line("Address:")).toBe("Address: 4 Test Street");
  });
});

describe("DoctorDetails @R-065", () => {
  it("DoctorDetails_LastName_ShowsTheLastName", () => {
    render(
      <DoctorDetails
        doctor={doctor}
        departments={departments}
        departmentsStatus='loaded'
        services={services}
        servicesStatus='loaded'
      />,
    );

    expect(line("Doctor Last Name:")).toBe("Doctor Last Name: Testlast");
    expect(line("Doctor First Name:")).toBe("Doctor First Name: Testfirst");
  });

  it("DoctorDetails_Department_ShowsItsName", () => {
    render(
      <DoctorDetails
        doctor={doctor}
        departments={departments}
        departmentsStatus='loaded'
        services={services}
        servicesStatus='loaded'
      />,
    );

    expect(line("Department:")).toBe("Department: Test Department A");
  });

  it("DoctorDetails_DepartmentListFailed_SaysDepartmentUnavailable", () => {
    render(
      <DoctorDetails
        doctor={doctor}
        departments={[]}
        departmentsStatus='failed'
        services={services}
        servicesStatus='loaded'
      />,
    );

    expect(line("Department:")).toBe("Department: Department unavailable");
  });
});

// The doctor's services by name, with the table's texts (Q-153 … Q-156).
describe("DoctorDetails services @R-065 @R-064 @R-138", () => {
  const renderWith = (serviceIds: number[], servicesStatus: "idle" | "loading" | "loaded" | "failed") =>
    render(
      <DoctorDetails
        doctor={{ ...doctor, serviceIds }}
        departments={departments}
        departmentsStatus='loaded'
        services={services}
        servicesStatus={servicesStatus}
      />,
    );

  it("DoctorDetails_Services_ShowsTheNamesLikeTheRow", () => {
    renderWith([2, 1], "loaded");

    expect(line("Services:")).toBe("Services: Test Service A, Test Service B");
  });

  it("DoctorDetails_ServiceListFailed_SaysServicesUnavailable", () => {
    renderWith([1], "failed");

    expect(line("Services:")).toBe("Services: Services unavailable");
  });

  it("DoctorDetails_NoServices_SaysNoServices", () => {
    renderWith([], "loaded");

    expect(line("Services:")).toBe("Services: No services");
  });

  it("DoctorDetails_ServiceListLoading_LineIsEmpty", () => {
    renderWith([1], "loading");

    expect(line("Services:")).toBe("Services: ");
  });
});
