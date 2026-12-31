# Red evidence

A test that has never been seen failing has proved nothing (TEST_STRATEGY §10, QUALITY_GATES §2). This file records,
for each risk set to `Covered` before that rule existed (2026-11-20), the deliberate break of its control and the
tests that failed on it. New `Covered` risks link their red evidence in the pull request that sets them; this file
is the back-fill (governance audit GA-10). It also takes evidence for risks that are not `Covered` (Q-048), in dated
sections of their own below the back-fill; such evidence changes no status.

**History since 2026-12-30 (Q-220):** the numbers `B-xxxx`, `scripts/red_evidence.py` and G11 below belong to the break
catalog, which is gone; its files are in git, last on `master` before pull request #202. How a test is proved now: TEST_STRATEGY §10.

**How it was run (2026-11-30):** one break at a time in the production code the risk row's Evidence cell names;
`dotnet build backend/backend.sln -c Release`; `dotnet test backend/backend.sln --no-build -c Release --filter "Risk=R-xxx"`, so exactly the tests that carry the risk ran; the file restored with `git checkout` before the next break. Every break below made
at least one of the risk's own tests fail. Five first attempts did not compile (an `if (false)` is unreachable code, an
error under the analyzers; a replacement carried a backslash into the C#; a null check made the compiler treat a parameter
as possibly null) and were repeated in a form that compiles. The runs were local, on
the branch of the governance audit's P2 findings; there is no CI link, and the raw output was not kept beyond this table.

