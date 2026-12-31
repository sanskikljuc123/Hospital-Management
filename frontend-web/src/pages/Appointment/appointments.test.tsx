import { describe, expect, it, vi } from "vitest";
import { act, screen, waitFor, within } from "@testing-library/react";
import { message } from "antd";
import { http, HttpResponse } from "msw";
import { API, server, services } from "../../test/server";
import { inBrowserTimeZone, renderWithStore } from "../../test/render";
import type { HospitalRole } from "../../auth/keycloak";
import Appointment from "./Appointment";
import {
  answer,
  appointment,
  doctor,
  meDto,
  chooseRadio,
  choose,
  clickTwiceBeforeARender,
  fillBooking,
  findRow,
  fixClock,
  listQueries,
  problem,
  reassignQueries,
  recordRequests,
  rowOf,
  signedInAs,
  statusChoices,
  trackDispatches,
  unclosedQueries,
  writes,
  type Dto,
  type User,
} from "../../test/appointmentTestKit";
import { namesakes, openOptions } from "../../test/admissionTestKit";

// The Appointments page (RISK_REGISTER Q-102, Q-103; design: qa-test-designer, 2026-12-07). Expected values are
// literals (assertion rule 2): the texts from Q-103, the API's messages from AppointmentService.cs, the 403 text from
// apiError.ts. The clock is fixed at 2027-03-01T08:00:00Z (appointmentTestKit.ts).
const BOOKED = "Appointment booked";
const SAVED = "Appointment saved";
const STALE = "Someone else changed this appointment in the meantime. Reload it and try again.";
const PAST = "An appointment must be scheduled in the future";
const CANCELLED = "Appointment cancelled";
const CORRECTED = "Status corrected";
const UNLINKED = "Your account is not linked to a patient record yet. Ask the clinic to link it.";
const NOT_ALLOWED = "You are not allowed to do this.";
const UNREACHABLE = "The server could not be reached. Check your connection and try again.";
const SLOT_TAKEN = "The doctor already has an appointment in that time slot";
const ARCHIVED = "The patient is archived.";
const STARTED = "An appointment that has started cannot be cancelled; set it to Completed or NoShow";

/** The cells of a row, without the action column. */
const cells = (row: HTMLElement) =>
  within(row)
    .getAllByRole("cell")
    .map((cell) => cell.textContent)
    .slice(0, 6);

describe("the appointment list shows names, the local time and the status @R-065", () => {
  const rows1 = [
    { timeZone: "Europe/Sarajevo", shown: "2027-03-01 09:00" },
    { timeZone: "America/New_York", shown: "2027-03-01 03:00" },
  ];
  it.each(rows1)(
    "AppointmentsPage_StaffList_ShowsNamesLocalTimeDurationAndStatus ($timeZone)",
    async ({ timeZone, shown }) => {
      await inBrowserTimeZone(timeZone, async () => {
        fixClock();
        signedInAs(["Nurse"]);
        answer({ list: [appointment(51, "2027-03-01T08:00:00Z", "Confirmed")] });
        renderWithStore(<Appointment />);

        expect(cells(await findRow(51))).toEqual([
          shown,
          "Test Patient 51",
          "Test Doctor",
          services[0].name,
          "45 min",
          "Confirmed",
        ]);
      });
    },
  );
});

describe("the list asks the API for the right appointments @R-060", () => {
  it("AppointmentsPage_FirstView_AsksFromTheStartOfTodayInTheUsersZone", async () => {
    await inBrowserTimeZone("Europe/Sarajevo", async () => {
      fixClock();
      signedInAs(["Nurse"]);
      const requests = recordRequests();
      answer({ list: [] });
      const settled = trackDispatches();
      renderWithStore(<Appointment />);
      await settled();

      // The first view is what is still to come, from the start of today so today's started visits stay (Q-102 6).
      expect(listQueries(requests)).toEqual([{ from: "2027-03-01T00:00:00+01:00" }]);
    });
  });

  it("AppointmentsPage_StaffFilters_SendPatientDoctorAndTheChosenDaysWithTheirOffset", async () => {
    await inBrowserTimeZone("Europe/Sarajevo", async () => {
      fixClock();
      signedInAs(["Admin"]);
      const requests = recordRequests();
      answer({ list: [] });
      const settled = trackDispatches();
      const { user } = renderWithStore(<Appointment />);
      await settled();

      await choose(user, "Filter by patient", "Test Patient 31 (1985-05-20)");
      await choose(user, "Filter by doctor", "Test Doctor");
      await user.clear(screen.getByLabelText("From"));
      await user.type(screen.getByLabelText("From"), "2027-03-29");
      await user.type(screen.getByLabelText("To"), "2027-03-29");
      await settled(); // the spy taken before the render also tracks every list load the filters started

      // 03-29 is in summer time (+02:00) while today is in winter (+01:00); "To" includes the whole day (Q-103 2).
      expect(listQueries(requests).slice(-1)[0]).toEqual({
        patientId: "31",
        doctorId: "7",
        from: "2027-03-29T00:00:00+02:00",
        to: "2027-03-29T23:59:59.999+02:00",
      });
    });
  });
});

describe("a patient sees and books only their own appointments @R-067", () => {
  it("AppointmentsPage_Patient_SendsNoPatientIdAndShowsNoPatientFilter", async () => {
    await inBrowserTimeZone("Europe/Sarajevo", async () => {
      fixClock();
      signedInAs(["Patient"]);
      const requests = recordRequests();
      answer({ list: [appointment(61, "2027-03-01T08:01:00Z", "Scheduled")], me: 31 });
      renderWithStore(<Appointment />);
      await findRow(61);

      expect(listQueries(requests)).toEqual([{ from: "2027-03-01T00:00:00+01:00" }]);
      // No patient list: GET /api/Patient is staff only (SECURITY_TESTING §2).
      expect(requests.filter((request) => !request.startsWith("GET /api/Appointment")).sort()).toEqual([
        "GET /api/Service",
        "GET /api/User/me",
        "GET /api/doctor",
      ]);
      // Positive control: the staff test above uses both filters by these labels (rule 4).
      expect(screen.queryByLabelText("Filter by patient")).toBeNull();
      expect(screen.queryByLabelText("Filter by doctor")).toBeNull();
      expect(screen.getByLabelText("From")).toBeInTheDocument();
    });
  });

  it("AppointmentsPage_UnlinkedPatient_ShowsTheExplanationAndLoadsNoAppointments", async () => {
    signedInAs(["Patient"]);
    const requests = recordRequests();
    answer({ list: [], me: null });
    const settled = trackDispatches();
    renderWithStore(<Appointment />);

    expect(await screen.findByText(UNLINKED)).toBeInTheDocument();
    await settled();
    expect(requests.filter((request) => request.includes("/Appointment"))).toEqual([]);
    expect(screen.queryByRole("button", { name: "Book an appointment" })).toBeNull();
  });

  it("BookAppointment_Patient_ShowsNoPatientOrDurationField", async () => {
    signedInAs(["Patient"]);
    answer({ list: [], me: 31 });
    const { user } = renderWithStore(<Appointment />);

    await user.click(await screen.findByRole("button", { name: "Book an appointment" }));

    // Positive control: the doctor field is there, so the absences below could have failed (rule 4).
    expect(screen.getByLabelText("Doctor")).toBeInTheDocument();
    expect(screen.queryByLabelText("Patient")).toBeNull();
    expect(screen.queryByLabelText("Duration (minutes)")).toBeNull();
  });
});

describe("a patient's booking is for their own record and 30 minutes @R-089", () => {
  it("BookAppointment_Patient_SendsOwnPatientIdAndFixed30Minutes", async () => {
    await inBrowserTimeZone("Europe/Sarajevo", async () => {
      fixClock();
      signedInAs(["Patient"]);
      const bodies: unknown[] = [];
      answer({ list: [], me: 31 });
      server.use(
        http.post(`${API}/Appointment`, async ({ request }) => {
          bodies.push(await request.json());
          return HttpResponse.json(appointment(70, "2027-03-02T08:00:00Z", "Scheduled", { durationMinutes: 30 }), {
            status: 201,
          });
        }),
      );
      const { user } = renderWithStore(<Appointment />);
      await fillBooking(user, { date: "2027-03-02", time: "09:00", staff: false });

      await user.click(screen.getByRole("button", { name: "Book" }));

      expect(await screen.findByText(BOOKED)).toBeInTheDocument();
      expect(bodies).toEqual([
        {
          patientId: 31,
          doctorId: 7,
          serviceId: 1,
          scheduledAt: "2027-03-02T09:00:00+01:00",
          durationMinutes: 30,
          reason: "Synthetic check-up",
        },
      ]);
    });
  });
});

describe("two patients of the same name can be told apart @R-166", () => {
  const OLDER = "Test Patient 31 (1985-05-20)";
  const NAMESAKE = "Test Patient 31 (1990-01-02)";
  const openAsNurse = () => {
    fixClock();
    signedInAs(["Nurse"]);
    answer({ list: [] });
    server.use(http.get(`${API}/Patient`, () => HttpResponse.json(namesakes)));
    return renderWithStore(<Appointment />).user;
  };

  it("PatientFilter_NamesakesDifferByTheDateOfBirth_ListsTheChosenOne", async () => {
    const requests = recordRequests();
    const user = openAsNurse();

    await user.click(screen.getByLabelText("Filter by patient"));
    await screen.findByTitle(NAMESAKE);
    expect(openOptions()).toEqual([OLDER, NAMESAKE]);
    await user.click(screen.getByTitle(NAMESAKE));

    await waitFor(() => expect(listQueries(requests).slice(-1)[0]).toMatchObject({ patientId: "32" }));
  });

  it("BookAppointment_NamesakesDifferByTheDateOfBirth_BooksForTheChosenOne", async () => {
    const booked: unknown[] = [];
    const user = openAsNurse();
    server.use(
      http.post(`${API}/Appointment`, async ({ request }) => {
        booked.push(((await request.json()) as { patientId: number }).patientId);
        return HttpResponse.json(appointment(70, "2027-04-01T07:00:00Z", "Scheduled"), { status: 201 });
      }),
    );
    await user.click(await screen.findByRole("button", { name: "Book an appointment" }));

    await user.click(await screen.findByLabelText("Patient"));
    await screen.findByTitle(NAMESAKE);
    expect(openOptions()).toEqual([OLDER, NAMESAKE]);
    await user.click(screen.getByTitle(NAMESAKE));
    await choose(user, "Doctor", "Test Doctor");
    await user.type(screen.getByLabelText("Date"), "2027-04-01");
    await user.type(screen.getByLabelText("Time"), "09:00");
    await user.click(screen.getByRole("button", { name: "Book" }));

    expect(await screen.findByText(BOOKED)).toBeInTheDocument();
    expect(booked).toEqual([32]);
  });
});

describe("staff book an appointment with every field @R-060 @R-061", () => {
  it("BookAppointment_Staff_SendsEveryFieldAndShowsTheScheduledRowAfterSuccess", async () => {
    await inBrowserTimeZone("Europe/Sarajevo", async () => {
      fixClock();
      signedInAs(["Nurse"]);
      const bodies: unknown[] = [];
      answer({ list: [] });
      server.use(
        http.post(`${API}/Appointment`, async ({ request }) => {
          bodies.push(await request.json());
          return HttpResponse.json(appointment(70, "2027-03-01T08:00:00Z", "Scheduled"), { status: 201 });
        }),
      );
      const { user } = renderWithStore(<Appointment />);
      await fillBooking(user, { date: "2027-03-01", time: "09:00" });

      await user.click(screen.getByRole("button", { name: "Book" }));

      expect(await screen.findByText(BOOKED)).toBeInTheDocument();
      expect(bodies).toEqual([
        {
          patientId: 31,
          doctorId: 7,
          serviceId: 1,
          scheduledAt: "2027-03-01T09:00:00+01:00",
          durationMinutes: 45,
          reason: "Synthetic check-up",
        },
      ]);
      expect(screen.queryByRole("dialog")).toBeNull();
      expect(cells(rowOf(70))[5]).toBe("Scheduled");
    });
  });
});

