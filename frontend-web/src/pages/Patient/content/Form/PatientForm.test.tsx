import { describe, expect, it, onTestFinished, vi } from "vitest";
import { act, fireEvent, screen, waitFor } from "@testing-library/react";
import PatientForm from "./PatientForm";
import { Patient } from "../../../../types/Patient";
import { fieldErrors, inTimeZone, renderWithStore } from "../../../../test/render";
import { getHospitalRoles, type HospitalRole } from "../../../../auth/keycloak";
import { services } from "../../../../test/server";

// The API's PUT replaces every field, so an edit that leaves out the email erases it (R-059, UI_TEST_DESIGN D-2).
const stored: Patient = {
  id: 4,
  firstName: "Test",
  lastName: "Patient",
  dateOfBirth: "1985-05-20",
  phone: "+447700900100",
  email: "test.patient@hospital.test",
  serviceId: 1,
};

describe("PatientForm @R-059", () => {
  it("keeps the email when only the name is changed", async () => {
    const onSubmit = vi.fn();
    const { user } = renderWithStore(<PatientForm patient={stored} onSubmit={onSubmit} />);

    expect(screen.getByLabelText("Patient email")).toHaveValue("test.patient@hospital.test");
    await user.clear(screen.getByLabelText("Last name"));
    await user.type(screen.getByLabelText("Last name"), "Patient Renamed");
    await user.click(screen.getByRole("button", { name: "Update Patient" }));

    await waitFor(() => expect(onSubmit).toHaveBeenCalledTimes(1));
    // The whole body, not a subset: the PUT replaces every field, so a missing phone would erase it too
    // (assertion rule 16).
    expect(onSubmit.mock.calls[0][0]).toEqual({
      id: 4,
      firstName: "Test",
      lastName: "Patient Renamed",
      dateOfBirth: "1985-05-20",
      phone: "+447700900100",
      email: "test.patient@hospital.test",
      serviceId: 1,
    });
  });

  // RISK_REGISTER Q-053, Q-056, Q-057 (UI-NEG-11): the email is required and cannot be removed.
  it("refuses to save without an email and keeps the stored one @R-049", async () => {
    const onSubmit = vi.fn();
    const { user } = renderWithStore(<PatientForm patient={stored} onSubmit={onSubmit} />);

    await user.clear(screen.getByLabelText("Patient email"));
    await user.click(screen.getByRole("button", { name: "Update Patient" }));

    expect(await screen.findByText("Please enter the patient email")).toBeInTheDocument();
    // No request is sent, so the stored email stays; positive control for onSubmit: the first test in this file.
    expect(onSubmit).not.toHaveBeenCalled();
  });

  it("refuses an email of spaces only @R-049", async () => {
    const onSubmit = vi.fn();
    const { user } = renderWithStore(<PatientForm patient={stored} onSubmit={onSubmit} />);

    await user.clear(screen.getByLabelText("Patient email"));
    await user.type(screen.getByLabelText("Patient email"), "   ");
    await user.click(screen.getByRole("button", { name: "Update Patient" }));

    expect(await screen.findByText("Please enter the patient email")).toBeInTheDocument();
    expect(onSubmit).not.toHaveBeenCalled();
  });

  // The API's limit (PatientCreationDto MaxLength 254): 254 characters are sent, 255 are refused in the form.
  const emailOfLength = (length: number) => "a".repeat(length - "@hospital.test".length) + "@hospital.test";

  async function submitEmail(email: string) {
    const onSubmit = vi.fn();
    const { user } = renderWithStore(<PatientForm patient={stored} onSubmit={onSubmit} />);
    await user.clear(screen.getByLabelText("Patient email"));
    await user.click(screen.getByLabelText("Patient email"));
    await user.paste(email);
    fireEvent.change(screen.getByLabelText("Repeat patient email"), { target: { value: email } });
    await user.click(screen.getByRole("button", { name: "Update Patient" }));
    return onSubmit;
  }

  it("sends an email of 254 characters @R-049", async () => {
    const email = emailOfLength(254);

    const onSubmit = await submitEmail(email);

    await waitFor(() => expect(onSubmit).toHaveBeenCalledTimes(1));
    expect(onSubmit.mock.calls[0][0].email).toBe(email);
  });

  it("refuses an email of 255 characters @R-049", async () => {
    const onSubmit = await submitEmail(emailOfLength(255));

    expect(await screen.findByText("The email address can have at most 254 characters")).toBeInTheDocument();
    expect(onSubmit).not.toHaveBeenCalled(); // positive control: the 254-character test above
  });

  // UI-CON-01 (RISK_REGISTER Q-054): while a save runs the button shows it and ignores clicks, and a second submit that
  // does not go through the button (Enter in a field) is no second save either.
  it("saves once when the form is submitted again while the save runs, showing the save as running @R-049", async () => {
    let release!: () => void;
    const onSubmit = vi.fn(
      () =>
        new Promise<void>((resolve) => {
          release = resolve;
        }),
    );
    renderWithStore(<PatientForm patient={stored} onSubmit={onSubmit} />);
    const button = screen.getByRole("button", { name: "Update Patient" });
    fireEvent.click(button);
    await waitFor(() => expect(button).toHaveClass("ant-btn-loading")); // the first save is running
    expect(onSubmit).toHaveBeenCalledTimes(1); // precondition (rule 18)

    fireEvent.submit(button.closest("form")!); // as Enter in a field does: not through the loading button
    // Assertion rule 9 exception: a blocked submit has no visible effect to wait for. antd validates with promises
    // only, so one macrotask turn runs every microtask of that validation, and handleSubmit, before the release.
    await act(() => new Promise((resolve) => setTimeout(resolve, 0)));

    release();
    // The first save is over; the second submit's validation finished long before (rule 9).
    await waitFor(() => expect(button).not.toHaveClass("ant-btn-loading"));
    expect(onSubmit).toHaveBeenCalledTimes(1);
  });

  // RISK_REGISTER Q-016: the phone in E.164 form, checked in the form as the API checks it (UI-BND-04).
  it.each<{ phone: string; accepted: boolean }>([
    { phone: "+12345678", accepted: true },
    { phone: "+123456789012345", accepted: true },
    { phone: "+1234567", accepted: false },
    { phone: "+1234567890123456", accepted: false },
    { phone: "+0123456789", accepted: false },
    { phone: "38761123456", accepted: false },
    { phone: "0+447700900123", accepted: false },
    { phone: "+387 61123456", accepted: false },
  ])("the phone $phone is accepted: $accepted @R-044", async ({ phone, accepted }) => {
    const onSubmit = vi.fn();
    const { user } = renderWithStore(<PatientForm patient={stored} onSubmit={onSubmit} />);
    await user.clear(screen.getByLabelText("Patient phone number"));
    await user.click(screen.getByLabelText("Patient phone number"));
    await user.paste(phone);
    await user.click(screen.getByRole("button", { name: "Update Patient" }));

    // Assertion rule 15 exception: one data row per expected result; both outcomes are checked in every row.
    await waitFor(() => expect(onSubmit.mock.calls.map((call) => call[0].phone)).toEqual(accepted ? [phone] : []));
    expect(
      screen.queryAllByText(
        "Enter the phone in international form: + and 8 to 15 digits, no spaces, e.g. +447700900123",
      ),
    ).toHaveLength(accepted ? 0 : 1);
  });

  // RISK_REGISTER Q-095 G: a name of spaces only is no name.
  it.each(["First name", "Last name"])("refuses a %s of spaces only @R-044", async (label) => {
    const onSubmit = vi.fn();
    const { user } = renderWithStore(<PatientForm patient={stored} onSubmit={onSubmit} />);
    await user.clear(screen.getByLabelText(label));
    await user.type(screen.getByLabelText(label), "   ");
    await user.click(screen.getByRole("button", { name: "Update Patient" }));

    expect(await screen.findByText(`Please enter the ${label.toLowerCase()}`)).toBeInTheDocument();
    expect(onSubmit).not.toHaveBeenCalled(); // positive control: the first test in this file
  });

  it.each(["First name", "Last name"])("refuses to save without a %s @R-044", async (label) => {
    const onSubmit = vi.fn();
    const { user } = renderWithStore(<PatientForm patient={stored} onSubmit={onSubmit} />);
    await user.clear(screen.getByLabelText(label));
    await user.click(screen.getByRole("button", { name: "Update Patient" }));

    expect(await screen.findByText(`Please enter the ${label.toLowerCase()}`)).toBeInTheDocument();
    expect(onSubmit).not.toHaveBeenCalled(); // positive control: the first test in this file
  });

  // The API's limit (PatientRules.MaxNameLength 100): 100 characters are sent, 101 are refused in the form.
  it.each<{ label: string; field: "firstName" | "lastName"; length: number }>([
    { label: "First name", field: "firstName", length: 100 },
    { label: "First name", field: "firstName", length: 101 },
    { label: "Last name", field: "lastName", length: 100 },
    { label: "Last name", field: "lastName", length: 101 },
  ])("a $label of $length characters is sent only up to 100 @R-044", async ({ label, field, length }) => {
    const onSubmit = vi.fn();
    const { user } = renderWithStore(<PatientForm patient={stored} onSubmit={onSubmit} />);
    const name = "a".repeat(length);
    await user.clear(screen.getByLabelText(label));
    await user.click(screen.getByLabelText(label));
    await user.paste(name);
    await user.click(screen.getByRole("button", { name: "Update Patient" }));

    // Assertion rule 15 exception: one data row per expected result; both outcomes are checked in every row.
    await waitFor(() => expect(onSubmit.mock.calls.map((call) => call[0][field])).toEqual(length <= 100 ? [name] : []));
    expect(screen.queryAllByText(`The ${label.toLowerCase()} can have at most 100 characters`)).toHaveLength(
      length <= 100 ? 0 : 1,
    );
  });

  it("refuses to save without a phone @R-044", async () => {
    const onSubmit = vi.fn();
    const { user } = renderWithStore(<PatientForm patient={stored} onSubmit={onSubmit} />);
    await user.clear(screen.getByLabelText("Patient phone number"));
    await user.click(screen.getByRole("button", { name: "Update Patient" }));

    expect(await screen.findByText("Please enter the patient phone")).toBeInTheDocument();
    expect(onSubmit).not.toHaveBeenCalled(); // positive control: the first test in this file
  });

  it("refuses to save without a date of birth @R-044", async () => {
    const onSubmit = vi.fn();
    const { user } = renderWithStore(<PatientForm patient={stored} onSubmit={onSubmit} />);
    await user.clear(screen.getByLabelText("Date of birth"));
    await user.click(screen.getByRole("button", { name: "Update Patient" }));

    // The whole message at the field: an empty date is not also checked against the limits (Q-137).
    await waitFor(() =>
      expect(screen.getByLabelText("Date of birth")).toHaveAccessibleDescription("Please enter the date of birth"),
    );
    expect(onSubmit).not.toHaveBeenCalled();
  });

  it("refuses an email address that is not valid", async () => {
    const onSubmit = vi.fn();
    const { user } = renderWithStore(<PatientForm patient={stored} onSubmit={onSubmit} />);

    await user.clear(screen.getByLabelText("Patient email"));
    await user.type(screen.getByLabelText("Patient email"), "not-an-email");
    await user.type(screen.getByLabelText("Repeat patient email"), "not-an-email");
    await user.click(screen.getByRole("button", { name: "Update Patient" }));

    expect(await screen.findByText("Please enter a valid email address")).toBeInTheDocument();
    expect(onSubmit).not.toHaveBeenCalled();
  });
});

