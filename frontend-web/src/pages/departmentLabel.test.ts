import { describe, expect, it } from "vitest";
import { departmentLabel, departmentOptions } from "./departmentLabel";
import { departments } from "../test/server";

// The texts the table and the drawers show for a department (RISK_REGISTER Q-118, Q-120, Q-125). Literals, not read
// from the code under test.
const statuses = ["idle", "loading", "loaded", "failed"] as const;

describe("departmentLabel @R-059 @R-065", () => {
  it.each(statuses)("DepartmentLabel_NoDepartment_SaysNoDepartment (%s)", (status) => {
    expect(departmentLabel(null, departments, status)).toBe("No department");
    expect(departmentLabel(undefined, departments, status)).toBe("No department");
  });

  it("DepartmentLabel_ListFailed_SaysDepartmentUnavailable", () => {
    expect(departmentLabel(1, departments, "failed")).toBe("Department unavailable");
  });

  it.each(["idle", "loading"] as const)("DepartmentLabel_ListNotLoaded_IsEmpty (%s)", (status) => {
    expect(departmentLabel(1, departments, status)).toBe("");
  });

  it("DepartmentLabel_KnownDepartment_ShowsItsName", () => {
    expect(departmentLabel(2, departments, "loaded")).toBe("Test Department B");
  });

  it("DepartmentLabel_IdNotInTheList_SaysUnknownDepartment", () => {
    expect(departmentLabel(7, departments, "loaded")).toBe("Unknown department");
  });
});

describe("departmentOptions @R-059", () => {
  const listed = [
    { value: 1, label: "Test Department A" },
    { value: 2, label: "Test Department B" },
  ];

  it("DepartmentOptions_StoredDepartmentListed_OffersEachDepartmentOnce", () => {
    expect(departmentOptions(departments, 2, "loaded").map(({ value }) => value)).toEqual([1, 2]);
    expect(departmentOptions(departments, 2, "loaded")).toEqual(listed);
  });

  it("DepartmentOptions_NoStoredDepartment_OffersTheList", () => {
    expect(departmentOptions(departments, null, "loaded").map(({ value }) => value)).toEqual([1, 2]);
    expect(departmentOptions(departments, null, "loaded")).toEqual(listed);
  });

  it("DepartmentOptions_StoredIdNotInTheList_KeepsItAsUnknownDepartment", () => {
    expect(departmentOptions(departments, 7, "loaded").map(({ value }) => value)).toEqual([1, 2, 7]);
    expect(departmentOptions(departments, 7, "loaded")).toEqual([...listed, { value: 7, label: "Unknown department" }]);
  });

  it("DepartmentOptions_ListFailed_KeepsTheStoredIdAsDepartmentUnavailable", () => {
    expect(departmentOptions([], 1, "failed").map(({ label }) => label)).toEqual(["Department unavailable"]);
    expect(departmentOptions([], 1, "failed")).toEqual([{ value: 1, label: "Department unavailable" }]);
  });
});
