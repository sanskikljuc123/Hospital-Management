import { describe, expect, it, vi } from "vitest";
import { screen, waitFor } from "@testing-library/react";
import DoctorForm from "./DoctorForm";
import { Doctor } from "../../../../types/Dctor";
import { fieldErrors, inTimeZone, renderWithStore } from "../../../../test/render";

// The API's PUT replaces every field, so an edit that sends a field back missing erases it (R-059). The birthday is
// a calendar date and must not move with the user's time zone (R-060). UI_TEST_DESIGN UI-DI-02, UI-BND-07.
const stored: Doctor = {
  id: 7,
  firstName: "Test",
  lastName: "Doctor",
  birthday: "1980-01-02T00:00:00Z",
  address: "1 Test Street",
  departmentId: 3,
  serviceIds: [1],
  email: "test.doctor@hospital.test",
  employeeNumber: "TEST-D0007",
  linkedUserName: null,
};

describe("DoctorForm @R-059 @R-060 @R-061", () => {
  // Break exception: only the doctor data changed, which now needs the required email and employee number (Q-147); the assertions are unchanged and their breaks still apply.
  it("sends back every field the API replaces when a doctor is saved unchanged", async () => {
    const onSubmit = vi.fn();
    const { user } = renderWithStore(<DoctorForm doctor={stored} onSubmit={onSubmit} />);

    await user.click(screen.getByRole("button", { name: "Update Doctor" }));

    await waitFor(() => expect(onSubmit).toHaveBeenCalledTimes(1));
    expect(onSubmit.mock.calls[0][0]).toEqual({
      id: 7,
      firstName: "Test",
      lastName: "Doctor",
      birthday: "1980-01-02",
      address: "1 Test Street",
      departmentId: 3,
      serviceIds: [1],
      email: "test.doctor@hospital.test",
      employeeNumber: "TEST-D0007",
    });
  });

  it.each(["Europe/Sarajevo", "America/New_York"])(
    "shows and sends the stored birthday as the same day in %s",
    async (timeZone) => {
      await inTimeZone(timeZone, async () => {
        const onSubmit = vi.fn();
        const { user } = renderWithStore(<DoctorForm doctor={stored} onSubmit={onSubmit} />);

        expect(screen.getByLabelText("Doctor Birthday")).toHaveValue("1980-01-02");
        await user.click(screen.getByRole("button", { name: "Update Doctor" }));

        await waitFor(() => expect(onSubmit).toHaveBeenCalledTimes(1));
        expect(onSubmit.mock.calls[0][0].birthday).toBe("1980-01-02");
      });
    },
  );

  it("sends a new doctor's picked birthday as that day, not as a UTC timestamp", async () => {
    await inTimeZone("Europe/Sarajevo", async () => {
      const onSubmit = vi.fn();
      const { user } = renderWithStore(<DoctorForm onSubmit={onSubmit} />);

      await user.type(screen.getByLabelText("Doctor First Name"), "New");
      await user.type(screen.getByLabelText("Doctor Last Name"), "Doctor");
      await user.type(screen.getByLabelText("Doctor Address"), "2 Test Street");
      await user.type(screen.getByLabelText("Email"), "new.doctor@hospital.test");
      await user.type(screen.getByLabelText("Employee number"), "TEST-D0100");
      // No {Enter}: with no other required field left empty (Q-137), Enter in the picker would submit the form.
      await user.type(screen.getByLabelText("Doctor Birthday"), "1980-01-02");
      await user.click(screen.getByLabelText("Select Service"));
      await user.click(await screen.findByTitle("Test Service A"));
      await user.click(screen.getByRole("button", { name: "Create Doctor" }));

      await waitFor(() => expect(onSubmit).toHaveBeenCalledTimes(1));
      expect(onSubmit.mock.calls[0][0].departmentId).toBeNull();
      // toEqual, not toStrictEqual: a field left undefined is dropped when the body is sent as JSON, so it is not
      // part of what the API receives (R-059 is about the fields that are sent).
      expect(onSubmit.mock.calls[0][0]).toEqual({
        firstName: "New",
        lastName: "Doctor",
        address: "2 Test Street",
        birthday: "1980-01-02",
        serviceIds: [1],
        // No department picked: sent as null, not left out (Q-116).
        departmentId: null,
        email: "new.doctor@hospital.test",
        employeeNumber: "TEST-D0100",
      });
    });
  });
});

