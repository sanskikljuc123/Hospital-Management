using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Data;
using Domain.Dtos;
using HospitalManagement.ApiTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Services.Common;
using Services.DepartmentService;

namespace HospitalManagement.ApiTests.Reliability;

/// <summary>
/// ARCHITECTURE D-8, the other half of <see cref="TransactionalWriteTests"/>: a write that ends in a refusal commits
/// nothing, even when the action saved something before it refused. No real endpoint writes and then refuses (each
/// checks first), so a decorator of the department service saves the department and its audit entry and then returns
/// the refusal the test names; the TransactionalWriteFilter must roll both back (R-117, found by the mutation run of
/// backend/api/Infrastructure, TEST_STRATEGY §11).
/// </summary>
[Collection(ApiCollection.Name)]
[Trait("Category", "Reliability")]
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification = "Disposed in IAsyncLifetime.DisposeAsync, which the analyzer does not see")]
public class RefusedWriteTests : IAsyncLifetime
{
    private readonly ApiFixture _fixture;
    private readonly Refusal _refusal = new();
    private ApiFactory _factory = null!;

    public RefusedWriteTests(ApiFixture fixture) => _fixture = fixture;

    public Task InitializeAsync()
    {
        _factory = new ApiFactory(_fixture.ConnectionString, services =>
        {
            services.AddSingleton(_refusal);
            services.RemoveAll<IDepartmentService>();
            services.AddScoped<DepartmentService>();
            services.AddScoped<IDepartmentService, SavesThenRefuses>();
        });
        return Task.CompletedTask;
    }

    public async Task DisposeAsync() => await _factory.DisposeAsync();

    /// <summary>Positive control (rule 4): with no refusal the same decorated call stores the department and its audit entry.</summary>
    [Fact]
    [Trait("Risk", "R-117")]
    [Trait("Risk", "R-013")]
    public async Task SavedWrite_WithoutARefusal_IsCommitted()
    {
        using var admin = _factory.ClientFor(TestUser.Admin());
        var name = "Committed " + Guid.NewGuid().ToString("N")[..8];

        var response = await admin.PostAsJsonAsync("/api/Department", new { name }, TestData.Json);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal((1, 1), await StoredAsync(name));
    }

    [Fact]
    [Trait("Risk", "R-117")]
    [Trait("Risk", "R-013")]
    [Trait("Risk", "R-004")]
    public async Task SavedWrite_ThenDeniedWithAnEmpty403_IsRolledBack()
    {
        _refusal.With = ServiceResult<DepartmentDto>.Denied();
        using var admin = _factory.ClientFor(TestUser.Admin());
        var name = "Denied " + Guid.NewGuid().ToString("N")[..8];

        var response = await admin.PostAsJsonAsync("/api/Department", new { name }, TestData.Json);

        // The refusal that ran: an empty 403 (ForbidResult), not a ProblemDetails 403 or any other check (rule 21 b).
        Assert.Equal((HttpStatusCode.Forbidden, ""), (response.StatusCode, await response.Content.ReadAsStringAsync()));
        Assert.True(_refusal.Saved.Contains(name), $"The decorator did not save \"{name}\" before refusing, so nothing was there to roll back.");
        Assert.Equal((0, 0), await StoredAsync(name));
    }

    /// <summary>400 is the lowest status the filter treats as a failure (<c>StatusCode: &gt;= 400</c>), rule 6.</summary>
    [Fact]
    [Trait("Risk", "R-117")]
    [Trait("Risk", "R-013")]
    public async Task SavedWrite_ThenRefusedWith400_IsRolledBack()
    {
        _refusal.With = ServiceResult<DepartmentDto>.Invalid("Refused after saving (test)");
        using var admin = _factory.ClientFor(TestUser.Admin());
        var name = "Invalid " + Guid.NewGuid().ToString("N")[..8];

        var response = await admin.PostAsJsonAsync("/api/Department", new { name }, TestData.Json);

        await ErrorBody.AssertRefusedAsync(response, HttpStatusCode.BadRequest, "Refused after saving (test)");
        Assert.True(_refusal.Saved.Contains(name), $"The decorator did not save \"{name}\" before refusing, so nothing was there to roll back.");
        Assert.Equal((0, 0), await StoredAsync(name));
    }

    /// <summary>(departments with the name, audit entries of their creation), read through a context of its own.</summary>
    private async Task<(int Departments, int AuditEntries)> StoredAsync(string name)
    {
        using var scope = _fixture.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var departments = await db.Departments.AsNoTracking().CountAsync(d => d.Name == name);
        var audits = await db.AuditLogs.AsNoTracking()
            .CountAsync(a => a.Action == "Department.Created" && a.Details != null && a.Details.Contains(name));
        return (departments, audits);
    }

    /// <summary>The refusal the next create returns after saving; null lets the saved result through.</summary>
    private sealed class Refusal
    {
        public ServiceResult<DepartmentDto>? With { get; set; }
        public HashSet<string> Saved { get; } = new(StringComparer.Ordinal);
    }

    private sealed class SavesThenRefuses : IDepartmentService
    {
        private readonly DepartmentService _inner;
        private readonly Refusal _refusal;

        public SavesThenRefuses(DepartmentService inner, Refusal refusal) { _inner = inner; _refusal = refusal; }

        public async Task<ServiceResult<DepartmentDto>> CreateAsync(DepartmentDto dto, CancellationToken cancellationToken = default)
        {
            var saved = await _inner.CreateAsync(dto, cancellationToken);
            Assert.True(saved.Success, $"Setup: the real service refused \"{dto.Name}\": {saved.Error}");
            _refusal.Saved.Add(dto.Name);
            return _refusal.With ?? saved;
        }

        public Task<IReadOnlyList<DepartmentDto>> GetAllAsync(CancellationToken cancellationToken = default) => _inner.GetAllAsync(cancellationToken);
        public Task<DepartmentDto?> GetByIdAsync(int id, CancellationToken cancellationToken = default) => _inner.GetByIdAsync(id, cancellationToken);
        public Task<ServiceResult<DepartmentDto>> UpdateAsync(int id, DepartmentDto dto, CancellationToken cancellationToken = default) => _inner.UpdateAsync(id, dto, cancellationToken);
        public Task<bool> DeleteAsync(int id, CancellationToken cancellationToken = default) => _inner.DeleteAsync(id, cancellationToken);
    }
}
