using System.Collections.Immutable;
using Domain.Constants;
using Domain.Dtos;
using Domain.Entities;
using FsCheck;
using FsCheck.Fluent;

namespace HospitalManagement.ApiTests.PropertyBased;

/// <summary>Who asks: each kind has its own set of links that put a patient in, or keep a patient out of, their team.</summary>
public enum CallerKind
{
    DoctorInDepartment,
    DoctorWithoutDepartment,
    NurseInDepartment,
    NurseAtAssignmentStart,
    NurseOneMicrosecondBeforeAssignmentEnd,
    NurseAtAssignmentEnd,
    NurseAfterAssignmentEndedEarly
}

/// <summary>
/// How a patient was put in, or kept out of, the caller's care team. The answer each link must give is written down from
/// the requirement (Q-140 1-5, Q-177, Q-178, Q-186, BUSINESS_FLOWS F-17, F-22.5, F-22.6) in <see cref="CareTeamWorlds.InTeam"/>, never computed from the
/// appointments and stays (assertion rule 2, R-113). A patient linked by a stay was seen only by an outsider.
/// </summary>
public enum Link
{
    // In the team.
    BookedWithCaller,              // the calling doctor's own visit (Q-140 2)
    BookedInCallersDepartment,     // a colleague's visit, booked in the caller's department (Q-140 2, 3)
    GivenToCallersDepartment,      // booked with an outsider, then given to a colleague of the caller's department (F-17.14)
    BookedInAssignedDepartment,    // a visit in the department of the nurse's active assignment (Q-140 5)
    AdmittedToCallersDepartment,   // an open stay in the caller's department (Q-177)
    DischargedFromCallersDepartment, // the same stay, discharged: the access stays (Q-177)
    AdmittedToAssignedDepartment,  // an open stay in the department of the nurse's active assignment (Q-177)
    CallerResponsibleThenMoved,    // the calling doctor is responsible for the stay, then left its department (Q-186)
    CallerWroteOnStayThenMoved,    // the calling doctor has a draft or signed record on a colleague's stay, then left (Q-186)

    TransferredToCallersDepartment,   // a stay that began in the third department and moved to the caller's (Q-178)
    TransferredFromCallersDepartment, // a stay that began in the caller's department and moved to the third one (Q-178)
    CorrectedTransferFromCallersDepartment, // moved from the caller's department by mistake, then corrected (Q-196)
    CallerFormerlyResponsibleThenMoved, // another doctor took over the stay from the calling doctor, who then left (Q-186, Q-187)

    // Outside the team.
    OutsiderOnly,                  // only visits with doctors of a third department
    CancelledWithCaller,           // the calling doctor's own visit, cancelled (Q-140 1)
    CancelledInCallersDepartment,  // a colleague's visit, cancelled
    NoShowInCallersDepartment,     // a colleague's visit, missed (Q-140 1)
    GivenAwayToOutsider,           // booked in the team, then given to a doctor of a third department (F-17.14)
    OutsiderMovedInAfterBooking,   // booked with a doctor who moved into the caller's department later (Q-140 3, R-110)
    InEndedAssignmentDepartment,   // a visit in the department of the nurse's assignment, which is over (Q-140 5)
    CancelledStayInCallersDepartment, // a stay in the caller's department, cancelled (Q-177)
    CancelledStayOfCaller,         // the calling doctor was responsible, the stay was cancelled (Q-186)
    CallersDeletedDraftOnStay,     // the calling doctor has only a deleted draft on a colleague's stay (Q-194)
    CorrectedTransferToCallersDepartment, // moved to the caller's department by mistake, a change of doctor there, then corrected (Q-196)
    CancelledAfterTransferFromCallersDepartment, // moved from the caller's department, then cancelled (Q-178)
    TransferredFromEndedAssignmentDepartment, // moved out of the department of the nurse's assignment, which is over (Q-140 5)
    AdmittedElsewhere,             // an open stay in the third department
    ResponsibleMovedInAfterAdmission, // a stay in the third department, its doctor moved into the caller's department later
    AdmittedToEndedAssignmentDepartment // a stay in the department of the nurse's assignment, which is over (Q-140 5)
}

public enum RecordState { Draft, SignedRecord, DeletedDraft }

/// <summary>A visit that must change no answer: with one of the two outsiders, in any status.</summary>
public sealed record NoiseVisit(int Outsider, AppointmentStatus Status)
{
    public override string ToString() => $"O{Outsider}:{Status}";
}

