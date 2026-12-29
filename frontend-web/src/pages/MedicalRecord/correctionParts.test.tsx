import { describe, expect, it, vi } from "vitest";
import { render, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { AddendaList, AddendumForm, CorrectionRequestList, RequestCorrectionForm, outcomeOf } from "./Corrections";
import { addendum, correction } from "../../test/medicalRecordTestKit";
import type { CorrectionRequest } from "../../types/MedicalRecord";

// The parts of the correction workflow on their own (RISK_REGISTER Q-163 … Q-169), for the rules the page tests do not
// reach one by one: the empty addenda list, the text and field rules, the saving state, and which request shows which
// buttons. Expected values are literals from the decisions (assertion rule 2).

/** A promise the test settles, to look at a form while its save is on its way. */
const pending = <T,>() => {
  let settle: (value: T) => void = () => undefined;
  const promise = new Promise<T>((resolve) => {
    settle = resolve;
  });
  return { promise, settle };
};

describe("addenda list @R-146", () => {
  it("AddendaList_NoAddenda_RendersNoList", () => {
    const { container, rerender } = render(<AddendaList addenda={[]} />);
    expect(container.querySelector("ul")).toBeNull();

    rerender(<AddendaList addenda={null} />);
    expect(container.querySelector("ul")).toBeNull();

    // Positive control (rule 4): one addendum gives a list with one item.
    rerender(<AddendaList addenda={[addendum(1, { field: "Notes", text: "Kept" })]} />);
    expect(screen.getAllByRole("listitem").map((item) => item.textContent?.split(" (")[0])).toEqual([
      "Addendum to Notes: Kept",
    ]);
  });
});

describe("text and field rules of the forms @R-150", () => {
  it.each(["", "   "])("RequestCorrection_EmptyOrBlankText_ShowsTheRule_AndSendsNothing (%j)", async (text) => {
    const onSubmit = vi.fn(() => Promise.resolve());
    const user = userEvent.setup();
    render(<RequestCorrectionForm onSubmit={onSubmit} />);
    if (text) await user.type(screen.getByLabelText("What should be corrected?"), text);

    await user.click(screen.getByRole("button", { name: "Send request" }));

    expect(await screen.findByText("Enter the text")).toBeInTheDocument();
    expect(onSubmit).not.toHaveBeenCalled();
  });

  it("AddendumForm_WithoutAField_ShowsTheRule_AndSendsNothing", async () => {
    const onSubmit = vi.fn(() => Promise.resolve(true));
    const user = userEvent.setup();
    render(<AddendumForm editor='Doctor' onSubmit={onSubmit} />);
    await user.type(screen.getByLabelText("Addendum"), "Pulse was 92");

    await user.click(screen.getByRole("button", { name: "Add addendum" }));

    expect(await screen.findByText("Choose the field it corrects")).toBeInTheDocument();
    expect(onSubmit).not.toHaveBeenCalled();
  });
});

describe("saving state of the forms @R-062", () => {
  it("RequestCorrection_WhileSaving_TheButtonIsBusy_ThenFree", async () => {
    const save = pending<void>();
    const onSubmit = vi.fn(() => save.promise);
    const user = userEvent.setup();
    render(<RequestCorrectionForm onSubmit={onSubmit} />);
    await user.type(screen.getByLabelText("What should be corrected?"), "My allergy is missing");
    const button = screen.getByRole("button", { name: "Send request" });

    await user.click(button);

    await waitFor(() => expect(button).toHaveClass("ant-btn-loading"));
    expect(onSubmit).toHaveBeenCalledWith({ text: "My allergy is missing" });
    save.settle();
    await waitFor(() => expect(button).not.toHaveClass("ant-btn-loading"));
  });

  it("AddendumForm_WhileSaving_TheButtonIsBusy_ThenFreeAfterARefusal", async () => {
    const save = pending<boolean>();
    const onSubmit = vi.fn(() => save.promise);
    const user = userEvent.setup();
    render(<AddendumForm editor='Doctor' onSubmit={onSubmit} />);
    await user.click(screen.getByLabelText("Field"));
    await user.click(await screen.findByTitle("Notes"));
    await user.type(screen.getByLabelText("Addendum"), "Recheck in a week");
    const button = screen.getByRole("button", { name: "Add addendum" });

    await user.click(button);

    await waitFor(() => expect(button).toHaveClass("ant-btn-loading"));
    expect(onSubmit).toHaveBeenCalledWith({ field: "Notes", text: "Recheck in a week" });
    save.settle(false); // refused; after a save the lock stays while the dialog closes (Q-214)
    await waitFor(() => expect(button).not.toHaveClass("ant-btn-loading"));
  });
});

describe("correction request list @R-147 @R-149", () => {
  const requests: CorrectionRequest[] = [
    correction(1, { status: "Open", patientName: "Test Patient 31" }),
    correction(2, { status: "Accepted", decidedByDoctorName: "Test Colleague", addendumText: "Corrected" }),
    correction(3, { status: "Refused", decidedByDoctorName: "Test Colleague", refusalReason: "As written" }),
    correction(4, { status: "Withdrawn" }),
  ];
  const all = { onWithdraw: vi.fn(), onAccept: vi.fn(), onRefuse: vi.fn() };
  const buttonsOf = (id: number) =>
    within(screen.getByRole("listitem", { name: `Correction request ${id}` }))
      .queryAllByRole("button")
      .map((button) => button.textContent);
  const itemText = (id: number) => screen.getByRole("listitem", { name: `Correction request ${id}` }).textContent;

  it("outcomeOf_OnlyADecidedRequestHasAnOutcome", () => {
    expect(requests.map(outcomeOf)).toEqual([
      null,
      "Accepted by Test Colleague: Corrected",
      "Refused by Test Colleague: As written",
      null,
    ]);
  });

  it("RequestList_PatientView_WithdrawOnlyOnOpen_NoPatientName_NoAcceptOrRefuse", () => {
    render(<CorrectionRequestList requests={requests} view='patient' {...all} />);

    expect(screen.getByRole("heading").textContent).toBe("My correction requests");
    expect([1, 2, 3, 4].map(buttonsOf)).toEqual([["Withdraw"], [], [], []]);
    expect(itemText(1)).not.toContain("Test Patient 31");
    // Positive control (rule 4): the doctor's view of the same request names the patient.
    render(<CorrectionRequestList requests={requests.slice(0, 1)} view='doctor' {...all} />);
    expect(screen.getAllByRole("listitem", { name: "Correction request 1" })[1].textContent).toContain(
      "Test Patient 31",
    );
  });

  it("RequestList_DoctorView_AcceptAndRefuseOnlyOnOpen_NeverWithdraw", () => {
    render(<CorrectionRequestList requests={requests} view='doctor' {...all} />);

    expect(screen.getByRole("heading").textContent).toBe("Open correction requests");
    expect([1, 2, 3, 4].map(buttonsOf)).toEqual([["Accept", "Refuse"], [], [], []]);
  });

  it("RequestList_WithoutHandlers_ShowsNoButtons", () => {
    render(<CorrectionRequestList requests={requests.slice(0, 1)} view='doctor' />);
    render(<CorrectionRequestList requests={requests.slice(0, 1)} view='patient' />);

    expect(screen.getAllByRole("listitem").map((item) => within(item).queryAllByRole("button").length)).toEqual([0, 0]);
  });

  it("RequestList_Empty_SaysSo", () => {
    render(<CorrectionRequestList requests={[]} view='patient' />);

    expect(screen.getByRole("region", { name: "Correction requests" }).textContent).toBe(
      "My correction requestsNo correction requests.",
    );
  });

  it("RequestList_StatusTagsHaveTheirColours", () => {
    render(<CorrectionRequestList requests={requests} view='patient' />);

    expect(
      [1, 2, 3, 4].map((id) =>
        Array.from(
          within(screen.getByRole("listitem", { name: `Correction request ${id}` })).getByText(requests[id - 1].status)
            .classList,
        ).filter((name) => /^ant-tag-(blue|green|red)$/.test(name)),
      ),
    ).toEqual([["ant-tag-blue"], ["ant-tag-green"], ["ant-tag-red"], []]);
  });
});