// RISK_REGISTER Q-073, Q-078, Q-081: on edit only a user holding Admin changes the email; on create everyone types it.
describe("the email on the patient form follows the user's roles @R-067", () => {
  // Break exception: only a row with two roles was removed (every account has one role, Q-115); the rest is unchanged and its breaks still apply.
  it.each<{ roles: HospitalRole[] }>([{ roles: ["Nurse"] }])(
    "$roles sees the stored email read-only when editing and sends it unchanged",
    async ({ roles }) => {
      vi.mocked(getHospitalRoles).mockReturnValue(roles);
      const onSubmit = vi.fn();
      const { user } = renderWithStore(<PatientForm patient={stored} onSubmit={onSubmit} />);
      const email = screen.getByLabelText("Patient email");
      expect(email).toHaveValue("test.patient@hospital.test");
      expect(email).toHaveAttribute("readonly");

      await user.type(email, "x"); // typing into it changes nothing
      await user.clear(screen.getByLabelText("Last name"));
      await user.type(screen.getByLabelText("Last name"), "Patient Renamed");
      await user.click(screen.getByRole("button", { name: "Update Patient" }));

      await waitFor(() => expect(onSubmit).toHaveBeenCalledTimes(1));
      expect(onSubmit.mock.calls[0][0]).toEqual({
        id: 4,
        firstName: "Test",
        lastName: "Patient Renamed",
        dateOfBirth: "1985-05-20",
        phone: "+447700900100",
        email: "test.patient@hospital.test",
        serviceId: 1,
      });
    },
  );

  // Break exception: only a row with two roles was removed (every account has one role, Q-115); the rest is unchanged and its breaks still apply.
  it.each<{ roles: HospitalRole[] }>([{ roles: ["Admin"] }])(
    "$roles may change the email when editing",
    async ({ roles }) => {
      vi.mocked(getHospitalRoles).mockReturnValue(roles);
      const onSubmit = vi.fn();
      const { user } = renderWithStore(<PatientForm patient={stored} onSubmit={onSubmit} />);
      const email = screen.getByLabelText("Patient email");
      expect(email).not.toHaveAttribute("readonly"); // positive control for the read-only check above (rule 4)

      await user.clear(email);
      await user.type(email, "test.changed@hospital.test");
      await user.type(screen.getByLabelText("Repeat patient email"), "test.changed@hospital.test");
      await user.click(screen.getByRole("button", { name: "Update Patient" }));

      await waitFor(() => expect(onSubmit).toHaveBeenCalledTimes(1));
      expect(onSubmit.mock.calls[0][0]).toEqual({
        id: 4,
        firstName: "Test",
        lastName: "Patient",
        dateOfBirth: "1985-05-20",
        phone: "+447700900100",
        email: "test.changed@hospital.test",
        serviceId: 1,
      });
    },
  );

  it("lets a nurse type the email when registering a new patient", async () => {
    vi.mocked(getHospitalRoles).mockReturnValue(["Nurse"]);
    const onSubmit = vi.fn();
    const { user } = renderWithStore(<PatientForm onSubmit={onSubmit} />);
    expect(screen.getByLabelText("Patient email")).not.toHaveAttribute("readonly");

    await user.type(screen.getByLabelText("First name"), "Test");
    await user.type(screen.getByLabelText("Last name"), "Patient New");
    await user.type(screen.getByLabelText("Date of birth"), "1990-06-15");
    await user.type(screen.getByLabelText("Patient phone number"), "+38761123456");
    await user.type(screen.getByLabelText("Patient email"), "test.new@hospital.test");
    await user.type(screen.getByLabelText("Repeat patient email"), "test.new@hospital.test");
    await user.click(screen.getByLabelText("Select Service"));
    await user.click(await screen.findByTitle(services[0].name));
    await user.click(screen.getByRole("button", { name: "Create Patient" }));

    await waitFor(() => expect(onSubmit).toHaveBeenCalledTimes(1));
    expect(onSubmit.mock.calls[0][0]).toEqual({
      firstName: "Test",
      lastName: "Patient New",
      dateOfBirth: "1990-06-15",
      phone: "+38761123456",
      email: "test.new@hospital.test",
      serviceId: 1,
    });
  });
});