public sealed record PatientSpec(Link Link, AppointmentStatus Anchor, RecordState Record, ImmutableArray<NoiseVisit> Noise, bool Required)
{
    public override string ToString() =>
        $"{Link}/{Anchor}/{Record}{(Required ? "" : " (extra)")} noise[{string.Join(",", Noise)}]";
}

public sealed record WorldSpec(CallerKind Caller, int AssignmentHours, ImmutableArray<PatientSpec> Patients)
{
    // A record prints only collection type names; this prints the whole world, as the shrunk case (assertion rule 19).
    public override string ToString() =>
        $"{Caller}, assignment {AssignmentHours} h, patients: {string.Join("; ", Patients)}";
}

public static class CareTeamWorlds
{
    /// <summary>The links that put the patient in the caller's team; every other link keeps them out (Q-140, Q-177, Q-186, Q-194).</summary>
    public static readonly ImmutableHashSet<Link> InTeam = ImmutableHashSet.Create(
        Link.BookedWithCaller, Link.BookedInCallersDepartment, Link.GivenToCallersDepartment, Link.BookedInAssignedDepartment,
        Link.AdmittedToCallersDepartment, Link.DischargedFromCallersDepartment, Link.AdmittedToAssignedDepartment, Link.CallerResponsibleThenMoved,
        Link.CallerWroteOnStayThenMoved, Link.TransferredToCallersDepartment, Link.TransferredFromCallersDepartment,
        Link.CallerFormerlyResponsibleThenMoved, Link.CorrectedTransferFromCallersDepartment);

    /// <summary>Every link a caller of this kind can have, in and outside the team; each world holds all of them.</summary>
    public static Link[] LinksOf(CallerKind caller) => caller switch
    {
        CallerKind.DoctorInDepartment => new[]
        {
            Link.BookedWithCaller, Link.BookedInCallersDepartment, Link.GivenToCallersDepartment,
            Link.OutsiderOnly, Link.CancelledWithCaller, Link.NoShowInCallersDepartment, Link.GivenAwayToOutsider,
            Link.OutsiderMovedInAfterBooking,
            Link.AdmittedToCallersDepartment, Link.DischargedFromCallersDepartment, Link.CallerResponsibleThenMoved,
            Link.CancelledStayInCallersDepartment, Link.ResponsibleMovedInAfterAdmission,
            Link.CallerWroteOnStayThenMoved, Link.CallersDeletedDraftOnStay,
            Link.TransferredToCallersDepartment, Link.TransferredFromCallersDepartment, Link.CallerFormerlyResponsibleThenMoved,
            Link.CancelledAfterTransferFromCallersDepartment, Link.CorrectedTransferToCallersDepartment, Link.CorrectedTransferFromCallersDepartment
        },
        CallerKind.DoctorWithoutDepartment => new[]
        {
            Link.BookedWithCaller, Link.OutsiderOnly, Link.CancelledWithCaller, Link.GivenAwayToOutsider,
            Link.CallerResponsibleThenMoved, Link.CancelledStayOfCaller, Link.AdmittedElsewhere,
            Link.CallerWroteOnStayThenMoved, Link.CallersDeletedDraftOnStay, Link.CallerFormerlyResponsibleThenMoved
        },
        CallerKind.NurseInDepartment => new[]
        {
            Link.BookedInCallersDepartment, Link.GivenToCallersDepartment,
            Link.OutsiderOnly, Link.CancelledInCallersDepartment, Link.NoShowInCallersDepartment, Link.GivenAwayToOutsider,
            Link.OutsiderMovedInAfterBooking,
            Link.AdmittedToCallersDepartment, Link.DischargedFromCallersDepartment,
            Link.CancelledStayInCallersDepartment, Link.ResponsibleMovedInAfterAdmission,
            Link.TransferredToCallersDepartment, Link.TransferredFromCallersDepartment, Link.CancelledAfterTransferFromCallersDepartment,
            Link.CorrectedTransferToCallersDepartment, Link.CorrectedTransferFromCallersDepartment
        },
        CallerKind.NurseAtAssignmentStart or CallerKind.NurseOneMicrosecondBeforeAssignmentEnd => new[]
        {
            Link.BookedInCallersDepartment, Link.BookedInAssignedDepartment, Link.OutsiderOnly, Link.NoShowInCallersDepartment,
            Link.AdmittedToAssignedDepartment
        },
        CallerKind.NurseAtAssignmentEnd or CallerKind.NurseAfterAssignmentEndedEarly => new[]
        {
            Link.BookedInCallersDepartment, Link.OutsiderOnly, Link.InEndedAssignmentDepartment,
            Link.AdmittedToEndedAssignmentDepartment, Link.TransferredFromEndedAssignmentDepartment
        },
        _ => throw new ArgumentOutOfRangeException(nameof(caller))
    };

