using System.Text.Json;
using api.Infrastructure;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;

namespace HospitalManagement.UnitTests.Reliability;

/// <summary>
/// The 409 answers of <see cref="DbUpdateExceptionHandler"/> for database errors that the API tests cannot produce on
/// demand: an exclusion-constraint refusal that the service's own check did not see first (R-048), and a deadlock,
/// which EF Core reports wrapped in an InvalidOperationException (R-117, found by the mutation run of
/// backend/api/Infrastructure, TEST_STRATEGY §11). The PostgreSQL errors are built as Npgsql reports them (SQLSTATE
/// and constraint name); the API tests cover the paths a real database produces (OutboxTests, CatalogTests,
/// PatientDuplicateTests).
/// </summary>
public class DbUpdateExceptionHandlerTests
{
    private readonly DbUpdateExceptionHandler _handler = new(NullLogger<DbUpdateExceptionHandler>.Instance);

    [Fact]
    [Trait("Risk", "R-117")]
    [Trait("Risk", "R-048")]
    public async Task OverlapRefusedByTheDatabase_Is409_WithTheTimeSlotMessage()
    {
        var error = new DbUpdateException("Simulated", new PostgresException("conflicting key value violates exclusion constraint",
            "ERROR", "ERROR", PostgresErrorCodes.ExclusionViolation, constraintName: "EX_Appointments_DoctorNoOverlap"));

        var (handled, status, detail) = await HandleAsync(error);

        // The same message as AppointmentService's own overlap check (R-048).
        Assert.Equal((true, 409, "The doctor already has an appointment in that time slot"), (handled, status, detail));
    }

    [Fact]
    [Trait("Risk", "R-117")]
    public async Task Deadlock_ReportedAsATransientFailure_Is409_WithReloadAndTryAgain()
    {
        // EF Core's execution strategy wraps the DbUpdateException in an InvalidOperationException (the handler's comment).
        var error = new InvalidOperationException("An exception has been raised that is likely due to a transient failure.",
            new DbUpdateException("Simulated", new PostgresException("deadlock detected", "ERROR", "ERROR",
                PostgresErrorCodes.DeadlockDetected)));

        var (handled, status, detail) = await HandleAsync(error);

        Assert.Equal((true, 409, "Another change to the same data was saved at the same moment; reload and try again."),
            (handled, status, detail));
    }

    [Theory]
    [InlineData("IX_Nurses_Email", "An employee with this email already exists.")]
    [InlineData("IX_Doctors_Email", "An employee with this email already exists.")]
    [InlineData("IX_Nurses_EmployeeNumber", "An employee with this employee number already exists.")]
    [InlineData("IX_Doctors_EmployeeNumber", "An employee with this employee number already exists.")]
    [Trait("Risk", "R-133")]
    [Trait("Risk", "R-127")]
    public async Task StaffRegisterIndexRefusal_Is409_WithTheRegistersText(string index, string expected)
    {
        // Two saves of one email or number that both passed the service's check (Q-146 1, Q-147 5).
        var error = new DbUpdateException("Simulated", new PostgresException("duplicate key value violates unique constraint",
            "ERROR", "ERROR", PostgresErrorCodes.UniqueViolation, constraintName: index));

        var (handled, status, detail) = await HandleAsync(error);

        Assert.Equal((true, 409, expected), (handled, status, detail));
    }

    [Theory]
    [InlineData("IX_MedicalRecords_AppointmentId_LiveDraft", "This visit already has a draft medical record")]
    // Positive control: another unique index of the same table gets the generic text.
    [InlineData("IX_MedicalRecordRevisions_MedicalRecordId_Revision", "The record is referenced by other data or violates a uniqueness rule.")]
    [Trait("Risk", "R-122")]
    [Trait("Risk", "R-117")]
    [Trait("Scenario", "F-19.2")]
    public async Task LiveDraftIndexRefusal_Is409_WithTheServicesText(string index, string expected)
    {
        // Two drafts for one visit that both passed the service's check (Q-158).
        var error = new DbUpdateException("Simulated", new PostgresException("duplicate key value violates unique constraint",
            "ERROR", "ERROR", PostgresErrorCodes.UniqueViolation, constraintName: index));

        var (handled, status, detail) = await HandleAsync(error);

        Assert.Equal((true, 409, expected), (handled, status, detail));
    }