describe("09:00 chosen is 09:00 saved and shown @R-060 @R-065", () => {
  // EU summer time starts 2027-03-28, US summer time 2027-03-14; the clock is in winter, so 03-29 catches an offset
  // taken from today instead of from the chosen day.
  const rows2 = [
    {
      timeZone: "Europe/Sarajevo",
      day: "2027-03-01",
      sent: "2027-03-01T09:00:00+01:00",
      stored: "2027-03-01T08:00:00Z",
    },
    {
      timeZone: "Europe/Sarajevo",
      day: "2027-03-29",
      sent: "2027-03-29T09:00:00+02:00",
      stored: "2027-03-29T07:00:00Z",
    },
    {
      timeZone: "America/New_York",
      day: "2027-03-01",
      sent: "2027-03-01T09:00:00-05:00",
      stored: "2027-03-01T14:00:00Z",
    },
    {
      timeZone: "America/New_York",
      day: "2027-03-29",
      sent: "2027-03-29T09:00:00-04:00",
      stored: "2027-03-29T13:00:00Z",
    },
  ];
  it.each(rows2)(
    "BookAppointment_0900Local_SendsThatDaysOffsetAndShows0900 ($timeZone $day)",
    async ({ timeZone, day, sent, stored }) => {
      await inBrowserTimeZone(timeZone, async () => {
        fixClock();
        signedInAs(["Nurse"]);
        const sentTimes: string[] = [];
        answer({ list: [] });
        server.use(
          http.post(`${API}/Appointment`, async ({ request }) => {
            sentTimes.push(((await request.json()) as { scheduledAt: string }).scheduledAt);
            return HttpResponse.json(appointment(70, stored, "Scheduled"), { status: 201 });
          }),
        );
        const { user } = renderWithStore(<Appointment />);
        await fillBooking(user, { date: day, time: "09:00" });

        await user.click(screen.getByRole("button", { name: "Book" }));

        expect(await screen.findByText(BOOKED)).toBeInTheDocument();
        expect(sentTimes).toEqual([sent]);
        expect(cells(rowOf(70))[0]).toBe(`${day} 09:00`);
      });
    },
  );
});

describe("a refused booking never looks booked @R-062", () => {
  const rows3 = [
    { name: "slot taken (409)", reply: () => problem(409, "Conflict", SLOT_TAKEN), shown: SLOT_TAKEN },
    { name: "archived patient (409)", reply: () => problem(409, "Conflict", ARCHIVED), shown: ARCHIVED },
    { name: "empty 403", reply: () => new HttpResponse(null, { status: 403 }), shown: NOT_ALLOWED },
    { name: "network failure", reply: () => HttpResponse.error(), shown: UNREACHABLE },
  ];
  it.each(rows3)("BookAppointment_Refused_ShowsReasonKeepsInputAndAddsNoRow ($name)", async ({ reply, shown }) => {
    signedInAs(["Nurse"]);
    const requests = recordRequests();
    answer({ list: [appointment(61, "2027-03-01T08:01:00Z", "Scheduled")] });
    server.use(http.post(`${API}/Appointment`, reply));
    const { user } = renderWithStore(<Appointment />);
    await findRow(61);
    await fillBooking(user, { date: "2027-04-01", time: "09:00" });

    await user.click(screen.getByRole("button", { name: "Book" }));

    expect(await screen.findByText(shown)).toBeInTheDocument();
    expect(screen.getByLabelText("Reason")).toHaveValue("Synthetic check-up");
    expect(
      screen.getAllByRole("row", { name: /Test Patient/ }).map((row) => row.textContent?.includes("Test Patient 61")),
    ).toEqual([true]);
    expect(writes(requests)).toEqual(["POST /api/Appointment"]);
  });
});

/** Opens the edit form of an appointment whose GET by id answers `stored`, and records the PUT bodies. */
async function openEdit(user: User, id: number) {
  await user.click(within(await findRow(id)).getByRole("button", { name: "Edit" }));
  await screen.findByLabelText("Notes"); // the form opens once the appointment is loaded (Q-102 9)
  expect(within(screen.getByRole("dialog")).getByText("Edit appointment")).toBeInTheDocument();
}
function answerEdit(stored: Dto, saved: (body: Record<string, unknown>) => Dto | Response) {
  const bodies: Record<string, unknown>[] = [];
  server.use(
    http.get(`${API}/Appointment/${stored.id}`, () => HttpResponse.json(stored)),
    http.put(`${API}/Appointment/${stored.id}`, async ({ request }) => {
      const body = (await request.json()) as Record<string, unknown>;
      bodies.push(body);
      const reply = saved(body);
      return reply instanceof Response ? reply : HttpResponse.json(reply);
    }),
  );
  return bodies;
}

describe("an edit of status or notes sends the stored time back unchanged @R-087 @R-059", () => {
  // Any difference in scheduledAt is a move (AppointmentService.cs:96-99, 142), and a JS Date keeps milliseconds
  // only: the microseconds survive only as the string the API sent. The body is compared as parsed JSON, where
  // scheduledAt is that string (rule 17).
  const rows = [
    {
      name: "confirm a future appointment",
      stored: appointment(51, "2027-03-08T08:00:30.123456Z", "Scheduled"),
      change: (user: User) => chooseRadio(user, "Confirmed"),
      expected: {
        version: 1,
        doctorId: 7,
        serviceId: 1,
        scheduledAt: "2027-03-08T08:00:30.123456Z",
        durationMinutes: 45,
        status: "Confirmed",
        reason: "Synthetic check-up",
        notes: "Synthetic note",
      },
    },
    {
      name: "add notes to a Completed visit",
      stored: appointment(51, "2027-02-22T08:00:30.123456Z", "Completed"),
      change: async (user: User) => {
        await user.type(screen.getByLabelText("Notes"), ", follow-up");
      },
      expected: {
        version: 1,
        doctorId: 7,
        serviceId: 1,
        scheduledAt: "2027-02-22T08:00:30.123456Z",
        durationMinutes: 45,
        status: "Completed",
        reason: "Synthetic check-up",
        notes: "Synthetic note, follow-up",
      },
    },
  ].flatMap((row) => ["Europe/Sarajevo", "America/New_York"].map((timeZone) => ({ ...row, timeZone })));

  it.each(rows)(
    "EditAppointment_StatusOrNotesOnly_SendsTheLoadedScheduledAtUnchanged ($name, $timeZone)",
    async ({ stored, change, expected, timeZone }) => {
      await inBrowserTimeZone(timeZone, async () => {
        fixClock();
        signedInAs(["Nurse"]);
        answer({ list: [stored] });
        const bodies = answerEdit(stored, (body) => ({ ...stored, ...body }) as Dto);
        const { user } = renderWithStore(<Appointment />);
        await openEdit(user, 51);

        await change(user);
        await user.click(screen.getByRole("button", { name: "Save" }));

        expect(await screen.findByText(SAVED)).toBeInTheDocument();
        expect(bodies).toEqual([expected]);
        expect(screen.queryByRole("dialog")).toBeNull();
      });
    },
  );
});

describe("the edit form starts from the appointment as stored now @R-088", () => {
  it("EditAppointment_Opened_UsesTheReloadedAppointmentNotTheListRow", async () => {
    fixClock();
    signedInAs(["Nurse"]);
    const requests = recordRequests();
    const listed = appointment(51, "2027-03-08T08:00:00Z", "Scheduled", { notes: "Old note", version: 3 });
    const current = appointment(51, "2027-03-08T08:00:00Z", "Confirmed", { notes: "Colleague's note", version: 4 });
    answer({ list: [listed] });
    const bodies = answerEdit(current, () => current);
    const { user } = renderWithStore(<Appointment />);
    await openEdit(user, 51);

    await user.type(screen.getByLabelText("Notes"), ", seen");
    await user.click(screen.getByRole("button", { name: "Save" }));

    expect(await screen.findByText(SAVED)).toBeInTheDocument();
    expect(bodies.map((body) => body.version)).toEqual([4]);
    expect(bodies).toEqual([
      {
        version: 4,
        doctorId: 7,
        serviceId: 1,
        scheduledAt: "2027-03-08T08:00:00Z",
        durationMinutes: 45,
        status: "Confirmed",
        reason: "Synthetic check-up",
        notes: "Colleague's note, seen",
      },
    ]);
    expect(requests.filter((request) => request.includes("/Appointment/51"))).toEqual([
      "GET /api/Appointment/51",
      "PUT /api/Appointment/51",
    ]);
  });
});

describe("an edit sends the version it opened with, and a stale save says so @R-088", () => {
  it("EditAppointment_FinalNotesOnly_SendsTheVersionItOpenedWith", async () => {
    fixClock();
    signedInAs(["Nurse"]);
    const current = appointment(66, "2027-02-22T08:00:00Z", "Completed", { version: 6 });
    answer({ list: [{ ...current, version: 5 }] });
    const bodies = answerEdit(current, () => ({ ...current, version: 7 }));
    const { user } = renderWithStore(<Appointment />);
    await openEdit(user, 66);

    await user.type(screen.getByLabelText("Notes"), ", letter sent");
    await user.click(screen.getByRole("button", { name: "Save" }));

    expect(await screen.findByText(SAVED)).toBeInTheDocument();
    expect(bodies.map((body) => body.version)).toEqual([6]);
    expect(bodies).toEqual([
      {
        version: 6,
        doctorId: 7,
        serviceId: 1,
        scheduledAt: "2027-02-22T08:00:00Z",
        durationMinutes: 45,
        status: "Completed",
        reason: "Synthetic check-up",
        notes: "Synthetic note, letter sent",
      },
    ]);
  });

  it("EditAppointment_Stale409_ShowsTheReasonKeepsTheInputAndReloadsTheList", async () => {
    fixClock();
    signedInAs(["Nurse"]);
    const requests = recordRequests();
    const opened = appointment(51, "2027-03-08T08:00:00Z", "Scheduled", { version: 1 });
    answer({ list: [opened] });
    const bodies = answerEdit(opened, () => problem(409, "Conflict", STALE));
    const { user } = renderWithStore(<Appointment />);
    await openEdit(user, 51);
    // A colleague confirms it while the form is open: from now on the API lists it as Confirmed, version 2.
    server.use(
      http.get(`${API}/Appointment`, () =>
        HttpResponse.json([appointment(51, "2027-03-08T08:00:00Z", "Confirmed", { version: 2 })]),
      ),
    );

    await user.type(screen.getByLabelText("Notes"), ", seen");
    await user.click(screen.getByRole("button", { name: "Save" }));

    expect(await screen.findByText(STALE)).toBeInTheDocument();
    expect(bodies.map((body) => body.version)).toEqual([1]); // the save was based on the version it opened with
    await waitFor(() => expect(cells(rowOf(51))[5]).toBe("Confirmed"));
    expect(listQueries(requests)).toHaveLength(2);
    expect(within(screen.getByRole("dialog")).getByText("Edit appointment")).toBeInTheDocument();
    expect(screen.getByLabelText("Notes")).toHaveValue("Synthetic note, seen");
  });

  it("EditAppointment_SaveUnreachable_ShowsTheNetworkReasonAndDoesNotReloadTheList", async () => {
    fixClock();
    signedInAs(["Nurse"]);
    const requests = recordRequests();
    const stored = appointment(51, "2027-03-08T08:00:00Z", "Scheduled", { version: 2 });
    answer({ list: [stored] });
    const bodies = answerEdit(stored, () => HttpResponse.error());
    const settled = trackDispatches();
    const { user } = renderWithStore(<Appointment />);
    await openEdit(user, 51);

    await user.click(screen.getByRole("button", { name: "Save" }));

    // A failure without an answer has no status: it says why and does not reload (only a 409 reloads, R-088).
    expect(await screen.findByText(UNREACHABLE)).toBeInTheDocument();
    await settled();
    expect(bodies).toHaveLength(1); // precondition: the save was sent
    expect(listQueries(requests)).toHaveLength(1);
    expect(screen.getByLabelText("Notes")).toHaveValue("Synthetic note");
  });

  it("EditAppointment_Refused400_ShowsTheReasonAndDoesNotReloadTheList", async () => {
    fixClock();
    signedInAs(["Nurse"]);
    const requests = recordRequests();
    const stored = appointment(51, "2027-03-08T08:00:00Z", "Scheduled", { version: 2 });
    answer({ list: [stored] });
    answerEdit(stored, () => problem(400, "Bad Request", PAST));
    const settled = trackDispatches();
    const { user } = renderWithStore(<Appointment />);
    await openEdit(user, 51);

    await user.click(screen.getByRole("button", { name: "Save" }));

    expect(await screen.findByText(PAST)).toBeInTheDocument();
    await settled();
    expect(listQueries(requests)).toHaveLength(1); // positive control: the stale test above sees the reload
    expect(screen.getByLabelText("Notes")).toHaveValue("Synthetic note");
  });
});

