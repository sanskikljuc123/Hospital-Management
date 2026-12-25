import { describe, expect, it, vi } from "vitest";
import { render, screen, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import Doctors from "./Doctor/template/Doctors";
import Patients from "./Patient/template/Patients";
import Services from "./Service/template/Services";

// Edit opens the form with the row it was clicked on. When a table kept only its visible columns, the form never
// got the email or the department, and the API's PUT then cleared them (R-059, UI_TEST_DESIGN D-2, D-3).
const noop = () => {};

async function clickInRow(rowText: string, button: "Edit" | "View") {
  const row = screen.getByRole("row", { name: new RegExp(rowText) });
  await userEvent.setup().click(within(row).getByRole("button", { name: button }));
}

const clickEdit = (rowText: string) => clickInRow(rowText, "Edit");

describe("catalogue tables @R-059", () => {
  it("passes the whole doctor record to Edit, including fields not shown", async () => {
    const doctor = {
      id: 1,
      firstName: "Test",
      lastName: "Doctor",
      birthday: "1980-01-02T00:00:00Z",
      address: "1 Test Street",
      departmentId: 3,
      serviceIds: [1],
    };
    const handleEditDoctor = vi.fn();
    render(
      <Doctors
        doctors={[doctor]}
        status='idle'
        departments={[]}
        departmentsStatus='idle'
        services={[]}
        servicesStatus='idle'
        handleEditDoctor={handleEditDoctor}
        handleFilterChange={noop}
        handleDeleteDoctor={noop}
        handleViewDoctor={noop}
        handleCreateDoctor={noop}
        handleReload={noop}
      />,
    );

    await clickEdit("1 Test Street");

    expect(handleEditDoctor).toHaveBeenCalledWith(doctor);
  });

  it("passes the whole patient record to Edit, including the email", async () => {
    const patient = {
      id: 2,
      firstName: "Test",
      lastName: "Patient",
      dateOfBirth: "1985-05-20",
      phone: "+447700900100",
      email: "test.patient@hospital.test",
      serviceId: 1,
      serviceName: "Test Service A",
    };
    const handleEditPatient = vi.fn();
    render(
      <Patients
        patients={[patient]}
        status='idle'
        handleEditPatient={handleEditPatient}
        handleFilterChange={noop}
        handleDeletePatient={noop}
        handleViewPatient={noop}
        handleCreatePatient={noop}
        handleReload={noop}
      />,
    );

    await clickEdit("Patient");

    expect(handleEditPatient).toHaveBeenCalledWith(patient);
  });

  it("passes the whole service record to Edit, including the department", async () => {
    const service = { id: 3, name: "Test Service", description: "Synthetic", departmentId: 2 };
    const handleEditService = vi.fn();
    render(
      <Services
        services={[service]}
        status='idle'
        departments={[]}
        departmentsStatus='idle'
        handleEditService={handleEditService}
        handleFilterChange={noop}
        handleDeleteService={noop}
        handleViewService={noop}
        handleCreateService={noop}
        handleReload={noop}
      />,
    );

    await clickEdit("Test Service");

    expect(handleEditService).toHaveBeenCalledWith(service);
  });
});

// View opens the details of the row it was clicked on, not of another row: with two rows, the second row's View
// must hand over the second record (R-063, a details drawer showing another record's data).
describe("catalogue tables open the clicked row in View @R-063", () => {
  it("passes the clicked doctor to View", async () => {
    const first = {
      id: 1,
      firstName: "First",
      lastName: "Doctor",
      birthday: "1980-01-02T00:00:00Z",
      address: "1 Test Street",
      departmentId: 3,
      serviceIds: [1],
    };
    const second = {
      id: 2,
      firstName: "Second",
      lastName: "Doctor",
      birthday: "1981-03-04T00:00:00Z",
      address: "2 Test Street",
      departmentId: 4,
      serviceIds: [2],
    };
    const handleViewDoctor = vi.fn();
    render(
      <Doctors
        doctors={[first, second]}
        status='idle'
        departments={[]}
        departmentsStatus='idle'
        services={[]}
        servicesStatus='idle'
        handleEditDoctor={noop}
        handleFilterChange={noop}
        handleDeleteDoctor={noop}
        handleViewDoctor={handleViewDoctor}
        handleCreateDoctor={noop}
        handleReload={noop}
      />,
    );

    await clickInRow("2 Test Street", "View");

    expect(handleViewDoctor).toHaveBeenCalledTimes(1);
    expect(handleViewDoctor).toHaveBeenCalledWith(second);
  });

  it("passes the clicked patient to View", async () => {
    const first = {
      id: 1,
      firstName: "Test",
      lastName: "First Patient",
      dateOfBirth: "1985-05-20",
      phone: "+447700900100",
      email: "first.patient@hospital.test",
      serviceId: 1,
      serviceName: "Test Service A",
    };
    const second = {
      id: 2,
      firstName: "Test",
      lastName: "Second Patient",
      dateOfBirth: "1985-05-20",
      phone: "+447700900200",
      email: "second.patient@hospital.test",
      serviceId: 2,
      serviceName: "Test Service B",
    };
    const handleViewPatient = vi.fn();
    render(
      <Patients
        patients={[first, second]}
        status='idle'
        handleEditPatient={noop}
        handleFilterChange={noop}
        handleDeletePatient={noop}
        handleViewPatient={handleViewPatient}
        handleCreatePatient={noop}
        handleReload={noop}
      />,
    );

    await clickInRow("Second Patient", "View");

    expect(handleViewPatient).toHaveBeenCalledTimes(1);
    expect(handleViewPatient).toHaveBeenCalledWith(second);
  });

  it("passes the clicked service to View", async () => {
    const first = { id: 3, name: "First Service", description: "Synthetic", departmentId: 2 };
    const second = { id: 4, name: "Second Service", description: "Synthetic", departmentId: 5 };
    const handleViewService = vi.fn();
    render(
      <Services
        services={[first, second]}
        status='idle'
        departments={[]}
        departmentsStatus='idle'
        handleEditService={noop}
        handleFilterChange={noop}
        handleDeleteService={noop}
        handleViewService={handleViewService}
        handleCreateService={noop}
        handleReload={noop}
      />,
    );

    await clickInRow("Second Service", "View");

    expect(handleViewService).toHaveBeenCalledTimes(1);
    expect(handleViewService).toHaveBeenCalledWith(second);
  });
});

// RISK_REGISTER Q-094, Q-095 G: the patient list shows last name, first name and date of birth, and deleting a patient
// asks to archive them (their appointments and records stay).
describe("the patients table @R-044", () => {
  const patient = {
    id: 7,
    firstName: "Ana",
    lastName: "Example",
    dateOfBirth: "1985-05-20",
    phone: "+38761123456",
    email: "ana.example@hospital.test",
    serviceId: 1,
    serviceName: "Test Service A",
  };

  it("shows the name parts, the date of birth and the phone in their columns", () => {
    render(
      <Patients
        patients={[patient]}
        status='idle'
        handleEditPatient={noop}
        handleFilterChange={noop}
        handleDeletePatient={noop}
        handleViewPatient={noop}
        handleCreatePatient={noop}
        handleReload={noop}
      />,
    );

    expect(screen.getAllByRole("columnheader").map((header) => header.textContent)).toEqual([
      "ID",
      "Last name",
      "First name",
      "Date of birth",
      "Phone number",
      "Service",
      "Action",
    ]);
    const row = screen.getByRole("row", { name: /Example/ });
    expect(
      within(row)
        .getAllByRole("cell")
        .slice(0, 6)
        .map((cell) => cell.textContent),
    ).toEqual(["7", "Example", "Ana", "1985-05-20", "+38761123456", "Test Service A"]);
  });

  it("asks to archive the patient before Delete sends the request", async () => {
    const handleDeletePatient = vi.fn();
    render(
      <Patients
        patients={[patient]}
        status='idle'
        handleEditPatient={noop}
        handleFilterChange={noop}
        handleDeletePatient={handleDeletePatient}
        handleViewPatient={noop}
        handleCreatePatient={noop}
        handleReload={noop}
      />,
    );
    const user = userEvent.setup();

    await user.click(within(screen.getByRole("row", { name: /Example/ })).getByRole("button", { name: "Delete" }));

    expect(await screen.findByText("Archive this patient? Their appointments and records stay.")).toBeInTheDocument();
    expect(handleDeletePatient).not.toHaveBeenCalled(); // nothing is sent before the confirmation
    await user.click(screen.getByRole("button", { name: "OK" }));
    expect(handleDeletePatient).toHaveBeenCalledTimes(1);
    expect(handleDeletePatient).toHaveBeenCalledWith(7);
  });
});

describe("a catalogue table shows every row the API returned in one scrolling table @R-037", () => {
  // The API returns every row (no paging, R-037); a table that paged by 10 would hide the rest (UI-BND-09).
  const eleven = Array.from({ length: 11 }, (_, i) => i + 1);
  const pages = [
    {
      page: "Doctors",
      row: "Doctor 11",
      table: () => (
        <Doctors
          doctors={eleven.map((id) => ({ id, firstName: "Test", lastName: `Doctor ${id}`, serviceIds: [] }))}
          status='idle'
          departments={[]}
          departmentsStatus='idle'
          services={[]}
          servicesStatus='idle'
          handleEditDoctor={noop}
          handleFilterChange={noop}
          handleDeleteDoctor={noop}
          handleViewDoctor={noop}
          handleCreateDoctor={noop}
          handleReload={noop}
        />
      ),
    },
    {
      page: "Patients",
      row: "Patient 11",
      table: () => (
        <Patients
          patients={eleven.map((id) => ({
            id,
            firstName: "Test",
            lastName: `Patient ${id}`,
            dateOfBirth: "1985-05-20",
            phone: "+447700900100",
            email: `patient.${id}@hospital.test`,
            serviceId: 1,
            serviceName: "Test Service A",
          }))}
          status='idle'
          handleEditPatient={noop}
          handleFilterChange={noop}
          handleDeletePatient={noop}
          handleViewPatient={noop}
          handleCreatePatient={noop}
          handleReload={noop}
        />
      ),
    },
    {
      page: "Services",
      row: "Service 11",
      table: () => (
        <Services
          services={eleven.map((id) => ({ id, name: `Service ${id}`, description: "Synthetic", departmentId: 1 }))}
          status='idle'
          departments={[]}
          departmentsStatus='idle'
          handleEditService={noop}
          handleFilterChange={noop}
          handleDeleteService={noop}
          handleViewService={noop}
          handleCreateService={noop}
          handleReload={noop}
        />
      ),
    },
  ];

  it.each(pages)("CatalogueTable_ElevenRows_ShowsAllInOneTableThatScrolls ($page)", ({ row, table }) => {
    const { container } = render(table());

    expect(screen.getAllByRole("row")).toHaveLength(12); // the header and all 11, not a first page of 10
    expect(screen.getByRole("row", { name: new RegExp(`${row}\\b`) })).toBeInTheDocument();
    expect(screen.queryByRole("list")).toBeNull(); // no pager
    // The body scrolls under a fixed header instead of growing the page (UI-RSP-03 names the fixed height).
    expect((container.querySelector(".ant-table-body") as HTMLElement | null)?.style.maxHeight).toBe("380px");
  });
});
