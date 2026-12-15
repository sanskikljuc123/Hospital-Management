import { describe, expect, it } from "vitest";
import { act, screen, waitFor, within } from "@testing-library/react";
import { HttpResponse, http } from "msw";
import { API, server } from "../../test/server";
import { fieldErrors, inBrowserTimeZone, renderWithStore } from "../../test/render";
import { choose, fixClock, problem, recordRequests, trackDispatches, type User } from "../../test/appointmentTestKit";
import { actionNames } from "../../test/medicalRecordTestKit";
import {
  answerNurses,
  answerNurseWrites,
  cells,
  confirm,
  departmentsLoaded,
  findNurseRow,
  heldAnswer,
  nurse,
  pickerOptions,
  tableIsLoading,
  typeInto,
} from "../../test/nurseTestKit";
import Nurse from "./Nurse";
import { ASSIGN_DEPARTMENTS_FAILED } from "./AssignmentForm";

// The Nurses page (BUSINESS_FLOWS F-17.15 … F-17.20; product decisions Q-A … Q-D of 2026-12-14). Literals (rule 2):
// the page's texts and the API's messages (NurseService.cs EndNotInFuture, EndTooLate, AlreadyAssigned,
// NoActiveAssignment).
const UNKNOWN = "Unknown department";
const END_CONFIRM = "End this assignment? The nurse loses access to that department's patients now.";
const NO_ACTIVE = "The nurse has no active assignment";
const FUTURE = "An assignment must end in the future";
const TOO_LATE = "An assignment ends at most 14 days after it starts";
const BROWN_ASSIGNED = {
  firstName: "Anna",
  lastName: "Brown",
  assignedDepartmentId: 2,
  assignmentEndsAt: "2027-03-05T16:30:00Z",
};
// The contact fields the create tests type, and what nurse(5) stores (nurseTestKit).
const CONTACT = { email: "valid.nurse@hospital.test", employeeNumber: "TEST-N0099" };
const STORED_5 = { email: "nurse.5@hospital.test", employeeNumber: "TEST-N5" };
const fillContact = async (user: User) => {
  await user.type(screen.getByLabelText("Email"), CONTACT.email);
  await user.type(screen.getByLabelText("Employee number"), CONTACT.employeeNumber);
};
const saved = (id: number, over: Parameters<typeof nurse>[1] = {}) => HttpResponse.json(nurse(id, over));

const openAssign = async (user: User, lastName: string) => {
  await user.click(within(await findNurseRow(lastName)).getByRole("button", { name: "Assign" }));
  await departmentsLoaded();
};

describe("the nurse list shows what the API holds @R-065 @R-125 @R-064", () => {
  const nursesPageListKeepsTheApiOrderAndShowsDepartmentsAndTheLocalEndRows = [
    { timeZone: "Europe/Sarajevo", brown: "2027-03-05 17:30", clark: "2027-03-04 13:00" },
    { timeZone: "America/New_York", brown: "2027-03-05 11:30", clark: "2027-03-04 07:00" },
  ];

  it.each(nursesPageListKeepsTheApiOrderAndShowsDepartmentsAndTheLocalEndRows)(
    "NursesPage_List_KeepsTheApiOrderAndShowsDepartmentsAndTheLocalEnd ($timeZone)",
    async ({ timeZone, brown, clark }) => {
      await inBrowserTimeZone(timeZone, async () => {
        answerNurses({
          lists: [
            [
              nurse(5, { firstName: "Zara", lastName: "Adams", departmentId: 1 }),
              nurse(3, { ...BROWN_ASSIGNED, departmentId: null }),
              // Department 7 was deleted: unknown at home, and the still active assignment lost its department.
              nurse(9, {
                firstName: "Mia",
                lastName: "Clark",
                departmentId: 7,
                assignmentEndsAt: "2027-03-04T12:00:00Z",
              }),
            ],
          ],
        });
        renderWithStore(<Nurse />);
        await waitFor(() => expect(screen.getAllByRole("cell", { name: "Test Department A" })).toHaveLength(1));

        expect(screen.getAllByRole("row").slice(1).map(cells)).toEqual([
          ["Zara", "Adams", "Test Department A", "", ""],
          ["Anna", "Brown", "No department", "Test Department B", brown],
          ["Mia", "Clark", UNKNOWN, UNKNOWN, clark],
        ]);
      });
    },
  );

  it("NursesPage_ListOnItsWay_ShowsTheTableBusyUntilItArrives", async () => {
    const list = heldAnswer(() => HttpResponse.json([nurse(5, { lastName: "Adams" })]));
    answerNurses({ lists: [list.held] });
    renderWithStore(<Nurse />);

    await waitFor(() => expect(tableIsLoading()).toBe(true));
    await act(async () => list.release());

    expect(cells(await findNurseRow("Adams"))[1]).toBe("Adams");
    expect(tableIsLoading()).toBe(false);
  });

  it("NursesPage_ElevenNurses_ShowsEveryRowOnOnePage", async () => {
    // One more than antd's default page of 10: the list is not paged.
    answerNurses({ lists: [Array.from({ length: 11 }, (_, i) => nurse(i + 1, { lastName: `Row${i + 1}` }))] });
    renderWithStore(<Nurse />);

    expect(cells(await findNurseRow("Row11"))[1]).toBe("Row11");
    expect(
      screen
        .getAllByRole("row")
        .slice(1)
        .map((row) => cells(row)[1]),
    ).toEqual(Array.from({ length: 11 }, (_, i) => `Row${i + 1}`));
  });

  it("NursesPage_ListFails_ShowsTheReasonInsteadOfAnEmptyTable", async () => {
    answerNurses({ lists: [() => problem(500, "Internal Server Error", "Synthetic failure")] });
    renderWithStore(<Nurse />);

    const alert = await screen.findByRole("alert");
    expect(alert).toHaveTextContent("The nurses could not be loaded.");
    expect(alert).toHaveTextContent("Synthetic failure");
    expect(screen.queryByRole("table")).toBeNull();
  });

  const nursesPageRowActionsFollowTheAssignmentRows = [
    { what: "no assignment", over: {}, actions: ["Edit", "Assign"] },
    { what: "an active assignment", over: BROWN_ASSIGNED, actions: ["Edit", "End assignment"] },
    {
      what: "an active assignment to a deleted department",
      over: { ...BROWN_ASSIGNED, assignedDepartmentId: null },
      actions: ["Edit", "End assignment"],
    },
  ];

  it.each(nursesPageRowActionsFollowTheAssignmentRows)(
    "NursesPage_RowActions_FollowTheAssignment ($what)",
    async ({ over, actions }) => {
      answerNurses({ lists: [[nurse(3, { lastName: "Brown", ...over })]] });
      renderWithStore(<Nurse />);

      expect(actionNames(await findNurseRow("Brown"))).toEqual(actions);
      // No nurse is ever deleted: the API has no DELETE (AC-13).
      expect(screen.queryByRole("button", { name: /Delete/ })).toBeNull();
    },
  );
});

