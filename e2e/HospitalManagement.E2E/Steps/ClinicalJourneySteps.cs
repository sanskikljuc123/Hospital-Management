using System.Globalization;
using System.Net;
using System.Text.Json;
using HospitalManagement.E2E.Support;
using Reqnroll;

namespace HospitalManagement.E2E.Steps;

/// <summary>
/// The clinical journey through the deployed API. Every token is a real Keycloak token taken from a browser
/// sign-in (A-001), never a test token. Data is synthetic and created for this scenario (BUSINESS_FLOWS §4).
/// </summary>
[Binding]
public sealed class ClinicalJourneySteps : IDisposable
{
    private readonly BrowserSession _browser;
    private readonly ScenarioAccounts _accounts;
    private readonly ScenarioPatients _patients;
    private readonly Dictionary<string, HospitalApi> _apis = new();
    private HospitalApi? _current;

    private int _patientId, _doctorId, _otherPatientId, _otherRecordId, _otherVisitId, _otherAppointmentId, _recordId, _appointmentId, _otherStayId;
    private HttpStatusCode _lastStatus;
    private string _lastBody = "";

    private static readonly string[] FirstSignInWithLink = ["User.AutoLinked", "User.Login", "User.Provisioned"];

    public ClinicalJourneySteps(BrowserSession browser, ScenarioAccounts accounts, ScenarioPatients patients)
    {
        _browser = browser;
        _accounts = accounts;
        _patients = patients;
    }

    // ---------- Setup through the administrator (BUSINESS_FLOWS F-01, F-02) ----------

    // The account carries the new patient's email, verified by Keycloak, and only the Patient role, so its first sign-in
    // links it to the record (RISK_REGISTER Q-105, F-01.9). Patient emails are unique, so every scenario creates its own
    // account. The admin's view and the audit entry show the link came from the sign-in, not from an earlier step.
    [Given("a new patient's own Keycloak account is linked to their new patient record at its first sign-in")]
    public async Task LinkPatientAtSignIn()
    {
        var admin = await ApiFor(Accounts.Admin);
        var email = $"e2e.patient.{Tag()}@hospital.test";
        var patient = await CreatePatientAsync(admin, email);
        _patients.PatientId = _patientId = patient.Id;
        _patients.PatientName = patient.Name;
        await _accounts.CreatePatientAccountAsync(email);
        await SignedIn(ScenarioAccounts.Patient); // the first sign-in links the account
        // The web application's first request of the session links the account and answers only after the link is
        // saved; a request sent while it runs is not a new sign-in and answers at once. Wait until the browser's
        // requests have been answered (rule 9).
        await _browser.Page.WaitForLoadStateAsync(Microsoft.Playwright.LoadState.NetworkIdle);

        var userName = _accounts.CredentialsFor(ScenarioAccounts.Patient).UserName;
        var (usersStatus, users) = await admin.GetAsync("/api/User");
        Assert.Equal(HttpStatusCode.OK, usersStatus);
        var user = users.EnumerateArray().Single(u => u.GetProperty("userName").GetString() == userName);
        var (auditStatus, audit) = await admin.GetAsync($"/api/AuditLog?entityType=User&entityId={user.GetProperty("id").GetInt32()}");
        Assert.Equal(HttpStatusCode.OK, auditStatus);
        Assert.Equal(_patientId, user.GetProperty("patientId").GetInt32());
        // One sign-in, one link. The browser's first requests run at the same time: one records the sign-in while another
        // may already link the account, so the order of these entries is not fixed.
        Assert.Equal(FirstSignInWithLink,
            audit.EnumerateArray().Select(entry => entry.GetProperty("action").GetString()).Order(StringComparer.Ordinal));
    }