    [Theory]
    [InlineData("IX_MedicalRecords_AdmissionId_DoctorId_LiveDraft", "The doctor already has a draft medical record for this admission")]
    // Positive control: another unique index gets the generic text.
    [InlineData("IX_MedicalRecordRevisions_MedicalRecordId_Revision", "The record is referenced by other data or violates a uniqueness rule.")]
    [Trait("Risk", "R-161")]
    [Trait("Risk", "R-117")]
    [Trait("Scenario", "F-22.8")]
    public async Task LiveStayDraftIndexRefusal_Is409_WithTheServicesText(string index, string expected)
    {
        // Two drafts of one doctor on one stay that both passed the service's check (Q-179).
        var error = new DbUpdateException("Simulated", new PostgresException("duplicate key value violates unique constraint",
            "ERROR", "ERROR", PostgresErrorCodes.UniqueViolation, constraintName: index));

        var (handled, status, detail) = await HandleAsync(error);

        Assert.Equal((true, 409, expected), (handled, status, detail));
    }

    [Theory]
    [InlineData("IX_Admissions_PatientId_Open", "The patient already has an open admission")]
    // Positive control: another unique index gets the generic text.
    [InlineData("IX_CorrectionRequests_AddendumId", "The record is referenced by other data or violates a uniqueness rule.")]
    [Trait("Risk", "R-160")]
    [Trait("Risk", "R-117")]
    [Trait("Scenario", "F-22.3")]
    public async Task OpenAdmissionIndexRefusal_Is409_WithTheServicesText(string index, string expected)
    {
        // Two admissions of one patient that both passed the service's check.
        var error = new DbUpdateException("Simulated", new PostgresException("duplicate key value violates unique constraint",
            "ERROR", "ERROR", PostgresErrorCodes.UniqueViolation, constraintName: index));

        var (handled, status, detail) = await HandleAsync(error);

        Assert.Equal((true, 409, expected), (handled, status, detail));
    }

    [Theory]
    [InlineData("IX_CorrectionRequests_MedicalRecordId_Open", "This medical record already has an open correction request")]
    // Positive control: another unique index of the same table gets the generic text.
    [InlineData("IX_CorrectionRequests_AddendumId", "The record is referenced by other data or violates a uniqueness rule.")]
    [Trait("Risk", "R-149")]
    [Trait("Risk", "R-117")]
    [Trait("Scenario", "F-20.10")]
    public async Task OpenCorrectionIndexRefusal_Is409_WithTheServicesText(string index, string expected)
    {
        // Two open requests for one record that both passed the service's check (Q-166).
        var error = new DbUpdateException("Simulated", new PostgresException("duplicate key value violates unique constraint",
            "ERROR", "ERROR", PostgresErrorCodes.UniqueViolation, constraintName: index));

        var (handled, status, detail) = await HandleAsync(error);

        Assert.Equal((true, 409, expected), (handled, status, detail));
    }

    /// <summary>Positive control for the tests above: an error that is neither a database update nor a deadlock is left to the 500 handler.</summary>
    [Fact]
    [Trait("Risk", "R-117")]
    public async Task OtherError_IsNotHandled_AndNothingIsWritten()
    {
        var error = new InvalidOperationException("Simulated", new PostgresException("lock not available", "ERROR", "ERROR",
            PostgresErrorCodes.LockNotAvailable));

        var (handled, status, detail) = await HandleAsync(error);

        (bool, int, string?) notHandled = (false, 200, null);
        Assert.Equal(notHandled, (handled, status, detail));
    }

    private async Task<(bool Handled, int Status, string? Detail)> HandleAsync(Exception error)
    {
        await using var services = new ServiceCollection().AddLogging().BuildServiceProvider();
        var context = new DefaultHttpContext { RequestServices = services };
        context.Request.Method = "POST";
        context.Request.Path = "/api/Appointment";
        using var body = new MemoryStream();
        context.Response.Body = body;

        var handled = await _handler.TryHandleAsync(context, error, CancellationToken.None);

        if (body.Length == 0) return (handled, context.Response.StatusCode, null);
        using var problem = JsonDocument.Parse(body.ToArray());
        return (handled, context.Response.StatusCode, problem.RootElement.GetProperty("detail").GetString());
    }
}