describe("a refused edit or cancellation shows its real outcome @R-062", () => {
  it("EditAppointment_LoadFails_ShowsReasonAndOpensNoForm", async () => {
    signedInAs(["Nurse"]);
    const requests = recordRequests();
    answer({ list: [appointment(51, "2027-03-08T08:00:00Z", "Scheduled")] });
    server.use(http.get(`${API}/Appointment/51`, () => problem(404, "Not Found", "Appointment with ID 51 not found")));
    const { user } = renderWithStore(<Appointment />);

    await user.click(within(await findRow(51)).getByRole("button", { name: "Edit" }));

    expect(await screen.findByText("Appointment with ID 51 not found")).toBeInTheDocument();
    expect(screen.queryByLabelText("Notes")).toBeNull();
    expect(writes(requests)).toEqual([]);
  });

  it("EditAppointment_MoveRefused409_ShowsReasonAndKeepsTheRow", async () => {
    await inBrowserTimeZone("Europe/Sarajevo", async () => {
      fixClock();
      signedInAs(["Nurse"]);
      const stored = appointment(51, "2027-03-08T08:00:00Z", "Confirmed");
      answer({ list: [stored] });
      answerEdit(stored, () => problem(409, "Conflict", SLOT_TAKEN));
      const { user } = renderWithStore(<Appointment />);
      await openEdit(user, 51);

      await user.clear(screen.getByLabelText("Time"));
      await user.type(screen.getByLabelText("Time"), "10:00");
      await user.click(screen.getByRole("button", { name: "Save" }));

      expect(await screen.findByText(SLOT_TAKEN)).toBeInTheDocument();
      expect(cells(rowOf(51))).toEqual([
        "2027-03-08 09:00",
        "Test Patient 51",
        "Test Doctor",
        services[0].name,
        "45 min",
        "Confirmed",
      ]);
    });
  });

  it("CancelAppointment_Refused409_ShowsReasonAndKeepsTheStatus", async () => {
    signedInAs(["Nurse"]);
    answer({ list: [appointment(61, "2027-03-01T08:01:00Z", "Scheduled")] });
    server.use(http.post(`${API}/Appointment/61/cancel`, () => problem(409, "Conflict", STARTED)));
    fixClock();
    const { user } = renderWithStore(<Appointment />);
    await user.click(within(await findRow(61)).getByRole("button", { name: "Cancel" }));

    await user.click(await screen.findByRole("button", { name: "Cancel appointment" }));

    expect(await screen.findByText(STARTED)).toBeInTheDocument();
    expect(cells(rowOf(61))[5]).toBe("Scheduled");
  });

  it("CancelAppointment_Scheduled_ShowsCancelledAndNoCancelAction", async () => {
    fixClock();
    signedInAs(["Patient"]);
    const requests = recordRequests();
    const scheduled = appointment(61, "2027-03-01T08:01:00Z", "Scheduled");
    answer({ list: [scheduled], me: 31 });
    server.use(
      http.post(`${API}/Appointment/61/cancel`, () => HttpResponse.json({ ...scheduled, status: "Cancelled" })),
    );
    const { user } = renderWithStore(<Appointment />);
    await user.click(within(await findRow(61)).getByRole("button", { name: "Cancel" }));

    await user.click(await screen.findByRole("button", { name: "Cancel appointment" }));

    expect(await screen.findByText(CANCELLED)).toBeInTheDocument();
    expect(cells(rowOf(61))[5]).toBe("Cancelled");
    expect(within(rowOf(61)).queryByRole("button", { name: "Cancel" })).toBeNull();
    expect(writes(requests)).toEqual(["POST /api/Appointment/61/cancel"]);
  });

  it("CancelAppointment_Dismissed_SendsNothing", async () => {
    fixClock();
    signedInAs(["Nurse"]);
    const requests = recordRequests();
    answer({ list: [appointment(61, "2027-03-01T08:01:00Z", "Scheduled")] });
    const settled = trackDispatches();
    const { user } = renderWithStore(<Appointment />);
    await user.click(within(await findRow(61)).getByRole("button", { name: "Cancel" }));

    await user.click(await screen.findByRole("button", { name: "Keep" }));
    await settled();

    expect(writes(requests)).toEqual([]);
    expect(cells(rowOf(61))[5]).toBe("Scheduled");
  });
});

describe("a moved appointment shows the status the API gave it @R-065", () => {
  it("EditAppointment_Moved_SendsTheNewTimeAndShowsScheduled", async () => {
    await inBrowserTimeZone("Europe/Sarajevo", async () => {
      fixClock();
      signedInAs(["Nurse"]);
      const stored = appointment(51, "2027-03-08T08:00:00Z", "Confirmed");
      answer({ list: [stored] });
      // The API stores a moved appointment as Scheduled, whatever status was asked for (AppointmentService.cs:142).
      const bodies = answerEdit(stored, () => ({
        ...stored,
        scheduledAt: "2027-03-08T09:00:00Z",
        status: "Scheduled",
      }));
      const { user } = renderWithStore(<Appointment />);
      await openEdit(user, 51);

      await user.clear(screen.getByLabelText("Time"));
      await user.type(screen.getByLabelText("Time"), "10:00");
      await user.click(screen.getByRole("button", { name: "Save" }));

      expect(await screen.findByText(SAVED)).toBeInTheDocument();
      expect(bodies.map((body) => (body as { scheduledAt: string }).scheduledAt)).toEqual([
        "2027-03-08T10:00:00+01:00",
      ]);
      expect(cells(rowOf(51))[0]).toBe("2027-03-08 10:00");
      expect(cells(rowOf(51))[5]).toBe("Scheduled");
    });
  });
});

// Clock at 08:00Z: 61 starts in a minute, 62 and 65 start exactly now, 63 started a minute ago, 66 and 67 are past.
const STATES = [
  appointment(61, "2027-03-01T08:01:00Z", "Scheduled"),
  appointment(62, "2027-03-01T08:00:00Z", "Confirmed"),
  appointment(63, "2027-03-01T07:59:00Z", "Scheduled"),
  appointment(64, "2027-03-01T08:01:00Z", "Cancelled"),
  appointment(65, "2027-03-01T08:00:00Z", "Cancelled"),
  appointment(66, "2027-02-22T08:00:00Z", "Completed"),
  appointment(67, "2027-02-22T09:00:00Z", "NoShow"),
];

describe("each role sees only the actions its role and the appointment's state allow @R-067", () => {
  const admin = {
    61: ["Edit", "Cancel"],
    62: ["Edit"],
    63: ["Edit"],
    64: ["Edit", "Correct status"],
    65: ["Edit"],
    66: ["Edit", "Correct status"],
    67: ["Edit", "Correct status"],
  };
  const staff = {
    61: ["Edit", "Cancel"],
    62: ["Edit"],
    63: ["Edit"],
    64: ["Edit"],
    65: ["Edit"],
    66: ["Edit"],
    67: ["Edit"],
  };
  const patientOnly = { 61: ["Cancel"], 62: [], 63: [], 64: [], 65: [], 66: [], 67: [] };
  const rows: { roles: HospitalRole[]; me?: number; actions: Record<number, string[]> }[] = [
    { roles: ["Admin"], actions: admin },
    { roles: ["Doctor"], actions: staff },
    { roles: ["Nurse"], actions: staff },
    { roles: ["Patient"], me: 31, actions: patientOnly },
  ];

  it.each(rows)("AppointmentsPage_RowActions_FollowRoleAndState ($roles)", async ({ roles, me, actions }) => {
    fixClock();
    signedInAs(roles);
    answer({ list: STATES, me });
    renderWithStore(<Appointment />);
    await findRow(67);

    const shown = Object.fromEntries(
      STATES.map(({ id }) => [
        id,
        within(rowOf(id))
          .queryAllByRole("button")
          .map((button) => button.getAttribute("aria-label")),
      ]),
    );
    // The Admin row holds every action, so each absence elsewhere could have failed (rule 4). Never Delete (Q-102 1).
    expect(shown).toEqual(actions);
    expect(screen.getAllByRole("button", { name: /^Book/ }).map((button) => button.textContent?.trim())).toEqual([
      "Book an appointment",
    ]);
  });

  const rows4 = [
    { roles: ["Nurse"] as HospitalRole[], id: 61, choices: ["Cancelled", "Confirmed", "Scheduled"] },
    { roles: ["Nurse"] as HospitalRole[], id: 62, choices: ["Confirmed", "NoShow", "Scheduled"] },
    { roles: ["Admin"] as HospitalRole[], id: 62, choices: ["Confirmed", "NoShow", "Scheduled"] },
    { roles: ["Doctor"] as HospitalRole[], id: 62, choices: ["Completed", "Confirmed", "NoShow", "Scheduled"] },
    { roles: ["Doctor"] as HospitalRole[], id: 61, choices: ["Cancelled", "Confirmed", "Scheduled"] },
    { roles: ["Doctor"] as HospitalRole[], id: 66, choices: ["Completed"] },
  ];
  it.each(rows4)("EditAppointment_StatusChoices_FollowRoleAndStart ($roles, $id)", async ({ roles, id, choices }) => {
    fixClock();
    signedInAs(roles);
    answer({ list: STATES });
    server.use(http.get(`${API}/Appointment/${id}`, () => HttpResponse.json(STATES.find((row) => row.id === id))));
    const { user } = renderWithStore(<Appointment />);

    await openEdit(user, id);

    expect(statusChoices()).toEqual(choices);
  });

  const rows5 = [
    { id: 66, targets: ["NoShow"] },
    { id: 67, targets: ["Completed"] },
    { id: 64, targets: ["Scheduled"] },
  ];
  it.each(rows5)("CorrectStatus_ChoicesFollowTheFinalStatus ($id)", async ({ id, targets }) => {
    fixClock();
    signedInAs(["Admin"]);
    answer({ list: STATES });
    const { user } = renderWithStore(<Appointment />);

    await user.click(within(await findRow(id)).getByRole("button", { name: "Correct status" }));

    expect(await screen.findByLabelText("Reason for the correction")).toBeInTheDocument();
    expect(statusChoices()).toEqual(targets);
  });
});

