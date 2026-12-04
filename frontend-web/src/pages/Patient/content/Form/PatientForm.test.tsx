import { describe, expect, it, vi } from "vitest";
import { act, fireEvent, screen, waitFor } from "@testing-library/react";
import PatientForm from "./PatientForm";
import { Patient } from "../../../../types/Patient";
import { renderWithStore } from "../../../../test/render";
import { getHospitalRoles, type HospitalRole } from "../../../../auth/keycloak";
import { services } from "../../../../test/server";

// The API's PUT replaces every field, so an edit that leaves out the email erases it (R-059, UI_TEST_DESIGN D-2).
const stored: Patient = {
  id: 4,
  userName: "Test Patient",
  phone: "12345678",
  email: "test.patient@hospital.test",
  serviceId: 1,
};

describe("PatientForm @R-059", () => {
  it("keeps the email when only the name is changed", async () => {
    const onSubmit = vi.fn();
    const { user } = renderWithStore(<PatientForm patient={stored} onSubmit={onSubmit} />);

    expect(screen.getByLabelText("Patient email")).toHaveValue("test.patient@hospital.test");
    await user.clear(screen.getByLabelText("Patient Name"));
    await user.type(screen.getByLabelText("Patient Name"), "Test Patient Renamed");
    await user.click(screen.getByRole("button", { name: "Update Patient" }));

    await waitFor(() => expect(onSubmit).toHaveBeenCalledTimes(1));
    // The whole body, not a subset: the PUT replaces every field, so a missing phone would erase it too
    // (assertion rule 16).
    expect(onSubmit.mock.calls[0][0]).toEqual({
      id: 4,
      userName: "Test Patient Renamed",
      phone: "12345678",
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

  it("refuses an email address that is not valid", async () => {
    const onSubmit = vi.fn();
    const { user } = renderWithStore(<PatientForm patient={stored} onSubmit={onSubmit} />);

    await user.clear(screen.getByLabelText("Patient email"));
    await user.type(screen.getByLabelText("Patient email"), "not-an-email");
    await user.click(screen.getByRole("button", { name: "Update Patient" }));

    expect(await screen.findByText("Please enter a valid email address")).toBeInTheDocument();
    expect(onSubmit).not.toHaveBeenCalled();
  });
});

// RISK_REGISTER Q-073, Q-078, Q-081: on edit only a user holding Admin changes the email; on create everyone types it.
describe("the email on the patient form follows the user's roles @R-067", () => {
  it.each<{ roles: HospitalRole[] }>([{ roles: ["Nurse"] }, { roles: ["Doctor", "Nurse"] }])(
    "$roles sees the stored email read-only when editing and sends it unchanged",
    async ({ roles }) => {
      vi.mocked(getHospitalRoles).mockReturnValue(roles);
      const onSubmit = vi.fn();
      const { user } = renderWithStore(<PatientForm patient={stored} onSubmit={onSubmit} />);
      const email = screen.getByLabelText("Patient email");
      expect(email).toHaveValue("test.patient@hospital.test");
      expect(email).toHaveAttribute("readonly");

      await user.type(email, "x"); // typing into it changes nothing
      await user.clear(screen.getByLabelText("Patient Name"));
      await user.type(screen.getByLabelText("Patient Name"), "Test Patient Renamed");
      await user.click(screen.getByRole("button", { name: "Update Patient" }));

      await waitFor(() => expect(onSubmit).toHaveBeenCalledTimes(1));
      expect(onSubmit.mock.calls[0][0]).toEqual({
        id: 4,
        userName: "Test Patient Renamed",
        phone: "12345678",
        email: "test.patient@hospital.test",
        serviceId: 1,
      });
    },
  );

  it.each<{ roles: HospitalRole[] }>([{ roles: ["Admin"] }, { roles: ["Admin", "Nurse"] }])(
    "$roles may change the email when editing",
    async ({ roles }) => {
      vi.mocked(getHospitalRoles).mockReturnValue(roles);
      const onSubmit = vi.fn();
      const { user } = renderWithStore(<PatientForm patient={stored} onSubmit={onSubmit} />);
      const email = screen.getByLabelText("Patient email");
      expect(email).not.toHaveAttribute("readonly"); // positive control for the read-only check above (rule 4)

      await user.clear(email);
      await user.type(email, "test.changed@hospital.test");
      await user.click(screen.getByRole("button", { name: "Update Patient" }));

      await waitFor(() => expect(onSubmit).toHaveBeenCalledTimes(1));
      expect(onSubmit.mock.calls[0][0]).toEqual({
        id: 4,
        userName: "Test Patient",
        phone: "12345678",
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

    await user.type(screen.getByLabelText("Patient Name"), "Test Patient New");
    await user.type(screen.getByLabelText("Patient phone number"), "12345678");
    await user.type(screen.getByLabelText("Patient email"), "test.new@hospital.test");
    await user.click(screen.getByLabelText("Select Service"));
    await user.click(await screen.findByTitle(services[0].name));
    await user.click(screen.getByRole("button", { name: "Create Patient" }));

    await waitFor(() => expect(onSubmit).toHaveBeenCalledTimes(1));
    expect(onSubmit.mock.calls[0][0]).toEqual({
      userName: "Test Patient New",
      phone: "12345678",
      email: "test.new@hospital.test",
      serviceId: 1,
    });
  });
});