describe("a nurse is created and edited with exactly what the API takes @R-059 @R-061 @R-062", () => {
  const createNurseSendsExactlyTheSaveBodyAndShowsTheRowRows = [
    {
      what: "with a department",
      pick: (user: User) => choose(user, "Department", "Test Department A"),
      departmentId: 1,
      shown: "Test Department A",
    },
    { what: "without a department", pick: async () => {}, departmentId: null, shown: "No department" },
  ];

  it.each(createNurseSendsExactlyTheSaveBodyAndShowsTheRowRows)(
    "CreateNurse_SendsExactlyTheSaveBodyAndShowsTheRow ($what)",
    async ({ pick, departmentId, shown }) => {
      answerNurses({ lists: [[]] });
      const sent = answerNurseWrites({
        create: () =>
          HttpResponse.json(nurse(12, { firstName: "New", lastName: "Hire", departmentId }), { status: 201 }),
      });
      const { user } = renderWithStore(<Nurse />);
      await user.click(await screen.findByRole("button", { name: "Add a new nurse" }));
      expect(within(screen.getByRole("dialog")).getByText("Create a nurse")).toBeInTheDocument();
      await departmentsLoaded();
      await user.type(screen.getByLabelText("First name"), "New");
      await user.type(screen.getByLabelText("Last name"), "Hire");
      await user.type(screen.getByLabelText("Email"), "new.hire@hospital.test");
      await user.type(screen.getByLabelText("Employee number"), "TEST-N0012");
      await pick(user);
      await user.click(screen.getByRole("button", { name: "Create" }));

      expect(await screen.findByText("Nurse created")).toBeInTheDocument();
      expect(screen.queryByRole("dialog")).toBeNull();
      expect(sent).toEqual([
        {
          request: "POST /api/Nurse",
          body: {
            firstName: "New",
            lastName: "Hire",
            departmentId,
            email: "new.hire@hospital.test",
            employeeNumber: "TEST-N0012",
          },
        },
      ]);
      expect(screen.queryByLabelText("First name")).toBeNull();
      expect(cells(await findNurseRow("Hire"))).toEqual(["New", "Hire", shown, "", ""]);
    },
  );

  const nurseSaveNameOutsideTheApiRuleIsRefusedAtTheFieldRows = [
    { label: "First name", what: "empty", text: "", message: "Please enter the nurse's first name" },
    { label: "First name", what: "only spaces", text: "   ", message: "Please enter the nurse's first name" },
    {
      label: "First name",
      what: "101 characters",
      text: "a".repeat(101),
      message: "The first name can have at most 100 characters",
    },
    { label: "Last name", what: "empty", text: "", message: "Please enter the nurse's last name" },
    { label: "Last name", what: "only spaces", text: "   ", message: "Please enter the nurse's last name" },
    {
      label: "Last name",
      what: "101 characters",
      text: "a".repeat(101),
      message: "The last name can have at most 100 characters",
    },
  ];

  it.each(nurseSaveNameOutsideTheApiRuleIsRefusedAtTheFieldRows)(
    "NurseSave_NameOutsideTheApiRule_IsRefusedAtTheField ($label $what)",
    async ({ label, text, message }) => {
      answerNurses({ lists: [[]] });
      const sent = answerNurseWrites({ create: () => HttpResponse.json(nurse(12), { status: 201 }) });
      const { user } = renderWithStore(<Nurse />);
      await user.click(await screen.findByRole("button", { name: "Add a new nurse" }));
      await user.type(screen.getByLabelText(label === "First name" ? "Last name" : "First name"), "Valid");
      await fillContact(user);
      await typeInto(user, label, text);
      await user.click(screen.getByRole("button", { name: "Create" }));

      await waitFor(() => expect(screen.getByLabelText(label)).toHaveAccessibleDescription(message));
      expect(sent).toEqual([]);
    },
  );

  const nurseSaveNameAtTheApiLimitIsSentRows = [
    {
      label: "First name",
      other: "Last name",
      body: { firstName: "a".repeat(100), lastName: "Valid", departmentId: null, ...CONTACT },
    },
    {
      label: "Last name",
      other: "First name",
      body: { firstName: "Valid", lastName: "a".repeat(100), departmentId: null, ...CONTACT },
    },
  ];

  it.each(nurseSaveNameAtTheApiLimitIsSentRows)(
    "NurseSave_NameAtTheApiLimit_IsSent ($label)",
    async ({ label, other, body }) => {
      answerNurses({ lists: [[]] });
      const sent = answerNurseWrites({ create: () => HttpResponse.json(nurse(12), { status: 201 }) });
      const { user } = renderWithStore(<Nurse />);
      await user.click(await screen.findByRole("button", { name: "Add a new nurse" }));
      await departmentsLoaded();
      await user.type(screen.getByLabelText(other), "Valid");
      await fillContact(user);
      await user.type(screen.getByLabelText(label), "a".repeat(100));
      await user.click(screen.getByRole("button", { name: "Create" }));

      await waitFor(() =>
        expect(sent, `field errors: ${fieldErrors()}`).toEqual([{ request: "POST /api/Nurse", body }]),
      );
    },
  );

  it("EditNurse_ReloadsTheNurseFirst_SendsTheStoredValuesUnchanged", async () => {
    const requests = recordRequests();
    answerNurses({
      lists: [[nurse(5, { firstName: "Zara", lastName: "Adams", departmentId: 1 }), nurse(6, { lastName: "Baker" })]],
      // Another admin changed her since the list was loaded.
      byId: () => saved(5, { firstName: "Zara", lastName: "Adams-Moved", departmentId: 2 }),
    });
    const sent = answerNurseWrites({
      save: () => saved(5, { firstName: "Zara", lastName: "Adams-Moved", departmentId: 2 }),
    });
    const { user } = renderWithStore(<Nurse />);
    await user.click(within(await findNurseRow("Adams")).getByRole("button", { name: "Edit" }));
    expect(await screen.findByDisplayValue("Adams-Moved")).toBeInTheDocument();
    expect(within(screen.getByRole("dialog")).getByText("Edit nurse")).toBeInTheDocument();
    await departmentsLoaded();
    await user.click(screen.getByRole("button", { name: "Save" }));

    expect(await screen.findByText("Nurse saved")).toBeInTheDocument();
    expect(requests.filter((request) => request === "GET /api/Nurse/5")).toEqual(["GET /api/Nurse/5"]);
    expect(sent).toEqual([
      {
        request: "PUT /api/Nurse/5",
        body: { firstName: "Zara", lastName: "Adams-Moved", departmentId: 2, ...STORED_5 },
      },
    ]);
    // The drawer closes, and only the saved nurse's row takes the answer.
    expect(screen.queryByRole("dialog")).toBeNull();
    expect(cells(await findNurseRow("Adams-Moved")).slice(0, 3)).toEqual(["Zara", "Adams-Moved", "Test Department B"]);
    expect(cells(await findNurseRow("Baker")).slice(0, 3)).toEqual(["Test", "Baker", "Test Department A"]);
  });

  it("NurseDrawer_ClosedWithoutSaving_SendsNothing", async () => {
    answerNurses({ lists: [[]] });
    const sent = answerNurseWrites({});
    const { user } = renderWithStore(<Nurse />);
    await user.click(await screen.findByRole("button", { name: "Add a new nurse" }));
    await user.type(screen.getByLabelText("First name"), "Never");

    await user.click(within(screen.getByRole("dialog")).getByRole("button", { name: "Close" }));

    expect(screen.queryByRole("dialog")).toBeNull();
    expect(sent).toEqual([]);
  });

  it("CreateNurse_WhileTheApiSaves_ShowsTheButtonBusy", async () => {
    answerNurses({ lists: [[]] });
    const answer = heldAnswer(() => HttpResponse.json(nurse(12, { lastName: "Hire" }), { status: 201 }));
    const sent = answerNurseWrites({ create: answer.held });
    const { user } = renderWithStore(<Nurse />);
    await user.click(await screen.findByRole("button", { name: "Add a new nurse" }));
    await user.type(screen.getByLabelText("First name"), "New");
    await user.type(screen.getByLabelText("Last name"), "Hire");
    await fillContact(user);
    const create = screen.getByRole("button", { name: "Create" });
    await user.click(create);

    await waitFor(() => expect(create).toHaveClass("ant-btn-loading")); // antd ignores clicks while it loads
    await act(async () => answer.release());

    expect(await screen.findByText("Nurse created")).toBeInTheDocument();
    expect(sent.map((write) => write.request)).toEqual(["POST /api/Nurse"]);
  });

  it("EditNurse_DepartmentCleared_SendsNull", async () => {
    answerNurses({ lists: [[nurse(5, { lastName: "Adams" })]], byId: () => saved(5, { lastName: "Adams" }) });
    const sent = answerNurseWrites({ save: () => saved(5, { lastName: "Adams", departmentId: null }) });
    const { user } = renderWithStore(<Nurse />);
    await user.click(within(await findNurseRow("Adams")).getByRole("button", { name: "Edit" }));
    await departmentsLoaded();
    const drawer = screen.getByRole("dialog");
    expect(within(drawer).getByTitle("Test Department A")).toBeInTheDocument();
    await user.click(drawer.querySelector<HTMLElement>(".ant-select-clear")!);
    await user.click(screen.getByRole("button", { name: "Save" }));

    expect(await screen.findByText("Nurse saved")).toBeInTheDocument();
    expect(sent).toEqual([
      { request: "PUT /api/Nurse/5", body: { firstName: "Test", lastName: "Adams", departmentId: null, ...STORED_5 } },
    ]);
  });

  it("EditNurse_DepartmentListFailed_LocksThePickerAndSendsTheStoredId", async () => {
    server.use(http.get(`${API}/Department`, () => new HttpResponse(null, { status: 403 })));
    answerNurses({ lists: [[nurse(5, { lastName: "Adams" })]], byId: () => saved(5, { lastName: "Adams" }) });
    const sent = answerNurseWrites({ save: () => saved(5, { lastName: "Adams" }) });
    const { user } = renderWithStore(<Nurse />);
    expect(cells(await findNurseRow("Adams"))[2]).toBe("Department unavailable");
    await user.click(within(await findNurseRow("Adams")).getByRole("button", { name: "Edit" }));

    expect(
      await screen.findByText("Departments could not be loaded. The department is kept as it is."),
    ).toBeInTheDocument();
    expect(screen.getByLabelText("Department")).toBeDisabled();
    await user.click(screen.getByRole("button", { name: "Save" }));

    expect(await screen.findByText("Nurse saved")).toBeInTheDocument();
    expect(sent).toEqual([
      { request: "PUT /api/Nurse/5", body: { firstName: "Test", lastName: "Adams", departmentId: 1, ...STORED_5 } },
    ]);
  });

  const saveNurseRefusedShowsTheReasonKeepsTheDrawerAndTheRowRows = [
    { status: 400, title: "Bad Request", detail: "Department with ID 7 not found", stored: 7 },
    { status: 404, title: "Not Found", detail: "Nurse with ID 5 not found", stored: 1 },
  ];

  it.each(saveNurseRefusedShowsTheReasonKeepsTheDrawerAndTheRowRows)(
    "SaveNurse_Refused_ShowsTheReasonKeepsTheDrawerAndTheRow ($status)",
    async ({ status, title, detail, stored }) => {
      answerNurses({
        lists: [[nurse(5, { lastName: "Adams", departmentId: stored })]],
        byId: () => saved(5, { lastName: "Adams", departmentId: stored }),
      });
      const sent = answerNurseWrites({ save: () => problem(status, title, detail) });
      const { user } = renderWithStore(<Nurse />);
      await user.click(within(await findNurseRow("Adams")).getByRole("button", { name: "Edit" }));
      await departmentsLoaded();
      await user.clear(screen.getByLabelText("Last name"));
      await user.type(screen.getByLabelText("Last name"), "Changed");
      await user.click(screen.getByRole("button", { name: "Save" }));

      expect(await screen.findByText(detail)).toBeInTheDocument();
      expect(screen.getByRole("button", { name: "Save" })).toBeInTheDocument();
      expect(screen.getByLabelText("Last name")).toHaveValue("Changed");
      expect(cells(await findNurseRow("Adams"))[1]).toBe("Adams");
      expect(sent).toEqual([
        {
          request: "PUT /api/Nurse/5",
          body: { firstName: "Test", lastName: "Changed", departmentId: stored, ...STORED_5 },
        },
      ]);
    },
  );

  it("EditNurse_ReloadFails_ShowsTheReasonAndOpensNoForm", async () => {
    answerNurses({
      lists: [[nurse(5, { lastName: "Adams" })]],
      byId: () => problem(404, "Not Found", "Nurse with ID 5 not found"),
    });
    const sent = answerNurseWrites({ save: () => saved(5) });
    const settled = trackDispatches();
    const { user } = renderWithStore(<Nurse />);
    await user.click(within(await findNurseRow("Adams")).getByRole("button", { name: "Edit" }));

    expect(await screen.findByText("Nurse with ID 5 not found")).toBeInTheDocument();
    await settled();
    // Positive control: EditNurse_ReloadsTheNurseFirst finds the form the same way (rule 4).
    expect(screen.queryByLabelText("First name"), "the edit form opened without the stored nurse").toBeNull();
    expect(sent).toEqual([]);
  });
});

