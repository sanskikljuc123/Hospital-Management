using System.Collections.Immutable;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FsCheck;
using TestData = HospitalManagement.ApiTests.Infrastructure.TestData;
using FsCheck.Fluent;
using HospitalManagement.ApiTests.Infrastructure;

namespace HospitalManagement.ApiTests.PropertyBased;

/// <summary>
/// Property tests of the record endpoints over HTTP (R-107, R-111; TEST_STRATEGY §4, Property tests): the list, the
/// record and its history never disagree about who sees a record (P3), and an outsider's call on an existing record is
/// answered exactly as on an unknown id and changes nothing (P7). The empty 403 and the bodies exist only in the
/// controller, so these run against the API.
/// </summary>
[Collection(ApiCollection.Name)]
[Trait("Category", "Security")]
[Trait("Category", "Property")]
public class RecordAnswerPropertyTests : IAsyncLifetime
{
    private const string EmptyForbidden = "403 empty";

    private readonly ApiFactory _factory;
    private readonly List<TestData> _worlds = new();
    private TestData _data;

    public RecordAnswerPropertyTests(ApiFixture fixture)
    {
        _factory = fixture.Factory;
        _data = NewWorld();
    }

    /// <summary>
    /// A TestData of its own for each generated world: TestData backdates a visit by 60 days after booking it 30 + n days
    /// ahead, so one instance gives at most 30 started visits.
    /// </summary>
    private TestData NewWorld()
    {
        var data = new TestData(_factory);
        _worlds.Add(data);
        return data;
    }

    public Task InitializeAsync() => Task.CompletedTask;

    // TEST_STRATEGY §8, rule 4: removes the outbox notifications of the patients every world created.
    public async Task DisposeAsync()
    {
        foreach (var world in _worlds) await world.RemoveOwnNotificationsAsync();
    }

    public enum Author { DoctorX, DoctorY }

    public enum State { Draft, SignedRecord, DeletedDraft }

    public sealed record RecordSpec(int Patient, Author Author, State State)
    {
        public override string ToString() => $"P{Patient}/{Author}/{State}";
    }

    public sealed record ListCase(int Patients, ImmutableArray<RecordSpec> Records)
    {
        public override string ToString() => $"{Patients} patients, records: {string.Join(", ", Records)}";
    }

    /// <summary>One answer of the API about one record, as its caller sees it.</summary>
    public sealed record Answer(bool Listed, string ById, string History)
    {
        // Short, so xUnit prints it whole in a collection difference (rule 19): "listed 200/200".
        public override string ToString() => $"{(Listed ? "listed" : "unlisted")} {ById}/{History}";
    }

    // The only answers the requirement allows (Q-140, Q-135, F-17.4, F-17.6, F-17.12): the team sees a record in the list,
    // by id and its history; a deleted draft only in its history; outside the team nothing, as for an unknown id.
    private static readonly Answer InTheTeam = new(true, "200", "200");
    private static readonly Answer DeletedForTheTeam = new(false, "404", "200");
    private static readonly Answer OutsideTheTeam = new(false, EmptyForbidden, EmptyForbidden);
    // A holder of an emergency access to the patient (Q-170): by id and history as the team, never in the list without a
    // patient, which shows the team only.
    private static readonly Answer UnderEmergencyAccess = new(false, "200", "200");

    private static Arbitrary<ListCase> ListCases() => Arb.From(
        from patients in Gen.Choose(2, 3)
        from records in Gen.NonEmptyListOf(
            from patient in Gen.Choose(1, patients - 1)
            from author in Gen.Elements(Enum.GetValues<Author>())
            from state in Gen.Elements(Enum.GetValues<State>())
            select new RecordSpec(patient, author, state))
            // Patient 0 has only doctor X's records, one of each state, so every allowed answer appears (R-113): department
            // Y is outside their team. The random records are on the other patients, at least one, so the holder of the
            // emergency access to patient 0 also meets a record outside it in every case.
        select new ListCase(patients, Enum.GetValues<State>().Select(s => new RecordSpec(0, Author.DoctorX, s))
            .Concat(records.Take(3)).ToImmutableArray()));

