using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HospitalManagement.ApiTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HospitalManagement.ApiTests.Security;

/// <summary>
/// Only a patient's care team reaches their medical records (RISK_REGISTER Q-139, Q-140; BUSINESS_FLOWS F-17;
/// SECURITY_TESTING §3 "Care team"): the doctors of the patient's counting appointments and the doctors and nurses of
/// the departments those appointments were booked in. Outside the team the list leaves the record out and every other
/// call is an empty 403, the same as for an unknown id, and nothing changes (R-107, R-111). The team through a stay is in
/// <see cref="StayAccessTests"/>.
/// <para>
/// Each test has its own two departments (X and Y), so no other test's staff or patients are in them: doctor D1 and
/// nurse NX work in X, doctor D2 and nurse NY in Y. Patient P was seen by D1 (record R, signed, and draft R2); patient Q
/// by D2 (record RQ).
/// </para>
/// </summary>
[Collection(ApiCollection.Name)]
[Trait("Category", "Security")]
public class CareTeamAccessTests : IAsyncLifetime
{
    private const int MissingId = TestData.MissingId;

    private readonly ApiFactory _factory;
    private readonly TestData _data;

    private TestUser _d1 = null!, _d2 = null!, _nx = null!, _ny = null!;
    private int _departmentX, _departmentY, _d1Id, _nyId, _patientP, _patientQ, _r, _r2, _rq;

    public CareTeamAccessTests(ApiFixture fixture)
    {
        _factory = fixture.Factory;
        _data = new TestData(_factory);
    }

    public async Task InitializeAsync()
    {
        _departmentX = await _data.CreateDepartmentAsync();
        _departmentY = await _data.CreateDepartmentAsync();
        (_d1, _d1Id) = await _data.LinkedDoctorAsync(_departmentX);
        (_d2, _) = await _data.LinkedDoctorAsync(_departmentY);
        (_nx, _) = await _data.LinkedNurseAsync(_departmentX);
        (_ny, _nyId) = await _data.LinkedNurseAsync(_departmentY);
        _patientP = await _data.CreatePatientAsync();
        _patientQ = await _data.CreatePatientAsync();
        _r = await _data.CreateSignedRecordAsync(_d1, _patientP, "Team diagnosis signed");
        _r2 = await _data.CreateRecordAsync(_d1, _patientP, "Team diagnosis draft");
        _rq = await _data.CreateRecordAsync(_d2, _patientQ, "Other team diagnosis");
    }

    // TEST_STRATEGY §8, rule 4: removes the outbox notifications of the patients this test created.
    public Task DisposeAsync() => _data.RemoveOwnNotificationsAsync();

    private TestUser Caller(string who) => who switch
    {
        "D1" => _d1,
        "D2" => _d2,
        "NX" => _nx,
        "NY" => _ny,
        _ => throw new ArgumentOutOfRangeException(nameof(who))
    };

    private async Task<int[]> RecordIdsAsync(TestUser caller, string query = "")
    {
        using var client = _factory.ClientFor(caller);
        return (await client.GetFromJsonAsync<JsonElement>("/api/MedicalRecord" + query, TestData.Json))
            .EnumerateArray().Select(r => r.GetProperty("id").GetInt32()).ToArray();
    }

