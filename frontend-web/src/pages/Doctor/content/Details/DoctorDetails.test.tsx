import { describe, expect, it } from "vitest";
import { render, screen } from "@testing-library/react";
import DoctorDetails from "./DoctorDetails";
import { departments } from "../../../../test/server";

// The drawer showed the first name as the last name (UI_TEST_DESIGN D-8, RISK_REGISTER Q-121), and now also shows the
// department with the table's texts (Q-125). Synthetic values (BUSINESS_FLOWS §4).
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

describe("DoctorDetails @R-065", () => {
  it("DoctorDetails_LastName_ShowsTheLastName", () => {
    render(<DoctorDetails doctor={doctor} departments={departments} departmentsStatus='loaded' />);

    expect(line("Doctor Last Name:")).toBe("Doctor Last Name: Testlast");
    expect(line("Doctor First Name:")).toBe("Doctor First Name: Testfirst");
  });

  it("DoctorDetails_Department_ShowsItsName", () => {
    render(<DoctorDetails doctor={doctor} departments={departments} departmentsStatus='loaded' />);

    expect(line("Department:")).toBe("Department: Test Department A");
  });

  it("DoctorDetails_DepartmentListFailed_SaysDepartmentUnavailable", () => {
    render(<DoctorDetails doctor={doctor} departments={[]} departmentsStatus='failed' />);

    expect(line("Department:")).toBe("Department: Department unavailable");
  });
});