    public static Arbitrary<WorldSpec> For(CallerKind caller) => Arb.From(Worlds(caller), Shrink);

    private static readonly AppointmentStatus[] Counting =
        { AppointmentStatus.Scheduled, AppointmentStatus.Confirmed, AppointmentStatus.Completed };

    private static Gen<WorldSpec> Worlds(CallerKind caller) =>
        from required in Gen.CollectToArray(LinksOf(caller).Select(link => Patient(link, required: true)))
        from extraCount in Gen.Choose(0, 2)
        from extra in Gen.CollectToArray(Enumerable.Range(0, extraCount)
            .Select(_ => Gen.Elements(LinksOf(caller)).SelectMany(link => Patient(link, required: false))))
        from hours in Gen.Choose(2, 14 * 24) // at most 14 × 24 h (Q-140 5)
        select new WorldSpec(caller, hours, required.Concat(extra).ToImmutableArray());

    private static AppointmentStatus[] AnchorStatuses(Link link) => link switch
    {
        Link.CancelledWithCaller or Link.CancelledInCallersDepartment => new[] { AppointmentStatus.Cancelled },
        Link.NoShowInCallersDepartment => new[] { AppointmentStatus.NoShow },
        _ => Counting
    };

    // A required patient of the team has a record the list must show, so the list is never empty by chance (rule 4).
    // The two links made by the record itself name its state.
    private static RecordState[] RecordStates(Link link, bool required) => link switch
    {
        Link.CallersDeletedDraftOnStay => new[] { RecordState.DeletedDraft },
        Link.CallerWroteOnStayThenMoved => new[] { RecordState.Draft, RecordState.SignedRecord },
        _ when required && InTeam.Contains(link) => new[] { RecordState.Draft, RecordState.SignedRecord },
        _ => Enum.GetValues<RecordState>()
    };

    private static Gen<PatientSpec> Patient(Link link, bool required) =>
        from anchor in Gen.Elements(AnchorStatuses(link))
        from record in Gen.Elements(RecordStates(link, required))
        from count in Gen.Choose(0, 2)
        from noise in Gen.CollectToArray(Enumerable.Range(0, count).Select(_ =>
            from outsider in Gen.Choose(0, 1)
            from status in Gen.Elements(Enum.GetValues<AppointmentStatus>())
            select new NoiseVisit(outsider, status)))
        select new PatientSpec(link, anchor, record, noise.ToImmutableArray(), required);

    /// <summary>Removes one extra patient or one noise visit; never a required patient, so every link stays in the world.</summary>
    private static IEnumerable<WorldSpec> Shrink(WorldSpec world)
    {
        for (var i = 0; i < world.Patients.Length; i++)
        {
            var patient = world.Patients[i];
            if (!patient.Required) yield return world with { Patients = world.Patients.RemoveAt(i) };
            for (var n = 0; n < patient.Noise.Length; n++)
                yield return world with { Patients = world.Patients.SetItem(i, patient with { Noise = patient.Noise.RemoveAt(n) }) };
        }
    }
}

/// <summary>A patient as built, with the answer the requirement gives for the caller.</summary>
public sealed record BuiltPatient(Link Link, bool InTeam, bool Required, int PatientId, int RecordId, bool Deleted)
{
    /// <summary>A patient has at most one open stay (Q-177), so a step can admit only the others.</summary>
    public bool HasOpenStay => Link is Link.AdmittedToCallersDepartment or Link.AdmittedToAssignedDepartment or Link.CallerResponsibleThenMoved
        or Link.AdmittedElsewhere or Link.ResponsibleMovedInAfterAdmission or Link.AdmittedToEndedAssignmentDepartment
        or Link.CallerWroteOnStayThenMoved or Link.CallersDeletedDraftOnStay
        or Link.TransferredToCallersDepartment or Link.TransferredFromCallersDepartment or Link.CallerFormerlyResponsibleThenMoved
        or Link.TransferredFromEndedAssignmentDepartment
        or Link.CorrectedTransferToCallersDepartment or Link.CorrectedTransferFromCallersDepartment;
}

