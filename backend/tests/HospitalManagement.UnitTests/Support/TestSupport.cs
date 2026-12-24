using Data;
using Domain.Constants;
using Domain.Dtos;
using Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Time.Testing;
using Services.AuditService;
using Services.Common;

namespace HospitalManagement.UnitTests.Support;

/// <summary>
/// An in-memory database per test. Explicit transactions are accepted and ignored (the in-memory provider has
/// none); behavior that depends on real transactions or SQL is tested in the API tests (TEST_STRATEGY §2).
/// </summary>
public static class TestDb
{
    public static ApplicationDbContext Create() =>
        new(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase("unit-" + Guid.NewGuid())
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .Options);

    public static Service AddService(this ApplicationDbContext db, string name = "Synthetic service")
    {
        var service = new Service { Name = name };
        db.Services.Add(service);
        db.SaveChanges();
        return service;
    }

    /// <summary>The phone every test patient gets unless the test changes it (E.164, Q-016).</summary>
    public const string Phone = "+447700900100";

    /// <summary>The date of birth every test patient gets; far from both limits of Q-094.</summary>
    public static readonly DateOnly DateOfBirth = new(1985, 5, 20);

    /// <summary>"Ana Example" is first name "Ana", last name "Example"; a name without a space is a last name.</summary>
    public static (string First, string Last) SplitName(string name)
    {
        var space = name.IndexOf(' ', StringComparison.Ordinal);
        return space < 0 ? ("Test", name) : (name[..space], name[(space + 1)..]);
    }

    /// <summary>First and last name with one space, as <see cref="SplitName"/> takes them apart.</summary>
    public static string FullName(this Patient patient) => patient.FirstName + " " + patient.LastName;

    /// <summary>A valid registration with these name, email and service; the other fields as <see cref="AddPatient"/> stores them.</summary>
    public static PatientCreationDto PatientDto(string name, string email, int serviceId)
    {
        var (first, last) = SplitName(name);
        return new PatientCreationDto
        {
            FirstName = first, LastName = last, DateOfBirth = DateOfBirth, Phone = Phone, Email = email, ServiceId = serviceId
        };
    }

    /// <summary>A patient with a unique email unless the test names one (one patient per email, RISK_REGISTER Q-053).</summary>
    public static Patient AddPatient(this ApplicationDbContext db, int serviceId, string name = "Test Patient", string? email = null)
    {
        var (first, last) = SplitName(name);
        var patient = new Patient
        {
            FirstName = first, LastName = last, DateOfBirth = DateOfBirth, Phone = Phone,
            Email = email ?? $"patient.{Guid.NewGuid():N}@hospital.test", ServiceId = serviceId
        };
        db.Patients.Add(patient);
        db.SaveChanges();
        return patient;
    }

    /// <summary>A doctor profile; <paramref name="email"/> is stored as given (the service would store it trimmed, in lower case).</summary>
    public static Doctor AddDoctor(this ApplicationDbContext db, string lastName = "Doctor", string? email = null,
        string? employeeNumber = null)
    {
        var doctor = new Doctor
        {
            FirstName = "Test", LastName = lastName, Email = email, EmployeeNumber = employeeNumber,
            DoctorServices = new List<Domain.Entities.DoctorService>()
        };
        db.Doctors.Add(doctor);
        db.SaveChanges();
        return doctor;
    }

    public static User AddUser(this ApplicationDbContext db, string subject, string userName, bool isActive = true, string? email = null)
    {
        var user = new User { KeycloakId = subject, UserName = userName, Email = email, IsActive = isActive, CreatedAt = DateTime.UtcNow };
        db.Users.Add(user);
        db.SaveChanges();
        return user;
    }
}

/// <summary>The caller as the token describes it; every field can be set by the test.</summary>
public sealed class FakeCaller : ICurrentUserContext
{
    public bool IsAuthenticated => Subject != null;
    public string? Subject { get; set; } = "sub-caller";
    public string? UserName { get; set; } = "caller.user";
    public string? Email { get; set; }
    public bool EmailVerified { get; set; }
    public string? FirstName { get; set; }
    public string? LastName { get; set; }
    public string? SessionId { get; set; } = "session-1";
    public string? IpAddress => null;
    public HashSet<string> RoleSet { get; } = new() { Domain.Constants.Roles.Admin };
    public IReadOnlyCollection<string> Roles => RoleSet;
    public bool IsInRole(string role) => RoleSet.Contains(role);

    public FakeCaller As(string role)
    {
        RoleSet.Clear();
        RoleSet.Add(role);
        return this;
    }
}

/// <summary>Records every audit call instead of writing it; <see cref="FailOnce"/> makes the next call fail instead.</summary>
public sealed class AuditSpy : IAuditService
{
    public List<(string Action, string? EntityType, string? EntityId, string Details)> Entries { get; } = new();
    public Exception? FailOnce { get; set; }

    /// <summary>Runs after each recorded call, with its action: what another request does at that moment.</summary>
    public Action<string>? AfterLog { get; set; }

    public Task LogAsync(string action, string? entityType = null, object? entityId = null, object? details = null,
        bool success = true, CancellationToken cancellationToken = default)
    {
        if (FailOnce is { } failure)
        {
            FailOnce = null;
            throw failure;
        }
        Entries.Add((action, entityType, entityId?.ToString(),
            details == null ? "" : System.Text.Json.JsonSerializer.Serialize(details)));
        AfterLog?.Invoke(action);
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<Domain.Dtos.AuditLogDto>> QueryAsync(AuditLogQuery query, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<Domain.Dtos.AuditLogDto>>(Array.Empty<Domain.Dtos.AuditLogDto>());

    public IEnumerable<string> Actions => Entries.Select(e => e.Action);
}

/// <summary>A clock fixed at one instant, so a rule about "today" gives the same answer on every run (assertion rule 17).</summary>
public static class TestClock
{
    public static readonly DateTimeOffset Now = new(2026, 3, 10, 12, 0, 0, TimeSpan.Zero);

    public static FakeTimeProvider Create() => new(Now);
}

/// <summary>
/// Test owner, 2026-12-21 (Q-175): the time tests need a zone outside UTC. On a UTC host ToLocalTime() changes no digits,
/// so a time relabelled as UTC instead of converted passes them (R-051, R-109); this makes such a host fail instead of
/// passing for the wrong reason (assertion rule 21 c). CI, the mutation runs and verify.sh set TZ=Europe/Sarajevo.
/// </summary>
public static class OutsideUtc
{
    public static void Require(DateTime at) =>
        Assert.True(TimeZoneInfo.Local.GetUtcOffset(at) != TimeSpan.Zero,
            $"The time tests need a time zone outside UTC on {at:yyyy-MM-dd} (run with TZ=Europe/Sarajevo, Q-175); "
            + $"this host is in {TimeZoneInfo.Local.Id}, where a time relabelled as UTC would pass.");
}