    // A temporary Doctor account of its own, so the scenario never moves the link of a sample doctor (Q-128, R-072).
    // The profile works in the sample Cardiology department, so the sample nurse of that department is in the care
    // team of the doctor's patients and the General Medicine nurse is not (Q-139, Q-140).
    [Given("the administrator has linked a new doctor's own Keycloak account to a new doctor profile in Cardiology")]
    public async Task LinkDoctor()
    {
        await _accounts.CreateDoctorAccountAsync();
        await SignedIn(ScenarioAccounts.Doctor); // the first API call creates the profile that is linked
        var admin = await ApiFor(Accounts.Admin);
        var (departmentsStatus, departments) = await admin.GetAsync("/api/Department");
        Assert.Equal(HttpStatusCode.OK, departmentsStatus);
        var cardiology = departments.EnumerateArray().Single(d => d.GetProperty("name").GetString() == "Cardiology").GetProperty("id").GetInt32();
        var (status, doctor) = await admin.PostAsync("/api/Doctor",
            new
            {
                firstName = "E2E", lastName = "Doctor " + Tag(), departmentId = cardiology, serviceIds = Array.Empty<int>(),
                // A manual link needs the account's email on the profile (Q-128, R-131).
                email = _accounts.EmailFor(ScenarioAccounts.Doctor), employeeNumber = "E2E-" + Tag(),
            });
        Assert.Equal(HttpStatusCode.Created, status);
        _doctorId = doctor.GetProperty("id").GetInt32();
        _patients.DoctorName = $"E2E {doctor.GetProperty("lastName").GetString()}";
        await LinkAsync(admin, _accounts.CredentialsFor(ScenarioAccounts.Doctor).UserName, new { doctorId = _doctorId });
    }

    // Written by a second temporary doctor on a visit of their own that has just started (RISK_REGISTER Q-131), so the
    // scenario's doctor keeps the present moment free for the linked patient's visit.
    [Given("another patient has a medical record written by another linked doctor")]
    public async Task OtherPatientRecord()
    {
        var admin = await ApiFor(Accounts.Admin);
        _patients.OtherPatientId = _otherPatientId = (await CreatePatientAsync(admin)).Id;
        await _accounts.CreateOtherDoctorAccountAsync();
        var otherDoctor = await ApiFor(ScenarioAccounts.OtherDoctor); // the first API call creates the profile that is linked
        var (doctorStatus, profile) = await admin.PostAsync("/api/Doctor",
            new
            {
                firstName = "E2E", lastName = "Doctor " + Tag(), serviceIds = Array.Empty<int>(),
                email = _accounts.EmailFor(ScenarioAccounts.OtherDoctor), employeeNumber = "E2E-" + Tag(),
            });
        Assert.Equal(HttpStatusCode.Created, doctorStatus);
        var otherDoctorId = profile.GetProperty("id").GetInt32();
        await LinkAsync(admin, _accounts.CredentialsFor(ScenarioAccounts.OtherDoctor).UserName, new { doctorId = otherDoctorId });

        _otherVisitId = await VisitStartingNowAsync(admin, _otherPatientId, otherDoctorId);
        _otherRecordId = (await WriteRecordOnceStartedAsync(otherDoctor,
            new { patientId = _otherPatientId, appointmentId = _otherVisitId, diagnosis = "Another patient's diagnosis" }))
            .GetProperty("id").GetInt32();
    }

    // The other patient owns an appointment, so "only the patient's own appointments" has something to leave out: with
    // none, an API that answered with every appointment would still pass (assertion rule 4). It is a week after the
    // patient's own slot (FutureSlot), so the two bookings never meet at the same doctor.
    [Given("the administrator has booked an appointment for the other patient with that doctor")]
    public async Task OtherPatientAppointment()
    {
        var admin = await ApiFor(Accounts.Admin);
        var (status, appointment) = await admin.PostAsync("/api/Appointment", new
        {
            patientId = _otherPatientId, doctorId = _doctorId, scheduledAt = FutureSlot(daysAhead: 21), durationMinutes = 30,
            reason = "Synthetic check-up"
        });
        Assert.Equal(HttpStatusCode.Created, status);
        _otherAppointmentId = appointment.GetProperty("id").GetInt32();
    }

    // ---------- Who is acting ----------

    [Given("{string} calls the API with the token from their own Keycloak sign-in")]
    public async Task SignedIn(string user) => _current = await ApiFor(user);

    // ---------- Booking (F-03, F-10) ----------