describe("a status correction needs a reason of 10 characters @R-062", () => {
  /** Opens the correction of the Completed appointment 66 as an Admin and records what the API receives. */
  async function correctWith(typed: string) {
    fixClock();
    signedInAs(["Admin"]);
    const requests = recordRequests();
    const bodies: unknown[] = [];
    const completed = STATES.find((row) => row.id === 66)!;
    answer({ list: STATES });
    server.use(
      http.post(`${API}/Appointment/66/correct-status`, async ({ request }) => {
        bodies.push(await request.json());
        return HttpResponse.json({ ...completed, status: "NoShow" });
      }),
    );
    const settled = trackDispatches();
    const { user } = renderWithStore(<Appointment />);
    await user.click(within(await findRow(66)).getByRole("button", { name: "Correct status" }));
    await user.type(await screen.findByLabelText("Reason for the correction"), typed);
    await user.click(screen.getByRole("button", { name: "Correct" }));
    return { requests, bodies, settled };
  }

  it("CorrectStatus_Reason9Characters_SendsNothing", async () => {
    const { requests, bodies, settled } = await correctWith("012345678");

    expect(await screen.findByText("The reason needs at least 10 characters")).toBeInTheDocument();
    await settled();
    expect(writes(requests)).toEqual([]);
    expect(bodies).toEqual([]);
  });

  it("CorrectStatus_Reason10Characters_SendsTheStatusAndTheReason", async () => {
    const { requests, bodies } = await correctWith("0123456789");

    expect(await screen.findByText(CORRECTED)).toBeInTheDocument();
    expect(cells(rowOf(66))[5]).toBe("NoShow");
    expect(screen.queryByRole("dialog")).toBeNull();
    expect(writes(requests)).toEqual(["POST /api/Appointment/66/correct-status"]);
    expect(bodies).toEqual([{ status: "NoShow", reason: "0123456789" }]);
  });
});

describe("a list that fails to load says so @R-064", () => {
  const rows7 = [
    { name: "network failure", reply: () => HttpResponse.error(), shown: UNREACHABLE },
    { name: "empty 403", reply: () => new HttpResponse(null, { status: 403 }), shown: NOT_ALLOWED },
  ];
  it.each(rows7)(
    "AppointmentsPage_ListFails_KeepsTheErrorAfterTheToastAndShowsNoTable ($name)",
    async ({ reply, shown }) => {
      signedInAs(["Nurse"]);
      answer({ list: reply });
      renderWithStore(<Appointment />);
      expect(await screen.findByRole("alert")).toBeInTheDocument();
      // The toast says it too; the alert below the filters is what stays.
      await waitFor(() => expect(screen.getAllByText(shown)).toHaveLength(2));

      await act(async () => message.destroy());

      expect(screen.getByRole("alert").textContent).toBe(`The appointments could not be loaded.${shown}`);
      expect(screen.queryByRole("table")).toBeNull();
    },
  );
});

describe("reason, notes and names stay inside the page @R-090", () => {
  it("AppointmentsPage_KeepsReasonNotesAndNamesOutOfUrlTitleAndStorage", async () => {
    signedInAs(["Nurse"]);
    const listed = appointment(51, "2027-03-08T08:00:00Z", "Scheduled", {
      patientName: "Test Patient 51 Unique",
      reason: "Synthetic reason Unique",
      notes: "Synthetic note Unique",
    });
    answer({ list: [listed] });
    server.use(http.get(`${API}/Appointment/51`, () => HttpResponse.json(listed)));
    const { user } = renderWithStore(<Appointment />);
    await choose(user, "Filter by patient", "Test Patient 31 (1985-05-20)");
    await openEdit(user, 51);

    // Positive control: the texts are on the page, so their absence below could have failed (rule 4).
    expect(screen.getByLabelText("Reason")).toHaveValue("Synthetic reason Unique");
    expect(screen.getByLabelText("Notes")).toHaveValue("Synthetic note Unique");
    const stored = [localStorage, sessionStorage]
      .flatMap((storage) => Object.keys(storage).map((key) => storage.getItem(key)))
      .join(" ");
    for (const place of [window.location.href, document.title, stored])
      expect([place.includes("Unique"), place.includes("Test Patient")]).toEqual([false, false]);
  });
});

describe("a patient gets Book only once their own record is known @R-067", () => {
  it("AppointmentsPage_PatientRecordPending_OffersBookOnlyAfterItIsKnown", async () => {
    signedInAs(["Patient"]);
    let release!: () => void;
    const answered = new Promise<void>((resolve) => {
      release = resolve;
    });
    answer({ list: [] });
    server.use(
      http.get(`${API}/User/me`, async () => {
        await answered;
        return HttpResponse.json(meDto(31));
      }),
    );
    const { container } = renderWithStore(<Appointment />);
    await screen.findByText("Appointments");

    expect(screen.queryByRole("button", { name: "Book an appointment" })).toBeNull();
    // The table says it is loading while the record is looked up, instead of reading as "no appointments" (R-064).
    expect(container.querySelectorAll('[aria-busy="true"]')).toHaveLength(1);
    release();
    // Positive control: the same page offers Book once the record is known (rule 4).
    expect(await screen.findByRole("button", { name: "Book an appointment" })).toBeInTheDocument();
  });

  it("AppointmentsPage_PatientRecordFails_ShowsTheReasonAndOffersNoBooking", async () => {
    signedInAs(["Patient"]);
    const requests = recordRequests();
    answer({ list: [] });
    server.use(http.get(`${API}/User/me`, () => HttpResponse.error()));
    const settled = trackDispatches();
    renderWithStore(<Appointment />);

    expect(await screen.findByText(UNREACHABLE)).toBeInTheDocument();
    await settled();
    expect(screen.queryByRole("button", { name: "Book an appointment" })).toBeNull();
    expect(requests.filter((request) => request.startsWith("GET /api/Appointment"))).toEqual([]);
  });
});

describe("the list is in time order and says while it loads @R-065 @R-064", () => {
  it("AppointmentsPage_List_IsSortedByTime", async () => {
    signedInAs(["Nurse"]);
    answer({
      list: [
        appointment(53, "2027-03-03T08:00:00Z", "Scheduled"),
        appointment(51, "2027-03-01T09:00:00Z", "Scheduled"),
        appointment(52, "2027-03-02T08:00:00Z", "Scheduled"),
      ],
    });
    renderWithStore(<Appointment />);
    await findRow(53);

    expect(
      screen
        .getAllByRole("row", { name: /Test Patient/ })
        .map((row) => within(row).getAllByRole("cell")[1].textContent),
    ).toEqual(["Test Patient 51", "Test Patient 52", "Test Patient 53"]);
  });

  it("AppointmentsPage_ListPending_ShowsItIsLoading", async () => {
    signedInAs(["Nurse"]);
    let release!: () => void;
    const answered = new Promise<void>((resolve) => {
      release = resolve;
    });
    answer({ list: [] });
    server.use(
      http.get(`${API}/Appointment`, async () => {
        await answered;
        return HttpResponse.json([appointment(51, "2027-03-01T09:00:00Z", "Scheduled")]);
      }),
    );
    const { container } = renderWithStore(<Appointment />);
    await screen.findByText("Appointments");

    // antd marks a loading table busy; an empty table that is still loading never reads as "no appointments".
    // antd's Spin turns busy one timer tick after the table's loading prop and clears it in an effect after the render
    // (antd/es/spin/index.js), so each is waited for: asserted at once, the test passed only when an earlier test had
    // left that tick behind (issue #112). The answer is held, so the list is still loading while this waits.
    await waitFor(() => expect(container.querySelectorAll('[aria-busy="true"]')).toHaveLength(1));
    release();
    await findRow(51);
    await waitFor(() => expect(container.querySelectorAll('[aria-busy="true"]')).toHaveLength(0));
  });
});

describe("the forms refuse what the API would refuse, before a request @R-062", () => {
  it("BookAppointment_EmptyForm_ShowsEveryRequiredMessageAndSendsNothing", async () => {
    signedInAs(["Nurse"]);
    const requests = recordRequests();
    answer({ list: [] });
    const settled = trackDispatches();
    const { user } = renderWithStore(<Appointment />);
    await user.click(await screen.findByRole("button", { name: "Book an appointment" }));
    await user.clear(screen.getByLabelText("Duration (minutes)"));

    await user.click(screen.getByRole("button", { name: "Book" }));

    for (const text of [
      "Please choose the patient",
      "Please choose the doctor",
      "Please enter the date",
      "Please enter the time",
      "Please enter the duration",
    ])
      expect(await screen.findByText(text)).toBeInTheDocument();
    await settled();
    expect(writes(requests)).toEqual([]);
  });

  const bookingLimits = [
    { field: "Duration (minutes)", typed: "4", shown: "The duration is 5 to 480 minutes" },
    { field: "Duration (minutes)", typed: "481", shown: "The duration is 5 to 480 minutes" },
    { field: "Reason", typed: "r".repeat(501), shown: "The reason can have at most 500 characters" },
  ];
  it.each(bookingLimits)(
    "BookAppointment_OverTheLimit_ShowsTheRuleAndSendsNothing ($field, $typed.length)",
    async ({ field, typed, shown }) => {
      signedInAs(["Nurse"]);
      const requests = recordRequests();
      answer({ list: [] });
      const settled = trackDispatches();
      const { user } = renderWithStore(<Appointment />);
      await fillBooking(user, { date: "2027-04-01", time: "09:00" });
      await user.clear(screen.getByLabelText(field));
      await user.click(screen.getByLabelText(field));
      await user.paste(typed);

      await user.click(screen.getByRole("button", { name: "Book" }));

      expect(await screen.findByText(shown)).toBeInTheDocument();
      await settled();
      expect(writes(requests)).toEqual([]);
    },
  );

  it("EditAppointment_Notes2001Characters_ShowsTheRuleAndSendsNothing", async () => {
    signedInAs(["Nurse"]);
    const requests = recordRequests();
    const stored = appointment(51, "2027-03-08T08:00:00Z", "Scheduled");
    answer({ list: [stored] });
    answerEdit(stored, () => stored);
    const settled = trackDispatches();
    const { user } = renderWithStore(<Appointment />);
    await openEdit(user, 51);
    await user.clear(screen.getByLabelText("Notes"));
    await user.click(screen.getByLabelText("Notes"));
    await user.paste("n".repeat(2001));

    await user.click(screen.getByRole("button", { name: "Save" }));

    expect(await screen.findByText("The notes can have at most 2000 characters")).toBeInTheDocument();
    await settled();
    expect(writes(requests)).toEqual([]);
  });

  it("CorrectStatus_Reason501Characters_ShowsTheRuleAndSendsNothing", async () => {
    fixClock();
    signedInAs(["Admin"]);
    const requests = recordRequests();
    answer({ list: STATES });
    const settled = trackDispatches();
    const { user } = renderWithStore(<Appointment />);
    await user.click(within(await findRow(66)).getByRole("button", { name: "Correct status" }));
    await user.click(await screen.findByLabelText("Reason for the correction"));
    await user.paste("c".repeat(501));

    await user.click(screen.getByRole("button", { name: "Correct" }));

    expect(await screen.findByText("The reason can have at most 500 characters")).toBeInTheDocument();
    await settled();
    expect(writes(requests)).toEqual([]);
  });
});