/// <summary>The world as built: the caller and its patients.</summary>
public sealed record BuiltWorld(WorldCaller Caller, ImmutableArray<BuiltPatient> Patients, BuiltStaff Staff);

/// <summary>The world's departments and staff: A is the caller's, B the assignment's, C the outsiders'.</summary>
public sealed record BuiltStaff(int ServiceId, int DepartmentA, int DepartmentB, int DepartmentC, int? CallerDoctorId,
    int ColleagueInA, int DoctorInB, int[] Outsiders, int Mover, int? CallerNurseId);

/// <summary>
/// Builds a <see cref="WorldSpec"/>: departments, staff and patients are inserted, as the catalogue would hold them;
/// every visit is booked, given away, confirmed, cancelled and closed through <see cref="Services.AppointmentService.AppointmentService"/>,
/// which stores the department (Q-140 3), every stay is entered, moved, discharged and cancelled through
/// <see cref="Services.AdmissionService.AdmissionService"/> by a linked doctor of its department, and the nurse's assignment goes through <see cref="Services.NurseService.NurseService"/>,
/// so the world holds only states the services produce (analysis A3). Records are inserted: only their patient,
/// status and deletion matter to the team, and for a record on a stay its doctor.
/// </summary>
public static class CareTeamWorldBuilder
{
    private const int DurationMinutes = 30;

    public static async Task<BuiltWorld> BuildAsync(ServiceWorld world, WorldSpec spec)
    {
        var staff = await StaffAsync(world, spec.Caller);
        var subject = "prop-" + Guid.NewGuid().ToString("N");
        var isDoctor = spec.Caller is CallerKind.DoctorInDepartment or CallerKind.DoctorWithoutDepartment;
        staff = await LinkCallerAsync(world, staff, spec.Caller, subject, isDoctor);

        var slot = 0;
        DateTime NextSlot() => ServiceWorld.Start.UtcDateTime.AddDays(1).AddHours(slot++);

        // Book every visit while all are in the future.
        var booked = new List<(PatientSpec Spec, int PatientId, int Anchor, int AnchorDoctor, List<(int Id, AppointmentStatus Status)> Noise)>();
        foreach (var patient in spec.Patients)
        {
            var patientId = await NewPatientAsync(world, staff.ServiceId);
            var (firstDoctor, finalDoctor) = Doctors(patient.Link, staff);
            var anchor = await BookAsync(world, patientId, firstDoctor, NextSlot(), staff.ServiceId, $"book {patient.Link}");
            var noise = new List<(int, AppointmentStatus)>();
            foreach (var visit in patient.Noise)
                noise.Add((await BookAsync(world, patientId, staff.Outsiders[visit.Outsider], NextSlot(), staff.ServiceId, $"book noise {visit}"), visit.Status));
            if (finalDoctor != firstDoctor) await UpdateAsync(world, anchor, d => d.DoctorId = finalDoctor, $"give {patient.Link} to doctor {finalDoctor}");
            booked.Add((patient, patientId, anchor, finalDoctor, noise));
        }

        // Every stay is entered while its responsible doctor still works in its department.
        var stays = new List<(int Id, int PatientId, WorldCaller By, AdmissionStatus End, Link Link)>();
        foreach (var (b, stay) in booked.SelectMany(b => Stay(b.Spec.Link, staff) is { } stay ? new[] { (b, stay) } : []))
        {
            var by = stay.Doctor == staff.CallerDoctorId ? new WorldCaller(subject, Roles.Doctor) : await AccountOfAsync(world, stay.Doctor);
            var home = (await world.Db.Doctors.FindAsync(stay.Doctor))!.DepartmentId;
            await MoveDoctorAsync(world, stay.Doctor, stay.Department);
            stays.Add((await AdmitAsync(world, by, b.PatientId, stay.Department, stay.Doctor, $"admit {b.Spec.Link}"), b.PatientId, by, stay.End, b.Spec.Link));
            if (stay.End == AdmissionStatus.Cancelled)
                ServiceWorld.Ok(await world.AdmissionsBy(by).CancelAsync(stays[^1].Id), $"cancel the stay of {b.Spec.Link}");
            await MoveDoctorAsync(world, stay.Doctor, home);
        }

        // A doctor of the third department moves into the caller's department after every booking (R-110).
        await MoveDoctorAsync(world, staff.Mover, staff.DepartmentA);

        // Before the visits: confirm and cancel. Then past every visit: complete and miss.
        var visits = booked.SelectMany(b => b.Noise.Append((b.Anchor, b.Spec.Anchor))).ToArray();
        foreach (var (id, status) in visits.Where(v => v.Item2 is AppointmentStatus.Confirmed or AppointmentStatus.Cancelled))
            await UpdateAsync(world, id, d => d.Status = status, $"set appointment {id} to {status}");
        world.Clock.SetUtcNow(new DateTimeOffset(NextSlot())); // the first free slot, however many visits the world has
        foreach (var (id, status) in visits.Where(v => v.Item2 is AppointmentStatus.Completed or AppointmentStatus.NoShow))
            await UpdateAsync(world, id, d => d.Status = status, $"set appointment {id} to {status}");

        foreach (var (id, _, _, _, link) in stays) await ChangeStayAsync(world, staff, id, link);
        foreach (var (id, _, by, _, _) in stays.Where(s => s.End == AdmissionStatus.Discharged))
            ServiceWorld.Ok(await world.AdmissionsBy(by).DischargeAsync(id, new AdmissionDischargeDto()), $"discharge stay {id}");

        var patients = new List<BuiltPatient>();
        foreach (var b in booked)
        {
            var onStay = b.Spec.Link is Link.CallerWroteOnStayThenMoved or Link.CallersDeletedDraftOnStay;
            var record = Record(b.PatientId, onStay ? CallerDoctor(staff) : b.AnchorDoctor, b.Spec.Record, world.Clock.GetUtcNow().UtcDateTime);
            if (onStay) (record.AdmissionId, record.StayDepartmentId) = (stays.Single(s => s.PatientId == b.PatientId).Id, staff.DepartmentB);
            var recordId = await world.AddAsync(record, r => r.Id);
            patients.Add(new BuiltPatient(b.Spec.Link, CareTeamWorlds.InTeam.Contains(b.Spec.Link), b.Spec.Required, b.PatientId,
                recordId, b.Spec.Record == RecordState.DeletedDraft));
        }

        await AssignAsync(world, staff, spec);
        var caller = new WorldCaller(subject, isDoctor ? Roles.Doctor : Roles.Nurse);
        return new BuiltWorld(caller, patients.ToImmutableArray(), staff);
    }

