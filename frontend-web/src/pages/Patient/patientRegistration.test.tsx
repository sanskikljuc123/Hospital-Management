import { describe, expect, it, onTestFinished } from "vitest";
import { screen, within } from "@testing-library/react";
import { http, HttpResponse } from "msw";
import { API, server, services } from "../../test/server";
import { renderWithStore } from "../../test/render";
import Patient from "./Patient";

// RISK_REGISTER Q-056; a literal, not read from the code under test (assertion rule 2).
const DUPLICATE = "A patient with this email is already registered.";
const saved = {
  id: 31,
  userName: "Test Patient New",
  phone: 12345678,
  email: "test.new@hospital.test",
  serviceId: 1,
  serviceName: services[0].name,
};
const problem = (status: number, title: string, detail: string) =>
  HttpResponse.json(
    { type: "https://tools.ietf.org/html/rfc9110#section-15.5.10", title, status, detail },
    { status, headers: { "Content-Type": "application/problem+json" } },
  );

/** Every request the page sends ("METHOD /path"). */
function recordRequests() {
  const requests: string[] = [];
  const record = ({ request }: { request: Request }) => {
    requests.push(`${request.method} ${new URL(request.url).pathname}`);
  };
  server.events.on("request:start", record);
  onTestFinished(() => {
    server.events.removeListener("request:start", record);
  });
  return requests;
}
const writes = (requests: string[]) => requests.filter((r) => !r.startsWith("GET "));

async function fillNewPatient(user: ReturnType<typeof renderWithStore>["user"], email = "test.new@hospital.test") {
  await user.click(await screen.findByRole("button", { name: "Add a new Patient" }));
  await user.type(screen.getByLabelText("Patient Name"), "Test Patient New");
  await user.type(screen.getByLabelText("Patient phone number"), "12345678");
  await user.type(screen.getByLabelText("Patient email"), email);
  await user.click(screen.getByLabelText("Select Service"));
  await user.click(await screen.findByTitle(services[0].name));
}

describe("registering a patient on the Patients page @R-049", () => {
  it("sends one POST when Create Patient is double-clicked (UI-CON-01)", async () => {
    let release!: () => void;
    const answered = new Promise<void>((resolve) => {
      release = resolve;
    });
    const requests = recordRequests();
    server.use(
      http.get(`${API}/Patient`, () => HttpResponse.json([])),
      http.post(`${API}/Patient`, async () => {
        await answered;
        return HttpResponse.json(saved, { status: 201 });
      }),
    );
    const { user } = renderWithStore(<Patient />);
    await fillNewPatient(user);

    await user.dblClick(screen.getByRole("button", { name: "Create Patient" }));
    release(); // the API answers only after both clicks have arrived

    // The save has finished (rule 9). A deadline of 5 s instead of the default 1 s: the held answer is released only
    // now, and under the full parallel run the store update and toast took longer than 1 s (seen once, 2026-12-02).
    expect(await screen.findByText("Patient created", undefined, { timeout: 5_000 })).toBeInTheDocument();
    expect(writes(requests)).toEqual(["POST /api/Patient"]);
  });

  it("keeps the form open with the API's reason when the email is already registered (409) @R-061 @R-062", async () => {
    server.use(
      http.get(`${API}/Patient`, () => HttpResponse.json([])),
      http.post(`${API}/Patient`, () => problem(409, "Conflict", DUPLICATE)),
    );
    const { user } = renderWithStore(<Patient />);
    await fillNewPatient(user);

    await user.click(screen.getByRole("button", { name: "Create Patient" }));

    expect(await screen.findByText(DUPLICATE)).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Create Patient" })).toBeVisible();
    expect(screen.getByLabelText("Patient email")).toHaveValue("test.new@hospital.test");
  });

  it("lets the user correct the email and save again after a refusal", async () => {
    const requests = recordRequests();
    server.use(
      http.get(`${API}/Patient`, () => HttpResponse.json([])),
      http.post(`${API}/Patient`, () => problem(409, "Conflict", DUPLICATE), { once: true }),
      http.post(`${API}/Patient`, () =>
        HttpResponse.json({ ...saved, email: "test.other@hospital.test" }, { status: 201 }),
      ),
    );
    const { user } = renderWithStore(<Patient />);
    await fillNewPatient(user);
    await user.click(screen.getByRole("button", { name: "Create Patient" }));
    expect(await screen.findByText(DUPLICATE)).toBeInTheDocument(); // precondition: the first save was refused (rule 18)

    await user.clear(screen.getByLabelText("Patient email"));
    await user.type(screen.getByLabelText("Patient email"), "test.other@hospital.test");
    await user.click(screen.getByRole("button", { name: "Create Patient" }));

    expect(await screen.findByText("Patient created")).toBeInTheDocument();
    expect(writes(requests)).toEqual(["POST /api/Patient", "POST /api/Patient"]);
  });
});

describe("editing a patient on the Patients page @R-049 @R-061", () => {
  // The API's PUT takes the fields of PatientCreationDto only, with the phone as an integer (contracts/openapi.json;
  // RISK_REGISTER Q-058), and keeps the email.
  it("sends the patient's fields with the phone as a number and the email kept", async () => {
    const stored = { ...saved, id: 32, userName: "Test Patient Old", email: "test.old@hospital.test" };
    const bodies: unknown[] = [];
    server.use(
      http.get(`${API}/Patient`, () => HttpResponse.json([stored])),
      http.get(`${API}/Patient/32`, () => HttpResponse.json(stored)), // the form loads the patient first (Q-082)
      http.put(`${API}/Patient/32`, async ({ request }) => {
        bodies.push(await request.json());
        return HttpResponse.json({ ...stored, userName: "Test Patient Renamed" });
      }),
    );
    const { user } = renderWithStore(<Patient />);
    const row = await screen.findByRole("row", { name: /Test Patient Old/ });
    await user.click(within(row).getByRole("button", { name: "Edit" }));
    await user.clear(await screen.findByLabelText("Patient Name")); // the form opens once the patient is loaded
    await user.type(screen.getByLabelText("Patient Name"), "Test Patient Renamed");

    await user.click(screen.getByRole("button", { name: "Update Patient" }));

    expect(await screen.findByText("Patient saved")).toBeInTheDocument(); // the save has finished (rule 9)
    expect(bodies).toEqual([
      {
        userName: "Test Patient Renamed",
        phone: 12345678,
        email: "test.old@hospital.test",
        serviceId: 1,
      },
    ]);
  });
});