    private async Task<(HttpStatusCode Status, string Body)> GetAsync(TestUser caller, string path)
    {
        using var client = _factory.ClientFor(caller);
        using var response = await client.GetAsync(path);
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    private static readonly (HttpStatusCode, string) EmptyForbidden = (HttpStatusCode.Forbidden, "");

    [Theory]
    [InlineData("D1")]
    [InlineData("NX")]
    [Trait("Risk", "R-107")]
    [Trait("Scenario", "F-17.4")]
    [Trait("Scenario", "F-17.5")]
    public async Task CareTeam_ListsAndReadsThePatientsRecords_DraftsIncluded(string who)
    {
        var caller = Caller(who);

        var listed = await RecordIdsAsync(caller, $"?patientId={_patientP}");
        var draft = await GetAsync(caller, $"/api/MedicalRecord/{_r2}");
        var history = await GetAsync(caller, $"/api/MedicalRecord/{_r2}/history");

        Assert.Equal(new[] { _r2, _r }, listed);
        Assert.Equal(HttpStatusCode.OK, draft.Status);
        Assert.Equal("Team diagnosis draft", JsonDocument.Parse(draft.Body).RootElement.GetProperty("diagnosis").GetString());
        Assert.Equal(HttpStatusCode.OK, history.Status);
        Assert.Equal(new[] { "Team diagnosis draft" },
            JsonDocument.Parse(history.Body).RootElement.EnumerateArray().Select(r => r.GetProperty("diagnosis").GetString()).ToArray());
    }

    [Theory]
    [InlineData("D2")]
    [InlineData("NY")]
    [Trait("Risk", "R-107")]
    [Trait("Risk", "R-111")]
    [Trait("Scenario", "F-17.6")]
    public async Task OutsideTheCareTeam_TheListLeavesTheRecordsOut_AndEveryReadIsAnEmpty403(string who)
    {
        var caller = Caller(who);

        var filtered = await RecordIdsAsync(caller, $"?patientId={_patientP}");
        var unfiltered = await RecordIdsAsync(caller);
        var byId = await GetAsync(caller, $"/api/MedicalRecord/{_r}");
        var draftById = await GetAsync(caller, $"/api/MedicalRecord/{_r2}");
        var history = await GetAsync(caller, $"/api/MedicalRecord/{_r}/history");

        Assert.Empty(filtered);
        // The caller's own team is listed (positive control, rule 4); department Y holds only patient Q.
        Assert.Equal(new[] { _rq }, unfiltered);
        Assert.Equal(EmptyForbidden, byId);
        Assert.Equal(EmptyForbidden, draftById);
        Assert.Equal(EmptyForbidden, history);
    }

    [Theory]
    [InlineData("GET")]
    [InlineData("history")]
    [InlineData("PUT")]
    [InlineData("sign")]
    [InlineData("DELETE")]
    [Trait("Risk", "R-111")]
    [Trait("Risk", "R-004")]
    [Trait("Scenario", "F-17.6")]
    public async Task UnknownRecordId_IsTheSameEmpty403AsARecordOutsideTheTeam(string endpoint)
    {
        async Task<(HttpStatusCode, string)> CallAsync(TestUser caller, int id)
        {
            using var client = _factory.ClientFor(caller);
            using var response = endpoint switch
            {
                "GET" => await client.GetAsync($"/api/MedicalRecord/{id}"),
                "history" => await client.GetAsync($"/api/MedicalRecord/{id}/history"),
                "PUT" => await client.PutAsJsonAsync($"/api/MedicalRecord/{id}", new { revision = 1, diagnosis = "Probe" }, TestData.Json),
                "sign" => await client.PostAsJsonAsync($"/api/MedicalRecord/{id}/sign", new { revision = 1 }, TestData.Json),
                _ => await client.DeleteAsync($"/api/MedicalRecord/{id}")
            };
            return (response.StatusCode, await response.Content.ReadAsStringAsync());
        }

        var unknown = await CallAsync(_d1, MissingId);
        var outside = await CallAsync(_d2, _r2);

        Assert.Equal(EmptyForbidden, unknown);
        Assert.Equal(outside, unknown);
        // Positive control (rule 4): the same doctor reaches a record of their own team.
        Assert.Equal(HttpStatusCode.OK, (await GetAsync(_d1, $"/api/MedicalRecord/{_r2}")).Status);
    }

    [Theory]
    [InlineData("save unchanged")]
    [InlineData("save changed")]
    [InlineData("sign")]
    [InlineData("delete")]
    // A nurse writes drafts too (Q-158): outside the team her saves and deletes get the same empty 403.
    [InlineData("nurse save unchanged")]
    [InlineData("nurse save changed")]
    [InlineData("nurse delete")]
    [Trait("Risk", "R-111")]
    [Trait("Risk", "R-107")]
    [Trait("Scenario", "F-17.11")]
    public async Task OutsiderWrites_GetOneEmpty403ForEveryRecordState_AndChangeNothing(string action)
    {
        var deleted = await _data.CreateRecordAsync(_d1, _patientP, "Team diagnosis deleted");
        using (var d1 = _factory.ClientFor(_d1))
            Assert.Equal(HttpStatusCode.NoContent, (await d1.DeleteAsync($"/api/MedicalRecord/{deleted}")).StatusCode); // rule 18
        var targets = new[] { _r2, _r, deleted, MissingId };
        var before = await StateAsync(targets);
        using var d2 = _factory.ClientFor(action.StartsWith("nurse ", StringComparison.Ordinal) ? _ny : _d2);

        var answers = new List<(HttpStatusCode, string)>();
        foreach (var id in targets)
        {
            // The draft is at revision 1, so an unchanged save names the right revision: before phase B its 200 answer
            // returned the whole draft.
            using var response = action.Replace("nurse ", "", StringComparison.Ordinal) switch
            {
                "save unchanged" => await d2.PutAsJsonAsync($"/api/MedicalRecord/{id}",
                    new { revision = 1, diagnosis = "Team diagnosis draft" }, TestData.Json),
                "save changed" => await d2.PutAsJsonAsync($"/api/MedicalRecord/{id}",
                    new { revision = 1, diagnosis = "Changed by an outsider", pulseBpm = 72 }, TestData.Json),
                "sign" => await d2.PostAsJsonAsync($"/api/MedicalRecord/{id}/sign", new { revision = 1 }, TestData.Json),
                _ => await d2.DeleteAsync($"/api/MedicalRecord/{id}")
            };
            answers.Add((response.StatusCode, await response.Content.ReadAsStringAsync()));
        }

        Assert.Equal(Enumerable.Repeat(EmptyForbidden, targets.Length).ToArray(), answers.ToArray());
        Assert.Equal(before, await StateAsync(targets));
    }

    /// <summary>What the care team sees of each record, its history and its audit trail, read by D1 and the admin.</summary>
    private async Task<string[]> StateAsync(int[] ids)
    {
        var state = new List<string>();
        foreach (var id in ids.Where(id => id != MissingId))
        {
            // A refusal's body holds a trace id that differs per request: its status and detail are compared instead.
            var (status, body) = await GetAsync(_d1, $"/api/MedicalRecord/{id}");
            state.Add(status == HttpStatusCode.OK
                ? body
                : $"{status} {JsonDocument.Parse(body).RootElement.GetProperty("detail").GetString()}");
            state.Add((await GetAsync(_d1, $"/api/MedicalRecord/{id}/history")).ToString());
            state.Add(string.Join(",", await _data.AuditActionsAsync("MedicalRecord", id)));
        }
        return state.ToArray();
    }

    [Fact]
    [Trait("Risk", "R-107")]
    [Trait("Risk", "R-105")]
    [Trait("Scenario", "F-17.12")]
    public async Task DeletedDraft_TheTeamGets404AndItsHistory_OutsidersGet403()
    {
        var deleted = await _data.CreateRecordAsync(_d1, _patientP, "Mistaken draft");
        using (var d1 = _factory.ClientFor(_d1))
            Assert.Equal(HttpStatusCode.NoContent, (await d1.DeleteAsync($"/api/MedicalRecord/{deleted}")).StatusCode); // rule 18

        using var teamDoctor = _factory.ClientFor(_d1);
        using var byTheTeam = await teamDoctor.GetAsync($"/api/MedicalRecord/{deleted}");
        var history = await GetAsync(_nx, $"/api/MedicalRecord/{deleted}/history");

        await ErrorBody.AssertRefusedAsync(byTheTeam, HttpStatusCode.NotFound, $"Medical record with ID {deleted} not found");
        Assert.Equal(HttpStatusCode.OK, history.Status);
        Assert.Equal(new[] { "Mistaken draft" },
            JsonDocument.Parse(history.Body).RootElement.EnumerateArray().Select(r => r.GetProperty("diagnosis").GetString()).ToArray());
        Assert.Equal(EmptyForbidden, await GetAsync(_d2, $"/api/MedicalRecord/{deleted}"));
        Assert.Equal(EmptyForbidden, await GetAsync(_ny, $"/api/MedicalRecord/{deleted}/history"));
    }

    [Theory]
    [InlineData("a nurse account without a profile")]
    [InlineData("a nurse profile without a department")]
    [InlineData("a doctor account linked only to a nurse profile")]
    [Trait("Risk", "R-107")]
    [Trait("Risk", "R-112")]
    [Trait("Scenario", "F-17.6")]
    public async Task WithoutAProfileOfTheirRoleOrADepartment_StaffReachNoRecord(string account)
    {
        var caller = account switch
        {
            "a nurse account without a profile" => TestUser.Nurse(),
            "a nurse profile without a department" => (await _data.LinkedNurseAsync(null)).User,
            _ => TestUser.Doctor()
        };
        if (account == "a doctor account linked only to a nurse profile")
            await _data.LinkNurseInDatabaseAsync(caller, await _data.CreateNurseAsync(_departmentX, caller.Email));

        Assert.Empty(await RecordIdsAsync(caller, $"?patientId={_patientP}"));
        Assert.Equal(EmptyForbidden, await GetAsync(caller, $"/api/MedicalRecord/{_r}"));
        Assert.Equal(EmptyForbidden, await GetAsync(caller, $"/api/MedicalRecord/{_r}/history"));
        // Positive control (rule 4): the department's own nurse reads the same record.
        Assert.Equal(HttpStatusCode.OK, (await GetAsync(_nx, $"/api/MedicalRecord/{_r}")).Status);
    }

    [Fact]
    [Trait("Risk", "R-107")]
    [Trait("Scenario", "F-17.4")]
    public async Task DoctorWithoutADepartment_ReachesTheirOwnPatients_AndNoOneElses()
    {
        var (doctor, _) = await _data.LinkedDoctorAsync();
        var ownPatient = await _data.CreatePatientAsync();
        var own = await _data.CreateRecordAsync(doctor, ownPatient, "Own patient");

        Assert.Equal(HttpStatusCode.OK, (await GetAsync(doctor, $"/api/MedicalRecord/{own}")).Status);
        Assert.Equal(new[] { own }, await RecordIdsAsync(doctor));
        Assert.Equal(EmptyForbidden, await GetAsync(doctor, $"/api/MedicalRecord/{_r}"));
    }

    [Fact]
    [Trait("Risk", "R-107")]
    [Trait("Risk", "R-011")]
    [Trait("Scenario", "F-17.7")]
    [Trait("Scenario", "F-09.1")]
    public async Task ColleagueOfTheDepartment_ReadsAndAmendsADraft_WithoutAnOwnAppointment()
    {
        var (colleague, colleagueId) = await _data.LinkedDoctorAsync(_departmentX);
        using var client = _factory.ClientFor(colleague);

        var read = await GetAsync(colleague, $"/api/MedicalRecord/{_r2}");
        using var saved = await client.PutAsJsonAsync($"/api/MedicalRecord/{_r2}",
            new { revision = 1, diagnosis = "Amended by a colleague" }, TestData.Json);

        Assert.Equal(HttpStatusCode.OK, read.Status);
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var record = await saved.Content.ReadFromJsonAsync<JsonElement>(TestData.Json);
        Assert.Equal(("Amended by a colleague", colleagueId, 2),
            (record.GetProperty("diagnosis").GetString(), record.GetProperty("lastEditedByDoctorId").GetInt32(), record.GetProperty("revision").GetInt32()));
    }

    // Assertion rule 11 exception: that booking opens the records is the accepted behaviour (Q-140 1); the test pins it
    // down together with the audit entry that shows who booked, and with the cancel that ends it.
    [Fact]
    [Trait("Risk", "R-108")]
    [Trait("Scenario", "F-17.13")]
    public async Task Booking_OpensThePatientsRecords_TheAuditNamesTheBooker_AndCancellingEndsIt()
    {
        var (doctor, doctorId) = await _data.LinkedDoctorAsync();
        Assert.Equal(EmptyForbidden, await GetAsync(doctor, $"/api/MedicalRecord/{_r}")); // before the booking (rule 4)
        using var client = _factory.ClientFor(doctor);
        using var booked = await client.PostAsJsonAsync("/api/Appointment", new
        {
            patientId = _patientP, doctorId, scheduledAt = DateTime.UtcNow.Date.AddDays(20).AddHours(9), durationMinutes = 30
        }, TestData.Json);
        Assert.Equal(HttpStatusCode.Created, booked.StatusCode);
        var appointmentId = (await booked.Content.ReadFromJsonAsync<JsonElement>(TestData.Json)).GetProperty("id").GetInt32();

        var whileBooked = await GetAsync(doctor, $"/api/MedicalRecord/{_r}");
        using var cancelled = await client.PostAsync($"/api/Appointment/{appointmentId}/cancel", null);
        var afterCancel = await GetAsync(doctor, $"/api/MedicalRecord/{_r}");

        Assert.Equal(HttpStatusCode.OK, whileBooked.Status);
        Assert.Equal(HttpStatusCode.OK, cancelled.StatusCode);
        Assert.Equal(EmptyForbidden, afterCancel);
        var created = (await _data.AuditEntriesAsync("Appointment", appointmentId))
            .Single(e => e.GetProperty("action").GetString() == "Appointment.Created");
        Assert.Equal(doctor.Subject, created.GetProperty("userId").GetString());
    }

    [Fact]
    [Trait("Risk", "R-110")]
    [Trait("Scenario", "F-17.14")]
    public async Task DoctorMovedToAnotherDepartment_TheVisitsKeepTheirDepartment()
    {
        using var admin = _data.Admin;
        var current = await admin.GetFromJsonAsync<JsonElement>($"/api/Doctor/{_d1Id}", TestData.Json);
        using var moved = await admin.PutAsJsonAsync($"/api/Doctor/{_d1Id}", new
        {
            firstName = current.GetProperty("firstName").GetString(),
            lastName = current.GetProperty("lastName").GetString(),
            departmentId = _departmentY,
            serviceIds = Array.Empty<int>(),
            email = current.GetProperty("email").GetString(),
            employeeNumber = current.GetProperty("employeeNumber").GetString()
        }, TestData.Json);
        Assert.Equal(HttpStatusCode.OK, moved.StatusCode); // rule 18

        var oldDepartment = await GetAsync(_nx, $"/api/MedicalRecord/{_r}");
        var newDepartment = await GetAsync(_ny, $"/api/MedicalRecord/{_r}");
        var doctor = await GetAsync(_d1, $"/api/MedicalRecord/{_r}");
        // A booking after the move is in the new department (positive control, rule 4).
        await _data.CreateAppointmentAsync(_patientP, _d1Id, daysAhead: 21);
        var newDepartmentAfterBooking = await GetAsync(_ny, $"/api/MedicalRecord/{_r}");

        Assert.Equal(HttpStatusCode.OK, oldDepartment.Status);
        Assert.Equal(EmptyForbidden, newDepartment);
        Assert.Equal(HttpStatusCode.OK, doctor.Status);
        Assert.Equal(HttpStatusCode.OK, newDepartmentAfterBooking.Status);
    }

    // Only an empty department can be deleted (R-096), so its staff are moved first.
    [Fact]
    [Trait("Risk", "R-110")]
    [Trait("Risk", "R-096")]
    [Trait("Scenario", "F-17.14")]
    [Trait("Scenario", "F-15.7")]
    public async Task DeletedDepartment_TheVisitKeepsItsNumber_ItsFormerNurseHasNoAccess_ItsFormerDoctorKeepsTheirOwnPatient()
    {
        var departmentZ = await _data.CreateDepartmentAsync();
        var (doctor, doctorId) = await _data.LinkedDoctorAsync(departmentZ);
        var (nurse, nurseId) = await _data.LinkedNurseAsync(departmentZ);
        var patient = await _data.CreatePatientAsync();
        var record = await _data.CreateRecordAsync(doctor, patient, "Department Z");
        Assert.Equal(HttpStatusCode.OK, (await GetAsync(nurse, $"/api/MedicalRecord/{record}")).Status); // rule 4
        await _data.MoveDoctorAsync(doctorId, null);
        await _data.MoveNurseAsync(nurseId, _departmentY);
        using var admin = _data.Admin;

        using var deleted = await admin.DeleteAsync($"/api/Department/{departmentZ}");

        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Equal(EmptyForbidden, await GetAsync(nurse, $"/api/MedicalRecord/{record}"));
        Assert.Equal(HttpStatusCode.OK, (await GetAsync(doctor, $"/api/MedicalRecord/{record}")).Status);
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<Data.ApplicationDbContext>();
        Assert.Equal(new int?[] { departmentZ },
            await db.Appointments.AsNoTracking().Where(a => a.PatientId == patient).Select(a => a.DepartmentId).ToArrayAsync());
    }

    [Fact]
    [Trait("Risk", "R-109")]
    [Trait("Scenario", "F-17.8")]
    [Trait("Scenario", "F-17.10")]
    public async Task Assignment_GivesTheOtherDepartmentsRecords_AndEndingItEarlyCutsThemAtOnce()
    {
        using var admin = _data.Admin;
        Assert.Equal(EmptyForbidden, await GetAsync(_ny, $"/api/MedicalRecord/{_r}")); // before the assignment (rule 4)
        using var assigned = await admin.PostAsJsonAsync($"/api/Nurse/{_nyId}/assignment",
            new { departmentId = _departmentX, endsAt = DateTime.UtcNow.AddHours(2) }, TestData.Json);
        Assert.Equal(HttpStatusCode.Created, assigned.StatusCode);

        var whileAssigned = await GetAsync(_ny, $"/api/MedicalRecord/{_r}");
        using var ended = await admin.DeleteAsync($"/api/Nurse/{_nyId}/assignment");
        var afterEnd = await GetAsync(_ny, $"/api/MedicalRecord/{_r}");

        Assert.Equal(HttpStatusCode.OK, whileAssigned.Status);
        Assert.Equal(HttpStatusCode.NoContent, ended.StatusCode);
        Assert.Equal(EmptyForbidden, afterEnd);
        Assert.Equal(new[] { "Nurse.AssignmentEnded", "Nurse.Assigned", "Nurse.Created" }, await _data.AuditActionsAsync("Nurse", _nyId));
    }

    // Assertion rule 11 exception: the patient registry and appointments stay open to all staff by decision (Q-139 5);
    // only the records are limited.
    [Fact]
    [Trait("Risk", "R-107")]
    [Trait("Scenario", "F-17.6")]
    public async Task OutsideTheCareTeam_ThePatientAndTheirAppointmentsStayReadable()
    {
        using var nurse = _factory.ClientFor(_ny);

        var patient = await nurse.GetFromJsonAsync<JsonElement>($"/api/Patient/{_patientP}", TestData.Json);
        var appointments = await nurse.GetFromJsonAsync<JsonElement>($"/api/Appointment?patientId={_patientP}", TestData.Json);

        Assert.Equal(_patientP, patient.GetProperty("id").GetInt32());
        Assert.Equal(new[] { _d1Id, _d1Id },
            appointments.EnumerateArray().Select(a => a.GetProperty("doctorId").GetInt32()).ToArray());
        Assert.Equal(EmptyForbidden, await GetAsync(_ny, $"/api/MedicalRecord/{_r}"));
    }

    [Fact]
    [Trait("Risk", "R-112")]
    [Trait("Scenario", "F-17.2")]
    public async Task LinkedNurse_ShowsOnTheAccount_AndTheLinkIsAudited()
    {
        var account = TestUser.Nurse();
        var nurseId = await _data.CreateNurseAsync(_departmentX, account.Email);
        var userId = await _data.ProvisionAsync(account);
        using var admin = _data.Admin;

        using var linked = await admin.PutAsJsonAsync($"/api/User/{userId}/link", new { nurseId }, TestData.Json);

        Assert.Equal(HttpStatusCode.OK, linked.StatusCode);
        Assert.Equal(nurseId, (await linked.Content.ReadFromJsonAsync<JsonElement>(TestData.Json)).GetProperty("nurseId").GetInt32());
        var entry = (await _data.AuditEntriesAsync("User", userId)).First(e => e.GetProperty("action").GetString() == "User.Linked");
        Assert.Equal(string.Create(CultureInfo.InvariantCulture, $"{{\"DoctorId\":null,\"PatientId\":null,\"NurseId\":{nurseId}}}"),
            entry.GetProperty("details").GetString());
        Assert.Equal(HttpStatusCode.OK, (await GetAsync(account, $"/api/MedicalRecord/{_r}")).Status);
    }
}
