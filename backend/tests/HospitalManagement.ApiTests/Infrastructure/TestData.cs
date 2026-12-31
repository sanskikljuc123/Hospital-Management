using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Services.Integrations;

namespace HospitalManagement.ApiTests.Infrastructure;

/// <summary>
/// Builds synthetic data through the public API, as an administrator or staff member would, so every helper also
/// exercises the real endpoints. One exception: <see cref="StartedAppointmentAsync"/> moves a booked appointment into
/// the past in the database, because the API books only future visits and a medical record needs a started one.
/// Values follow the synthetic data rules (docs/testing/BUSINESS_FLOWS.md §4).
/// </summary>
public sealed class TestData
{
    /// <summary>
    /// An id no row has (TEST_STRATEGY §6): ids are PostgreSQL identity integers counted up from 1, so a row with this
    /// id would need about 2.1 billion inserts first. Used for "not found" and "unknown reference" instead of a guessed number.
    /// </summary>
    public const int MissingId = int.MaxValue;

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly ApiFactory _factory;
    private readonly TestUser _admin = TestUser.Admin();
    private int? _serviceId;
    private readonly HashSet<int> _patients = new();
    private int _startedVisits;
    private readonly object _patientsLock = new();

    public TestData(ApiFactory factory) => _factory = factory;

    public HttpClient Admin => _factory.ClientFor(_admin);

    /// <summary>The administrator behind <see cref="Admin"/>, new for each TestData: its audit entries are this test's.</summary>
    public TestUser AdminUser => _admin;

    /// <summary>First call of a user: the API creates the local profile. Returns the profile id.</summary>
    public async Task<int> ProvisionAsync(TestUser user)
    {
        using var client = _factory.ClientFor(user);
        (await client.GetAsync("/api/User/me")).EnsureSuccessStatusCode();
        using var admin = Admin;
        var users = await admin.GetFromJsonAsync<JsonElement>("/api/User", Json);
        return users.EnumerateArray().Single(u => u.GetProperty("userName").GetString() == user.UserName)
            .GetProperty("id").GetInt32();
    }

    public async Task<int> ServiceIdAsync()
    {
        if (_serviceId.HasValue) return _serviceId.Value;
        using var admin = Admin;
        var response = await admin.PostAsJsonAsync("/api/Service",
            new { name = "Test service " + Guid.NewGuid().ToString("N")[..6], description = "synthetic" }, Json);
        response.EnsureSuccessStatusCode();
        _serviceId = (await response.Content.ReadFromJsonAsync<JsonElement>(Json)).GetProperty("id").GetInt32();
        return _serviceId.Value;
    }

    /// <summary>Registers a patient as an administrator and returns its id.</summary>
    /// <param name="email">The patient's email; unique by default. A patient link needs the account's email (Q-065).</param>
    public async Task<int> CreatePatientAsync(string? email = null)
    {
        using var admin = Admin;
        var tag = Guid.NewGuid().ToString("N")[..8];
        var response = await admin.PostAsJsonAsync("/api/Patient",
            NewPatient($"Test Patient {tag}", email ?? $"patient.{tag}@hospital.test", await ServiceIdAsync()), Json);
        response.EnsureSuccessStatusCode();
        var id = (await response.Content.ReadFromJsonAsync<JsonElement>(Json)).GetProperty("id").GetInt32();
        RegisterPatient(id);
        return id;
    }

    /// <summary>
    /// A patient this TestData did not create (a direct POST in a test) whose notifications
    /// <see cref="RemoveOwnNotificationsAsync"/> must remove too. Every patient of <see cref="CreatePatientAsync"/> is
    /// registered already.
    /// </summary>
    public void RegisterPatient(int patientId)
    {
        lock (_patientsLock) _patients.Add(patientId);
    }

