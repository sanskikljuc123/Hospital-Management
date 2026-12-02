import { describe, expect, it, vi } from "vitest";
import { screen, waitFor } from "@testing-library/react";
import PatientForm from "./PatientForm";
import { Patient } from "../../../../types/Patient";
import { renderWithStore } from "../../../../test/render";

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