describe("an assignment is sent as the moment the admin chose @R-124 @R-109", () => {
  const assignNursePickerOffersEveryDepartmentExceptHomeRows = [
    { what: "a nurse of department A", departmentId: 1, options: ["Test Department B"] },
    { what: "a nurse without a department", departmentId: null, options: ["Test Department A", "Test Department B"] },
  ];

  it.each(assignNursePickerOffersEveryDepartmentExceptHomeRows)(
    "AssignNurse_PickerOffersEveryDepartmentExceptHome ($what)",
    async ({ departmentId, options }) => {
      answerNurses({ lists: [[nurse(5, { lastName: "Adams", departmentId })]] });
      const { user } = renderWithStore(<Nurse />);
      await openAssign(user, "Adams");

      // No end is pre-filled (Q-A).
      expect(screen.getByLabelText("Ends on")).toHaveValue("");
      expect(screen.getByLabelText("Ends at")).toHaveValue("");
      await user.click(screen.getByLabelText("Department"));
      await waitFor(() => expect(pickerOptions()).toEqual(options));
    },
  );

  const assignNurseChosenEndIsSentWithTheOffsetOfThatMomentAndShownRows = [
    {
      timeZone: "Europe/Sarajevo",
      now: "2027-03-01T08:00:00Z",
      date: "2027-03-05",
      time: "17:30",
      endsAt: "2027-03-05T17:30:00+01:00",
      stored: "2027-03-05T16:30:00Z",
      shown: "2027-03-05 17:30",
    },
    {
      timeZone: "Europe/Sarajevo",
      now: "2027-03-20T08:00:00Z",
      date: "2027-04-02",
      time: "18:00",
      endsAt: "2027-04-02T18:00:00+02:00",
      stored: "2027-04-02T16:00:00Z",
      shown: "2027-04-02 18:00",
    },
    {
      timeZone: "America/New_York",
      now: "2027-03-10T15:00:00Z",
      date: "2027-03-20",
      time: "09:00",
      endsAt: "2027-03-20T09:00:00-04:00",
      stored: "2027-03-20T13:00:00Z",
      shown: "2027-03-20 09:00",
    },
  ];

  it.each(assignNurseChosenEndIsSentWithTheOffsetOfThatMomentAndShownRows)(
    "AssignNurse_ChosenEnd_IsSentWithTheOffsetOfThatMomentAndShown ($timeZone $date $time)",
    async ({ timeZone, now, date, time, endsAt, stored, shown }) => {
      await inBrowserTimeZone(timeZone, async () => {
        fixClock(now);
        answerNurses({ lists: [[nurse(5, { lastName: "Adams" }), nurse(6, { lastName: "Baker" })]] });
        const sent = answerNurseWrites({
          assign: () =>
            HttpResponse.json({ id: 900, nurseId: 5, departmentId: 2, startsAt: now, endsAt: stored }, { status: 201 }),
        });
        const { user } = renderWithStore(<Nurse />);
        await openAssign(user, "Adams");
        expect(within(screen.getByRole("dialog")).getByText("Assign to another department")).toBeInTheDocument();
        await choose(user, "Department", "Test Department B");
        await user.type(screen.getByLabelText("Ends on"), date);
        await user.type(screen.getByLabelText("Ends at"), time);
        await user.click(screen.getByRole("button", { name: "Assign to department" }));

        expect(await screen.findByText("Nurse assigned")).toBeInTheDocument();
        expect(sent).toEqual([{ request: "POST /api/Nurse/5/assignment", body: { departmentId: 2, endsAt } }]);
        expect(screen.queryByRole("dialog")).toBeNull();
        const row = await findNurseRow("Adams");
        expect(cells(row).slice(3)).toEqual(["Test Department B", shown]);
        expect(actionNames(row)).toEqual(["Edit", "End assignment"]);
        // Only the assigned nurse takes the answer.
        expect(cells(await findNurseRow("Baker")).slice(3)).toEqual(["", ""]);
      });
    },
  );

  const assignNurseEndOutsideTheWindowOrMissingIsRefusedAtTheFieldAndSendsNothingRows = [
    {
      what: "end exactly now",
      field: "Ends at",
      date: "2027-03-01",
      time: "09:00",
      message: FUTURE,
      pick: (user: User) => choose(user, "Department", "Test Department B"),
    },
    {
      what: "end one minute past 14 × 24 hours",
      field: "Ends at",
      date: "2027-03-15",
      time: "09:01",
      message: TOO_LATE,
      pick: (user: User) => choose(user, "Department", "Test Department B"),
    },
    {
      what: "no end date",
      field: "Ends on",
      date: "",
      time: "10:00",
      message: "Please enter the end date",
      pick: (user: User) => choose(user, "Department", "Test Department B"),
    },
    {
      what: "no end time",
      field: "Ends at",
      date: "2027-03-05",
      time: "",
      message: "Please enter the end time",
      pick: (user: User) => choose(user, "Department", "Test Department B"),
    },
    {
      what: "no department",
      field: "Department",
      date: "2027-03-05",
      time: "10:00",
      message: "Please choose the department",
      pick: async () => {},
    },
  ];

  it.each(assignNurseEndOutsideTheWindowOrMissingIsRefusedAtTheFieldAndSendsNothingRows)(
    "AssignNurse_EndOutsideTheWindowOrMissing_IsRefusedAtTheFieldAndSendsNothing ($what)",
    async ({ field, date, time, message, pick }) => {
      await inBrowserTimeZone("Europe/Sarajevo", async () => {
        fixClock();
        answerNurses({ lists: [[nurse(5, { lastName: "Adams" })]] });
        const sent = answerNurseWrites({ assign: () => HttpResponse.json({}, { status: 201 }) });
        const { user } = renderWithStore(<Nurse />);
        await openAssign(user, "Adams");
        await pick(user);
        await typeInto(user, "Ends on", date);
        await typeInto(user, "Ends at", time);
        await user.click(screen.getByRole("button", { name: "Assign to department" }));

        await waitFor(() => expect(screen.getByLabelText(field)).toHaveAccessibleDescription(message));
        expect(sent).toEqual([]);
      });
    },
  );

  const assignNurseRefusedByTheApiShowsTheReasonAndKeepsTheRowRows = [
    {
      status: 409,
      title: "Conflict",
      detail: "The nurse already has an active assignment; end it before making a new one",
    },
    { status: 400, title: "Bad Request", detail: TOO_LATE },
    { status: 400, title: "Bad Request", detail: "Department with ID 2 not found" },
    { status: 404, title: "Not Found", detail: "Nurse with ID 5 not found" },
  ];

  it.each(assignNurseRefusedByTheApiShowsTheReasonAndKeepsTheRowRows)(
    "AssignNurse_RefusedByTheApi_ShowsTheReasonAndKeepsTheRow ($status $detail)",
    async ({ status, title, detail }) => {
      await inBrowserTimeZone("Europe/Sarajevo", async () => {
        fixClock();
        answerNurses({ lists: [[nurse(5, { lastName: "Adams" })]] });
        const sent = answerNurseWrites({ assign: () => problem(status, title, detail) });
        const { user } = renderWithStore(<Nurse />);
        await openAssign(user, "Adams");
        await choose(user, "Department", "Test Department B");
        await user.type(screen.getByLabelText("Ends on"), "2027-03-05");
        await user.type(screen.getByLabelText("Ends at"), "17:30");
        await user.click(screen.getByRole("button", { name: "Assign to department" }));

        expect(await screen.findByText(detail)).toBeInTheDocument();
        expect(screen.getByRole("button", { name: "Assign to department" })).toBeInTheDocument();
        const row = await findNurseRow("Adams");
        expect(cells(row).slice(3)).toEqual(["", ""]);
        expect(actionNames(row)).toEqual(["Edit", "Assign"]);
        expect(sent).toEqual([
          { request: "POST /api/Nurse/5/assignment", body: { departmentId: 2, endsAt: "2027-03-05T17:30:00+01:00" } },
        ]);
      });
    },
  );
});