    /// <summary>A synthetic patient (TEST_STRATEGY §6): only the id matters to the team.</summary>
    public static Task<int> NewPatientAsync(ServiceWorld world, int serviceId) =>
        world.AddAsync(new Patient
        {
            FirstName = "Prop", LastName = "Patient", DateOfBirth = new DateOnly(1980, 1, 1), Phone = "+447700900100",
            Email = $"prop-{Guid.NewGuid():N}@example.test", ServiceId = serviceId
        }, p => p.Id);

    /// <summary>The doctor a link's visit is booked with, and the one it ends with.</summary>
    private static (int First, int Final) Doctors(Link link, BuiltStaff s) => link switch
    {
        Link.BookedWithCaller or Link.CancelledWithCaller => (CallerDoctor(s), CallerDoctor(s)),
        Link.BookedInCallersDepartment or Link.CancelledInCallersDepartment or Link.NoShowInCallersDepartment => (s.ColleagueInA, s.ColleagueInA),
        Link.GivenToCallersDepartment => (s.Outsiders[0], s.ColleagueInA),
        Link.BookedInAssignedDepartment or Link.InEndedAssignmentDepartment => (s.DoctorInB, s.DoctorInB),
        Link.OutsiderOnly => (s.Outsiders[1], s.Outsiders[1]),
        Link.GivenAwayToOutsider => (s.CallerDoctorId ?? s.ColleagueInA, s.Outsiders[0]),
        Link.OutsiderMovedInAfterBooking => (s.Mover, s.Mover),
        // Linked by a stay only: the visit is an outsider's.
        Link.AdmittedToCallersDepartment or Link.DischargedFromCallersDepartment or Link.AdmittedToAssignedDepartment
            or Link.CallerResponsibleThenMoved or Link.CancelledStayInCallersDepartment or Link.CancelledStayOfCaller or Link.AdmittedElsewhere
            or Link.CallerWroteOnStayThenMoved or Link.CallersDeletedDraftOnStay
            or Link.TransferredToCallersDepartment or Link.TransferredFromCallersDepartment or Link.CallerFormerlyResponsibleThenMoved
            or Link.CancelledAfterTransferFromCallersDepartment or Link.TransferredFromEndedAssignmentDepartment
            or Link.CorrectedTransferToCallersDepartment or Link.CorrectedTransferFromCallersDepartment
            or Link.ResponsibleMovedInAfterAdmission or Link.AdmittedToEndedAssignmentDepartment => (s.Outsiders[1], s.Outsiders[1]),
        _ => throw new ArgumentOutOfRangeException(nameof(link))
    };

