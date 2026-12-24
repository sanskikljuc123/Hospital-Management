import { describe, expect, it, vi } from "vitest";
import { screen, waitFor } from "@testing-library/react";
import ServiceForm from "./ServiceForm";
import { service } from "../../../../types/Service";
import { fieldErrors, renderWithStore } from "../../../../test/render";

// The API's PUT replaces every field, so an edit that leaves out the department clears it (R-059, UI_TEST_DESIGN D-3).
const stored: service = { id: 5, name: "Test Service", description: "Before", departmentId: 2 };

describe("ServiceForm @R-059", () => {
  it("keeps the department when only the description is changed", async () => {
    const onSubmit = vi.fn();
    const { user } = renderWithStore(<ServiceForm service={stored} onSubmit={onSubmit} />);

    await user.clear(screen.getByLabelText("Description"));
    await user.type(screen.getByLabelText("Description"), "After");
    await user.click(screen.getByRole("button", { name: "Update Service" }));

    await waitFor(() => expect(onSubmit).toHaveBeenCalledTimes(1));
    expect(onSubmit.mock.calls[0][0]).toEqual({ id: 5, name: "Test Service", description: "After", departmentId: 2 });
  });

  it("ServiceCreate_NoDepartmentPicked_SendsNull", async () => {
    const onSubmit = vi.fn();
    const { user } = renderWithStore(<ServiceForm onSubmit={onSubmit} />);

    await user.type(screen.getByLabelText("Name"), "New Service");
    await user.type(screen.getByLabelText("Description"), "Synthetic");
    await user.click(screen.getByRole("button", { name: "Create Service" }));

    await waitFor(() => expect(onSubmit).toHaveBeenCalledTimes(1));
    // Sent as null, not left out (Q-116).
    expect(onSubmit.mock.calls[0][0].departmentId).toBeNull();
    expect(onSubmit.mock.calls[0][0]).toEqual({ name: "New Service", description: "Synthetic", departmentId: null });
  });
});

const serviceSentUnchanged = { id: 5, name: "Test Service", description: "Before", departmentId: 2 };

async function replaceText(user: ReturnType<typeof renderWithStore>["user"], label: string, text: string) {
  await user.clear(screen.getByLabelText(label));
  await user.click(screen.getByLabelText(label));
  if (text) await user.paste(text);
}

// RISK_REGISTER Q-137 (2026-12-09): the description is optional, and empty or only spaces is sent as null. The limits
// are the API's (ServiceDto.cs).
describe("ServiceForm optional description and limits @R-059 @R-061", () => {
  it("ServiceCreate_NoDescription_SendsDescriptionNull @R-106", async () => {
    const onSubmit = vi.fn();
    const { user } = renderWithStore(<ServiceForm onSubmit={onSubmit} />);

    await user.type(screen.getByLabelText("Name"), "New Service");
    await user.click(screen.getByRole("button", { name: "Create Service" }));

    await waitFor(() => expect(onSubmit, `field errors: ${fieldErrors()}`).toHaveBeenCalledTimes(1));
    expect(onSubmit.mock.calls[0][0]).toEqual({ name: "New Service", description: null, departmentId: null });
  });

  const blankDescriptions = [
    { what: "cleared", typed: "" },
    { what: "only spaces", typed: "   " },
  ];
  it.each(blankDescriptions)("ServiceEdit_DescriptionBlank_SendsNull @R-106: $what", async ({ typed }) => {
    const onSubmit = vi.fn();
    const { user } = renderWithStore(<ServiceForm service={stored} onSubmit={onSubmit} />);
    expect(screen.getByLabelText("Description")).toHaveValue("Before"); // there is a description to clear

    await replaceText(user, "Description", typed);
    await user.click(screen.getByRole("button", { name: "Update Service" }));

    await waitFor(() => expect(onSubmit, `field errors: ${fieldErrors()}`).toHaveBeenCalledTimes(1));
    expect(onSubmit.mock.calls[0][0]).toEqual({ id: 5, name: "Test Service", description: null, departmentId: 2 });
  });

  it("ServiceEdit_StoredWithoutDescription_KeepsItEmpty @R-106", async () => {
    const onSubmit = vi.fn();
    const { user } = renderWithStore(
      <ServiceForm
        service={{ id: 6, name: "Test Service Bare", description: null, departmentId: 2 }}
        onSubmit={onSubmit}
      />,
    );

    await replaceText(user, "Name", "Test Service Renamed");
    await user.click(screen.getByRole("button", { name: "Update Service" }));

    await waitFor(() => expect(onSubmit, `field errors: ${fieldErrors()}`).toHaveBeenCalledTimes(1));
    expect(onSubmit.mock.calls[0][0]).toEqual({
      id: 6,
      name: "Test Service Renamed",
      description: null,
      departmentId: 2,
    });
  });

  const serviceFieldsOutsideTheRule = [
    { label: "Name", what: "empty", typed: "", message: "Please enter the service name" },
    { label: "Name", what: "only spaces", typed: "   ", message: "Please enter the service name" },
    {
      label: "Name",
      what: "201 characters",
      typed: "a".repeat(201),
      message: "The service name can have at most 200 characters",
    },
    {
      label: "Description",
      what: "1001 characters",
      typed: "a".repeat(1001),
      message: "The description can have at most 1000 characters",
    },
  ];
  it.each(serviceFieldsOutsideTheRule)(
    "ServiceSave_FieldOutsideTheApiRule_IsRefusedAtTheField: $label $what",
    async ({ label, typed, message }) => {
      const onSubmit = vi.fn();
      const { user } = renderWithStore(<ServiceForm service={stored} onSubmit={onSubmit} />);

      await replaceText(user, label, typed);
      await user.click(screen.getByRole("button", { name: "Update Service" }));

      await waitFor(() => expect(screen.getByLabelText(label)).toHaveAccessibleDescription(message));
      expect(onSubmit).not.toHaveBeenCalled(); // positive control: ServiceSave_TextAtTheApiLimit_IsSent
    },
  );

  const serviceTextAtTheLimit = [
    { label: "Name", field: "name", length: 200 },
    { label: "Description", field: "description", length: 1000 },
  ];
  it.each(serviceTextAtTheLimit)("ServiceSave_TextAtTheApiLimit_IsSent: $label", async ({ label, field, length }) => {
    const onSubmit = vi.fn();
    const { user } = renderWithStore(<ServiceForm service={stored} onSubmit={onSubmit} />);
    const text = "a".repeat(length);

    await replaceText(user, label, text);
    await user.click(screen.getByRole("button", { name: "Update Service" }));

    await waitFor(() => expect(onSubmit, `field errors: ${fieldErrors()}`).toHaveBeenCalledTimes(1));
    expect(onSubmit.mock.calls[0][0]).toEqual({ ...serviceSentUnchanged, [field]: text });
  });
});