    [Fact]
    [Trait("Risk", "R-107")]
    [Trait("Risk", "R-111")]
    [Trait("Risk", "R-113")]
    [Trait("Scenario", "F-17.4")]
    [Trait("Scenario", "F-17.6")]
    [Trait("Scenario", "F-17.12")]
    [Trait("Risk", "R-153")]
    [Trait("Scenario", "F-21.3")]
    [Trait("Risk", "R-158")]
    [Trait("Scenario", "F-22.5")]
    public void RecordEndpoints_GeneratedWorlds_ListByIdAndHistoryGiveTheSameAnswer()
    {
        PropertyRun.Check("P3 list, record and history agree", 8, ListCases(), async c =>
        {
            _data = NewWorld();
            var x = await _data.CreateDepartmentAsync();
            var y = await _data.CreateDepartmentAsync();
            var (doctorX, _) = await _data.LinkedDoctorAsync(x);
            var (doctorY, _) = await _data.LinkedDoctorAsync(y);
            var (nurseX, _) = await _data.LinkedNurseAsync(x);
            var (nurseY, _) = await _data.LinkedNurseAsync(y);
            var patients = new int[c.Patients];
            for (var i = 0; i < patients.Length; i++) patients[i] = await _data.CreatePatientAsync();
            var records = new List<(RecordSpec Spec, int Id)>();
            foreach (var spec in c.Records)
                records.Add((spec, await CreateAsync(spec.Author == Author.DoctorX ? doctorX : doctorY, patients[spec.Patient], spec.State)));

            // A doctor of a third department holds an emergency access to patient 0 only (Q-170).
            var (holder, _) = await _data.LinkedDoctorAsync(await _data.CreateDepartmentAsync());
            await _data.GrantEmergencyAccessAsync(holder, patients[0]);

            async Task<List<(string Who, Answer Answer)>> AnswersAsync(params (string Name, TestUser Caller)[] callers)
            {
                var answers = new List<(string Who, Answer Answer)>();
                foreach (var (name, caller) in callers)
                {
                    var listed = await ListedAsync(caller);
                    foreach (var (spec, id) in records)
                        answers.Add(($"{name} on {spec}#{id}", new Answer(listed.Contains(id),
                            Shape(await CallAsync(caller, "GET", id)), Shape(await CallAsync(caller, "history", id)))));
                }
                return answers;
            }
            // Patient 0 is admitted to a department none of whose staff ever saw them: only the stay puts them in its team (Q-177).
            var ward = await _data.CreateDepartmentAsync();
            var (wardDoctor, wardDoctorId) = await _data.LinkedDoctorAsync(ward);
            var (wardNurse, _) = await _data.LinkedNurseAsync(ward);
            await _data.AdmitAsync(wardDoctor, patients[0], ward, wardDoctorId);

            var answers = await AnswersAsync(("DoctorX", doctorX), ("DoctorY", doctorY), ("NurseX", nurseX), ("NurseY", nurseY));
            var holderAnswers = await AnswersAsync(("Holder", holder));

            var allowed = new[] { InTheTeam, DeletedForTheTeam, OutsideTheTeam };
            Assert.Equal(Array.Empty<string>(),
                answers.Where(a => !allowed.Contains(a.Answer)).Select(a => $"{a.Answer} for {a.Who}").ToArray());
            // Every allowed answer was given at least once, so none of them holds by an empty world (rule 4, R-113).
            Assert.Equal(allowed, allowed.Where(shape => answers.Any(a => a.Answer == shape)).ToArray());
            var holderAllowed = new[] { UnderEmergencyAccess, DeletedForTheTeam, OutsideTheTeam };
            Assert.Equal(Array.Empty<string>(),
                holderAnswers.Where(a => !holderAllowed.Contains(a.Answer)).Select(a => $"{a.Answer} for {a.Who}").ToArray());
            Assert.Equal(holderAllowed, holderAllowed.Where(shape => holderAnswers.Any(a => a.Answer == shape)).ToArray());
            // The ward's exact answers. Patient 0 has one record of each state, in this order, a deleted draft only by its
            // history; the records of the other patients are nobody's of the ward.
            var wardAnswers = await AnswersAsync(("WardDoctor", wardDoctor), ("WardNurse", wardNurse));
            var ofPatient0 = wardAnswers.Where(a => a.Who.Contains(" on P0/", StringComparison.Ordinal)).ToArray();
            Assert.Equal(new[]
            {
                ($"WardDoctor on {records[0].Spec}#{records[0].Id}", InTheTeam), ($"WardDoctor on {records[1].Spec}#{records[1].Id}", InTheTeam),
                ($"WardDoctor on {records[2].Spec}#{records[2].Id}", DeletedForTheTeam),
                ($"WardNurse on {records[0].Spec}#{records[0].Id}", InTheTeam), ($"WardNurse on {records[1].Spec}#{records[1].Id}", InTheTeam),
                ($"WardNurse on {records[2].Spec}#{records[2].Id}", DeletedForTheTeam)
            }, ofPatient0);
            Assert.Equal(Array.Empty<string>(),
                wardAnswers.Except(ofPatient0).Where(a => a.Answer != OutsideTheTeam).Select(a => $"{a.Answer} for {a.Who}").ToArray());
        });
    }

