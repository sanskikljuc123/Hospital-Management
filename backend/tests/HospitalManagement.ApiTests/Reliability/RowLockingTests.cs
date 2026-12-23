using Data;
using HospitalManagement.ApiTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HospitalManagement.ApiTests.Reliability;

/// <summary>
/// The data-layer helpers of backend/Data on PostgreSQL, called directly (RISK_REGISTER Q-143, R-117): the row locks
/// return null for an unknown id rather than throwing, so the caller answers 404 or 400 instead of 500, and
/// <c>InOwnTransactionAsync</c> joins a transaction that is already open instead of starting a second one. The
/// waiting itself is covered by the race tests (<see cref="RowLocks"/>); these pin what the mutation run of
/// backend/Data found untested (TEST_STRATEGY §11).
/// </summary>
[Collection(ApiCollection.Name)]
[Trait("Category", "Reliability")]
public class RowLockingTests : IAsyncLifetime
{
    private readonly ApiFixture _fixture;
    private readonly TestData _data;

    public RowLockingTests(ApiFixture fixture)
    {
        _fixture = fixture;
        _data = new TestData(fixture.Factory);
    }

    public Task InitializeAsync() => Task.CompletedTask;

    // TEST_STRATEGY §8, rule 4: the record's visit was booked, so its patient's notifications are removed.
    public Task DisposeAsync() => _data.RemoveOwnNotificationsAsync();

    [Fact]
    [Trait("Risk", "R-117")]
    [Trait("Risk", "R-100")]
    public async Task MedicalRecordLock_FindsTheRecord_AndNullForAnUnknownId()
    {
        var (doctor, _) = await _data.LinkedDoctorAsync();
        var recordId = await _data.CreateRecordAsync(doctor, await _data.CreatePatientAsync());
        using var scope = _fixture.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync();

        // Positive control (rule 4): the same call finds a record that exists.
        Assert.Equal(recordId, (await db.FindMedicalRecordForUpdateAsync(recordId, CancellationToken.None))?.Id);
        Assert.Null(await db.FindMedicalRecordForUpdateAsync(TestData.MissingId, CancellationToken.None));
    }

    [Fact]
    [Trait("Risk", "R-117")]
    [Trait("Risk", "R-109")]
    public async Task NurseLock_FindsTheNurse_AndNullForAnUnknownId()
    {
        var nurseId = await _data.CreateNurseAsync(await _data.CreateDepartmentAsync());
        using var scope = _fixture.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync();

        Assert.Equal(nurseId, (await db.FindNurseForUpdateAsync(nurseId, CancellationToken.None))?.Id);
        Assert.Null(await db.FindNurseForUpdateAsync(TestData.MissingId, CancellationToken.None));
    }

    [Fact]
    [Trait("Risk", "R-117")]
    [Trait("Risk", "R-160")]
    public async Task AdmissionAndDepartmentLocks_FindTheRow_AndNullForAnUnknownId()
    {
        var department = await _data.CreateDepartmentAsync();
        var (doctor, doctorId) = await _data.LinkedDoctorAsync(department);
        var stay = await _data.AdmitAsync(doctor, await _data.CreatePatientAsync(), department, doctorId);
        using var scope = _fixture.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync();

        Assert.Equal((stay, department), ((await db.FindAdmissionForUpdateAsync(stay, CancellationToken.None))?.Id,
            (await db.FindDepartmentForUpdateAsync(department, CancellationToken.None))?.Id));
        Assert.Null(await db.FindAdmissionForUpdateAsync(TestData.MissingId, CancellationToken.None));
        Assert.Null(await db.FindDepartmentForUpdateAsync(TestData.MissingId, CancellationToken.None));
    }

    [Fact]
    [Trait("Risk", "R-117")]
    [Trait("Risk", "R-164")]
    public async Task UserLock_FindsTheUser_AndNullForAnUnknownId()
    {
        var userId = await _data.ProvisionAsync(TestUser.Nurse());
        using var scope = _fixture.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync();

        Assert.Equal(userId, (await db.FindUserForUpdateAsync(userId, CancellationToken.None))?.Id);
        Assert.Null(await db.FindUserForUpdateAsync(TestData.MissingId, CancellationToken.None));
    }

    /// <summary>Positive control for the test below: on its own, the work is committed by the helper's own transaction.</summary>
    [Fact]
    [Trait("Risk", "R-117")]
    [Trait("Risk", "R-093")]
    public async Task OwnTransaction_WithoutAnOpenTransaction_CommitsTheWork()
    {
        var name = "Own transaction " + Guid.NewGuid().ToString("N")[..8];
        using (var scope = _fixture.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await db.InOwnTransactionAsync(async () =>
            {
                db.Departments.Add(new Domain.Entities.Department { Name = name });
                await db.SaveChangesAsync();
            }, CancellationToken.None);
        }

        Assert.Equal(1, await DepartmentsNamedAsync(name));
    }

    /// <summary>
    /// Inside a request's transaction (TransactionalWriteFilter, D-8) the work joins it: a second BeginTransaction on
    /// the same connection would throw, and a commit of its own would keep the work when the request rolls back.
    /// </summary>
    [Fact]
    [Trait("Risk", "R-117")]
    [Trait("Risk", "R-093")]
    public async Task OwnTransaction_InsideAnOpenTransaction_JoinsIt_SoARollbackUndoesTheWork()
    {
        var name = "Joined transaction " + Guid.NewGuid().ToString("N")[..8];
        using (var scope = _fixture.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await using var outer = await db.Database.BeginTransactionAsync();
            await db.InOwnTransactionAsync(async () =>
            {
                db.Departments.Add(new Domain.Entities.Department { Name = name });
                await db.SaveChangesAsync();
            }, CancellationToken.None);
            // Precondition (rule 18): the work ran and is visible inside the open transaction.
            Assert.Equal(1, await db.Departments.CountAsync(d => d.Name == name));
            await outer.RollbackAsync();
        }

        Assert.Equal(0, await DepartmentsNamedAsync(name));
    }

    private async Task<int> DepartmentsNamedAsync(string name)
    {
        using var scope = _fixture.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return await db.Departments.AsNoTracking().CountAsync(d => d.Name == name);
    }
}