describe("an assignment is ended only after confirmation, and a stale one is refreshed @R-109 @R-125", () => {
  it("AssignNurse_DepartmentListFailed_SaysSoAndLocksThePicker", async () => {
    server.use(http.get(`${API}/Department`, () => new HttpResponse(null, { status: 403 })));
    answerNurses({ lists: [[nurse(5, { lastName: "Adams" })]] });
    const sent = answerNurseWrites({});
    const { user } = renderWithStore(<Nurse />);
    await user.click(within(await findNurseRow("Adams")).getByRole("button", { name: "Assign" }));

    expect(await screen.findByText(ASSIGN_DEPARTMENTS_FAILED)).toBeInTheDocument();
    expect(screen.getByLabelText("Department")).toBeDisabled();
    expect(sent).toEqual([]);
  });

  it("AssignNurse_WhileTheApiSaves_ShowsTheButtonBusy", async () => {
    fixClock("2027-03-01T08:00:00Z");
    answerNurses({ lists: [[nurse(5, { lastName: "Adams" })]] });
    const answer = heldAnswer(() =>
      HttpResponse.json(
        { id: 900, nurseId: 5, departmentId: 2, startsAt: "2027-03-01T08:00:00Z", endsAt: "2027-03-05T16:30:00Z" },
        { status: 201 },
      ),
    );
    const sent = answerNurseWrites({ assign: answer.held });
    const { user } = renderWithStore(<Nurse />);
    await openAssign(user, "Adams");
    await choose(user, "Department", "Test Department B");
    await user.type(screen.getByLabelText("Ends on"), "2027-03-05");
    await user.type(screen.getByLabelText("Ends at"), "17:30");
    const assign = screen.getByRole("button", { name: "Assign to department" });
    await user.click(assign);

    await waitFor(() => expect(assign).toHaveClass("ant-btn-loading")); // antd ignores clicks while it loads
    await act(async () => answer.release());

    expect(await screen.findByText("Nurse assigned")).toBeInTheDocument();
    expect(sent.map((write) => write.request)).toEqual(["POST /api/Nurse/5/assignment"]);
  });

  it("EndAssignment_Confirmed_SendsDeleteAndShowsNoAssignment", async () => {
    await inBrowserTimeZone("Europe/Sarajevo", async () => {
      answerNurses({
        lists: [
          [
            nurse(3, BROWN_ASSIGNED),
            nurse(4, { lastName: "Clark", assignedDepartmentId: 2, assignmentEndsAt: "2027-03-06T16:30:00Z" }),
          ],
        ],
      });
      const sent = answerNurseWrites({ end: () => new HttpResponse(null, { status: 204 }) });
      const { user } = renderWithStore(<Nurse />);
      await user.click(within(await findNurseRow("Brown")).getByRole("button", { name: "End assignment" }));
      expect(await screen.findByText(END_CONFIRM)).toBeInTheDocument();
      await confirm(user, "End assignment");

      expect(await screen.findByText("Assignment ended")).toBeInTheDocument();
      expect(sent).toEqual([{ request: "DELETE /api/Nurse/3/assignment" }]);
      const brown = await findNurseRow("Brown");
      expect(cells(brown).slice(3)).toEqual(["", ""]);
      // She can be assigned again at once (Q-E).
      expect(actionNames(brown)).toEqual(["Edit", "Assign"]);
      expect(cells(await findNurseRow("Clark")).slice(3)).toEqual(["Test Department B", "2027-03-06 17:30"]);
    });
  });

  it("EndAssignment_ConfirmationCancelled_SendsNothing", async () => {
    answerNurses({ lists: [[nurse(3, BROWN_ASSIGNED)]] });
    const sent = answerNurseWrites({ end: () => new HttpResponse(null, { status: 204 }) });
    const settled = trackDispatches();
    const { user } = renderWithStore(<Nurse />);
    await user.click(within(await findNurseRow("Brown")).getByRole("button", { name: "End assignment" }));
    expect(await screen.findByText(END_CONFIRM)).toBeInTheDocument();

    await confirm(user, "Cancel");
    await settled();

    // Positive control: EndAssignment_Confirmed_SendsDeleteAndShowsNoAssignment sends the DELETE (rule 4).
    expect(sent, "an assignment was ended without confirmation").toEqual([]);
    expect(actionNames(await findNurseRow("Brown"))).toEqual(["Edit", "End assignment"]);
  });

  it("EndAssignment_AlreadyEnded404_ShowsTheReasonAndReloadsTheList", async () => {
    await inBrowserTimeZone("Europe/Sarajevo", async () => {
      fixClock(); // 2027-03-01T08:00:00Z
      const requests = recordRequests();
      answerNurses({
        lists: [
          // Ended by time at 07:30 UTC: the page shows what the API answered, not the browser clock (Q-F).
          [nurse(3, { ...BROWN_ASSIGNED, assignmentEndsAt: "2027-03-01T07:30:00Z" })],
          [nurse(3, { firstName: "Anna", lastName: "Brown" })],
        ],
      });
      const sent = answerNurseWrites({ end: () => problem(404, "Not Found", NO_ACTIVE) });
      const { user } = renderWithStore(<Nurse />);
      await waitFor(async () =>
        expect(cells(await findNurseRow("Brown")).slice(3)).toEqual(["Test Department B", "2027-03-01 08:30"]),
      );

      await user.click(within(await findNurseRow("Brown")).getByRole("button", { name: "End assignment" }));
      await confirm(user, "End assignment");

      expect(await screen.findByText(NO_ACTIVE)).toBeInTheDocument();
      await waitFor(() =>
        expect(
          requests.filter((request) => request === "GET /api/Nurse"),
          "the list is reloaded once after the 404",
        ).toEqual(["GET /api/Nurse", "GET /api/Nurse"]),
      );
      await waitFor(async () => expect(cells(await findNurseRow("Brown")).slice(3)).toEqual(["", ""]));
      expect(actionNames(await findNurseRow("Brown"))).toEqual(["Edit", "Assign"]);
      expect(sent).toEqual([{ request: "DELETE /api/Nurse/3/assignment" }]);
    });
  });
});