    public enum OutsiderKind
    {
        DoctorInOtherDepartment,
        NurseInOtherDepartment,
        DoctorWithoutDepartment,
        DoctorWhoseBookingWasCancelled,
        NurseWhoseAssignmentEndedEarly,
        DoctorWhoseAdmissionWasCancelled,
        /// <summary>Was assigned to the department the patient was discharged from; the stay still counts for its staff.</summary>
        NurseWhoseAssignmentToTheStayEndedEarly,
        /// <summary>Outside the team with an active emergency access to the patient: it reads, and writes nothing (R-151).</summary>
        DoctorHoldingEmergencyAccess,
        NurseHoldingEmergencyAccess
    }

    /// <summary>The body of a write, generated: a revision that is current or not, and the draft's text or another.</summary>
    public sealed record OutsiderCase(int Revision, string? Diagnosis)
    {
        public override string ToString() => $"revision {Revision}, diagnosis {(Diagnosis is null ? "as the draft" : $"'{Diagnosis}'")}";
    }

    private static Arbitrary<OutsiderCase> OutsiderCases() => Arb.From(
        from revision in Gen.Elements(1, 2, 99)
        from length in Gen.Choose(0, 40)
        from same in Gen.Elements(true, false)
        from letters in Gen.ArrayOf(Gen.Elements("abcdefghij klmnop".ToCharArray()), length)
        select new OutsiderCase(revision, same ? null : "Synthetic " + new string(letters)));

    /// <summary>
    /// Every kind of outsider, in every case (R-113). Sign and delete are for doctors only (F-17.11): a nurse is refused
    /// there by her role before the care team is asked, so only doctors probe the team's refusal (rule 21 b). A holder of
    /// an emergency access reads the record (Q-170), so the holders are outsiders only for the writes (R-151).
    /// </summary>
    private static OutsiderKind[] KindsFor(string endpoint) => endpoint switch
    {
        "sign" or "DELETE" => new[]
        {
            OutsiderKind.DoctorInOtherDepartment, OutsiderKind.DoctorWithoutDepartment, OutsiderKind.DoctorWhoseBookingWasCancelled,
            OutsiderKind.DoctorWhoseAdmissionWasCancelled, OutsiderKind.DoctorHoldingEmergencyAccess
        },
        "GET" or "history" => Enum.GetValues<OutsiderKind>()
            .Where(k => k is not (OutsiderKind.DoctorHoldingEmergencyAccess or OutsiderKind.NurseHoldingEmergencyAccess)).ToArray(),
        _ => Enum.GetValues<OutsiderKind>()
    };