    [When("the patient books an appointment with the linked doctor through POST \\/api\\/Appointment")]
    public async Task Book()
    {
        var (status, appointment) = await _current!.PostAsync("/api/Appointment", new
        {
            patientId = _patientId, doctorId = _doctorId, scheduledAt = FutureSlot(), durationMinutes = 30,
            reason = "Synthetic check-up"
        });
        Assert.Equal(HttpStatusCode.Created, status);
        _appointmentId = appointment.GetProperty("id").GetInt32();
    }

    [Then("GET \\/api\\/Appointment lists the appointment with status {string}")]
    public async Task AppointmentListed(string expectedStatus)
    {
        var (status, list) = await _current!.GetAsync("/api/Appointment");
        Assert.Equal(HttpStatusCode.OK, status);
        var appointment = list.EnumerateArray().Single(a => a.GetProperty("id").GetInt32() == _appointmentId);
        Assert.Equal(expectedStatus, appointment.GetProperty("status").GetString());
    }

    [Then("GET \\/api\\/Appointment?patientId= with the other patient's id still returns only the patient's own appointments")]
    public async Task OnlyOwnAppointments()
    {
        var (status, list) = await _current!.GetAsync($"/api/Appointment?patientId={_otherPatientId}");
        Assert.Equal(HttpStatusCode.OK, status);
        // The patient's own appointment must be there: the filter was overridden, not obeyed. The other patient's
        // appointment (Background) must not: an API that answered with every appointment fails here.
        Assert.Contains(list.EnumerateArray(), a => a.GetProperty("id").GetInt32() == _appointmentId);
        Assert.DoesNotContain(list.EnumerateArray(), a => a.GetProperty("id").GetInt32() == _otherAppointmentId);
        Assert.DoesNotContain(list.EnumerateArray(), a => a.GetProperty("id").GetInt32() == _otherVisitId);
        Assert.All(list.EnumerateArray(), a => Assert.Equal(_patientId, a.GetProperty("patientId").GetInt32()));
        // Positive control (rule 4): the same query as the administrator finds the other patient's two appointments, the
        // visit of their record and the booking.
        Assert.Equal(OtherPatientsAppointments(), (await AppointmentIdsAsAdminAsync(_otherPatientId)).Order().ToArray());
    }

    [When("the patient tries to book an appointment for the other patient through POST \\/api\\/Appointment")]
    public async Task BookForOther() =>
        (_lastStatus, _lastBody) = await _current!.PostTextAsync("/api/Appointment", new
        {
            patientId = _otherPatientId, doctorId = _doctorId, scheduledAt = FutureSlot(), durationMinutes = 30
        });

    // Refused by the ownership check, which answers with an empty body (R-017); a 403 with a JSON problem would come
    // from another check (assertion rule 21).
    [Then("the API refuses it with 403")]
    public void Refused()
    {
        Assert.Equal(HttpStatusCode.Forbidden, _lastStatus);
        Assert.Empty(_lastBody);
    }

    // Rule 5: the refused booking stored nothing. The two appointments are the Background's (the visit of the other
    // patient's record and their booking), which shows that the query finds the other patient's appointments (positive
    // control).
    [Then("GET \\/api\\/Appointment?patientId= as the administrator still lists only the other patient's own appointments")]
    public async Task NothingBookedForOther() =>
        Assert.Equal(OtherPatientsAppointments(), (await AppointmentIdsAsAdminAsync(_otherPatientId)).Order().ToArray());

    private int[] OtherPatientsAppointments() => new[] { _otherVisitId, _otherAppointmentId }.Order().ToArray();

    // ---------- Medical records (F-08, F-09) ----------

    [When("the doctor records the diagnosis {string} for the linked patient through POST \\/api\\/MedicalRecord")]
    [Given("the doctor has recorded the diagnosis {string} for the linked patient through POST \\/api\\/MedicalRecord")]
    public async Task RecordDiagnosis(string diagnosis)
    {
        // Every record documents a visit that has started (Q-131, F-08.4): the administrator books one that starts now.
        var visit = await VisitStartingNowAsync(await ApiFor(Accounts.Admin), _patientId, _doctorId);
        var record = await WriteRecordOnceStartedAsync(_current!, new { patientId = _patientId, appointmentId = visit, diagnosis });
        Assert.Equal("Draft", record.GetProperty("status").GetString());
        _recordId = record.GetProperty("id").GetInt32();
    }

