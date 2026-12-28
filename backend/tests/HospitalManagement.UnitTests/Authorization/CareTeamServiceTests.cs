using Data;
using Domain.Constants;
using Domain.Entities;
using HospitalManagement.UnitTests.Support;
using Microsoft.Extensions.Time.Testing;
using Services.CareTeamService;

namespace HospitalManagement.UnitTests.Authorization;

/// <summary>
/// Who is in a patient's care team (Q-139, Q-140, Q-177, Q-186; BUSINESS_FLOWS F-17, F-22): the caller's team by role and
/// profile, and which appointments and stays put a patient in it. The API tests (CareTeamAccessTests) prove the record endpoints ask for it first.
/// </summary>
[Trait("Category", "Security")]
public sealed class CareTeamServiceTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2027, 3, 1, 8, 0, 0, TimeSpan.Zero);

    private readonly ApplicationDbContext _db = TestDb.Create();
    private readonly FakeCaller _caller = new();
    private readonly FakeTimeProvider _clock = new(Now);
    private readonly Department _cardiology, _surgery;
    private readonly int _patientId, _otherPatientId;
    private readonly Doctor _doctor;

    public CareTeamServiceTests()
    {
        _cardiology = AddDepartment("Cardiology");
        _surgery = AddDepartment("Surgery");
        var service = _db.AddService();
        _patientId = _db.AddPatient(service.Id).Id;
        _otherPatientId = _db.AddPatient(service.Id, "Other Patient").Id;
        _doctor = _db.AddDoctor("Seen");
    }

    public void Dispose() => _db.Dispose();

    private CareTeamService Service => new(_db, _caller, _clock);

    /// <summary>A colleague's profile linked to another account, stored before the caller's: only the caller's own counts.</summary>
    private void AddColleagueProfiles()
    {
        var neurology = AddDepartment("Neurology");
        var colleague = _db.AddDoctor("Colleague");
        colleague.DepartmentId = neurology.Id;
        colleague.UserId = _db.AddUser("sub-colleague-doctor", "colleague.doctor").Id;
        _db.SaveChanges();
        AddNurse(neurology, _db.AddUser("sub-colleague-nurse", "colleague.nurse"));
    }

    private Department AddDepartment(string name)
    {
        var department = new Department { Name = name };
        _db.Departments.Add(department);
        _db.SaveChanges();
        return department;
    }

    /// <summary>The caller's own account, as the token's subject names it.</summary>
    private User CallerAccount() => _db.AddUser(_caller.Subject!, "caller.user");

    private Doctor LinkedDoctor(Department? department)
    {
        var doctor = _db.AddDoctor("Caller");
        doctor.DepartmentId = department?.Id;
        doctor.UserId = CallerAccount().Id;
        _db.SaveChanges();
        return doctor;
    }

    private Nurse AddNurse(Department? department, User? account)
    {
        var nurse = new Nurse { FirstName = "Test", LastName = "Nurse", DepartmentId = department?.Id, UserId = account?.Id };
        _db.Nurses.Add(nurse);
        _db.SaveChanges();
        return nurse;
    }

    private void Assign(Nurse nurse, Department department, DateTime startsAt, DateTime endsAt)
    {
        _db.NurseAssignments.Add(new NurseAssignment
        {
            NurseId = nurse.Id, DepartmentId = department.Id, StartsAt = startsAt, EndsAt = endsAt
        });
        _db.SaveChanges();
    }

    private void AddAppointment(int patientId, AppointmentStatus status, int? departmentId, int? doctorId = null)
    {
        _db.Appointments.Add(new Appointment
        {
            PatientId = patientId, DoctorId = doctorId ?? _doctor.Id, DepartmentId = departmentId,
            ScheduledAt = Now.UtcDateTime.AddDays(-3), Status = status
        });
        _db.SaveChanges();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [Trait("Risk", "R-107")]
    [Trait("Risk", "R-110")]
    [Trait("Scenario", "F-17.4")]
    public async Task Doctor_IsTheirOwnProfile_AndTheirDepartmentNow(bool hasDepartment)
    {
        _caller.As(Roles.Doctor);
        AddColleagueProfiles();
        var doctor = LinkedDoctor(hasDepartment ? _cardiology : null);

        var team = await Service.GetCurrentAsync();

        Assert.NotNull(team);
        Assert.Equal<int?>(doctor.Id, team.DoctorId);
        Assert.Equal(hasDepartment ? new[] { _cardiology.Id } : Array.Empty<int>(), team.DepartmentIds);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [Trait("Risk", "R-107")]
    [Trait("Risk", "R-109")]
    [Trait("Scenario", "F-17.5")]
    [Trait("Scenario", "F-17.8")]
    public async Task Nurse_IsHerDepartment_AndHerActiveAssignment(bool hasDepartment, bool assigned)
    {
        _caller.As(Roles.Nurse);
        AddColleagueProfiles();
        var nurse = AddNurse(hasDepartment ? _cardiology : null, CallerAccount());
        if (assigned) Assign(nurse, _surgery, Now.UtcDateTime.AddHours(-1), Now.UtcDateTime.AddHours(1));
        var expected = new[] { (hasDepartment, _cardiology.Id), (assigned, _surgery.Id) }.Where(d => d.Item1).Select(d => d.Item2);

        var team = await Service.GetCurrentAsync();

        Assert.NotNull(team);
        Assert.Null(team.DoctorId);
        Assert.Equal(expected, team.DepartmentIds);
    }

    [Theory]
    [InlineData("doctor without a profile")]
    [InlineData("nurse without a profile")]
    [InlineData("nurse without a department or assignment")]
    [InlineData("doctor account linked only to a nurse profile")]
    [InlineData("nurse account linked only to a doctor profile")]
    [InlineData("administrator")]
    [InlineData("patient")]
    [Trait("Risk", "R-107")]
    [Trait("Risk", "R-112")]
    [Trait("Scenario", "F-17.6")]
    public async Task NoProfileOrWrongRole_HasNoCareTeam(string caller)
    {
        _caller.As(caller switch
        {
            "administrator" => Roles.Admin,
            "patient" => Roles.Patient,
            _ when caller.StartsWith("doctor", StringComparison.Ordinal) => Roles.Doctor,
            _ => Roles.Nurse
        });
        var account = CallerAccount();
        if (caller == "nurse without a department or assignment") AddNurse(null, account);
        if (caller == "doctor account linked only to a nurse profile" || caller is "administrator" or "patient")
            AddNurse(_cardiology, account);
        if (caller == "nurse account linked only to a doctor profile")
        {
            _doctor.UserId = account.Id;
            _doctor.DepartmentId = _cardiology.Id;
            _db.SaveChanges();
        }

        Assert.Null(await Service.GetCurrentAsync());
    }

    [Theory]
    [InlineData("a tick before it starts", false)]
    [InlineData("when it starts", true)]
    [InlineData("a tick before it ends", true)]
    [InlineData("when it ends", false)]
    [Trait("Risk", "R-109")]
    [Trait("Scenario", "F-17.8")]
    public async Task Assignment_CountsFromItsStart_UntilJustBeforeItsEnd(string moment, bool counts)
    {
        _caller.As(Roles.Nurse);
        var nurse = AddNurse(_cardiology, CallerAccount());
        var startsAt = Now.UtcDateTime.AddHours(1);
        var endsAt = startsAt.AddHours(2);
        Assign(nurse, _surgery, startsAt, endsAt);
        _clock.SetUtcNow(moment switch
        {
            "a tick before it starts" => startsAt.AddTicks(-1),
            "when it starts" => startsAt,
            "a tick before it ends" => endsAt.AddTicks(-1),
            _ => endsAt
        });

        var team = await Service.GetCurrentAsync();

        Assert.NotNull(team);
        Assert.Equal(counts ? new[] { _cardiology.Id, _surgery.Id } : new[] { _cardiology.Id }, team.DepartmentIds);
    }

    [Theory]
    [InlineData(AppointmentStatus.Scheduled, true)]
    [InlineData(AppointmentStatus.Confirmed, true)]
    [InlineData(AppointmentStatus.Completed, true)]
    [InlineData(AppointmentStatus.Cancelled, false)]
    [InlineData(AppointmentStatus.NoShow, false)]
    [Trait("Risk", "R-108")]
    [Trait("Scenario", "F-17.13")]
    public async Task OnlyBookedConfirmedOrCompletedAppointments_PutThePatientInTheTeam(AppointmentStatus status, bool counts)
    {
        AddAppointment(_patientId, status, _cardiology.Id);

        // The same answer for the appointment's doctor and for its department (Q-140 1, 2).
        var byDoctor = await Service.IncludesPatientAsync(new CareTeam(_doctor.Id, Array.Empty<int>()), _patientId);
        var byDepartment = await Service.IncludesPatientAsync(new CareTeam(null, new[] { _cardiology.Id }), _patientId);

        Assert.Equal((counts, counts), (byDoctor, byDepartment));
    }

    [Theory]
    [InlineData("the appointment's doctor", true)]
    [InlineData("the appointment's department", true)]
    [InlineData("another doctor in another department", false)]
    [InlineData("the department, on an appointment without one", false)]
    [InlineData("the doctor, for another patient", false)]
    [InlineData("the department the doctor moved to after the booking", false)]
    [Trait("Risk", "R-107")]
    [Trait("Risk", "R-110")]
    [Trait("Scenario", "F-17.4")]
    [Trait("Scenario", "F-17.14")]
    public async Task AnAppointment_PutsItsPatientInTheTeamOfItsDoctorAndItsStoredDepartment(string team, bool includes)
    {
        var otherDoctor = _db.AddDoctor("Other");
        AddAppointment(_patientId, AppointmentStatus.Completed, team.Contains("without one", StringComparison.Ordinal) ? null : _cardiology.Id);
        // The doctor now works elsewhere; the appointment keeps the department it was booked in (Q-140 3).
        _doctor.DepartmentId = _surgery.Id;
        _db.SaveChanges();

        var asked = team switch
        {
            "the appointment's doctor" or "the doctor, for another patient" => new CareTeam(_doctor.Id, Array.Empty<int>()),
            "another doctor in another department" => new CareTeam(otherDoctor.Id, new[] { _surgery.Id }),
            "the department the doctor moved to after the booking" => new CareTeam(null, new[] { _surgery.Id }),
            _ => new CareTeam(null, new[] { _cardiology.Id })
        };
        var patientId = team.Contains("another patient", StringComparison.Ordinal) ? _otherPatientId : _patientId;

        Assert.Equal(includes, await Service.IncludesPatientAsync(asked, patientId));
    }

    private void AddStay(int patientId, AdmissionStatus status, int departmentId, int responsibleDoctorId)
    {
        _db.Admissions.Add(new Admission
        {
            PatientId = patientId, DepartmentId = departmentId, ResponsibleDoctorId = responsibleDoctorId, Status = status,
            AdmittedAt = Now.UtcDateTime.AddDays(-2), DischargedAt = status == AdmissionStatus.Discharged ? Now.UtcDateTime.AddDays(-1) : null,
            AdmittedByDoctorId = responsibleDoctorId, CreatedAt = Now.UtcDateTime.AddDays(-2)
        });
        _db.SaveChanges();
    }

    [Theory]
    [InlineData(AdmissionStatus.Admitted, true)]
    [InlineData(AdmissionStatus.Discharged, true)]
    [InlineData(AdmissionStatus.Cancelled, false)]
    [Trait("Risk", "R-158")]
    [Trait("Scenario", "F-22.5")]
    public async Task Stay_OpenOrDischargedCounts_CancelledDoesNot(AdmissionStatus status, bool counts)
    {
        AddStay(_patientId, status, _cardiology.Id, _doctor.Id);

        // The same answer for the responsible doctor and for the stay's department (Q-177, Q-186).
        var byDoctor = await Service.IncludesPatientAsync(new CareTeam(_doctor.Id, Array.Empty<int>()), _patientId);
        var byDepartment = await Service.IncludesPatientAsync(new CareTeam(null, new[] { _cardiology.Id }), _patientId);

        Assert.Equal((counts, counts), (byDoctor, byDepartment));
    }

    [Theory]
    [InlineData("the responsible doctor, after moving away", true)]
    [InlineData("the stay's department", true)]
    [InlineData("the responsible doctor's new department", false)]
    [InlineData("another doctor in another department", false)]
    [InlineData("the stay's department, for another patient", false)]
    [Trait("Risk", "R-158")]
    [Trait("Risk", "R-107")]
    [Trait("Scenario", "F-22.5")]
    public async Task Stay_PutsItsPatientInTheTeamOfItsDepartmentAndItsResponsibleDoctor(string team, bool includes)
    {
        AddStay(_patientId, AdmissionStatus.Admitted, _cardiology.Id, _doctor.Id);
        _doctor.DepartmentId = _surgery.Id;
        _db.SaveChanges();

        var asked = team switch
        {
            "the responsible doctor, after moving away" => new CareTeam(_doctor.Id, new[] { _surgery.Id }),
            "the responsible doctor's new department" => new CareTeam(null, new[] { _surgery.Id }),
            "another doctor in another department" => new CareTeam(_db.AddDoctor("Other").Id, new[] { _surgery.Id }),
            _ => new CareTeam(null, new[] { _cardiology.Id })
        };
        var patientId = team.Contains("another patient", StringComparison.Ordinal) ? _otherPatientId : _patientId;

        Assert.Equal(includes, await Service.IncludesPatientAsync(asked, patientId));
    }

    [Theory]
    [InlineData("the former department", AdmissionStatus.Admitted, true)]
    [InlineData("the former department", AdmissionStatus.Discharged, true)]
    [InlineData("the former department", AdmissionStatus.Cancelled, false)]
    [InlineData("the former responsible doctor, after moving away", AdmissionStatus.Admitted, true)]
    [InlineData("the former responsible doctor, after moving away", AdmissionStatus.Cancelled, false)]
    [InlineData("the former responsible doctor's new department", AdmissionStatus.Admitted, false)]
    [InlineData("the former department, for another patient", AdmissionStatus.Admitted, false)]
    [Trait("Risk", "R-158")]
    [Trait("Scenario", "F-22.6")]
    public async Task Stay_KeepsItsFormerDepartmentAndDoctorInTheTeam_UntilItIsCancelled(string team, AdmissionStatus status, bool includes)
    {
        // From Cardiology under _doctor to a third department under another doctor; _doctor then works in Surgery.
        var newDepartment = _surgery.Id + 1000;
        AddStay(_patientId, status, newDepartment, _db.AddDoctor("New").Id);
        _db.AdmissionChanges.Add(new AdmissionChange
        {
            AdmissionId = _db.Admissions.Single().Id, FromDepartmentId = _cardiology.Id, ToDepartmentId = newDepartment,
            FromDoctorId = _doctor.Id, ChangedAt = Now.UtcDateTime.AddDays(-1)
        });
        _db.SaveChanges();

        var asked = team switch
        {
            "the former responsible doctor, after moving away" => new CareTeam(_doctor.Id, new[] { _surgery.Id }),
            "the former responsible doctor's new department" => new CareTeam(null, new[] { _surgery.Id }),
            _ => new CareTeam(null, new[] { _cardiology.Id })
        };
        var patientId = team.Contains("another patient", StringComparison.Ordinal) ? _otherPatientId : _patientId;

        Assert.Equal(includes, await Service.IncludesPatientAsync(asked, patientId));
    }

    [Theory]
    [InlineData("the former department", false, true)]
    [InlineData("the former department", true, false)]
    [InlineData("the former responsible doctor", false, true)]
    [InlineData("the former responsible doctor", true, false)]
    [Trait("Risk", "R-158")]
    [Trait("Scenario", "F-22.16")]
    public async Task Stay_AChangeUndoneByACorrection_PutsNobodyInTheTeam(string team, bool corrected, bool includes)
    {
        // Now in a third department under another doctor; before that in Cardiology under _doctor.
        var department = _surgery.Id + 1000;
        AddStay(_patientId, AdmissionStatus.Admitted, department, _db.AddDoctor("New").Id);
        _db.AdmissionChanges.Add(new AdmissionChange
        {
            AdmissionId = _db.Admissions.Single().Id, FromDepartmentId = _cardiology.Id, ToDepartmentId = department,
            FromDoctorId = _doctor.Id, ChangedAt = Now.UtcDateTime.AddDays(-1), CorrectedAt = corrected ? Now.UtcDateTime : null
        });
        _db.SaveChanges();

        var asked = team == "the former department"
            ? new CareTeam(null, new[] { _cardiology.Id })
            : new CareTeam(_doctor.Id, new[] { _surgery.Id });

        Assert.Equal(includes, await Service.IncludesPatientAsync(asked, _patientId));
    }

    [Theory]
    [InlineData("their draft", true)]
    [InlineData("their signed record", true)]
    [InlineData("their deleted draft", false)]
    [InlineData("another doctor's draft", false)]
    [InlineData("their draft on a cancelled stay", false)]
    [Trait("Risk", "R-158")]
    [Trait("Risk", "R-159")]
    [Trait("Scenario", "F-22.5")]
    public async Task Stay_KeepsTheDoctorOfARecordOnItInTheTeam_AfterTheyMoved(string record, bool includes)
    {
        var writer = _db.AddDoctor("Writer");
        AddStay(_patientId, record.Contains("cancelled", StringComparison.Ordinal) ? AdmissionStatus.Cancelled : AdmissionStatus.Admitted,
            _cardiology.Id, _doctor.Id);
        _db.MedicalRecords.Add(new MedicalRecord
        {
            PatientId = _patientId, DoctorId = record.StartsWith("another", StringComparison.Ordinal) ? _doctor.Id : writer.Id,
            AdmissionId = _db.Admissions.Single().Id, StayDepartmentId = _cardiology.Id, CreatedAt = Now.UtcDateTime,
            Status = record.Contains("signed", StringComparison.Ordinal) ? MedicalRecordStatus.Signed : MedicalRecordStatus.Draft,
            DeletedAt = record.Contains("deleted", StringComparison.Ordinal) ? Now.UtcDateTime : null
        });
        _db.SaveChanges();

        // The writer works in another department now (Q-186); a nurse there has no link at all.
        Assert.Equal((includes, false),
            (await Service.IncludesPatientAsync(new CareTeam(writer.Id, new[] { _surgery.Id }), _patientId),
                await Service.IncludesPatientAsync(new CareTeam(null, new[] { _surgery.Id }), _patientId)));
    }

    [Theory]
    [InlineData("same doctor and departments", true)]
    [InlineData("another doctor", false)]
    [InlineData("other departments", false)]
    [InlineData("no team", false)]
    [Trait("Risk", "R-107")]
    public void CareTeams_AreEqual_OnlyWithTheSameDoctorAndDepartments(string other, bool equal)
    {
        var team = new CareTeam(5, new[] { 3, 4 });
        var compared = other switch
        {
            "same doctor and departments" => new CareTeam(5, new List<int> { 3, 4 }),
            "another doctor" => new CareTeam(6, new[] { 3, 4 }),
            "other departments" => new CareTeam(5, new[] { 3 }),
            _ => null
        };

        Assert.Equal(equal, team.Equals(compared));
    }
}