    /// <summary>The department, the responsible doctor and the end of a link's stay; null for a link made by visits.</summary>
    private static (int Department, int Doctor, AdmissionStatus End)? Stay(Link link, BuiltStaff s) => link switch
    {
        Link.AdmittedToCallersDepartment => (s.DepartmentA, s.ColleagueInA, AdmissionStatus.Admitted),
        Link.DischargedFromCallersDepartment => (s.DepartmentA, s.ColleagueInA, AdmissionStatus.Discharged),
        Link.CancelledStayInCallersDepartment => (s.DepartmentA, s.ColleagueInA, AdmissionStatus.Cancelled),
        // The caller wrote while they worked in B, under the doctor responsible there.
        Link.AdmittedToAssignedDepartment or Link.AdmittedToEndedAssignmentDepartment
            or Link.CallerWroteOnStayThenMoved or Link.CallersDeletedDraftOnStay => (s.DepartmentB, s.DoctorInB, AdmissionStatus.Admitted),
        // Entered while the caller worked in B, where they do not work when they ask.
        Link.CallerResponsibleThenMoved => (s.DepartmentB, CallerDoctor(s), AdmissionStatus.Admitted),
        Link.CancelledStayOfCaller => (s.DepartmentB, CallerDoctor(s), AdmissionStatus.Cancelled),
        Link.AdmittedElsewhere or Link.TransferredToCallersDepartment or Link.CorrectedTransferToCallersDepartment
            => (s.DepartmentC, s.Outsiders[0], AdmissionStatus.Admitted),
        Link.TransferredFromCallersDepartment or Link.CancelledAfterTransferFromCallersDepartment or Link.CorrectedTransferFromCallersDepartment
            => (s.DepartmentA, s.ColleagueInA, AdmissionStatus.Admitted), // ChangeStayAsync ends the second one
        Link.TransferredFromEndedAssignmentDepartment => (s.DepartmentB, s.DoctorInB, AdmissionStatus.Admitted),
        Link.CallerFormerlyResponsibleThenMoved => (s.DepartmentB, CallerDoctor(s), AdmissionStatus.Admitted),
        Link.ResponsibleMovedInAfterAdmission => (s.DepartmentC, s.Mover, AdmissionStatus.Admitted),
        _ => null
    };

    /// <summary>What happens to a link's stay after the admission, by a doctor who works in its department.</summary>
    private static async Task ChangeStayAsync(ServiceWorld world, BuiltStaff s, int stay, Link link)
    {
        async Task TransferAsync(int by, int department, int doctor) =>
            ServiceWorld.Ok(await world.AdmissionsBy(await AccountOfAsync(world, by)).TransferAsync(stay, new AdmissionTransferDto
            {
                DepartmentId = department, ResponsibleDoctorId = doctor
            }), $"transfer the stay of {link}");
        async Task ChangeDoctorAsync(int by, int doctor) =>
            ServiceWorld.Ok(await world.AdmissionsBy(await AccountOfAsync(world, by)).ChangeResponsibleDoctorAsync(stay,
                new AdmissionResponsibleDoctorDto { ResponsibleDoctorId = doctor }), $"change the doctor of {link}");
        async Task CorrectAsync(int wrongDepartment) =>
            ServiceWorld.Ok(await world.AdmissionsBy(new WorldCaller("prop-admin", Roles.Admin)).CorrectTransferAsync(stay,
                new AdmissionTransferCorrectionDto { DepartmentId = wrongDepartment, Reason = "Moved to the wrong department" }), $"correct the transfer of {link}");
        switch (link)
        {
            case Link.CorrectedTransferToCallersDepartment:
                await TransferAsync(s.Outsiders[0], s.DepartmentA, s.ColleagueInA);
                await ChangeDoctorAsync(s.ColleagueInA, s.Mover); // who works in A by now
                await CorrectAsync(s.DepartmentA);
                break;
            case Link.CorrectedTransferFromCallersDepartment:
                await TransferAsync(s.ColleagueInA, s.DepartmentC, s.Outsiders[0]);
                await CorrectAsync(s.DepartmentC);
                break;
            case Link.TransferredToCallersDepartment:
                await TransferAsync(s.Outsiders[0], s.DepartmentA, s.ColleagueInA);
                break;
            case Link.TransferredFromCallersDepartment:
                await TransferAsync(s.ColleagueInA, s.DepartmentC, s.Outsiders[0]);
                break;
            case Link.TransferredFromEndedAssignmentDepartment:
                await TransferAsync(s.DoctorInB, s.DepartmentC, s.Outsiders[0]);
                break;
            case Link.CancelledAfterTransferFromCallersDepartment:
                await TransferAsync(s.ColleagueInA, s.DepartmentC, s.Outsiders[0]);
                ServiceWorld.Ok(await world.AdmissionsBy(await AccountOfAsync(world, s.Outsiders[0])).CancelAsync(stay), $"cancel the stay of {link}");
                break;
            case Link.CallerFormerlyResponsibleThenMoved:
                await ChangeDoctorAsync(s.DoctorInB, s.DoctorInB);
                break;
        }
    }