    [Theory]
    [InlineData("GET")]
    [InlineData("history")]
    [InlineData("PUT")]
    [InlineData("sign")]
    [InlineData("DELETE")]
    [InlineData("addendum")]
    [Trait("Risk", "R-111")]
    [Trait("Risk", "R-107")]
    [Trait("Risk", "R-113")]
    [Trait("Scenario", "F-17.6")]
    [Trait("Scenario", "F-17.11")]
    [Trait("Scenario", "F-17.12")]
    [Trait("Risk", "R-145")]
    [Trait("Scenario", "F-20.3")]
    [Trait("Risk", "R-151")]
    [Trait("Scenario", "F-21.4")]
    [Trait("Risk", "R-158")]
    [Trait("Scenario", "F-22.5")]
    public void OutsiderCall_GeneratedOutsidersAndBodies_SameEmpty403AsUnknownId_AndNothingChanges(string endpoint)
    {
        var x = Run(() => _data.CreateDepartmentAsync());
        var (author, _) = Run(() => _data.LinkedDoctorAsync(x));
        var patient = Run(() => _data.CreatePatientAsync());
        var draft = Run(() => CreateAsync(author, patient, State.Draft));
        var signed = Run(() => CreateAsync(author, patient, State.SignedRecord));
        var deleted = Run(() => CreateAsync(author, patient, State.DeletedDraft));
        var ward = Run(() => _data.CreateDepartmentAsync());
        var (wardDoctor, wardDoctorId) = Run(() => _data.LinkedDoctorAsync(ward));
        Run(() => _data.DischargedStayAsync(wardDoctor, patient, ward, wardDoctorId));
        var targets = new[] { ("draft", draft), ("signed", signed), ("deleted draft", deleted), ("unknown id", TestData.MissingId) };

        PropertyRun.Check($"P7 {endpoint}", 4, OutsiderCases(), async c =>
        {
            // The records exist and their author reaches them: a refusal below is the team's, not an empty world (rule 4).
            Assert.Equal("200", Shape(await CallAsync(author, "GET", draft)));
            Assert.Equal("200", Shape(await CallAsync(wardDoctor, "GET", draft))); // through the stay
            var before = await StateAsync(author, draft, signed, deleted);

            var answers = new List<string>();
            foreach (var kind in KindsFor(endpoint))
            {
                var outsider = await OutsiderAsync(kind, x, ward, patient);
                foreach (var (name, id) in targets)
                    answers.Add($"{kind} on {name}: {Shape(await CallAsync(outsider, endpoint, id, c.Revision, c.Diagnosis))}");
            }

            Assert.Equal(KindsFor(endpoint).SelectMany(kind => targets.Select(t => $"{kind} on {t.Item1}: {EmptyForbidden}")).ToArray(),
                answers.ToArray());
            Assert.Equal(before, await StateAsync(author, draft, signed, deleted));
        });
    }

    private static T Run<T>(Func<Task<T>> work) => Task.Run(work).GetAwaiter().GetResult();

    /// <summary>A staff member outside the patient's team, made the way the kind says.</summary>
    private async Task<TestUser> OutsiderAsync(OutsiderKind kind, int departmentX, int ward, int patient)
    {
        switch (kind)
        {
            case OutsiderKind.DoctorInOtherDepartment:
                return (await _data.LinkedDoctorAsync(await _data.CreateDepartmentAsync())).User;
            case OutsiderKind.NurseInOtherDepartment:
                return (await _data.LinkedNurseAsync(await _data.CreateDepartmentAsync())).User;
            case OutsiderKind.DoctorWithoutDepartment:
                return (await _data.LinkedDoctorAsync()).User;
            case OutsiderKind.DoctorWhoseBookingWasCancelled:
                var (doctor, doctorId) = await _data.LinkedDoctorAsync();
                await CancelAsync(await _data.CreateAppointmentAsync(patient, doctorId, daysAhead: 200 + Interlocked.Increment(ref _days)));
                return doctor;
            case OutsiderKind.DoctorWhoseAdmissionWasCancelled:
                var department = await _data.CreateDepartmentAsync();
                var (admitter, admitterId) = await _data.LinkedDoctorAsync(department);
                await CancelStayAsync(admitter, await _data.AdmitAsync(admitter, patient, department, admitterId));
                return admitter;
            case OutsiderKind.NurseWhoseAssignmentToTheStayEndedEarly:
                var (wardNurse, wardNurseId) = await _data.LinkedNurseAsync(await _data.CreateDepartmentAsync());
                await AssignAndEndEarlyAsync(wardNurseId, ward);
                return wardNurse;
            case OutsiderKind.DoctorHoldingEmergencyAccess:
                var (holder, _) = await _data.LinkedDoctorAsync(await _data.CreateDepartmentAsync());
                await _data.GrantEmergencyAccessAsync(holder, patient);
                return holder;
            case OutsiderKind.NurseHoldingEmergencyAccess:
                var (holderNurse, _) = await _data.LinkedNurseAsync(await _data.CreateDepartmentAsync());
                await _data.GrantEmergencyAccessAsync(holderNurse, patient);
                return holderNurse;
            default:
                var (nurse, nurseId) = await _data.LinkedNurseAsync(await _data.CreateDepartmentAsync());
                await AssignAndEndEarlyAsync(nurseId, departmentX);
                return nurse;
        }
    }

    private async Task CancelAsync(int appointmentId)
    {
        using var admin = _data.Admin;
        using var cancelled = await admin.PostAsync($"/api/Appointment/{appointmentId}/cancel", null);
        Assert.Equal(HttpStatusCode.OK, cancelled.StatusCode); // rule 18
    }

