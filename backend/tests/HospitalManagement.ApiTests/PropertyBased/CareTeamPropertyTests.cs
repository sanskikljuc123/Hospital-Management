using System.Collections.Immutable;
using Domain.Dtos;
using Domain.Entities;
using FsCheck;
using FsCheck.Fluent;
using HospitalManagement.ApiTests.Infrastructure;
using Services.CareTeamService;

namespace HospitalManagement.ApiTests.PropertyBased;

/// <summary>
/// Property tests of the care team (R-107 … R-110, R-158, Q-140, Q-177; TEST_STRATEGY §4, Property tests): FsCheck generates worlds of
/// patients, visits, stays, colleagues, outsiders and assignments, each patient labelled when it is built with the answer the
/// requirement gives (<see cref="Link"/>), and checks the rule in every world on PostgreSQL. A failure prints the shrunk
/// world and the seed. Each world is rolled back (<see cref="ServiceWorld"/>).
/// </summary>
[Collection(ApiCollection.Name)]
[Trait("Category", "Security")]
[Trait("Category", "Property")]
public class CareTeamPropertyTests
{
    private const int Cases = 6;

    private readonly ApiFactory _factory;

    public CareTeamPropertyTests(ApiFixture fixture) => _factory = fixture.Factory;

    [Theory]
    [InlineData(CallerKind.DoctorInDepartment)]
    [InlineData(CallerKind.DoctorWithoutDepartment)]
    [InlineData(CallerKind.NurseInDepartment)]
    [InlineData(CallerKind.NurseAtAssignmentStart)]
    [InlineData(CallerKind.NurseOneMicrosecondBeforeAssignmentEnd)]
    [InlineData(CallerKind.NurseAtAssignmentEnd)]
    [InlineData(CallerKind.NurseAfterAssignmentEndedEarly)]
    [Trait("Risk", "R-107")]
    [Trait("Risk", "R-108")]
    [Trait("Risk", "R-109")]
    [Trait("Risk", "R-110")]
    [Trait("Risk", "R-113")]
    [Trait("Scenario", "F-17.6")]
    [Trait("Scenario", "F-17.10")]
    [Trait("Scenario", "F-17.14")]
    [Trait("Risk", "R-158")]
    [Trait("Scenario", "F-22.5")]
    public void CareTeam_GeneratedWorlds_NoPatientOutsideTheTeamIsIncludedOrListed(CallerKind caller)
    {
        PropertyRun.Check("P1 nothing outside the care team", Cases, CareTeamWorlds.For(caller), async spec =>
        {
            await using var world = await ServiceWorld.OpenAsync(_factory);
            var built = await CareTeamWorldBuilder.BuildAsync(world, spec);
            var team = await world.CareTeamOf(built.Caller).GetCurrentAsync();
            Assert.NotNull(team);
            var outside = built.Patients.Where(p => !p.InTeam).ToArray();

            var included = await IncludedAsync(world, team, outside);
            var listed = (await world.Records.GetForCareTeamAsync(team)).Select(r => r.PatientId).ToHashSet();

            // Every link of this caller was built, so no risky case was left out by the generator or the shrinker (R-113).
            Assert.Equal(CareTeamWorlds.LinksOf(caller).Order(), built.Patients.Where(p => p.Required).Select(p => p.Link).Order());
            Assert.Equal(Array.Empty<string>(), included.Where(a => a.Included).Select(a => a.Name).ToArray());
            Assert.Equal(Array.Empty<string>(), outside.Where(p => listed.Contains(p.PatientId)).Select(Name).ToArray());
            // Positive control (rule 4): the same list holds the team's own patient.
            Assert.Contains(built.Patients.First(p => p.InTeam && p.Required).PatientId, listed);
        });
    }

