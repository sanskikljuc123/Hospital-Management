using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HospitalManagement.ApiTests.Infrastructure;

namespace HospitalManagement.ApiTests.Security;

/// <summary>
/// The care team through a stay (RISK_REGISTER Q-177, Q-186, Q-209, R-158, R-168; BUSINESS_FLOWS F-22.5, F-22.23): the department a patient is
/// admitted to or was transferred from, and the responsible doctor, reach the patient's records in every list and check,
/// until the stay is cancelled or, for the department of a wrong transfer, an administrator corrects it. Emergency access beside a stay is in <see cref="EmergencyAccessTests"/>, generated mixes of visits and stays in
/// CareTeamPropertyTests.
/// <para>
/// Patient P was seen only in department X, by D1: signed record R with an open correction request, and draft R2. Doctors
/// D2 and D3 and nurse NY work in Y, where P is admitted under D2; doctor DZ and nurse NZ work in Z. Each test has its
/// own departments, so an unfiltered list holds nothing of another test.
/// </para>
/// </summary>
[Collection(ApiCollection.Name)]
[Trait("Category", "Security")]
public class StayAccessTests : IAsyncLifetime
{
    private readonly ApiFactory _factory;
    private readonly TestData _data;
    private TestUser _d1 = null!, _d2 = null!, _d3 = null!, _ny = null!, _dz = null!, _nz = null!;
    private int _y, _z, _d2Id, _dzId, _p, _r, _r2, _cr;

    public StayAccessTests(ApiFixture fixture)
    {
        _factory = fixture.Factory;
        _data = new TestData(_factory);
    }

    public async Task InitializeAsync()
    {
        _y = await _data.CreateDepartmentAsync();
        _z = await _data.CreateDepartmentAsync();
        (_d1, _) = await _data.LinkedDoctorAsync(await _data.CreateDepartmentAsync());
        (_d2, _d2Id) = await _data.LinkedDoctorAsync(_y);
        (_d3, _) = await _data.LinkedDoctorAsync(_y);
        (_ny, _) = await _data.LinkedNurseAsync(_y);
        (_dz, _dzId) = await _data.LinkedDoctorAsync(_z);
        (_nz, _) = await _data.LinkedNurseAsync(_z);
        (var patient, _p) = await _data.LinkedPatientAsync();
        _r = await _data.CreateSignedRecordAsync(_d1, _p, "Stay diagnosis signed");
        _r2 = await _data.CreateRecordAsync(_d1, _p, "Stay diagnosis draft");
        var request = await SendAsync(patient, "POST", $"/api/MedicalRecord/{_r}/correction-requests", new { text = "Synthetic correction request" });
        Assert.Equal(HttpStatusCode.Created, request.Status);
        _cr = JsonDocument.Parse(request.Body).RootElement.GetProperty("id").GetInt32();
    }

    public Task DisposeAsync() => _data.RemoveOwnNotificationsAsync();

    private TestUser Caller(string who) => who switch
    {
        "D2" => _d2,
        "D3" => _d3,
        "NY" => _ny,
        "DZ" => _dz,
        "NZ" => _nz,
        _ => throw new ArgumentOutOfRangeException(nameof(who))
    };