// RISK_REGISTER R-092, Q-217 (F-02.20, F-02.21): a new or changed email is typed twice, so a slip does not link the
// patient to another person's account at sign-in.
describe("PatientForm asks for a new or changed email twice @R-092", () => {
  const MISMATCH = "The two email addresses do not match";
  const MISSING = "Please repeat the patient email";
  type User = ReturnType<typeof renderWithStore>["user"];
  const first = () => screen.getByLabelText("Patient email");
  const second = () => screen.getByLabelText("Repeat patient email");

  /** The form for a new patient with everything but the two emails filled in. */
  async function newPatient() {
    const onSubmit = vi.fn();
    const { user } = renderWithStore(<PatientForm onSubmit={onSubmit} />);
    await user.type(screen.getByLabelText("First name"), "Test");
    await user.type(screen.getByLabelText("Last name"), "Patient New");
    await user.type(screen.getByLabelText("Date of birth"), "1990-06-15");
    await user.type(screen.getByLabelText("Patient phone number"), "+38761123456");
    await user.click(screen.getByLabelText("Select Service"));
    await user.click(await screen.findByTitle(services[0].name));
    return { user, onSubmit };
  }
  const create = (user: User) => user.click(screen.getByRole("button", { name: "Create Patient" }));

  async function editEmail(email: string) {
    const onSubmit = vi.fn();
    const { user } = renderWithStore(<PatientForm patient={stored} onSubmit={onSubmit} />);
    await user.clear(first());
    await user.type(first(), email);
    return { user, onSubmit };
  }

  it("NewPatient_EmailsDifferOnlyInCapitals_IsSentWithTheFirstOnly", async () => {
    const { user, onSubmit } = await newPatient();
    await user.type(first(), "Ana@hospital.test");
    await user.type(second(), "ana@Hospital.test");
    await create(user);

    await waitFor(() => expect(onSubmit, `field errors: ${fieldErrors()}`).toHaveBeenCalledTimes(1));
    expect(onSubmit.mock.calls[0][0]).toEqual({
      firstName: "Test",
      lastName: "Patient New",
      dateOfBirth: "1990-06-15",
      phone: "+38761123456",
      email: "Ana@hospital.test",
      serviceId: 1,
    });
  });

  it("NewPatient_EmailsDiffer_IsRefusedAndKeepsTheInput", async () => {
    const { user, onSubmit } = await newPatient();
    await user.type(first(), "ana@hospital.test");
    await user.type(second(), "anna@hospital.test");
    await create(user);

    expect(await screen.findByText(MISMATCH)).toBeInTheDocument();
    expect(onSubmit).not.toHaveBeenCalled(); // positive control: the test above
    expect(first()).toHaveValue("ana@hospital.test");
    expect(second()).toHaveValue("anna@hospital.test");
  });

  it("NewPatient_SecondEmailStillBeingTyped_ShowsNoMismatchUntilTheFieldIsLeft", async () => {
    const { user } = await newPatient();
    await user.type(first(), "ana@hospital.test");
    await user.type(second(), "ana@");
    // Assertion rule 9 exception: a message that must not appear leaves nothing to wait for. A field validated on every
    // key shows its error well within this time (B-1710).
    await act(() => new Promise((resolve) => setTimeout(resolve, 200)));
    expect(screen.queryAllByText(MISMATCH), "a mismatch while the second email is being typed").toHaveLength(0);

    await user.tab(); // leaves the field: now the same input is refused (positive control)
    expect(await screen.findByText(MISMATCH)).toBeInTheDocument();
  });

  it("NewPatient_SecondEmailMissing_IsRefused", async () => {
    const { user, onSubmit } = await newPatient();
    await user.type(first(), "ana@hospital.test");
    await create(user);

    expect(await screen.findByText(MISSING)).toBeInTheDocument();
    expect(screen.queryByText(MISMATCH)).not.toBeInTheDocument(); // one reason, not two
    expect(onSubmit).not.toHaveBeenCalled(); // positive control: the first test of this block
  });

  it("NewPatient_FirstEmailMissing_TheSecondDoesNotMatch", async () => {
    const { user, onSubmit } = await newPatient();
    await user.type(second(), "ana@hospital.test");
    await create(user);

    expect(await screen.findByText(MISMATCH)).toBeInTheDocument();
    expect(onSubmit).not.toHaveBeenCalled(); // positive control: the first test of this block
  });

  it("NewPatient_FirstEmailChangedAfterwards_IsCheckedAgainAtOnce", async () => {
    const { user, onSubmit } = await newPatient();
    await user.type(first(), "ana@hospital.test");
    await user.type(second(), "ana@hospital.test");
    await user.tab(); // leaves the second field: it matches
    expect(screen.queryByText(MISMATCH)).not.toBeInTheDocument();

    await user.type(first(), "x"); // ana@hospital.testx

    expect(await screen.findByText(MISMATCH)).toBeInTheDocument(); // before any click on Create Patient
    await create(user);
    expect(onSubmit).not.toHaveBeenCalled(); // positive control: the first test of this block
  });

  it("SecondEmail_CannotBePastedOrDropped", async () => {
    const { user } = await newPatient();
    await user.click(first());
    await user.paste("ana@hospital.test");
    expect(first()).toHaveValue("ana@hospital.test"); // positive control: the first field takes a paste
    expect(fireEvent.drop(first()), "the first field takes a drop").toBe(true);

    await user.click(second());
    await user.paste("ana@hospital.test");

    expect(second()).toHaveValue("");
    expect(fireEvent.drop(second()), "the second field refuses a drop").toBe(false);
    expect(second()).toHaveAccessibleDescription("Type the email again; pasting is not possible here");
  });

  it("EditPatient_SecondEmailIsAskedOnlyWhileTheEmailDiffersFromTheStoredOne", async () => {
    const onSubmit = vi.fn();
    const { user } = renderWithStore(<PatientForm patient={stored} onSubmit={onSubmit} />);
    expect(screen.queryByLabelText("Repeat patient email")).not.toBeInTheDocument();

    await user.type(first(), "x");
    await user.type(second(), "typed before");
    await user.clear(first());
    await user.type(first(), "Test.Patient@hospital.test"); // the stored one, in other capitals
    expect(screen.queryByLabelText("Repeat patient email")).not.toBeInTheDocument();
    await user.type(first(), "x");
    expect(second()).toHaveValue(""); // asked anew, not filled with what was typed before
    await user.type(first(), "{Backspace}");
    await user.click(screen.getByRole("button", { name: "Update Patient" }));

    await waitFor(() => expect(onSubmit, `field errors: ${fieldErrors()}`).toHaveBeenCalledTimes(1));
    expect(onSubmit.mock.calls[0][0]).toEqual({ ...patientSentUnchanged, email: "Test.Patient@hospital.test" });
  });

  it("EditPatient_NoStoredEmail_ANewOneIsRepeated", async () => {
    const onSubmit = vi.fn();
    const { user } = renderWithStore(<PatientForm patient={{ ...stored, email: undefined }} onSubmit={onSubmit} />);
    expect(screen.queryByLabelText("Repeat patient email")).not.toBeInTheDocument();

    await user.type(first(), "ana@hospital.test");
    await user.type(second(), "ana@hospital.test");
    await user.click(screen.getByRole("button", { name: "Update Patient" }));

    await waitFor(() => expect(onSubmit, `field errors: ${fieldErrors()}`).toHaveBeenCalledTimes(1));
    expect(onSubmit.mock.calls[0][0]).toEqual({ ...patientSentUnchanged, email: "ana@hospital.test" });
  });

  it("EditPatient_ChangedEmailRepeatedDifferently_IsRefused", async () => {
    const { user, onSubmit } = await editEmail("ana@hospital.test");
    await user.type(second(), "anna@hospital.test");
    await user.click(screen.getByRole("button", { name: "Update Patient" }));

    expect(await screen.findByText(MISMATCH)).toBeInTheDocument();
    expect(onSubmit).not.toHaveBeenCalled(); // positive control: "$roles may change the email when editing"
  });
});