    /// <summary>
    /// TEST_STRATEGY §8, rule 4: deletes every appointment notification (scheduled or updated; pending, delivered or
    /// failed) whose payload names a patient this TestData created or registered, and nothing else. Keyed on the
    /// payload's PatientId, not on appointment ids, so a message whose appointment was never stored goes too. The filter
    /// runs in PostgreSQL on the type and the jsonb PatientId, so no other test's row is read here: a payload of another
    /// shape (OutboxHealthTests writes "{}") can neither be deleted nor make this clean-up throw. Call it from
    /// DisposeAsync, never from a finally in the test, so the test's own failure stays the reported one (rule 19).
    /// </summary>
    public async Task RemoveOwnNotificationsAsync()
    {
        string[] own;
        // Compared as text: PostgreSQL may read PatientId of rows of another type too, and a text compare never throws.
        lock (_patientsLock) own = _patients.Select(id => id.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        if (own.Length == 0) return;
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<Data.ApplicationDbContext>();
        await db.Database.ExecuteSqlAsync($"""
            DELETE FROM "OutboxMessages"
            WHERE "Type" = {NotificationService.MessageType} AND "Payload" ->> 'PatientId' = ANY({own})
            """);
    }

    /// <summary>
    /// A new doctor profile, in <paramref name="departmentId"/> when one is given, with <paramref name="email"/> (an
    /// account to be linked carries the same one, Q-147) or a unique one, and a unique employee number.
    /// </summary>
    public async Task<int> CreateDoctorAsync(int? departmentId = null, string? email = null, int[]? serviceIds = null)
    {
        using var admin = Admin;
        var tag = Guid.NewGuid().ToString("N")[..8];
        var response = await admin.PostAsJsonAsync("/api/Doctor", new
        {
            firstName = "Test",
            lastName = $"Doctor {tag}",
            birthday = "1980-01-01",
            address = "1 Test Street",
            departmentId,
            serviceIds = serviceIds ?? Array.Empty<int>(),
            email = email ?? $"profile.{tag}@hospital.test",
            employeeNumber = $"TEST-D{tag}"
        }, Json);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>(Json)).GetProperty("id").GetInt32();
    }

    public async Task LinkAsync(TestUser user, int? doctorId = null, int? patientId = null, int? nurseId = null)
    {
        var userId = await ProvisionAsync(user);
        using var admin = Admin;
        var response = await admin.PutAsJsonAsync($"/api/User/{userId}/link", new { doctorId, patientId, nurseId }, Json);
        response.EnsureSuccessStatusCode();
    }