describe("a double click saves once @R-122 @R-062", () => {
  it("BookAppointment_DoubleClick_SendsOnePost", async () => {
    signedInAs(["Nurse"]);
    let release!: () => void;
    const answered = new Promise<void>((resolve) => {
      release = resolve;
    });
    let arrived!: () => void;
    const firstPost = new Promise<void>((resolve) => {
      arrived = resolve;
    });
    const requests = recordRequests();
    answer({ list: [] });
    server.use(
      http.post(`${API}/Appointment`, async () => {
        arrived();
        await answered;
        return HttpResponse.json(appointment(70, "2027-04-01T07:00:00Z", "Scheduled"), { status: 201 });
      }),
    );
    const settled = trackDispatches();
    const { user } = renderWithStore(<Appointment />);
    await fillBooking(user, { date: "2027-04-01", time: "09:00" });
    const book = screen.getByRole("button", { name: "Book" });

    await clickTwiceBeforeARender(book, firstPost, "The first booking POST");

    expect(book).toHaveClass("ant-btn-loading"); // the first save runs and shows it (rule 18)
    release();
    await settled(); // every save the page dispatched has finished (rule 9)
    expect(writes(requests), "one booking request per double click").toEqual(["POST /api/Appointment"]);
    expect(await screen.findAllByText(BOOKED)).toHaveLength(1);
  });

  it("CorrectStatus_DoubleClick_SendsOnePost", async () => {
    fixClock();
    signedInAs(["Admin"]);
    let release!: () => void;
    const answered = new Promise<void>((resolve) => {
      release = resolve;
    });
    let arrived!: () => void;
    const firstPost = new Promise<void>((resolve) => {
      arrived = resolve;
    });
    const requests = recordRequests();
    const completed = STATES.find((row) => row.id === 66)!;
    answer({ list: STATES });
    server.use(
      http.post(`${API}/Appointment/66/correct-status`, async () => {
        arrived();
        await answered;
        return HttpResponse.json({ ...completed, status: "NoShow" });
      }),
    );
    const settled = trackDispatches();
    const { user } = renderWithStore(<Appointment />);
    await user.click(within(await findRow(66)).getByRole("button", { name: "Correct status" }));
    await user.type(await screen.findByLabelText("Reason for the correction"), "Marked by mistake");
    const correct = screen.getByRole("button", { name: "Correct" });

    await clickTwiceBeforeARender(correct, firstPost, "The first correction POST");

    expect(correct).toHaveClass("ant-btn-loading"); // the first save runs and shows it (rule 18)
    release();
    await settled(); // every save the page dispatched has finished (rule 9)
    expect(writes(requests), "one correction request per double click").toEqual([
      "POST /api/Appointment/66/correct-status",
    ]);
    expect(await screen.findAllByText(CORRECTED)).toHaveLength(1);
  });
});

describe("a late list answer never replaces the list asked for last @R-064", () => {
  /** The first list answer is held until released; every later one is answered at once. */
  function holdFirstList(first: () => Response, later: Dto[]) {
    let release!: () => void;
    const answered = new Promise<void>((resolve) => {
      release = resolve;
    });
    let calls = 0;
    answer({
      list: [],
    });
    server.use(
      http.get(`${API}/Appointment`, async ({ request }) => {
        if (new URL(request.url).searchParams.has("open")) return HttpResponse.json([]); // the count of unclosed visits
        calls += 1;
        if (calls > 1) return HttpResponse.json(later);
        await answered;
        return first();
      }),
    );
    return () => release();
  }
  const rows = [
    {
      name: "an older list",
      first: () => HttpResponse.json([appointment(51, "2027-03-01T09:00:00Z", "Scheduled")]),
    },
    { name: "an older failure", first: () => HttpResponse.error() },
  ];
  it.each(rows)("AppointmentsPage_LateAnswer_KeepsTheNewerList ($name)", async ({ first }) => {
    signedInAs(["Nurse"]);
    const release = holdFirstList(first, [appointment(52, "2027-04-01T09:00:00Z", "Scheduled")]);
    const settled = trackDispatches();
    const { user } = renderWithStore(<Appointment />);
    await user.clear(screen.getByLabelText("From"));
    await findRow(52);

    release();
    await settled();

    expect(
      screen.getAllByRole("row", { name: /Test Patient/ }).map((row) => row.textContent?.includes("Test Patient 52")),
    ).toEqual([true]);
    expect(screen.queryByRole("alert")).toBeNull();
  });
});

describe("the list shows every appointment, without pages @R-064", () => {
  it("AppointmentsPage_ElevenAppointments_AreAllShown", async () => {
    signedInAs(["Nurse"]);
    const eleven = Array.from({ length: 11 }, (_, index) =>
      appointment(80 + index, `2027-03-${String(10 + index).padStart(2, "0")}T09:00:00Z`, "Scheduled"),
    );
    answer({ list: eleven });
    renderWithStore(<Appointment />);
    await findRow(80);

    expect(screen.getAllByRole("row", { name: /Test Patient/ })).toHaveLength(11);
  });
});

describe("the drawer and the correction dialog open and close as asked @R-062", () => {
  it("BookAppointment_Closed_ShowsNoFormAndSendsNothing", async () => {
    signedInAs(["Nurse"]);
    const requests = recordRequests();
    answer({ list: [] });
    const { user } = renderWithStore(<Appointment />);
    await user.click(await screen.findByRole("button", { name: "Book an appointment" }));
    const drawer = screen.getByRole("dialog");
    expect(within(drawer).getByText("Book an appointment")).toBeInTheDocument();
    // The booking form has no status and no notes: those belong to an edit.
    expect([within(drawer).queryByLabelText("Status"), within(drawer).queryByLabelText("Notes")]).toEqual([null, null]);

    await user.click(within(drawer).getByRole("button", { name: "Close" }));

    expect(screen.queryByRole("dialog")).toBeNull();
    expect(writes(requests)).toEqual([]);
  });

  it("CorrectStatus_Closed_ShowsNoDialogAndSendsNothing", async () => {
    fixClock();
    signedInAs(["Admin"]);
    const requests = recordRequests();
    answer({ list: STATES });
    const { user } = renderWithStore(<Appointment />);
    await user.click(within(await findRow(66)).getByRole("button", { name: "Correct status" }));
    const dialog = await screen.findByRole("dialog");

    await user.click(within(dialog).getByRole("button", { name: "Close" }));

    expect(screen.queryByRole("dialog")).toBeNull();
    expect(writes(requests)).toEqual([]);
  });

  it("CorrectStatus_Refused409_ShowsTheReasonKeepsTheDialogAndCanBeSentAgain", async () => {
    fixClock();
    signedInAs(["Admin"]);
    const requests = recordRequests();
    const completed = STATES.find((row) => row.id === 66)!;
    let calls = 0;
    answer({ list: STATES });
    server.use(
      http.post(`${API}/Appointment/66/correct-status`, () => {
        calls += 1;
        return calls === 1
          ? problem(409, "Conflict", SLOT_TAKEN)
          : HttpResponse.json({ ...completed, status: "NoShow" });
      }),
    );
    const { user } = renderWithStore(<Appointment />);
    await user.click(within(await findRow(66)).getByRole("button", { name: "Correct status" }));
    await user.type(await screen.findByLabelText("Reason for the correction"), "Marked by mistake");

    await user.click(screen.getByRole("button", { name: "Correct" }));

    expect(await screen.findByText(SLOT_TAKEN)).toBeInTheDocument();
    expect(cells(rowOf(66))[5]).toBe("Completed");
    await user.click(screen.getByRole("button", { name: "Correct" }));
    expect(await screen.findByText(CORRECTED)).toBeInTheDocument();
    expect(writes(requests)).toEqual([
      "POST /api/Appointment/66/correct-status",
      "POST /api/Appointment/66/correct-status",
    ]);
  });

  it("CorrectStatus_NoReason_ShowsTheRequiredMessageAndSendsNothing", async () => {
    fixClock();
    signedInAs(["Admin"]);
    const requests = recordRequests();
    answer({ list: STATES });
    const settled = trackDispatches();
    const { user } = renderWithStore(<Appointment />);
    await user.click(within(await findRow(66)).getByRole("button", { name: "Correct status" }));
    await screen.findByLabelText("Reason for the correction");

    await user.click(screen.getByRole("button", { name: "Correct" }));

    expect(await screen.findByText("Please give the reason")).toBeInTheDocument();
    await settled();
    expect(writes(requests)).toEqual([]);
  });

  it("BookAppointment_RefusedThenRetried_SendsTheSecondRequest", async () => {
    signedInAs(["Nurse"]);
    const requests = recordRequests();
    let calls = 0;
    answer({ list: [] });
    server.use(
      http.post(`${API}/Appointment`, () => {
        calls += 1;
        return calls === 1
          ? problem(409, "Conflict", SLOT_TAKEN)
          : HttpResponse.json(appointment(70, "2027-04-01T07:00:00Z", "Scheduled"), { status: 201 });
      }),
    );
    const { user } = renderWithStore(<Appointment />);
    await fillBooking(user, { date: "2027-04-01", time: "09:00" });
    await user.click(screen.getByRole("button", { name: "Book" }));
    expect(await screen.findByText(SLOT_TAKEN)).toBeInTheDocument();

    await user.click(screen.getByRole("button", { name: "Book" }));

    expect(await screen.findByText(BOOKED)).toBeInTheDocument();
    expect(writes(requests)).toEqual(["POST /api/Appointment", "POST /api/Appointment"]);
  });
});

describe("the booking and edit bodies carry what the user left or cleared @R-059", () => {
  it("BookAppointment_UntouchedDurationAndPaddedReason_Sends30AndTheTrimmedReason", async () => {
    await inBrowserTimeZone("Europe/Sarajevo", async () => {
      signedInAs(["Nurse"]);
      const bodies: unknown[] = [];
      answer({ list: [] });
      server.use(
        http.post(`${API}/Appointment`, async ({ request }) => {
          bodies.push(await request.json());
          return HttpResponse.json(appointment(70, "2027-04-01T07:00:00Z", "Scheduled"), { status: 201 });
        }),
      );
      const { user } = renderWithStore(<Appointment />);
      await user.click(await screen.findByRole("button", { name: "Book an appointment" }));
      await choose(user, "Patient", "Test Patient 31 (1985-05-20)");
      await choose(user, "Doctor", "Test Doctor");
      await user.type(screen.getByLabelText("Date"), "2027-04-01");
      await user.type(screen.getByLabelText("Time"), "09:00");
      await user.type(screen.getByLabelText("Reason"), "  Synthetic check-up  ");

      await user.click(screen.getByRole("button", { name: "Book" }));

      expect(await screen.findByText(BOOKED)).toBeInTheDocument();
      expect(bodies).toEqual([
        {
          patientId: 31,
          doctorId: 7,
          serviceId: null,
          scheduledAt: "2027-04-01T09:00:00+02:00",
          durationMinutes: 30,
          reason: "Synthetic check-up",
        },
      ]);
    });
  });

  it("BookAppointment_NoReason_SendsNull", async () => {
    await inBrowserTimeZone("Europe/Sarajevo", async () => {
      signedInAs(["Patient"]);
      const bodies: unknown[] = [];
      answer({ list: [], me: 31 });
      server.use(
        http.post(`${API}/Appointment`, async ({ request }) => {
          bodies.push(await request.json());
          return HttpResponse.json(appointment(70, "2027-04-01T07:00:00Z", "Scheduled"), { status: 201 });
        }),
      );
      const { user } = renderWithStore(<Appointment />);
      await user.click(await screen.findByRole("button", { name: "Book an appointment" }));
      await choose(user, "Doctor", "Test Doctor");
      await user.type(screen.getByLabelText("Date"), "2027-04-01");
      await user.type(screen.getByLabelText("Time"), "09:00");

      await user.click(screen.getByRole("button", { name: "Book" }));

      expect(await screen.findByText(BOOKED)).toBeInTheDocument();
      expect(bodies).toEqual([
        {
          patientId: 31,
          doctorId: 7,
          serviceId: null,
          scheduledAt: "2027-04-01T09:00:00+02:00",
          durationMinutes: 30,
          reason: null,
        },
      ]);
    });
  });

  it("EditAppointment_NotesCleared_SendsNull", async () => {
    fixClock();
    signedInAs(["Nurse"]);
    const stored = appointment(51, "2027-03-08T08:00:00Z", "Scheduled");
    answer({ list: [stored] });
    const bodies = answerEdit(stored, () => stored);
    const { user } = renderWithStore(<Appointment />);
    await openEdit(user, 51);

    await user.clear(screen.getByLabelText("Notes"));
    await user.click(screen.getByRole("button", { name: "Save" }));

    expect(await screen.findByText(SAVED)).toBeInTheDocument();
    expect(bodies.map((body) => body.notes)).toEqual([null]);
  });

  it("EditAppointment_DateMoved_SendsTheNewDay", async () => {
    await inBrowserTimeZone("Europe/Sarajevo", async () => {
      fixClock();
      signedInAs(["Nurse"]);
      const stored = appointment(51, "2027-03-08T08:00:00Z", "Confirmed");
      answer({ list: [stored] });
      const bodies = answerEdit(stored, () => ({
        ...stored,
        scheduledAt: "2027-03-09T08:00:00Z",
        status: "Scheduled",
      }));
      const { user } = renderWithStore(<Appointment />);
      await openEdit(user, 51);

      await user.clear(screen.getByLabelText("Date"));
      await user.type(screen.getByLabelText("Date"), "2027-03-09");
      await user.click(screen.getByRole("button", { name: "Save" }));

      expect(await screen.findByText(SAVED)).toBeInTheDocument();
      expect(bodies.map((body) => body.scheduledAt)).toEqual(["2027-03-09T09:00:00+01:00"]);
    });
  });

  const lockRows = [
    { name: "Completed", stored: appointment(66, "2027-02-22T08:00:00Z", "Completed"), locked: true },
    { name: "Scheduled", stored: appointment(61, "2027-03-01T08:01:00Z", "Scheduled"), locked: false },
  ];
  it.each(lockRows)("EditAppointment_LocksEverythingButNotesOnlyWhenFinal ($name)", async ({ stored, locked }) => {
    fixClock();
    signedInAs(["Nurse"]);
    answer({ list: [stored] });
    answerEdit(stored, () => stored);
    const { user } = renderWithStore(<Appointment />);

    await openEdit(user, stored.id);

    const fields = ["Date", "Time", "Reason"].map(
      (label) => (screen.getByLabelText(label) as HTMLInputElement).disabled,
    );
    expect(fields).toEqual([locked, locked, locked]);
    expect((screen.getByLabelText("Notes") as HTMLTextAreaElement).disabled).toBe(false);
  });
});