const patientSentUnchanged = {
  id: 4,
  firstName: "Test",
  lastName: "Patient",
  dateOfBirth: "1985-05-20",
  phone: "+447700900100",
  email: "test.patient@hospital.test",
  serviceId: 1,
};
const FUTURE = "The date of birth cannot be in the future";
const TOO_OLD = "The date of birth cannot be more than 130 years ago";

/** A fixed "now" (assertion rule 3); only Date is faked, so user-event runs normally (as appointmentTestKit). */
const fixClockAt = (iso: string) => {
  vi.useFakeTimers({ toFake: ["Date"] });
  vi.setSystemTime(new Date(iso));
  onTestFinished(() => {
    vi.useRealTimers();
  });
};

async function saveDateOfBirth(dateOfBirth: string) {
  const onSubmit = vi.fn();
  const { user } = renderWithStore(<PatientForm patient={stored} onSubmit={onSubmit} />);
  await user.clear(screen.getByLabelText("Date of birth"));
  await user.type(screen.getByLabelText("Date of birth"), dateOfBirth);
  await user.click(screen.getByRole("button", { name: "Update Patient" }));
  return onSubmit;
}

// RISK_REGISTER Q-137 (2026-12-09), as the API (PatientServiceImp.cs, Q-095 F): today is the UTC date; today and exactly
// 130 years back are valid; on 29 February the limit is 28 February (PatientModelTests.cs).
describe("PatientForm date of birth limits @R-044 @R-060 @R-061", () => {
  const datesWithinTheLimits = [
    { now: "2026-12-09T12:00:00Z", dateOfBirth: "2026-12-09" },
    { now: "2026-12-09T12:00:00Z", dateOfBirth: "1896-12-09" },
    { now: "2028-02-29T12:00:00Z", dateOfBirth: "1898-02-28" },
  ];
  it.each(datesWithinTheLimits)(
    "PatientSave_DateOfBirthWithinTheLimits_IsSent: $dateOfBirth on $now",
    async ({ now, dateOfBirth }) => {
      await inTimeZone("UTC", async () => {
        fixClockAt(now);
        const onSubmit = await saveDateOfBirth(dateOfBirth);

        await waitFor(() => expect(onSubmit, `field errors: ${fieldErrors()}`).toHaveBeenCalledTimes(1));
        expect(onSubmit.mock.calls[0][0]).toEqual({ ...patientSentUnchanged, dateOfBirth });
      });
    },
  );

  const datesOutsideTheLimits = [
    { now: "2026-12-09T12:00:00Z", dateOfBirth: "2026-12-10", message: FUTURE },
    { now: "2026-12-09T12:00:00Z", dateOfBirth: "1896-12-08", message: TOO_OLD },
    { now: "2028-02-29T12:00:00Z", dateOfBirth: "1898-02-27", message: TOO_OLD },
  ];
  it.each(datesOutsideTheLimits)(
    "PatientSave_DateOfBirthOutsideTheLimits_IsRefusedAtTheField: $dateOfBirth on $now",
    async ({ now, dateOfBirth, message }) => {
      await inTimeZone("UTC", async () => {
        fixClockAt(now);
        const onSubmit = await saveDateOfBirth(dateOfBirth);

        await waitFor(() => expect(screen.getByLabelText("Date of birth")).toHaveAccessibleDescription(message));
        expect(onSubmit).not.toHaveBeenCalled(); // positive control: PatientSave_DateOfBirthWithinTheLimits_IsSent
      });
    },
  );

  // Assertion rule 21 exception: the zone is not checked inside the test, because StrykerJS runs in a worker thread
  // where TZ does not change (render.tsx), and such a check would fail there. Break B-0180 shows in G11 that the zone
  // takes effect: with the local date as today, this test and the next fail.
  it("PatientSave_LocalDateAheadOfUtc_LocalTodayIsRefused", async () => {
    await inTimeZone("Europe/Sarajevo", async () => {
      fixClockAt("2026-12-09T23:30:00Z"); // 00:30 on 10 December in Sarajevo (UTC+1 in winter)
      const onSubmit = await saveDateOfBirth("2026-12-10");

      await waitFor(() => expect(screen.getByLabelText("Date of birth")).toHaveAccessibleDescription(FUTURE));
      expect(onSubmit).not.toHaveBeenCalled(); // positive control: the next test
    });
  });

  // Assertion rule 21 exception: the zone is not checked inside the test, for the reason above (StrykerJS worker
  // thread); break B-0180 shows in G11 that the zone takes effect.
  it("PatientSave_UtcDateAheadOfLocal_UtcTodayIsSent", async () => {
    await inTimeZone("America/New_York", async () => {
      fixClockAt("2026-12-10T01:00:00Z"); // 20:00 on 9 December in New York (UTC-5 in winter)
      const onSubmit = await saveDateOfBirth("2026-12-10");

      await waitFor(() => expect(onSubmit, `field errors: ${fieldErrors()}`).toHaveBeenCalledTimes(1));
      expect(onSubmit.mock.calls[0][0]).toEqual({ ...patientSentUnchanged, dateOfBirth: "2026-12-10" });
    });
  });
});
