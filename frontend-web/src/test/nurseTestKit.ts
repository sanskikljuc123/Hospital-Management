import { screen, waitFor, within } from "@testing-library/react";
import { expect } from "vitest";
import { http, HttpResponse } from "msw";
import { API, server } from "./server";
import type { User } from "./appointmentTestKit";
import type { Nurse } from "../types/Nurse";

// NurseDto from contracts/openapi.json; synthetic values (BUSINESS_FLOWS §4).
export const nurse = (id: number, over: Partial<Nurse> = {}): Nurse => ({
  id,
  firstName: "Test",
  lastName: `Nurse ${id}`,
  departmentId: 1,
  assignedDepartmentId: null,
  assignmentEndsAt: null,
  email: `nurse.${id}@hospital.test`,
  employeeNumber: `TEST-N${id}`,
  linkedUserName: null,
  ...over,
});

/**
 * GET /api/Nurse answers `lists` in order, the last one repeating; GET /api/Nurse/{id} is answered only when `byId`
 * is given, so an unexpected read fails the test (setup.ts, onUnhandledRequest).
 */
export function answerNurses({
  lists,
  byId,
}: {
  lists: (Nurse[] | (() => Response | Promise<Response>))[];
  byId?: (id: number) => Response;
}) {
  let call = 0;
  server.use(
    http.get(`${API}/Nurse`, () => {
      const answer = lists[Math.min(call++, lists.length - 1)];
      return typeof answer === "function" ? answer() : HttpResponse.json(answer);
    }),
    ...(byId ? [http.get(`${API}/Nurse/:id`, ({ params }) => byId(Number(params.id)))] : []),
  );
}

export type Sent = { request: string; body?: unknown };

/** Answers only the writes given (any other write fails the test, setup.ts) and keeps each one, in order. */
export function answerNurseWrites(answers: {
  create?: () => Response | Promise<Response>;
  save?: () => Response | Promise<Response>;
  assign?: () => Response | Promise<Response>;
  end?: () => Response | Promise<Response>;
}) {
  const sent: Sent[] = [];
  const handle =
    (answer: () => Response | Promise<Response>) =>
    async ({ request }: { request: Request }) => {
      const text = await request.clone().text();
      sent.push({
        request: `${request.method} ${new URL(request.url).pathname}`,
        ...(text ? { body: JSON.parse(text) } : {}),
      });
      return answer();
    };
  server.use(
    ...(answers.create ? [http.post(`${API}/Nurse`, handle(answers.create))] : []),
    ...(answers.save ? [http.put(`${API}/Nurse/:id`, handle(answers.save))] : []),
    ...(answers.assign ? [http.post(`${API}/Nurse/:id/assignment`, handle(answers.assign))] : []),
    ...(answers.end ? [http.delete(`${API}/Nurse/:id/assignment`, handle(answers.end))] : []),
  );
  return sent;
}

/** An answer held back until the test releases it, to see the page while a request is on its way. */
export function heldAnswer(answer: () => Response) {
  let release = () => {};
  const held = () =>
    new Promise<Response>((resolve) => {
      release = () => resolve(answer());
    });
  return { held, release: () => release() };
}

/** antd marks a loading table with a busy spinner. */
export const tableIsLoading = () => document.querySelector(".ant-table-wrapper [aria-busy='true']") !== null;

/** The row of a nurse, found by her last name. */
export const findNurseRow = (lastName: string) => screen.findByRole("row", { name: new RegExp(`\\b${lastName}\\b`) });

/** First name, last name, department, assigned to and assignment end (the Action column left out). */
export const cells = (row: HTMLElement) =>
  within(row)
    .getAllByRole("cell")
    .map((cell) => cell.textContent)
    .slice(0, 5);

/** The options of the open antd Select, by label. */
export const pickerOptions = () =>
  Array.from(document.querySelectorAll(".ant-select-dropdown .ant-select-item-option"), (option) =>
    option.getAttribute("title"),
  );

/** Waits until the drawer's department picker is enabled: the department list has arrived. */
export const departmentsLoaded = () => waitFor(() => expect(screen.getByLabelText("Department")).toBeEnabled());

/** Enters `text` as a paste, so a long value is quick; nothing for an empty one (user-event refuses an empty string). */
export const typeInto = async (user: User, label: string, text: string) => {
  if (!text) return;
  await user.click(screen.getByLabelText(label));
  await user.paste(text);
};

/** Presses a button of the open confirmation (antd Popconfirm). */
export const confirm = async (user: User, button: string) => {
  const open = await waitFor(() => {
    const popconfirm = document.querySelector<HTMLElement>(".ant-popconfirm");
    expect(popconfirm).not.toBeNull();
    return popconfirm!;
  });
  await user.click(within(open).getByRole("button", { name: button }));
};
