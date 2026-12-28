import { describe, expect, it } from "vitest";
import securityTesting from "../../../docs/testing/SECURITY_TESTING.md?raw";
import { ENDPOINT_ROLES, OWN_ONLY, type Operation } from "./access";

// The frontend hides actions from its own role table (access.ts); SECURITY_TESTING §2 is the single source (R-067,
// Q-022).
// Add = POST, Edit = PUT, Delete = DELETE, View = the list GET (View opens the loaded row, no by-id call).
// The Appointments page uses every appointment operation except DELETE, which it never offers (RISK_REGISTER Q-102).
// The Admissions page uses every admission operation except the read by id: it reloads the list instead (F-22.19).
// The Medical records page uses every medical record operation (Q-106 … Q-111) and the emergency access ones
// (Q-170 … Q-173).
// The doctor and service pages read the department list for their column and picker (Q-126).
// The Nurses page (Admin only) uses every nurse operation: list, read before Edit, create, edit, assign and end an
// assignment (Q-139, Q-140).
const OPERATIONS = [
  "GET /api/Doctor",
  "POST /api/Doctor",
  "PUT /api/Doctor/{id}",
  "DELETE /api/Doctor/{id}",
  "GET /api/Patient",
  "POST /api/Patient",
  "PUT /api/Patient/{id}",
  "DELETE /api/Patient/{id}",
  "GET /api/Patient?archived=true",
  "POST /api/Patient/{id}/restore",
  "GET /api/Service",
  "POST /api/Service",
  "PUT /api/Service/{id}",
  "DELETE /api/Service/{id}",
  "GET /api/Appointment",
  "GET /api/Appointment/{id}",
  "POST /api/Appointment",
  "PUT /api/Appointment/{id}",
  "PUT /api/Appointment/{id} status: Completed",
  "POST /api/Appointment/{id}/cancel",
  "POST /api/Appointment/{id}/correct-status",
  "GET /api/Admission",
  "POST /api/Admission",
  "POST /api/Admission/{id}/transfer",
  "POST /api/Admission/{id}/responsible-doctor",
  "POST /api/Admission/{id}/discharge",
  "POST /api/Admission/{id}/cancel",
  "POST /api/Admission/{id}/correct-discharge",
  "POST /api/Admission/{id}/correct-transfer",
  "GET /api/MedicalRecord",
  "GET /api/MedicalRecord/{id}",
  "POST /api/MedicalRecord",
  "PUT /api/MedicalRecord/{id}",
  "POST /api/MedicalRecord/{id}/sign",
  "DELETE /api/MedicalRecord/{id}",
  "GET /api/MedicalRecord/{id}/history",
  "POST /api/MedicalRecord/{id}/addenda",
  "POST /api/MedicalRecord/{id}/correction-requests",
  "GET /api/MedicalRecord/correction-requests",
  "POST /api/MedicalRecord/correction-requests/{id}/accept",
  "POST /api/MedicalRecord/correction-requests/{id}/refuse",
  "POST /api/MedicalRecord/correction-requests/{id}/withdraw",
  "POST /api/EmergencyAccess",
  "GET /api/EmergencyAccess/patient/{id}",
  "POST /api/EmergencyAccess/{id}/end",
  "GET /api/Department",
  "GET /api/Nurse",
  "GET /api/Nurse/{id}",
  "POST /api/Nurse",
  "PUT /api/Nurse/{id}",
  "POST /api/Nurse/{id}/assignment",
  "DELETE /api/Nurse/{id}/assignment",
];
const ROLE_COLUMNS = ["Admin", "Doctor", "Nurse", "Patient"];
// Exactly these cell texts are read (RISK_REGISTER Q-098, Q-102 4); any other text fails the test. "Linked" allows the
// role; whether the account is linked to a doctor profile is checked at run time from /User/me (Q-108). "Team" allows
// the role too: the API decides per record whether the patient is in the caller's care team (Q-139, Q-140), and for a
// nurse's write whether the visit or the stay is in her department and the draft hers (Q-158, R-159). "Team or emergency", "Linked, outside
// the team" and "Holder" allow the role; the API decides per patient and per grant (Q-170, Q-173).
const ALLOWED = [
  "Yes",
  "Yes (once started)",
  "Linked",
  "Team",
  "Team (filtered list)",
  "Linked, Team",
  "Linked, own visit or stay's department",
  "Linked, visit's or stay's department",
  "Linked, Team, the record's department (visit's or stay's)",
  "Linked, Team, own draft",
  "Team or emergency",
  "Team or emergency (filtered list)",
  "Linked, outside the team",
  "Holder",
  "Own department",
  "Own department, own admission only",
];
const OWN = [
  "Own",
  "Own (filtered list)",
  "Own (`patientId` must be theirs)",
  "Own, signed only (filtered list)",
  "Own, signed only",
  "Own, not cancelled (filtered list)",
];
const REFUSED = ["403", "403 (empty)"];
// A refinement read as a rule of its own: "`PUT /api/Appointment/{id}` with `status: Completed`" (Q-102 4).
const STATUS_REFINEMENT = /^`([A-Z]+) (\/api\/[^`\s]+)` with `status: (\w+)`$/;

/**
 * Every operation of §2 with its Admin, Doctor, Nurse and Patient cells. A row such as
 * "`POST/PUT/DELETE /api/Doctor…`" is expanded as AuthorizationMatrix.cs does: POST on the collection,
 * PUT and DELETE on /{id}.
 */
function matrixOperations(markdown: string): [string, string[]][] {
  const section = markdown.split(/^## /m).find((part) => part.startsWith("2. Role-by-endpoint matrix")) ?? "";
  // A row whose endpoint cell says more than its endpoints (e.g. "`PUT /api/Patient/{id}` with a changed `email`")
  // refines another row's endpoint; it is not a role rule of its own. Only a `status: X` refinement is (Q-102 4).
  const endpointCell = (line: string) => line.split("|")[1].trim();
  const endpointsOnly = (line: string) => /^`[^`]+`(, `[^`]+`)*$/.test(endpointCell(line));
  const rows = section.split("\n").filter((line) => line.startsWith("| `"));
  const cellsOf = (line: string) =>
    line
      .split("|")
      .slice(2, -1)
      .map((cell) => cell.trim())
      .slice(0, 4);
  const refined = rows.flatMap((line): [string, string[]][] => {
    const match = STATUS_REFINEMENT.exec(endpointCell(line));
    return match ? [[`${match[1]} ${match[2]} status: ${match[3]}`, cellsOf(line)]] : [];
  });
  return rows
    .filter(endpointsOnly)
    .flatMap((line) => {
      const [endpoints, ...cells] = line
        .split("|")
        .slice(1, -1)
        .map((cell) => cell.trim());
      return [...endpoints.matchAll(/`([A-Z/]+) (\/api\/[^`…\s]+)(…)?`/g)].flatMap(([, methods, path, compressed]) =>
        methods
          .split("/")
          .map((method): [string, string[]] => [
            `${method} ${compressed && method !== "POST" ? `${path}/{id}` : path}`,
            cells.slice(0, 4),
          ]),
      );
    })
    .concat(refined);
}

describe("the frontend's role table follows SECURITY_TESTING §2 @R-067", () => {
  const operations = matrixOperations(securityTesting);

  it("SecurityMatrix_CatalogueAppointmentAndMedicalRecordOperations_AreEachFoundExactlyOnce", () => {
    expect(OPERATIONS.map((op) => operations.filter(([key]) => key === op).length)).toEqual([
      1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1,
      1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1,
    ]);
  });

  it("RoleTable_CoversExactlyTheCatalogueOperations", () => {
    expect(Object.keys(ENDPOINT_ROLES).sort()).toEqual([...OPERATIONS].sort());
  });

  it.each(OPERATIONS)("RoleTable_%s_AllowsTheRolesOfTheSecurityMatrix", (operation) => {
    const cells = operations.find(([key]) => key === operation)?.[1] ?? [];

    // "403 (empty)" is a refusal with an empty body (RISK_REGISTER Q-098); "Own" allows the caller's own record only
    // (Q-102). Positive control: four cells were read, so an empty filter result below could have failed.
    expect(cells).toHaveLength(4);
    expect(cells.filter((cell) => ![...ALLOWED, ...OWN, ...REFUSED].includes(cell))).toEqual([]);
    expect([...ENDPOINT_ROLES[operation as Operation]].sort()).toEqual(
      ROLE_COLUMNS.filter((_, column) => ALLOWED.includes(cells[column]) || OWN.includes(cells[column])).sort(),
    );
    expect([...(OWN_ONLY[operation as Operation] ?? [])].sort()).toEqual(
      ROLE_COLUMNS.filter((_, column) => OWN.includes(cells[column])).sort(),
    );
  });
});