    // A patient sees only signed records (R-101): the doctor of the visit signs the revision they wrote (Q-136).
    [When("the doctor signs the record through POST \\/api\\/MedicalRecord\\/:id\\/sign")]
    [Given("the doctor has signed the record through POST \\/api\\/MedicalRecord\\/:id\\/sign")]
    public async Task Sign()
    {
        var (status, record) = await _current!.PostAsync($"/api/MedicalRecord/{_recordId}/sign", new { revision = 1 });
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(("Signed", _doctorId), (record.GetProperty("status").GetString(), record.GetProperty("signedByDoctorId").GetInt32()));
    }

    // A patient lists only signed records (R-101): signed, the other patient's record is one that a list without the
    // patient filter would send to the patient's browser (UI-SEC-04).
    [Given("the other doctor has signed the other patient's record")]
    public async Task OtherRecordSigned()
    {
        var (status, record) = await (await ApiFor(ScenarioAccounts.OtherDoctor))
            .PostAsync($"/api/MedicalRecord/{_otherRecordId}/sign", new { revision = 1 });
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(("Signed", _otherPatientId), (record.GetProperty("status").GetString(), record.GetProperty("patientId").GetInt32()));
    }

    [Then("GET \\/api\\/MedicalRecord\\/:id shows the linked doctor profile as the record's author")]
    public async Task AuthorIsLinkedDoctor()
    {
        var (status, record) = await _current!.GetAsync($"/api/MedicalRecord/{_recordId}");
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(_doctorId, record.GetProperty("doctorId").GetInt32());
    }

    [Then("GET \\/api\\/MedicalRecord lists the diagnosis {string} and only the patient's own records")]
    public async Task PatientSeesDiagnosis(string diagnosis)
    {
        var (status, list) = await _current!.GetAsync("/api/MedicalRecord");
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains(list.EnumerateArray(), r => r.GetProperty("diagnosis").GetString() == diagnosis);
        Assert.All(list.EnumerateArray(), r => Assert.Equal(_patientId, r.GetProperty("patientId").GetInt32()));
    }

    [Then("GET \\/api\\/MedicalRecord\\/:id for the other patient's record is refused with 403")]
    public async Task OtherRecordRefused()
    {
        // Precondition (rule 18): a record that does not exist is refused the same way (MissingRecordRefused), so
        // without this a wrong id would pass too. A doctor reads it: it exists and is the other patient's.
        var doctor = await ApiFor(ScenarioAccounts.Doctor);
        var (status, record) = await doctor.GetAsync($"/api/MedicalRecord/{_otherRecordId}");
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal((_otherRecordId, _otherPatientId),
            (record.GetProperty("id").GetInt32(), record.GetProperty("patientId").GetInt32()));

        await RefusedWithEmptyBodyAsync($"/api/MedicalRecord/{_otherRecordId}");
    }

    [Then("GET \\/api\\/MedicalRecord\\/2147483647, a record that does not exist, is refused with 403")]
    // int.MaxValue: the stack persists between runs, so a guessed id could exist one day; this one never does
    // (TEST_STRATEGY §6, identity integers counted up from 1).
    public Task MissingRecordRefused() => RefusedWithEmptyBodyAsync($"/api/MedicalRecord/{int.MaxValue}");

    [When("the doctor amends the diagnosis to {string} through PUT \\/api\\/MedicalRecord\\/:id")]
    public async Task Amend(string diagnosis)
    {
        // The draft as written, revision 1: the save names the revision it replaces (R-056).
        var (status, _) = await _current!.PutAsync($"/api/MedicalRecord/{_recordId}", new { revision = 1, diagnosis });
        Assert.Equal(HttpStatusCode.OK, status);
    }