    private async Task<(HttpStatusCode Status, string Body)> SendAsync(TestUser caller, string method, string path, object? body = null)
    {
        using var client = _factory.ClientFor(caller);
        using var request = new HttpRequestMessage(new HttpMethod(method), path);
        if (body != null) request.Content = JsonContent.Create(body, options: TestData.Json);
        using var response = await client.SendAsync(request);
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    private Task<(HttpStatusCode Status, string Body)> GetAsync(TestUser caller, string path) => SendAsync(caller, "GET", path);

    private static string Ids((HttpStatusCode Status, string Body) answer) => answer.Status == HttpStatusCode.OK
        ? string.Join(",", JsonDocument.Parse(answer.Body).RootElement.EnumerateArray().Select(e => e.GetProperty("id").GetInt32()))
        : Shape(answer);

    /// <summary>"200", or a refusal with its body, so an empty 403 shows as one.</summary>
    private static string Shape((HttpStatusCode Status, string Body) answer) =>
        answer.Status == HttpStatusCode.OK ? "200" : $"{(int)answer.Status} '{answer.Body}'";

    /// <summary>What the caller gets from each query that asks for the care team: both lists, the filter, a record and its history.</summary>
    private async Task<string[]> AnswersAsync(TestUser caller) => new[]
    {
        "list " + Ids(await GetAsync(caller, "/api/MedicalRecord")),
        "of the patient " + Ids(await GetAsync(caller, $"/api/MedicalRecord?patientId={_p}")),
        "correction requests " + Ids(await GetAsync(caller, "/api/MedicalRecord/correction-requests")),
        "signed " + Shape(await GetAsync(caller, $"/api/MedicalRecord/{_r}")),
        "draft " + Shape(await GetAsync(caller, $"/api/MedicalRecord/{_r2}")),
        "history " + Shape(await GetAsync(caller, $"/api/MedicalRecord/{_r2}/history"))
    };

    private string[] InTheTeam(bool doctor) => new[]
    {
        $"list {_r2},{_r}", $"of the patient {_r2},{_r}", "correction requests " + (doctor ? $"{_cr}" : "403 ''"), "signed 200", "draft 200", "history 200"
    };

    // A nurse sees no correction requests, in the team or outside it (Q-167).
    private static string[] Outside(bool doctor) => new[]
    {
        "list ", "of the patient ", "correction requests " + (doctor ? "" : "403 ''"), "signed 403 ''", "draft 403 ''", "history 403 ''"
    };

    private async Task CancelAsync(TestUser doctor, int stay) =>
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(doctor, "POST", $"/api/Admission/{stay}/cancel")).Status); // rule 18

    [Theory]
    [InlineData("D2", "open")]
    [InlineData("D3", "open")]
    [InlineData("NY", "open")]
    [InlineData("D2", "discharged")]
    [InlineData("D3", "discharged")]
    [InlineData("NY", "discharged")]
    [Trait("Risk", "R-158")]
    [Trait("Risk", "R-107")]
    [Trait("Scenario", "F-22.5")]
    public async Task Team_ListRecordHistoryAndCorrectionRequestsAgree(string who, string stay)
    {
        var caller = Caller(who);
        var isDoctor = who != "NY";
        Assert.Equal(Outside(isDoctor), await AnswersAsync(caller)); // before the admission (rule 4)

        if (stay == "open") await _data.AdmitAsync(_d2, _p, _y, _d2Id);
        else await _data.DischargedStayAsync(_d2, _p, _y, _d2Id);

        Assert.Equal(InTheTeam(isDoctor), await AnswersAsync(caller));
    }

    [Theory]
    [InlineData("nothing else", false)]
    [InlineData("an earlier discharged stay", true)]
    [InlineData("a booked visit", true)]
    [Trait("Risk", "R-158")]
    [Trait("Risk", "R-163")]
    [Trait("Scenario", "F-22.5")]
    public async Task Cancel_EndsTheAccessItGave_AnotherLinkKeepsIt(string otherLink, bool keeps)
    {
        if (otherLink == "an earlier discharged stay") await _data.DischargedStayAsync(_d2, _p, _y, _d2Id);
        if (otherLink == "a booked visit") await _data.CreateAppointmentAsync(_p, _d2Id, daysAhead: 21);
        var stay = await _data.AdmitAsync(_d2, _p, _y, _d2Id);
        Assert.Equal(InTheTeam(doctor: true), await AnswersAsync(_d3)); // the stay gives it (rule 4)

        await CancelAsync(_d3, stay);

        // The responsible doctor, a colleague and the nurse alike.
        Assert.Equal(keeps ? InTheTeam(doctor: true) : Outside(doctor: true), await AnswersAsync(_d2));
        Assert.Equal(keeps ? InTheTeam(doctor: true) : Outside(doctor: true), await AnswersAsync(_d3));
        Assert.Equal(keeps ? InTheTeam(doctor: false) : Outside(doctor: false), await AnswersAsync(_ny));
    }

    [Theory]
    [InlineData("DZ")]
    [InlineData("NZ")]
    [Trait("Risk", "R-158")]
    [Trait("Risk", "R-111")]
    [Trait("Scenario", "F-22.5")]
    public async Task OutsideTheStay_ListLeavesOut_EverythingElseIsTheEmpty403OfAnUnknownId(string who)
    {
        var caller = Caller(who);
        await _data.AdmitAsync(_d2, _p, _y, _d2Id);
        var before = await StateAsync();
        // Only a doctor signs, so a nurse's 403 there would be her role's, not the team's (rule 21 b); she deletes drafts (Q-158).
        var calls = new List<(string Method, string Path, object? Body)>
        {
            ("GET", "", null), ("GET", "/history", null),
            ("PUT", "", new { revision = 1, diagnosis = "Stay diagnosis draft", pulseBpm = 72 }),
            ("DELETE", "", null), ("POST", "/addenda", new { field = "Notes", text = "Written from outside the stay" })
        };
        if (who == "DZ") calls.Add(("POST", "/sign", new { revision = 1 }));

        var answers = new List<(string Call, HttpStatusCode Status, string Body)>();
        foreach (var (method, path, body) in calls)
            foreach (var id in new[] { _r2, _r, TestData.MissingId })
            {
                var (status, text) = await SendAsync(caller, method, $"/api/MedicalRecord/{id}{path}", body);
                answers.Add(($"{method} {id}{path}", status, text));
            }

        Assert.Equal("", Ids(await GetAsync(caller, "/api/MedicalRecord")));
        Assert.Equal(answers.Select(a => (a.Call, HttpStatusCode.Forbidden, "")).ToArray(), answers.ToArray());
        Assert.Equal(before, await StateAsync());
        // Positive control (rule 4): the same stay gives its own department the list.
        Assert.Equal($"{_r2},{_r}", Ids(await GetAsync(_ny, "/api/MedicalRecord")));
    }

    /// <summary>Both records, the draft's history and their audit trails, as D1 and the administrator see them.</summary>
    private async Task<string[]> StateAsync() => new[]
    {
        (await GetAsync(_d1, $"/api/MedicalRecord/{_r}")).ToString(),
        (await GetAsync(_d1, $"/api/MedicalRecord/{_r2}")).ToString(),
        (await GetAsync(_d1, $"/api/MedicalRecord/{_r2}/history")).ToString(),
        string.Join(",", await _data.AuditActionsAsync("MedicalRecord", _r)),
        string.Join(",", await _data.AuditActionsAsync("MedicalRecord", _r2))
    };

    [Fact]
    [Trait("Risk", "R-158")]
    [Trait("Risk", "R-107")]
    [Trait("Scenario", "F-22.6")]
    public async Task Transfer_NewDepartmentReads_OldKeepsReading_UntilTheStayIsCancelled()
    {
        var stay = await _data.AdmitAsync(_d2, _p, _y, _d2Id);
        Assert.Equal(Outside(doctor: true), await AnswersAsync(_dz)); // before the transfer (rule 4)
        Assert.Equal(Outside(doctor: false), await AnswersAsync(_nz));

        await _data.TransferAsync(_d2, stay, _z, _dzId);

        string[] staff = ["DZ", "NZ", "D2", "D3", "NY"];
        Assert.Equal(staff.Select(who => $"{who}: {string.Join("; ", InTheTeam(who[0] == 'D'))}"), await AnswersOfAsync(staff));
        await CancelAsync(_dz, stay);
        Assert.Equal(staff.Select(who => $"{who}: {string.Join("; ", Outside(who[0] == 'D'))}"), await AnswersOfAsync(staff));
    }

    [Theory]
    [InlineData("nothing else", false)]
    [InlineData("a change of doctor in Z", false)]
    [InlineData("a booked visit in Z", true)]
    [InlineData("an earlier discharged stay in Z", true)]
    [InlineData("the same stay was in Z before", true)]
    [Trait("Risk", "R-158")]
    [Trait("Risk", "R-163")]
    [Trait("Scenario", "F-22.16")]
    public async Task CorrectTransfer_EndsTheWrongDepartmentsAccess_AnotherLinkKeepsIt(string also, bool keeps)
    {
        var (dz2, dz2Id) = await _data.LinkedDoctorAsync(_z);
        if (also == "a booked visit in Z") await _data.CreateAppointmentAsync(_p, _dzId, daysAhead: 21);
        if (also == "an earlier discharged stay in Z") await _data.DischargedStayAsync(_dz, _p, _z, _dzId);
        var inZBefore = also == "the same stay was in Z before";
        var stay = inZBefore ? await _data.AdmitAsync(_dz, _p, _z, _dzId) : await _data.AdmitAsync(_d2, _p, _y, _d2Id);
        if (inZBefore) await _data.TransferAsync(_dz, stay, _y, _d2Id);
        await _data.TransferAsync(_d2, stay, _z, _dzId); // the wrong one
        if (also == "a change of doctor in Z")
            await _data.ChangeResponsibleDoctorAsync(_dz, stay, dz2Id);
        string[] wrong = ["DZ", "NZ"], right = ["D2", "D3", "NY"];
        Assert.Equal(Lines(wrong, InTheTeam), await AnswersOfAsync(wrong)); // before the correction (rule 4)
        Assert.Equal(InTheTeam(doctor: true), await AnswersAsync(dz2));

        await _data.CorrectTransferAsync(stay, _z);

        Assert.Equal(Lines(wrong, keeps ? InTheTeam : Outside), await AnswersOfAsync(wrong));
        Assert.Equal(keeps ? InTheTeam(doctor: true) : Outside(doctor: true), await AnswersAsync(dz2));
        Assert.Equal(Lines(right, InTheTeam), await AnswersOfAsync(right)); // the right department loses nothing
    }

    private static string[] Lines(string[] staff, Func<bool, string[]> answers) =>
        staff.Select(who => $"{who}: {string.Join("; ", answers(who[0] == 'D'))}").ToArray();

    [Fact]
    [Trait("Risk", "R-158")]
    [Trait("Risk", "R-168")]
    [Trait("Scenario", "F-22.23")]
    public async Task LateTransfer_NewDepartmentReads_OldKeepsReading()
    {
        var stay = await _data.DischargedStayAsync(_d2, _p, _y, _d2Id);
        string[] chosen = ["DZ", "NZ"];
        Assert.Equal(Lines(chosen, Outside), await AnswersOfAsync(chosen)); // before the entry (rule 4)

        await _data.TransferAsync(_d2, stay, _z, _dzId, DateTime.UtcNow.AddHours(-2));

        string[] staff = ["DZ", "NZ", "D2", "D3", "NY"];
        Assert.Equal(Lines(staff, InTheTeam), await AnswersOfAsync(staff));
    }

    [Fact]
    [Trait("Risk", "R-168")]
    [Trait("Risk", "R-163")]
    [Trait("Scenario", "F-22.23")]
    public async Task LateTransfer_ByADoctorOfTheTargetDepartment_Gets403_AndNoAccess()
    {
        var stay = await _data.DischargedStayAsync(_d2, _p, _y, _d2Id);
        var body = new { departmentId = _z, responsibleDoctorId = _dzId, transferredAt = DateTime.UtcNow.AddHours(-2) };
        var before = await GetAsync(_d2, $"/api/Admission/{stay}");

        var (status, answer) = await SendAsync(_dz, "POST", $"/api/Admission/{stay}/transfer", body);

        Assert.Equal(HttpStatusCode.Forbidden, status);
        ErrorBody.AssertDetail(JsonDocument.Parse(answer).RootElement, "Only a doctor of the patient's current department can transfer the patient");
        Assert.Equal(before, await GetAsync(_d2, $"/api/Admission/{stay}"));
        Assert.Equal(new[] { "Admission.Discharged", "Admission.Created" }, await _data.AuditActionsAsync("Admission", stay));
        string[] target = ["DZ", "NZ"];
        Assert.Equal(Lines(target, Outside), await AnswersOfAsync(target));
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(_d2, "POST", $"/api/Admission/{stay}/transfer", body)).Status); // rule 4
    }

    [Theory]
    [InlineData(false)] // Y to the wrong department, where Z is right
    [InlineData(true)] // Y to the wrong department to Z, where the middle never happened
    [Trait("Risk", "R-158")]
    [Trait("Scenario", "F-22.23")]
    [Trait("Scenario", "F-22.16")]
    public async Task LateTransfer_AfterCorrections_RightDepartmentIn_WrongOneOut(bool wrongMiddle)
    {
        var wrong = await _data.CreateDepartmentAsync();
        var (wrongDoctor, wrongDoctorId) = await _data.LinkedDoctorAsync(wrong);
        var (wrongNurse, _) = await _data.LinkedNurseAsync(wrong);
        var stay = await _data.AdmitAsync(_d2, _p, _y, _d2Id, DateTime.UtcNow.AddHours(-3));
        await _data.TransferAsync(_d2, stay, wrong, wrongDoctorId);
        if (wrongMiddle) await _data.TransferAsync(wrongDoctor, stay, _z, _dzId);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(wrongMiddle ? _dz : wrongDoctor, "POST", $"/api/Admission/{stay}/discharge", new { })).Status); // rule 18
        Assert.Equal(InTheTeam(doctor: true), await AnswersAsync(wrongDoctor)); // before the corrections (rule 4)
        if (wrongMiddle) await _data.CorrectTransferAsync(stay, _z);
        await _data.CorrectTransferAsync(stay, wrong);
        Assert.Equal(Outside(doctor: true), await AnswersAsync(_dz));
        var movedAt = DateTime.UtcNow.AddHours(-2);

        await _data.TransferAsync(_d2, stay, _z, _dzId, movedAt);

        string[] right = ["DZ", "NZ", "D2", "D3", "NY"];
        Assert.Equal(Lines(right, InTheTeam), await AnswersOfAsync(right));
        Assert.Equal(Outside(doctor: true), await AnswersAsync(wrongDoctor));
        Assert.Equal(Outside(doctor: false), await AnswersAsync(wrongNurse));
        var transfer = Assert.Single(JsonDocument.Parse((await GetAsync(_d2, $"/api/Admission/{stay}")).Body).RootElement.GetProperty("transfers").EnumerateArray());
        Assert.Equal((_y, _z), (transfer.GetProperty("fromDepartmentId").GetInt32(), transfer.GetProperty("toDepartmentId").GetInt32()));
    }

    /// <summary>What each of the staff gets, one line per person.</summary>
    private async Task<IReadOnlyList<string>> AnswersOfAsync(string[] staff)
    {
        var answers = new List<string>();
        foreach (var who in staff) answers.Add($"{who}: {string.Join("; ", await AnswersAsync(Caller(who)))}");
        return answers;
    }

    [Fact]
    [Trait("Risk", "R-158")]
    [Trait("Risk", "R-110")]
    [Trait("Scenario", "F-22.5")]
    public async Task ResponsibleDoctorWhoMoved_KeepsTheAccess_TheirNewDepartmentGetsNone_UntilTheStayIsCancelled()
    {
        var stay = await _data.AdmitAsync(_d2, _p, _y, _d2Id);
        using var admin = _data.Admin;
        var current = await admin.GetFromJsonAsync<JsonElement>($"/api/Doctor/{_d2Id}", TestData.Json);
        using var moved = await admin.PutAsJsonAsync($"/api/Doctor/{_d2Id}", new
        {
            firstName = current.GetProperty("firstName").GetString(),
            lastName = current.GetProperty("lastName").GetString(),
            departmentId = _z,
            serviceIds = Array.Empty<int>(),
            email = current.GetProperty("email").GetString(),
            employeeNumber = current.GetProperty("employeeNumber").GetString()
        }, TestData.Json);
        Assert.Equal(HttpStatusCode.OK, moved.StatusCode); // rule 18

        var responsible = await AnswersAsync(_d2);
        var oldDepartment = await AnswersAsync(_d3);
        var newDepartment = await AnswersAsync(_dz);
        await CancelAsync(_d3, stay);

        Assert.Equal(InTheTeam(doctor: true), responsible);
        Assert.Equal(InTheTeam(doctor: true), oldDepartment);
        Assert.Equal(Outside(doctor: true), newDepartment);
        Assert.Equal(Outside(doctor: true), await AnswersAsync(_d2));
    }

    [Fact]
    [Trait("Risk", "R-158")]
    [Trait("Risk", "R-144")]
    [Trait("Scenario", "F-22.5")]
    public async Task DraftOfAVisitElsewhere_ADoctorOfTheStayEditsIt_ANurseOfTheStayIsRefusedWithTheReason()
    {
        await _data.AdmitAsync(_d2, _p, _y, _d2Id);
        var body = new { revision = 1, diagnosis = "Stay diagnosis draft", pulseBpm = 72 };

        // The nurse reads the draft, but writes only the records of visits in her own department (Q-159).
        var before = await StateAsync();
        var nurse = await SendAsync(_ny, "PUT", $"/api/MedicalRecord/{_r2}", body);
        var afterNurse = await StateAsync();
        var doctor = await SendAsync(_d3, "PUT", $"/api/MedicalRecord/{_r2}", body);

        Assert.Equal((HttpStatusCode.Forbidden, HttpStatusCode.OK), (nurse.Status, doctor.Status));
        ErrorBody.AssertDetail(JsonDocument.Parse(nurse.Body).RootElement, "A nurse can write only records of visits in her department");
        Assert.Equal(before, afterNurse); // content, history and audit (rule 5)
        var saved = JsonDocument.Parse(doctor.Body).RootElement;
        Assert.Equal((2, 72), (saved.GetProperty("revision").GetInt32(), saved.GetProperty("pulseBpm").GetInt32()));
    }
}