    /// <summary>A new department with a unique name, so no other test's staff or patients are in it.</summary>
    public async Task<int> CreateDepartmentAsync()
    {
        using var admin = Admin;
        var response = await admin.PostAsJsonAsync("/api/Department",
            new { name = "Test department " + Guid.NewGuid().ToString("N")[..8] }, Json);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<JsonElement>(Json)).GetProperty("id").GetInt32();
    }

    /// <summary>
    /// A new nurse profile, in <paramref name="departmentId"/> when one is given (Q-139 1), with <paramref name="email"/>
    /// or a unique one, and a unique employee number (Q-146 1).
    /// </summary>
    public async Task<int> CreateNurseAsync(int? departmentId, string? email = null)
    {
        using var admin = Admin;
        var tag = Guid.NewGuid().ToString("N")[..8];
        var response = await admin.PostAsJsonAsync("/api/Nurse", new
        {
            firstName = "Test",
            lastName = "Nurse " + tag,
            departmentId,
            email = email ?? $"nurse.{tag}@hospital.test",
            employeeNumber = "TEST-" + tag
        }, Json);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>(Json)).GetProperty("id").GetInt32();
    }

    /// <summary>A PUT /api/Doctor body with every field as it is now, but in the department given (null: no department).</summary>
    public async Task<object> DoctorInDepartmentAsync(int doctorId, int? departmentId)
    {
        using var admin = Admin;
        var doctor = await admin.GetFromJsonAsync<JsonElement>($"/api/Doctor/{doctorId}", Json);
        return new
        {
            firstName = doctor.GetProperty("firstName").GetString(),
            lastName = doctor.GetProperty("lastName").GetString(),
            birthday = doctor.GetProperty("birthday").GetString(),
            address = doctor.GetProperty("address").GetString(),
            departmentId,
            serviceIds = doctor.GetProperty("serviceIds"),
            email = doctor.GetProperty("email").GetString(),
            employeeNumber = doctor.GetProperty("employeeNumber").GetString()
        };
    }

    /// <summary>The administrator moves a doctor to another department, or to none; asserts 200 (rule 18).</summary>
    public async Task MoveDoctorAsync(int doctorId, int? departmentId)
    {
        using var admin = Admin;
        using var response = await admin.PutAsJsonAsync($"/api/Doctor/{doctorId}", await DoctorInDepartmentAsync(doctorId, departmentId), Json);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"the doctor must be moved, got {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
    }

    /// <summary>The administrator moves a nurse to another department, or to none; asserts 200 (rule 18).</summary>
    public async Task MoveNurseAsync(int nurseId, int? departmentId)
    {
        using var admin = Admin;
        var nurse = await admin.GetFromJsonAsync<JsonElement>($"/api/Nurse/{nurseId}", Json);
        using var response = await admin.PutAsJsonAsync($"/api/Nurse/{nurseId}", new
        {
            firstName = nurse.GetProperty("firstName").GetString(),
            lastName = nurse.GetProperty("lastName").GetString(),
            departmentId,
            email = nurse.GetProperty("email").GetString(),
            employeeNumber = nurse.GetProperty("employeeNumber").GetString()
        }, Json);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"the nurse must be moved, got {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
    }

    /// <summary>A nurse account linked to a new nurse profile in <paramref name="departmentId"/> with the account's email.</summary>
    public async Task<(TestUser User, int NurseId)> LinkedNurseAsync(int? departmentId)
    {
        var user = TestUser.Nurse();
        var nurseId = await CreateNurseAsync(departmentId, user.Email);
        await LinkAsync(user, nurseId: nurseId);
        return (user, nurseId);
    }

    /// <summary>
    /// Links an account to a nurse profile in the database, as a link made before the API checked the account's role
    /// (Q-146): the care team must still refuse an account of another role.
    /// </summary>
    public async Task LinkNurseInDatabaseAsync(TestUser user, int nurseId)
    {
        var userId = await ProvisionAsync(user);
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<Data.ApplicationDbContext>();
        var nurse = await db.Nurses.SingleAsync(n => n.Id == nurseId);
        nurse.UserId = userId;
        await db.SaveChangesAsync();
    }

    /// <summary>
    /// Links <paramref name="user"/>'s account to a doctor profile in the database, past the API's role and email checks:
    /// a link made before those rules (Q-147 4).
    /// </summary>
    public async Task LinkDoctorInDatabaseAsync(TestUser user, int doctorId)
    {
        var userId = await ProvisionAsync(user);
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<Data.ApplicationDbContext>();
        var doctor = await db.Doctors.SingleAsync(d => d.Id == doctorId);
        doctor.UserId = userId;
        await db.SaveChangesAsync();
    }

    /// <summary>The patient's medical records in the database, deleted drafts included: a count no API reader filters.</summary>
    public async Task<int> RecordCountInDbAsync(int patientId)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<Data.ApplicationDbContext>();
        return await db.MedicalRecords.CountAsync(m => m.PatientId == patientId);
    }

    /// <summary>A patient account linked to a new patient record registered with the account's email (R-008, Q-065).</summary>
    public async Task<(TestUser User, int PatientId)> LinkedPatientAsync()
    {
        var user = TestUser.Patient();
        var patientId = await CreatePatientAsync(user.Email);
        await LinkAsync(user, patientId: patientId);
        return (user, patientId);
    }

    /// <summary>A doctor account linked to a new doctor profile, in <paramref name="departmentId"/> when one is given.</summary>
    public async Task<(TestUser User, int DoctorId)> LinkedDoctorAsync(int? departmentId = null)
    {
        var user = TestUser.Doctor();
        var doctorId = await CreateDoctorAsync(departmentId, user.Email);
        await LinkAsync(user, doctorId: doctorId);
        return (user, doctorId);
    }

    /// <summary>Books an appointment as staff, <paramref name="daysAhead"/> days from now at 09:00 UTC.</summary>
    public async Task<int> CreateAppointmentAsync(int patientId, int doctorId, int daysAhead = 7)
    {
        using var admin = Admin;
        var start = DateTime.UtcNow.Date.AddDays(daysAhead).AddHours(9);
        var response = await admin.PostAsJsonAsync("/api/Appointment", new
        {
            patientId, doctorId, scheduledAt = start, durationMinutes = 30, reason = "Synthetic check-up"
        }, Json);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>(Json)).GetProperty("id").GetInt32();
    }

    /// <summary>Actions of the audit entries about one entity, newest first (AuditService orders by time, then id).</summary>
    public async Task<string[]> AuditActionsAsync(string entityType, int entityId)
    {
        using var admin = Admin;
        var entries = await admin.GetFromJsonAsync<JsonElement>(
            $"/api/AuditLog?entityType={entityType}&entityId={entityId}", Json);
        return entries.EnumerateArray().Select(e => e.GetProperty("action").GetString()!).ToArray();
    }

    /// <summary>
    /// Appointment notifications in the outbox for one patient, counted in PostgreSQL on the jsonb PatientId, so no other
    /// test's row is read (the same filter as <see cref="RemoveOwnNotificationsAsync"/>).
    /// </summary>
    public async Task<int> NotificationCountAsync(int patientId)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<Data.ApplicationDbContext>();
        var id = patientId.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM "OutboxMessages"
            WHERE "Type" = {NotificationService.MessageType} AND "Payload" ->> 'PatientId' = {id}
            """).SingleAsync();
    }

    /// <summary>A PUT body with every field as it is now (so nothing is cleared), including the version it read (R-088), the given status, optionally a new time.</summary>
    public static object UpdateBody(JsonElement current, string status, DateTime? moveTo = null) => new
    {
        version = current.GetProperty("version").GetInt32(),
        doctorId = current.GetProperty("doctorId").GetInt32(),
        serviceId = current.GetProperty("serviceId").ValueKind == JsonValueKind.Number
            ? current.GetProperty("serviceId").GetInt32() : (int?)null,
        scheduledAt = moveTo ?? current.GetProperty("scheduledAt").GetDateTime(),
        durationMinutes = current.GetProperty("durationMinutes").GetInt32(),
        reason = current.GetProperty("reason").GetString(),
        notes = current.GetProperty("notes").GetString(),
        status
    };

    /// <summary>The phone of every test patient unless the test sends another (E.164, RISK_REGISTER Q-016).</summary>
    public const string Phone = "+447700900100";

    /// <summary>The date of birth of every test patient unless the test sends another; far from both limits (Q-094).</summary>
    public const string DateOfBirth = "1985-05-20";

    /// <summary>"Test Patient 1a2b" is first name "Test" and last name "Patient 1a2b"; a name without a space is a last name.</summary>
    public static (string First, string Last) SplitName(string name)
    {
        var space = name.IndexOf(' ', StringComparison.Ordinal);
        return space < 0 ? ("Test", name) : (name[..space], name[(space + 1)..]);
    }

    /// <summary>First and last name of a patient as the API returns it, joined as <see cref="SplitName"/> takes them apart.</summary>
    public static string FullName(JsonElement patient) =>
        patient.GetProperty("firstName").GetString() + " " + patient.GetProperty("lastName").GetString();

    /// <summary>A POST or PUT /api/Patient body with every required field (Q-094, Q-095).</summary>
    public static object NewPatient(string name, string email, int serviceId, string phone = Phone)
    {
        var (firstName, lastName) = SplitName(name);
        return new { firstName, lastName, dateOfBirth = DateOfBirth, phone, email, serviceId };
    }

    /// <summary>A PUT /api/Patient body with every field as it is now, changing only what is given (the PUT replaces every field).</summary>
    public static object PatientBody(JsonElement current, string? name = null, string? phone = null, string? email = null, int? serviceId = null)
    {
        var (firstName, lastName) = name == null
            ? (current.GetProperty("firstName").GetString(), current.GetProperty("lastName").GetString())
            : SplitName(name);
        return new
        {
            firstName,
            lastName,
            dateOfBirth = current.GetProperty("dateOfBirth").GetString(),
            phone = phone ?? current.GetProperty("phone").GetString(),
            email = email ?? current.GetProperty("email").GetString(),
            serviceId = serviceId ?? current.GetProperty("serviceId").GetInt32()
        };
    }

    /// <summary>A new service (not the cached one of <see cref="ServiceIdAsync"/>).</summary>
    public async Task<int> CreateServiceAsync()
    {
        using var admin = Admin;
        var response = await admin.PostAsJsonAsync("/api/Service",
            new { name = "Test service " + Guid.NewGuid().ToString("N")[..6], description = "synthetic" }, Json);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<JsonElement>(Json)).GetProperty("id").GetInt32();
    }

    /// <summary>Ids of the users linked to the patient: filtered on this test's own record (§8 rule 3).</summary>
    public async Task<int[]> UsersLinkedToPatientAsync(int patientId)
    {
        using var admin = Admin;
        return (await admin.GetFromJsonAsync<JsonElement>("/api/User", Json)).EnumerateArray()
            .Where(u => u.GetProperty("patientId").ValueKind == JsonValueKind.Number && u.GetProperty("patientId").GetInt32() == patientId)
            .Select(u => u.GetProperty("id").GetInt32()).ToArray();
    }

    /// <summary>The ids of the accounts linked to a nurse profile, as an administrator sees them on /api/User (Q-146).</summary>
    public async Task<int[]> UsersLinkedToNurseAsync(int nurseId)
    {
        using var admin = Admin;
        return (await admin.GetFromJsonAsync<JsonElement>("/api/User", Json)).EnumerateArray()
            .Where(u => u.GetProperty("nurseId").ValueKind == JsonValueKind.Number && u.GetProperty("nurseId").GetInt32() == nurseId)
            .Select(u => u.GetProperty("id").GetInt32()).ToArray();
    }

    /// <summary>The ids of the accounts linked to a doctor profile, as an administrator sees them on /api/User (Q-147).</summary>
    public async Task<int[]> UsersLinkedToDoctorAsync(int doctorId)
    {
        using var admin = Admin;
        return (await admin.GetFromJsonAsync<JsonElement>("/api/User", Json)).EnumerateArray()
            .Where(u => u.GetProperty("doctorId").ValueKind == JsonValueKind.Number && u.GetProperty("doctorId").GetInt32() == doctorId)
            .Select(u => u.GetProperty("id").GetInt32()).ToArray();
    }

    /// <summary>Audit entries about one entity, newest first, with their details.</summary>
    public async Task<JsonElement[]> AuditEntriesAsync(string entityType, int entityId)
    {
        using var admin = Admin;
        return (await admin.GetFromJsonAsync<JsonElement>($"/api/AuditLog?entityType={entityType}&entityId={entityId}", Json))
            .EnumerateArray().ToArray();
    }

    /// <summary>
    /// A visit of the patient with the doctor that has started: booked through the API (as staff), then moved 60 days
    /// back in the database, as if the clock had run on. The API refuses bookings in the past (R-018), and a medical
    /// record needs a started visit (R-053, Q-131). Each call books another day, so one doctor's visits never overlap.
    /// </summary>
    public async Task<int> StartedAppointmentAsync(int patientId, int doctorId)
    {
        var id = await CreateAppointmentAsync(patientId, doctorId, daysAhead: 30 + Interlocked.Increment(ref _startedVisits));
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<Data.ApplicationDbContext>();
        var moved = await db.Database.ExecuteSqlAsync($"""
            UPDATE "Appointments" SET "ScheduledAt" = "ScheduledAt" - interval '60 days', "EndsAt" = "EndsAt" - interval '60 days'
            WHERE "Id" = {id}
            """);
        Assert.Equal(1, moved);
        return id;
    }

    /// <summary>The doctor profile linked to the account, as the account itself reads it.</summary>
    public async Task<int> DoctorIdOfAsync(TestUser doctor)
    {
        using var client = _factory.ClientFor(doctor);
        var me = await client.GetFromJsonAsync<JsonElement>("/api/User/me", Json);
        return me.GetProperty("doctorId").GetInt32();
    }

    /// <summary>
    /// A draft written by the doctor on a started visit of theirs with the patient (Q-131). Returns its id; the visit is
    /// <see cref="StartedAppointmentAsync"/>.
    /// </summary>
    public async Task<int> CreateRecordAsync(TestUser doctor, int patientId, string diagnosis = "Synthetic diagnosis")
        => (await CreateRecordWithVisitAsync(doctor, patientId, diagnosis)).RecordId;

    /// <summary>As <see cref="CreateRecordAsync"/>, also returning the visit the record documents.</summary>
    public async Task<(int RecordId, int AppointmentId)> CreateRecordWithVisitAsync(TestUser doctor, int patientId,
        string? diagnosis = "Synthetic diagnosis")
    {
        var appointmentId = await StartedAppointmentAsync(patientId, await DoctorIdOfAsync(doctor));
        using var client = _factory.ClientFor(doctor);
        var response = await client.PostAsJsonAsync("/api/MedicalRecord", new { patientId, appointmentId, diagnosis }, Json);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return ((await response.Content.ReadFromJsonAsync<JsonElement>(Json)).GetProperty("id").GetInt32(), appointmentId);
    }

    /// <summary>Signs the record as the doctor, at its current revision; the doctor must be the doctor of its visit.</summary>
    public async Task SignRecordAsync(TestUser doctor, int recordId)
    {
        using var client = _factory.ClientFor(doctor);
        var record = await client.GetFromJsonAsync<JsonElement>($"/api/MedicalRecord/{recordId}", Json);
        var response = await client.PostAsJsonAsync($"/api/MedicalRecord/{recordId}/sign",
            new { revision = record.GetProperty("revision").GetInt32() }, Json);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    /// <summary>A record the doctor wrote and signed: what a patient can see (R-101).</summary>
    public async Task<int> CreateSignedRecordAsync(TestUser doctor, int patientId, string diagnosis = "Synthetic diagnosis")
    {
        var id = await CreateRecordAsync(doctor, patientId, diagnosis);
        await SignRecordAsync(doctor, id);
        return id;
    }

    /// <summary>
    /// Opens emergency access for <paramref name="holder"/> to the patient (Q-170) and returns it; asserts 201, so a
    /// refused setup fails here with its reason (rule 18).
    /// </summary>
    public async Task<(int GrantId, DateTime EndsAt)> GrantEmergencyAccessAsync(TestUser holder, int patientId,
        string reason = "PatientInEmergencyDepartment", string? reasonText = null, ApiFactory? host = null)
    {
        using var client = (host ?? _factory).ClientFor(holder);
        using var response = await client.PostAsJsonAsync("/api/EmergencyAccess", new { patientId, reason, reasonText }, Json);
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.Created, $"emergency access must be opened, got {(int)response.StatusCode}: {body}");
        var grant = JsonDocument.Parse(body).RootElement;
        // The end is sent in UTC, marked with Z (R-153): parsed as sent, never converted from a local time.
        var endsAt = grant.GetProperty("endsAt");
        Assert.EndsWith("Z", endsAt.GetString(), StringComparison.Ordinal);
        return (grant.GetProperty("id").GetInt32(), endsAt.GetDateTime().ToUniversalTime());
    }

    /// <summary>The holder's emergency accesses active at <paramref name="atUtc"/>, counted in the database.</summary>
    public async Task<int> ActiveEmergencyGrantsInDbAsync(int holderUserId, DateTime atUtc)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<Data.ApplicationDbContext>();
        return await db.EmergencyAccessGrants.AsNoTracking()
            .CountAsync(g => g.HolderUserId == holderUserId && g.StartsAt <= atUtc && atUtc < g.EndsAt);
    }

    /// <summary>Every emergency access of the patient in the database, oldest first.</summary>
    public async Task<int> EmergencyGrantCountInDbAsync(int patientId)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<Data.ApplicationDbContext>();
        return await db.EmergencyAccessGrants.AsNoTracking().CountAsync(g => g.PatientId == patientId);
    }

    /// <summary>
    /// Admits the patient as a doctor or nurse of the department (F-22.1) and returns the stay's id; asserts 201, so a refused
    /// setup fails here with its reason (rule 18).
    /// </summary>
    public async Task<int> AdmitAsync(TestUser staff, int patientId, int departmentId, int responsibleDoctorId, DateTime? admittedAt = null)
    {
        using var client = _factory.ClientFor(staff);
        using var response = await client.PostAsJsonAsync("/api/Admission",
            new { patientId, departmentId, responsibleDoctorId, type = "Planned", admittedAt }, Json);
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.Created, $"the patient must be admitted, got {(int)response.StatusCode}: {body}");
        return JsonDocument.Parse(body).RootElement.GetProperty("id").GetInt32();
    }

    /// <summary>A stay of the patient from three hours to one hour ago, admitted and discharged by the doctor. Returns its id.</summary>
    public async Task<int> DischargedStayAsync(TestUser doctor, int patientId, int departmentId, int doctorId)
    {
        var now = DateTime.UtcNow;
        var id = await AdmitAsync(doctor, patientId, departmentId, doctorId, now.AddHours(-3));
        using var client = _factory.ClientFor(doctor);
        using var response = await client.PostAsJsonAsync($"/api/Admission/{id}/discharge", new { dischargedAt = now.AddHours(-1) }, Json);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return id;
    }

    /// <summary>A doctor of the stay's department moves it to another department, now or at the time given, under the doctor given; asserts 200 (rule 18).</summary>
    public async Task TransferAsync(TestUser doctor, int stayId, int departmentId, int responsibleDoctorId, DateTime? transferredAt = null)
    {
        using var client = _factory.ClientFor(doctor);
        using var response = await client.PostAsJsonAsync($"/api/Admission/{stayId}/transfer", new { departmentId, responsibleDoctorId, transferredAt }, Json);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"the patient must be transferred, got {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
    }

    /// <summary>A doctor of the stay's department makes another doctor of it responsible; asserts 200 (rule 18).</summary>
    public async Task ChangeResponsibleDoctorAsync(TestUser doctor, int stayId, int responsibleDoctorId)
    {
        using var client = _factory.ClientFor(doctor);
        using var response = await client.PostAsJsonAsync($"/api/Admission/{stayId}/responsible-doctor", new { responsibleDoctorId }, Json);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"the doctor must be changed, got {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
    }

    /// <summary>The administrator undoes the stay's last transfer, to the wrong department given; asserts 200 (rule 18).</summary>
    public async Task CorrectTransferAsync(int stayId, int wrongDepartmentId)
    {
        using var admin = Admin;
        using var response = await admin.PostAsJsonAsync($"/api/Admission/{stayId}/correct-transfer",
            new { departmentId = wrongDepartmentId, reason = "Moved to the wrong department" }, Json);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"the transfer must be corrected, got {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
    }

    /// <summary>For each transfer and change of doctor of the stay in order: whether an administrator corrected it.</summary>
    public async Task<bool[]> CorrectedChangesInDbAsync(int stayId)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<Data.ApplicationDbContext>();
        return await db.AdmissionChanges.AsNoTracking().Where(c => c.AdmissionId == stayId).OrderBy(c => c.Id).Select(c => c.CorrectedAt != null).ToArrayAsync();
    }

    /// <summary>The patient's stays in the database in the order they were entered, cancelled ones included.</summary>
    public async Task<(int Id, string Status, int DepartmentId)[]> StaysInDbAsync(int patientId)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<Data.ApplicationDbContext>();
        return (await db.Admissions.AsNoTracking().Where(a => a.PatientId == patientId).OrderBy(a => a.Id).ToListAsync())
            .Select(a => (a.Id, a.Status.ToString(), a.DepartmentId)).ToArray();
    }

    /// <summary>What the stay keeps of each transfer and change of doctor, in the database in order; the API leaves out the former doctors.</summary>
    public async Task<(int FromDepartmentId, int ToDepartmentId, int FromDoctorId)[]> StayChangesInDbAsync(int stayId)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<Data.ApplicationDbContext>();
        return (await db.AdmissionChanges.AsNoTracking().Where(c => c.AdmissionId == stayId).OrderBy(c => c.Id).ToListAsync())
            .Select(c => (c.FromDepartmentId, c.ToDepartmentId, c.FromDoctorId)).ToArray();
    }
}