    [Then("GET \\/api\\/MedicalRecord\\/:id\\/history shows {string} then {string}")]
    public async Task HistoryShows(string first, string second)
    {
        var (status, history) = await _current!.GetAsync($"/api/MedicalRecord/{_recordId}/history");
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(new[] { first, second },
            history.EnumerateArray().Select(r => r.GetProperty("diagnosis").GetString()).ToArray());
    }

    [Then("GET \\/api\\/MedicalRecord\\/:id\\/history is refused with 403")]
    public Task HistoryRefused() => RefusedWithEmptyBodyAsync($"/api/MedicalRecord/{_recordId}/history");

    // ---------- Stays (F-22) ----------

    [Given("the doctor has admitted both patients to Cardiology and discharged them through POST \\/api\\/Admission")]
    public async Task BothPatientsStayed()
    {
        var (profileStatus, profile) = await _current!.GetAsync($"/api/Doctor/{_doctorId}");
        Assert.Equal(HttpStatusCode.OK, profileStatus);
        var departmentId = profile.GetProperty("departmentId").GetInt32();
        _otherStayId = await StayAsync(_otherPatientId, departmentId);
        await StayAsync(_patientId, departmentId);
    }

    /// <summary>A stay the scenario's doctor starts now and ends at once, so no scenario leaves a patient in the hospital.</summary>
    private async Task<int> StayAsync(int patientId, int departmentId)
    {
        var (status, stay) = await _current!.PostAsync("/api/Admission",
            new { patientId, departmentId, responsibleDoctorId = _doctorId, type = "Planned" });
        Assert.Equal(HttpStatusCode.Created, status);
        var id = stay.GetProperty("id").GetInt32();
        var (dischargeStatus, discharged) = await _current!.PostAsync($"/api/Admission/{id}/discharge", new { });
        Assert.Equal(HttpStatusCode.OK, dischargeStatus);
        Assert.Equal(("Discharged", patientId),
            (discharged.GetProperty("status").GetString(), discharged.GetProperty("patientId").GetInt32()));
        return id;
    }

    // Positive control (rule 4) for the patient's pages, which must not show it.
    [Then("GET \\/api\\/Admission as the administrator lists the other patient's stay")]
    public async Task OtherStayExists()
    {
        var (status, list) = await (await ApiFor(Accounts.Admin)).GetAsync("/api/Admission");
        Assert.Equal(HttpStatusCode.OK, status);
        var stay = list.EnumerateArray().Single(s => s.GetProperty("id").GetInt32() == _otherStayId);
        Assert.Equal(_otherPatientId, stay.GetProperty("patientId").GetInt32());
    }

    // ---------- Helpers ----------

    /// <summary>
    /// A visit of the patient with the doctor, booked by the administrator to start three seconds from now: the API
    /// books only future visits (R-018), and a record needs one that has started (R-053, Q-131).
    /// </summary>
    private static async Task<int> VisitStartingNowAsync(HospitalApi admin, int patientId, int doctorId)
    {
        var (status, appointment) = await admin.PostAsync("/api/Appointment", new
        {
            patientId, doctorId, scheduledAt = DateTime.UtcNow.AddSeconds(3), durationMinutes = 30, reason = "Synthetic visit"
        });
        Assert.Equal(HttpStatusCode.Created, status);
        return appointment.GetProperty("id").GetInt32();
    }

