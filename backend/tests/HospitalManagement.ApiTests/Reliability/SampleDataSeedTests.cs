using System.Data.Common;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Data;
using Domain.Entities;
using HospitalManagement.ApiTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace HospitalManagement.ApiTests.Reliability;

/// <summary>
/// The named sample data (product owner, 2026-12-08, RISK_REGISTER Q-128): 8 accounts of the realm file, two per role,
/// already linked; 2 departments, 3 services, 2 doctors, 2 nurses, 2 patients, one appointment per patient in every status
/// and two records, one amended. Each doctor and each nurse is in the care team of one patient (Q-140 5). Each test has its own database in the shared container, as PatientModelMigrationTests, so no
/// seeded row reaches the shared API database (TEST_STRATEGY §6, R-072). Expected values are literals copied from
/// keycloak/realms/HospitalRealm-realm.json and the agreed data set (assertion rule 2), never the seed's own values.
/// </summary>
[Collection(ApiCollection.Name)]
[Trait("Category", "Reliability")]
public class SampleDataSeedTests : IAsyncLifetime
{
    private static readonly DateTimeOffset SeedTime = new(2027, 3, 10, 10, 30, 0, TimeSpan.Zero);

    private static readonly (string Id, string UserName, string? Email, string? First, string? Last, string? Role)[] Accounts =
    [
        ("6f1c0a10-0000-4000-8000-000000000001", "amelia.hart", "amelia.hart@hospital.test", "Amelia", "Hart", "Admin"),
        ("6f1c0a10-0000-4000-8000-000000000002", "thomas.reed", "thomas.reed@hospital.test", "Thomas", "Reed", "Admin"),
        ("6f1c0a10-0000-4000-8000-000000000003", "oliver.bennett", "oliver.bennett@hospital.test", "Oliver", "Bennett", "Doctor"),
        ("6f1c0a10-0000-4000-8000-000000000004", "grace.holloway", "grace.holloway@hospital.test", "Grace", "Holloway", "Doctor"),
        ("6f1c0a10-0000-4000-8000-000000000005", "emily.carter", "emily.carter@hospital.test", "Emily", "Carter", "Nurse"),
        ("6f1c0a10-0000-4000-8000-000000000006", "james.whitfield", "james.whitfield@hospital.test", "James", "Whitfield", "Nurse"),
        ("6f1c0a10-0000-4000-8000-000000000007", "lucy.fletcher", "lucy.fletcher@hospital.test", "Lucy", "Fletcher", "Patient"),
        ("6f1c0a10-0000-4000-8000-000000000008", "henry.walsh", "henry.walsh@hospital.test", "Henry", "Walsh", "Patient"),
    ];

    private const string LucyId = "6f1c0a10-0000-4000-8000-000000000007";
    private static readonly string[] NurseIds = ["6f1c0a10-0000-4000-8000-000000000005", "6f1c0a10-0000-4000-8000-000000000006"];
    private static readonly Dictionary<string, string> PatientAccountByEmail = new()
    {
        ["lucy.fletcher@hospital.test"] = LucyId,
        ["henry.walsh@hospital.test"] = "6f1c0a10-0000-4000-8000-000000000008",
    };

    /// <summary>Every table the seed writes, for the counts and snapshots below.</summary>
    private static readonly string[] SeededTables =
        ["Users", "Departments", "Services", "Doctors", "DoctorServices", "Nurses", "NurseAssignments", "Patients", "Appointments",
            "MedicalRecords", "MedicalRecordRevisions", "MedicalRecordAddenda", "CorrectionRequests", "EmergencyAccessGrants", "Admissions"];

    private readonly ApiFixture _fixture;
    private readonly List<string> _databases = new();
    private readonly List<ApiFactory> _hosts = new();

