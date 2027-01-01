using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HospitalManagement.ApiTests.Infrastructure;

namespace HospitalManagement.ApiTests.Reliability;

/// <summary>
/// Two changes of one medical record at the same moment: the record's row is locked first, so the second waits and sees what
/// the first one saved (R-100, R-105, R-145; BUSINESS_FLOWS F-16.8, F-20.1). Real PostgreSQL, requests in parallel.
/// </summary>
[Collection(ApiCollection.Name)]
[Trait("Category", "Reliability")]
public class RecordRaceTests : IAsyncLifetime
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);
    private readonly ApiFixture _fixture;
    private readonly ApiFactory _factory;
    private readonly TestData _data;

    public RecordRaceTests(ApiFixture fixture)
    {
        _fixture = fixture;
        _factory = fixture.Factory;
        _data = new TestData(_factory);
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public Task DisposeAsync() => _data.RemoveOwnNotificationsAsync();

    [Fact]
    [Trait("Risk", "R-105")]
    [Trait("Scenario", "F-16.8")]
    public async Task DeleteDraft_TwiceAtOnce_IsDoneOnce_TheSecondGets404()
    {
        var (doctor, _) = await _data.LinkedDoctorAsync(await _data.CreateDepartmentAsync());
        var id = await _data.CreateRecordAsync(doctor, await _data.CreatePatientAsync());
        var auditBefore = await _data.AuditActionsAsync("MedicalRecord", id);
        using var client = _factory.ClientFor(doctor);

        await using var locked = await RowLockHolder.LockMedicalRecordAsync(_fixture.ConnectionString, id);
        var sending = new[] { client.DeleteAsync($"/api/MedicalRecord/{id}"), client.DeleteAsync($"/api/MedicalRecord/{id}") };
        await RowLocks.WaitUntilWaitingAsync(_fixture.ConnectionString, locked.ProcessId, 2, Timeout, "both deletes to wait on the record's row");
        await locked.ReleaseAsync();
        var responses = await Task.WhenAll(sending);

        Assert.Equal(new[] { HttpStatusCode.NoContent, HttpStatusCode.NotFound }, responses.Select(r => r.StatusCode).Order().ToArray());
        await ErrorBody.AssertRefusedAsync(responses.Single(r => r.StatusCode == HttpStatusCode.NotFound), HttpStatusCode.NotFound,
            $"Medical record with ID {id} not found");
        Assert.Equal(new[] { "MedicalRecord.DraftDeleted" }.Concat(auditBefore).ToArray(), await _data.AuditActionsAsync("MedicalRecord", id));
        using var read = await client.GetAsync($"/api/MedicalRecord/{id}");
        await ErrorBody.AssertRefusedAsync(read, HttpStatusCode.NotFound, $"Medical record with ID {id} not found"); // rule 20
        foreach (var r in responses) r.Dispose();
    }

    [Fact]
    [Trait("Risk", "R-145")]
    [Trait("Risk", "R-100")]
    [Trait("Scenario", "F-20.1")]
    public async Task AddAddendum_WhileTheRecordIsBeingSigned_WaitsForTheSignature_AndIsStored()
    {
        var department = await _data.CreateDepartmentAsync();
        var (signer, _) = await _data.LinkedDoctorAsync(department);
        var (colleague, _) = await _data.LinkedDoctorAsync(department);
        var id = await _data.CreateRecordAsync(signer, await _data.CreatePatientAsync());
        using var bySigner = _factory.ClientFor(signer);
        using var byColleague = _factory.ClientFor(colleague);

        await using var locked = await RowLockHolder.LockMedicalRecordAsync(_fixture.ConnectionString, id);
        var signing = bySigner.PostAsJsonAsync($"/api/MedicalRecord/{id}/sign", new { revision = 1 }, TestData.Json);
        await RowLocks.WaitUntilWaitingAsync(_fixture.ConnectionString, locked.ProcessId, 1, Timeout, "the signature to wait on the record's row");
        var adding = byColleague.PostAsJsonAsync($"/api/MedicalRecord/{id}/addenda", new { field = "Notes", text = "Added at once" }, TestData.Json);
        await RowLocks.WaitUntilWaitingAsync(_fixture.ConnectionString, locked.ProcessId, 2, Timeout, "the addendum to queue behind the signature");
        await locked.ReleaseAsync();
        using var signed = await signing;
        using var added = await adding;

        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.Created), (signed.StatusCode, added.StatusCode));
        var record = await bySigner.GetFromJsonAsync<JsonElement>($"/api/MedicalRecord/{id}", TestData.Json); // rule 20
        Assert.Equal("Signed", record.GetProperty("status").GetString());
        Assert.Equal(new[] { "Added at once" }, record.GetProperty("addenda").EnumerateArray().Select(a => a.GetProperty("text").GetString()).ToArray());
    }
}