// RISK_REGISTER R-050, Q-218 (F-07.4). Unclosed: Scheduled or Confirmed, with a start before today in the browser's zone.
describe("visits nobody closed are counted and listed for staff @R-050 @R-064 @R-067 @R-088", () => {
  const UNCLOSED = [
    appointment(71, "2027-02-10T08:00:00Z", "Scheduled"),
    appointment(72, "2027-02-28T08:00:00Z", "Confirmed"),
  ];
  const UPCOMING = appointment(51, "2027-03-08T08:00:00Z", "Scheduled");
  const BEFORE_TODAY = { open: "true", to: "2027-02-28T23:59:59.999+01:00" };
  const BACK = "Back to the appointment list";
  const unclosedButton = () => screen.getByRole("button", { name: /^Unclosed appointments/ });
  const showsCount = (text: string) => waitFor(() => expect(unclosedButton().textContent).toBe(text));
  const patientsShown = () => screen.queryAllByRole("row", { name: /Test Patient/ }).map((row) => cells(row)[1]);
  const asNurse = () => {
    fixClock();
    signedInAs(["Nurse"]);
  };
  /** The API's unclosed visits; `closed` takes 72 off them, as a save or a colleague does. */
  function openVisits() {
    let rows = UNCLOSED;
    return {
      reply: () => HttpResponse.json(rows),
      closed: () => {
        rows = [UNCLOSED[0]];
      },
    };
  }

  const counts: { roles: HospitalRole[]; unclosed: Dto[]; shown: string }[] = [
    { roles: ["Admin"], unclosed: [], shown: "Unclosed appointments (0)" },
    { roles: ["Doctor"], unclosed: [UNCLOSED[0]], shown: "Unclosed appointments (1)" },
    { roles: ["Nurse"], unclosed: UNCLOSED, shown: "Unclosed appointments (2)" },
  ];
  it.each(counts)(
    "AppointmentsPage_Staff_ShowsHowManyVisitsAreUnclosed ($roles)",
    async ({ roles, unclosed, shown }) => {
      await inBrowserTimeZone("Europe/Sarajevo", async () => {
        fixClock();
        signedInAs(roles);
        const requests = recordRequests();
        const later = [52, 53].map((id) => appointment(id, `2027-03-${id - 40}T08:00:00Z`, "Scheduled"));
        answer({ list: [UPCOMING, ...later], unclosed });
        renderWithStore(<Appointment />);
        await findRow(51);

        await showsCount(shown);
        expect(unclosedQueries(requests)).toEqual([BEFORE_TODAY]);
        expect(patientsShown()).toEqual(["Test Patient 51", "Test Patient 52", "Test Patient 53"]);
      });
    },
  );

  it("UnclosedView_Opened_ListsUnclosedVisitsOldestFirstWithoutDates", async () => {
    await inBrowserTimeZone("Europe/Sarajevo", async () => {
      asNurse();
      const requests = recordRequests();
      answer({ list: [UPCOMING], unclosed: [...UNCLOSED].reverse() });
      const settled = trackDispatches();
      const { user } = renderWithStore(<Appointment />);
      await findRow(51);
      expect(screen.getByLabelText("From")).toBeInTheDocument(); // positive control (rule 4)

      await user.click(unclosedButton());
      await findRow(71);
      await settled();

      expect(patientsShown()).toEqual(["Test Patient 71", "Test Patient 72"]);
      expect([screen.queryByLabelText("From"), screen.queryByLabelText("To")]).toEqual([null, null]);
      expect(screen.getByLabelText("Filter by patient")).toBeInTheDocument();
      expect(screen.getByLabelText("Filter by doctor")).toBeInTheDocument();
      expect(within(rowOf(71)).getByRole("button", { name: "Edit" })).toBeInTheDocument();
      // The count of the page, then the count and the list of the view.
      expect(unclosedQueries(requests)).toEqual([BEFORE_TODAY, BEFORE_TODAY, BEFORE_TODAY]);
    });
  });

  it("UnclosedView_PatientFilter_NarrowsTheListNotTheCount", async () => {
    await inBrowserTimeZone("Europe/Sarajevo", async () => {
      asNurse();
      const requests = recordRequests();
      answer({ list: [], unclosed: (query) => HttpResponse.json(query.has("patientId") ? [UNCLOSED[0]] : UNCLOSED) });
      const settled = trackDispatches();
      const { user } = renderWithStore(<Appointment />);
      await user.click(unclosedButton());
      await findRow(72);

      await choose(user, "Filter by patient", "Test Patient 31 (1985-05-20)");
      await settled();

      expect(patientsShown()).toEqual(["Test Patient 71"]);
      expect(unclosedButton().textContent).toBe("Unclosed appointments (2)");
      expect(unclosedQueries(requests).slice(3)).toEqual([{ ...BEFORE_TODAY, patientId: "31" }]);
    });
  });

  it("UnclosedView_Left_RestoresTheFormerDates", async () => {
    await inBrowserTimeZone("Europe/Sarajevo", async () => {
      asNurse();
      const requests = recordRequests();
      answer({ list: [UPCOMING], unclosed: UNCLOSED });
      const settled = trackDispatches();
      const { user } = renderWithStore(<Appointment />);
      await user.type(screen.getByLabelText("To"), "2027-03-29");
      await user.click(unclosedButton());
      await findRow(71);
      // A filter changed while the dates are hidden must not erase them.
      await choose(user, "Filter by patient", "Test Patient 31 (1985-05-20)");

      await user.click(screen.getByRole("button", { name: BACK }));
      await findRow(51);
      await settled();

      expect(patientsShown()).toEqual(["Test Patient 51"]);
      expect(listQueries(requests).slice(-1)[0]).toEqual({
        patientId: "31",
        from: "2027-03-01T00:00:00+01:00",
        to: "2027-03-29T23:59:59.999+02:00",
      });
      expect(screen.getByLabelText("From")).toHaveValue("2027-03-01");
      expect(screen.getByLabelText("To")).toHaveValue("2027-03-29");
      expect(screen.queryByRole("button", { name: BACK })).toBeNull();
    });
  });

  it("UnclosedView_VisitClosed_LeavesTheListAndTheCount", async () => {
    asNurse();
    const visits = openVisits();
    answer({ list: [], unclosed: visits.reply });
    const bodies = answerEdit(UNCLOSED[1], (body) => {
      visits.closed();
      return { ...UNCLOSED[1], ...body, version: 2 } as Dto;
    });
    const settled = trackDispatches();
    const { user } = renderWithStore(<Appointment />);
    await user.click(unclosedButton());
    await openEdit(user, 72);
    await showsCount("Unclosed appointments (2)"); // before the act (rule 18)

    await chooseRadio(user, "NoShow");
    await user.click(screen.getByRole("button", { name: "Save" }));
    expect(await screen.findByText(SAVED)).toBeInTheDocument();
    await settled();

    expect(bodies.map((body) => body.status)).toEqual(["NoShow"]);
    expect(patientsShown()).toEqual(["Test Patient 71"]);
    expect(unclosedButton().textContent).toBe("Unclosed appointments (1)");
  });

  it("EditAppointment_SavedInTheNormalView_UpdatesTheCountAndKeepsTheRow", async () => {
    asNurse();
    const requests = recordRequests();
    const visits = openVisits();
    answer({ list: [UNCLOSED[1]], unclosed: visits.reply });
    answerEdit(UNCLOSED[1], (body) => {
      visits.closed();
      return { ...UNCLOSED[1], ...body, version: 2 } as Dto;
    });
    const settled = trackDispatches();
    const { user } = renderWithStore(<Appointment />);
    await openEdit(user, 72);
    await showsCount("Unclosed appointments (2)");

    await chooseRadio(user, "NoShow");
    await user.click(screen.getByRole("button", { name: "Save" }));
    expect(await screen.findByText(SAVED)).toBeInTheDocument();
    await settled();

    expect(unclosedButton().textContent).toBe("Unclosed appointments (1)");
    expect(listQueries(requests)).toHaveLength(1); // the row takes the PUT's answer; the list is not loaded again
    expect(cells(rowOf(72))[5]).toBe("NoShow");
  });

  it("UnclosedView_Stale409_ReloadsTheListAndTheCount", async () => {
    asNurse();
    const visits = openVisits();
    answer({ list: [], unclosed: visits.reply });
    answerEdit(UNCLOSED[1], () => problem(409, "Conflict", STALE));
    const settled = trackDispatches();
    const { user } = renderWithStore(<Appointment />);
    await user.click(unclosedButton());
    await openEdit(user, 72);
    await showsCount("Unclosed appointments (2)");
    visits.closed(); // a colleague closes it while the form is open

    await user.click(screen.getByRole("button", { name: "Save" }));
    expect(await screen.findByText(STALE)).toBeInTheDocument();
    await settled();

    expect(patientsShown()).toEqual(["Test Patient 71"]);
    expect(unclosedButton().textContent).toBe("Unclosed appointments (1)");
  });

  it("UnclosedAppointments_RequestFails_SaysUnavailableAndTheViewShowsTheError", async () => {
    asNurse();
    const popUps = vi.spyOn(message, "error");
    answer({ list: [UPCOMING], unclosed: () => HttpResponse.error() });
    const settled = trackDispatches();
    const { user } = renderWithStore(<Appointment />);
    await findRow(51);
    await showsCount("Unclosed appointments (unavailable)");

    await user.click(unclosedButton());
    expect((await screen.findByRole("alert")).textContent).toBe(`The appointments could not be loaded.${UNREACHABLE}`);
    await settled();

    expect(screen.queryByRole("table")).toBeNull();
    // Two counts of unclosed visits and one list failed: only the list pops up, which also shows that the spy sees pop-ups (rule 4).
    expect(popUps.mock.calls).toEqual([[UNREACHABLE]]);
  });

  it("AppointmentsPage_Patient_GetsNoUnclosedButtonAndSendsNoCount", async () => {
    fixClock();
    signedInAs(["Patient"]);
    const requests = recordRequests();
    answer({ list: [appointment(61, "2027-03-01T08:01:00Z", "Scheduled")], me: 31 });
    const settled = trackDispatches();
    renderWithStore(<Appointment />);
    await findRow(61);
    await settled();

    // Positive control: the staff test above finds one request and the button the same way (rule 4).
    expect(unclosedQueries(requests)).toEqual([]);
    expect(screen.queryByRole("button", { name: /^Unclosed appointments/ })).toBeNull();
  });

  it("UnclosedCount_LateAnswer_KeepsTheNewerCount", async () => {
    asNurse();
    let release!: () => void;
    const held = new Promise<void>((resolve) => {
      release = resolve;
    });
    let calls = 0;
    answer({
      list: [],
      unclosed: async () => {
        calls += 1;
        if (calls > 1) return HttpResponse.json(UNCLOSED);
        await held;
        return HttpResponse.json([]);
      },
    });
    const settled = trackDispatches();
    const { user } = renderWithStore(<Appointment />);
    expect(unclosedButton().textContent).toBe("Unclosed appointments (…)"); // not known yet: never a false 0

    await user.click(unclosedButton());
    await showsCount("Unclosed appointments (2)");
    release();
    await settled();

    expect(unclosedButton().textContent).toBe("Unclosed appointments (2)");
  });
});