// The body the first test of this file expects, as a literal (assertion rule 2).
const sentUnchanged = {
  id: 7,
  firstName: "Test",
  lastName: "Doctor",
  birthday: "1980-01-02",
  address: "1 Test Street",
  departmentId: 3,
  serviceIds: [1],
  email: "test.doctor@hospital.test",
  employeeNumber: "TEST-D0007",
};

async function replaceText(user: ReturnType<typeof renderWithStore>["user"], label: string, text: string) {
  await user.clear(screen.getByLabelText(label));
  await user.click(screen.getByLabelText(label));
  if (text) await user.paste(text);
}

// RISK_REGISTER Q-137 (2026-12-09): the two names are required; address, birthday and services are optional; an
// empty or spaces-only address is sent as null. Q-147: the email and the employee number are required too. The limits
// are the API's (DoctorCreationDto.cs).
describe("DoctorForm optional fields and limits @R-059 @R-061", () => {
  it("DoctorCreate_OnlyRequiredFields_SendsNoAddressBirthdayOrServices @R-106", async () => {
    const onSubmit = vi.fn();
    const { user } = renderWithStore(<DoctorForm onSubmit={onSubmit} />);

    await user.type(screen.getByLabelText("Doctor First Name"), "New");
    await user.type(screen.getByLabelText("Doctor Last Name"), "Doctor");
    await user.type(screen.getByLabelText("Email"), "New.Doctor@Hospital.TEST");
    await user.type(screen.getByLabelText("Employee number"), "TEST-D0101");
    await user.click(screen.getByRole("button", { name: "Create Doctor" }));

    await waitFor(() => expect(onSubmit, `field errors: ${fieldErrors()}`).toHaveBeenCalledTimes(1));
    expect(onSubmit.mock.calls[0][0]).toEqual({
      firstName: "New",
      lastName: "Doctor",
      address: null,
      birthday: null,
      // No services: an empty list, never null (the API reads the list).
      serviceIds: [],
      departmentId: null,
      // As typed: the API stores the email in lower case (Q-147).
      email: "New.Doctor@Hospital.TEST",
      employeeNumber: "TEST-D0101",
    });
  });

  it("DoctorEdit_AllServicesRemoved_SendsAnEmptyList", async () => {
    const onSubmit = vi.fn();
    const { user } = renderWithStore(<DoctorForm doctor={stored} onSubmit={onSubmit} />);

    await user.click(screen.getByLabelText("Select Service"));
    await user.keyboard("{Backspace}"); // removes the one stored service
    await user.click(screen.getByRole("button", { name: "Update Doctor" }));

    await waitFor(() => expect(onSubmit, `field errors: ${fieldErrors()}`).toHaveBeenCalledTimes(1));
    expect(onSubmit.mock.calls[0][0]).toEqual({ ...sentUnchanged, serviceIds: [] });
  });

  const blankAddresses = [
    { what: "cleared", typed: "" },
    { what: "only spaces", typed: "   " },
  ];
  it.each(blankAddresses)("DoctorEdit_AddressBlank_SendsNull @R-106: $what", async ({ typed }) => {
    const onSubmit = vi.fn();
    const { user } = renderWithStore(<DoctorForm doctor={stored} onSubmit={onSubmit} />);
    expect(screen.getByLabelText("Doctor Address")).toHaveValue("1 Test Street"); // there is an address to clear

    await replaceText(user, "Doctor Address", typed);
    await user.click(screen.getByRole("button", { name: "Update Doctor" }));

    await waitFor(() => expect(onSubmit, `field errors: ${fieldErrors()}`).toHaveBeenCalledTimes(1));
    expect(onSubmit.mock.calls[0][0]).toEqual({ ...sentUnchanged, address: null });
  });

  it("DoctorEdit_StoredWithoutOptionalFields_KeepsThemEmpty @R-106", async () => {
    const bare: Doctor = {
      id: 8,
      firstName: "Test",
      lastName: "Doctor Bare",
      birthday: null,
      address: null,
      departmentId: 3,
      serviceIds: [],
      email: "bare.doctor@hospital.test",
      employeeNumber: "TEST-D0008",
    };
    const onSubmit = vi.fn();
    const { user } = renderWithStore(<DoctorForm doctor={bare} onSubmit={onSubmit} />);

    await replaceText(user, "Doctor Last Name", "Doctor Renamed");
    await user.click(screen.getByRole("button", { name: "Update Doctor" }));

    await waitFor(() => expect(onSubmit, `field errors: ${fieldErrors()}`).toHaveBeenCalledTimes(1));
    expect(onSubmit.mock.calls[0][0]).toEqual({
      id: 8,
      firstName: "Test",
      lastName: "Doctor Renamed",
      birthday: null,
      address: null,
      departmentId: 3,
      serviceIds: [],
      email: "bare.doctor@hospital.test",
      employeeNumber: "TEST-D0008",
    });
  });

  const doctorFieldsOutsideTheRule = [
    { label: "Doctor First Name", what: "empty", typed: "", message: "Please enter the doctor's first name" },
    { label: "Doctor First Name", what: "only spaces", typed: "   ", message: "Please enter the doctor's first name" },
    {
      label: "Doctor First Name",
      what: "101 characters",
      typed: "a".repeat(101),
      message: "The first name can have at most 100 characters",
    },
    { label: "Doctor Last Name", what: "empty", typed: "", message: "Please enter the doctor's last name" },
    { label: "Doctor Last Name", what: "only spaces", typed: "   ", message: "Please enter the doctor's last name" },
    {
      label: "Doctor Last Name",
      what: "101 characters",
      typed: "a".repeat(101),
      message: "The last name can have at most 100 characters",
    },
    {
      label: "Doctor Address",
      what: "301 characters",
      typed: "a".repeat(301),
      message: "The address can have at most 300 characters",
    },
    // Q-147: the API's rules for the email and the employee number (DoctorCreationDto.cs).
    { label: "Email", what: "empty", typed: "", message: "Please enter the doctor's email" },
    { label: "Email", what: "only spaces", typed: "   ", message: "Please enter the doctor's email" },
    { label: "Email", what: "without an at sign", typed: "no-at-sign", message: "Please enter a valid email address" },
    {
      label: "Email",
      what: "321 characters",
      typed: `${"a".repeat(64)}@${Array(4).fill("b".repeat(60)).join(".")}.hospitaltest`,
      message: "The email can have at most 320 characters",
    },
    { label: "Employee number", what: "empty", typed: "", message: "Please enter the employee number" },
    { label: "Employee number", what: "only spaces", typed: "   ", message: "Please enter the employee number" },
    {
      label: "Employee number",
      what: "21 characters",
      typed: "D".repeat(21),
      message: "The employee number can have at most 20 characters",
    },
  ];
  it.each(doctorFieldsOutsideTheRule)(
    "DoctorSave_FieldOutsideTheApiRule_IsRefusedAtTheField: $label $what",
    async ({ label, typed, message }) => {
      const onSubmit = vi.fn();
      const { user } = renderWithStore(<DoctorForm doctor={stored} onSubmit={onSubmit} />);

      await replaceText(user, label, typed);
      await user.click(screen.getByRole("button", { name: "Update Doctor" }));

      // The whole message at that field: another field or rule refusing would not match.
      await waitFor(() => expect(screen.getByLabelText(label)).toHaveAccessibleDescription(message));
      expect(onSubmit).not.toHaveBeenCalled(); // positive control: DoctorSave_TextAtTheApiLimit_IsSent
    },
  );

  const doctorTextAtTheLimit = [
    { label: "Doctor First Name", field: "firstName", length: 100 },
    { label: "Doctor Last Name", field: "lastName", length: 100 },
    { label: "Doctor Address", field: "address", length: 300 },
    { label: "Employee number", field: "employeeNumber", length: 20 },
    { label: "Email", field: "email", length: 320 },
  ];
  it.each(doctorTextAtTheLimit)("DoctorSave_TextAtTheApiLimit_IsSent: $label", async ({ label, field, length }) => {
    const onSubmit = vi.fn();
    const { user } = renderWithStore(<DoctorForm doctor={stored} onSubmit={onSubmit} />);
    // A valid address of exactly 320 characters for the email (64 + 1 + 255), "a" repeated for every other text.
    const text =
      field === "email"
        ? `${"a".repeat(64)}@${Array(4).fill("b".repeat(60)).join(".")}.hospital.te`
        : "a".repeat(length);
    expect(text).toHaveLength(length);

    await replaceText(user, label, text);
    await user.click(screen.getByRole("button", { name: "Update Doctor" }));

    await waitFor(() => expect(onSubmit, `field errors: ${fieldErrors()}`).toHaveBeenCalledTimes(1));
    expect(onSubmit.mock.calls[0][0]).toEqual({ ...sentUnchanged, [field]: text });
  });
});
