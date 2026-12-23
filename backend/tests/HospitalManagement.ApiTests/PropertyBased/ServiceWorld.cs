using Data;
using Domain.Constants;
using Domain.Dtos;
using Domain.Entities;
using HospitalManagement.ApiTests.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Services.AuditService;
using Services.CareTeamService;
using Services.Common;
using Services.Integrations;

namespace HospitalManagement.ApiTests.PropertyBased;

/// <summary>
/// One generated world on the API tests' PostgreSQL database, inside its own transaction that is never committed: no
/// row, audit entry or outbox message outlives the case (TEST_STRATEGY §8, rule 4), and no other test sees it. The care
/// team rule runs as SQL on the real database (Q-141 3). The services are built here with a fixed clock and the caller
/// the case names.
/// </summary>
public sealed class ServiceWorld : IAsyncDisposable
{
    /// <summary>The world's first instant, whole microseconds, as PostgreSQL stores them.</summary>
    public static readonly DateTimeOffset Start = new(2027, 3, 1, 8, 0, 0, TimeSpan.Zero);

    private readonly IServiceScope _scope;
    private readonly IDbContextTransaction _transaction;

    private ServiceWorld(IServiceScope scope, ApplicationDbContext db, IDbContextTransaction transaction)
    {
        _scope = scope;
        Db = db;
        _transaction = transaction;
    }

    public ApplicationDbContext Db { get; }
    public FakeTimeProvider Clock { get; } = new(Start);

    /// <summary>Who books, moves and closes the visits: a doctor, the only role that may set Completed.</summary>
    public WorldCaller Staff { get; } = new("prop-staff", Roles.Doctor);

    private int _slot;

    /// <summary>The next free hour for a visit booked by a step of this world: the same in every replay of the case.</summary>
    public int NextSlot() => ++_slot % 20;

    public static async Task<ServiceWorld> OpenAsync(ApiFactory factory)
    {
        var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return new ServiceWorld(scope, db, await db.Database.BeginTransactionAsync());
    }

    public Services.AppointmentService.AppointmentService Appointments =>
        new(Db, Staff, NoAudit.Instance, NoNotifications.Instance, Clock);

    public Services.NurseService.NurseService Nurses => new(Db, NoAudit.Instance, Staff, Clock);

    public Services.MedicalRecordService.MedicalRecordService Records => new(Db, NoAudit.Instance, Staff, Clock);

    /// <summary>Stays as this caller enters them: the service asks for a linked profile, which <see cref="Staff"/> has not.</summary>
    public Services.AdmissionService.AdmissionService AdmissionsBy(WorldCaller caller) =>
        new(Db, caller, NoAudit.Instance, CareTeamOf(caller), Clock);

    public CareTeamService CareTeamOf(WorldCaller caller) => new(Db, caller, Clock);

    /// <summary>The value of a step that builds the world; a refused step fails the case by its name, never as a finding (rule 18).</summary>
    public static T Ok<T>(ServiceResult<T> result, string step)
    {
        Assert.Equal<(string, ResultStatus, string?)>((step, ResultStatus.Ok, null), (step, result.Status, result.Error));
        return result.Value!;
    }

    public async Task<int> AddAsync<TEntity>(TEntity entity, Func<TEntity, int> id) where TEntity : class
    {
        Db.Add(entity);
        await Db.SaveChangesAsync();
        return id(entity);
    }

    /// <summary>Rolls the world back: the transaction is disposed without a commit.</summary>
    public async ValueTask DisposeAsync()
    {
        await _transaction.DisposeAsync();
        _scope.Dispose();
    }
}

/// <summary>The caller as the token would describe it.</summary>
public sealed class WorldCaller(string subject, string callerRole) : ICurrentUserContext
{
    public bool IsAuthenticated => true;
    public string? Subject => subject;
    public string? UserName => subject;
    public string? Email => null;
    public bool EmailVerified => false;
    public string? FirstName => null;
    public string? LastName => null;
    public string? SessionId => null;
    public string? IpAddress => null;
    public IReadOnlyCollection<string> Roles { get; } = new[] { callerRole };
    public bool IsInRole(string role) => role == callerRole;
}

/// <summary>Audit is not what these properties are about; the HTTP properties read it (P7).</summary>
public sealed class NoAudit : IAuditService
{
    public static readonly NoAudit Instance = new();

    public Task LogAsync(string action, string? entityType = null, object? entityId = null, object? details = null,
        bool success = true, CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task<IReadOnlyList<AuditLogDto>> QueryAsync(AuditLogQuery query, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<AuditLogDto>>(Array.Empty<AuditLogDto>());
}

public sealed class NoNotifications : INotificationService
{
    public static readonly NoNotifications Instance = new();

    public Task NotifyAppointmentScheduledAsync(Appointment appointment, CancellationToken cancellationToken = default) =>
        Task.CompletedTask;

    public Task NotifyAppointmentUpdatedAsync(Appointment appointment, CancellationToken cancellationToken = default) =>
        Task.CompletedTask;
}