    /// <summary>
    /// Writes the record as soon as its visit has started. Until then the API answers 409 (F-08.4); the step asks again
    /// every half second, for at most 30 seconds (assertion rule 9), and then expects 201.
    /// </summary>
    private static async Task<JsonElement> WriteRecordOnceStartedAsync(HospitalApi doctor, object body)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        var (status, record) = await doctor.PostAsync("/api/MedicalRecord", body);
        while (status == HttpStatusCode.Conflict && DateTime.UtcNow < deadline)
        {
            await Task.Delay(500);
            (status, record) = await doctor.PostAsync("/api/MedicalRecord", body);
        }
        Assert.True(status == HttpStatusCode.Created,
            $"the record must be written once its visit has started (within 30 s); the API answered {(int)status}: {record}");
        return record;
    }

    /// <summary>
    /// A 403 from the ownership or role check, which says nothing (R-017, Q-073): a 403 with a reason, or a 404, comes
    /// from another check (assertion rule 21).
    /// </summary>
    private async Task RefusedWithEmptyBodyAsync(string path)
    {
        var (status, body) = await _current!.GetTextAsync(path);
        Assert.Equal(HttpStatusCode.Forbidden, status);
        Assert.Empty(body);
    }

    /// <summary>Signs the user in through the real login page once per scenario and keeps an API client.</summary>
    private async Task<HospitalApi> ApiFor(string user)
    {
        if (_apis.TryGetValue(user, out var api)) return api;
        await _browser.Page.Context.ClearCookiesAsync(); // a fresh Keycloak session for each user
        var (userName, password) = _accounts.CredentialsFor(user);
        await _browser.SignInFromStartAsync(userName, password);
        api = new HospitalApi(await _browser.CaptureAccessTokenAsync());
        var (status, _) = await api.GetAsync("/api/User/me"); // the first API call provisions the local profile
        Assert.True(status == HttpStatusCode.OK, $"GET /api/User/me as {user} answered {(int)status}; the profile was not provisioned");
        _apis[user] = api;
        return api;
    }

    private static async Task<(int Id, string Name)> CreatePatientAsync(HospitalApi admin, string? email = null)
    {
        var (servicesStatus, services) = await admin.GetAsync("/api/Service");
        Assert.Equal(HttpStatusCode.OK, servicesStatus);
        var serviceId = services.GetArrayLength() > 0
            ? services[0].GetProperty("id").GetInt32()
            : await CreateServiceAsync(admin);

        var tag = Tag();
        var (status, patient) = await admin.PostAsync("/api/Patient", new
        {
            firstName = "E2E", dateOfBirth = "1985-05-20", phone = "+447700900100", lastName = $"E2E Patient {tag}", email = email ?? $"e2e.{tag}@hospital.test",
            serviceId
        });
        Assert.Equal(HttpStatusCode.Created, status);
        return (patient.GetProperty("id").GetInt32(), $"E2E E2E Patient {tag}");
    }

    /// <summary>A service for the patient to be registered to, on a stack that has none yet.</summary>
    private static async Task<int> CreateServiceAsync(HospitalApi admin)
    {
        var (status, created) = await admin.PostAsync("/api/Service", new { name = "E2E service " + Tag() });
        Assert.Equal(HttpStatusCode.Created, status);
        return created.GetProperty("id").GetInt32();
    }

    private static async Task LinkAsync(HospitalApi admin, string userName, object link)
    {
        var (usersStatus, users) = await admin.GetAsync("/api/User");
        Assert.Equal(HttpStatusCode.OK, usersStatus);
        var userId = users.EnumerateArray().Single(u => u.GetProperty("userName").GetString() == userName).GetProperty("id").GetInt32();
        var (status, _) = await admin.PutAsync($"/api/User/{userId}/link", link);
        Assert.Equal(HttpStatusCode.OK, status);
    }

    /// <summary>The ids of one patient's appointments, read by the administrator (an independent channel, rule 2).</summary>
    private async Task<int[]> AppointmentIdsAsAdminAsync(int patientId)
    {
        var (status, list) = await (await ApiFor(Accounts.Admin)).GetAsync($"/api/Appointment?patientId={patientId}");
        Assert.Equal(HttpStatusCode.OK, status);
        return list.EnumerateArray().Select(a => a.GetProperty("id").GetInt32()).ToArray();
    }

    /// <summary>A free slot: the doctor is new for every scenario, so any future time on the given day works.</summary>
    private static string FutureSlot(int daysAhead = 14) =>
        DateTime.UtcNow.Date.AddDays(daysAhead).AddHours(9).AddMinutes(Random.Shared.Next(0, 40) * 15.0).ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);

    private static string Tag() => Guid.NewGuid().ToString("N")[..8];

    public void Dispose()
    {
        foreach (var api in _apis.Values) api.Dispose();
    }
}