    public SampleDataSeedTests(ApiFixture fixture) => _fixture = fixture;

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        foreach (var host in _hosts) await host.DisposeAsync();
        await using var connection = new NpgsqlConnection(_fixture.ConnectionString);
        await connection.OpenAsync();
        foreach (var name in _databases)
        {
            await using var drop = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{name}\" WITH (FORCE)", connection);
            await drop.ExecuteNonQueryAsync();
        }
    }

    // ---------- What is stored ----------

    [Fact]
    [Trait("Risk", "R-099")]
    [Trait("Risk", "R-026")]
    public async Task Seed_FreshDatabase_StoresTheEightNamedAccounts()
    {
        var cs = await MigratedDatabaseAsync();

        Assert.Equal(SeedOutcome.Seeded, await SeedAsync(cs, SeedTime));

        await using var db = Context(cs);
        var users = (await db.Users.AsNoTracking().ToListAsync()).OrderBy(u => u.UserName, StringComparer.Ordinal)
            .Select(u => (u.KeycloakId, u.UserName, u.Email, u.FirstName, u.LastName, u.Role, u.IsActive, u.LastSessionId, u.LastLoginAt))
            .ToArray();
        // Active and never signed in: no session and no login time yet.
        Assert.Equal<(string, string, string?, string?, string?, string?, bool, string?, DateTime?)>(Accounts
            .OrderBy(a => a.UserName, StringComparer.Ordinal)
            .Select(a => (a.Id, a.UserName, a.Email, a.First, a.Last, a.Role, true, null as string, null as DateTime?)), users);
    }

    [Fact]
    [Trait("Risk", "R-008")]
    [Trait("Risk", "R-098")]
    public async Task Seed_FreshDatabase_LinksEachDoctorAndPatientToTheirOwnAccount()
    {
        var cs = await MigratedDatabaseAsync();
        Assert.Equal(SeedOutcome.Seeded, await SeedAsync(cs, SeedTime));

        await using var db = Context(cs);
        var doctors = await db.Doctors.AsNoTracking().OrderBy(d => d.LastName)
            .Select(d => new { d.FirstName, d.LastName, d.User!.UserName, d.User.Role }).ToListAsync();
        Assert.Equal(new[] { ("Oliver", "Bennett", "oliver.bennett", "Doctor"), ("Grace", "Holloway", "grace.holloway", "Doctor") },
            doctors.Select(d => (d.FirstName!, d.LastName!, d.UserName, d.Role!)).ToArray());
        // R-008: a patient is linked only to an account with the same email (Q-065 … Q-069), and only while active.
        var patients = await db.Patients.AsNoTracking().OrderBy(p => p.LastName)
            .Select(p => new { p.FirstName, p.LastName, p.Email, AccountEmail = p.User!.Email, p.User.UserName, p.User.Role, p.ArchivedAt })
            .ToListAsync();
        Assert.Equal(new (string, string, string, string, string, string, DateTime?)[]
        {
            ("Lucy", "Fletcher", "lucy.fletcher@hospital.test", "lucy.fletcher@hospital.test", "lucy.fletcher", "Patient", null),
            ("Henry", "Walsh", "henry.walsh@hospital.test", "henry.walsh@hospital.test", "henry.walsh", "Patient", null),
        }, patients.Select(p => (p.FirstName, p.LastName, p.Email!, p.AccountEmail!, p.UserName, p.Role!, p.ArchivedAt)).ToArray());
    }

    [Fact]
    [Trait("Risk", "R-098")]
    public async Task Seed_FreshDatabase_CatalogueHasTwoDepartmentsThreeServicesAndOneSharedService()
    {
        var cs = await MigratedDatabaseAsync();
        Assert.Equal(SeedOutcome.Seeded, await SeedAsync(cs, SeedTime));

        await using var db = Context(cs);
        Assert.Equal(new[] { "Cardiology", "General Medicine" },
            await db.Departments.AsNoTracking().OrderBy(d => d.Name).Select(d => d.Name).ToArrayAsync());
        Assert.Equal(new[] { ("Blood test", "General Medicine"), ("Cardiology consultation", "Cardiology"), ("General check-up", "General Medicine") },
            (await db.Services.AsNoTracking().OrderBy(s => s.Name).Select(s => new { s.Name, Department = s.Department!.Name }).ToListAsync())
            .Select(s => (s.Name!, s.Department)).ToArray());
        // Each doctor offers two services; the blood test is offered by both.
        Assert.Equal(new[]
            {
                ("Bennett", "Blood test"), ("Bennett", "Cardiology consultation"), ("Holloway", "Blood test"), ("Holloway", "General check-up"),
            },
            (await db.DoctorServices.AsNoTracking().Select(x => new { x.Doctor.LastName, x.Service.Name }).ToListAsync())
            .Select(x => (x.LastName!, x.Name!)).OrderBy(x => x.Item1, StringComparer.Ordinal).ThenBy(x => x.Item2, StringComparer.Ordinal).ToArray());
    }

    [Fact]
    [Trait("Risk", "R-098")]
    public async Task Seed_FreshDatabase_EachPatientHasOneAppointmentInEveryStatus_WithBothDoctors()
    {
        var cs = await MigratedDatabaseAsync();
        Assert.Equal(SeedOutcome.Seeded, await SeedAsync(cs, SeedTime));

        await using var db = Context(cs);
        var rows = (await db.Appointments.AsNoTracking()
                .Select(a => new { a.Patient!.LastName, a.Status, Doctor = a.Doctor!.LastName, Offered = a.Doctor.DoctorServices.Any(x => x.ServiceId == a.ServiceId) })
                .ToListAsync())
            .OrderBy(a => a.LastName, StringComparer.Ordinal).ThenBy(a => a.Status).ToArray();
        string[] statuses = ["Scheduled", "Confirmed", "Completed", "Cancelled", "NoShow"]; // the enum's order
        Assert.Equal(new[] { "Fletcher", "Walsh" }.SelectMany(p => statuses.Select(s => (p, s))).ToArray(),
            rows.Select(a => (a.LastName, a.Status.ToString())).ToArray());
        Assert.Equal(new[] { ("Fletcher", "Bennett"), ("Fletcher", "Holloway"), ("Walsh", "Bennett"), ("Walsh", "Holloway") },
            rows.Select(a => (a.LastName, a.Doctor!)).Distinct().OrderBy(x => x.Item1, StringComparer.Ordinal).ThenBy(x => x.Item2, StringComparer.Ordinal).ToArray());
        // Booked only for a service the doctor offers, as the API requires.
        Assert.Equal(rows.Select(_ => true).ToArray(), rows.Select(a => a.Offered).ToArray());
    }

    // The boundary is the seed time itself (rule 6): at the first and the last instant of the seed day, and in between.
    [Theory]
    [InlineData("2027-03-10T00:00:00.0000000Z")]
    [InlineData("2027-03-10T10:30:00.0000000Z")]
    [InlineData("2027-03-10T23:59:59.9999999Z")]
    [Trait("Risk", "R-098")]
    [Trait("Risk", "R-050")]
    public async Task Seed_AnyTimeOfTheSeedDay_AppointmentTimesFollowTheBookingRules(string seedAt)
    {
        var now = DateTimeOffset.Parse(seedAt, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal);
        var seed = now.UtcDateTime;
        var cs = await MigratedDatabaseAsync();
        Assert.Equal(SeedOutcome.Seeded, await SeedAsync(cs, now));

        await using var db = Context(cs);
        var rows = await db.Appointments.AsNoTracking().OrderBy(a => a.Id)
            .Select(a => new { a.Id, a.Status, a.ScheduledAt, a.EndsAt, a.DurationMinutes, a.CreatedAt, a.UpdatedAt, a.CreatedBy, PatientEmail = a.Patient!.Email })
            .ToListAsync();
        Assert.Equal(10, rows.Count); // rule 7: the checks below run on all ten

        Assert.Empty(rows.Where(a => a.Status is AppointmentStatus.Scheduled or AppointmentStatus.Confirmed && a.ScheduledAt <= seed)
            .Select(a => $"{a.Id} {a.Status} at {a.ScheduledAt:O} is open but in the past"));
        Assert.Empty(rows.Where(a => a.Status is AppointmentStatus.Completed or AppointmentStatus.NoShow && a.ScheduledAt >= seed)
            .Select(a => $"{a.Id} {a.Status} at {a.ScheduledAt:O} is finished but in the future"));
        Assert.Empty(rows.Where(a => a.CreatedAt >= a.ScheduledAt || a.CreatedAt > seed || a.UpdatedAt > seed || a.UpdatedAt < a.CreatedAt)
            .Select(a => $"{a.Id} booked {a.CreatedAt:O}, changed {a.UpdatedAt:O}, starts {a.ScheduledAt:O}, seed {seed:O}"));
        Assert.Equal(rows.Select(a => (a.ScheduledAt.AddMinutes(a.DurationMinutes), 30)).ToArray(), rows.Select(a => (a.EndsAt, a.DurationMinutes)).ToArray());
        Assert.Equal(rows.Select(_ => DateTimeKind.Utc).ToArray(), rows.Select(a => a.ScheduledAt.Kind).ToArray()); // rule 17
        Assert.Empty(rows.Where(a => !NurseIds.Contains(a.CreatedBy) && a.CreatedBy != PatientAccountByEmail[a.PatientEmail!])
            .Select(a => $"{a.Id} booked by {a.CreatedBy}"));
    }

    [Fact]
    [Trait("Risk", "R-098")]
    [Trait("Risk", "R-013")]
    [Trait("Risk", "R-100")]
    public async Task Seed_FreshDatabase_MedicalRecordsLookAsIfWrittenAndAmendedThroughTheApi()
    {
        var cs = await MigratedDatabaseAsync();
        Assert.Equal(SeedOutcome.Seeded, await SeedAsync(cs, SeedTime));

        await using var db = Context(cs);
        var records = await db.MedicalRecords.AsNoTracking().Where(r => r.Status == MedicalRecordStatus.Signed)
            .OrderBy(r => r.Patient!.LastName)
            .Select(r => new
            {
                Patient = r.Patient!.LastName, Author = r.Doctor!.LastName, r.Diagnosis,
                Signer = r.SignedByDoctor == null ? null : r.SignedByDoctor.LastName, r.SignedAt, r.Treatment, r.Notes, r.CreatedAt, r.UpdatedAt,
                LastEditor = r.LastEditedByDoctor == null ? null : r.LastEditedByDoctor.LastName,
                VisitPatient = r.Appointment!.PatientId == r.PatientId, VisitDoctor = r.Appointment.DoctorId == r.DoctorId,
                VisitStatus = r.Appointment.Status, VisitStart = r.Appointment.ScheduledAt,
                Revisions = r.Revisions.OrderBy(v => v.Revision)
                    .Select(v => new { v.Revision, v.Diagnosis, v.Treatment, v.Notes, v.ChangedFields, Editor = v.EditedByDoctor!.LastName, v.EditedByUserName, v.EditedAt })
                    .ToList()
            })
            .ToListAsync();

        Assert.Equal(new[] { ("Fletcher", "Bennett"), ("Walsh", "Holloway") }, records.Select(r => (r.Patient, r.Author!)).ToArray());
        // Written on a completed visit of the same patient and doctor, after it started (F-08.1, MedicalRecordService.CreateAsync).
        Assert.Equal(records.Select(_ => (true, true, AppointmentStatus.Completed, true)).ToArray(),
            records.Select(r => (r.VisitPatient, r.VisitDoctor, r.VisitStatus, r.VisitStart < r.CreatedAt)).ToArray());

        var lucy = records[0];
        // Revision 1 is the record as Dr Bennett wrote it; revision 2 is his own amendment, which changed the treatment
        // and the notes (F-09.1, F-09.4). Only Lucy's care team may amend it, and Dr Holloway is not in it (Q-140 5).
        Assert.Equal(new[]
        {
            (1, "Stable angina", "Aspirin 75 mg daily", "Exercise test requested", "", "Bennett", "oliver.bennett"),
            (2, "Stable angina", "Aspirin 75 mg daily; atorvastatin 20 mg at night", "Blood test shows raised cholesterol", "Treatment,Notes", "Bennett", "oliver.bennett"),
        }, lucy.Revisions.Select(v => (v.Revision, v.Diagnosis!, v.Treatment!, v.Notes!, v.ChangedFields, v.Editor!, v.EditedByUserName!)).ToArray());
        Assert.Equal((lucy.Revisions[1].Diagnosis, lucy.Revisions[1].Treatment, lucy.Revisions[1].Notes), (lucy.Diagnosis, lucy.Treatment, lucy.Notes));
        Assert.Equal<(DateTime, DateTime?, string)>((lucy.CreatedAt, lucy.Revisions[1].EditedAt, "Bennett"), (lucy.Revisions[0].EditedAt, lucy.UpdatedAt, lucy.LastEditor!));
        Assert.True(lucy.Revisions[0].EditedAt < lucy.Revisions[1].EditedAt && lucy.Revisions[1].EditedAt < SeedTime.UtcDateTime,
            $"the amendment must follow the record and precede the seed: {lucy.Revisions[0].EditedAt:O}, {lucy.Revisions[1].EditedAt:O}");

        var henry = records[1];
        Assert.Equal(new[] { (1, "Type 2 diabetes, newly diagnosed", "Metformin 500 mg twice daily", "Review in three months", "", "Holloway", "grace.holloway") },
            henry.Revisions.Select(v => (v.Revision, v.Diagnosis!, v.Treatment!, v.Notes!, v.ChangedFields, v.Editor!, v.EditedByUserName!)).ToArray());
        // Never edited: no editor and no update time (rule 8).
        Assert.Equal<(DateTime, DateTime?, string?)>((henry.CreatedAt, null, null), (henry.Revisions[0].EditedAt, henry.UpdatedAt, henry.LastEditor));

        // Signed by the doctor of the visit, after the last revision and before the seed (Q-131, R-100).
        Assert.Equal(new[] { ("Bennett", "Bennett"), ("Holloway", "Holloway") }, records.Select(r => (r.Author!, r.Signer!)).ToArray());
        Assert.Equal(records.Select(_ => true).ToArray(),
            records.Select(r => r.SignedAt >= r.Revisions[^1].EditedAt && r.SignedAt < SeedTime.UtcDateTime).ToArray());
    }

    [Fact]
    [Trait("Risk", "R-098")]
    [Trait("Risk", "R-101")]
    public async Task Seed_FreshDatabase_EachPatientHasOneSignedRecordAndOneDraft()
    {
        var cs = await MigratedDatabaseAsync();
        Assert.Equal(SeedOutcome.Seeded, await SeedAsync(cs, SeedTime));

        await using var db = Context(cs);
        var rows = (await db.MedicalRecords.AsNoTracking()
            .Select(r => new
            {
                Patient = r.Patient!.LastName, r.Status, r.SignedByDoctorId, r.SignedAt, r.DeletedAt, r.Diagnosis, r.Notes,
                r.CreatedAt, VisitDoctor = r.Appointment!.DoctorId == r.DoctorId, VisitStart = r.Appointment.ScheduledAt,
                Revisions = r.Revisions.Count
            })
            .ToListAsync())
            .OrderBy(r => r.Patient, StringComparer.Ordinal).ThenBy(r => r.Status).ToList();

        Assert.Equal(new[]
        {
            ("Fletcher", MedicalRecordStatus.Draft), ("Fletcher", MedicalRecordStatus.Signed),
            ("Walsh", MedicalRecordStatus.Draft), ("Walsh", MedicalRecordStatus.Signed)
        }, rows.Select(r => (r.Patient, r.Status)).ToArray());

        var drafts = rows.Where(r => r.Status == MedicalRecordStatus.Draft).ToList();
        // A draft has no signer and is not deleted; Lucy's has no diagnosis yet, which only a draft allows (Q-131).
        Assert.Equal(new (int?, DateTime?, DateTime?, string?, string, int)[]
        {
            (null, null, null, null, "Exercise test booked; results to be added", 1),
            (null, null, null, "Type 2 diabetes", "HbA1c result to be added", 1)
        }, drafts.Select(r => (r.SignedByDoctorId, r.SignedAt, r.DeletedAt, r.Diagnosis, r.Notes!, r.Revisions)).ToArray());
        // Written by the visit's doctor after the visit started and before the seed, as the API allows (F-08.4).
        Assert.Equal(drafts.Select(_ => (true, true, true)).ToArray(),
            drafts.Select(r => (r.VisitDoctor, r.VisitStart < r.CreatedAt, r.CreatedAt < SeedTime.UtcDateTime)).ToArray());
    }

    [Fact]
    [Trait("Risk", "R-098")]
    [Trait("Risk", "R-153")]
    [Trait("Scenario", "F-21.13")]
    public async Task Seed_FreshDatabase_OneActiveAndOneExpiredEmergencyAccess()
    {
        var cs = await MigratedDatabaseAsync();
        Assert.Equal(SeedOutcome.Seeded, await SeedAsync(cs, SeedTime));

        await using var db = Context(cs);
        var grants = await db.EmergencyAccessGrants.AsNoTracking().OrderBy(g => g.StartsAt)
            .Select(g => new { Holder = g.Holder!.UserName, Patient = g.Patient!.LastName, g.Reason, g.ReasonText, g.StartsAt, g.EndsAt, g.DoctorId, g.NurseId })
            .ToListAsync();
        // Literal instants from SeedTime (2027-03-10T10:30Z): Holloway's ended the day before yesterday, Carter's runs 24 hours.
        Assert.Equal(new[]
        {
            ("grace.holloway", "Fletcher", EmergencyAccessReason.Other, (string?)"Covered the cardiology ward overnight",
                new DateTime(2027, 3, 6, 22, 0, 0, DateTimeKind.Utc), new DateTime(2027, 3, 7, 22, 0, 0, DateTimeKind.Utc), true),
            ("emily.carter", "Walsh", EmergencyAccessReason.PatientInEmergencyDepartment, (string?)null,
                new DateTime(2027, 3, 10, 8, 30, 0, DateTimeKind.Utc), new DateTime(2027, 3, 11, 8, 30, 0, DateTimeKind.Utc), false)
        }, grants.Select(g => (g.Holder, g.Patient, g.Reason, g.ReasonText, g.StartsAt, g.EndsAt, g.DoctorId != null)).ToArray());
        // A holder is a doctor or a nurse, exactly one.
        Assert.Equal(new[] { true, true }, grants.Select(g => (g.DoctorId == null) != (g.NurseId == null)).ToArray());
    }

    [Fact]
    [Trait("Risk", "R-098")]
    [Trait("Risk", "R-153")]
    [Trait("Scenario", "F-21.13")]
    public async Task Seed_OnStartup_CarterReadsHenryUnderEmergencyAccess_HollowaysAccessToLucyIsOver()
    {
        var cs = await EmptyDatabaseAsync();
        var host = Host(cs);
        using (var alive = await host.CreateClient().GetAsync("/alive")) Assert.Equal(HttpStatusCode.OK, alive.StatusCode);
        var (henry, _, _) = await AppointmentIdsAsync(cs, "henry.walsh@hospital.test");
        var (lucy, _, _) = await AppointmentIdsAsync(cs, "lucy.fletcher@hospital.test");
        HttpClient Client(string userName)
        {
            var account = Accounts.Single(a => a.UserName == userName);
            var user = new TestUser(account.Id, account.UserName, [account.Role!]) { Email = account.Email, EmailVerified = true };
            return host.ClientWithAuthorization("Bearer " + TestTokenIssuer.Issue(user, sessionId: "sample-" + account.UserName));
        }

        using var carter = Client("emily.carter");
        using var holloway = Client("grace.holloway");
        var carterReads = await carter.GetFromJsonAsync<JsonElement>($"/api/MedicalRecord?patientId={henry}", TestData.Json);
        var hollowayStatus = await holloway.GetStringAsync($"/api/EmergencyAccess/patient/{lucy}");
        using var hollowayRead = await holloway.GetAsync($"/api/MedicalRecord?patientId={lucy}");

        // Henry's signed record and his draft, read under the seeded access; Holloway sees nothing of Lucy any more.
        Assert.Equal(new[] { henry, henry }, carterReads.EnumerateArray().Select(r => r.GetProperty("patientId").GetInt32()).ToArray());
        Assert.Equal("""{"access":"None","grantId":null,"endsAt":null}""", hollowayStatus);
        Assert.Equal((HttpStatusCode.OK, "[]"), (hollowayRead.StatusCode, await hollowayRead.Content.ReadAsStringAsync()));
    }

    [Fact]
    [Trait("Risk", "R-098")]
    [Trait("Risk", "R-146")]
    [Trait("Scenario", "F-20.1")]
    public async Task Seed_FreshDatabase_LucysSignedRecordHasAnAddendum_HenryHasAnOpenRequest()
    {
        var cs = await MigratedDatabaseAsync();
        Assert.Equal(SeedOutcome.Seeded, await SeedAsync(cs, SeedTime));

        await using var db = Context(cs);
        var addendum = await db.MedicalRecordAddenda.AsNoTracking()
            .Select(a => new
            {
                Patient = a.MedicalRecord!.Patient!.LastName, a.MedicalRecord.Status, a.MedicalRecord.SignedAt, a.Field,
                Author = a.AuthorDoctor!.LastName, a.AuthorNurseId, a.AuthorUserName, a.CreatedAt
            })
            .SingleAsync();
        // Added by Dr Bennett on Lucy's signed record, after the signature and before the seed, as the API allows (F-20.1).
        Assert.Equal(("Fletcher", MedicalRecordStatus.Signed, "Notes", "Bennett", (int?)null, "oliver.bennett"),
            (addendum.Patient, addendum.Status, addendum.Field, addendum.Author, addendum.AuthorNurseId, addendum.AuthorUserName!));
        Assert.True(addendum.SignedAt < addendum.CreatedAt && addendum.CreatedAt < SeedTime.UtcDateTime,
            $"the addendum must follow the signature and precede the seed: {addendum.SignedAt:O}, {addendum.CreatedAt:O}");

        var request = await db.CorrectionRequests.AsNoTracking()
            .Select(r => new
            {
                Patient = r.Patient!.LastName, RecordPatient = r.MedicalRecord!.Patient!.LastName, r.MedicalRecord.Status,
                Request = r.Status, r.DecidedByDoctorId, r.AddendumId, r.RefusalReason
            })
            .SingleAsync();
        // Henry's own signed record, still open: nobody has decided it (F-20.8).
        Assert.Equal(("Walsh", "Walsh", MedicalRecordStatus.Signed, CorrectionRequestStatus.Open, (int?)null, (int?)null, (string?)null),
            (request.Patient, request.RecordPatient, request.Status, request.Request, request.DecidedByDoctorId, request.AddendumId, request.RefusalReason));
    }

    // Each stay is in the department of the patient's own care team, so the sample staff keep one patient each.
    [Fact]
    [Trait("Risk", "R-098")]
    [Trait("Scenario", "F-22.17")]
    public async Task Seed_FreshDatabase_OneOpenAndOneClosedStay()
    {
        var cs = await MigratedDatabaseAsync();
        Assert.Equal(SeedOutcome.Seeded, await SeedAsync(cs, SeedTime));

        await using var db = Context(cs);
        var stays = await db.Admissions.AsNoTracking().OrderBy(a => a.Patient!.LastName)
            .Select(a => new
            {
                Patient = a.Patient!.LastName, Department = db.Departments.Where(d => d.Id == a.DepartmentId).Select(d => d.Name).FirstOrDefault(),
                Responsible = a.ResponsibleDoctor!.LastName, a.Type, a.Status, a.AdmittedAt, a.DischargedAt,
                Doctor = a.AdmittedByDoctor == null ? null : a.AdmittedByDoctor.LastName, Nurse = a.AdmittedByNurse == null ? null : a.AdmittedByNurse.LastName
            }).ToListAsync();
        Assert.Equal(new (string, string?, string?, string, string, string, string?, string?, string?)[]
            {
                ("Fletcher", "Cardiology", "Bennett", "Emergency", "Admitted", "2027-03-09T20:00:00Z", null, null, "Carter"),
                ("Walsh", "General Medicine", "Holloway", "Planned", "Discharged", "2027-02-08T08:00:00Z", "2027-02-11T11:00:00Z", "Holloway", null),
            },
            stays.Select(a => (a.Patient, a.Department, a.Responsible, a.Type.ToString(), a.Status.ToString(),
                Utc(a.AdmittedAt)!, Utc(a.DischargedAt), a.Doctor, a.Nurse)).ToArray());

        static string? Utc(DateTime? time) => time?.ToString("yyyy-MM-dd'T'HH:mm:ssK", CultureInfo.InvariantCulture);
    }

    [Fact]
    [Trait("Risk", "R-098")]
    [Trait("Risk", "R-112")]
    [Trait("Risk", "R-110")]
    [Trait("Scenario", "F-17.1")]
    public async Task Seed_FreshDatabase_NursesWorkInADepartmentEach_AndVisitsStoreTheirDoctorsDepartment()
    {
        var cs = await MigratedDatabaseAsync();
        Assert.Equal(SeedOutcome.Seeded, await SeedAsync(cs, SeedTime));

        await using var db = Context(cs);
        var nurses = await db.Nurses.AsNoTracking().OrderBy(n => n.LastName)
            .Select(n => new { n.FirstName, n.LastName, Department = n.Department!.Name, n.User!.UserName, n.User.Role }).ToListAsync();
        Assert.Equal(new[] { ("Emily", "Carter", "Cardiology", "emily.carter", "Nurse"), ("James", "Whitfield", "General Medicine", "james.whitfield", "Nurse") },
            nurses.Select(n => (n.FirstName, n.LastName, n.Department!, n.UserName, n.Role!)).ToArray());
        Assert.Equal(0, await CountAsync(cs, "NurseAssignments"));
        // Every visit stores the department its doctor works in, as a booking does (Q-140 3); none is left without one.
        var visits = await db.Appointments.AsNoTracking()
            .Select(a => new { Doctor = a.Doctor!.LastName, Department = db.Departments.Where(d => d.Id == a.DepartmentId).Select(d => d.Name).FirstOrDefault() })
            .ToListAsync();
        Assert.Equal(10, visits.Count); // rule 7: the check below runs on all ten
        Assert.Equal(new[] { ("Bennett", "Cardiology", 5), ("Holloway", "General Medicine", 5) },
            visits.GroupBy(v => (v.Doctor!, v.Department)).Select(g => (g.Key.Item1, g.Key.Department!, g.Count()))
                .OrderBy(x => x.Item1, StringComparer.Ordinal).ToArray());
    }

    // The admin's HR entry of each sample nurse carries her realm user's email (keycloak/realms, Q-146), so the seeded
    // link is the one the sign-in would make.
    [Fact]
    [Trait("Risk", "R-098")]
    [Trait("Risk", "R-129")]
    [Trait("Scenario", "F-01.11")]
    public async Task Seed_FreshDatabase_NursesCarryTheirAccountsEmailAndAnEmployeeNumber()
    {
        var cs = await MigratedDatabaseAsync();
        Assert.Equal(SeedOutcome.Seeded, await SeedAsync(cs, SeedTime));

        await using var db = Context(cs);
        var nurses = await db.Nurses.AsNoTracking().OrderBy(n => n.LastName)
            .Select(n => new { n.LastName, n.Email, n.EmployeeNumber, n.User!.UserName, AccountEmail = n.User.Email }).ToListAsync();
        Assert.Equal(new[]
            {
                ("Carter", "emily.carter@hospital.test", "TEST-N0001", "emily.carter", "emily.carter@hospital.test"),
                ("Whitfield", "james.whitfield@hospital.test", "TEST-N0002", "james.whitfield", "james.whitfield@hospital.test")
            },
            nurses.Select(n => (n.LastName, n.Email!, n.EmployeeNumber!, n.UserName, n.AccountEmail!)).ToArray());
    }

    // As the nurses: each sample doctor's HR entry carries the realm user's email, so the seeded link is the one the
    // sign-in would make (Q-147).
    [Fact]
    [Trait("Risk", "R-098")]
    [Trait("Risk", "R-135")]
    [Trait("Scenario", "F-01.11")]
    public async Task Seed_FreshDatabase_DoctorsCarryTheirAccountsEmailAndAnEmployeeNumber()
    {
        var cs = await MigratedDatabaseAsync();
        Assert.Equal(SeedOutcome.Seeded, await SeedAsync(cs, SeedTime));

        await using var db = Context(cs);
        var doctors = await db.Doctors.AsNoTracking().OrderBy(d => d.LastName)
            .Select(d => new { d.LastName, d.Email, d.EmployeeNumber, d.User!.UserName, AccountEmail = d.User.Email }).ToListAsync();
        Assert.Equal(new[]
            {
                ("Bennett", "oliver.bennett@hospital.test", "TEST-D0001", "oliver.bennett", "oliver.bennett@hospital.test"),
                ("Holloway", "grace.holloway@hospital.test", "TEST-D0002", "grace.holloway", "grace.holloway@hospital.test")
            },
            doctors.Select(d => (d.LastName!, d.Email!, d.EmployeeNumber!, d.UserName, d.AccountEmail!)).ToArray());
    }

    // Lucy's counting visits (completed, confirmed, scheduled) are with Dr Bennett in Cardiology, Henry's with
    // Dr Holloway in General Medicine; the other doctor's visits are cancelled or missed, which do not count (Q-139).
    [Fact]
    [Trait("Risk", "R-098")]
    [Trait("Risk", "R-107")]
    [Trait("Scenario", "F-17.4")]
    [Trait("Scenario", "F-17.5")]
    public async Task SampleStaff_EachDoctorAndNurse_ListsTheRecordsOfOnePatient()
    {
        var cs = await EmptyDatabaseAsync();
        var host = Host(cs);
        using (var alive = await host.CreateClient().GetAsync("/alive")) Assert.Equal(HttpStatusCode.OK, alive.StatusCode);
        var (lucy, _, _) = await AppointmentIdsAsync(cs, "lucy.fletcher@hospital.test");
        var (henry, _, _) = await AppointmentIdsAsync(cs, "henry.walsh@hospital.test");
        var staff = Accounts.Where(a => a.Role is "Doctor" or "Nurse").ToArray();

        var listed = new List<(string, string)>();
        foreach (var account in staff)
        {
            var user = new TestUser(account.Id, account.UserName, [account.Role!]) { Email = account.Email, EmailVerified = true };
            using var client = host.ClientWithAuthorization("Bearer " + TestTokenIssuer.Issue(user, sessionId: "sample-" + account.UserName));
            var records = await client.GetFromJsonAsync<JsonElement>("/api/MedicalRecord", TestData.Json);
            listed.Add((account.UserName, string.Join(",", records.EnumerateArray().Select(r => r.GetProperty("patientId").GetInt32()))));
        }

        // Two records each: the signed one and the draft.
        string Twice(int patientId) => string.Create(CultureInfo.InvariantCulture, $"{patientId},{patientId}");
        Assert.Equal(new[]
        {
            ("oliver.bennett", Twice(lucy)), ("grace.holloway", Twice(henry)),
            ("emily.carter", Twice(lucy)), ("james.whitfield", Twice(henry)),
        }, listed.ToArray());
    }

    // Positive control for the empty audit log (rule 4): GetUserMe_SeededPatientFirstSignIn_… finds a User.Login entry
    // with the same kind of query.
    [Fact]
    [Trait("Risk", "R-013")]
    [Trait("Risk", "R-098")]
    public async Task Seed_FreshDatabase_WritesNoAuditEntriesAndNoNotifications()
    {
        var cs = await MigratedDatabaseAsync();

        Assert.Equal(SeedOutcome.Seeded, await SeedAsync(cs, SeedTime));

        Assert.Equal(10, await CountAsync(cs, "Appointments")); // rule 18: the seed did write
        Assert.Equal((0, 0), (await CountAsync(cs, "AuditLogs"), await CountAsync(cs, "OutboxMessages")));
    }

    // ---------- All or nothing ----------

    [Fact]
    [Trait("Risk", "R-097")]
    [Trait("Risk", "R-072")]
    public async Task Seed_RunTwice_SecondRunChangesNothing()
    {
        var cs = await MigratedDatabaseAsync();
        Assert.Equal(SeedOutcome.Seeded, await SeedAsync(cs, SeedTime));
        var before = await SnapshotAsync(cs, SeededTables);

        var second = await SeedAsync(cs, SeedTime.AddDays(1));

        Assert.Equal(SeedOutcome.SkippedNotEmpty, second);
        Assert.Equal(before, await SnapshotAsync(cs, SeededTables));
        Assert.Equal(8, await CountAsync(cs, "Users"));
    }

    [Theory]
    [InlineData("Users")]
    [InlineData("Departments")]
    [InlineData("Services")]
    [Trait("Risk", "R-097")]
    public async Task Seed_DatabaseWithOneOlderRow_SeedsNothing(string table)
    {
        var cs = await MigratedDatabaseAsync();
        await InsertOlderRowAsync(cs, table);
        var before = await SnapshotAsync(cs, SeededTables);
        Assert.Equal(1, await CountAsync(cs, table)); // rule 18: the older row is there

        Assert.Equal(SeedOutcome.SkippedNotEmpty, await SeedAsync(cs, SeedTime));

        Assert.Equal(before, await SnapshotAsync(cs, SeededTables));
    }

    // The seed saves twice in its own transaction: the rows, then each appointment's department. A failure in the
    // first save or in the second leaves the database empty.
    [Theory]
    [InlineData("INSERT INTO", "MedicalRecordRevisions")]
    [InlineData("UPDATE", "Appointments")]
    [Trait("Risk", "R-097")]
    public async Task Seed_FailureOnTheLastInsertOrTheDepartmentUpdate_StoresNothing(string statement, string failingTable)
    {
        var cs = await MigratedDatabaseAsync();
        await using var failing = Context(cs, new FailOn(statement, failingTable));

        var error = await Assert.ThrowsAsync<DbUpdateException>(
            () => new Seed(failing, new FixedClock(SeedTime)).SeedSampleDataAsync());

        Assert.Equal($"Injected failure: {statement} {failingTable}", error.InnerException?.Message);
        var counts = new List<(string, int)>();
        foreach (var table in SeededTables) counts.Add((table, await CountAsync(cs, table)));
        Assert.Equal(SeededTables.Select(t => (t, 0)).ToArray(), counts.ToArray());
    }

    // ---------- At API start-up ----------

    [Fact]
    [Trait("Risk", "R-097")]
    public async Task ApiStart_SeedOnAndDatabaseNotEmpty_StartsAndLogsTheResetHint()
    {
        var cs = await MigratedDatabaseAsync();
        await InsertOlderRowAsync(cs, "Departments");
        var before = await SnapshotAsync(cs, SeededTables);
        var logs = new LogCapture();
        var host = Host(cs, logs);

        using var alive = await host.CreateClient().GetAsync("/alive");

        Assert.Equal(HttpStatusCode.OK, alive.StatusCode);
        Assert.Equal(new[] { "Sample data was not seeded because the database is not empty. To load it, reset the database: docker compose down -v" },
            logs.Entries.Where(e => e.Category == "DatabaseInitializer" && e.Level == LogLevel.Warning).Select(e => e.Message).ToArray());
        Assert.Equal(before, await SnapshotAsync(cs, SeededTables));
    }

    [Fact]
    [Trait("Risk", "R-097")]
    [Trait("Risk", "R-029")]
    public async Task ApiStart_SeedOnAndFreshDatabase_StartsWithTheSampleData()
    {
        var cs = await EmptyDatabaseAsync();
        var logs = new LogCapture();
        var host = Host(cs, logs);

        using var alive = await host.CreateClient().GetAsync("/alive");

        Assert.Equal(HttpStatusCode.OK, alive.StatusCode);
        Assert.Equal((8, 10), (await CountAsync(cs, "Users"), await CountAsync(cs, "Appointments")));
        Assert.Equal(new[] { (LogLevel.Information, "Sample data seeded") },
            logs.Entries.Where(e => e.Category == "DatabaseInitializer" && e.Message.StartsWith("Sample data", StringComparison.Ordinal))
                .Select(e => (e.Level, e.Message)).ToArray());
    }

    [Fact]
    [Trait("Risk", "R-013")]
    [Trait("Risk", "R-008")]
    [Trait("Risk", "R-099")]
    [Trait("Scenario", "F-01.11")]
    public async Task GetUserMe_SeededPatientFirstSignIn_LogsLoginOnlyAndSeesOwnAppointments()
    {
        var cs = await EmptyDatabaseAsync();
        var host = Host(cs); // seeds at start-up with the real clock, as the API's own time rules do
        using (var alive = await host.CreateClient().GetAsync("/alive")) Assert.Equal(HttpStatusCode.OK, alive.StatusCode);
        var (ownPatientId, ownIds, otherIds) = await AppointmentIdsAsync(cs, "lucy.fletcher@hospital.test");
        Assert.Equal((5, 5), (ownIds.Length, otherIds.Length)); // positive control: the other patient's appointments exist
        var account = new TestUser(LucyId, "lucy.fletcher", ["Patient"]) { Email = "lucy.fletcher@hospital.test", EmailVerified = true };
        using var client = host.ClientWithAuthorization("Bearer " + TestTokenIssuer.Issue(account, sessionId: "first-sign-in"));

        using var me = await client.GetAsync("/api/User/me");
        using var list = await client.GetAsync("/api/Appointment");

        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.OK), (me.StatusCode, list.StatusCode));
        Assert.Equal(ownPatientId, (await me.Content.ReadFromJsonAsync<JsonElement>(TestData.Json)).GetProperty("patientId").GetInt32());
        Assert.Equal(new[] { "User.Login" }, await AuditActionsAsync(cs, LucyId));
        Assert.Equal(8, await CountAsync(cs, "Users")); // the seeded profile was used, no second one was created
        Assert.Equal(ownIds, (await list.Content.ReadFromJsonAsync<JsonElement>(TestData.Json)).EnumerateArray()
            .Select(a => a.GetProperty("id").GetInt32()).Order().ToArray());
    }

    [Fact]
    [Trait("Risk", "R-099")]
    [Trait("Risk", "R-026")]
    public async Task RealmFile_SampleUsers_MatchTheSeededAccounts()
    {
        using var realm = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Join(RepositoryRoot(), "keycloak", "realms", "HospitalRealm-realm.json")));
        var fromRealm = realm.RootElement.GetProperty("users").EnumerateArray().Select(u => (
                u.GetProperty("id").GetString()!, u.GetProperty("username").GetString()!, u.GetProperty("email").GetString(),
                u.GetProperty("firstName").GetString(), u.GetProperty("lastName").GetString(),
                string.Join(",", u.GetProperty("realmRoles").EnumerateArray().Select(r => r.GetString())),
                u.GetProperty("emailVerified").GetBoolean() && u.GetProperty("enabled").GetBoolean()))
            .OrderBy(u => u.Item2, StringComparer.Ordinal).ToArray();
        var cs = await MigratedDatabaseAsync();
        Assert.Equal(SeedOutcome.Seeded, await SeedAsync(cs, SeedTime));

        await using var db = Context(cs);
        var fromSeed = (await db.Users.AsNoTracking().ToListAsync()).OrderBy(u => u.UserName, StringComparer.Ordinal)
            .Select(u => (u.KeycloakId, u.UserName, u.Email, u.FirstName, u.LastName, u.Role ?? "", u.IsActive)).ToArray();

        Assert.Equal(8, fromRealm.Length);
        Assert.Equal(fromRealm, fromSeed);
    }

    // SignIn.feature signs in one account per role; for the others this test and the one above are the check.
    [Fact]
    [Trait("Risk", "R-099")]
    [Trait("Risk", "R-026")]
    public async Task RealmFile_SampleUsers_EachHasOnlyTheSharedPermanentPassword_AndNoRequiredAction()
    {
        using var realm = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Join(RepositoryRoot(), "keycloak", "realms", "HospitalRealm-realm.json")));

        // One row per credential: an account without one, or with a second one, changes the list.
        var fromRealm = realm.RootElement.GetProperty("users").EnumerateArray()
            .SelectMany(u => u.GetProperty("credentials").EnumerateArray().Select(c => (
                u.GetProperty("username").GetString()!, c.GetProperty("type").GetString()!, c.GetProperty("value").GetString()!,
                c.GetProperty("temporary").GetBoolean(),
                u.TryGetProperty("requiredActions", out var actions) ? actions.GetRawText() : "none")))
            .OrderBy(c => c.Item1, StringComparer.Ordinal).ToArray();

        Assert.Equal(Accounts.OrderBy(a => a.UserName, StringComparer.Ordinal)
            .Select(a => (a.UserName, "password", "${DEV_USERS_PASSWORD}", false, "none")).ToArray(), fromRealm);
    }

    // ---------- Helpers ----------

    private ApiFactory Host(string cs, LogCapture? logs = null)
    {
        var host = new ApiFactory(cs, logs?.Register, new Dictionary<string, string> { ["Database:SeedOnStartup"] = "true" });
        _hosts.Add(host);
        return host;
    }

    private async Task<string> EmptyDatabaseAsync()
    {
        var name = $"seed_{Guid.NewGuid():N}"[..20];
        await using var connection = new NpgsqlConnection(_fixture.ConnectionString);
        await connection.OpenAsync();
        await using (var create = new NpgsqlCommand($"CREATE DATABASE \"{name}\"", connection))
            await create.ExecuteNonQueryAsync();
        _databases.Add(name);
        return new NpgsqlConnectionStringBuilder(_fixture.ConnectionString) { Database = name }.ConnectionString;
    }

    private async Task<string> MigratedDatabaseAsync()
    {
        var cs = await EmptyDatabaseAsync();
        await using var db = Context(cs);
        await db.Database.MigrateAsync();
        return cs;
    }

    private static async Task<SeedOutcome> SeedAsync(string cs, DateTimeOffset now)
    {
        await using var db = Context(cs);
        return await new Seed(db, new FixedClock(now)).SeedSampleDataAsync();
    }

    private static ApplicationDbContext Context(string cs, params IInterceptor[] interceptors) =>
        new(new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(cs).AddInterceptors(interceptors).Options);

    private static async Task<int> CountAsync(string cs, string table)
    {
        await using var connection = new NpgsqlConnection(cs);
        await connection.OpenAsync();
        await using var count = new NpgsqlCommand($"SELECT count(*) FROM \"{table}\"", connection);
        return Convert.ToInt32(await count.ExecuteScalarAsync(), CultureInfo.InvariantCulture);
    }

    /// <summary>Every row of the tables as text, in a fixed order: equal snapshots mean nothing was added or changed.</summary>
    private static async Task<string[]> SnapshotAsync(string cs, string[] tables)
    {
        await using var connection = new NpgsqlConnection(cs);
        await connection.OpenAsync();
        var rows = new List<string>();
        foreach (var table in tables)
        {
            await using var select = new NpgsqlCommand(
                $"SELECT coalesce(string_agg(t::text, E'\\n' ORDER BY t::text), '') FROM \"{table}\" t", connection);
            rows.Add($"{table}: {await select.ExecuteScalarAsync()}");
        }
        return rows.ToArray();
    }

    /// <summary>One row an older database could hold: an account from an earlier sign-in, or an older catalogue entry.</summary>
    private static async Task InsertOlderRowAsync(string cs, string table)
    {
        var sql = table switch
        {
            "Users" => "INSERT INTO \"Users\" (\"KeycloakId\", \"UserName\", \"IsActive\", \"CreatedAt\", \"PatientAutoLinkBlocked\") " +
                       "VALUES ('sub-older-account', 'older.account', true, now(), false)",
            "Departments" => "INSERT INTO \"Departments\" (\"Name\") VALUES ('Older department')",
            "Services" => "INSERT INTO \"Services\" (\"Name\") VALUES ('Older service')",
            _ => throw new ArgumentOutOfRangeException(nameof(table), table, "no older row for this table"),
        };
        await using var connection = new NpgsqlConnection(cs);
        await connection.OpenAsync();
        await using var insert = new NpgsqlCommand(sql, connection);
        Assert.Equal(1, await insert.ExecuteNonQueryAsync());
    }

    /// <summary>The patient's id, their appointment ids and the other patients' appointment ids, read from the database.</summary>
    private static async Task<(int PatientId, int[] Own, int[] Other)> AppointmentIdsAsync(string cs, string patientEmail)
    {
        await using var db = Context(cs);
        var patientId = await db.Patients.Where(p => p.Email == patientEmail).Select(p => p.Id).SingleAsync();
        var all = await db.Appointments.AsNoTracking().Select(a => new { a.Id, a.PatientId }).ToListAsync();
        return (patientId, all.Where(a => a.PatientId == patientId).Select(a => a.Id).Order().ToArray(),
            all.Where(a => a.PatientId != patientId).Select(a => a.Id).Order().ToArray());
    }

    private static async Task<string[]> AuditActionsAsync(string cs, string keycloakId)
    {
        await using var db = Context(cs);
        var userId = (await db.Users.Where(u => u.KeycloakId == keycloakId).Select(u => u.Id).SingleAsync())
            .ToString(CultureInfo.InvariantCulture);
        return await db.AuditLogs.AsNoTracking().Where(a => a.EntityType == "User" && a.EntityId == userId)
            .OrderBy(a => a.Id).Select(a => a.Action).ToArrayAsync();
    }

    private static string RepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory != null; directory = directory.Parent)
            if (File.Exists(Path.Join(directory.FullName, "global.json")))
                return directory.FullName;
        throw new InvalidOperationException("Repository root (global.json) not found above " + AppContext.BaseDirectory);
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    /// <summary>Fails the save when it reaches the given statement on the given table, as a broken row would.</summary>
    private sealed class FailOn(string statement, string table) : DbCommandInterceptor
    {
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            ThrowOnTheStatement(command);
            return ValueTask.FromResult(result);
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            ThrowOnTheStatement(command);
            return ValueTask.FromResult(result);
        }

        private void ThrowOnTheStatement(DbCommand command)
        {
            if (command.CommandText.Contains($"{statement} \"{table}\"", StringComparison.Ordinal))
                throw new InvalidOperationException($"Injected failure: {statement} {table}");
        }
    }
}