    private async Task CancelStayAsync(TestUser doctor, int stayId)
    {
        using var client = _factory.ClientFor(doctor);
        using var cancelled = await client.PostAsync($"/api/Admission/{stayId}/cancel", null);
        Assert.Equal(HttpStatusCode.OK, cancelled.StatusCode); // rule 18
    }

    private async Task AssignAndEndEarlyAsync(int nurseId, int departmentId)
    {
        using var admin = _data.Admin;
        using var assigned = await admin.PostAsJsonAsync($"/api/Nurse/{nurseId}/assignment",
            new { departmentId, endsAt = DateTimeOffset.UtcNow.AddDays(2) }, TestData.Json);
        Assert.Equal(HttpStatusCode.Created, assigned.StatusCode); // rule 18
        using var ended = await admin.DeleteAsync($"/api/Nurse/{nurseId}/assignment");
        Assert.Equal(HttpStatusCode.NoContent, ended.StatusCode);
    }

    private int _days;

    private async Task<int> CreateAsync(TestUser author, int patient, State state)
    {
        var id = await _data.CreateRecordAsync(author, patient, "Synthetic property diagnosis");
        if (state == State.SignedRecord) await _data.SignRecordAsync(author, id);
        if (state == State.DeletedDraft) await DeleteAsync(author, id);
        return id;
    }

    private async Task DeleteAsync(TestUser author, int id)
    {
        using var client = _factory.ClientFor(author);
        using var response = await client.DeleteAsync($"/api/MedicalRecord/{id}");
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode); // rule 18
    }

    private async Task<HashSet<int>> ListedAsync(TestUser caller)
    {
        using var client = _factory.ClientFor(caller);
        return (await client.GetFromJsonAsync<JsonElement>("/api/MedicalRecord", TestData.Json))
            .EnumerateArray().Select(r => r.GetProperty("id").GetInt32()).ToHashSet();
    }

    private async Task<(HttpStatusCode Status, string Body)> CallAsync(TestUser caller, string endpoint, int id,
        int revision = 1, string? diagnosis = null)
    {
        using var client = _factory.ClientFor(caller);
        var body = new { revision, diagnosis = diagnosis ?? "Synthetic property diagnosis" };
        using var response = endpoint switch
        {
            "GET" => await client.GetAsync($"/api/MedicalRecord/{id}"),
            "history" => await client.GetAsync($"/api/MedicalRecord/{id}/history"),
            "PUT" => await client.PutAsJsonAsync($"/api/MedicalRecord/{id}", body, TestData.Json),
            "sign" => await client.PostAsJsonAsync($"/api/MedicalRecord/{id}/sign", new { revision }, TestData.Json),
            "DELETE" => await client.DeleteAsync($"/api/MedicalRecord/{id}"),
            "addendum" => await client.PostAsJsonAsync($"/api/MedicalRecord/{id}/addenda",
                new { field = "Notes", text = diagnosis ?? "Synthetic property addendum" }, TestData.Json),
            _ => throw new ArgumentOutOfRangeException(nameof(endpoint))
        };
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    /// <summary>An answer as a short text: "200", "404", or "403 empty" only for a 403 with no body at all.</summary>
    private static string Shape((HttpStatusCode Status, string Body) answer) =>
        answer is (HttpStatusCode.Forbidden, "") ? EmptyForbidden : ((int)answer.Status).ToString(System.Globalization.CultureInfo.InvariantCulture)
            + (answer.Status == HttpStatusCode.Forbidden ? " with a body" : "");

    /// <summary>What the author sees of each record and its history, and the records' audit trails.</summary>
    private async Task<string[]> StateAsync(TestUser author, params int[] ids)
    {
        var state = new List<string>();
        foreach (var id in ids)
        {
            var (status, body) = await CallAsync(author, "GET", id);
            // A refusal's body holds a trace id that differs per request: its status and detail are compared instead.
            state.Add(status == HttpStatusCode.OK ? body : $"{status} {JsonDocument.Parse(body).RootElement.GetProperty("detail").GetString()}");
            state.Add((await CallAsync(author, "history", id)).Body);
            state.Add(string.Join(",", await _data.AuditActionsAsync("MedicalRecord", id)));
        }
        return state.ToArray();
    }
}