// The admin acts as HR: the profile carries the official email and the employee number, and the nurse's account is
// linked by that email at her first sign-in (Q-146). Literals (rule 2): the page's texts and NurseService.cs's 409s.
describe("a nurse profile carries her email and employee number, and shows its account @R-127 @R-129 @R-112", () => {
  const nursesPageAccountColumnShowsTheLinkedUserNameOrWaitingWithoutAskingTheUserApiRows = [
    { what: "linked", linkedUserName: "emily.carter", shown: "Linked: emily.carter" },
    { what: "waiting", linkedUserName: null, shown: "Waiting for first sign-in" },
  ];

  it.each(nursesPageAccountColumnShowsTheLinkedUserNameOrWaitingWithoutAskingTheUserApiRows)(
    "NursesPage_AccountColumn_ShowsTheLinkedUserNameOrWaiting_WithoutAskingTheUserApi ($what)",
    async ({ linkedUserName, shown }) => {
      const requests = recordRequests();
      answerNurses({ lists: [[nurse(5, { lastName: "Adams", linkedUserName })]] });
      const settled = trackDispatches();
      renderWithStore(<Nurse />);

      const row = await findNurseRow("Adams");
      await settled();
      expect(within(row).getAllByRole("cell")[5]).toHaveTextContent(new RegExp(`^${shown}$`));
      // Positive control: the list was asked for; the account comes with it, not from /api/User.
      expect(requests).toContain("GET /api/Nurse");
      expect(requests.filter((request) => request.startsWith("GET /api/User"))).toEqual([]);
    },
  );

  const nurseSaveEmailOrEmployeeNumberOutsideTheApiRuleIsRefusedAtTheFieldRows = [
    { label: "Email", what: "empty", text: "", message: "Please enter the nurse's email" },
    { label: "Email", what: "only spaces", text: "   ", message: "Please enter the nurse's email" },
    { label: "Email", what: "without an at sign", text: "no-at-sign", message: "Please enter a valid email address" },
    {
      label: "Email",
      what: "321 characters",
      text: `${"a".repeat(64)}@${Array(4).fill("b".repeat(60)).join(".")}.hospitaltest`,
      message: "The email can have at most 320 characters",
    },
    { label: "Employee number", what: "empty", text: "", message: "Please enter the employee number" },
    { label: "Employee number", what: "only spaces", text: "   ", message: "Please enter the employee number" },
    {
      label: "Employee number",
      what: "21 characters",
      text: "N".repeat(21),
      message: "The employee number can have at most 20 characters",
    },
  ];

  it.each(nurseSaveEmailOrEmployeeNumberOutsideTheApiRuleIsRefusedAtTheFieldRows)(
    "NurseSave_EmailOrEmployeeNumberOutsideTheApiRule_IsRefusedAtTheField ($label $what)",
    async ({ label, text, message }) => {
      answerNurses({ lists: [[]] });
      const sent = answerNurseWrites({ create: () => HttpResponse.json(nurse(12), { status: 201 }) });
      const { user } = renderWithStore(<Nurse />);
      await user.click(await screen.findByRole("button", { name: "Add a new nurse" }));
      await user.type(screen.getByLabelText("First name"), "Valid");
      await user.type(screen.getByLabelText("Last name"), "Valid");
      await typeInto(user, "Email", label === "Email" ? text : CONTACT.email);
      await typeInto(user, "Employee number", label === "Employee number" ? text : CONTACT.employeeNumber);
      await user.click(screen.getByRole("button", { name: "Create" }));

      await waitFor(() => expect(screen.getByLabelText(label)).toHaveAccessibleDescription(message));
      expect(sent).toEqual([]);
    },
  );

  const editNurseEmailIsReadOnlyOnlyWhileLinkedAndSentUnchangedRows = [
    { what: "linked", linkedUserName: "emily.carter", readOnly: true },
    { what: "not linked", linkedUserName: null, readOnly: false },
  ];

  it.each(editNurseEmailIsReadOnlyOnlyWhileLinkedAndSentUnchangedRows)(
    "EditNurse_EmailIsReadOnlyOnlyWhileLinked_AndSentUnchanged ($what)",
    async ({ linkedUserName, readOnly }) => {
      answerNurses({
        lists: [[nurse(5, { lastName: "Adams" })]],
        byId: () => saved(5, { lastName: "Adams", linkedUserName }),
      });
      const sent = answerNurseWrites({ save: () => saved(5, { lastName: "Adams", linkedUserName }) });
      const { user } = renderWithStore(<Nurse />);
      await user.click(within(await findNurseRow("Adams")).getByRole("button", { name: "Edit" }));
      await departmentsLoaded();

      expect(screen.getByLabelText("Email").hasAttribute("readonly")).toBe(readOnly);
      await user.click(screen.getByRole("button", { name: "Save" }));

      expect(await screen.findByText("Nurse saved")).toBeInTheDocument();
      expect(sent).toEqual([
        { request: "PUT /api/Nurse/5", body: { firstName: "Test", lastName: "Adams", departmentId: 1, ...STORED_5 } },
      ]);
    },
  );

  const saveNurseApi409ShowsTheReasonAtTheFieldAndKeepsTheFormOpenRows = [
    { what: "an email in use", field: "Email", detail: "An employee with this email already exists." },
    {
      what: "an employee number in use",
      field: "Employee number",
      detail: "An employee with this employee number already exists.",
    },
    {
      what: "a linked nurse's email",
      field: "Email",
      detail: "The email of a nurse who is linked to an account cannot be changed. Remove the link first.",
    },
  ];

  it.each(saveNurseApi409ShowsTheReasonAtTheFieldAndKeepsTheFormOpenRows)(
    "SaveNurse_Api409_ShowsTheReasonAtTheField_AndKeepsTheFormOpen ($what)",
    async ({ field, detail }) => {
      answerNurses({ lists: [[]] });
      const sent = answerNurseWrites({ create: () => problem(409, "Conflict", detail) });
      const { user } = renderWithStore(<Nurse />);
      await user.click(await screen.findByRole("button", { name: "Add a new nurse" }));
      await departmentsLoaded();
      await user.type(screen.getByLabelText("First name"), "Valid");
      await user.type(screen.getByLabelText("Last name"), "Valid");
      await fillContact(user);
      await user.click(screen.getByRole("button", { name: "Create" }));

      await waitFor(() => expect(screen.getByLabelText(field)).toHaveAccessibleDescription(detail));
      expect(screen.getByRole("button", { name: "Create" })).toBeInTheDocument();
      expect(sent).toHaveLength(1);
    },
  );
});