    /// <summary>A caller for the doctor, whose profile is linked to a new account if it has none: only linked staff admit (Q-177).</summary>
    public static async Task<WorldCaller> AccountOfAsync(ServiceWorld world, int doctorId)
    {
        var doctor = (await world.Db.Doctors.FindAsync(doctorId))!;
        if (doctor.UserId is { } linked) return new WorldCaller((await world.Db.Users.FindAsync(linked))!.KeycloakId, Roles.Doctor);
        var subject = "prop-" + Guid.NewGuid().ToString("N");
        doctor.UserId = await world.AddAsync(new User
        {
            KeycloakId = subject, UserName = subject, Role = Roles.Doctor, CreatedAt = world.Clock.GetUtcNow().UtcDateTime
        }, u => u.Id);
        await world.Db.SaveChangesAsync();
        return new WorldCaller(subject, Roles.Doctor);
    }

    /// <summary>An open stay from the world's clock on, entered by <paramref name="by"/>.</summary>
    public static async Task<int> AdmitAsync(ServiceWorld world, WorldCaller by, int patientId, int departmentId, int doctorId, string step) =>
        ServiceWorld.Ok(await world.AdmissionsBy(by).AdmitAsync(new AdmissionCreateDto
        {
            PatientId = patientId, DepartmentId = departmentId, ResponsibleDoctorId = doctorId, Type = AdmissionType.Planned
        }), step).Id;

    /// <summary>The calling doctor; only a doctor caller's links name it (<see cref="CareTeamWorlds.LinksOf"/>).</summary>
    private static int CallerDoctor(BuiltStaff s) =>
        s.CallerDoctorId ?? throw new InvalidOperationException("A link with the calling doctor needs a doctor caller");

    private static async Task<BuiltStaff> StaffAsync(ServiceWorld world, CallerKind caller)
    {
        var tag = Guid.NewGuid().ToString("N")[..10];
        var service = await world.AddAsync(new Service { Name = "Prop service " + tag }, s => s.Id);
        var a = await world.AddAsync(new Department { Name = "Prop A " + tag }, d => d.Id);
        var b = await world.AddAsync(new Department { Name = "Prop B " + tag }, d => d.Id);
        var c = await world.AddAsync(new Department { Name = "Prop C " + tag }, d => d.Id);
        // Every doctor offers the world's service, so each visit can be booked with it and given away (R-139).
        Task<int> DoctorAsync(int? department) =>
            world.AddAsync(new Doctor
            {
                FirstName = "Prop", LastName = "Doctor", DepartmentId = department,
                DoctorServices = new List<DoctorService> { new() { ServiceId = service } }
            }, d => d.Id);
        return new BuiltStaff(service, a, b, c, CallerDoctorId: null,
            ColleagueInA: await DoctorAsync(a), DoctorInB: await DoctorAsync(b),
            Outsiders: new[] { await DoctorAsync(c), await DoctorAsync(c) }, Mover: await DoctorAsync(c), CallerNurseId: null);
    }