// RISK_REGISTER R-055, Q-219 (F-12.2, F-12.4). To reassign: Scheduled or Confirmed, still ahead, with a doctor whose account
// is deactivated. The API decides which those are; the page asks from the present moment.
describe("appointments of deactivated doctors are counted and listed for staff @R-055 @R-064 @R-067 @R-088", () => {
  const TO_REASSIGN = [
    appointment(81, "2027-03-09T08:00:00Z", "Scheduled"),
    appointment(82, "2027-03-10T08:00:00Z", "Confirmed"),
  ];
  const UPCOMING = appointment(51, "2027-03-08T08:00:00Z", "Scheduled");
  const FROM_NOW = { open: "true", doctorInactive: "true", from: "2027-03-01T08:00:00.000Z" };
  const REFUSED = "This doctor takes no new appointments. Choose another doctor.";
  const BACK = "Back to the appointment list";
  const reassignButton = () => screen.getByRole("button", { name: /^Appointments to reassign/ });
  const unclosedButton = () => screen.getByRole("button", { name: /^Unclosed appointments/ });
  const showsCount = (text: string) => waitFor(() => expect(reassignButton().textContent).toBe(text));
  const patientsShown = () => screen.queryAllByRole("row", { name: /Test Patient/ }).map((row) => cells(row)[1]);
  const asNurse = () => {
    fixClock();
    signedInAs(["Nurse"]);
  };
  const cancelRow = async (user: User, id: number) => {
    await user.click(within(await findRow(id)).getByRole("button", { name: "Cancel" }));
    await user.click(await screen.findByRole("button", { name: "Cancel appointment" }));
  };

  const counts: { roles: HospitalRole[]; reassign: Dto[]; shown: string }[] = [
    { roles: ["Admin"], reassign: [], shown: "Appointments to reassign (0)" },
    { roles: ["Doctor"], reassign: [TO_REASSIGN[0]], shown: "Appointments to reassign (1)" },
    { roles: ["Nurse"], reassign: TO_REASSIGN, shown: "Appointments to reassign (2)" },
  ];
  it.each(counts)(
    "AppointmentsPage_Staff_ShowsHowManyAppointmentsToReassign ($roles)",
    async ({ roles, reassign, shown }) => {
      fixClock();
      signedInAs(roles);
      const requests = recordRequests();
      answer({ list: [UPCOMING], reassign });
      renderWithStore(<Appointment />);
      await findRow(51);

      await showsCount(shown);
      expect(reassignQueries(requests)).toEqual([FROM_NOW]);
      expect(patientsShown()).toEqual(["Test Patient 51"]);
    },
  );

  it("ReassignView_Opened_ListsThemOldestFirstWithoutDates", async () => {
    asNurse();
    const requests = recordRequests();
    answer({ list: [UPCOMING], reassign: [...TO_REASSIGN].reverse() });
    const settled = trackDispatches();
    const { user } = renderWithStore(<Appointment />);
    await findRow(51);
    expect(screen.getByLabelText("From")).toBeInTheDocument(); // positive control (rule 4)

    await user.click(reassignButton());
    await findRow(81);
    await settled();

    expect(patientsShown()).toEqual(["Test Patient 81", "Test Patient 82"]);
    expect([screen.queryByLabelText("From"), screen.queryByLabelText("To")]).toEqual([null, null]);
    expect(within(rowOf(81)).getByRole("button", { name: "Edit" })).toBeInTheDocument();
    expect(within(rowOf(81)).getByRole("button", { name: "Cancel" })).toBeInTheDocument();
    // The count of the page, then the count and the list of the view.
    expect(reassignQueries(requests)).toEqual([FROM_NOW, FROM_NOW, FROM_NOW]);
  });

  it("ReassignView_DoctorFilter_NarrowsTheListNotTheCount", async () => {
    asNurse();
    const requests = recordRequests();
    answer({
      list: [],
      reassign: (query) => HttpResponse.json(query.has("doctorId") ? [TO_REASSIGN[0]] : TO_REASSIGN),
    });
    const settled = trackDispatches();
    const { user } = renderWithStore(<Appointment />);
    await user.click(reassignButton());
    await findRow(82);

    await choose(user, "Filter by doctor", "Test Doctor");
    await settled();

    expect(patientsShown()).toEqual(["Test Patient 81"]);
    expect(reassignButton().textContent).toBe("Appointments to reassign (2)");
    expect(reassignQueries(requests).slice(3)).toEqual([{ ...FROM_NOW, doctorId: "7" }]);
  });

  /** What a user does with visit 82, and the text that shows it is done; the API then has only 81 left. */
  const changes: { name: string; done: string; act: (user: User, closed: () => void) => Promise<void> }[] = [
    {
      name: "given to another doctor",
      done: SAVED,
      act: async (user, closed) => {
        answerEdit(TO_REASSIGN[1], (body) => {
          closed();
          return { ...TO_REASSIGN[1], ...body, status: "Scheduled", version: 2 } as Dto;
        });
        await openEdit(user, 82);
        await choose(user, "Doctor", "Test Colleague");
        await user.click(screen.getByRole("button", { name: "Save" }));
      },
    },
    {
      name: "refused with 409",
      done: REFUSED,
      act: async (user, closed) => {
        answerEdit(TO_REASSIGN[1], () => {
          closed();
          return problem(409, "Conflict", REFUSED);
        });
        await openEdit(user, 82);
        await user.click(screen.getByRole("button", { name: "Save" }));
      },
    },
    {
      name: "cancelled",
      done: CANCELLED,
      act: async (user, closed) => {
        server.use(
          http.post(`${API}/Appointment/82/cancel`, () => {
            closed();
            return HttpResponse.json({ ...TO_REASSIGN[1], status: "Cancelled", version: 2 });
          }),
        );
        await cancelRow(user, 82);
      },
    },
    {
      name: "already cancelled by a colleague",
      done: "A Cancelled appointment cannot be cancelled",
      act: async (user, closed) => {
        server.use(
          http.post(`${API}/Appointment/82/cancel`, () => {
            closed();
            return problem(409, "Conflict", "A Cancelled appointment cannot be cancelled");
          }),
        );
        await cancelRow(user, 82);
      },
    },
  ];
  it.each(changes)("ReassignView_AfterAChange_ReloadsTheListAndTheCount ($name)", async ({ done, act: change }) => {
    asNurse();
    const requests = recordRequests();
    let rows = TO_REASSIGN;
    answer({ list: [], reassign: () => HttpResponse.json(rows) });
    server.use(
      http.get(`${API}/doctor`, () => HttpResponse.json([doctor, { ...doctor, id: 8, lastName: "Colleague" }])),
    );
    const settled = trackDispatches();
    const { user } = renderWithStore(<Appointment />);
    await user.click(reassignButton());
    await findRow(82);
    await showsCount("Appointments to reassign (2)"); // before the act (rule 18)
    await settled();
    const before = reassignQueries(requests).length;
    vi.setSystemTime(new Date("2027-03-01T08:05:00Z"));

    await change(user, () => {
      rows = [TO_REASSIGN[0]];
    });
    expect(await screen.findByText(done)).toBeInTheDocument();
    await showsCount("Appointments to reassign (1)");
    await settled();

    expect(patientsShown()).toEqual(["Test Patient 81"]);
    // Both ask from the moment of the change, not from when the page was opened.
    const later = { ...FROM_NOW, from: "2027-03-01T08:05:00.000Z" };
    expect(reassignQueries(requests).slice(before)).toEqual([later, later]);
  });

  it("CancelAppointment_InTheNormalView_UpdatesTheReassignCountAndKeepsTheRow", async () => {
    asNurse();
    const requests = recordRequests();
    let rows = [TO_REASSIGN[0]];
    answer({ list: [TO_REASSIGN[0]], reassign: () => HttpResponse.json(rows) });
    server.use(
      http.post(`${API}/Appointment/81/cancel`, () => {
        rows = [];
        return HttpResponse.json({ ...TO_REASSIGN[0], status: "Cancelled", version: 2 });
      }),
    );
    const settled = trackDispatches();
    const { user } = renderWithStore(<Appointment />);
    await showsCount("Appointments to reassign (1)");

    await cancelRow(user, 81);
    expect(await screen.findByText(CANCELLED)).toBeInTheDocument();
    await showsCount("Appointments to reassign (0)");
    await settled();

    expect(listQueries(requests)).toHaveLength(1); // the row takes the answer; the list is not loaded again
    expect(cells(rowOf(81))[5]).toBe("Cancelled");
  });

  it("ReassignView_AndUnclosedView_ReplaceEachOther_BackRestoresTheList", async () => {
    await inBrowserTimeZone("Europe/Sarajevo", async () => {
      asNurse();
      const requests = recordRequests();
      answer({
        list: [UPCOMING],
        unclosed: [appointment(71, "2027-02-10T08:00:00Z", "Scheduled")],
        reassign: [TO_REASSIGN[0]],
      });
      const settled = trackDispatches();
      const { user } = renderWithStore(<Appointment />);
      await findRow(51);

      await user.click(unclosedButton());
      await findRow(71);
      expect(patientsShown()).toEqual(["Test Patient 71"]);
      await user.click(reassignButton());
      await findRow(81);
      expect(patientsShown()).toEqual(["Test Patient 81"]);
      await user.click(screen.getByRole("button", { name: BACK }));
      await findRow(51);
      await settled();

      expect(patientsShown()).toEqual(["Test Patient 51"]);
      // The two lists never mix: each request carries exactly its own filter.
      const beforeToday = { open: "true", to: "2027-02-28T23:59:59.999+01:00" };
      expect(unclosedQueries(requests)).toEqual([beforeToday, beforeToday, beforeToday, beforeToday]);
      expect(reassignQueries(requests)).toEqual([FROM_NOW, FROM_NOW, FROM_NOW, FROM_NOW]);
      expect(listQueries(requests)).toEqual([
        { from: "2027-03-01T00:00:00+01:00" },
        { from: "2027-03-01T00:00:00+01:00" },
      ]);
      expect(screen.queryByRole("button", { name: BACK })).toBeNull();
    });
  });

  it("ReassignAppointments_RequestFails_SaysUnavailableAndTheViewShowsTheError", async () => {
    asNurse();
    answer({ list: [UPCOMING], reassign: () => HttpResponse.error() });
    const settled = trackDispatches();
    const { user } = renderWithStore(<Appointment />);
    await findRow(51);
    await showsCount("Appointments to reassign (unavailable)");
    expect(unclosedButton().textContent).toBe("Unclosed appointments (0)"); // one failed count does not hide the other

    await user.click(reassignButton());
    expect((await screen.findByRole("alert")).textContent).toBe(`The appointments could not be loaded.${UNREACHABLE}`);
    await settled();

    expect(screen.queryByRole("table")).toBeNull();
  });

  it("AppointmentsPage_Patient_GetsNoReassignButtonAndSendsNoCount", async () => {
    fixClock();
    signedInAs(["Patient"]);
    const requests = recordRequests();
    const own = appointment(61, "2027-03-09T08:00:00Z", "Scheduled");
    answer({ list: [own], me: 31 });
    server.use(
      http.post(`${API}/Appointment/61/cancel`, () => HttpResponse.json({ ...own, status: "Cancelled", version: 2 })),
    );
    const settled = trackDispatches();
    const { user } = renderWithStore(<Appointment />);

    await cancelRow(user, 61);
    expect(await screen.findByText(CANCELLED)).toBeInTheDocument();
    await settled();

    // Positive control: the staff tests above find the requests and the button the same way (rule 4).
    expect([...reassignQueries(requests), ...unclosedQueries(requests)]).toEqual([]);
    expect(screen.queryByRole("button", { name: /^Appointments to reassign/ })).toBeNull();
  });

  // ---------- The doctor choice (F-12.4) ----------

  const LEFT = { ...doctor, id: 8, lastName: "Departed", acceptsAppointments: false };
  const ALSO_LEFT = { ...doctor, id: 9, lastName: "Gone", acceptsAppointments: false };
  const withDoctors = (...doctors: (typeof doctor)[]) =>
    server.use(http.get(`${API}/doctor`, () => HttpResponse.json(doctors)));

  const bookers: { role: HospitalRole; me?: number }[] = [{ role: "Nurse" }, { role: "Patient", me: 31 }];
  it.each(bookers)("BookAppointment_DoctorWhoTakesNoAppointments_IsNotOffered ($role)", async ({ role, me }) => {
    fixClock();
    signedInAs([role]);
    answer({ list: [], me });
    withDoctors(doctor, LEFT);
    const settled = trackDispatches();
    const { user } = renderWithStore(<Appointment />);
    await user.click(await screen.findByRole("button", { name: "Book an appointment" }));
    await settled();

    await user.click(screen.getByLabelText("Doctor"));

    expect(await openOptions()).toEqual(["Test Doctor"]);
  });

  it("EditAppointment_CurrentDoctorTakesNoAppointments_StaysChosen_OtherInactiveOnesAreNotOffered", async () => {
    asNurse();
    const visit = { ...TO_REASSIGN[0], doctorId: 8, doctorName: "Test Departed" };
    answer({ list: [visit] });
    withDoctors(doctor, LEFT, ALSO_LEFT);
    const bodies = answerEdit(visit, (body) => ({ ...visit, ...body, version: 2 }) as Dto);
    const { user } = renderWithStore(<Appointment />);
    await openEdit(user, 81);

    await user.click(screen.getByLabelText("Doctor"));
    expect(await openOptions()).toEqual(["Test Doctor", "Test Departed"]);
    await user.click(screen.getByRole("button", { name: "Save" }));
    expect(await screen.findByText(SAVED)).toBeInTheDocument();

    expect(bodies.map((body) => body.doctorId)).toEqual([8]);
  });

  it("DoctorFilter_DoctorWhoTakesNoAppointments_IsStillOffered", async () => {
    asNurse();
    answer({ list: [UPCOMING] });
    withDoctors(doctor, LEFT);
    const settled = trackDispatches();
    const { user } = renderWithStore(<Appointment />);
    await findRow(51);
    await settled();

    await user.click(screen.getByLabelText("Filter by doctor"));

    expect(await openOptions()).toEqual(["Test Doctor", "Test Departed"]);
  });
});