    [Theory]
    [InlineData(CallerKind.DoctorInDepartment)]
    [InlineData(CallerKind.DoctorWithoutDepartment)]
    [InlineData(CallerKind.NurseInDepartment)]
    [InlineData(CallerKind.NurseAtAssignmentStart)]
    [InlineData(CallerKind.NurseOneMicrosecondBeforeAssignmentEnd)]
    [InlineData(CallerKind.NurseAtAssignmentEnd)]
    [InlineData(CallerKind.NurseAfterAssignmentEndedEarly)]
    [Trait("Risk", "R-107")]
    [Trait("Risk", "R-109")]
    [Trait("Risk", "R-110")]
    [Trait("Risk", "R-113")]
    [Trait("Scenario", "F-17.4")]
    [Trait("Scenario", "F-17.5")]
    [Trait("Scenario", "F-17.8")]
    [Trait("Risk", "R-158")]
    [Trait("Scenario", "F-22.5")]
    public void CareTeam_GeneratedWorlds_EveryRecordOfTheTeamIsListed_AndEveryTeamPatientIncluded(CallerKind caller)
    {
        PropertyRun.Check("P2 everything of the care team", Cases, CareTeamWorlds.For(caller), async spec =>
        {
            await using var world = await ServiceWorld.OpenAsync(_factory);
            var built = await CareTeamWorldBuilder.BuildAsync(world, spec);
            var team = await world.CareTeamOf(built.Caller).GetCurrentAsync();
            Assert.NotNull(team);
            var inTeam = built.Patients.Where(p => p.InTeam).ToArray();

            var included = await IncludedAsync(world, team, inTeam);
            var listed = (await world.Records.GetForCareTeamAsync(team)).Select(r => r.Id).Order().ToArray();

            // Every link of this caller was built, so no risky case was left out by the generator or the shrinker (R-113).
            Assert.Equal(CareTeamWorlds.LinksOf(caller).Order(), built.Patients.Where(p => p.Required).Select(p => p.Link).Order());
            Assert.Equal(Array.Empty<string>(), included.Where(a => !a.Included).Select(a => a.Name).ToArray());
            // Exactly the team's records, drafts included and deleted drafts left out (Q-140, Q-135): nothing missing,
            // nothing of the outsiders' patients.
            Assert.Equal(inTeam.Where(p => !p.Deleted).Select(p => p.RecordId).Order().ToArray(), listed);
        });
    }

    /// <summary>A change that must leave every answer as it was (Q-140 1, F-17.13, F-22.5).</summary>
    public enum StepKind
    {
        CancelledVisitInTheTeam, MissedVisitInTheTeam, OtherPatientBookedInTheTeam, OutsiderVisit,
        CancelledStayInTheTeam, OtherPatientAdmittedToTheTeam, OutsiderStay
    }

    public sealed record WorldChange(StepKind Kind, int Target, AppointmentStatus OutsiderStatus)
    {
        public override string ToString() => Kind == StepKind.OutsiderVisit ? $"{Kind}({Target}, {OutsiderStatus})" : $"{Kind}({Target})";
    }

    public sealed record StepsCase(WorldSpec World, ImmutableArray<WorldChange> Changes)
    {
        public override string ToString() => $"{World}; steps: {string.Join(", ", Changes)}";
    }

    private static Arbitrary<StepsCase> StepsFor(CallerKind caller)
    {
        var step = from kind in Gen.Elements(Enum.GetValues<StepKind>())
                   from target in Gen.Choose(0, 99)
                   from status in Gen.Elements(Enum.GetValues<AppointmentStatus>())
                   select new WorldChange(kind, target, status);
        var cases = from world in CareTeamWorlds.For(caller).Generator
                    from extra in Gen.ListOf(step, 2)
                        // Every kind of step once, then two random ones (R-113: no kind is left out).
                    select new StepsCase(world, Enum.GetValues<StepKind>().Select(k => new WorldChange(k, 0, AppointmentStatus.Scheduled))
                        .Concat(extra).ToImmutableArray());
        return Arb.From(cases);
    }

