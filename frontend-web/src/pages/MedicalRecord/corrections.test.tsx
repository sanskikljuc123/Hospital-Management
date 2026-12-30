import { describe, expect, it, vi } from "vitest";
import { Provider } from "react-redux";
import { act, render, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { http, HttpResponse } from "msw";
import { API, server } from "../../test/server";
import { renderWithStore } from "../../test/render";
import type { HospitalRole } from "../../auth/keycloak";
import api from "../../api/AxiosConfig";
import { store } from "../../store/store";
import MedicalRecord from "./MedicalRecord";
import {
  choose,
  clickTwiceBeforeARender,
  problem,
  recordRequests,
  saveMoments,
  secondClicks,
  signedInAs,
  writes,
  type User,
} from "../../test/appointmentTestKit";
import {
  actionNames,
  addendum,
  answerRecords,
  correction,
  findRecordRow,
  record,
  signed,
} from "../../test/medicalRecordTestKit";

// Phase D on the Medical records page: addenda on signed records and the patient's correction requests (RISK_REGISTER
// Q-163 … Q-169; design: qe-test-designer, 2026-12-18). Expected values are literals from the decisions (rule 2).
const TEXT_RULE = "The text can have at most 2000 characters";

const openAs = (roles: HospitalRole[]) => {
  signedInAs(roles);
  return renderWithStore(<MedicalRecord />);
};
const choosePatient = (user: User) => choose(user, "Patient", "Test Patient 31 (1985-05-20)");

/** Answers every correction write with `answer`, keeping "METHOD path body" of each. */
function correctionWrites(answer: () => Response = () => HttpResponse.json(correction(1), { status: 201 })) {
  const sent: string[] = [];
  const keep = async (request: Request) => {
    const text = await request.text();
    sent.push(`${request.method} ${new URL(request.url).pathname}${text ? ` ${text}` : ""}`);
    return answer();
  };
  server.use(
    http.post(`${API}/MedicalRecord/:id/addenda`, ({ request }) => keep(request)),
    http.post(`${API}/MedicalRecord/:id/correction-requests`, ({ request }) => keep(request)),
    http.post(`${API}/MedicalRecord/correction-requests/:id/:action`, ({ request }) => keep(request)),
  );
  return sent;
}

describe("addenda on a signed record @R-145 @R-146", () => {
  const cases: {
    name: string;
    roles: HospitalRole[];
    me: object;
    picks: boolean;
    signedRow: string[];
    draftRow: string[];
  }[] = [
    {
      name: "linked Doctor",
      roles: ["Doctor"],
      me: { doctorId: 7 },
      picks: true,
      signedRow: ["Add addendum", "History"],
      draftRow: ["Edit", "Sign", "Delete draft", "History"],
    },
    {
      name: "linked Nurse",
      roles: ["Nurse"],
      me: { nurseId: 12 },
      picks: true,
      signedRow: ["Add addendum", "History"],
      draftRow: ["Edit", "History"],
    },
    // Without a profile nobody writes: the API would refuse it (Linked, SECURITY_TESTING §2).
    { name: "unlinked Doctor", roles: ["Doctor"], me: {}, picks: true, signedRow: ["History"], draftRow: ["History"] },
  ];
  it.each(cases)(
    "Addendum_OfferedOnSignedRowsToLinkedStaffOnly ($name)",
    async ({ roles, me, signedRow, draftRow }) => {
      answerRecords({ list: [signed(51), record(53)], me });
      const { user } = openAs(roles);
      await choosePatient(user);

      expect(actionNames(await findRecordRow(51))).toEqual(signedRow);
      expect(actionNames(await findRecordRow(53))).toEqual(draftRow);
    },
  );

  it("AddAddendum_Nurse_OffersOnlyVitalSignsAndNotes_SendsFieldAndText", async () => {
    answerRecords({ list: [signed(51)], me: { nurseId: 12 } });
    const sent = correctionWrites(() => HttpResponse.json(addendum(1), { status: 201 }));
    const { user } = openAs(["Nurse"]);
    await choosePatient(user);
    await user.click(within(await findRecordRow(51)).getByRole("button", { name: "Add addendum" }));

    await user.click(screen.getByLabelText("Field"));
    await screen.findAllByTitle("Notes");
    const offered = Array.from(
      document.querySelectorAll(".ant-select-dropdown:not(.ant-select-dropdown-hidden) .ant-select-item-option"),
    ).map((option) => option.getAttribute("title"));
    expect(offered).toEqual([
      "Notes",
      "Systolic (mmHg)",
      "Diastolic (mmHg)",
      "Pulse (bpm)",
      "Temperature (°C)",
      "SpO2 (%)",
      "Weight (kg)",
    ]);
    const pulseOptions = screen.getAllByTitle("Pulse (bpm)");
    await user.click(pulseOptions[pulseOptions.length - 1]);
    await user.type(screen.getByLabelText("Addendum"), "Pulse was 92, not 72");
    await user.click(within(screen.getByRole("dialog")).getByRole("button", { name: "Add addendum" }));

    expect(await screen.findByText("Addendum added")).toBeInTheDocument();
    expect(sent).toEqual(['POST /api/MedicalRecord/51/addenda {"field":"PulseBpm","text":"Pulse was 92, not 72"}']);
  });

  it("AddAddendum_Doctor_CanCorrectTheDiagnosis_AndTheRowShowsTheReloadedAddenda", async () => {
    let added = false;
    answerRecords({
      list: () => HttpResponse.json([signed(51, { addenda: added ? [addendum(1, { text: "Read: J20.9" })] : [] })]),
      me: { doctorId: 7 },
    });
    const sent = correctionWrites(() => {
      added = true;
      return HttpResponse.json(addendum(1), { status: 201 });
    });
    const { user } = openAs(["Doctor"]);
    await choosePatient(user);
    await user.click(within(await findRecordRow(51)).getByRole("button", { name: "Add addendum" }));
    await choose(user, "Field", "Diagnosis");
    await user.type(screen.getByLabelText("Addendum"), "Read: J20.9");

    await user.click(within(screen.getByRole("dialog")).getByRole("button", { name: "Add addendum" }));

    expect(sent).toEqual(['POST /api/MedicalRecord/51/addenda {"field":"Diagnosis","text":"Read: J20.9"}']);
    expect(
      await within(await findRecordRow(51)).findByText(
        /Addendum to Diagnosis: Read: J20.9 \(Test Colleague \(Doctor\),/,
      ),
    ).toBeInTheDocument();
  });

  it("AddAddendum_Refused_ShowsTheReasonAndKeepsTheForm", async () => {
    answerRecords({ list: [signed(51)], me: { nurseId: 12 } });
    const sent = correctionWrites(() =>
      problem(403, "Forbidden", "A nurse can write only records of visits in her department"),
    );
    const { user } = openAs(["Nurse"]);
    await choosePatient(user);
    await user.click(within(await findRecordRow(51)).getByRole("button", { name: "Add addendum" }));
    await choose(user, "Field", "Notes");
    await user.type(screen.getByLabelText("Addendum"), "Late note");

    await user.click(within(screen.getByRole("dialog")).getByRole("button", { name: "Add addendum" }));

    expect(await screen.findByText("A nurse can write only records of visits in her department")).toBeInTheDocument();
    expect(sent).toHaveLength(1);
    expect(screen.getByLabelText("Addendum")).toHaveValue("Late note");
  });
});

describe("what a patient sees and asks @R-147 @R-148 @R-150", () => {
  it("Patient_SignedRecord_SeesAddendaWithANurseShownByRoleOnly", async () => {
    answerRecords({
      list: [
        signed(51, {
          addenda: [
            addendum(1, {
              text: "Pulse was 92",
              field: "PulseBpm",
              authorDoctorId: null,
              authorName: null,
              authorRole: "Nurse",
            }),
            addendum(2, { text: "Read: J20.9" }),
          ],
        }),
      ],
      me: { patientId: 31 },
    });
    openAs(["Patient"]);

    const row = await findRecordRow(51);
    const items = within(row)
      .getAllByRole("listitem")
      .map((item) => item.textContent);
    expect(items).toEqual([
      expect.stringMatching(/^Addendum to Pulse \(bpm\): Pulse was 92 \(Nurse, /),
      expect.stringMatching(/^Addendum to Diagnosis: Read: J20\.9 \(Test Colleague \(Doctor\), /),
    ]);
    expect(actionNames(row)).toEqual(["Request correction"]);
  });

  it("RequestCorrection_PatientOwnSigned_SendsTextOnly", async () => {
    answerRecords({ list: [signed(51)], me: { patientId: 31 } });
    const sent = correctionWrites();
    const { user } = openAs(["Patient"]);
    await user.click(within(await findRecordRow(51)).getByRole("button", { name: "Request correction" }));
    await user.type(screen.getByLabelText("What should be corrected?"), "My allergy is missing");

    await user.click(screen.getByRole("button", { name: "Send request" }));

    expect(await screen.findByText("Correction request sent")).toBeInTheDocument();
    expect(sent).toEqual(['POST /api/MedicalRecord/51/correction-requests {"text":"My allergy is missing"}']);
  });

  const lengths = [
    { length: 2000, sends: 1 },
    { length: 2001, sends: 0 },
  ];
  it.each(lengths)(
    "RequestCorrection_TextOfLength_SendsOrShowsTheRule ($length characters)",
    async ({ length, sends }) => {
      const requests = recordRequests();
      answerRecords({ list: [signed(51)], me: { patientId: 31 } });
      correctionWrites();
      const { user } = openAs(["Patient"]);
      await user.click(within(await findRecordRow(51)).getByRole("button", { name: "Request correction" }));
      await user.click(screen.getByLabelText("What should be corrected?"));
      await user.paste("x".repeat(length));

      await user.click(screen.getByRole("button", { name: "Send request" }));

      await waitFor(() =>
        expect(screen.queryByText(TEXT_RULE) !== null || writes(requests).length > 0, "a result of the submit").toBe(
          true,
        ),
      );
      expect(writes(requests)).toHaveLength(sends);
      expect(screen.queryAllByText(TEXT_RULE)).toHaveLength(1 - sends);
    },
  );

  it("PatientRequests_ShowsTheRefusalReasonVerbatim_TheAnsweringAddendum_AndWithdrawOnlyWhenOpen", async () => {
    answerRecords({
      list: [signed(51)],
      me: { patientId: 31 },
      corrections: [
        correction(3, { text: "Open one" }),
        correction(2, {
          status: "Refused",
          decidedByDoctorName: "Test Doctor",
          refusalReason: "The X-ray confirms it.",
        }),
        correction(1, {
          status: "Accepted",
          decidedByDoctorName: "Test Colleague",
          addendumId: 9,
          addendumField: "Diagnosis",
          addendumText: "Read: J20.9",
        }),
      ],
    });
    const sent = correctionWrites(() => HttpResponse.json(correction(3, { status: "Withdrawn" })));
    const { user } = openAs(["Patient"]);

    const open = await screen.findByRole("listitem", { name: "Correction request 3" });
    expect(
      within(screen.getByRole("listitem", { name: "Correction request 2" })).getByText(
        "Refused by Test Doctor: The X-ray confirms it.",
      ),
    ).toBeInTheDocument();
    expect(
      within(screen.getByRole("listitem", { name: "Correction request 1" })).getByText(
        "Accepted by Test Colleague: Read: J20.9",
      ),
    ).toBeInTheDocument();
    expect(
      ["Correction request 1", "Correction request 2", "Correction request 3"].map(
        (name) => within(screen.getByRole("listitem", { name })).queryAllByRole("button").length,
      ),
    ).toEqual([0, 0, 1]);

    await user.click(within(open).getByRole("button", { name: "Withdraw" }));

    expect(await screen.findByText("Correction request withdrawn")).toBeInTheDocument();
    expect(sent).toEqual(["POST /api/MedicalRecord/correction-requests/3/withdraw"]);
  });
});

describe("a doctor answers a request @R-149", () => {
  it("DoctorRequests_AcceptSendsTheAddendum_RefuseSendsTheReason", async () => {
    answerRecords({ list: [signed(51)], me: { doctorId: 7 }, corrections: [correction(4), correction(5)] });
    const sent = correctionWrites(() => HttpResponse.json(correction(4, { status: "Accepted" })));
    const { user } = openAs(["Doctor"]);

    await user.click(
      within(await screen.findByRole("listitem", { name: "Correction request 4" })).getByRole("button", {
        name: "Accept",
      }),
    );
    await choose(user, "Field", "Treatment");
    await user.type(screen.getByLabelText("Addendum"), "Metformin once daily");
    await user.click(screen.getByRole("button", { name: "Accept with this addendum" }));
    expect(await screen.findByText("Correction request accepted")).toBeInTheDocument();

    await user.click(
      within(screen.getByRole("listitem", { name: "Correction request 5" })).getByRole("button", { name: "Refuse" }),
    );
    await user.type(screen.getByLabelText("Reason"), "Correct as written");
    await user.click(within(screen.getByRole("dialog")).getByRole("button", { name: "Refuse" }));
    expect(await screen.findByText("Correction request refused")).toBeInTheDocument();

    expect(sent).toEqual([
      'POST /api/MedicalRecord/correction-requests/4/accept {"field":"Treatment","text":"Metformin once daily"}',
      'POST /api/MedicalRecord/correction-requests/5/refuse {"reason":"Correct as written"}',
    ]);
  });

  it("Nurse_LoadsNoCorrectionRequests", async () => {
    const requests = recordRequests();
    answerRecords({ list: [signed(51)], me: { nurseId: 12 }, corrections: [correction(4)] });
    const { user } = openAs(["Nurse"]);
    await choosePatient(user);
    await findRecordRow(51);

    expect(requests.filter((r) => r.includes("correction-requests"))).toEqual([]);
    expect(screen.queryByRole("region", { name: "Correction requests" })).toBeNull();
    // Positive control (rule 4): a linked doctor with the same answers loads and shows them (DoctorRequests_* above).
  });
});

describe("the correction dialog and the lists after a change @R-147 @R-062", () => {
  const gets = (requests: string[], path: string) => requests.filter((r) => r.split("?")[0] === `GET /api${path}`);

  it("RequestDialog_SentRequest_ClosesAndReloadsRecordsAndRequests", async () => {
    const requests = recordRequests();
    answerRecords({ list: [signed(51)], me: { patientId: 31 } });
    correctionWrites();
    const { user } = openAs(["Patient"]);
    await user.click(within(await findRecordRow(51)).getByRole("button", { name: "Request correction" }));
    const dialog = screen.getByRole("dialog");
    expect(dialog.querySelector(".ant-modal-title")?.textContent).toBe("Request a correction");
    expect(within(dialog).queryByLabelText("Field")).toBeNull();
    const before = [
      gets(requests, "/MedicalRecord").length,
      gets(requests, "/MedicalRecord/correction-requests").length,
    ];
    await user.type(screen.getByLabelText("What should be corrected?"), "My allergy is missing");

    await user.click(screen.getByRole("button", { name: "Send request" }));

    expect(await screen.findByText("Correction request sent")).toBeInTheDocument();
    await waitFor(() => expect(screen.queryByRole("dialog")).toBeNull());
    await waitFor(() =>
      expect([
        gets(requests, "/MedicalRecord").length,
        gets(requests, "/MedicalRecord/correction-requests").length,
      ]).toEqual([before[0] + 1, before[1] + 1]),
    );
    // The patient's own records: no patientId in the query (the API takes it from the token).
    expect(gets(requests, "/MedicalRecord").slice(-1)[0]).toBe("GET /api/MedicalRecord");
  });

  it("AddendumDialog_Saved_ReloadsTheChosenPatientsRecords", async () => {
    const requests = recordRequests();
    answerRecords({ list: [signed(51)], me: { doctorId: 7 } });
    correctionWrites(() => HttpResponse.json(addendum(1), { status: 201 }));
    const { user } = openAs(["Doctor"]);
    await choosePatient(user);
    await user.click(within(await findRecordRow(51)).getByRole("button", { name: "Add addendum" }));
    expect(screen.getByRole("dialog").querySelector(".ant-modal-title")?.textContent).toBe("Add an addendum");
    expect(within(screen.getByRole("dialog")).queryByLabelText("What should be corrected?")).toBeNull();
    const before = gets(requests, "/MedicalRecord").length;
    await choose(user, "Field", "Notes");
    await user.type(screen.getByLabelText("Addendum"), "Recheck");

    await user.click(within(screen.getByRole("dialog")).getByRole("button", { name: "Add addendum" }));

    expect(await screen.findByText("Addendum added")).toBeInTheDocument();
    await waitFor(() => expect(gets(requests, "/MedicalRecord")).toHaveLength(before + 1));
    expect(gets(requests, "/MedicalRecord").slice(-1)[0]).toBe("GET /api/MedicalRecord?patientId=31");
  });

  it("AcceptWithoutAChosenPatient_ReloadsOnlyTheRequests", async () => {
    const requests = recordRequests();
    answerRecords({ list: [signed(51)], me: { doctorId: 7 }, corrections: [correction(4)] });
    correctionWrites(() => HttpResponse.json(correction(4, { status: "Accepted" })));
    const { user } = openAs(["Doctor"]);
    await user.click(
      within(await screen.findByRole("listitem", { name: "Correction request 4" })).getByRole("button", {
        name: "Accept",
      }),
    );
    const before = [
      gets(requests, "/MedicalRecord").length,
      gets(requests, "/MedicalRecord/correction-requests").length,
    ];
    await choose(user, "Field", "Notes");
    await user.type(screen.getByLabelText("Addendum"), "Corrected");

    await user.click(screen.getByRole("button", { name: "Accept with this addendum" }));

    expect(await screen.findByText("Correction request accepted")).toBeInTheDocument();
    await waitFor(() => expect(gets(requests, "/MedicalRecord/correction-requests")).toHaveLength(before[1] + 1));
    expect(gets(requests, "/MedicalRecord")).toHaveLength(before[0]);
  });

  it("CorrectionDialog_Cancel_ClosesWithoutSending", async () => {
    answerRecords({ list: [signed(51)], me: { patientId: 31 } });
    const sent = correctionWrites();
    const { user } = openAs(["Patient"]);
    await user.click(within(await findRecordRow(51)).getByRole("button", { name: "Request correction" }));
    expect(screen.getByRole("dialog")).toBeInTheDocument();

    await user.click(screen.getByRole("button", { name: "Close" }));

    await waitFor(() => expect(screen.queryByRole("dialog")).toBeNull());
    expect(sent).toEqual([]);
  });

  it("NurseAddendum_Saved_ReloadsNoCorrectionRequests", async () => {
    const requests = recordRequests();
    answerRecords({ list: [signed(51)], me: { nurseId: 12 }, corrections: [correction(4)] });
    correctionWrites(() => HttpResponse.json(addendum(1), { status: 201 }));
    const { user } = openAs(["Nurse"]);
    await choosePatient(user);
    await user.click(within(await findRecordRow(51)).getByRole("button", { name: "Add addendum" }));
    const before = gets(requests, "/MedicalRecord").length;
    await choose(user, "Field", "Notes");
    await user.type(screen.getByLabelText("Addendum"), "Recheck");

    await user.click(within(screen.getByRole("dialog")).getByRole("button", { name: "Add addendum" }));

    expect(await screen.findByText("Addendum added")).toBeInTheDocument();
    // Positive control (rule 4): the records are reloaded, so the reload ran.
    await waitFor(() => expect(gets(requests, "/MedicalRecord")).toHaveLength(before + 1));
    expect(gets(requests, "/MedicalRecord/correction-requests")).toEqual([]);
  });

  it("UnlinkedDoctor_LoadsNoCorrectionRequests", async () => {
    const requests = recordRequests();
    answerRecords({ list: [signed(51)], me: {}, corrections: [correction(4)] });
    const { user } = openAs(["Doctor"]);
    await choosePatient(user);
    await findRecordRow(51);

    expect(gets(requests, "/MedicalRecord/correction-requests")).toEqual([]);
    // Positive control (rule 4): a linked doctor loads them (DoctorRequests_* above).
  });

  it("RequestList_LoadFails_ShowsTheError", async () => {
    answerRecords({ list: [signed(51)], me: { doctorId: 7 } });
    server.use(
      http.get(`${API}/MedicalRecord/correction-requests`, () =>
        problem(500, "Server error", "The requests could not be loaded"),
      ),
    );
    openAs(["Doctor"]);

    expect(await screen.findByText("The requests could not be loaded")).toBeInTheDocument();
  });
});

// Flow scenario F-20.18 (RISK_REGISTER Q-214): an addendum can never be deleted, so it is saved once.
describe("Add addendum saves once @R-122 @R-062", () => {
  const SENT = 'POST /api/MedicalRecord/51/addenda {"field":"Notes","text":"Recheck"}';
  const saved = () => HttpResponse.json(addendum(1), { status: 201 });
  const openDialog = async (user: User) =>
    user.click(within(await findRecordRow(51)).getByRole("button", { name: "Add addendum" }));
  const fillAddendum = async (user: User) => {
    await choose(user, "Field", "Notes");
    await user.type(screen.getByLabelText("Addendum"), "Recheck");
    return within(screen.getByRole("dialog")).getByRole("button", { name: "Add addendum" });
  };

  it.each(secondClicks)("AddAddendum_ClickedAgain_SendsOnePost ($when)", async ({ moment }) => {
    answerRecords({ list: [signed(51)], me: { doctorId: 7 } });
    const sent = correctionWrites(saved);
    const posts = vi.spyOn(api, "post");
    const moments = saveMoments();
    const { user } = openAs(["Doctor"]);
    await choosePatient(user);
    await openDialog(user);
    const button = await fillAddendum(user);

    await clickTwiceBeforeARender(button, moments[moment], "The first addendum POST");

    // Every POST the page started has finished (rule 9).
    await act(async () => {
      await Promise.allSettled(posts.mock.results.map((result) => result.value));
    });
    expect(sent, "one addendum request").toEqual([SENT]);
    expect(await screen.findAllByText("Addendum added")).toHaveLength(1);
    await waitFor(() => expect(screen.queryByRole("dialog")).toBeNull());
  });

  it("AddAddendum_RefusedThenSentAgain_SendsOneNewRequestWithTheInput", async () => {
    const REASON = "A nurse can write only records of visits in her department";
    const replies = [() => problem(403, "Forbidden", REASON), saved];
    answerRecords({ list: [signed(51)], me: { nurseId: 12 } });
    const sent = correctionWrites(() => replies.shift()!());
    const { user } = openAs(["Nurse"]);
    await choosePatient(user);
    await openDialog(user);
    const button = await fillAddendum(user);
    await user.click(button);
    expect(await screen.findByText(REASON)).toBeInTheDocument();
    await waitFor(() => expect(button).not.toHaveClass("ant-btn-loading"));
    expect(screen.getByLabelText("Addendum")).toHaveValue("Recheck");

    await user.click(button);

    await waitFor(() => expect(sent, "a new request after the refusal").toEqual([SENT, SENT]));
    expect(await screen.findByText("Addendum added")).toBeInTheDocument();
    expect(sent).toHaveLength(2);
  });

  it("AddAddendum_ReopenedWhileClosing_StartsAnEmptyWorkingForm", async () => {
    answerRecords({ list: [signed(51)], me: { doctorId: 7 } });
    const sent = correctionWrites(saved);
    signedInAs(["Doctor"]);
    const user = userEvent.setup();
    // With antd's animation, unlike renderWithStore: the saved form stays while the dialog closes.
    render(
      <Provider store={store}>
        <MedicalRecord />
      </Provider>,
    );
    await choosePatient(user);
    await openDialog(user);
    await user.click(await fillAddendum(user));
    expect(await screen.findByText("Addendum added")).toBeInTheDocument();
    expect(document.querySelector(".ant-modal form"), "the saved form is still closing").not.toBeNull(); // rule 18

    await openDialog(user);

    expect(screen.getByLabelText<HTMLTextAreaElement>("Addendum").value, "the reopened form is empty").toBe("");
    await user.click(await fillAddendum(user));
    await waitFor(() => expect(sent).toEqual([SENT, SENT]));
  });

  it("AcceptCorrection_OpenedWhileAnotherCloses_StartsAnEmptyWorkingForm", async () => {
    answerRecords({ list: [], me: { doctorId: 7 }, corrections: [correction(1), correction(2)] });
    const sent = correctionWrites(() => HttpResponse.json(correction(1, { status: "Accepted" })));
    signedInAs(["Doctor"]);
    const user = userEvent.setup();
    const openAccept = async (id: number) =>
      user.click(
        within(await screen.findByRole("listitem", { name: `Correction request ${id}` })).getByRole("button", {
          name: "Accept",
        }),
      );
    const send = async () => {
      await choose(user, "Field", "Notes");
      await user.type(screen.getByLabelText("Addendum"), "Recheck");
      await user.click(screen.getByRole("button", { name: "Accept with this addendum" }));
    };
    // With antd's animation, unlike renderWithStore: the saved form stays while the dialog closes.
    render(
      <Provider store={store}>
        <MedicalRecord />
      </Provider>,
    );
    await openAccept(1);
    await send();
    expect(await screen.findByText("Correction request accepted")).toBeInTheDocument();
    expect(document.querySelector(".ant-modal form"), "the saved form is still closing").not.toBeNull(); // rule 18

    await openAccept(2);

    expect(screen.getByLabelText<HTMLTextAreaElement>("Addendum").value, "the reopened form is empty").toBe("");
    await send();
    const body = '{"field":"Notes","text":"Recheck"}';
    await waitFor(() =>
      expect(sent).toEqual([1, 2].map((id) => `POST /api/MedicalRecord/correction-requests/${id}/accept ${body}`)),
    );
  });
});
