# Red evidence

A test that has never been seen failing has proved nothing (TEST_STRATEGY §10, QUALITY_GATES §2). This file records,
for each risk set to `Covered` before that rule existed (2026-11-20), the deliberate break of its control and the
tests that failed on it. New `Covered` risks link their red evidence in the pull request that sets them; this file
is the back-fill (governance audit GA-10). It also takes evidence for risks that are not `Covered` (Q-048), in dated
sections of their own below the back-fill; such evidence changes no status.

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
- R-057: the break removed only the service's own in-use check. The unit tests failed (their in-memory database has no foreign key); the API test passed, because the foreign key (`Restrict`) still refuses the delete and the handler answers 409. The risk is held by two controls, and each has a test that sees it.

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