    [Theory]
    [InlineData(CallerKind.DoctorInDepartment)]
    [InlineData(CallerKind.NurseInDepartment)]
    [Trait("Risk", "R-108")]
    [Trait("Risk", "R-113")]
    [Trait("Scenario", "F-17.13")]
    [Trait("Risk", "R-158")]
    [Trait("Scenario", "F-22.5")]
    public void CareTeam_CancelledMissedOrOtherPatientsBookings_ChangeNoAnswer(CallerKind caller)
    {
        PropertyRun.Check("P4 bookings and stays that do not count", 8, StepsFor(caller), async c =>
        {
            await using var world = await ServiceWorld.OpenAsync(_factory);
            var built = await CareTeamWorldBuilder.BuildAsync(world, c.World);
            var outside = built.Patients.Where(p => !p.InTeam).ToArray();
            var teamDoctor = built.Staff.CallerDoctorId ?? built.Staff.ColleagueInA;

            var changedBy = new List<string>();
            foreach (var step in c.Changes)
            {
                var before = await AnswersAsync(world, built);
                var candidates = step.Kind is StepKind.CancelledStayInTheTeam or StepKind.OutsiderStay
                    ? outside.Where(p => !p.HasOpenStay).ToArray() : outside;
                var target = candidates[step.Target % candidates.Length].PatientId;
                await ApplyAsync(world, built, step, target, teamDoctor);
                var after = await AnswersAsync(world, built);
                if (!before.AsEnumerable().SequenceEqual(after)) changedBy.Add(step.ToString());
            }
            // Control (rule 4): a counting visit in the team for the outsider-only patient changes exactly that answer.
            var beforeControl = await AnswersAsync(world, built);
            var control = built.Patients.First(p => p.Link == Link.OutsiderOnly && p.Required);
            await BookAsync(world, control.PatientId, teamDoctor, built.Staff.ServiceId, "control booking");
            var afterControl = await AnswersAsync(world, built);
            // The same for a stay: the patient whose stay in the team was cancelled is admitted again.
            var admitted = built.Patients.First(p => p.Link == Link.CancelledStayInCallersDepartment && p.Required);
            await AdmitToTeamAsync(world, built, admitted.PatientId, "control admission");
            var afterAdmission = await AnswersAsync(world, built);

            // Every link of this caller was built, so no risky case was left out by the generator or the shrinker (R-113).
            Assert.Equal(CareTeamWorlds.LinksOf(caller).Order(), built.Patients.Where(p => p.Required).Select(p => p.Link).Order());
            Assert.Equal(Array.Empty<string>(), changedBy.ToArray());
            Assert.Equal(new[] { Name(control) },
                beforeControl.Zip(afterControl).Where(p => p.First != p.Second).Select(p => p.First.Name).ToArray());
            Assert.Equal(new[] { Name(admitted) },
                afterControl.Zip(afterAdmission).Where(p => p.First != p.Second).Select(p => p.First.Name).ToArray());
        });
    }

    public sealed record ReopenCase(WorldSpec World, int Target, bool ConfirmedFirst)
    {
        public override string ToString() =>
            $"{World}; outside patient #{Target}: visit {(ConfirmedFirst ? "Confirmed -> " : "")}Cancelled, then reopened";
    }

