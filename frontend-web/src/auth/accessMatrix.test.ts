import { describe, expect, it } from "vitest";
import securityTesting from "../../../docs/testing/SECURITY_TESTING.md?raw";
import { ENDPOINT_ROLES } from "./access";

// The frontend hides actions from its own role table (access.ts); SECURITY_TESTING §2 is the single source (R-067,
// Q-022).
// Add = POST, Edit = PUT, Delete = DELETE, View = the list GET (View opens the loaded row, no by-id call).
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
];
const ROLE_COLUMNS = ["Admin", "Doctor", "Nurse", "Patient"];

/**
 * Every operation of §2 with its Admin, Doctor, Nurse and Patient cells. A row such as
 * "`POST/PUT/DELETE /api/Doctor…`" is expanded as AuthorizationMatrix.cs does: POST on the collection,
 * PUT and DELETE on /{id}.
 */
function matrixOperations(markdown: string): [string, string[]][] {
  const section = markdown.split(/^## /m).find((part) => part.startsWith("2. Role-by-endpoint matrix")) ?? "";
  // A row whose endpoint cell says more than its endpoints (e.g. "`PUT /api/Patient/{id}` with a changed `email`")
  // refines another row's endpoint; it is not a role rule of its own.
  const endpointsOnly = (line: string) => /^`[^`]+`(, `[^`]+`)*$/.test(line.split("|")[1].trim());
  return section
    .split("\n")
    .filter((line) => line.startsWith("| `") && endpointsOnly(line))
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
    });
}

describe("the frontend's role table follows SECURITY_TESTING §2 @R-067", () => {
  const operations = matrixOperations(securityTesting);

  it("SecurityMatrix_CatalogueOperations_AreEachFoundExactlyOnce", () => {
    expect(OPERATIONS.map((op) => operations.filter(([key]) => key === op).length)).toEqual([
      1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1,
    ]);
  });

  it("RoleTable_CoversExactlyTheCatalogueOperations", () => {
    expect(Object.keys(ENDPOINT_ROLES).sort()).toEqual([...OPERATIONS].sort());
  });

  it.each(OPERATIONS)("RoleTable_%s_AllowsTheRolesOfTheSecurityMatrix", (operation) => {
    const cells = operations.find(([key]) => key === operation)?.[1] ?? [];

    // "403 (empty)" is a refusal with an empty body; exactly these two texts count as refused (RISK_REGISTER Q-097).
    expect(cells.filter((cell) => cell !== "Yes" && cell !== "403" && cell !== "403 (empty)")).toEqual([]);
    expect([...ENDPOINT_ROLES[operation as keyof typeof ENDPOINT_ROLES]].sort()).toEqual(
      ROLE_COLUMNS.filter((_, column) => cells[column] === "Yes").sort(),
    );
  });
});
