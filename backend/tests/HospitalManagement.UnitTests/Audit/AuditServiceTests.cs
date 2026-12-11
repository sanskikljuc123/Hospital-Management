using Data;
using Domain.Entities;
using HospitalManagement.UnitTests.Support;
using Microsoft.EntityFrameworkCore;
using Services.AuditService;

namespace HospitalManagement.UnitTests.Audit;

/// <summary>
/// The real audit service, not <see cref="AuditSpy"/>: what an entry stores (D-8, R-013) and how an administrator's
/// search finds entries (R-114): exact filters, a time range that includes both ends (Q-142 1), newest first, pages,
/// and a page size kept within 1 … 200 (Q-142 2).
/// </summary>
public sealed class AuditServiceTests : IDisposable
{
    private static readonly DateTime At = new(2026, 3, 10, 12, 0, 0, DateTimeKind.Utc);

    private readonly ApplicationDbContext _db = TestDb.Create();

    public void Dispose() => _db.Dispose();

    private AuditService Service => new(_db, new FakeCaller(), TestClock.Create());

    private void Seed(long id, string action, DateTime at, string? userId = "sub-a", string? entityType = "Patient", string? entityId = "1")
    {
        _db.AuditLogs.Add(new AuditLog
        {
            Id = id, Action = action, Timestamp = at, UserId = userId, UserName = "user." + id, EntityType = entityType,
            EntityId = entityId, IpAddress = "203.0.113." + id, Details = "{\"N\":" + id + "}", Success = id % 2 == 0
        });
        _db.SaveChanges();
    }

    private async Task<long[]> Ids(AuditLogQuery query) => (await Service.QueryAsync(query)).Select(e => e.Id).ToArray();

    [Fact]
    [Trait("Risk", "R-013")]
    public async Task LogAsync_StoresWhoDidWhatWhen_AndTheDetailsAsJson()
    {
        await Service.LogAsync("X.Done", "Patient", 7, new { A = 1 }, success: false);

        var entry = await _db.AuditLogs.AsNoTracking().SingleAsync();
        Assert.Equal(
            (TestClock.Now.UtcDateTime, "X.Done", "Patient", "7", "sub-caller", "caller.user", (string?)null, "{\"A\":1}", false),
            (entry.Timestamp, entry.Action, entry.EntityType, entry.EntityId, entry.UserId, entry.UserName, entry.IpAddress,
                entry.Details, entry.Success));
    }

    [Fact]
    [Trait("Risk", "R-013")]
    public async Task LogAsync_WithoutDetails_StoresNoDetails()
    {
        await Service.LogAsync("X.Done", "Patient", 7);

        var entry = await _db.AuditLogs.AsNoTracking().SingleAsync();
        Assert.Equal(("X.Done", (string?)null, true), (entry.Action, entry.Details, entry.Success));
    }

    [Fact]
    [Trait("Risk", "R-114")]
    public async Task QueryAsync_ReturnsEveryStoredField()
    {
        Seed(4, "A.Done", At, "sub-x", "Doctor", "9");

        var entry = Assert.Single(await Service.QueryAsync(new AuditLogQuery()));

        Assert.Equal((4L, At, "A.Done", "Doctor", "9", "sub-x", "user.4", "203.0.113.4", "{\"N\":4}", true),
            (entry.Id, entry.Timestamp, entry.Action, entry.EntityType, entry.EntityId, entry.UserId, entry.UserName,
                entry.IpAddress, entry.Details, entry.Success));
    }

    [Theory]
    [Trait("Risk", "R-114")]
    [InlineData("action")]
    [InlineData("userId")]
    [InlineData("entityType")]
    [InlineData("entityId")]
    public async Task QueryAsync_EachFilter_KeepsOnlyTheExactMatch(string filter)
    {
        Seed(1, "A.Done", At, "sub-a", "Patient", "1");
        Seed(2, "B.Done", At.AddMinutes(1), "sub-b", "Doctor", "2");
        var query = filter switch
        {
            "action" => new AuditLogQuery { Action = "A.Done" },
            "userId" => new AuditLogQuery { UserId = "sub-a" },
            "entityType" => new AuditLogQuery { EntityType = "Patient" },
            _ => new AuditLogQuery { EntityId = "1" }
        };

        Assert.Equal(new[] { 1L }, await Ids(query));
    }

    [Theory]
    [Trait("Risk", "R-114")]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData(null)]
    public async Task QueryAsync_BlankFilters_AreIgnored(string? blank)
    {
        Seed(1, "A.Done", At, "sub-a", "Patient", "1");
        Seed(2, "B.Done", At.AddMinutes(1), "sub-b", "Doctor", "2");

        Assert.Equal(new[] { 2L, 1L },
            await Ids(new AuditLogQuery { Action = blank, UserId = blank, EntityType = blank, EntityId = blank }));
    }

    [Fact]
    [Trait("Risk", "R-114")]
    public async Task QueryAsync_TimeRange_IncludesBothEnds_AndNothingOutside()
    {
        var from = At;
        var to = At.AddHours(1);
        Seed(1, "A.Done", from.AddSeconds(-1));
        Seed(2, "A.Done", from);
        Seed(3, "A.Done", to);
        Seed(4, "A.Done", to.AddSeconds(1));

        Assert.Equal(new[] { 3L, 2L }, await Ids(new AuditLogQuery { From = from, To = to }));
        Assert.Equal(new[] { 4L, 3L, 2L }, await Ids(new AuditLogQuery { From = from }));
        Assert.Equal(new[] { 3L, 2L, 1L }, await Ids(new AuditLogQuery { To = to }));
    }

    [Fact]
    [Trait("Risk", "R-114")]
    public async Task QueryAsync_NewestFirst_AndEqualTimesByHigherIdFirst()
    {
        Seed(1, "A.Done", At);
        Seed(2, "A.Done", At.AddMinutes(5));
        Seed(3, "A.Done", At);

        Assert.Equal(new[] { 2L, 3L, 1L }, await Ids(new AuditLogQuery()));
    }

    [Fact]
    [Trait("Risk", "R-114")]
    public async Task QueryAsync_PageTwo_ContinuesWherePageOneStopped_AndPageZeroIsPageOne()
    {
        for (var id = 1; id <= 5; id++) Seed(id, "A.Done", At.AddMinutes(id));

        Assert.Equal(new[] { 5L, 4L }, await Ids(new AuditLogQuery { Page = 1, PageSize = 2 }));
        Assert.Equal(new[] { 3L, 2L }, await Ids(new AuditLogQuery { Page = 2, PageSize = 2 }));
        Assert.Equal(new[] { 5L, 4L }, await Ids(new AuditLogQuery { Page = 0, PageSize = 2 }));
    }

    [Fact]
    [Trait("Risk", "R-114")]
    public async Task QueryAsync_PageSize_IsKeptBetweenOneAndTwoHundred()
    {
        for (var id = 1; id <= 201; id++) Seed(id, "A.Done", At.AddSeconds(id));

        Assert.Equal(new[] { 201L }, await Ids(new AuditLogQuery { PageSize = 0 }));
        Assert.Equal(200, (await Ids(new AuditLogQuery { PageSize = 500 })).Length);
        Assert.Equal(201L - 199, (await Ids(new AuditLogQuery { PageSize = 500 })).Last());
    }
}