    /// <summary>
    /// Q-141 (7), accepted behaviour (analysis A4): an administrator who corrects a cancelled visit back to Scheduled
    /// gives the access back. Cancelling changes no answer (Q-140 1); the correction gives exactly that patient back.
    /// </summary>
    [Theory]
    [InlineData(CallerKind.DoctorInDepartment)]
    [InlineData(CallerKind.DoctorWithoutDepartment)]
    [InlineData(CallerKind.NurseInDepartment)]
    [InlineData(CallerKind.NurseAtAssignmentStart)]
    [Trait("Risk", "R-108")]
    [Trait("Risk", "R-113")]
    [Trait("Scenario", "F-11.2")]
    [Trait("Scenario", "F-17.13")]
    public void CareTeam_AdminReopensACancelledFutureVisit_GivesExactlyThatPatientsAccessBack(CallerKind caller)
    {
        var cases = from world in CareTeamWorlds.For(caller).Generator
                    from target in Gen.Choose(0, 99)
                    from confirmedFirst in Gen.Elements(true, false)
                    select new ReopenCase(world, target, confirmedFirst);
        PropertyRun.Check("P6 a reopened visit counts again", 6, Arb.From(cases), async c =>
        {
            await using var world = await ServiceWorld.OpenAsync(_factory);
            var built = await CareTeamWorldBuilder.BuildAsync(world, c.World);
            var outside = built.Patients.Where(p => !p.InTeam).ToArray();
            var patient = outside[c.Target % outside.Length];
            // A doctor of the caller's team: the caller, or the colleague of the caller's department (Q-140 2).
            var teamDoctor = built.Staff.CallerDoctorId ?? built.Staff.ColleagueInA;

            var before = await AnswersAsync(world, built);
            // Booked one day ahead of the world's clock: a cancelled visit can be reopened only before it starts.
            var visit = await BookAsync(world, patient.PatientId, teamDoctor, built.Staff.ServiceId, "book the visit");
            if (c.ConfirmedFirst)
                await CareTeamWorldBuilder.UpdateAsync(world, visit, d => d.Status = AppointmentStatus.Confirmed, "confirm the visit");
            await CareTeamWorldBuilder.UpdateAsync(world, visit, d => d.Status = AppointmentStatus.Cancelled, "cancel the visit");
            var cancelled = await AnswersAsync(world, built);
            ServiceWorld.Ok(await world.Appointments.CorrectStatusAsync(visit, new AppointmentStatusCorrectionDto
            {
                Status = AppointmentStatus.Scheduled, Reason = "Cancelled by mistake (property P6)"
            }), "the administrator reopens the visit");
            var reopened = await AnswersAsync(world, built);

            // Every link of this caller was built, so no risky case was left out by the generator or the shrinker (R-113).
            Assert.Equal(CareTeamWorlds.LinksOf(caller).Order(), built.Patients.Where(p => p.Required).Select(p => p.Link).Order());
            // A cancelled visit changes nothing (Q-140 1), so what changes below comes from the correction alone.
            Assert.Equal(Array.Empty<string>(),
                before.Zip(cancelled).Where(p => p.First != p.Second).Select(p => $"{p.First} -> {p.Second}").ToArray());
            // Exactly that patient comes back: included, and listed unless its record is a deleted draft (Q-135). This is
            // also the positive control (rule 4) for the absence above.
            Assert.Equal(new[] { new Answer(Name(patient), true, !patient.Deleted) },
                cancelled.Zip(reopened).Where(p => p.First != p.Second).Select(p => p.Second).ToArray());
        });
    }

    // The world of nightly seed 747159864, made small: more hourly visits than two days have, and the last one is missed.
    [Fact]
    [Trait("Risk", "R-108")]
    [Trait("Risk", "R-113")]
    [Trait("Scenario", "F-17.6")]
    public async Task CareTeam_WorldWithMoreThanTwoDaysOfVisits_OnlyTheBookedPatientIsIncludedAndListed()
    {
        await using var world = await ServiceWorld.OpenAsync(_factory);
        var many = Enumerable.Repeat(new NoiseVisit(0, AppointmentStatus.Scheduled), 48).ToImmutableArray();
        var built = await CareTeamWorldBuilder.BuildAsync(world, new WorldSpec(CallerKind.NurseInDepartment, 2, ImmutableArray.Create(
            new PatientSpec(Link.BookedInCallersDepartment, AppointmentStatus.Completed, RecordState.SignedRecord, many, true),
            new PatientSpec(Link.NoShowInCallersDepartment, AppointmentStatus.NoShow, RecordState.SignedRecord, ImmutableArray<NoiseVisit>.Empty, true))));

        var answers = await AnswersAsync(world, built);

        Assert.Equal(new[]
        {
            new Answer(Name(built.Patients[0]), true, true),
            new Answer(Name(built.Patients[1]), false, false)
        }, answers);
    }