// RISK_REGISTER R-139: the form offers only what the chosen doctor offers. Service 1 is "Test Service A", 2 "Test Service B".
describe("the form offers only the chosen doctor's services @R-139", () => {
  const CLEARED = "This doctor does not offer the chosen service. Choose another.";
  const SURGEON = { ...doctor, id: 8, lastName: "Surgeon", serviceIds: [2] };
  const GENERALIST = { ...doctor, id: 9, lastName: "Generalist", serviceIds: [1, 2] };
  const NEWCOMER = { ...doctor, id: 10, lastName: "Newcomer", serviceIds: [] };
  const withDoctors = () =>
    server.use(http.get(`${API}/doctor`, () => HttpResponse.json([doctor, SURGEON, GENERALIST, NEWCOMER])));

  const openBooking = async (role: HospitalRole, me?: number) => {
    fixClock();
    signedInAs([role]);
    answer({ list: [], me });
    withDoctors();
    const settled = trackDispatches();
    const { user } = renderWithStore(<Appointment />);
    await user.click(await screen.findByRole("button", { name: "Book an appointment" }));
    await settled();
    return user;
  };
  /** The service id of every booking the API receives. */
  const recordBookedServices = () => {
    const sent: unknown[] = [];
    server.use(
      http.post(`${API}/Appointment`, async ({ request }) => {
        sent.push(((await request.json()) as { serviceId: unknown }).serviceId);
        return HttpResponse.json(appointment(70, "2027-04-01T07:00:00Z", "Scheduled"), { status: 201 });
      }),
    );
    return sent;
  };
  const book = async (user: User) => {
    await user.type(screen.getByLabelText("Date"), "2027-04-01");
    await user.type(screen.getByLabelText("Time"), "09:00");
    await user.click(screen.getByRole("button", { name: "Book" }));
    expect(await screen.findByText(BOOKED)).toBeInTheDocument();
  };
  /** Opens the edit form of `stored` once the doctors and services are loaded. */
  const openStored = async (stored: Dto) => {
    fixClock();
    signedInAs(["Nurse"]);
    answer({ list: [stored] });
    withDoctors();
    const bodies = answerEdit(stored, (body) => ({ ...stored, ...body, version: 2 }) as Dto);
    const settled = trackDispatches();
    const { user } = renderWithStore(<Appointment />);
    await openEdit(user, stored.id);
    await settled();
    return { user, bodies };
  };

  const choices: { role: HospitalRole; me?: number; chosen: string; offered: string[] }[] = [
    { role: "Nurse", chosen: "Test Doctor", offered: ["Test Service A"] },
    { role: "Patient", me: 31, chosen: "Test Surgeon", offered: ["Test Service B"] },
  ];
  it.each(choices)(
    "BookAppointment_ServiceField_IsLockedUntilADoctorIsChosen_ThenOffersOnlyTheirServices ($role, $chosen)",
    async ({ role, me, chosen, offered }) => {
      const user = await openBooking(role, me);
      expect(screen.getByLabelText("Service")).toBeDisabled();
      expect(screen.queryByText(CLEARED)).not.toBeInTheDocument(); // nothing is cleared yet

      await choose(user, "Doctor", chosen);
      expect(screen.getByLabelText("Service")).toBeEnabled();
      expect(screen.queryByText(CLEARED)).not.toBeInTheDocument(); // no service was chosen, so none was cleared
      await user.click(screen.getByLabelText("Service"));

      expect(openOptions()).toEqual(offered);
    },
  );

  const empties: { why: string; chosen: string; loaded: boolean; text: string }[] = [
    { why: "the doctor offers none", chosen: "Test Newcomer", loaded: true, text: "This doctor offers no services" },
    { why: "the list did not load", chosen: "Test Doctor", loaded: false, text: "The services are not loaded" },
  ];
  it.each(empties)("BookAppointment_NoServiceToChoose_SaysWhy ($why)", async ({ chosen, loaded, text }) => {
    if (!loaded) server.use(http.get(`${API}/Service`, () => new HttpResponse(null, { status: 500 })));
    const user = await openBooking("Nurse");
    await choose(user, "Doctor", chosen);

    await user.click(screen.getByLabelText("Service"));

    expect(await screen.findByText(text)).toBeInTheDocument();
    expect(openOptions()).toEqual([]); // positive control: the test above finds options the same way (rule 4)
  });

  it("BookAppointment_DoctorChanged_ClearsAServiceTheyDoNotOffer_AndSaysWhy", async () => {
    const sent = recordBookedServices();
    const user = await openBooking("Patient", 31);
    await choose(user, "Doctor", "Test Doctor");
    await choose(user, "Service", "Test Service A");

    await choose(user, "Doctor", "Test Surgeon");
    expect(await screen.findByText(CLEARED)).toBeInTheDocument();
    await choose(user, "Doctor", "Test Doctor"); // going back does not bring the service back by itself
    await book(user);

    expect(sent).toEqual([null]);
  });

  it("BookAppointment_DoctorChanged_KeepsAServiceTheyOffer", async () => {
    const sent = recordBookedServices();
    const user = await openBooking("Patient", 31);
    await choose(user, "Doctor", "Test Doctor");
    await choose(user, "Service", "Test Service A");

    await choose(user, "Doctor", "Test Generalist");
    const shown = screen.queryByText(CLEARED)?.textContent ?? null; // positive control: the test above finds it
    await book(user);

    expect({ shown, sent }).toEqual({ shown: null, sent: [1] });
  });

  it("EditAppointment_StoredServiceNoLongerOffered_IsKept @R-179", async () => {
    const stored = appointment(51, "2027-03-08T08:00:00Z", "Scheduled", {
      serviceId: 2,
      serviceName: "Test Service B",
    });
    const unrelated = { ...services[0], id: 3, name: "Test Service C" }; // neither stored nor offered
    server.use(http.get(`${API}/Service`, () => HttpResponse.json([...services, unrelated])));
    const { user, bodies } = await openStored(stored); // Test Doctor offers only service 1

    await user.click(screen.getByLabelText("Service"));
    expect(openOptions()).toEqual(["Test Service A", "Test Service B"]);
    await chooseRadio(user, "Confirmed");
    await user.click(screen.getByRole("button", { name: "Save" }));

    expect(await screen.findByText(SAVED)).toBeInTheDocument();
    expect(bodies.map(({ doctorId, serviceId, status }) => ({ doctorId, serviceId, status }))).toEqual([
      { doctorId: 7, serviceId: 2, status: "Confirmed" },
    ]);
  });

  it("EditAppointment_GivenToAnotherDoctor_DoesNotCarryTheStoredServiceAlong", async () => {
    const { user, bodies } = await openStored(appointment(51, "2027-03-08T08:00:00Z", "Scheduled"));

    await choose(user, "Doctor", "Test Surgeon");
    expect(await screen.findByText(CLEARED)).toBeInTheDocument();
    await user.click(screen.getByLabelText("Service"));
    expect(openOptions()).toEqual(["Test Service B"]);
    await user.click(screen.getByTitle("Test Service B"));
    await waitFor(() => expect(screen.queryByText(CLEARED)).not.toBeInTheDocument()); // the reason goes once a service is chosen
    await user.click(screen.getByRole("button", { name: "Save" }));

    expect(await screen.findByText(SAVED)).toBeInTheDocument();
    expect(bodies.map(({ doctorId, serviceId }) => ({ doctorId, serviceId }))).toEqual([{ doctorId: 8, serviceId: 2 }]);
  });
});