    private static async Task<BuiltStaff> LinkCallerAsync(ServiceWorld world, BuiltStaff staff, CallerKind caller, string subject, bool isDoctor)
    {
        var userId = await world.AddAsync(new User
        {
            KeycloakId = subject, UserName = subject, Role = isDoctor ? Roles.Doctor : Roles.Nurse,
            CreatedAt = world.Clock.GetUtcNow().UtcDateTime
        }, u => u.Id);
        return isDoctor
            ? staff with
            {
                CallerDoctorId = await world.AddAsync(new Doctor
                {
                    FirstName = "Prop", LastName = "Caller", UserId = userId,
                    DepartmentId = caller == CallerKind.DoctorInDepartment ? staff.DepartmentA : null,
                    DoctorServices = new List<DoctorService> { new() { ServiceId = staff.ServiceId } }
                }, d => d.Id)
            }
            : staff with
            {
                CallerNurseId = await world.AddAsync(new Nurse
                {
                    FirstName = "Prop", LastName = "Caller", UserId = userId, DepartmentId = staff.DepartmentA
                }, n => n.Id)
            };
    }

    private static async Task<int> BookAsync(ServiceWorld world, int patientId, int doctorId, DateTime at, int serviceId, string step) =>
        ServiceWorld.Ok(await world.Appointments.CreateAsync(new AppointmentCreateDto
        {
            PatientId = patientId, DoctorId = doctorId, ServiceId = serviceId,
            ScheduledAt = DateTime.SpecifyKind(at, DateTimeKind.Utc), DurationMinutes = DurationMinutes
        }), step).Id;

    /// <summary>Changes one field of a visit through the service, the rest as stored.</summary>
    public static async Task UpdateAsync(ServiceWorld world, int appointmentId, Action<AppointmentUpdateDto> change, string step)
    {
        var current = (await world.Appointments.GetByIdAsync(appointmentId))!;
        var dto = new AppointmentUpdateDto
        {
            Version = current.Version, DoctorId = current.DoctorId, ServiceId = current.ServiceId,
            ScheduledAt = DateTime.SpecifyKind(current.ScheduledAt, DateTimeKind.Utc),
            DurationMinutes = current.DurationMinutes, Status = current.Status, Reason = current.Reason, Notes = current.Notes
        };
        change(dto);
        ServiceWorld.Ok(await world.Appointments.UpdateAsync(appointmentId, dto), step);
    }

    /// <summary>A doctor's department changes, as DoctorServiceImp.UpdateAsync stores it.</summary>
    public static async Task MoveDoctorAsync(ServiceWorld world, int doctorId, int? departmentId)
    {
        var doctor = await world.Db.Doctors.FindAsync(doctorId);
        doctor!.DepartmentId = departmentId;
        await world.Db.SaveChangesAsync();
    }

    private static MedicalRecord Record(int patientId, int doctorId, RecordState state, DateTime now) => new()
    {
        PatientId = patientId, DoctorId = doctorId, Diagnosis = "Synthetic diagnosis", CreatedAt = now,
        Status = state == RecordState.SignedRecord ? MedicalRecordStatus.Signed : MedicalRecordStatus.Draft,
        SignedByDoctorId = state == RecordState.SignedRecord ? doctorId : null,
        SignedAt = state == RecordState.SignedRecord ? now : null,
        DeletedAt = state == RecordState.DeletedDraft ? now : null
    };

    /// <summary>The nurse's assignment to department B, from now for the generated hours, and the clock the caller kind names.</summary>
    private static async Task AssignAsync(ServiceWorld world, BuiltStaff staff, WorldSpec spec)
    {
        if (staff.CallerNurseId is not { } nurseId || spec.Caller == CallerKind.NurseInDepartment) return;
        var start = world.Clock.GetUtcNow();
        var end = start.AddHours(spec.AssignmentHours);
        ServiceWorld.Ok(await world.Nurses.AssignAsync(nurseId, new NurseAssignmentCreateDto
        {
            DepartmentId = staff.DepartmentB, EndsAt = end.UtcDateTime
        }), "assign the nurse");
        switch (spec.Caller)
        {
            case CallerKind.NurseOneMicrosecondBeforeAssignmentEnd:
                world.Clock.SetUtcNow(end.AddTicks(-TimeSpan.TicksPerMicrosecond));
                break;
            case CallerKind.NurseAtAssignmentEnd:
                world.Clock.SetUtcNow(end);
                break;
            case CallerKind.NurseAfterAssignmentEndedEarly:
                world.Clock.SetUtcNow(start.AddHours(1));
                ServiceWorld.Ok(await world.Nurses.EndAssignmentAsync(nurseId), "end the assignment early");
                break;
        }
    }
}