    public sealed record MoveCase(WorldSpec World, bool ToDepartmentB, bool Reschedule)
    {
        public override string ToString() =>
            $"{World}; colleague moves to {(ToDepartmentB ? "department B" : "no department")}, then {(Reschedule ? "reschedules" : "confirms")} the future visit";
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    [Trait("Risk", "R-110")]
    [Trait("Risk", "R-113")]
    [Trait("Scenario", "F-17.14")]
    [Trait("Risk", "R-158")]
    [Trait("Scenario", "F-22.5")]
    public void DoctorMovesDepartment_GeneratedWorlds_OtherStaffsAnswersStayTheSame(bool reschedule, bool toDepartmentB)
    {
        PropertyRun.Check("P5 a doctor moves department", 4,
            Arb.From(from world in CareTeamWorlds.For(CallerKind.DoctorInDepartment).Generator
                     select new MoveCase(world, toDepartmentB, reschedule)),
            async c =>
            {
                await using var world = await ServiceWorld.OpenAsync(_factory);
                var built = await CareTeamWorldBuilder.BuildAsync(world, c.World);
                var colleague = built.Staff.ColleagueInA;
                // A future visit booked with the colleague in department A, for a patient of its own.
                var future = await CareTeamWorldBuilder.NewPatientAsync(world, built.Staff.ServiceId);
                var futureVisit = await BookAsync(world, future, colleague, built.Staff.ServiceId, "book the future visit");
                var futureRecord = await world.AddAsync(new MedicalRecord
                {
                    PatientId = future, DoctorId = colleague, Diagnosis = "Synthetic diagnosis", CreatedAt = world.Clock.GetUtcNow().UtcDateTime
                }, r => r.Id);
                var observed = built with
                {
                    Patients = built.Patients.Add(new BuiltPatient(Link.BookedInCallersDepartment, true, false, future, futureRecord, false))
                };
                var before = await AnswersAsync(world, observed);

                await CareTeamWorldBuilder.MoveDoctorAsync(world, colleague, c.ToDepartmentB ? built.Staff.DepartmentB : null);
                await CareTeamWorldBuilder.UpdateAsync(world, futureVisit, d =>
                {
                    if (c.Reschedule) d.ScheduledAt = d.ScheduledAt.AddHours(1);
                    else d.Status = AppointmentStatus.Confirmed;
                }, "the same doctor changes the future visit");
                var after = await AnswersAsync(world, observed);
                // Control (rule 4): giving the future visit to an outsider changes exactly its patient's answer.
                await CareTeamWorldBuilder.UpdateAsync(world, futureVisit, d => d.DoctorId = built.Staff.Outsiders[0], "give the future visit away");
                var afterControl = await AnswersAsync(world, observed);

                // Every link of the world was built (R-113).
                Assert.Equal(CareTeamWorlds.LinksOf(CallerKind.DoctorInDepartment).Order(),
                    built.Patients.Where(p => p.Required).Select(p => p.Link).Order());
                Assert.Equal(Array.Empty<string>(),
                    before.Zip(after).Where(p => p.First != p.Second).Select(p => $"{p.First} -> {p.Second}").ToArray());
                Assert.Equal(new[] { $"BookedInCallersDepartment#{future}" },
                    after.Zip(afterControl).Where(p => p.First != p.Second).Select(p => p.First.Name).ToArray());
            });
    }

    private static string Name(BuiltPatient p) => $"{p.Link}#{p.PatientId}";

    private static async Task<(string Name, bool Included)[]> IncludedAsync(ServiceWorld world, CareTeam team, IEnumerable<BuiltPatient> patients)
    {
        var careTeams = world.CareTeamOf(new WorldCaller("prop-nobody", Domain.Constants.Roles.Doctor));
        var answers = new List<(string, bool)>();
        foreach (var p in patients) answers.Add((Name(p), await careTeams.IncludesPatientAsync(team, p.PatientId)));
        return answers.ToArray();
    }

    public sealed record Answer(string Name, bool Included, bool Listed);

    /// <summary>The caller's answer for every patient of the world: included by id, and listed.</summary>
    private static async Task<Answer[]> AnswersAsync(ServiceWorld world, BuiltWorld built)
    {
        var team = await world.CareTeamOf(built.Caller).GetCurrentAsync();
        Assert.NotNull(team);
        var listed = (await world.Records.GetForCareTeamAsync(team)).Select(r => r.PatientId).ToHashSet();
        return (await IncludedAsync(world, team, built.Patients))
            .Zip(built.Patients, (a, p) => new Answer(a.Name, a.Included, listed.Contains(p.PatientId))).ToArray();
    }