| Risk | Break (production code) | Tests that failed |
|---|---|---|
| R-001, R-002, R-003 | A patient may reach every patient's data (`backend/api/Auth/PatientAccessPolicy.cs`) | 12 failed (a theory counts once per data row): `BolaTests.Patient_BooksForAnotherPatient_Returns403_AndCreatesNothing`, `BolaTests.Patient_CancelsAnotherPatientsAppointment_Returns403_AndLeavesItUnchanged`, `BolaTests.Patient_ReadsOtherPatientsItem_Returns403(…)`, `BolaTests.UnlinkedPatient_ReadsAPatientsItem_Returns403_AndNothingLeaks(…)`, `DataExposureTests.Patient_EveryResponse_ContainsNoOtherPatientsNameEmailOrDiagnosis`, `PatientAccessPolicyTests.LinkedPatient_ReachesOnlyOwnRecord_AndMissingLooksLikeForeign(…)`, `PatientAccessPolicyTests.UnlinkedPatient_ReachesNothing` |
| R-004 | A patient asking for a missing ID gets 404 instead of 403 (`backend/api/Auth/PatientAccessPolicy.cs`) | 5 failed (a theory counts once per data row): `BolaTests.Patient_ReadsMissingId_Returns403LikeOtherPatientsId(…)`, `PatientAccessPolicyTests.LinkedPatient_ReachesOnlyOwnRecord_AndMissingLooksLikeForeign(…)` |
| R-005 | The admin-only policy also lets nurses in (`backend/api/Auth/Policies.cs`) | 18 failed (a theory counts once per data row): `AuthorizationMatrixTests.Endpoint_Identity_IsRefusedWithExactStatus(…)`, `DataExposureTests.AuthorizationMatrix_EveryEndpointAndIdentity_WritesNoTokenToTheLog` |
| R-006 | The token's audience is not validated (`backend/api/Auth/AuthenticationExtensions.cs`) | 2 failed (a theory counts once per data row): `DataExposureTests.TokenValidation_EveryRefusedAndAcceptedToken_IsNotWrittenToTheLog`, `TokenValidationTests.ProtectedEndpoint_InvalidToken_Returns401(…)` |
| R-007 | A deactivated account is not stopped (`backend/api/Auth/UserSyncMiddleware.cs`) | 3 failed (a theory counts once per data row): `AccountStateTests.DeactivatedUser_NextRequest_Returns403AccountDeactivated(…)` |
| R-009 | The doctor's overlapping appointments are ignored (`backend/Services/AppointmentService/AppointmentService.cs`) | 5 failed (a theory counts once per data row): `AppointmentRulesTests.Book_OverlappingSameDoctor_IsConflict(…)`, `AppointmentRulesTests.Move_OntoBusySlotOfOtherDoctor_IsConflict` |
| R-010 | A record may be attached to another doctor's appointment (`backend/Services/MedicalRecordService/MedicalRecordService.cs`) | 3 failed (a theory counts once per data row): `MedicalRecordServiceTests.Create_ForAnAppointmentOfAnotherDoctorOrPatient_IsInvalid(…)`, `MedicalRecordServiceTests.Create_ForSomeoneElsesAppointmentThatHasNotStarted_IsInvalid_NotConflict(…)`, `RecordAuthorTests.CreateRecord_ForAnotherDoctorsAppointment_Returns400_AndCreatesNothing` |
| R-011 | An edit stores no revision (`backend/Services/MedicalRecordService/MedicalRecordService.cs`) | 3 failed (a theory counts once per data row): `MedicalRecordServiceTests.History_ListsEveryVersionOldestFirst_AndIsNullForUnknownRecord`, `MedicalRecordServiceTests.Update_ByAnotherDoctor_AddsRevisionWithEditorAndChangedFields`, `RecordAuthorTests.AnotherDoctorAmendsRecord_EditorAndRevisionAreRecorded` |
| R-013 | Booking an appointment writes no audit entry (`backend/Services/AppointmentService/AppointmentService.cs`) | 2 failed (a theory counts once per data row): `AppointmentRulesTests.Book_FreeFutureSlot_IsScheduledAndAudited`, `ArchitectureRulesTests.ServiceWrites_AreAudited` |
| R-014 | A final appointment (Completed, NoShow, Cancelled) can be changed (`backend/Services/AppointmentService/AppointmentService.cs`) | 3 failed (a theory counts once per data row): `AppointmentRulesTests.FinalStatus_CannotBeChangedThroughUpdate(…)` |
| R-015 | A token without a hospital role passes the default and fallback policies (`backend/api/Auth/Policies.cs`) | 7 failed (a theory counts once per data row): `AuthorizationMatrixTests.Endpoint_Identity_IsRefusedWithExactStatus(…)` |
| R-016 | A created service takes the id from the request (`backend/Services/ServiceService/ServiceServiceImp.cs`) | 1 failed (a theory counts once per data row): `CatalogTests.CreateService_WithExtraFields_SetsOnlyDocumentedFields` |
| R-018 | An appointment may be booked in the past (`backend/Services/AppointmentService/AppointmentService.cs`) | 2 failed (a theory counts once per data row): `AppointmentRulesTests.Book_PastOrNow_IsInvalid(…)` |
| R-019, R-048 | A database refusal (reference, overlap, deadlock) becomes a 500 instead of a 409 (`backend/api/Infrastructure/DbUpdateExceptionHandler.cs`) | 3 failed (a theory counts once per data row): `CatalogTests.DeleteDoctor_WithAppointments_Returns409`, `ConcurrentBookingTests.SameSlotBookedInParallel_ExactlyOneSucceeds_TheOthersGet409`, `DataExposureTests.DeleteDoctor_RefusedByTheDatabase_Returns409WithoutTheDatabaseError` |
| R-020 | An administrator may read medical records (`backend/api/Controllers/MedicalRecordController.cs`) | 1 failed (a theory counts once per data row): `AuthorizationMatrixTests.Endpoint_Identity_IsRefusedWithExactStatus(…)` |
| R-022 | A status correction allows any change (`backend/Services/AppointmentService/AppointmentService.cs`) | 2 failed (a theory counts once per data row): `AppointmentRulesTests.Correct_NotAllowedTransition_IsConflict(…)` |
| R-051 | A time without an offset is accepted (`backend/Services/AppointmentService/AppointmentService.cs`) | 2 failed (a theory counts once per data row): `AppointmentBoundaryTests.Book_TimeWithoutTimeZone_IsInvalid_AndNothingIsBooked`, `TimeZoneTests.Booking_LocalTimeWithoutOffset_IsRejected_AndNothingIsBooked` |
| R-053 | A record may be attached to a future, cancelled or missed appointment (`backend/Services/MedicalRecordService/MedicalRecordService.cs`) | 7 failed (a theory counts once per data row): `MedicalRecordServiceTests.Create_ForOwnAppointmentNotStartedOrNotHeld_IsConflict_AndWritesNothing(…)`, `RecordAuthorTests.CreateRecord_ForOwnAppointmentThatHasNotStarted_Returns409_AndCreatesNothing`, `RecordLinkedCorrectionTests.RecordAndNoShowAtTheSameMoment_NeverBothSucceed` |
| R-054 | The doctor DTO carries the account link (`backend/Domain/Dtos/DoctorCreationDto.cs`) | 1 failed (a theory counts once per data row): `CatalogTests.Lists_DoNotExposeAccountLinksOrNavigationData(…)` |
| R-057 | Deleting a service still in use is not refused by the service (`backend/Services/ServiceService/ServiceServiceImp.cs`) | 2 failed (a theory counts once per data row): `CatalogServiceTests.Service_OfferedByADoctor_CannotBeDeleted`, `CatalogServiceTests.Service_UsedByAPatient_CannotBeDeleted_AndThePatientStays` |
| R-069 | Recorded in its own pull request (#66, Q-036): 8 Doctor cases failed before the change, and four deliberate breaks | see RISK_REGISTER R-069 |

**Notes.**

- R-007: the unit tests that carry R-007 stayed green (they test the user service, not the middleware); the API tests of `AccountStateTests` failed, which is the level the risk is rated at.
- R-019 and R-048 share one control at the HTTP level (`DbUpdateExceptionHandler` turns a refused write into a 409). The database constraint behind R-048 (`EX_Appointments_DoctorNoOverlap`) was proven before its fix (8 of 10 parallel bookings saved, RISK_REGISTER R-048) and was not removed here.
- R-057: the break removed only the service's own in-use check. The unit tests failed (their in-memory database has no foreign key; it refused to delete a service whose patient it was tracking until the unit test cleared its tracker, B-1156, 2026-12-24); the API test passed, because the foreign key (`Restrict`) still refuses the delete and the handler answers 409. The risk is held by two controls, and each has a test that sees it.

## 2026-11-30: outbox notifications and test order (R-042, R-046, R-072), local, not CI

Not part of the back-fill: R-042, R-046 and R-072 are `Proposed`, and nothing here changes a status (Q-048). Run
locally on Windows on the branch quality/r072-order-and-red-evidence, before it was committed, in three disposable clones
(`git clone -c core.autocrlf=false`, the branch's working changes copied in), so no break ever touched the working
tree. The first clone held the first version of the change and ran the R-042 and R-046 rows and the first order
runs; the second held an intermediate version and ran the order controls for seeds 1 to 8 with logs; the third held
the final version and ran the clean-up rows, the workflow-test row, the controls for seeds 1 and 5 and the order
proof. Each break was made by an exact text replacement, built with `dotnet build backend/backend.sln -c Release`
(plus `-p:ShuffleTests=true` for the order rows), run, and the file copied back from a saved copy; after the last
run of each clone the files it had broken were compared with the working tree with a diff that ignores carriage
returns: equal (a plain byte compare differs only because the clones have LF and the working tree CRLF line
endings). The R-042 and R-046 rows touch only production files, which the change does not alter, so they hold for the
final version too; the line numbers of test files below are those of the final version. The clean-up rows ran before
the end-of-run check in `ApiFixture.DisposeAsync` was added; with it, the same breaks would also fail at the end of the
run (its own row below). Every test command ran with
`--no-build -c Release --blame-hang-timeout 5m`; the table gives the project and the filter. The raw output (one log per run, with the full
expected and actual values) was kept in the session's scratch folder, not in the repository (Q-048); the messages
below are quoted from it.

| Risk | Break | Project, filter | Result |
|---|---|---|---|
| R-072 | None (control): order of `OutboxHealthTests`, `OutboxTests`, `OutboxDispatcherHostTests` under seeds 1 to 8 | ApiTests, `FullyQualifiedName~Reliability.OutboxHealthTests\|FullyQualifiedName~Reliability.OutboxDispatcherHostTests\|FullyQualifiedName~Reliability.OutboxTests`, `HM_TEST_SEED=<n>`, `-- xUnit.DiagnosticMessages=true` | 6 of 6 passed for every seed, each class order printed (seed 1: Health, Outbox, DispatcherHost; seed 5: Outbox, DispatcherHost, Health). Seeds 1 to 8 on the first and the intermediate version (logs kept for the intermediate one); seeds 1 and 5 again on the final version, same orders and results |
| R-072 | Half of the old defect: the readers in `OutboxDispatcherHostTests.WaitUntilProcessedAsync` and `OutboxTests.NotificationsAsync` no longer skip other types | same, seeds 1 and 5 | Both passed: `OutboxHealthTests` deleted its `{}` message before the readers ran. A shuffle alone finds nothing here |
| R-072 | Both halves: as above, and `OutboxHealthTests.DisposeAsync` no longer deletes its message | same, seeds 1 and 5 | Seed 1 (Health first): `OutboxDispatcherHostTests.Booking_IsNotifiedByTheBackgroundDispatcher_WithoutAnyoneCallingTheProcessor` failed, `KeyNotFoundException` from `JsonElement.GetProperty` in `WaitUntilProcessedAsync`; 5 passed. `OutboxTests` passed although it ran after Health: it deserializes `{}` to default values. Seed 5 (Health last): 6 of 6 passed. The shuffle finds the order dependence, and only for the order that has it. Same result when repeated on the final version of this change |
| R-072 | `TestData.CreatePatientAsync` no longer registers its patient | ApiTests, `FullyQualifiedName~Reliability.OutboxCleanupTests` | `RemoveOwnNotifications_OwnAndForeignPatients_DeletesEveryOwnNotificationOfEveryStateAndNothingElse` failed: `Assert.Empty() Failure: Collection was not empty` (the own patient's notifications stayed) |
| R-072 | `TestData.RemoveOwnNotificationsAsync` deletes every appointment notification (the PatientId condition removed) | same | Failed after the clean-up: Expected `["Scheduled pending"]`, Actual `[]` (the foreign patient's notification was deleted) |
| R-072 | `TestData.RemoveOwnNotificationsAsync` deletes only pending notifications (`AND "ProcessedAt" IS NULL AND "FailedAt" IS NULL` added) | same | Failed: `Assert.Empty() Failure: Collection was not empty` (the own delivered and failed notifications stayed) |
| R-072 | `TestData.RemoveOwnNotificationsAsync` deletes every message of the patient, of any type (the `Type` condition removed) | same | Failed at the last assertion: Expected 1, Actual 0 (the message of another type, which names the own patient, was deleted) |
| R-072 | `BolaTests.DisposeAsync` no longer calls the clean-up (a class that forgets it) | ApiTests, `FullyQualifiedName~Security.BolaTests` | Without the break: 20 of 20 passed, exit 0. With it: exit 1, "Test Collection Cleanup Failure (api)": `InvalidOperationException` from `ApiFixture.DisposeAsync`, "40 appointment notification(s) left in the outbox after the API tests (patient 1, appointment 1, Scheduled; …)" followed by the possible causes. The TRX holds the cleanup failure as a second, failed result of each of the 20 tests (20 passed, 20 failed). Third clone, final version |
| R-072 | `ci.yml` builds with `-p:shuffletests=true` (lower case); separately, `TestOrder.props` gives `ShuffleTests` a default of `true` | `py -3 -I -m unittest discover -s scripts/tests -p test_flaky_shuffled_workflow.py` | Failed: `test_only_this_job_switches_the_shuffle_on`, and `test_the_props_file_only_reads_the_switch`, each on its own break |
| R-042 | Notification written before the slot check (`AppointmentService.CreateAsync`: `NotifyAppointmentScheduledAsync` for a new, unsaved appointment before `ValidateSlotAsync`; the call after the audit removed) | UnitTests, `FullyQualifiedName~AppointmentRulesTests.Book_OverlappingSameDoctor_IsConflict` | 4 of 4 failed: `Assert.Single() Failure: The collection contained 2 items` (the in-memory database has no transaction, so the unit test catches this break alone) |
| R-042 | same | ApiTests, `FullyQualifiedName~Reliability.OutboxTests` | `FailedBooking_LeavesNoNotificationBehind` **passed**: the refused request's transaction rolled the early notification back (`TransactionalWriteFilter`). Failed for other reasons: `Booking_ProviderDown_StillSucceeds_AndNotificationWaitsInOutbox` (`Assert.NotNull() Failure`: no message is found for the booked appointment; most likely because the early notification names no stored appointment, not checked further), and the two processor tests (`NullReferenceException`) |
| R-042 | The request transaction also commits on a refusal (`TransactionalWriteFilter`: `if (executed.Exception == null)`) | same | 4 of 4 passed: the slot check refuses before anything is written |
| R-042 | Both breaks above | same | `FailedBooking_LeavesNoNotificationBehind` failed at the count after the refused booking (`OutboxTests.cs:146`; line 145 in the first version that ran): Expected 1, Actual 2. Like R-057 in the table above, two controls hold this risk at the API level, and each has a test that sees it |
| R-042 | A delivered message is not marked processed (`OutboxProcessor.DeliverAsync`: `message.ProcessedAt = now;` removed) | UnitTests, `FullyQualifiedName~OutboxProcessorTests` | 3 of 14 failed: `Due_Message_IsDelivered_AndMarkedProcessed` (Expected `(1, 2027-03-01T08:00:00Z)`, Actual `(1, null)`), `Processed_Message_IsNotDeliveredAgain`, `Message_NotYetDue_IsLeftAlone` |
| R-042 | same | ApiTests, `FullyQualifiedName~Reliability.OutboxTests\|FullyQualifiedName~Reliability.OutboxDispatcherHostTests` | 2 of 5 failed, none hung: `Processor_DeliversToThePatient_AndMarksTheMessage` ("The processor claimed 2 message(s) in 2 rounds (1, 1) with only 1 pending …", the bounded loop of Q-048; without the bound, the loop has no exit for this break, by reading the code, not run), and `OutboxDispatcherHostTests` ("not marked processed within 30 s (attempts 2421, error none)") |
| R-046 | Failed messages are not counted (`OutboxMonitor.GetStateAsync`: `m.FailedAt >= failedSince` becomes `m.FailedAt >= now`) | ApiTests, `FullyQualifiedName~Reliability.OutboxHealthTests` | `FailedNotification_MakesHealthDegraded_ButStill200` failed at `OutboxHealthTests.cs:62`, the count: Expected 1, Actual 0 |
| R-046 | same | UnitTests, `FullyQualifiedName~OutboxMonitorTests` | 2 of 7 failed: `Failed_CountsForTwentyFourHours(secondsLater: 0, expectedFailed: 1)` and `HealthCheck_IsDegraded_WithCountsOnly_WhenNotificationsFailedOrStopped` |

**Same seed, same order.** Unit tests, shuffled build, seed 11 twice and seed 12 once, with
`-- xUnit.DiagnosticMessages=true`: the printed collection order and the test order of every class were identical in both seed-11
runs and differed for seed 12 (each unit test collection holds one class, so its class order is trivially the same).

**Mutation run.** In the same clone, from `backend/tests/HospitalManagement.UnitTests`:
`dotnet tool run dotnet-stryker --concurrency 2 --mutate "**/Outbox/OutboxProcessor.cs" --output <outside the repository>`
(about 4 minutes). 32 mutants tested: 18 killed, 11 timeout (counted as detected), 3 survived, 1 without coverage,
14 did not compile; score 87.88 % for this file alone, below the 90 % break, which the nightly run applies to the four
services together. The survivors are the ones already accepted in TEST_STRATEGY §11: the transaction condition
(`IsRelational()` forced to true and to false) and `Truncate`'s `<=` to `<`. The mutant without coverage is the
commit of that transaction, which the in-memory database never starts; the API tests cover it on PostgreSQL.

## 2026-12-02: duplicate patients, the web frontend and patient deletes (R-019, R-049, R-059 … R-062), local, not CI

Evidence for risks in the G4 (i) baseline whose tests already pass; nothing here changes a status, which the test owner
sets (README, *The implementer*). R-049 is the evidence Q-059 asks for (unit and component next to the API one); its
G7 and G9 runs passed on #86 (`End-to-end journeys (G7)` in
[run 46838701154](https://github.com/sanskikljuc123/Hospital-Management/actions/runs/46838701154), `Mutation testing of
changed code` in [run 46838701116](https://github.com/sanskikljuc123/Hospital-Management/actions/runs/46838701116)), and
the counts "#86 recorded" below are from its description. Run locally on Windows in one disposable clone of master at
`c873220` (`git clone -c core.autocrlf=false`), so no break touched the working tree. Each break alone, restored with
`git checkout` before the next. Backend: `dotnet build backend/backend.sln -c Release`, then
`dotnet test <project> --no-build -c Release --filter "Risk=R-xxx"`. Frontend: an exact text replacement, then the
whole suite, `npx vitest run` in `frontend-web`; the R-049 frontend row is the exception, it reverted files (as its
backend rows) and ran `src/pages/Patient` only. Controls on the unchanged code, all green: unit R-049 13 of 13, API
R-049 38 of 38, API R-061 12 of 12, Vitest 70 of 70 in 13 files. For the rows that name the added tests, the new
`catalogueErrors.test.tsx` was copied into the clone, and the control with it passed 74 of 74. The raw output stayed in
the session's scratch folder.
E2E (`CatalogueEditing.feature`, `PatientRegistration.feature`) was not run against any break.

| Risk | Break | Run | Result |
|---|---|---|---|
| R-049 | The production files of #86 back at its base `4f58050` (`PatientServiceImp.cs`, `PatientCreationDto.cs`, `PatientController.cs`, `DbUpdateExceptionHandler.cs`, `ApplicationDbContext.cs`, the model snapshot, `patientSlice.ts`, `PatientForm.tsx`) and the migration `PatientEmailUnique` removed; tests unchanged | UnitTests, `Risk=R-049` | 11 of 13 failed, all in `PatientDuplicateEmailTests` (duplicate create and update, trimmed and lower-cased storage, Turkish culture, changed-fields audit). Passed: `Update_KeepingOwnEmail_IsOk_AndEmailIsNotListedAsChanged("ana@hospital.test")` (positive control) and `Create_UnknownServiceAndEmailOfAnotherPatient_IsInvalid_NotConflict` (pins today's 400 order, Q-059) |
| R-049 | same | ApiTests, `Risk=R-049` | 35 of 38 failed: `PatientDuplicateTests` 18, `PatientWriteAccessTests` 10, `PatientEmailMigrationTests` 6, `ConcurrentRegistrationTests` 1. Same count as recorded on #86 |
| R-049 | same | Vitest, `src/pages/Patient` | 7 of 15 failed (#86 recorded 6 of 14; one test was added since): the double click sent two POSTs, the contract check on the phone and the `id` in the PUT body, the required-email rule ("Please enter the patient email" not shown), the save not shown as running |
| R-059 | Editing a doctor sends POST instead of PUT (`doctorSlice.ts`, `updateDoctor`; UI_TEST_DESIGN D-1) | Vitest, all | 1 failed: `doctorSlice.test.ts` "saves an edited doctor with PUT …" (no handler for the POST, then the contract check) |
| R-059 | The doctors table hands Edit a row without `departmentId` (`Doctors.tsx`; D-2) | Vitest, all | 2 failed: `catalogueTables.test.tsx` "passes the whole doctor record to Edit, including fields not shown", and "passes the clicked doctor to View" (R-063) |
| R-059 | The patient form has no email field (`PatientForm.tsx`; D-3) | Vitest, all | 10 failed: 6 in `PatientForm.test.tsx` (among them "keeps the email when only the name is changed"), 4 in `patientRegistration.test.tsx` |
| R-059 | The doctor form no longer sends `departmentId` (`DoctorForm.tsx`; D-4) | Vitest, all | 1 failed: `DoctorForm.test.tsx` "sends back every field the API replaces when a doctor is saved unchanged" |
| R-059 | The service form no longer sends `departmentId` (`ServiceForm.tsx`; D-4) | Vitest, all | 1 failed: `ServiceForm.test.tsx` "keeps the department when only the description is changed" |
| R-060 | The doctor form sends the birthday as `toISOString()` of local midnight (`DoctorForm.tsx`, `handleSubmit`; D-5) | Vitest, all | 4 failed in `DoctorForm.test.tsx`: the unchanged save, the stored birthday in Europe/Sarajevo and in America/New_York, and a new doctor's picked birthday |
| R-060 | The doctor form reads the stored birthday as a full timestamp, not its date part (`DoctorForm.tsx`, `initialValues`; D-5) | Vitest, all | 1 failed: `DoctorForm.test.tsx` "shows and sends the stored birthday as the same day in America/New_York" (west of UTC, where the day moves) |
| R-061 | The API offers `GET /api/Service/by-id/{id}` instead of `/api/Service/{id}` (`ServiceController.cs`) | ApiTests, `Risk=R-061` | 2 of 12 failed: `OpenApiContractTests.OpenApiContract_MatchesTheCommittedFile` (the API differs from `contracts/openapi.json`) and `ErrorContractTests.MissingRecord_Returns404ProblemDetails_WithMessage("GET", "/api/Service/{0}")` (Expected NotFound, Actual MethodNotAllowed) |
| R-061 | The frontend asks for `GET /doctors`, a route the API does not offer (`doctorSlice.ts`, `fetchDoctors`) | Vitest, all | 3 failed in `catalogueErrors.test.tsx`: the contract check ("The frontend or a test mock disagrees with the API contract") and MSW's unhandled request |
| R-062 | The API's `detail` no longer reaches the user (`apiError.ts`) | Vitest, all | 4 failed: 2 in `catalogueErrors.test.tsx` (the service delete 409, the doctor 400), 2 in `patientRegistration.test.tsx` (the email 409, and correcting it) |
| R-062 | The doctor drawer closes although the save was refused (`Doctor.tsx`) | Vitest, all | 1 failed: `catalogueErrors.test.tsx` "keeps the form open with the API's reason when a new doctor is refused (400)" |
| R-062 | The patient drawer closes although the save was refused (`Patient.tsx`) | Vitest, all | 2 failed in `patientRegistration.test.tsx`: the email 409, and correcting it |
| R-062 | The service drawer closes although the save was refused (`Service.tsx`) | Vitest, all | **None failed: 70 of 70 passed.** No test refuses a service save |
| R-062 | A refused doctor delete is treated as done, so its row disappears (`doctorSlice.ts`, `deleteDoctor` returns the id on an error) | Vitest, all | **None failed: 70 of 70 passed.** Only the service delete is refused in a test (`catalogueErrors.test.tsx`, 409); no test refuses a doctor or patient delete |
| R-062 | The service drawer break above, again, after four tests were added to `catalogueErrors.test.tsx` (designed by `qa-test-designer`) | Vitest, all | 2 of 74 failed: "keeps the edit form open with the API's reason when a changed service is refused (400)" and "keeps the new-service form open when the save is refused with an empty 403" |
| R-062 | The doctor delete break above, again, with the added tests | Vitest, all | 1 of 74 failed: "shows why a doctor cannot be deleted and keeps the row (409)" |
| R-062 | A refused patient delete is treated as done, so its row disappears (`patientSlice.ts`, `deletePatient` returns the id on an error), with the added tests | Vitest, all | 1 of 74 failed: "shows why a patient cannot be deleted and keeps the row (409)" |
| R-062 | A refused doctor delete still removes the row, and the API's reason is shown (`doctorSlice.ts`, the `deleteDoctor.rejected` reducer filters the row out), so only the row check can fail | Vitest, all | 1 of 74 failed: "shows why a doctor cannot be deleted and keeps the row (409)", at the row check after the reason was found (`catalogueErrors.test.tsx:110`): `Unable to find an accessible element with the role "row" and name /11 Test Street/` |
| R-062 | The same for the patient (`patientSlice.ts`, `deletePatient.rejected`) | Vitest, all | 1 of 74 failed: "shows why a patient cannot be deleted and keeps the row (409)", at the row check (`catalogueErrors.test.tsx:125`): `Unable to find an accessible element with the role "row" and name /Test Patient Kept/` |

**Notes.**

- R-062: its Evidence cell names the drawer and the refused delete on the doctor, patient and service pages. On the
  first run two of these controls had no test that saw them break (70 of 70 passed), and a refused patient delete was
  not tested either. Four tests were added to `catalogueErrors.test.tsx` the same day; the control with them passed 74
  of 74, and each of the three breaks then failed at least one of them. Those breaks fail the delete tests at the
  reason, before the row check, so two more breaks keep the reason and remove the row: each failed at the row check
  (the last five rows). What is still untested is kept in UI_TEST_DESIGN UI-DI-03. The other risks of this section
  had at least one failing test of their own on every break.
- The first R-061 API control ran on binaries still built from the R-049 break (the clone was reset without a
  rebuild) and failed the contract test; after a rebuild of the unchanged code it passed 12 of 12, the control above.

### Refused patient delete at the API level (R-019, F-02.5)

The component test for a refused patient delete mocks a 409 that no API test proved (F-02.5 was named by no test).
Two API tests were added to `CatalogTests` (designed by `qa-test-designer`):
`DeletePatient_WithAppointment_Returns409_AndDeletesNothing` and `DeletePatient_WithMedicalRecord_Returns409_AndDeletesNothing`.
Same clone, with the new `CatalogTests.cs` copied in; control: both passed. Each break applied alone by a Python script
(exact text replacement), `dotnet build backend/backend.sln -c Release`, then `dotnet test
backend/tests/HospitalManagement.ApiTests --no-build -c Release --filter
"FullyQualifiedName~CatalogTests.DeletePatient_With"`, restored with `git checkout`. After the change review the
appointment test also compares the patient's outbox notifications before and after (assertion rule 5); the whole
`CatalogTests` class passed with it, 15 of 15, and the last two rows ran on that version. Breaking the foreign key itself
(`OnDelete` Cascade) was not used: the test database is built from the migrations, so a model-only change does not reach
it.

| Risk | Break (production code) | Result |
|---|---|---|
| R-019 | `PatientServiceImp.DeleteAsync` deletes the patient's appointments first | 1 of 2 failed: `DeletePatient_WithAppointment_Returns409_AndDeletesNothing`, Expected Conflict, Actual NoContent. The record test passed: its patient has no appointment, and the record still blocks the delete |
| R-019 | `PatientServiceImp.DeleteAsync` deletes the patient's medical records and their revisions first | 1 of 2 failed: `DeletePatient_WithMedicalRecord_Returns409_AndDeletesNothing`, Expected Conflict, Actual NoContent. The appointment test passed: its appointment still blocks the delete |
| R-019 | `DbUpdateExceptionHandler.cs`: the fallback `detail` becomes "The record is referenced by other data." | 2 of 2 failed at the detail (`Assert.Equal() Failure: Strings differ`) |
| R-019 | `PatientServiceImp.DeleteAsync` first marks the patient's outbox notifications failed (`UPDATE "OutboxMessages" SET "FailedAt" = now()`), inside the request transaction | 2 of 2 passed: the foreign-key refusal rolls the transaction back, so the notification is unchanged. A control for the next row, not a red result |
| R-019 | The same, and `TransactionalWriteFilter` no longer wraps writes in a transaction (`!WriteMethods.Contains` becomes `WriteMethods.Contains`) | 1 of 2 failed: `DeletePatient_WithAppointment_Returns409_AndDeletesNothing` at the outbox check added for assertion rule 5 (`CatalogTests.cs:187`): `Collections differ`, the booking's notification now with `FailedAt` set. The record test passed: its patient has no notification. The 409, the patient and the audit checks before it passed |

## 2026-12-02: flow scenarios without a test (F-01.3, F-03.6, F-04.2, F-05.5, F-05.6, F-08.5, F-11.4, F-11.5, F-14.2), local, not CI

Evidence for the tests added for these scenarios (decisions Q-061 to Q-064); nothing here changes a status. Run locally
on Windows in the working tree of branch quality/flow-scenario-api-tests (from master at `5c4a3fc`). Each
break alone, applied with `sed` to one line (two for F-08.5, see its row), then `dotnet build <project> -c Debug` and
`dotnet test <project> --no-build --filter <filter>`, and the file restored with `git checkout` before the next; after
the last one `git status` showed no production file changed. Control on the unchanged code, all green: API 32 of 32
with the filter `Scenario=F-01.3|…|Scenario=F-14.2` (the nine scenarios), unit 4 of 4
(`Update_MoveFinalAppointment_IsConflict_AndNothingChanges`). The raw output stayed in the session's scratch folder.

| Scenario | Break (production code) | Filter | Result |
|---|---|---|---|
| F-04.2, F-05.6 | `AppointmentController.cs:69`: `[Authorize(Policy = Policies.Staff)]` on `PUT` becomes `[Authorize]` | ApiTests, `Scenario=F-04.2\|Scenario=F-05.6` | 2 of 2 failed: `AppointmentWriteAccessTests.PutAppointment_PatientConfirmsOwnAppointment_Returns403_AndChangesNothing`, `…PatientMovesOwnAppointment_Returns403_AndChangesNothing` |
| F-11.5 | `AppointmentController.cs:95`: `AdminOnly` on `correct-status` becomes `[Authorize]` | ApiTests, `Scenario=F-11.5` | 3 of 3 failed: `AppointmentWriteAccessTests.CorrectStatus_AsNonAdmin_Returns403_AndChangesNothing` (Doctor, Nurse, Patient) |
| F-08.5 | `MedicalRecordController.cs`: `Admin` added to the class roles (`:19`) and `DoctorOnly` on `POST` (`:57`) becomes `[Authorize]` | ApiTests, `Scenario=F-08.5` | 3 of 3 failed at `Assert.Empty` on the body: `RecordAuthorTests.CreateRecord_AsNurseAdminOrPatient_Returns403_AndCreatesNothing` (Nurse, Admin, Patient) got the 403 ProblemDetails "not linked to a doctor profile". Two lines on purpose: the class roles refuse the administrator and the policy the nurse and the patient, so one line alone cannot turn all three rows red |
| F-14.2 | `AuditLogController.cs:12`: `AdminOnly` becomes `[Authorize]` | ApiTests, `Scenario=F-14.2` | 3 of 3 failed: `AuditLogAccessTests.GetAuditLog_AsNonAdmin_Returns403_WithEmptyBody` (Doctor, Nurse, Patient) |
| F-01.3 | `PatientAccessPolicy.cs:77`: a missing resource is `NotFound` for a caller who is not staff | ApiTests, `FullyQualifiedName~UnlinkedPatient_ReadsMissingId` | 3 of 3 failed: `BolaTests.UnlinkedPatient_ReadsMissingId_Returns403LikeAnExistingId` (Patient, Appointment, MedicalRecord) |
| F-01.3 | `PatientAccessPolicy.cs:80`: `own == null \|\| own == resourcePatientId` (an unlinked account is allowed) | ApiTests, `FullyQualifiedName~UnlinkedPatient_CancelsAnAppointment` | 1 of 1 failed: `BolaTests.UnlinkedPatient_CancelsAnAppointment_Returns403_AndLeavesItUnchanged` |
| F-03.6 | `AppointmentDtos.cs:14` (create): `Range(5, 480)` becomes `Range(4, 481)` | ApiTests, `Scenario=F-03.6` | 2 of 4 failed: `AppointmentValidationTests.PostAppointment_DurationOutsideFiveTo480Minutes_Returns400_AndBooksNothing` (4, 481); the accepted 5 and 480 rows passed, as they should |
| F-03.6 | The same line: `Range(6, 479)` | ApiTests, `Scenario=F-03.6` | 2 of 4 failed: `AppointmentValidationTests.PostAppointment_DurationAtTheLimits_Returns201_AndStoresIt` (5, 480); the refused rows passed |
| F-11.4 | `AppointmentDtos.cs:40`: `MinLength(10)` becomes `MinLength(9)` | ApiTests, `Scenario=F-11.4` | 1 of 6 failed: `CorrectStatus_ReasonMissingOrShorterThan10_Returns400_AndChangesNothing("nineCharacters")` |
| F-11.4 | The same line: `MinLength(11)` | ApiTests, `Scenario=F-11.4` | 1 of 6 failed: `CorrectStatus_ReasonOfExactly10Characters_Returns200_AndIsAuditedWithTheReason` |
| F-11.4 | The same line: `[Required]` removed | ApiTests, `Scenario=F-11.4` | 1 of 6 failed: `CorrectStatus_ReasonMissingOrShorterThan10_Returns400_AndChangesNothing("whitespace")`. The `missing` and `null` rows still got 400: MVC treats the non-nullable `string Reason` as required without the attribute, and `MinLength(10)` refuses the empty string |
| F-05.5 | `AppointmentService.cs:100`: the final-status check becomes `if (false && IsFinal(…))` | ApiTests, `Scenario=F-05.5` | 2 of 2 failed: `FinalAppointmentMoveTests.PutAppointment_MoveCancelledAppointment_Returns409_AndChangesNothing` (`Cancelled` at the exact `detail`, `Scheduled` because the move and reopen were applied) |
| F-05.5 | The same break | UnitTests, `FullyQualifiedName~Update_MoveFinalAppointment` | 4 of 4 failed: `AppointmentRulesTests.Update_MoveFinalAppointment_IsConflict_AndNothingChanges` (Cancelled/Cancelled, Cancelled/Scheduled, Completed, NoShow) |
| F-01.3 | `PatientAccessPolicy.cs:71`: an unlinked patient's list scope is `PatientScope.All` instead of `Nobody` | ApiTests, `FullyQualifiedName~UnlinkedPatient_ListsItems` | 2 of 2 failed: `BolaTests.UnlinkedPatient_ListsItems_GetsEmptyList` (Appointment, MedicalRecord); this test only gained traits, and the back-fill above did not name it |

`BolaTests.UnlinkedPatient_ReadsAPatientsItem_Returns403_AndNothingLeaks` only gained a trait and was not broken again: the
R-001 to R-003 row of the back-fill above shows it failing.

### A correction reason padded with spaces (R-022, F-11.4, Q-062)

Added after #89: Q-062 counts the reason as typed, spaces included, and no test held it. Run locally on Windows in the
working tree of branch quality/q062-padded-reason-test (from master at `3cbb41f`). Each break alone, applied with `sed`
(break 1 inserts a line after the not-final check in `AppointmentService.cs:181`; break 2 changes the audit details at
`AppointmentService.cs:216`; break 3 changes `AppointmentDtos.cs:40`), then `dotnet build <project> -c Debug` and
`dotnet test backend/tests/HospitalManagement.ApiTests --no-build --filter "Scenario=F-11.4"`, the file restored with
`git checkout` before the next; afterwards `git status` showed no production file changed. Control on the unchanged code:
8 of 8 for `Scenario=F-11.4`.

| Break (production code) | Result |
|---|---|
| `CorrectStatusAsync` refuses a reason whose trimmed length is under 10 (`Invalid`) | 1 of 8 failed: `CorrectStatus_ReasonPaddedWithSpacesTo10Characters_Returns200_AndKeepsItAsTyped`, Expected OK, Actual BadRequest |
| `CorrectStatusAsync` writes `Reason = dto.Reason.Trim()` to the audit entry | 1 of 8 failed: the same test, at the stored reason (Expected `"a         "`, Actual `"a"`) |
| `MinLength(10)` becomes `MinLength(9)` | 2 of 8 failed: `CorrectStatus_ReasonMissingOrShorterThan10_Returns400_AndChangesNothing("paddedNineCharacters")` and `("nineCharacters")`, Expected BadRequest, Actual OK |

## 2026-12-03: the email check of a patient link and who changes a patient's email (R-008, R-082), local, not CI

Evidence for the tests of RISK_REGISTER Q-065 … Q-089; nothing here changes a status (R-008 and R-082 stay Proposed,
Q-083). Run locally on Windows in the working tree of branch feature/r-008-link-email-check (from master at `b047bc6`),
with the production change not yet committed. Each break alone, applied to one file by a script with exact text
replacements, then `dotnet build backend/backend.sln -c Debug` and `dotnet test <project> --no-build --filter <filter>`,
`python3 -I -m unittest discover -s scripts/tests -p test_check_config.py`, or `npx vitest run src/pages/Patient src/auth`
in `frontend-web`; the file was restored from a copy taken before the break (not with `git checkout`, the change being
uncommitted) and compared byte for byte. Controls on the unchanged code, all green: unit 233 of 233, API 444 of 444,
Vitest 89 of 89, `test_check_config.py` 15 of 15; for the first part, unit `UserServiceTests` 34 of 34 and API
`UserLinkTests` 11 of 11. The raw output stayed in the session's scratch folder.

**The email check of a patient link** (`UserService.LinkAsync`, Q-065 … Q-069). Filters: UnitTests
`FullyQualifiedName~UserServiceTests`, ApiTests `FullyQualifiedName~Security.UserLinkTests`.

| Break (production code) | Result |
|---|---|
| The email check removed | Unit 8 of 34 failed: `Link_PatientEmailDiffers_…` (3 rows), `Link_SamePatientSentAgain_AfterTheAccountEmailChanged_…`, `Link_AccountWithoutEmail_…` (4 rows). API 6 of 11 failed: `PutUserLink_PatientEmailDiffers_…`, `…DoctorAndMismatchingPatientInOneBody_…`, `…SameLinkAfterTheAccountEmailChanged_…`, `…AccountWithoutEmail_…` (3 rows) |
| `SameEmail` without the blank guard (`accountEmail!.Trim()`) | Unit 1 of 34 failed: `Link_AccountWithoutEmail_IsConflict_AndLinksNothing(null)`. API 1 of 11: `PutUserLink_AccountWithoutEmail_…(null)`. The blank rows still pass: a blank account email never equals a patient's |
| The account side not lower-cased | Unit 2 of 34: `Link_EmailsDifferOnlyInLetterCaseOrOuterSpaces_…` (the two account-side case rows). API 1 of 11: `PutUserLink_AccountEmailInOtherCaseWithSpaces_…` |
| The patient side not trimmed | Unit 1 of 34: the patient-side row of `Link_EmailsDifferOnlyInLetterCaseOrOuterSpaces_…`. API: 11 of 11 passed (stored patient emails are trimmed already, Q-053) |
| The email check before the already-linked check | Unit 1: `Link_PatientLinkedToAnotherAccount_EmailAlsoDiffers_ReportsTheExistingLink`. API 1: `PutUserLink_PatientLinkedToAnotherAccount_EmailAlsoDiffers_…` |
| The already-linked check removed | Unit 2: `Link_RecordOwnedByAnotherUser_…("patient")`, `Link_PatientLinkedToAnotherAccount_…`. API 2: both `PutUserLink_PatientLinkedToAnotherAccount_…` |
| A link the account already has not checked again | Unit 1: `Link_SamePatientSentAgain_…`. API 1: `PutUserLink_SameLinkAfterTheAccountEmailChanged_…` |
| Clearing a link also needs an email | Unit 2: `Link_ReplacesThePreviousDoctorLink_…`, `Link_ClearingThePatientLink_AccountWithoutEmail_…`. API: 11 of 11 passed (no API test clears a link of an account without email; the unit test is the level) |
| The email check before the unknown-patient check | Unit 2: `Link_UnknownUserOrRecord_IsRefused`, `Link_PatientLinkedToAnotherAccount_…`. API 2: `PutUserLink_UnknownPatient_…`, `PutUserLink_PatientLinkedToAnotherAccount_EmailAlsoDiffers_…` |
| The old links cleared and saved before the email check | Unit 4: `Link_PatientEmailDiffers_…` (3 rows), `Link_SamePatientSentAgain_…`. API: 11 of 11 passed (the request transaction rolls the clearing back on the 409) |

**Who changes a patient's email, the linked patient's email, the row lock** (`PatientServiceImp.UpdateAsync`,
`ServiceResult.Denied`, `HospitalControllerBase.FromResult`, `PatientLocking`; Q-073, Q-074, Q-079, Q-081, Q-085).
Filters: UnitTests `Catalog.PatientEmailChangeTests` and `UserServiceTests` (51 tests); ApiTests
`Security.PatientEmailChangeTests`, `Catalog.PatientDuplicateTests`, `Security.PatientWriteAccessTests`,
`Contracts.ErrorContractTests`, `Security.UserLinkTests` (90 tests).

| Break (production code) | Result |
|---|---|
| The role check removed | Unit 5 failed (`Update_NonAdminChangesTheEmail_…` 3 rows, `…NurseGivesAnotherPatientsEmail_…`, `…NurseChangesTheEmailOfALinkedPatient_…`). API 6 (`UpdatePatient_AsNurse_ChangedEmail_…`, `…AsNurse_EmailOfLinkedPatient_…`, `…AsDoctorAndNurse_ChangedEmail_…`, `…AsNurse_ToAnotherPatientsEmail_…` 3 rows) |
| A Nurse refused instead of everyone without Admin | Unit 2 (the `Admin,Nurse` rows of `Update_AdminChangesTheEmail_…` and `…OfALinkedPatient_…`). API 1 (`UpdatePatient_AsAdminAndNurse_ChangedEmail_…`) |
| The linked check removed | Unit 3 (`Update_AdminChangesTheEmailOfALinkedPatient_…` 2 rows, `…AdminGivesALinkedPatientAnotherPatientsEmail_…`). API 5 (`…AsAdmin_EmailOfLinkedPatient_…`, `…LinkedPatientToAnotherPatientsEmail_…`, `…AsNurse_EmailOfLinkedPatient_…` at its 409 precondition, `UpdatePatient_EmailOfLinkedPatient_LeavesNoPersonalDataInTheLogs`, `LinkAndEmailChange_…("link","emailChange")`) |
| The linked check before the role check | Unit 1 (`Update_NurseChangesTheEmailOfALinkedPatient_…`). API 1 (`UpdatePatient_AsNurse_EmailOfLinkedPatient_…`) |
| The duplicate check before the email checks | Unit 2 (`…NurseGivesAnotherPatientsEmail_…`, `…AdminGivesALinkedPatientAnotherPatientsEmail_…`). API 4 (`…LinkedPatientToAnotherPatientsEmail_…`, `PatientDuplicateTests.UpdatePatient_AsNurse_ToAnotherPatientsEmail_…` 3 rows) |
| The change judged on the email as sent, not normalised | Unit 2 (the spaces rows of `…NurseKeepsTheEmailInAnyCaseOrSpaces_…` and `…AdminRenamesALinkedPatient_…`). API 4 (`…LinkedPatientKeepsOwnEmailInOtherCase_…` both rows, and the existing `PatientDuplicateTests.UpdatePatient_KeepingOwnEmail_Returns200_AndStoresTheNewName` rows `upper` and `spaces`) |
| `Denied()` carries a text | Unit not run for this break (the API filter only; the five unit tests that assert `(Forbidden, null)` were not run against it). API 6: `UpdatePatient_AsNurse_ChangedEmail_…`, `…AsNurse_EmailOfLinkedPatient_…`, `…AsDoctorAndNurse_ChangedEmail_…`, `…AsNurse_ToAnotherPatientsEmail_…` 3 rows (the body is not empty) |
| Every `Forbidden` mapped to an empty 403 | API 1: `ErrorContractTests.UpdateAppointmentToCompleted_AsNurse_Returns403ProblemDetails_WithReason` |
| The row lock never taken | API 2: `LinkAndEmailChange_SamePatientAtTheSameMoment_…` both rows |
| `LinkAsync` does not lock | API 1: `LinkAndEmailChange_…("emailChange","link")` |
| `UpdateAsync` does not lock | API 1: `LinkAndEmailChange_…("link","emailChange")` |
| (2026-12-04, after the lock moved to `backend/Data/PatientLocking.cs`, Q-090) The row lock never taken, in its new place | API 2 of 14 (`Security.PatientEmailChangeTests`): `LinkAndEmailChange_SamePatientAtTheSameMoment_…` both rows |

**The realm and its config rule** (Q-076, Q-084), `test_check_config.py`:

| Break | Result |
|---|---|
| The realm file lets users edit `email` | 1 of 15 failed: `test_the_repository_passes` |
| The rule ignores `registrationAllowed` | 1 of 15: `test_self_registration_fails_and_off_or_unset_passes` |
| A realm without a user profile accepted | 1 of 15: `test_a_realm_without_a_user_profile_fails` |
| `edit` compared without lower-casing | `test_email_editable_by_the_user_fails_in_any_letter_case` failed in 2 of its 3 sub-tests (`USER`, `User`); the lower-case row still passes |
| `view` not checked | `test_email_hidden_from_the_user_fails` failed in both sub-tests (view `[admin]`; no `permissions`) |

**The web form** (Q-078, Q-082, Q-087), Vitest `src/pages/Patient src/auth` (37 tests):

| Break | Result |
|---|---|
| The email editable for everyone on edit | 2 failed: `$roles sees the stored email read-only when editing …` (Nurse; Doctor and Nurse) |
| The email read-only on create too (`&&` → `\|\|`) | 8 failed, among them `lets a nurse type the email when registering a new patient` and both `$roles may change the email when editing` rows |
| Only the first role counts (`roles[0] === "Admin"`) | 1 failed: `who may change a patient's email > 'Nurse and Admin' → true` |
| The edit form opens with the list's row, without loading the patient | 3 failed: both rows of `the form shows and sends the current email, not the one in the list` and `shows why the patient cannot be loaded and does not open the form` |
| (2026-12-04, found by G9 on pull request #92) `Patient.tsx` no longer sets the drawer title on edit (`setDrawerTitle("Edit patient")` removed, the mutant StrykerJS reported as surviving) | After the title check was added to `patientEmailAccess.test.tsx`: 2 of 3 failed, both rows of `the form shows and sends the current email, not the one in the list`. A local StrykerJS run on `Patient.tsx:45-56` then detected 7 of 7 mutants and `mutation_summary.py --fail-on-changed` passed |

**After the change review (2026-12-04).** Two tests were added (Q-091 and the review's suggestion O1) and checked
the same way. Break: `UserService.LinkAsync` no longer clears the account's old patient link (the clearing statement
replaced by an empty block). Filter UnitTests `FullyQualifiedName~UserServiceTests`: 4 of 36 failed,
`Link_DoctorOnly_ClearsTheAccountsPatientLink_AsToday`, `Link_AnotherPatientAfterTheAccountEmailChanged_ReplacesThePatientLink_AndAuditsBoth`,
`Link_WrongPatientCorrected_UnlinkThenCorrectThenLink_…` and `Link_ClearingThePatientLink_AccountWithoutEmail_…`.
The file was restored from a copy and compared byte for byte.

## 2026-12-07: each catalogue page shows only the actions the role may use (R-067), local, not CI

Evidence for the R-067 tests of the Doctors, Patients and Services pages; nothing here changes a status (R-067 stays
Proposed). Run locally on Windows in the worktree of branch feature/r-067-role-visibility, rebased on master at
`11887a7`, after the change review. Each break alone with `sed`, then `npx vitest run src/auth
src/pages/roleVisibility.test.tsx src/routes` in `frontend-web`; the file restored from a copy and compared byte for
byte. Control on the unchanged code: 61 of 61.

| Break (production code) | Result |
|---|---|
| `access.ts`: `POST /api/Patient` also allowed to Doctor | 2 of 61 failed: `RoleTable_POST /api/Patient_AllowsTheRolesOfTheSecurityMatrix` (the table no longer matches SECURITY_TESTING §2) and `PatientsPage_ShowsOnlyTheActionsTheMatrixAllows(Doctor)` |
| `access.ts`: `useCatalogueActions` ignores the roles (every user treated as Admin) | 14 of 61 failed: every non-admin row of `DoctorsPage_…` (5), `ServicesPage_…` (5) and `PatientsPage_ShowsOnlyTheActionsTheMatrixAllows` (4) |
| `Services.tsx`: Delete shown regardless of `actions.remove` | 5 of 61 failed: every non-admin row of `ServicesPage_ShowsOnlyTheActionsTheMatrixAllows` |
| `access.ts`: View hidden from every role (an allowed action hidden, the other direction of Q-022) | 23 of 61 failed: every row of `DoctorsPage_…`, `ServicesPage_…` and `PatientsPage_ShowsOnlyTheActionsTheMatrixAllows` (6 each) and every staff row of `patientListAccess.test.tsx` "shows $roles the patient list…" (5) |

## 2026-12-07: the patient model and archiving (R-044, R-084, R-085), local and CI

Evidence for the R-044 tests of #97. Each break was made alone in the production code, the named tests were run, and
the file was restored from a copy; the same tests passed on the unchanged code. The mutation run (G9) of #97 then found
no undetected mutant on a changed line.

| Break (production code) | Result |
|---|---|
| `PatientServiceImp`: a date of birth of today refused (`>` → `>=`) | unit tests of `PatientModelTests` failed |
| `PatientServiceImp.ArchiveAsync`: future appointments ignored | unit tests of `PatientModelTests` failed |
| `AppointmentService`: booking does not check the archive (R-084) | unit tests of `AppointmentRulesTests` failed |
| `PatientServiceImp.GetAllAsync`: archived patients listed (R-085) | unit tests of `PatientModelTests` failed |
| `PatientServiceImp.GetAllAsync`: same name ordered by Id descending (G9 survivor) | `List_LeavesOutArchivedPatients_SortedByLastNameThenFirstName` failed |
| `PatientServiceImp.ChangedFields`: a first-name change not listed (G9 survivor) | `Patient_CreateAndUpdate_AreAudited_WithoutPersonalData` failed |
| `PatientForm.tsx`: the `^` of the E.164 pattern removed (G9 survivor) | 1 of 30 failed: the row `0+447700900123` |
| `PatientForm.tsx`: first or last name not required, or its 100-character limit removed (4 G9 survivors) | 1 of 30 failed for each break |
| `PatientForm.tsx`: phone not required, or its required rule removed (2 G9 survivors) | 1 of 30 failed for each break: `refuses to save without a phone` |

## 2026-12-07: the Appointments page (R-059, R-060, R-062, R-064, R-065, R-067, R-087 … R-090), local, not CI

Evidence for the tests of the Appointments page (RISK_REGISTER Q-102, Q-103); nothing here changes a status. Run
locally on Linux on the branch of this pull request, based on master at `fe00851`. Each break alone in the
production code, then `npx vitest run src/auth src/pages/Appointment src/routes` in `frontend-web`; the file restored
from a copy before the next break. Control on the unchanged code: 108 of 108 (119 of 119 after the review fixes, last seven rows).

| Break (production code) | Result |
|---|---|
| `AppointmentForm.tsx`: an unchanged time is rebuilt from the form instead of sent back as loaded (R-087) | 3 of 108 failed: rows of `EditAppointment_StatusOrNotesOnly_SendsTheLoadedScheduledAtUnchanged` |
| `localTime.ts`: today's offset used for every day (R-060) | 3 of 108 failed: the daylight-saving rows of `BookAppointment_0900Local_…` and `AppointmentsPage_StaffFilters_…` |
| `appointmentRules.ts`: an appointment starting exactly now counts as not started (`<=` → `<`, R-067) | 9 of 108 failed: rows of `AppointmentsPage_RowActions_FollowRoleAndState` and `EditAppointment_StatusChoices_FollowRoleAndStart` |
| `appointmentRules.ts`: a patient's booking lasts 45 minutes (R-089) | 1 of 108 failed: `BookAppointment_Patient_SendsOwnPatientIdAndFixed30Minutes` |
| `access.ts`: Completed also allowed to Admin (R-067) | 2 of 108 failed: `RoleTable_PUT /api/Appointment/{id} status: Completed_AllowsTheRolesOfTheSecurityMatrix`, `EditAppointment_StatusChoices_FollowRoleAndStart (Admin, 62)` |
| `access.ts`: the patient's appointment list not marked Own (R-067) | 5 of 108 failed: `RoleTable_GET /api/Appointment_…` and the four patient tests of the page |
| `AppointmentForm.tsx`: the edit body drops the reason (R-059) | 3 of 108 failed: edit tests comparing the whole `PUT` body |
| `Appointment.tsx`: the edit form opens with the list row, not the reloaded appointment (R-088) | 1 of 108 failed: `EditAppointment_Opened_UsesTheReloadedAppointmentNotTheListRow` |
| `appointmentRules.ts`: a correction reason of 9 characters accepted (R-062) | 1 of 108 failed: `CorrectStatus_Reason9Characters_SendsNothing` |
| `Appointment.tsx`: a failed list shows the empty table (R-064) | 2 of 108 failed: both rows of `AppointmentsPage_ListFails_…` |
| `appointmentRules.ts`: Cancel offered on a final appointment (R-067) | 7 of 108 failed: rows of `AppointmentsPage_RowActions_FollowRoleAndState` |
| `Appointment.tsx`: the time column shows the API's UTC string (R-065) | 8 of 108 failed: list, round-trip and move tests |
| `Appointment.tsx`: Book shown before the patient's own record is known (review fix, R-067) | 2 of 119 failed: `AppointmentsPage_PatientRecordPending_…`, `AppointmentsPage_PatientRecordFails_…` |
| `Appointment.tsx`: the patient list loaded for every role (review fix) | 1 of 119 failed: `AppointmentsPage_Patient_SendsNoPatientIdAndShowsNoPatientFilter` |
| `Appointment.tsx`: rows left in the API's order (review fix, R-065) | 1 of 119 failed: `AppointmentsPage_List_IsSortedByTime` |
| `Appointment.tsx`: the table never shows it is loading (review fix, R-064) | 1 of 119 failed: `AppointmentsPage_ListPending_ShowsItIsLoading` |
| `AppointmentForm.tsx`: the Book button not set loading while saving, the only double-submit guard after the review (R-062) | 1 of 119 failed: `BookAppointment_DoubleClick_SendsOnePost` |
| `CorrectStatusForm.tsx`: the Correct button not set loading while saving (R-062) | 1 of 119 failed: `CorrectStatus_DoubleClick_SendsOnePost` |
| `AppointmentForm.tsx`: the 500-character limit of the reason removed (R-062) | 1 of 119 failed: `BookAppointment_OverTheLimit_ShowsTheRuleAndSendsNothing (Reason, 501)` |

Not run here (no .NET SDK or Docker on this machine): the API test `AppointmentRoundTripTests` (R-087), whose second
row is its own positive control, and the E2E step of `ClinicalJourney.feature` for the other patient's record, which
now first proves the record exists and belongs to the other patient (R-001). Both run in CI on the pull request.

## 2026-12-08: break catalog back-fill for the Critical and High risks (Q-099 (4)), local, then G11 in CI

Not a status change. Q-099 (4): once G11 worked, the existing unit and API tests of the Critical and High risks get
breaks in the catalog. The 76 breaks are `tests/breaks/B-1001.json` … `B-1077.json`, B-1008 dropped on 2026-12-08 and restored on 2026-12-21 (below); the B-1xxx range keeps them apart
from the breaks other branches add below it. Some also name tests of Medium or Low risks that fail on the same control
(R-013, R-017, R-020, R-082). Each was found by applying a candidate break and running every test that
carries its risks, then kept only for the tests that failed on it for the control's own reason; then every break ran
through `scripts/red_evidence.py` locally (all 76 failed, again after merging `master` on 2026-12-15 as expected, after a baseline on the unchanged code) and runs
again in G11 on the pull request. Component tests (R-059 … R-062, R-087, R-095) are the next step.

| Area | Breaks | Production file |
|---|---|---|
| Patient access (R-001 … R-004) | B-1001 … B-1010 | `backend/api/Auth/PatientAccessPolicy.cs` |
| Role policies (R-002, R-005, R-069) | B-1011 … B-1014, B-1074 | `backend/api/Auth/Policies.cs` |
| Accounts and patient links (R-007, R-091) | B-1015 … B-1024 | `backend/Services/UserService/UserService.cs` |
| Booking (R-009, R-013, R-051, R-087) | B-1025 … B-1032, B-1073 | `backend/Services/AppointmentService/AppointmentService.cs` |
| Medical records (R-010, R-011) | B-1033 … B-1048 | `backend/Services/MedicalRecordService/MedicalRecordService.cs` |
| Patients (R-013, R-017, R-044, R-049, R-069, R-082) | B-1049 … B-1064, B-1075, B-1076 | `backend/Services/PatientService/PatientServiceImp.cs`, `backend/Domain/Constants/PhoneNumber.cs` (B-1053) |
| Tokens, error shape, catalog (R-006, R-057, R-061) | B-1065 … B-1072, B-1077 | `AuthenticationExtensions.cs`, `HospitalControllerBase.cs`, `ServiceServiceImp.cs` |

**Fixed while back-filling.** `PatientWriteAccessTests.UpdatePatient_AsDoctor_ExistingPatient_Returns403_AndChangesNothing`
and `UpdatePatient_AsPatientOrNoRole_ExistingPatient_Returns403_AndChangesNothing` (R-069) stayed green when the
`PatientRegistration` policy let a doctor or a patient in: their body changed the patient's email, and the service
refuses an email change to every role but Admin (R-082) with the same empty 403. The body now keeps the email; the
email rule has its own tests (`PatientEmailChangeTests`, B-1075, B-1076). Both now fail on B-1012 and
B-1074.

**Findings, not fixed here** (each needs a decision or its own change):

- R-069: `PatientWriteAccessTests.UpdatePatient_AsRefusedRole_ToAnotherPatientsEmail_Returns403_AndChangesNothing` has
  the same shape as the two tests fixed above, but cannot keep the email: it checks that a refused role learns nothing
  about another patient's email (R-049). With the doctor or patient let in by the policy, the email rule still answers
  the same empty 403, so the test does not see the policy; B-1012 and B-1074 do not name it. Resolved 2026-12-21: a `Break exception`
  (Q-175 (1)), below.
- B-1024 (the admin's new link lifts the sign-in block) keeps the old value instead of a nearest wrong rule: the
  tried wrong rules also broke the setting of the block, so the test failed on the other half of the control. Resolved
  2026-12-21: a nurse link instead of a patient link, below.

- R-051: `AppointmentBoundaryTests.Book_LocalTime_IsConvertedToUtc`, `Book_UtcTime_IsStoredUnchanged` and
  `TimeZoneTests.Booking_TimeWithOffset_IsStoredAsTheSameInstantInUtc` stay green when `ToUniversalTime()` is replaced
  by `DateTime.SpecifyKind(…, Utc)`: the test host runs in UTC, so a local time is already UTC. They can fail only on a
  host in another time zone (for example `TZ=Europe/Sarajevo` in the test job). Resolved 2026-12-21: the tests run in that zone, below.
- R-010: no API test attaches a record to another patient's appointment; only the unit test sees that check. Resolved 2026-12-21 (B-0649, B-0650), below.
- R-049: no unit test updates a patient to an archived patient's email; at the API level the unique index refuses it
  as well, so the service's own check has no test that sees it alone. Resolved 2026-12-21 (B-0651), below.
- R-009, R-049: the service's overlap and duplicate-email checks are held a second time by the database (exclusion
  constraint, unique index), so their breaks name unit tests only; the API tests see the database control (RED_EVIDENCE
  R-057 above has the same shape).
- R-005, R-020: letting Admin into `ClinicalStaff` in `PatientAccessPolicy` fails no test since the care teams
  (Q-139, Q-140): the controller's own attribute refuses Admin, and an admin has no care team, so
  `PatientAccessPolicyTests.Admin_IsNotClinicalStaff` stays green as well. That break (B-1008) was dropped (restored 2026-12-21, below); the role check
  inside the policy has no test that sees it alone.
- R-061: 39 API assertions read `problem.GetProperty("detail")`, so a missing `detail` fails with a
  `KeyNotFoundException` instead of a message that names the control (`ErrorContractTests.MissingRecord_…` and
  `BusinessRuleBroken_…` fail like that). `DataExposureTests` token and log tests fail on these breaks only by the way
  ("Collections differ"); their own control needs a break that writes a token to the log. Resolved 2026-12-21 (B-0652 … B-0654 and the
  G4 (g) baseline), below.
- 68 unit and API tests of Critical and High risks have no break yet (2026-12-15): list and order tests, the archive and restore
  tests of R-044, the migrations, the R-054 DTO tests, the R-061 contract tests, `TokenValidationTests.ProtectedEndpoint_ValidToken_Returns200`
  and the matrix meta-tests among them. They are reported only (G11 asks for a break or a `Break exception` when a test
  is added or changed). Resolved 2026-12-24 for the 37 still left (B-1076, B-1150 … B-1183), below.

## 2026-12-14: order-dependent component tests and the double-submit guard (R-062, R-064, R-071, R-122), local, not CI

Issue #112: the nightly shuffled component run (`flaky.yml`) failed on seeds 1241700121 and 1522416257.
`AppointmentsPage_ListPending_ShowsItIsLoading` failed alone (it asserted before antd Spin set `aria-busy`, one timer
tick after the loading prop). `BookAppointment_DoubleClick_SendsOnePost` failed in the shuffled order because the
page really sent two POSTs: the booking, correction and record forms guarded a second submit with React state only.
The rows above for `AppointmentForm.tsx` and `CorrectStatusForm.tsx` (2026-12-07) describe that older guard; the
guard is now a ref, and removing `loading` fails only the tests' "loading" precondition (B-0060, B-0290, B-0291).

Each break below failed its test alone, in file order, and through `scripts/red_evidence.py`; the double-click guard
breaks also under seed 1522416257. With no break, the whole frontend suite passed under seeds 1241700121,
1522416257, 11, 4242 and 987654321 (391 of 391).

| Break | Failed |
|---|---|
| B-0282 `Appointment.tsx`: the table never busy while the list loads (R-064) | `AppointmentsPage_ListPending_ShowsItIsLoading`: length 1 expected, 0 |
| B-0283 `Appointment.tsx`: the table never stops being busy (R-064) | `AppointmentsPage_ListPending_ShowsItIsLoading`: length 0 expected, 1 |
| B-0284 `AppointmentForm.tsx`: the state-only guard back (R-122) | `BookAppointment_DoubleClick_SendsOnePost`: two POSTs |
| B-0285 `CorrectStatusForm.tsx`: the state-only guard back (R-122) | `CorrectStatus_DoubleClick_SendsOnePost`: two POSTs |
| B-0286 `MedicalRecordForm.tsx`: the state-only guard back (R-122) | `CreateRecord_DoubleClick_SendsOnePost`: two POSTs |
| B-0287 … B-0289: the guard not released after a refusal (R-122) | the three retry-after-refusal tests: no second request |
| B-0060, B-0290, B-0291: the save button not set loading | the three double-click tests: `ant-btn-loading` missing |

## 2026-12-15: breaks for the most important tenth of the uncovered tests (Q-099 (4)), local, then G11 and G7 in CI

Not a status change. After the back-fill above, about a tenth of the unit, API and component tests of the Critical and
High risks that no break named were chosen by what they protect (access, data that leaks, data that is sent wrong) and
got a break each: B-1078 and B-1081 … B-1095, 16 breaks. Every named test passed on the unchanged code and failed on its break
with the message the break expects, through `scripts/red_evidence.py`.

| Break | Control broken | Test that failed, and how |
|---|---|---|
| B-1078 | The audience is the web client's ID instead of the API's (R-006) | `TokenValidationTests.ProtectedEndpoint_ValidToken_Returns200`: 401 instead of 200 |
| B-1081 | A missing appointment falls back to another appointment of the same patient and doctor (R-010) | `MedicalRecordServiceTests.Create_ForAnAppointmentIdThatDoesNotExist_…`: Ok instead of Invalid |
| B-1082 | A nurse may list archived patients (R-005, R-085) | `PatientArchiveTests.ListArchivedPatients_AsOtherStaffThanAdmin_…` (Nurse): 200 instead of 403 |
| B-1083 | Restoring an active patient answers 404 instead of 409 (R-044) | `PatientArchiveTests.Restore_AnActivePatient_Returns409_AndChangesNothing`: 404 instead of 409 |
| B-1084 | `PatientDto` carries `UserId` (R-054) | `CatalogTests.Patient_ReadsOwnRecord_GetsNoAccountLink`: `["userId"]` undocumented |
| B-1085 | A patient's appointments page loads the staff-only patient list (R-067) | `AppointmentsPage_Patient_SendsNoPatientIdAndShowsNoPatientFilter`: `GET /api/Patient` sent |
| B-1086 | A patient's booking leaves out their own patient ID (R-089) | `BookAppointment_Patient_SendsOwnPatientIdAndFixed30Minutes`: body without `patientId` |
| B-1087 | The edit drawer writes the patient's name into the page title (R-090) | `AppointmentsPage_KeepsReasonNotesAndNamesOutOfUrlTitleAndStorage`: the name found in the title |
| B-1088 | Cancel stays offered after the start (R-067) | `AppointmentsPage_RowActions_FollowRoleAndState`: Cancel on a started appointment |
| B-1089 | A local time takes today's offset, not the chosen day's (R-060) | `BookAppointment_0900Local_SendsThatDaysOffsetAndShows0900`: `+01:00` sent for a summer-time day |
| B-1090 | A late answer to an older list request replaces the newer list (R-064) | `AppointmentsPage_LateAnswer_KeepsTheNewerList` (an older list) |
| B-1091 | The patient email is read-only on create instead of on edit (R-067) | `PatientForm`: `$roles sees the stored email read-only when editing …`: no `readonly` attribute |
| B-1092 | The email is required only on create (R-049) | `PatientForm`: `refuses to save without an email and keeps the stored one`: no required message |
| B-1093 | A refused save closes the patient form (R-062) | `patientRegistration`: `keeps the form open with the API's reason …`: the `Create Patient` button gone |
| B-1094 | The archive switch follows the active-list permission (R-067) | `PatientsPage_OtherStaff_HasNoSwitchAndNeverAsksForArchived`: the switch shown |
| B-1095 | The contract check matches query parameter names by prefix (R-061) | `contract.test.ts`: `reports a query parameter the endpoint does not have …`: nothing reported |

**Finding.** A first break for `ProtectedEndpoint_ValidToken_Returns200`, an issuer with a trailing slash, left the test
green: the token handler ignores a trailing slash when it compares issuers, so that break is equivalent and was
replaced by B-1078. `RecordAuthorTests.CreateRecord_AsNurseAdminOrPatient_…` and `AmendRecord_AsNurseAdminOrPatient_…`
were chosen first, but they carry an approved `Break exception` (the authorization mutants of G9 loosen `DoctorOnly`
role by role), so they got no break here.

**E2E (G7 in CI, not G11).** G11 does not run E2E breaks, and the full stack cannot start in the cloud session
(its network policy refuses `quay.io`, where the Keycloak image comes from). So each break was pushed, one at a time, to
a draft pull request that was closed without merging (#137), and the E2E job ran against it:

| Break (production code) | Run | Scenarios that failed |
|---|---|---|
| `PatientAccessPolicy.CheckAsync`: a linked patient may act for any patient (`own.HasValue` instead of `own == resourcePatientId`) (R-002) | [run 49537631427](https://github.com/sanskikljuc123/Hospital-Management/actions/runs/49537631427/job/152518119907) | 1 of 24: "A patient cannot book for another patient": Expected Forbidden, Actual Created |
| `Policies.Staff` and `PatientAccessPolicy.IsRegistryStaffAsking` let a patient in (R-003) | [run 49538251729](https://github.com/sanskikljuc123/Hospital-Management/actions/runs/49538251729/job/152520312853) | 3 of 24: "Nothing of another patient reaches a patient's browser on the Patients page": Expected Forbidden, Actual OK on its API step; also the two booking scenarios, since a patient then counts as registry staff for every check |

In the second run the scenario's browser steps passed: the web application does not ask for the patient list for a
patient, so only its API step saw the break. The browser steps are held by the frontend's own gate as well.

After these, 63 unit and API tests and 96 component tests of the Critical and High risks are named by no break; some
of them carry an approved `Break exception`.

## 2026-12-21: the findings of 2026-12-08 that no test saw (R-005, R-010, R-020, R-049, R-051, R-061, R-069, R-091, R-109), local, then G11 in CI

Not a status change. The product owner and the test owner accepted every recommendation of the analysis of the findings
listed under 2026-12-08 (`qa-analyst`, 2026-12-21; decisions in RISK_REGISTER Q-175). All seven still held on
`952898e`. Before the time-zone breaks, the whole unit (616) and API (741) suites ran green with `TZ=Europe/Sarajevo`;
the unit and API tests now run in that zone in CI (`ci.yml`, `flaky.yml`, `smoke.yml`), in the mutation runs
(`mutation.yml`), in `scripts/verify.sh` and in the .NET runs of `scripts/red_evidence.py`
(`scripts/tests/test_time_zone_runs.py` keeps it so). Each break below ran through `scripts/red_evidence.py` locally
under that zone: 17 of 17 test results failed as expected, in 14 breaks; the pull-request selection
(`--changed-since origin/master`) also ran B-0415, which names a changed test: 18 of 18 in 15 breaks.

| Break | Control broken | Test that failed, and how |
|---|---|---|
| B-0649 | A doctor's record attached to his own visit of another patient (R-010) | `RecordAuthorTests.CreateRecord_ForOwnStartedVisitOfAnotherPatient_…` (new): `Expected: BadRequest`, `Actual: Created` |
| B-0650 | A nurse's record attached to a visit of another patient (R-010, R-144) | `RecordAuthorTests.CreateRecord_AsNurse_ForAVisitOfAnotherPatient_…` (new): `Expected: BadRequest`, `Actual: Created` |
| B-0651 | An archived patient's email free for an update (R-049) | `PatientModelTests.Update_ToAnArchivedPatientsEmail_…` (new): `(Ok, null)` instead of the conflict |
| B-1008 | Admin counted as clinical staff in the access policy (R-020, R-005), restored | `PatientAccessPolicyTests.Admin_IsNotClinicalStaff` (its fake care team now offers a team, with a doctor as positive control): `Allow` instead of `Forbidden` |
| B-0655, B-0656 | A booked time relabelled as UTC instead of converted (R-051) | `Book_LocalTime_IsConvertedToUtc`: 10:00Z instead of 09:00Z; `TimeZoneTests.Booking_TimeWithOffset_…`: 09:00Z instead of 08:00Z |
| B-0657 | A changed time relabelled as UTC (R-051) | `AppointmentBoundaryTests.Update_LocalTime_IsConvertedToUtc` (new; no test sent a local time to an update before): 10:00Z instead of 09:00Z |
| B-0658 | A nurse assignment's end relabelled as UTC (R-109) | `NurseServiceTests.Assign_StartsNow_…`: the end 09:00Z instead of 08:00Z |
| B-0652, B-0653 | A 404 or 400 message in `title` instead of `detail` (R-061) | `ErrorContractTests.MissingRecord_…`, `BusinessRuleBroken_…`: "The problem has no detail; expected …" |
| B-0414, B-0447 (changed) | Staff fields left out for an administrator (R-068, R-132, R-136) | now `The body has no "email"` / `"birthday"` with the members it has, instead of a `KeyNotFoundException` |
| B-0654 | The `Authorization` header written to the log (R-006, R-005, R-017) | the three `DataExposureTests` log tests: "JWT in [Debug] api.Auth.AuthenticationExtensions …" (the kind and the category, never the value) |
| B-1024 (changed) | The patient block lifted by a nurse link instead of a patient link (R-091), the nearest wrong rule | `UserServiceTests.Link_RemovingPatientLink_…`: "an admin's new patient link must lift the block" |

R-069: `PatientWriteAccessTests.UpdatePatient_AsRefusedRole_ToAnotherPatientsEmail_…` carries a `Break exception`: two
controls in two files refuse with the same empty 403, and each has its own breaks (B-1012, B-1074; B-1075, B-1076).
R-061: G4 (g) refuses a new `GetProperty("detail")` in an API test beyond the file's count on 2026-12-21 (53 reads in
18 files, `DETAIL_READ_BASELINE` in `scripts/check_assertion_rules.py`); the others move to `ErrorBody.AssertDetail`,
`ErrorBody.AssertRefusedAsync` or `JsonBody.Member` when their test changes, and the count only goes down.

## 2026-12-24: the catalogue actions of each role and the refused deletes, end to end (R-005, R-019, R-060, R-062, R-067), local; G7 in CI pending

The scenario names below are those of that day. Since 2026-12-31 the
scenarios about buttons in `CatalogueRoleActions.feature` are the rows of "The buttons each role sees", and the forced requests the rows of "Changing doctors
and services without the buttons" and "Archiving a patient without the button".

Evidence for the E2E scenarios of `CatalogueRoleActions.feature` and `CatalogueRefusals.feature` and the new
São Paulo example of `CatalogueEditing.feature` (UI_TEST_DESIGN Q-m); nothing here changes a status. G11 does not run
E2E breaks, so each break below was applied alone to a local stack and the scenarios of its feature were run, the file
restored before the next. The stack was the one of `docker-compose.yml` with two differences the session's network
needed: the Keycloak image keycloak/keycloak, tag 26.8, from Docker Hub instead of the pinned `quay.io` digest, and the API
built with `dotnet build -c Release` and run on the host with the compose file's settings and its override (sample data
seeded), not in its container. The frontend was the production build (`npm run build`, `vite preview`), rebuilt for
each frontend break. Controls on the unchanged code, on a fresh database: all 32 scenarios passed, among them the 12 new
ones and the 3 birthday examples.

| Break (production code) | Scenarios run | Scenarios that failed, with the message |
|---|---|---|
| `access.ts`: `DELETE /api/Patient/{id}` also for Nurse (R-067) | `CatalogueRoleActions.feature`, 9 | 1: "A nurse adds and edits patients but only views doctors and services": expected `Patients: … on the row [View, Edit]` but was `[View, Edit, Delete]` |
| `access.ts`: `POST /api/Doctor` also for Doctor (R-067) | same, 9 | 1: "A doctor sees only View on the Doctors, Services and Patients pages": expected `Doctors: above the list []` but was `[Add a new Doctor]` |
| `access.ts`: `DELETE /api/Service/{id}` also for Patient (R-067) | same, 9 | 1: "A patient sees only View on the Doctors and Services pages": expected `Services: … on the row [View]` but was `[View, Delete]` |
| `Policies.cs`: `AdminOnly` lets every signed-in user in (`RequireAuthenticatedUser()`) (R-005) | same, 9 | 4: the doctor's, nurse's and patient's forced writes (`POST /api/Doctor 201`, `PUT … 200`, `DELETE … 204` where `403 ""` was expected) and the nurse's archive (`DELETE /api/Patient/:id 204`) |
| `Service.tsx`: a refused delete shows "Delete failed" instead of the API's reason (R-062) | `CatalogueRefusals.feature`, 2 | 1: "Deleting a service a patient still uses …": `GetByText("The service is still used by patients or doctors", Exact)` not visible |
| `Patient.tsx`: a refused archive shows "Delete failed" (R-062) | same, 2 | 1: "Archiving a patient with a future appointment …": `GetByText("The patient has future appointments. Cancel them before archiving the patient.", Exact)` not visible |
| `serviceSlice.ts`: a refused delete drops the row (R-062) | same, 2 | 1: "Deleting a service a patient still uses …": the row "E2E used service …" not visible |
| `DoctorForm.tsx`: the stored birthday read as a time, `dayjs(doctor.birthday)` instead of its date part (R-060) | `CatalogueEditing.feature`, 6 | 2: the São Paulo example (expected `2018-11-04`, was `2018-11-03`) and the New York one (expected `1980-01-02`, was `1980-01-01`) |

No break fails the São Paulo example alone: the read side fails it together with New York (test owner, Q-m (3)). The empty body of the 403 refusals has no break of its own
here: the policy break turns all of them into accepted writes (open for the test owner). The patient row that stays
after a refused archive has no break of its own either; the scenario fails on the `Patient.tsx` break. The component test added beside them, "keeps the
new-doctor form open when the save is refused with an empty 403", is named by B-1100 (G11).

## 2026-12-24: a patient's browser receives nothing of another patient, end to end (R-001, R-002), local; G7 in CI pending

Evidence for the scenario of `PatientDataIsolation.feature` (UI_TEST_DESIGN UI-SEC-04, BUSINESS_FLOWS F-10.7); nothing
here changes a status. G11 does not run E2E breaks, so each break below was applied alone to the local stack of the
section above (the same two differences, sample data seeded), the API rebuilt, the scenario run, and the file restored
before the next. Control on the unchanged code: the scenario passed, and so did the whole E2E suite, 33 of 33.

| Break (production code) | Scenario run | Result, with the message |
|---|---|---|
| `AppointmentController.cs`: a patient's list is narrowed only when it sends a `patientId` (`if (!scope.AllPatients && patientId.HasValue)`) (R-002) | `PatientDataIsolation.feature`, 1 | failed: `Appointments: GET /api/Appointment 200 carries patientId "14", not the signed-in patient's (124, "E2E E2E Patient aebd43e2") (the API's own-patient list scope, R-001 … R-003)`, one line for each foreign `patientId` and `patientName` |
| `MedicalRecordService.cs`: a patient's signed records are not filtered by patient (`Visible(includeDrafts: false).OrderByDescending(…)`) (R-001) | same, 1 | failed: `Medical Records: GET /api/MedicalRecord 200 carries patientId "127", not the signed-in patient's (126, "E2E E2E Patient 039df0de") (…)`, one line for each foreign record |

The first run of the first break failed with `Assert.Empty`, whose message cut each entry before the leaked value; the
two checks now fail with the whole list (rule 19), and the table shows that run. A break that obeys only a `patientId`
the pages never send is not seen by this scenario; that stays with the API tests (`BolaTests`). The other patient's
correction requests are not swept: the other patient has none. The email check is weaker than the name and diagnosis
checks: no list the patient's pages load carries a patient's email, so only `GET /api/User/me` finds the patient's own.
R-003 is not claimed: no page a patient opens requests a patient profile (`PatientRegistry.feature`, UI-NEG-05).

## 2026-12-24: breaks for the unit and API tests of the Critical and High risks that none named (Q-099 (4)), local, then G11 in CI

Not a status change. The last step of the back-fill of 2026-12-08: on master at `228fe9e`, 37 unit and API tests that
carry a Critical or High risk were named by no break and had no `Break exception` (63 after the 2026-12-15 step; the
rest got breaks in the pull requests since). All 37 now have one: 34 new breaks, B-1150 … B-1183, and B-1076, which also
names `PatientDuplicateTests.UpdatePatient_AsNurse_ToAnotherPatientsEmail_Returns403WithEmptyBody_NotTheDuplicate409`
(a nurse let through the email rule gets the duplicate 409 instead of the empty 403). Each break was run through
`scripts/red_evidence.py` locally (`TZ=Europe/Sarajevo`): every named test passed on the unchanged code and failed on its
break with the message the break expects (37 of 37 test results, two each in B-1173 and B-1183). B-1182 and B-1183 were
written after #162 was merged, because it changed the files they break.

| Break | Control broken | Level | Tests that fail on it |
|---|---|---|---|
| B-1150 | The list's from filter includes the given time (AppointmentService.GetAllAsync, R-002) | unit | `AppointmentBoundaryTests.List_FiltersByPatientDoctorAndInclusiveTimeRange_OldestFirst` |
| B-1151 | A controller asks IPatientAccessPolicy instead of checking roles itself (ArchitectureRulesTests, R-001 … R-003) | unit | `ArchitectureRulesTests.Controllers_DoNotDecideOwnershipThemselves` |
| B-1152 | Service contracts carry DTOs, never entities (IPatientService, R-054) | unit | `ArchitectureRulesTests.ServiceInterfaces_DoNotExposeEntities` |
| B-1153 | Restoring a missing patient is NotFound (PatientServiceImp.RestoreAsync, R-044) | unit | `CatalogServiceTests.Patient_UpdateArchiveOrRestoreUnknown_IsNotFound` |
| B-1154 | Restoring a missing patient is 404 (PatientServiceImp.RestoreAsync, R-044) | api | `PatientArchiveTests.DeleteAndRestore_AMissingPatient_Return404` |
| B-1155 | The patient DTO carries the name of the patient's service (PatientServiceImp.Project, R-054) | unit | `CatalogServiceTests.Patient_Dto_CarriesTheServiceName` |
| B-1156 | A service a patient uses is not deleted (ServiceServiceImp.DeleteAsync, R-057) | unit | `CatalogServiceTests.Service_UsedByAPatient_CannotBeDeleted_AndThePatientStays` |
| B-1157 | An unknown service is reported before a duplicate email (PatientServiceImp.CreateAsync, Q-059, R-049) | unit | `PatientDuplicateEmailTests.Create_UnknownServiceAndEmailOfAnotherPatient_IsInvalid_NotConflict` |
| B-1158 | A linked patient's email change is refused for the link before the duplicate (PatientServiceImp.UpdateAsync, Q-079, R-049) | unit | `PatientEmailChangeTests.Update_AdminGivesALinkedPatientAnotherPatientsEmail_ReportsTheLink_NotTheDuplicate` |
| B-1159 | A linked patient's email change is refused for the link before the duplicate (PatientServiceImp.UpdateAsync, Q-079, R-049) | api | `PatientEmailChangeTests.UpdatePatient_AsAdmin_LinkedPatientToAnotherPatientsEmail_Returns409Linked_NotDuplicate` |
| B-1160 | The last name is at most 100 characters (PatientServiceImp.Validate, R-044) | unit | `PatientModelTests.Create_LastNameOver100Characters_IsInvalid` |
| B-1161 | A phone of 8 digits after the + is valid (PhoneNumber.E164Pattern, R-044) | unit | `PatientModelTests.Create_E164Phone_IsStoredAsSent` |
| B-1162 | Only a future Scheduled or Confirmed appointment blocks the archive (PatientServiceImp.ArchiveAsync, Q-094, R-044) | unit | `PatientModelTests.Archive_WithOnlyPastStartedOrCancelledAppointments_Archives_AndKeepsThem` |
| B-1163 | Archiving keeps the patient's medical records (PatientServiceImp.ArchiveAsync, Q-094, R-044) | unit | `PatientModelTests.Archive_KeepsTheMedicalRecords` |
| B-1164 | A restore is audited (PatientServiceImp.RestoreAsync, R-044, R-013) | unit | `PatientModelTests.Restore_ClearsTheArchive_AndIsAudited` |
| B-1165 | A restore is audited (PatientServiceImp.RestoreAsync, R-044, R-013) | api | `PatientArchiveTests.Restore_ReturnsThePatient_ListsThemAgain_AndAuditsArchiveAndRestore` |
| B-1166 | Restoring a patient who is not archived is a conflict (PatientServiceImp.RestoreAsync, Q-095, R-044) | unit | `PatientModelTests.Restore_AnActivePatient_IsConflict_AndChangesNothing` |
| B-1167 | An archived patient is not changed (PatientServiceImp.UpdateAsync, Q-095 C, R-044) | unit | `PatientModelTests.Update_AnArchivedPatient_IsConflict_AndChangesNothing` |
| B-1168 | A deleted service is removed (ServiceServiceImp.DeleteAsync, R-057) | api | `CatalogTests.DeleteService_Unused_Returns204` |
| B-1169 | A saved patient is answered with what was stored, not with the patient before the change (PatientServiceImp.UpdateAsync, R-069) | api | `CatalogTests.UpdatePatient_ReturnsTheUpdatedPatient` |
| B-1170 | Active patients are listed by last name, then first name (PatientServiceImp.GetAllAsync, R-044) | api | `PatientArchiveTests.ListPatients_LeavesOutArchived_SortedByLastNameThenFirstName` |
| B-1171 | A phone that is not E.164 is refused by validation, with the field named (PatientCreationDto, R-044) | api | `PatientArchiveTests.CreatePatient_InvalidNewField_Returns400_AndStoresNothing` |
| B-1172 | The duplicate email is refused with the generic text, without the email (PatientServiceImp.CreateAsync, Q-054, R-049, R-017) | api | `PatientDuplicateTests.CreatePatient_EmailOfAnotherPatient_Returns409ProblemDetails_AndStoresNothing` |
| B-1173 | The email is required, on create and on update (PatientCreationDto, Q-053, R-049) | api | `PatientDuplicateTests.CreatePatient_WithoutEmail_Returns400WithAnEmailError_AndStoresNothing`; `PatientDuplicateTests.UpdatePatient_WithoutEmail_Returns400_AndKeepsTheStoredEmail` |
| B-1174 | A booking lasts at least 5 and at most 480 minutes (AppointmentCreateDto, R-061) | api | `AppointmentValidationTests.PostAppointment_DurationOutsideFiveTo480Minutes_Returns400_AndBooksNothing` |
| B-1175 | A booking of exactly 5 or 480 minutes is accepted (AppointmentCreateDto, R-061) | api | `AppointmentValidationTests.PostAppointment_DurationAtTheLimits_Returns201_AndStoresIt` |
| B-1176 | A service without a name is refused by validation with the field named (ServiceDto, R-061) | api | `ErrorContractTests.InvalidBody_Returns400ProblemDetails_WithFieldErrors` |
| B-1177 | The API's contract matches contracts/openapi.json (AppointmentController, R-061) | api | `OpenApiContractTests.OpenApiContract_MatchesTheCommittedFile` |
| B-1178 | The email migration stops with counts and ids only (PatientEmailUnique, Q-054, R-049) | api | `PatientEmailMigrationTests.Migration_DuplicateOrMissingEmails_StopsWithCountsAndIdsButNoPersonalData_AndChangesNothing` |
| B-1179 | The email migration stores every email trimmed and in lower case (PatientEmailUnique, Q-056, R-049) | api | `PatientEmailMigrationTests.Migration_UniqueEmailsInMixedCase_AreStoredNormalised_AndALaterRegistrationInAnotherCaseGets409` |
| B-1180 | The patient-model migration gives a name without a space the first name Unknown (PatientModel, R-044, R-086) | api | `PatientModelMigrationTests.Migration_SplitsNames_ReplacesPhones_AndGivesEveryPatientADateOfBirth` |
| B-1181 | Every endpoint has a row in the authorization matrix (ServiceController route, R-005) | api | `AuthorizationMatrixTests.EveryEndpoint_HasAMatrixRow` |
| B-1182 | A UTC time is stored and read back as UTC (ApplicationDbContext.UtcDateTimeConverter, R-051) | unit | `AppointmentBoundaryTests.Book_UtcTime_IsStoredUnchanged` |
| B-1183 | A duplicate email refused by the unique index answers the service's own duplicate text (DbUpdateExceptionHandler, R-049) | api | `PatientDuplicateTests.CreatePatient_DuplicateCommittedWhileTheRequestWaits_IsRefusedByTheDatabase_With409TheSameTextAndNoPersonalDataInLogs`; `ConcurrentRegistrationTests.SameEmailRegisteredInParallel_ExactlyOneIsSaved_TheOthersGet409WithTheSameText` |

**Findings, fixed here.** Three tests failed on their break through an exception, not on a check that names the
control (rule 19), and were changed so that they fail on their own assertion:

- `CatalogServiceTests.Service_UsedByAPatient_CannotBeDeleted_AndThePatientStays` (B-1156): the in-memory provider
  refused to delete a service whose patient it was tracking, so the test never reached the service's own in-use check.
  The test now clears the change tracker before the delete, as a new request would; the break now fails its
  `Conflict` assertion.
- `PatientModelTests.Archive_KeepsTheMedicalRecords` (B-1163): `.Single()` became `Assert.Single`, so a deleted record
  fails with "Assert.Single() Failure: The collection was empty" instead of `Sequence contains no elements`.
- `PatientArchiveTests.CreatePatient_InvalidNewField_Returns400_AndStoresNothing` (B-1171): the field errors are read with
  `TryGetProperty` and an assertion message, so a 400 without `errors` fails with "The 400 has no field errors" instead
  of a `KeyNotFoundException` (the R-061 finding of 2026-12-08, for `errors`).

**Finding.** A break of the UTC conversion in `AppointmentService` alone leaves
`AppointmentBoundaryTests.Book_UtcTime_IsStoredUnchanged` green, because `ApplicationDbContext.UtcDateTimeConverter`
turns any time back into UTC on save; B-1182 therefore breaks the converter, which is the control the test proves.

## 2026-12-25: breaks for the component tests that none named (Q-099 (4)), local, then G11 in CI

Not a status change. The component-test step of the back-fill of 2026-12-08: on master at `3695ac8`, 70 component
tests (an `it.each` counted once) were named by no break and had no `Break exception`. 69 of them now have one: 89 new
breaks, B-1300 … B-1326, B-1342 … B-1345, B-1365, B-1366, B-1377 and B-1400 … B-1454. Each break was run through
`scripts/red_evidence.py` locally: every named test passed on the unchanged code and failed on its break with the
message the break expects (90 of 90 test results; B-1426 names two tests). It took four runs: between them the rows of
B-1312 … B-1314 and B-1342 … B-1344 got the quotes Vitest puts around a string argument, B-1325 and B-1326 were written
after the rename below, the double-click test was taken out of B-1404, B-1446 got a replace that lets a value that is not an
integer through, B-1454 was added for the Close control of B-1317's test, and the messages of B-1305, B-1306, B-1310,
B-1321, B-1324, B-1426, B-1434 and B-1435 were made to name what fails. The risks of each break are those of the tests
it names.

| Break | Control broken | Level | Tests that fail on it |
|---|---|---|---|
| B-1300 | The first view lists from the start of today (Q-102 6) | component | `appointments.test.tsx > AppointmentsPage_FirstView_AsksFromTheStartOfTodayInTheUsersZone` |
| B-1301 | The To filter includes the whole chosen day (Q-103 2) | component | `appointments.test.tsx > AppointmentsPage_StaffFilters_SendPatientDoctorAndTheChosenDaysWithTheirOffset` |
| B-1302 | A booking sends the chosen service (R-059) | component | `appointments.test.tsx > BookAppointment_Staff_SendsEveryFieldAndShowsTheScheduledRowAfterSuccess` |
| B-1303 | An edit that keeps the date and time sends back the stored scheduledAt (R-087) | component | `appointments.test.tsx > EditAppointment_StatusOrNotesOnly_SendsTheLoadedScheduledAtUnchanged ($name, $timeZone)` |
| B-1304 | An edit whose load fails shows the API's reason (Q-103 4) | component | `appointments.test.tsx > EditAppointment_LoadFails_ShowsReasonAndOpensNoForm` |
| B-1305 | A refused edit shows the API's reason (R-062) | component | `appointments.test.tsx > EditAppointment_MoveRefused409_ShowsReasonAndKeepsTheRow` |
| B-1306 | A refused cancel shows the API's reason (R-062) | component | `appointments.test.tsx > CancelAppointment_Refused409_ShowsReasonAndKeepsTheStatus` |
| B-1307 | A cancelled appointment's row takes the API's answer (R-059) | component | `appointments.test.tsx > CancelAppointment_Scheduled_ShowsCancelledAndNoCancelAction` |
| B-1308 | Keep in the cancel confirmation sends nothing (R-062) | component | `appointments.test.tsx > CancelAppointment_Dismissed_SendsNothing` |
| B-1309 | A correction reason needs at least 10 characters (Q-062) | component | `appointments.test.tsx > CorrectStatus_Reason9Characters_SendsNothing` |
| B-1310 | A correction reason of exactly 10 characters is sent (Q-062) | component | `appointments.test.tsx > CorrectStatus_Reason10Characters_SendsTheStatusAndTheReason` |
| B-1311 | A booking needs a patient (R-061) | component | `appointments.test.tsx > BookAppointment_EmptyForm_ShowsEveryRequiredMessageAndSendsNothing` |
| B-1312 | A booking lasts at least 5 minutes (R-061) | component | `appointments.test.tsx > BookAppointment_OverTheLimit_ShowsTheRuleAndSendsNothing ($field, $typed.length)` (row "Duration (minutes)', 1") |
| B-1313 | A booking lasts at most 480 minutes (R-061) | component | `appointments.test.tsx > BookAppointment_OverTheLimit_ShowsTheRuleAndSendsNothing ($field, $typed.length)` (row "Duration (minutes)', 3") |
| B-1314 | A booking's reason has at most 500 characters (R-061) | component | `appointments.test.tsx > BookAppointment_OverTheLimit_ShowsTheRuleAndSendsNothing ($field, $typed.length)` (row "Reason', 501") |
| B-1315 | An appointment's notes have at most 2000 characters (R-061) | component | `appointments.test.tsx > EditAppointment_Notes2001Characters_ShowsTheRuleAndSendsNothing` |
| B-1316 | A correction reason has at most 500 characters (R-061) | component | `appointments.test.tsx > CorrectStatus_Reason501Characters_ShowsTheRuleAndSendsNothing` |
| B-1317 | The booking form has no notes (they belong to an edit, R-059) | component | `appointments.test.tsx > BookAppointment_Closed_ShowsNoFormAndSendsNothing` |
| B-1318 | Closing the correction dialog closes it (R-062) | component | `appointments.test.tsx > CorrectStatus_Closed_ShowsNoDialogAndSendsNothing` |
| B-1319 | A correction needs a reason (Q-062) | component | `appointments.test.tsx > CorrectStatus_NoReason_ShowsTheRequiredMessageAndSendsNothing` |
| B-1320 | A booking's reason is sent trimmed (R-059) | component | `appointments.test.tsx > BookAppointment_UntouchedDurationAndPaddedReason_Sends30AndTheTrimmedReason` |
| B-1321 | A new booking starts with 30 minutes (Q-102 2) | component | `appointments.test.tsx > BookAppointment_UntouchedDurationAndPaddedReason_Sends30AndTheTrimmedReason` |
| B-1322 | An empty reason is sent as null (R-059) | component | `appointments.test.tsx > BookAppointment_NoReason_SendsNull` |
| B-1323 | Cleared notes are sent as null (R-059) | component | `appointments.test.tsx > EditAppointment_NotesCleared_SendsNull` |
| B-1324 | A moved date is a move, even at the same time (R-087) | component | `appointments.test.tsx > EditAppointment_DateMoved_SendsTheNewDay` |
| B-1325 | A final appointment's fields are locked (R-059) | component | `appointments.test.tsx > EditAppointment_LocksEverythingButNotesOnlyWhenFinal ($name)` (row "Completed") |
| B-1326 | An appointment that is not final can be changed (R-059) | component | `appointments.test.tsx > EditAppointment_LocksEverythingButNotesOnlyWhenFinal ($name)` (row "Scheduled") |
| B-1342 | A zero offset is written +00:00 (RFC 3339) | component | `localTime.test.ts > WithOffset_$timeZone $date $time` (row "Europe/London' '2027-01-10' '09:00") |
| B-1343 | The offset is the one of the chosen moment, checked a second time (R-060) | component | `localTime.test.ts > WithOffset_$timeZone $date $time` (row "Europe/Sarajevo' '2027-03-28' '01:30") |
| B-1344 | The offset is the one of the chosen day, not of another (R-060) | component | `localTime.test.ts > WithOffset_$timeZone $date $time` (row "Europe/Sarajevo' '2027-03-28' '03:30") |
| B-1345 | The To filter ends at the last millisecond of the day (Q-103 2) | component | `localTime.test.ts > EndOfDay_IsTheLastMillisecondOfTheLocalDay` |
| B-1365 | The stored birthday is shown as its calendar day, west of UTC too (R-060) | component | `DoctorForm.test.tsx > shows and sends the stored birthday as the same day in %s` (row "America/New_York") |
| B-1366 | A birthday is sent as its local calendar day, not as a UTC date (R-060) | component | `DoctorForm.test.tsx > shows and sends the stored birthday as the same day in %s` (row "Europe/Sarajevo") |
| B-1377 | A service's edit sends the stored department back (R-059) | component | `ServiceForm.test.tsx > keeps the department when only the description is changed` |
| B-1400 | A patient's edit keeps the stored email (R-059) | component | `PatientForm.test.tsx > keeps the email when only the name is changed` |
| B-1401 | An email of only spaces is no email (Q-053) | component | `PatientForm.test.tsx > refuses an email of spaces only @R-049` |
| B-1402 | An email of 254 characters is sent (PatientCreationDto) | component | `PatientForm.test.tsx > sends an email of 254 characters @R-049` |
| B-1403 | An email has at most 254 characters (PatientCreationDto) | component | `PatientForm.test.tsx > refuses an email of 255 characters @R-049` |
| B-1404 | A second submit while the save runs is no second save (UI-CON-01) | component | `PatientForm.test.tsx > saves once when the form is submitted again while the save runs, showing the save as running @R-049` |
| B-1405 | The phone is E.164: +12345678 is accepted (Q-016) | component | `PatientForm.test.tsx > the phone $phone is accepted: $accepted @R-044` (row "phone '+12345678' is") |
| B-1406 | The phone is E.164: +123456789012345 is accepted (Q-016) | component | `PatientForm.test.tsx > the phone $phone is accepted: $accepted @R-044` (row "phone '+123456789012345' is") |
| B-1407 | The phone is E.164: +1234567 is refused (Q-016) | component | `PatientForm.test.tsx > the phone $phone is accepted: $accepted @R-044` (row "phone '+1234567' is") |
| B-1408 | The phone is E.164: +1234567890123456 is refused (Q-016) | component | `PatientForm.test.tsx > the phone $phone is accepted: $accepted @R-044` (row "phone '+1234567890123456' is") |
| B-1409 | The phone is E.164: +0123456789 is refused (Q-016) | component | `PatientForm.test.tsx > the phone $phone is accepted: $accepted @R-044` (row "phone '+0123456789' is") |
| B-1410 | The phone is E.164: 38761123456 is refused (Q-016) | component | `PatientForm.test.tsx > the phone $phone is accepted: $accepted @R-044` (row "phone '38761123456' is") |
| B-1411 | The phone is E.164: 0+447700900123 is refused (Q-016) | component | `PatientForm.test.tsx > the phone $phone is accepted: $accepted @R-044` (row "phone '0+447700900123' is") |
| B-1412 | The phone is E.164: +387 61123456 is refused (Q-016) | component | `PatientForm.test.tsx > the phone $phone is accepted: $accepted @R-044` (row "phone '+387 61123456' is") |
| B-1413 | A first name of only spaces is no name (Q-095 G) | component | `PatientForm.test.tsx > refuses a %s of spaces only @R-044` (row "First name") |
| B-1414 | A last name of only spaces is no name (Q-095 G) | component | `PatientForm.test.tsx > refuses a %s of spaces only @R-044` (row "Last name") |
| B-1415 | A patient needs a first name (Q-095 G) | component | `PatientForm.test.tsx > refuses to save without a %s @R-044` (row "First name") |
| B-1416 | A patient needs a last name (Q-095 G) | component | `PatientForm.test.tsx > refuses to save without a %s @R-044` (row "Last name") |
| B-1417 | A first name of 100 characters is sent (PatientRules.MaxNameLength) | component | `PatientForm.test.tsx > a $label of $length characters is sent only up to 100 @R-044` (row "a 'First name' of 100 characters") |
| B-1418 | A first name has at most 100 characters (PatientRules.MaxNameLength) | component | `PatientForm.test.tsx > a $label of $length characters is sent only up to 100 @R-044` (row "a 'First name' of 101 characters") |
| B-1419 | A last name of 100 characters is sent (PatientRules.MaxNameLength) | component | `PatientForm.test.tsx > a $label of $length characters is sent only up to 100 @R-044` (row "a 'Last name' of 100 characters") |
| B-1420 | A last name has at most 100 characters (PatientRules.MaxNameLength) | component | `PatientForm.test.tsx > a $label of $length characters is sent only up to 100 @R-044` (row "a 'Last name' of 101 characters") |
| B-1421 | A patient needs a phone (Q-016) | component | `PatientForm.test.tsx > refuses to save without a phone @R-044` |
| B-1422 | An email must be a valid address (PatientCreationDto) | component | `PatientForm.test.tsx > refuses an email address that is not valid` |
| B-1423 | After a refused save the form saves again (UI-CON-01, Q-054) | component | `patientRegistration.test.tsx > lets the user correct the email and save again after a refusal` |
| B-1424 | A patient's PUT keeps the email (Q-058, R-059) | component | `patientRegistration.test.tsx > sends the patient's fields with the phone as text, the date of birth as a date and the email kept @R-044` |
| B-1425 | A refused service delete shows the API's reason (D-6, R-062) | component | `catalogueErrors.test.tsx > shows why a service cannot be deleted and keeps its row (409)` |
| B-1426 | A refused service save keeps the form open (D-6, R-062) | component | `catalogueErrors.test.tsx > keeps the edit form open with the API's reason when a changed service is refused (400)`; `catalogueErrors.test.tsx > keeps the new-service form open when the save is refused with an empty 403` |
| B-1427 | A refused doctor delete shows the API's reason (D-6, R-062) | component | `catalogueErrors.test.tsx > shows why a doctor cannot be deleted and keeps the row (409)` |
| B-1428 | A refused archive shows the API's reason (Q-094, R-062) | component | `catalogueErrors.test.tsx > shows why a patient cannot be archived and keeps the row (409) @R-044` |
| B-1429 | A refused doctor save shows the API's reason in the form (D-6, R-062) | component | `catalogueErrors.test.tsx > keeps the form open with the API's reason when a new doctor is refused (400)` |
| B-1430 | A saved doctor closes the form (R-062) | component | `catalogueErrors.test.tsx > confirms a saved doctor and closes the form (201)` |
| B-1431 | A refused patient list says why (D-6, R-064) | component | `catalogueErrors.test.tsx > says the user is not allowed when the list is refused with an empty 403 @R-064` |
| B-1432 | A refused service list says why (D-6, R-064) | component | `catalogueErrors.test.tsx > says the user is not allowed when the service list is refused with an empty 403 @R-064` |
| B-1433 | A doctor list that cannot reach the server says so (D-6, R-064) | component | `catalogueErrors.test.tsx > says the server cannot be reached when the request fails on the network @R-064` |
| B-1434 | Edit passes the whole patient record, the email included (R-059) | component | `catalogueTables.test.tsx > passes the whole patient record to Edit, including the email` |
| B-1435 | A patient's archive asks before it sends (Q-094) | component | `catalogueTables.test.tsx > asks to archive the patient before Delete sends the request` |
| B-1436 | Cancel in the restore confirmation sends nothing (Q-098) | component | `patientArchive.test.tsx > RestorePatient_Cancelled_SendsNothingAndKeepsTheRow` |
| B-1437 | A restore refused with 404 reloads the archived list (Q-098) | component | `patientArchive.test.tsx > RestorePatient_Refused_ShowsTheReasonAndReloadsTheArchivedList ($status)` (row "(404)") |
| B-1438 | A restore refused with 409 reloads the archived list (Q-098) | component | `patientArchive.test.tsx > RestorePatient_Refused_ShowsTheReasonAndReloadsTheArchivedList ($status)` (row "(409)") |
| B-1439 | A restore refused with 403 keeps the list as it is (Q-098) | component | `patientArchive.test.tsx > RestorePatient_RefusedWith403_SaysNotAllowedAndKeepsTheRow` |
| B-1440 | A restore that reached no server keeps the list as it is (Q-098) | component | `patientArchive.test.tsx > RestorePatient_NetworkDown_SaysTheServerCouldNotBeReachedAndKeepsTheRow` |
| B-1441 | A restored patient leaves the archived list (Q-098) | component | `patientArchive.test.tsx > RestorePatient_Confirmed_RemovesTheRowAndTheActiveListShowsThePatient` |
| B-1442 | An archived patient leaves the active list (Q-094) | component | `patientArchive.test.tsx > ArchivePatient_Confirmed_SaysPatientArchivedAndTheArchivedViewShowsThePatient` |
| B-1443 | A date-time query parameter may be a date alone, as the API binds it (R-061) | component | `contract.test.ts > accepts the query parameters an endpoint declares, with values of their types` |
| B-1444 | Query parameter names are compared without case (R-061) | component | `contract.test.ts > compares query parameter names without case, as the API binds them` |
| B-1445 | A query parameter on an endpoint that takes none is reported (R-061) | component | `contract.test.ts > reports a query parameter on an endpoint that takes none` |
| B-1446 | A query value that is not an integer is reported (contract check) | component | `contract.test.ts > reports a value of the wrong type` |
| B-1447 | An int32 parameter must be within the 32-bit range (R-061) | component | `contract.test.ts > reports an integer outside the 32-bit range the API binds` |
| B-1448 | A single-value query parameter sent twice is reported (R-061) | component | `contract.test.ts > reports a single-value query parameter sent twice` |
| B-1449 | A path parameter's type is checked (R-061) | component | `contract.test.ts > checks the type of a path parameter` |
| B-1450 | A method the API does not offer on a path is reported (R-061) | component | `contract.test.ts > reports a method the API does not offer on a path` |
| B-1451 | A body field of the wrong type is reported (R-061) | component | `contract.test.ts > reports a request body field of the wrong type` |
| B-1452 | A ProblemDetails response is read whatever its JSON media type (R-061) | component | `contract.test.ts > accepts a mocked ProblemDetails error where the API sends one` |
| B-1453 | A mocked error body the API never sends is reported (R-061) | component | `contract.test.ts > reports a mocked error with a body where the API sends none (ownership 403)` |
| B-1454 | Close shuts the booking drawer (R-062) | component | `appointments.test.tsx > BookAppointment_Closed_ShowsNoFormAndSendsNothing` |

**Finding, fixed here.** `appointments.test.tsx > EditAppointment_$name_LocksEverythingButNotesOnlyWhenFinal` was shown
as `EditAppointment_undefined` for both rows, because Vitest read `$name_LocksEverythingButNotesOnlyWhenFinal` as one
property name. Its title is now `EditAppointment_LocksEverythingButNotesOnlyWhenFinal ($name)`, so a failure names its
row and B-1325 and B-1326 can name the `Completed` and the `Scheduled` row.

**Finding, not fixed.** `patientRegistration.test.tsx > sends one POST when Create Patient is double-clicked (UI-CON-01)`
is the one test left without a break. Two controls in `PatientForm.tsx` each stop the second save on their own: the
`saving` ref and the busy (`loading`) Create button; B-1404 removes the ref and the test stays green. A break that
removes both (the three lines `if (saving.current) return;`, `saving.current = true;` and `setIsSaving(true);`) makes the
test fail, but before its check of the requests: the toast "Patient created" never appears (`Unable to find an element
with the text: Patient created`), so the failure does not name the second POST (rule 19). `PatientForm.test.tsx > saves
once when the form is submitted again while the save runs, showing the save as running` proves the ref (B-1404). The
code owner decides whether the double-click test gets a `Break exception` (Q-099 (2)), or the test or a second test is
changed so that two saves fail on the request check.

## 2026-12-25: a list that fails to load says so until it loads (R-064, D-23), local, then G11 in CI

Not a status change (R-064 stays `Proposed`; its status is the test owner's). The Doctors, Services and Patients pages
(active and archived) now show a failed list's reason in the page with "Try again", instead of an empty table and
"Total … : 0" (accepted by the product owner on 2026-12-24; texts as on the Appointments page). Each break below was run
through `scripts/red_evidence.py` locally: every named test passed on the changed code and failed on its break with the
message the break expects (50 of 50 test results). B-1431 … B-1433 now name the rows of the new test that replaced the
three toast-only list tests, and expect the reason twice (toast and page). The other component breaks of the files this
change touches were run as well: 54 of 54 test results in 43 breaks
failed as expected

| Break | Control broken | Tests that fail on it |
|---|---|---|
| B-1456 | A doctor list that failed shows its reason in the page, not an empty table (R-064) | `catalogueErrors.test.tsx > CataloguePage_ListFails_KeepsTheErrorAfterTheToastAndShowsNoTableOrCount ($page, $name)` (row "'Doctors', 'network failure'"); `catalogueErrors.test.tsx > CataloguePage_ListFails_KeepsTheErrorAfterTheToastAndShowsNoTableOrCount ($page, $name)` (row "'Doctors', 'empty 403'"); `catalogueErrors.test.tsx > CataloguePage_ListFails_KeepsTheErrorAfterTheToastAndShowsNoTableOrCount ($page, $name)` (row "'Doctors', '500'") |
| B-1457 | The Doctors heading shows no count while the list failed (R-064) | `catalogueErrors.test.tsx > CataloguePage_ListFails_KeepsTheErrorAfterTheToastAndShowsNoTableOrCount ($page, $name)` (row "'Doctors', 'network failure'"); `catalogueErrors.test.tsx > CataloguePage_ListFails_KeepsTheErrorAfterTheToastAndShowsNoTableOrCount ($page, $name)` (row "'Doctors', 'empty 403'"); `catalogueErrors.test.tsx > CataloguePage_ListFails_KeepsTheErrorAfterTheToastAndShowsNoTableOrCount ($page, $name)` (row "'Doctors', '500'") |
| B-1458 | Try again asks for the doctors list again (R-064) | `catalogueErrors.test.tsx > CataloguePage_TryAgainAfterAFailedList_ShowsTheTableLoadingThenTheRowsAndTheCount ($page)` (row "'Doctors'") |
| B-1459 | A new doctors list request clears the old failure (R-064) | `catalogueErrors.test.tsx > CataloguePage_TryAgainAfterAFailedList_ShowsTheTableLoadingThenTheRowsAndTheCount ($page)` (row "'Doctors'") |
| B-1460 | A failed doctors list keeps its reason (R-064) | `catalogueErrors.test.tsx > CataloguePage_ListFails_KeepsTheErrorAfterTheToastAndShowsNoTableOrCount ($page, $name)` (row "'Doctors', 'network failure'"); `catalogueErrors.test.tsx > CataloguePage_ListFails_KeepsTheErrorAfterTheToastAndShowsNoTableOrCount ($page, $name)` (row "'Doctors', 'empty 403'"); `catalogueErrors.test.tsx > CataloguePage_ListFails_KeepsTheErrorAfterTheToastAndShowsNoTableOrCount ($page, $name)` (row "'Doctors', '500'") |
| B-1461 | A service list that failed shows its reason in the page, not an empty table (R-064) | `catalogueErrors.test.tsx > CataloguePage_ListFails_KeepsTheErrorAfterTheToastAndShowsNoTableOrCount ($page, $name)` (row "'Services', 'network failure'"); `catalogueErrors.test.tsx > CataloguePage_ListFails_KeepsTheErrorAfterTheToastAndShowsNoTableOrCount ($page, $name)` (row "'Services', 'empty 403'"); `catalogueErrors.test.tsx > CataloguePage_ListFails_KeepsTheErrorAfterTheToastAndShowsNoTableOrCount ($page, $name)` (row "'Services', '500'") |
| B-1462 | The Services heading shows no count while the list failed (R-064) | `catalogueErrors.test.tsx > CataloguePage_ListFails_KeepsTheErrorAfterTheToastAndShowsNoTableOrCount ($page, $name)` (row "'Services', 'network failure'"); `catalogueErrors.test.tsx > CataloguePage_ListFails_KeepsTheErrorAfterTheToastAndShowsNoTableOrCount ($page, $name)` (row "'Services', 'empty 403'"); `catalogueErrors.test.tsx > CataloguePage_ListFails_KeepsTheErrorAfterTheToastAndShowsNoTableOrCount ($page, $name)` (row "'Services', '500'") |
| B-1463 | Try again asks for the services list again (R-064) | `catalogueErrors.test.tsx > CataloguePage_TryAgainAfterAFailedList_ShowsTheTableLoadingThenTheRowsAndTheCount ($page)` (row "'Services'") |
| B-1464 | A new services list request clears the old failure (R-064) | `catalogueErrors.test.tsx > CataloguePage_TryAgainAfterAFailedList_ShowsTheTableLoadingThenTheRowsAndTheCount ($page)` (row "'Services'") |
| B-1465 | A failed services list keeps its reason (R-064) | `catalogueErrors.test.tsx > CataloguePage_ListFails_KeepsTheErrorAfterTheToastAndShowsNoTableOrCount ($page, $name)` (row "'Services', 'network failure'"); `catalogueErrors.test.tsx > CataloguePage_ListFails_KeepsTheErrorAfterTheToastAndShowsNoTableOrCount ($page, $name)` (row "'Services', 'empty 403'"); `catalogueErrors.test.tsx > CataloguePage_ListFails_KeepsTheErrorAfterTheToastAndShowsNoTableOrCount ($page, $name)` (row "'Services', '500'") |
| B-1466 | The Services page shows the list's own reason, not the last save's (R-064) | `catalogueErrors.test.tsx > ServicesPage_ListFailedThenASaveIsRefused_KeepsTheListsReason` |
| B-1467 | A patient list that failed shows its reason in the page, not an empty table (R-064) | `catalogueErrors.test.tsx > CataloguePage_ListFails_KeepsTheErrorAfterTheToastAndShowsNoTableOrCount ($page, $name)` (row "'Patients', 'network failure'"); `catalogueErrors.test.tsx > CataloguePage_ListFails_KeepsTheErrorAfterTheToastAndShowsNoTableOrCount ($page, $name)` (row "'Patients', 'empty 403'"); `catalogueErrors.test.tsx > CataloguePage_ListFails_KeepsTheErrorAfterTheToastAndShowsNoTableOrCount ($page, $name)` (row "'Patients', '500'"); `patientArchive.test.tsx > PatientsPage_ArchivedListRefused_KeepsTheErrorAndShowsNoActivePatients @R-064` |
| B-1468 | The Patients heading shows no count while the list failed (R-064) | `catalogueErrors.test.tsx > CataloguePage_ListFails_KeepsTheErrorAfterTheToastAndShowsNoTableOrCount ($page, $name)` (row "'Patients', 'network failure'"); `catalogueErrors.test.tsx > CataloguePage_ListFails_KeepsTheErrorAfterTheToastAndShowsNoTableOrCount ($page, $name)` (row "'Patients', 'empty 403'"); `catalogueErrors.test.tsx > CataloguePage_ListFails_KeepsTheErrorAfterTheToastAndShowsNoTableOrCount ($page, $name)` (row "'Patients', '500'"); `patientArchive.test.tsx > PatientsPage_ArchivedListRefused_KeepsTheErrorAndShowsNoActivePatients @R-064` |
| B-1469 | Try again asks for the patient list of the view again (R-064) | `catalogueErrors.test.tsx > CataloguePage_TryAgainAfterAFailedList_ShowsTheTableLoadingThenTheRowsAndTheCount ($page)` (row "'Patients'"); `patientArchive.test.tsx > PatientsPage_TryAgainAfterAFailedArchivedList_LoadsTheArchivedList @R-064` |
| B-1470 | A failed archived list says the archived patients could not be loaded (R-064) | `patientArchive.test.tsx > PatientsPage_ArchivedListRefused_KeepsTheErrorAndShowsNoActivePatients @R-064` |
| B-1471 | A new active patient list request clears the old failure (R-064) | `catalogueErrors.test.tsx > CataloguePage_TryAgainAfterAFailedList_ShowsTheTableLoadingThenTheRowsAndTheCount ($page)` (row "'Patients'") |
| B-1472 | A failed active patient list keeps its reason (R-064) | `catalogueErrors.test.tsx > CataloguePage_ListFails_KeepsTheErrorAfterTheToastAndShowsNoTableOrCount ($page, $name)` (row "'Patients', 'network failure'"); `catalogueErrors.test.tsx > CataloguePage_ListFails_KeepsTheErrorAfterTheToastAndShowsNoTableOrCount ($page, $name)` (row "'Patients', 'empty 403'"); `catalogueErrors.test.tsx > CataloguePage_ListFails_KeepsTheErrorAfterTheToastAndShowsNoTableOrCount ($page, $name)` (row "'Patients', '500'") |
| B-1473 | A new archived list request clears the old failure (R-064) | `patientArchive.test.tsx > PatientsPage_TryAgainAfterAFailedArchivedList_LoadsTheArchivedList @R-064` |
| B-1474 | A failed archived list keeps its reason (R-064) | `patientArchive.test.tsx > PatientsPage_ArchivedListRefused_KeepsTheErrorAndShowsNoActivePatients @R-064` |
| B-1475 | Try again in the archived view reloads the archived list (R-064) | `patientArchive.test.tsx > PatientsPage_TryAgainAfterAFailedArchivedList_LoadsTheArchivedList @R-064` |
| B-1476 | A late failure of an older active list request is ignored (R-064) | `patientArchive.test.tsx > PatientsPage_OlderActiveFailureArrivesLast_KeepsTheNewerListWithoutAnError @R-064` |
| B-1477 | A late failure of an older archived list request is ignored (R-064) | `patientArchive.test.tsx > PatientsPage_OlderArchivedFailureArrivesLast_KeepsTheNewerArchivedList @R-064` |
| B-1478 | The archived view shows the archived list's reason (R-064) | `patientArchive.test.tsx > PatientsPage_ArchivedListRefused_KeepsTheErrorAndShowsNoActivePatients @R-064` |
| B-1431 | A refused patient list says why (D-6, R-064) | `catalogueErrors.test.tsx > CataloguePage_ListFails_KeepsTheErrorAfterTheToastAndShowsNoTableOrCount ($page, $name)` (row "'Patients', 'empty 403'") |
| B-1432 | A refused service list says why (D-6, R-064) | `catalogueErrors.test.tsx > CataloguePage_ListFails_KeepsTheErrorAfterTheToastAndShowsNoTableOrCount ($page, $name)` (row "'Services', 'empty 403'") |
| B-1433 | A doctor list that cannot reach the server says so (D-6, R-064) | `catalogueErrors.test.tsx > CataloguePage_ListFails_KeepsTheErrorAfterTheToastAndShowsNoTableOrCount ($page, $name)` (row "'Doctors', 'network failure'") |
| B-1479 | A late failure of an older doctor list request is ignored (R-064) | `catalogueErrors.test.tsx > DoctorsPage_OlderFailureArrivesAfterANewerList_KeepsTheListWithoutAnError` |

**Finding, fixed here.** `fetchPatients.rejected`, `fetchArchivedPatients.rejected` and `fetchDoctors.rejected` had no
check that the failure belonged to the newest request (the doctor list is also loaded by the Appointments page, into the
same store, Q-043). Once the reason is shown in the page, a late failure of an older request would have put the error
over a newer list; B-1476, B-1477 and B-1479 show the three checks are needed. The design had the checks for the
patient lists only (missed by analysis for the doctor list; found in review).

Added after G11 and G9 on the pull request (2026-12-25): two changed tests had no break (`catalogueTables.test.tsx > passes the clicked patient to View`, changed only by the new `handleReload` prop, and `roleVisibility.test.tsx > PatientsPage_StaffListRefusedWith403_ShowsTheApiRefusal`), and mutation testing found that nothing failed when `pagination={false}` or `scroll={{ y: 380 }}` of the three tables changed (lines this change moved into the error branch). The new test `CatalogueTable_ElevenRows_ShowsAllInOneTableThatScrolls` (R-037, UI-BND-09) and the breaks below close both; each was run through `scripts/red_evidence.py` locally: 10 of 10 test results failed as expected.

| Break | Control broken | Tests that fail on it |
|---|---|---|
| B-1519 | View hands over the clicked patient (R-063) | `src/pages/catalogueTables.test.tsx > catalogue tables open the clicked row in View @R-063 passes the clicked patient to View` |
| B-1520 | A refused patient list shows the API's reason in the page (R-064, R-067) | `src/pages/roleVisibility.test.tsx > catalogue actions follow the role matrix @R-067 PatientsPage_StaffListRefusedWith403_ShowsTheApiRefusal` |
| B-1521 | The Doctors table shows every row, not a first page (R-037) | `src/pages/catalogueTables.test.tsx > a catalogue table shows every row the API returned in one scrolling table @R-037 CatalogueTable_ElevenRows_ShowsAllInOneTableThatScrolls ($page)` (row "'Doctors'") |
| B-1522 | The Patients table shows every row, not a first page (R-037) | `src/pages/catalogueTables.test.tsx > a catalogue table shows every row the API returned in one scrolling table @R-037 CatalogueTable_ElevenRows_ShowsAllInOneTableThatScrolls ($page)` (row "'Patients'") |
| B-1523 | The Services table shows every row, not a first page (R-037) | `src/pages/catalogueTables.test.tsx > a catalogue table shows every row the API returned in one scrolling table @R-037 CatalogueTable_ElevenRows_ShowsAllInOneTableThatScrolls ($page)` (row "'Services'") |
| B-1524 | The Doctors table body scrolls under a fixed header (R-037) | `src/pages/catalogueTables.test.tsx > a catalogue table shows every row the API returned in one scrolling table @R-037 CatalogueTable_ElevenRows_ShowsAllInOneTableThatScrolls ($page)` (row "'Doctors'") |
| B-1525 | The Patients table body scrolls under a fixed header (R-037) | `src/pages/catalogueTables.test.tsx > a catalogue table shows every row the API returned in one scrolling table @R-037 CatalogueTable_ElevenRows_ShowsAllInOneTableThatScrolls ($page)` (row "'Patients'") |
| B-1526 | The Services table body scrolls under a fixed header (R-037) | `src/pages/catalogueTables.test.tsx > a catalogue table shows every row the API returned in one scrolling table @R-037 CatalogueTable_ElevenRows_ShowsAllInOneTableThatScrolls ($page)` (row "'Services'") |

## 2026-12-25: an appointment save names its version, and a patient books 30 minutes and at most 3 upcoming visits (R-088, R-089), local, then G11 in CI

Not a status change (R-088 and R-089 stay `Proposed`; their ratings and statuses are the test owner's, and ARCHITECTURE
D-12 was then Open; the repository owner decided it as proposed on 2026-12-28). Each break below was run through `scripts/red_evidence.py` locally:
every named test passed on the changed code and failed on its break with the message the break expects (57 of 57 test
results in 49 breaks). Six messages were first written as `Expected: (…)`; xUnit prints a tuple as `Expected: Tuple (…)`,
so those six were corrected and run again. B-1305 now finds the new catch of the edit form, which reads the refusal's
message and status, and also names the stale-save test. B-1499 moves the limit after the slot check instead of removing
the slot check, because without the slot check the limit test still passes.

| Break | Control broken | Level | Tests that fail on it |
|---|---|---|---|
| B-1480 | Patient: 30 minutes only (R-089) | unit | `PatientBookingLimitTests.Book_PatientOtherDurationThan30_IsInvalid_AndWritesNothing` (row "minutes: 29") |
| B-1481 | Patient: 30 minutes only (HTTP) (R-089) | api | `PatientBookingContractTests.PostAppointment_PatientOtherThan30Minutes_Returns400WithTheRule_AndBooksNothing` (row "minutes: 29") |
| B-1482 | Only a patient is limited (R-089) | unit | `PatientBookingLimitTests.Book_NonPatientCaller_FourthOf45Minutes_IsScheduled` |
| B-1483 | Staff are not limited (HTTP) (R-089) | api | `PatientBookingContractTests.PostAppointment_StaffForAPatientWithThreeUpcoming_Returns201For45Minutes` |
| B-1484 | Only the Patient role is limited (R-089) | unit | `PatientBookingLimitTests.Book_NonPatientCaller_FourthOf45Minutes_IsScheduled` (row "role: "offline_access"") |
| B-1485 | A patient who is an admin is not limited (R-089) | unit | `PatientBookingLimitTests.Book_PatientWhoIsAlsoStaff_FourthOf45Minutes_IsScheduled` (row "staffRole: "Admin"") |
| B-1486 | A patient who is a doctor is not limited (R-089) | unit | `PatientBookingLimitTests.Book_PatientWhoIsAlsoStaff_FourthOf45Minutes_IsScheduled` (row "staffRole: "Doctor"") |
| B-1487 | A patient who is a nurse is not limited (R-089) | unit | `PatientBookingLimitTests.Book_PatientWhoIsAlsoStaff_FourthOf45Minutes_IsScheduled` (row "staffRole: "Nurse"") |
| B-1488 | A fourth upcoming visit is refused (R-089) | unit | `PatientBookingLimitTests.Book_PatientWithThreeUpcomingScheduledOrConfirmed_IsConflict_AndWritesNothing` |
| B-1489 | A fourth upcoming visit is refused (HTTP) (R-089) | api | `PatientBookingContractTests.PostAppointment_PatientWithThreeUpcoming_Returns409WithTheLimit_AndBooksNothing` |
| B-1490 | A third visit is allowed (R-089) | unit | `PatientBookingLimitTests.Book_PatientWithTwoUpcoming_IsScheduled` |
| B-1491 | A visit starting now is not upcoming (R-089) | unit | `PatientBookingLimitTests.Book_PatientWithThreeWhereOneStartsNowOrHasStarted_IsScheduled` (row "minutesAfterFirstStart: 0") |
| B-1492 | Confirmed visits count (R-089) | unit | `PatientBookingLimitTests.Book_PatientWithThreeUpcomingScheduledOrConfirmed_IsConflict_AndWritesNothing` (row "third: Confirmed") |
| B-1493 | A cancelled visit frees a place (R-089) | unit | `PatientBookingLimitTests.Book_PatientWithThreeUpcomingOneCancelled_IsScheduled` |
| B-1494 | Cancelled and started visits do not count (SQL) (R-089) | api | `PatientBookingContractTests.PostAppointment_PatientWithTwoUpcomingOneCancelledOneStarted_Returns201` |
| B-1495 | Only the patient's own visits count (R-089) | unit | `PatientBookingLimitTests.Book_PatientWhileAnotherPatientHasThreeUpcoming_IsScheduled` |
| B-1496 | Counted under the patient row lock (R-089) | api | `ConcurrentBookingTests.PatientBookingsInParallel_AtTwoUpcoming_ExactlyOneIsBooked_TheOtherGets409` |
| B-1497 | Archived before the limit (R-089) | unit | `PatientBookingLimitTests.Book_PatientArchivedWithThreeUpcoming_IsRefusedAsArchived` |
| B-1498 | Duration before archived (R-089) | unit | `PatientBookingLimitTests.Book_PatientArchivedAndNot30_IsRefusedForTheDuration` |
| B-1499 | Limit before doctor busy (R-089) | unit | `PatientBookingLimitTests.Book_PatientWithThreeUpcomingOnABusySlot_IsRefusedForTheLimit` |
| B-1500 | Duration rule after past and time zone (R-089) | unit | `PatientBookingLimitTests.Book_PatientWithoutTimeZoneAndNot30_IsRefusedForTheTimeZone`; `PatientBookingLimitTests.Book_PatientInThePastAndNot30_IsRefusedAsPast` |
| B-1501 | Ownership is checked before any booking rule (R-089, R-002) | api | `PatientBookingContractTests.PostAppointment_PatientForAnotherPatientWithWrongDuration_Returns403Empty_AndBooksNothing` |
| B-1502 | A PUT with another version is refused (R-088) | unit | `AppointmentVersionTests.Update_StaleVersion_IsConflict_AndChangesNothing`; `AppointmentVersionTests.Update_NotesOfCompletedVisitWithStaleVersion_IsConflict_AndKeepsTheNotes` |
| B-1503 | A PUT with another version is refused (HTTP) (R-088) | api | `AppointmentVersionContractTests.PutAppointment_StaleVersion_Returns409WithTheReason_AndChangesNothing`; `AppointmentWriteAccessTests.PutAppointment_PatientWithStaleVersion_Returns403Empty_NotTheStaleReason`; `ConcurrentAppointmentEditTests.PutAppointment_TwoSavesWithTheSameVersionAtOnce_OneIsSaved_TheOtherGets409` |
| B-1504 | A version ahead of the stored one is refused too (R-088) | unit | `AppointmentVersionTests.Update_StaleVersion_IsConflict_AndChangesNothing` (row "sent: 3") |
| B-1505 | Update and cancel raise the version (R-088) | unit | `AppointmentVersionTests.Update_CurrentVersion_IsSaved_AndRaisesTheVersionByOne`; `AppointmentVersionTests.Cancel_BeforeStart_RaisesTheVersionByOne`; `AppointmentVersionTests.Update_NotesOfCompletedVisitWithCurrentVersion_IsSaved_AndRaisesIt` |
| B-1506 | Update raises the version (HTTP, parallel) (R-088) | api | `AppointmentVersionContractTests.PutAppointment_CurrentVersion_Returns200_AndRaisesTheVersion`; `ConcurrentAppointmentEditTests.PutAppointment_TwoSavesWithTheSameVersionAtOnce_OneIsSaved_TheOtherGets409` |
| B-1507 | Correct-status raises the version (R-088) | unit | `AppointmentVersionTests.CorrectStatus_ReopenCancelled_RaisesTheVersionByOne` |
| B-1508 | The DTO carries the version (R-088) | unit | `AppointmentVersionTests.Book_NewAppointment_HasVersion1` |
| B-1509 | The DTO carries the version (HTTP) (R-088) | api | `AppointmentVersionContractTests.PostAndGetAppointment_New_CarryVersion1` |
| B-1510 | A new appointment starts at version 1 (R-088) | unit | `AppointmentVersionTests.Book_NewAppointment_HasVersion1` |
| B-1511 | A PUT must name a version (R-088) | api | `AppointmentVersionContractTests.PutAppointment_WithoutVersion_Returns400NamingVersion_AndChangesNothing` |
| B-1512 | Existing appointments get version 1 (R-088) | api | `AppointmentVersionMigrationTests.Migration_ExistingAppointment_GetsVersion1` |
| B-1513 | The version is compared under the appointment row lock (R-088) | api | `ConcurrentAppointmentEditTests.PutAppointment_TwoSavesWithTheSameVersionAtOnce_OneIsSaved_TheOtherGets409` |
| B-1514 | The edit form sends the version it opened with (R-088) | component | `src/pages/Appointment/appointments.test.tsx > EditAppointment_Opened_UsesTheReloadedAppointmentNotTheListRow` |
| B-1515 | The notes-only form sends the version it opened with (R-088) | component | `src/pages/Appointment/appointments.test.tsx > EditAppointment_FinalNotesOnly_SendsTheVersionItOpenedWith` |
| B-1516 | A 409 on an edit reloads the list (R-088) | component | `src/pages/Appointment/appointments.test.tsx > EditAppointment_Stale409_ShowsTheReasonKeepsTheInputAndReloadsTheList` |
| B-1517 | Other refusals do not reload the list (R-088) | component | `src/pages/Appointment/appointments.test.tsx > EditAppointment_Refused400_ShowsTheReasonAndDoesNotReloadTheList` |
| B-1518 | The refused edit carries its status (R-088) | component | `src/pages/Appointment/appointments.test.tsx > EditAppointment_Stale409_ShowsTheReasonKeepsTheInputAndReloadsTheList` |
| B-1305 | A refused edit shows the API's reason (R-062) (R-062, R-088) | component | `src/pages/Appointment/appointments.test.tsx > EditAppointment_MoveRefused409_ShowsReasonAndKeepsTheRow`; `src/pages/Appointment/appointments.test.tsx > EditAppointment_Stale409_ShowsTheReasonKeepsTheInputAndReloadsTheList` |
| B-1527 | A cancellation after the start is refused, and keeps the version (R-088, R-014) | unit | `AppointmentVersionTests.Cancel_AfterStart_IsRefused_AndKeepsTheVersion` |
| B-1528 | A started cancelled appointment is not reopened, and keeps the version (R-088, R-014) | unit | `AppointmentVersionTests.CorrectStatus_ReopenAfterStart_IsRefused_AndKeepsTheVersion` |
| B-1529 | Only a doctor completes a visit; the refusal keeps the version (R-088, R-014) | unit | `AppointmentVersionTests.Update_RefusedByAnotherRule_KeepsTheVersion` |
| B-1530 | An unknown id is not found before the version is compared (R-088) | unit | `AppointmentVersionTests.Update_UnknownId_IsNotFound_WhateverTheVersion` |
| B-1531 | A booking without a length is 30 minutes (R-089) | unit | `PatientBookingLimitTests.Book_PatientWithoutDuration_IsScheduledFor30Minutes` |
| B-1532 | A booking without a length is 30 minutes (HTTP) (R-089) | api | `PatientBookingContractTests.PostAppointment_PatientWithoutDuration_Returns201_For30Minutes` |
| B-1533 | A third visit is allowed (HTTP) (R-089) | api | `PatientBookingContractTests.PostAppointment_PatientWithTwoUpcoming_Returns201_AndStoresIt` |
| B-1534 | A visit a minute away still counts as upcoming (R-089) | unit | `PatientBookingLimitTests.Book_PatientWithThreeWhereOneStartsInAMinute_IsConflict` |
| B-1535 | A refused edit without an answer still reports its reason (R-088, R-062) | component | `src/pages/Appointment/appointments.test.tsx > EditAppointment_SaveUnreachable_ShowsTheNetworkReasonAndDoesNotReloadTheList` |

B-1527 … B-1534 were added after G11 on the pull request named eight new tests that no break named; each failed on its
break as expected. B-1535 and its test were added after mutation testing showed that nothing failed when the
status of a refused edit was read without `?.` (a save that got no answer would throw instead of saying why).

## 2026-12-25: stored HTML and script, tokens in the page's storage and 500 services, end to end (R-023, R-037), local; G7 in CI pending

Evidence for `StoredMarkupShownAsText.feature` (UI-SEC-01), `TokenNotInBrowserStorage.feature` (UI-SEC-02) and
`LongServiceList.feature` (UI-BND-09); nothing here changes a status or a rating. G11 does not run E2E breaks, so each
break below was applied alone to the local stack described in the 2026-12-24 E2E section (same two differences), the
frontend production build rebuilt, the scenario of its feature run, and the file restored before the next; the breaks
and the controls were run on the committed step code. Controls on the unchanged code: all 35 scenarios passed, among
them the 3 new ones. Each new scenario also has positive controls inside it: the test loads an image itself, calls a
site on no list (`e2e-control.invalid`) and opens a message box (UI-SEC-01), and writes a refresh token to each store
(UI-SEC-02), and the same checks must find exactly those. The first run found that every page calls Google Fonts
(`headings.css`); that origin is listed by name (RISK_REGISTER Q-200). UI-BND-09 wrote 1613 ms from typing the address
to the table on the page, and, with steps of 200 px, 218 of the 400 allowed wheel moves to reach service 500 (local machine); no time limit is
asserted (Q-199). On the CI runner the first version, with steps of 600 px, failed: services listed after the 500 and taller
rows there let one step carry row 500 past the 380 px the table body shows; the step is now 200 px, less than that view.

| Break (production code) | Scenario | How it failed |
|---|---|---|
| `Services.tsx`: the service name rendered as HTML (`dangerouslySetInnerHTML`) | UI-SEC-01 | `Expected ["/e2e-control-….png"]`, `Actual ["/x", "/e2e-control-….png"]`: the name's image loaded |
| same, with `onerror` stripped first | UI-SEC-01 | the same image check: the name's `<img>` is in the page even without its handler |
| same, with the image pointed at `data:,x` (no request, the handler still runs) | UI-SEC-01 | `Expected ["alert: e2e control"]`, `Actual ["alert: 1", "alert: e2e control"]`: only the message-box check sees it |
| `Services.tsx`: tags stripped from the name instead of escaped | UI-SEC-01 | `Not shown as typed: Services table: XSS … <img src=x onerror=alert(1)>`, `shown: … Services table: XSS …` |
| `ServiceDetails.tsx`: the description rendered as HTML | UI-SEC-01 | `Not shown as typed: Services View: Description: XSS … <script>alert(2)</script>`, `shown: … Description: XSS …` (an inserted `<script>` never runs, so only the text check sees it) |
| `Doctors.tsx`: the first-name column rendered as HTML | UI-SEC-01 | the image check: `Actual ["/x", "/e2e-control-….png"]` |
| `Patients.tsx`: the last-name column rendered as HTML | UI-SEC-01 | `Not shown as typed: Patients table: XSS … <script>alert(7)</script>`, `shown: … Patients table: XSS …` |
| `keycloak.ts`: the refresh token written to `sessionStorage` after sign-in | UI-SEC-02 | `Assert.Empty()`: `["sessionStorage hm-refresh: the refresh_token", "sessionStorage hm-refresh: a JWT"]` (store and key only, no token value) |
| `Services.tsx`: `pagination={{ pageSize: 10 }}` | UI-BND-09 | the no-pager check: `Expected: 0`, `Actual: 1` list on the page |
| `Services.tsx`: no `scroll={{ y: 380 }}`, and the table's box clipped to 380 px (`maxHeight: 380, overflow: "hidden"`) | UI-BND-09 | `Service 500 not on screen after 400 wheel moves of 200 px over the table: row top 32850 bottom 32915, window height 720, box scrollTop 0 of 0, at the row's middle: nothing` |

The clip alone, with `scroll.y` kept, failed once and passed once: the last row then sits at the edge of the box, so it
is not used as evidence. Not broken here: the doctor's address and View panel and the patient's View panel (read by the
same checks, no break of their own), and a token refresh (F-13.1), which happens only after about 14.5 minutes. The
refresh token the UI-SEC-02 control writes is an argument of a page script, so a failed scenario's Playwright trace
holds it; the same trace already holds Keycloak's token answers in its network log, so it adds no new exposure.

## 2026-12-30: the checks against tests that cannot fail (R-074), local

The test owner set R-074 Covered on this evidence. Each break was applied alone to a disposable clone of `master`
(6b5743e), and the script's own test file was run with `python3 -I -m unittest discover -s scripts/tests -p test_<script>.py`.
Control on the unchanged code: 84, 33 and 53 tests passed. G11 does not run breaks of the scripts themselves.
"Failed" counts failures and errors, subtests included; the message is the first one printed, beside one of the failed tests.

| Break | Failed | One failed test, and the first message |
|---|---|---|
| `check_assertion_rules.py`: rule 7 (foreach over an unproven collection) off | 1 | `test_foreach_over_a_collection_not_proven_non_empty`: `AssertionError: Lists differ: ['rule 7'] != []` |
| `check_assertion_rules.py`: rule 15 (assertion in a branch) off | 7 | `test_assertion_in_catch_is_flagged_but_assert_fail_is_allowed`: `AssertionError: Lists differ: ['rule 15'] != []` |
| `check_assertion_rules.py`: rule 16 (lower bound) off | 2 | `test_count_with_greater_or_equal_is_flagged`: `AssertionError: Lists differ: ['rule 16'] != []` |
| `check_assertion_rules.py`: rule 12 (IsCompleted alone) off | 2 | `test_is_completed_alone_is_flagged`: `AssertionError: 'rule 12' not found in []` |
| `check_assertion_rules.py`: rule 19 (Assert.True without a message) off | 8 | `test_a_finding_names_the_file_line_and_rule`: `AssertionError: Lists differ: ['rule 19'] != []` |
| `check_assertion_rules.py`: rules for HTTP answers (status only) off | 21 | `test_a_reason_asserted_before_the_status_does_not_count`: `AssertionError: Lists differ: ['rule 16'] != []` |
| `authz_mutants.py`: the mutant that removes [Authorize] is not made | 25 | `test_the_mutated_text_replaces_only_that_line`: `KeyError: 'removed'` |
| `authz_mutants.py`: a mutant that survived is reported as killed | 1 | `test_survived_only_when_every_test_passed`: `AssertionError: 'survived' != 'killed'` |
| `authz_mutants.py`: a kill by an unstable test counts | 2 | `test_each_mutant_is_decided_by_the_right_step`: `AssertionError: Tuples differ: ([Non[313 chars]ecurity.AuthorizationMatrixTests.'], 'error (whole suite)', 1) != ([Non[313 chars]ecurity.AuthorizationMatrixTests.'], 'killed (whole suite)', 0)` |
| `red_evidence.py`: a test that stays green on its break counts as failed | 4 | `test_a_break_selected_by_its_changed_file_that_stays_green_fails_the_run`: `AssertionError: Lists differ: [('T.A', 'passed on the break')] != [('T.A', 'failed as expected')]` |
| `red_evidence.py`: a failure with another message counts | 2 | `test_a_test_that_stays_green_skipped_or_fails_for_another_reason_does_not_hold`: `AssertionError: Lists differ: [('T.A', 'wrong reason')] != [('T.A', 'failed as expected')]` |
| `red_evidence.py`: tests that did not run count | 1 | `test_no_result_or_no_run_is_an_error_never_a_pass`: `AssertionError: Lists differ: [('T.A', 'error')] != [('T.A', 'failed as expected')]` |

## 2026-12-31: every end-to-end scenario after its rewriting (R-074), local

The scenarios of all 13 features were rewritten and split, so each was run against a broken application again; nothing here
changes a status. The breaks of one row group were applied together to a disposable copy of the API or the web application.
Control on the unchanged application: all 64 cases passed. "Other cases" of an outline are the ones that must stay green.

| Break | Scenario that failed | Message |
|---|---|---|
| `Policies.cs`: `AdminOnly` for every signed-in account (R-005) | "Changing doctors and services without the buttons" and "Archiving a patient without the button", rows doctor, nurse and patient | expected `POST /api/Doctor 403 ""`, was `201`; expected `DELETE /api/Patient/:id 403 ""`, was `204` |
| `Policies.cs`: `Staff` also for a patient (R-003) | "Only hospital staff may see the list of patients", row patient | expected `(Forbidden, "")`, was `(OK, "[{…")` |
| `PatientAccessPolicy.cs`: any linked patient passes the ownership check (R-001, R-002) | "A patient cannot book an appointment for another patient"; "Who may open the medical record of Marko Juric", row Nina Kovac | expected `(Forbidden, "")`, was `(Created, …)` and `(OK, …)` |
| `AppointmentController`: the list is narrowed only when `patientId` is sent (R-002) | "Nothing of another patient reaches a patient's browser on any page" | `GET /api/Appointment 200 carries patientId "5", not the signed-in patient's` |
| `MedicalRecordController`: the versions without `ClinicalStaff` (R-107) | "Who may read the versions of a medical record", row Nina Kovac | expected `(Forbidden, "")`, was `(OK, "[{…")` |
| `MedicalRecordService`: a patient's list has drafts (R-101) | "A patient sees what was written about their hospital stay only after a doctor has signed it" | expected `[]`, was one record |
| `DoctorServiceImp`: an update is not stored (R-059) | "Changing one field keeps every other field", row doctor; "Changing doctors and services without the buttons", row administrator | `expected to contain text 'Changed …'`; `PUT /api/Doctor/:id: not stored` |
| The link at the first sign-in is not stored (R-008) | "The first sign-in of a patient connects the account to the patient" | expected the patient's id, was `null` |
| `access.ts`: one wrong action per role (R-067) | "The buttons each role sees", rows administrator/Services, doctor/Doctors, nurse/Patients and patient/Services | for example expected `View, Edit`, was `View, Edit, Delete` |
| `PatientListUnavailable.tsx`: another text (R-067) | "A patient sees an explanation instead of the list" | was `The patient list is empty.` |
| `AuthGate.tsx`: an account without a role is let in (R-024) | "An account without a role in the hospital is not let in" | `No access` not visible |
| `keycloak.ts`: the token is not renewed (R-181) | "After 15 minutes a change is saved without a new sign-in" | expected `refresh_token grant` before the `PUT`, was the `PUT` alone |
| `keycloak.ts`: no sign-in after a refused renewal (R-181) | "After the hospital has ended the sign-in, nothing is saved or shown" | two calls, the second `PUT /api/service/…` |
| `keycloak.ts`: sign-out does not end the session (R-006) | "After signing out, the web application asks for the password again" | no sign-in page within 15 seconds |
| `keycloak.ts`: the refresh token is written to `sessionStorage` (R-023) | "No key of the sign-in is in the browser's storage or in a cookie" | `sessionStorage kept: the refresh_token` |
| `Admission.tsx`, `admissionRules.ts`: a patient is offered the discharge (R-167) | "A patient sees their own hospital stay but cannot change it" | expected 0 buttons, was 1 |
| `Admission.tsx`: closing the discharge window discharges (R-166) | "Closing the discharge window does not end the hospital stay" | the discharge button is gone, so it is not focused |
| `PatientForm.tsx`: no lock while saving (R-049) | "A double click on "Create Patient" registers the person once" | a second `POST /api/Patient`, `409` |
| `PatientForm.tsx`: an edit sends another phone number (R-059) | "Changing one field keeps every other field", row patient | expected `["lastName"]`, was `["lastName", "phone"]` |
| `ServiceForm.tsx`: an edit clears the department (R-059) | "Changing one field keeps every other field", row service | expected `["description"]`, was `["departmentId", "description"]` |
| `DoctorForm.tsx`: the stored birthday read as a time (R-060) | "A birthday is saved as the day that was picked", rows New York and São Paulo | expected `1980-01-02`, was `1980-01-01` |
| `Service.tsx`: a refused delete says "Delete failed" (R-062) | "A service that a patient still uses cannot be deleted" | the API's message is not visible |
| `Services.tsx`: the name is rendered as HTML (R-023) | "Code stored for a service, a doctor and a patient is shown exactly as typed" | the cell shows the name without its `<img …>` |
| `Services.tsx`: 100 rows a page (R-037) | "All 500 services are in one list, and the last one can be reached" | one page control, expected 0 |

Without a break of their own: "A patient books an appointment", "A patient reads their own signed medical record", "A patient
cannot find out whether a medical record exists", "Every version of a medical record is kept", "A patient who asks for the
appointments of another patient receives only their own", "Only hospital staff receive the data of another patient on the Patients page", "Each role signs in and sees their own name", "The sign-in page does
not offer to reset a password", "A patient with a future appointment cannot be archived", "The Admissions page shows a new
hospital stay to the nurse" and "A hospital stay ends when a doctor confirms the discharge".