    private static async Task ApplyAsync(ServiceWorld world, BuiltWorld built, WorldChange step, int target, int teamDoctor)
    {
        var staff = built.Staff;
        switch (step.Kind)
        {
            case StepKind.CancelledVisitInTheTeam:
                var cancelled = await BookAsync(world, target, teamDoctor, staff.ServiceId, $"{step}: book");
                await CareTeamWorldBuilder.UpdateAsync(world, cancelled, d => d.Status = AppointmentStatus.Cancelled, $"{step}: cancel");
                break;
            case StepKind.MissedVisitInTheTeam:
                var missed = await BookAsync(world, target, teamDoctor, staff.ServiceId, $"{step}: book");
                world.Clock.Advance(TimeSpan.FromDays(2));
                await CareTeamWorldBuilder.UpdateAsync(world, missed, d => d.Status = AppointmentStatus.NoShow, $"{step}: no-show");
                break;
            case StepKind.OtherPatientBookedInTheTeam:
                await BookAsync(world, await CareTeamWorldBuilder.NewPatientAsync(world, staff.ServiceId), teamDoctor, staff.ServiceId, $"{step}: book");
                break;
            case StepKind.OutsiderVisit:
                var visit = await BookAsync(world, target, staff.Outsiders[step.Target % 2], staff.ServiceId, $"{step}: book");
                if (step.OutsiderStatus is AppointmentStatus.Completed or AppointmentStatus.NoShow) world.Clock.Advance(TimeSpan.FromDays(2));
                if (step.OutsiderStatus != AppointmentStatus.Scheduled)
                    await CareTeamWorldBuilder.UpdateAsync(world, visit, d => d.Status = step.OutsiderStatus, $"{step}: set status");
                break;
            case StepKind.CancelledStayInTheTeam:
                var (cancelledStay, by) = await AdmitToTeamAsync(world, built, target, $"{step}: admit");
                ServiceWorld.Ok(await world.AdmissionsBy(by).CancelAsync(cancelledStay), $"{step}: cancel");
                break;
            case StepKind.OtherPatientAdmittedToTheTeam:
                await AdmitToTeamAsync(world, built, await CareTeamWorldBuilder.NewPatientAsync(world, staff.ServiceId), $"{step}: admit");
                break;
            case StepKind.OutsiderStay:
                var outsider = staff.Outsiders[step.Target % 2];
                var outsiderCaller = await CareTeamWorldBuilder.AccountOfAsync(world, outsider);
                var stay = await CareTeamWorldBuilder.AdmitAsync(world, outsiderCaller, target, staff.DepartmentC, outsider, $"{step}: admit");
                // Discharged, so a later step can admit the patient again.
                world.Clock.Advance(TimeSpan.FromHours(1));
                ServiceWorld.Ok(await world.AdmissionsBy(outsiderCaller).DischargeAsync(stay, new AdmissionDischargeDto()), $"{step}: discharge");
                break;
        }
    }

    /// <summary>Admits the patient to the caller's department A under the colleague who works there.</summary>
    private static async Task<(int Stay, WorldCaller By)> AdmitToTeamAsync(ServiceWorld world, BuiltWorld built, int patientId, string step)
    {
        var by = await CareTeamWorldBuilder.AccountOfAsync(world, built.Staff.ColleagueInA);
        return (await CareTeamWorldBuilder.AdmitAsync(world, by, patientId, built.Staff.DepartmentA, built.Staff.ColleagueInA, step), by);
    }

    /// <summary>A new visit one day ahead of the world's clock, at an hour no other step of this world uses.</summary>
    private static async Task<int> BookAsync(ServiceWorld world, int patientId, int doctorId, int serviceId, string step) =>
        ServiceWorld.Ok(await world.Appointments.CreateAsync(new AppointmentCreateDto
        {
            PatientId = patientId, DoctorId = doctorId, ServiceId = serviceId, DurationMinutes = 30,
            ScheduledAt = world.Clock.GetUtcNow().UtcDateTime.AddDays(1).AddHours(world.NextSlot())
        }), step).Id;
}
